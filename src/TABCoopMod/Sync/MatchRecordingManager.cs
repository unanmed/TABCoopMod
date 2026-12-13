using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using DXVision;
using TABCoopMod.Core;
using TABCoopMod.Determinism;
using TABCoopMod.Testing;

namespace TABCoopMod.Sync
{
    public enum MatchRecordingDecision
    {
        None = 0,
        Pending = 1,
        Accepted = 2,
        Declined = 3
    }

    /// <summary>
    /// Coordinates user-facing per-match replay recording for both Host and Client independently.
    /// Each recorded match is stored as a self-contained bundle under TABCoopMod_Logs\Replays\:
    ///   - start.zxsav + start.zxcheck (exact post-baseline start snapshot)
    ///   - commands.jsonl              (single-match command stream, zero multi-match mixing)
    ///   - meta.json                   (version/seed/inputDelay/mode/map/resync manifest)
    ///   - resyncs\                    (optional mid-match resync snapshots + meta.txt)
    ///
    /// When ReplayRecordMode == Ask, the start snapshot and commands are staged immediately at Tick 0
    /// so no ticks/commands are lost while the player decides on the non-blocking HUD prompt;
    /// declining deletes staging cleanly with zero disk residue. Mid-match resync/late-join reloads
    /// inherit the current match's choice without re-prompting; new maps and load-save re-prompt.
    /// </summary>
    public static class MatchRecordingManager
    {
        private const int MaxKeepReplays = 30;

        private static readonly object _lock = new object();
        private static readonly JavaScriptSerializer _json = new JavaScriptSerializer();

        private static MatchRecordingDecision _decision = MatchRecordingDecision.None;
        private static string _stagingDir = string.Empty;
        private static string _finalDir = string.Empty;
        private static string _activeBundleDir = string.Empty;
        private static string _activeFolderName = string.Empty;
        private static string _roleTag = "host";
        private static byte _playerId = 1;
        private static int _startTick;
        private static int _seed;
        private static int _inputDelay;
        private static string _mapName = string.Empty;
        private static string _gameMode = string.Empty;
        private static string _balancePreset = string.Empty;
        private static string _utcStart = string.Empty;
        private static readonly List<string> _resyncEntries = new List<string>();
        private static bool _cleanedOrphansOnStartup;

        static MatchRecordingManager()
        {
            try
            {
                AppDomain.CurrentDomain.ProcessExit += (_, __) =>
                {
                    try { OnMatchEndedOrLeft("process_exit"); } catch { }
                };
            }
            catch { }
        }

        public static string ReplaysRootDirectory => Path.Combine(ModLogger.LogDirectory, "Replays");

        public static MatchRecordingDecision Decision
        {
            get { lock (_lock) return _decision; }
        }

        public static bool IsPromptVisible
        {
            get { lock (_lock) return _decision == MatchRecordingDecision.Pending; }
        }

        public static string ActiveBundleDirectory
        {
            get { lock (_lock) return _activeBundleDir; }
        }

        /// <summary>
        /// True when automated test harness or explicit env/flag recording overrides are active.
        /// In those modes the user prompt is suppressed and legacy automated recording paths run untouched.
        /// </summary>
        public static bool IsControlledByTestHarnessOrEnv()
        {
            if (TestHarnessConfig.Enabled) return true;
            if (!string.IsNullOrWhiteSpace(TestHarnessConfig.AutoRecordPath)) return true;
            if (TestHarnessConfig.RecordByDefault) return true;
            string envRec = Environment.GetEnvironmentVariable("TABCOOP_RECORD")?.Trim();
            if (string.Equals(envRec, "0", StringComparison.Ordinal)
                || string.Equals(envRec, "1", StringComparison.Ordinal))
                return true;
            return false;
        }

        /// <summary>
        /// Called at the end of EnterSyncedLevel (before Tick 0 advances) on BOTH Host and Client.
        /// Returns true when formal user-facing recording handled this entry (caller should skip legacy
        /// host-only auto-record / coop_session_starts / coop_resync_snapshots logic).
        /// </summary>
        public static bool OnEnteredSyncedLevel(bool isResyncReload, string resyncBackupKind, int curTick)
        {
            if (IsControlledByTestHarnessOrEnv())
                return false;

            if (CommandReplayService.ReplayModeActive)
                return true;

            lock (_lock)
            {
                if (!_cleanedOrphansOnStartup)
                {
                    _cleanedOrphansOnStartup = true;
                    CleanupOrphanStagingDirsLocked();
                }

                if (isResyncReload && _decision != MatchRecordingDecision.None)
                {
                    HandleResyncReloadLocked(resyncBackupKind, curTick);
                    return true;
                }

                // New map or Load Save -> close any prior match bundle and evaluate fresh choice.
                FinalizeCurrentMatchLocked("new_match");

                ReplayRecordMode mode = LocalPreferencesStore.ReplayRecordMode;
                if (mode == ReplayRecordMode.Off)
                {
                    _decision = MatchRecordingDecision.Declined;
                    ModLogger.Info($"[MatchRecording] Skipped recording (mode=Off, tick={curTick}).");
                    return true;
                }

                CaptureMatchMetadataLocked(curTick);

                try
                {
                    Directory.CreateDirectory(ReplaysRootDirectory);
                }
                catch (Exception ex)
                {
                    ModLogger.Warn($"[MatchRecording] Cannot create replays directory: {ex.Message}");
                    _decision = MatchRecordingDecision.Declined;
                    return true;
                }

                if (mode == ReplayRecordMode.Always)
                {
                    StartImmediateBundleLocked(curTick);
                }
                else
                {
                    StartStagedBundleAndPromptLocked(curTick);
                }
                return true;
            }
        }

        public static void AcceptCurrentMatch(bool alwaysFromNowOn = false)
        {
            if (alwaysFromNowOn)
                LocalPreferencesStore.SetReplayRecordMode(ReplayRecordMode.Always);

            string bannerFolder = null;
            int tick = 0;
            lock (_lock)
            {
                if (_decision != MatchRecordingDecision.Pending)
                    return;

                try
                {
                    string targetDir = ResolveUniqueDirectory(_finalDir);
                    if (!string.IsNullOrEmpty(_stagingDir) && Directory.Exists(_stagingDir))
                    {
                        Directory.Move(_stagingDir, targetDir);
                    }
                    else
                    {
                        Directory.CreateDirectory(targetDir);
                    }

                    string oldStagingPrefix = _stagingDir;
                    _activeBundleDir = targetDir;
                    _activeFolderName = Path.GetFileName(targetDir);
                    _stagingDir = string.Empty;

                    string startSave = Path.Combine(targetDir, "start.zxsav");
                    string cmdPath = Path.Combine(targetDir, "commands.jsonl");
                    Func<string, string> rewrite = line =>
                    {
                        if (!string.IsNullOrEmpty(oldStagingPrefix) && line.IndexOf(oldStagingPrefix, StringComparison.OrdinalIgnoreCase) >= 0)
                            return line.Replace(oldStagingPrefix, targetDir);
                        return line;
                    };

                    CommandReplayService.CommitStagedRecording(cmdPath, File.Exists(startSave) ? startSave : null, rewrite);
                    _decision = MatchRecordingDecision.Accepted;
                    WriteMetaJsonLocked(ended: false, endReason: null);
                    PruneOldReplaysLocked();

                    bannerFolder = _activeFolderName;
                    tick = _startTick;
                    ModLogger.InfoImmediate($"[MatchRecording] User accepted recording (always={alwaysFromNowOn}) -> {targetDir}");
                }
                catch (Exception ex)
                {
                    ModLogger.Warn($"[MatchRecording] Failed to commit staged replay: {ex.Message}");
                    DiscardStagingLocked();
                    _decision = MatchRecordingDecision.Declined;
                }
            }

            if (!string.IsNullOrEmpty(bannerFolder))
            {
                string suffix = alwaysFromNowOn ? "（已设为始终自动录制）" : "（中途重同步将自动沿用）";
                GameBridge.ShowTopBanner($"● REC 本局录像已开启：{bannerFolder} {suffix}", Color.Lime, 6500);
            }
        }

        public static void DeclineCurrentMatch(bool neverAskAgain = false)
        {
            if (neverAskAgain)
                LocalPreferencesStore.SetReplayRecordMode(ReplayRecordMode.Off);

            bool wasPending;
            lock (_lock)
            {
                wasPending = _decision == MatchRecordingDecision.Pending;
                DiscardStagingLocked();
                _decision = MatchRecordingDecision.Declined;
            }

            if (wasPending)
            {
                ModLogger.Info($"[MatchRecording] User declined recording (neverAsk={neverAskAgain}).");
                string msg = neverAskAgain
                    ? "已关闭录像且不再弹窗（可随时在联机大厅重新开启）"
                    : "本局不保存录像";
                GameBridge.ShowTopBanner(msg, Color.LightGray, 4000);
            }
        }

        public static void OnMatchEndedOrLeft(string reason)
        {
            lock (_lock)
            {
                FinalizeCurrentMatchLocked(reason);
            }
        }

        public static Dictionary<string, object> GetStatusSnapshot()
        {
            lock (_lock)
            {
                return new Dictionary<string, object>
                {
                    ["mode"] = LocalPreferencesStore.ReplayRecordMode.ToString(),
                    ["decision"] = _decision.ToString(),
                    ["promptVisible"] = _decision == MatchRecordingDecision.Pending,
                    ["recording"] = CommandReplayService.IsRecording,
                    ["staging"] = _decision == MatchRecordingDecision.Pending && CommandReplayService.IsRecordingOrStaging,
                    ["commandCount"] = CommandReplayService.RecordedCommandCount,
                    ["bundleDir"] = _activeBundleDir ?? string.Empty,
                    ["replaysRoot"] = ReplaysRootDirectory,
                    ["resyncCount"] = _resyncEntries.Count
                };
            }
        }

        private static void CaptureMatchMetadataLocked(int curTick)
        {
            bool isHost = CoopSessionManager.Transport != null && CoopSessionManager.Transport.IsHost;
            _playerId = CoopSessionManager.Transport != null ? CoopSessionManager.Transport.LocalPlayerId : (byte)1;
            _roleTag = isHost ? "host" : $"p{_playerId}";
            _startTick = curTick;
            _seed = CoopSessionManager.CurrentSessionSeed;
            _inputDelay = CoopSessionManager.InputDelayTicks;
            _gameMode = CoopSessionManager.GameMode.ToString();
            _balancePreset = CoopSessionManager.BalancePreset.ToString();
            _utcStart = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            _resyncEntries.Clear();

            string rawMap = ResolveCurrentMapLabel();
            _mapName = rawMap;
            string safeMap = SanitizeFileToken(rawMap, "Match");
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            _activeFolderName = $"{stamp}_{_roleTag}_{safeMap}_t{curTick}";
            _finalDir = Path.Combine(ReplaysRootDirectory, _activeFolderName);
        }

        private static void StartImmediateBundleLocked(int curTick)
        {
            try
            {
                string targetDir = ResolveUniqueDirectory(_finalDir);
                Directory.CreateDirectory(targetDir);
                _activeBundleDir = targetDir;
                _activeFolderName = Path.GetFileName(targetDir);
                _stagingDir = string.Empty;

                string startSavePath = WriteStartSnapshot(targetDir);
                string cmdPath = Path.Combine(targetDir, "commands.jsonl");
                CommandReplayService.StartRecording(cmdPath, startSavePath);
                _decision = MatchRecordingDecision.Accepted;
                WriteMetaJsonLocked(ended: false, endReason: null);
                PruneOldReplaysLocked();

                ModLogger.InfoImmediate($"[MatchRecording] Auto-recording started (mode=Always, role={_roleTag}, tick={curTick}) -> {targetDir}");
                GameBridge.ShowTopBanner($"● REC 本局录像已自动开启：{_activeFolderName}", Color.Lime, 5500);
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"[MatchRecording] StartImmediateBundle failed: {ex.Message}");
                _decision = MatchRecordingDecision.Declined;
            }
        }

        private static void StartStagedBundleAndPromptLocked(int curTick)
        {
            try
            {
                int pid = Process.GetCurrentProcess().Id;
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
                _stagingDir = Path.Combine(ReplaysRootDirectory, $"_staging_{stamp}_{_roleTag}_p{pid}");
                Directory.CreateDirectory(_stagingDir);
                _activeBundleDir = string.Empty;

                WriteStartSnapshot(_stagingDir);
                CommandReplayService.BeginStagedRecording(curTick, _seed);
                _decision = MatchRecordingDecision.Pending;

                ModLogger.Info($"[MatchRecording] Staged start snapshot & command buffer at tick={curTick} (role={_roleTag}); prompting user.");
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"[MatchRecording] StartStagedBundle failed: {ex.Message}");
                DiscardStagingLocked();
                _decision = MatchRecordingDecision.Declined;
            }
        }

        private static void HandleResyncReloadLocked(string resyncBackupKind, int curTick)
        {
            string kind = string.IsNullOrWhiteSpace(resyncBackupKind) ? "resync" : resyncBackupKind;
            if (_decision == MatchRecordingDecision.Declined)
            {
                ModLogger.Info($"[MatchRecording] Resync reload ({kind}, tick={curTick}) inherited Declined -> not recording.");
                return;
            }

            string targetRoot = _decision == MatchRecordingDecision.Accepted ? _activeBundleDir : _stagingDir;
            if (string.IsNullOrEmpty(targetRoot))
                return;

            try
            {
                string resyncsDir = Path.Combine(targetRoot, "resyncs");
                Directory.CreateDirectory(resyncsDir);
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                int reloadGen = LockstepClock.ReloadGeneration;
                string fileName = $"resync_{stamp}_tick{curTick}_g{reloadGen}_{SanitizeFileToken(kind, "resync")}.zxsav";
                string dst = Path.Combine(resyncsDir, fileName);
                GameBridge.WriteSaveFile(dst);

                try
                {
                    string meta =
                        $"utc={DateTime.UtcNow:O}\r\n" +
                        $"kind={kind}\r\n" +
                        $"role={_roleTag}\r\n" +
                        $"tick={curTick}\r\n" +
                        $"reloadGen={reloadGen}\r\n" +
                        $"seed={CoopSessionManager.CurrentSessionSeed}\r\n" +
                        $"idCounter={LockstepClock.CurrentSyncedEntityIdCounter}\r\n" +
                        $"inputDelay={CoopSessionManager.InputDelayTicks}\r\n" +
                        $"saveFile={fileName}\r\n";
                    File.WriteAllText(Path.ChangeExtension(dst, ".meta.txt"), meta, Encoding.UTF8);
                }
                catch { }

                _resyncEntries.Add(fileName);
                CommandReplayService.RecordComment(
                    $"# resyncSave={dst} tick={curTick} reloadGen={reloadGen} seed={CoopSessionManager.CurrentSessionSeed} idCounter={LockstepClock.CurrentSyncedEntityIdCounter} inputDelay={CoopSessionManager.InputDelayTicks} kind={kind}");

                if (_decision == MatchRecordingDecision.Accepted)
                {
                    WriteMetaJsonLocked(ended: false, endReason: null);
                    CoopSessionManager.LastResyncSnapshotBackupPath = dst;
                }

                ModLogger.InfoImmediate($"[MatchRecording] Inherited {_decision} across {kind} reload (tick={curTick}, g={reloadGen}) -> backed up {fileName}");
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"[MatchRecording] Resync snapshot backup failed: {ex.Message}");
            }
        }

        private static void FinalizeCurrentMatchLocked(string reason)
        {
            if (_decision == MatchRecordingDecision.Accepted)
            {
                try
                {
                    CommandReplayService.StopRecording();
                    WriteMetaJsonLocked(ended: true, endReason: reason);
                    PruneOldReplaysLocked();
                    ModLogger.Info($"[MatchRecording] Finalized match replay ({reason}) -> {_activeBundleDir}");
                }
                catch (Exception ex)
                {
                    ModLogger.Warn($"[MatchRecording] FinalizeCurrentMatch failed: {ex.Message}");
                }
            }
            else if (_decision == MatchRecordingDecision.Pending)
            {
                DiscardStagingLocked();
            }

            _decision = MatchRecordingDecision.None;
            _activeBundleDir = string.Empty;
            _activeFolderName = string.Empty;
            _finalDir = string.Empty;
            _stagingDir = string.Empty;
            _resyncEntries.Clear();
        }

        private static void DiscardStagingLocked()
        {
            CommandReplayService.DiscardStagedRecording();
            if (!string.IsNullOrEmpty(_stagingDir))
            {
                try
                {
                    if (Directory.Exists(_stagingDir))
                        Directory.Delete(_stagingDir, recursive: true);
                }
                catch (Exception ex)
                {
                    ModLogger.Warn($"[MatchRecording] Failed to delete staging dir '{_stagingDir}': {ex.Message}");
                }
                _stagingDir = string.Empty;
            }
        }

        private static string WriteStartSnapshot(string dir)
        {
            string dst = Path.Combine(dir, "start.zxsav");
            GameBridge.WriteSaveFile(dst);
            return dst;
        }

        private static void WriteMetaJsonLocked(bool ended, string endReason)
        {
            if (string.IsNullOrEmpty(_activeBundleDir) || !Directory.Exists(_activeBundleDir))
                return;

            try
            {
                int curTick = DXGame.Current?.IAIterationInt ?? _startTick;
                var meta = new Dictionary<string, object>
                {
                    ["modVersion"] = ModInfo.Tag,
                    ["role"] = _roleTag,
                    ["playerId"] = _playerId,
                    ["mapName"] = _mapName ?? string.Empty,
                    ["gameMode"] = _gameMode ?? string.Empty,
                    ["balancePreset"] = _balancePreset ?? string.Empty,
                    ["seed"] = _seed,
                    ["inputDelay"] = _inputDelay,
                    ["startTick"] = _startTick,
                    ["endTick"] = curTick,
                    ["commandCount"] = CommandReplayService.RecordedCommandCount,
                    ["utcStart"] = _utcStart ?? string.Empty,
                    ["utcEnd"] = ended ? DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture) : string.Empty,
                    ["endReason"] = endReason ?? string.Empty,
                    ["resyncCount"] = _resyncEntries.Count,
                    ["resyncs"] = _resyncEntries.ToArray()
                };
                string json = _json.Serialize(meta);
                File.WriteAllText(Path.Combine(_activeBundleDir, "meta.json"), json, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                ModLogger.Warn($"[MatchRecording] WriteMetaJson failed: {ex.Message}");
            }
        }

        private static void PruneOldReplaysLocked()
        {
            try
            {
                string root = ReplaysRootDirectory;
                if (!Directory.Exists(root)) return;

                var completed = new List<string>();
                foreach (string dir in Directory.GetDirectories(root))
                {
                    string name = Path.GetFileName(dir);
                    if (string.IsNullOrEmpty(name) || name.StartsWith("_staging_", StringComparison.OrdinalIgnoreCase))
                        continue;
                    completed.Add(dir);
                }
                if (completed.Count <= MaxKeepReplays) return;

                completed.Sort(StringComparer.OrdinalIgnoreCase);
                int toDelete = completed.Count - MaxKeepReplays;
                for (int i = 0; i < toDelete; i++)
                {
                    if (string.Equals(completed[i], _activeBundleDir, StringComparison.OrdinalIgnoreCase))
                        continue;
                    try { Directory.Delete(completed[i], recursive: true); } catch { }
                }
            }
            catch { }
        }

        private static void CleanupOrphanStagingDirsLocked()
        {
            try
            {
                string root = ReplaysRootDirectory;
                if (!Directory.Exists(root)) return;
                DateTime cutoff = DateTime.UtcNow.AddMinutes(-30);
                foreach (string dir in Directory.GetDirectories(root, "_staging_*"))
                {
                    try
                    {
                        if (Directory.GetLastWriteTimeUtc(dir) < cutoff)
                            Directory.Delete(dir, recursive: true);
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static string ResolveUniqueDirectory(string baseDir)
        {
            if (!Directory.Exists(baseDir)) return baseDir;
            for (int i = 2; i < 100; i++)
            {
                string cand = $"{baseDir}_{i}";
                if (!Directory.Exists(cand)) return cand;
            }
            return $"{baseDir}_{Guid.NewGuid().ToString("N").Substring(0, 6)}";
        }

        private static string ResolveCurrentMapLabel()
        {
            try
            {
                object cs = GameBridge.CurrentCampaignStateObject;
                string missionId = cs?.GetType()
                    .GetProperty("IDCurrentMission", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                    ?.GetValue(cs) as string;
                if (!string.IsNullOrWhiteSpace(missionId))
                    return missionId.Trim();
            }
            catch { }

            try
            {
                string orig = CoopSessionManager.HostOriginalSaveName;
                if (!string.IsNullOrWhiteSpace(orig)
                    && !string.Equals(orig, "coop_host_snapshot", StringComparison.OrdinalIgnoreCase)
                    && !GameBridge.IsTempSnapshotStem(orig))
                    return orig.Trim();
            }
            catch { }

            try
            {
                string gsName = GameBridge.CurrentGameStateName;
                if (!string.IsNullOrWhiteSpace(gsName)
                    && !string.Equals(gsName, "coop_host_snapshot", StringComparison.OrdinalIgnoreCase)
                    && !GameBridge.IsTempSnapshotStem(gsName))
                    return gsName.Trim();
            }
            catch { }

            return CoopSessionManager.GameMode.ToString();
        }

        private static string SanitizeFileToken(string raw, string fallback)
        {
            if (string.IsNullOrWhiteSpace(raw)) return fallback;
            var sb = new StringBuilder(raw.Length);
            foreach (char c in raw.Trim())
            {
                if (char.IsLetterOrDigit(c) || c == '_' || c == '-')
                    sb.Append(c);
                else if (c == ' ' || c == '.')
                    sb.Append('_');
            }
            string s = sb.ToString().Trim('_');
            if (s.Length > 28) s = s.Substring(0, 28);
            return string.IsNullOrEmpty(s) ? fallback : s;
        }
    }
}
