using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;
using DXVision;
using TABCoopMod.Commands;
using TABCoopMod.Core;
using TABCoopMod.Determinism;
using TABCoopMod.Patches;
using TABCoopMod.Sync;

namespace TABCoopMod.Testing
{
    /// <summary>
    /// Records locally-issued NetCommands to a JSONL file and replays them at their exact
    /// simulation ticks through the normal co-op command path (CommandInterceptor.Dispatch).
    /// Recording captures the full command fidelity (CommandId / building / slot / ids / target)
    /// so replay does not depend on re-resolving game command objects.
    ///
    /// During replay, injection stops immediately when a snapshot reload is detected
    /// (LockstepClock.ReloadGeneration changes); the caller then observes idle divergence.
    /// </summary>
    public static class CommandReplayService
    {
        /// <summary>JSON-friendly flat DTO (64-bit ids stored as strings to avoid precision loss).</summary>
        public sealed class ReplayCommandDto
        {
            public int tick;
            public int type;
            public int playerId = 1;
            public bool shift;
            public int commandId;
            public string commandName;      // fallback for log-derived replays without commandId (full or short type name)
            public string unitType;         // for Train: full entity type name (e.g. ZX.Entities.Sniper)
            public string buildingType;
            public int nearestCount;        // >0 for truncated GroupMove: resolve N nearest army units to the anchor cluster
            public string[] ids;
            public string targetId;
            public float tx, ty, sw, sh, ox, oy;
            public bool bonus;
            public bool instant;
            public int slot;
            public bool paused;
            public float speed = 1f;
            public string mayorId;
            public int mayorOpt;
            public bool mayorFinal;
            public long trace;
        }

        private const int LateToleranceTicks = 60;

        private static readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
        private static readonly object _recLock = new object();
        private static readonly object _stateLock = new object();

        private static bool _recording;
        private static bool _staging;
        private static StreamWriter _recWriter;
        private static string _recordPath;
        private static int _recordCount;
        private static List<string> _stagedLines;
        private static int _stagedStartTick;
        private static int _stagedSeed;
        private static string _stagedUtcStart;

        private static bool _replaying;
        [ThreadStatic] private static bool _injecting;
        private static List<ReplayCommandDto> _replay;
        private static int _replayIndex;
        private static int _replayInjected;
        private static int _replayStartGen;
        private static bool _stopOnReload;
        private static string _replayPath;
        private static string _status = "IDLE";
        private static int _startTick;
        private static int _lastReplayTick;

        public static bool IsRecording { get { lock (_recLock) return _recording; } }
        public static bool IsRecordingOrStaging { get { lock (_recLock) return _recording || _staging; } }
        public static int RecordedCommandCount { get { lock (_recLock) return _recordCount; } }
        public static bool IsReplaying { get { lock (_stateLock) return _replaying; } }

        /// <summary>Set on the CLIENT peer during a replay-driven session (it does not run the replay
        /// itself but must suppress frame-driven mayors so it doesn't pause while applying host commands).</summary>
        public static volatile bool SessionReplayActive;

        /// <summary>True on any peer during a replay session: local replay (host) or client replay mode.</summary>
        public static bool ReplayModeActive { get { lock (_stateLock) { return _replaying || SessionReplayActive; } } }

        // ------------------------------------------------------------------
        // Recording
        // ------------------------------------------------------------------

        public static Dictionary<string, object> StartRecording(string path, string startSavePath = null)
        {
            lock (_recLock)
            {
                if (_recording || _staging) StopRecordingLocked();
                string full = ResolvePath(path);
                if (string.IsNullOrEmpty(full)) throw new ArgumentException("record path is required");

                string dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                _recWriter = new StreamWriter(new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.Read), new System.Text.UTF8Encoding(false))
                {
                    AutoFlush = true
                };
                _recording = true;
                _staging = false;
                _stagedLines = null;
                _recordPath = full;
                _recordCount = 0;
                try
                {
                    int startTick = DXGame.Current?.IAIterationInt ?? 0;
                    int seed = CoopSessionManager.CurrentSessionSeed;
                    _recWriter.WriteLine($"# record start tick={startTick} seed={seed} utc={DateTime.UtcNow:O}");
                    if (!string.IsNullOrWhiteSpace(startSavePath))
                        _recWriter.WriteLine($"# startSave={startSavePath}");
                }
                catch { }
                ModLogger.Info($"[Replay] recording started -> {full}");
                return new Dictionary<string, object> { ["recording"] = true, ["path"] = full };
            }
        }

        /// <summary>
        /// Begins buffering commands and comments in memory from Tick 0 while the user decides
        /// whether to record this match. Zero ticks/commands are lost while the prompt is open.
        /// </summary>
        internal static void BeginStagedRecording(int startTick, int seed)
        {
            lock (_recLock)
            {
                if (_recording || _staging) StopRecordingLocked();
                _staging = true;
                _recording = false;
                _recordPath = null;
                _recordCount = 0;
                _stagedStartTick = startTick;
                _stagedSeed = seed;
                _stagedUtcStart = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                _stagedLines = new List<string>(256);
            }
        }

        /// <summary>
        /// Commits buffered staged commands to disk and seamlessly transitions to live recording.
        /// </summary>
        internal static bool CommitStagedRecording(string finalPath, string startSavePath, Func<string, string> rewriteComment = null)
        {
            lock (_recLock)
            {
                if (!_staging) return false;
                string full = ResolvePath(finalPath);
                if (string.IsNullOrEmpty(full)) return false;

                string dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                _recWriter = new StreamWriter(new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.Read), new System.Text.UTF8Encoding(false))
                {
                    AutoFlush = true
                };
                try
                {
                    _recWriter.WriteLine($"# record start tick={_stagedStartTick} seed={_stagedSeed} utc={_stagedUtcStart}");
                    if (!string.IsNullOrWhiteSpace(startSavePath))
                        _recWriter.WriteLine($"# startSave={startSavePath}");

                    if (_stagedLines != null)
                    {
                        for (int i = 0; i < _stagedLines.Count; i++)
                        {
                            string line = _stagedLines[i];
                            if (rewriteComment != null && line.StartsWith("#", StringComparison.Ordinal))
                                line = rewriteComment(line);
                            _recWriter.WriteLine(line);
                        }
                    }
                }
                catch (Exception ex)
                {
                    ModLogger.Warn($"[Replay] CommitStagedRecording flush failed: {ex.Message}");
                }

                _staging = false;
                _stagedLines = null;
                _recording = true;
                _recordPath = full;
                ModLogger.Info($"[Replay] staged recording committed ({_recordCount} buffered cmd(s)) -> {full}");
                return true;
            }
        }

        internal static void DiscardStagedRecording()
        {
            lock (_recLock)
            {
                if (!_staging) return;
                int dropped = _recordCount;
                _staging = false;
                _stagedLines = null;
                _recordCount = 0;
                ModLogger.Info($"[Replay] staged recording discarded ({dropped} buffered cmd(s)).");
            }
        }

        internal static void RecordComment(string commentLine)
        {
            if (string.IsNullOrWhiteSpace(commentLine)) return;
            lock (_recLock)
            {
                string formatted = commentLine.StartsWith("#", StringComparison.Ordinal) ? commentLine : ("# " + commentLine);
                if (_staging && _stagedLines != null)
                {
                    if (_stagedLines.Count < 250000)
                        _stagedLines.Add(formatted);
                    return;
                }
                if (!_recording || _recWriter == null) return;
                try
                {
                    _recWriter.WriteLine(formatted);
                }
                catch { }
            }
        }

        public static Dictionary<string, object> StopRecording()
        {
            lock (_recLock) return StopRecordingLocked();
        }

        private static Dictionary<string, object> StopRecordingLocked()
        {
            bool was = _recording;
            _recording = false;
            _staging = false;
            _stagedLines = null;
            try { _recWriter?.Flush(); } catch { }
            try { _recWriter?.Dispose(); } catch { }
            _recWriter = null;
            if (was) ModLogger.Info($"[Replay] recording stopped: {_recordCount} command(s) -> {_recordPath}");
            return new Dictionary<string, object> { ["recording"] = false, ["count"] = _recordCount, ["path"] = _recordPath ?? string.Empty };
        }

        /// <summary>Called for every locally-issued command (host P1 or client P2).</summary>
        public static void Record(NetCommand cmd)
        {
            if (cmd == null) return;
            if (_injecting) return; // never re-record replay-injected commands
            lock (_recLock)
            {
                if (_staging && _stagedLines != null)
                {
                    try
                    {
                        if (_stagedLines.Count < 250000)
                        {
                            var dto = ToDto(cmd, DXGame.Current?.IAIterationInt ?? 0);
                            _stagedLines.Add(_json.Serialize(dto));
                            _recordCount++;
                        }
                    }
                    catch (Exception ex)
                    {
                        ModLogger.Warn($"[Replay] staged record failed: {ex.Message}");
                    }
                    return;
                }
                if (!_recording || _recWriter == null) return;
                try
                {
                    var dto = ToDto(cmd, DXGame.Current?.IAIterationInt ?? 0);
                    _recWriter.WriteLine(_json.Serialize(dto));
                    _recordCount++;
                }
                catch (Exception ex)
                {
                    ModLogger.Warn($"[Replay] record failed: {ex.Message}");
                }
            }
        }

        // ------------------------------------------------------------------
        // Replay
        // ------------------------------------------------------------------

        // Global entity-id offset applied to every replayed executor/target id. Used when the map is
        // regenerated from a seed but the id counter baseline differs by a constant (e.g. +1).
        private static long _entityIdOffset;

        public static Dictionary<string, object> StartReplay(string path, bool stopOnReload, long entityIdOffset = 0)
        {
            _entityIdOffset = entityIdOffset;
            string full = ResolvePath(path);
            if (string.IsNullOrEmpty(full) || !File.Exists(full))
                throw new ArgumentException($"replay file not found: '{path}'");

            var list = new List<ReplayCommandDto>();
            int skippedPaused = 0;
            int skippedInternal = 0;
            foreach (string raw in File.ReadAllLines(full))
            {
                string line = raw?.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                try
                {
                    var dto = _json.Deserialize<ReplayCommandDto>(line);
                    if (dto == null) continue;
                    // Ignore SetPaused (6) & SetGameSpeed (7) during replay: injecting paused=true stops
                    // OnBeforeLogicTick/advancing, and recorded speed=1 overrides test-harness fast-forward.
                    if (dto.type == (int)NetCommandType.SetPaused || dto.type == (int)NetCommandType.SetGameSpeed)
                    {
                        skippedPaused++;
                        continue;
                    }
                    // Ignore simulation-generated internal lockstep commands (14..19: PickupItem,
                    // SyncEntityIdCounter, SyncPhysicsIterations, SyncCommandCenterState,
                    // ScheduledWorldSpawn, ScheduledBossIntent) — the live simulation already
                    // generates them; re-injecting them causes double world spawns!
                    if (dto.type >= (int)NetCommandType.PickupItem)
                    {
                        skippedInternal++;
                        continue;
                    }
                    list.Add(dto);
                }
                catch (Exception ex)
                {
                    ModLogger.Warn($"[Replay] bad replay line skipped: {ex.Message}");
                }
            }
            if (skippedPaused > 0 || skippedInternal > 0)
                ModLogger.Info($"[Replay] skipped {skippedPaused} pause/speed and {skippedInternal} internal-sync (type>=14) command(s) from {full}.");
            // Stable sort by tick (preserve file order within the same tick).
            var indexed = new List<(ReplayCommandDto dto, int idx)>(list.Count);
            for (int i = 0; i < list.Count; i++) indexed.Add((list[i], i));
            indexed.Sort((a, b) => a.dto.tick != b.dto.tick ? a.dto.tick.CompareTo(b.dto.tick) : a.idx.CompareTo(b.idx));
            for (int i = 0; i < indexed.Count; i++) list[i] = indexed[i].dto;

            lock (_stateLock)
            {
                _replay = list;
                _replayIndex = 0;
                _replayInjected = 0;
                _replayStartGen = LockstepClock.ReloadGeneration;
                _stopOnReload = stopOnReload;
                _replayPath = full;
                _startTick = DXGame.Current?.IAIterationInt ?? 0;
                _lastReplayTick = _startTick;
                _status = list.Count == 0 ? "EMPTY" : "RUNNING";
                _replaying = list.Count > 0;
                ModLogger.Info($"[Replay] started: {list.Count} command(s) from {full} (startTick={_startTick}, stopOnReload={stopOnReload}, reloadGen={_replayStartGen})");
                return StatusLocked();
            }
        }

        public static Dictionary<string, object> StopReplay()
        {
            lock (_stateLock)
            {
                if (_replaying)
                {
                    _replaying = false;
                    _status = "STOPPED_MANUAL";
                    ModLogger.Info($"[Replay] stopped manually at tick {_lastReplayTick} ({_replayInjected} injected, index {_replayIndex}/{_replay?.Count ?? 0})");
                }
                return StatusLocked();
            }
        }

        public static Dictionary<string, object> Status()
        {
            lock (_stateLock) return StatusLocked();
        }

        private static Dictionary<string, object> StatusLocked()
        {
            return new Dictionary<string, object>
            {
                ["recording"] = _recording,
                ["recordCount"] = _recordCount,
                ["recordPath"] = _recordPath ?? string.Empty,
                ["replaying"] = _replaying,
                ["status"] = _status,
                ["injected"] = _replayInjected,
                ["index"] = _replayIndex,
                ["total"] = _replay?.Count ?? 0,
                ["startTick"] = _startTick,
                ["lastTick"] = _lastReplayTick,
                ["currentTick"] = DXGame.Current?.IAIterationInt ?? 0,
                ["nextDueTick"] = (_replay != null && _replayIndex < _replay.Count) ? _replay[_replayIndex].tick : -1,
                ["reloadGeneration"] = LockstepClock.ReloadGeneration,
                ["startReloadGeneration"] = _replayStartGen,
                ["stopOnReload"] = _stopOnReload,
                ["replayPath"] = _replayPath ?? string.Empty
            };
        }

        /// <summary>Peeks the tick of the next unconsumed MayorVoteOrSelect command (without consuming).</summary>
        public static bool TryPeekNextMayorTick(out int tick)
        {
            tick = -1;
            lock (_stateLock)
            {
                if (!_replaying || _replay == null) return false;
                for (int i = _replayIndex; i < _replay.Count; i++)
                {
                    if (_replay[i] != null && _replay[i].type == (int)NetCommandType.MayorVoteOrSelect)
                    {
                        tick = _replay[i].tick;
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// Drains all replay commands whose recorded tick &lt;= targetTick so BroadcastHostTurn
        /// places them into the exact targetTick turn packet (zero tick-shift).
        /// </summary>
        internal static List<NetCommand> DrainDueCommands(int targetTick)
        {
            if (!_replaying) return null;
            if (_stopOnReload && LockstepClock.ReloadGeneration != _replayStartGen)
            {
                lock (_stateLock)
                {
                    _replaying = false;
                    _status = "STOPPED_ON_RELOAD";
                    ModLogger.Warn($"[Replay] STOPPED_ON_RELOAD at turn targetTick {targetTick}: reloadGeneration {_replayStartGen} -> {LockstepClock.ReloadGeneration}, injected={_replayInjected}, index={_replayIndex}/{_replay?.Count ?? 0}. Now idling (no further injection).");
                }
                return null;
            }
            if (CoopSessionManager.IsGameplayInputLocked) return null;

            List<NetCommand> result = null;
            while (true)
            {
                ReplayCommandDto dto;
                lock (_stateLock)
                {
                    if (!_replaying || _replay == null || _replayIndex >= _replay.Count) break;
                    dto = _replay[_replayIndex];
                    if (dto.tick > targetTick) break;
                    _replayIndex++;
                    _lastReplayTick = targetTick;
                }

                try
                {
                    if (dto.type == (int)NetCommandType.SetPaused) continue;
                    if (targetTick - dto.tick > LateToleranceTicks)
                        ModLogger.Warn($"[Replay] LATE by {targetTick - dto.tick} ticks at turn targetTick {targetTick} (recorded tick {dto.tick}).");
                    NetCommand cmd = ToNetCommand(dto, targetTick);
                    if (cmd == null) continue;
                    (result ?? (result = new List<NetCommand>())).Add(cmd);
                    lock (_stateLock) _replayInjected++;
                }
                catch (Exception ex)
                {
                    ModLogger.Warn($"[Replay] drain failed at targetTick {targetTick} (recorded {dto.tick}): {ex.Message}");
                }
            }

            lock (_stateLock)
            {
                if (_replaying && _replay != null && _replayIndex >= _replay.Count)
                {
                    _replaying = false;
                    _status = "COMPLETED";
                    ModLogger.Info($"[Replay] COMPLETED: injected {_replayInjected}/{_replay.Count} command(s) by targetTick {targetTick}.");
                }
            }
            return result;
        }

        /// <summary>Called from the per-logic-tick prefix. Injects due commands (tick-exact).</summary>
        public static void OnBeforeLogicTick(int nextSimTick)
        {
            if (!_replaying) return;
            // In active co-op Host sessions, BroadcastHostTurn pulls commands directly via
            // DrainDueCommands(targetTick) so every command lands on its exact recorded tick.
            if (CoopSessionManager.IsSessionActive && CoopSessionManager.IsInSyncedLevel)
                return;

            // Stop immediately on snapshot reload (the whole point of stopOnReload).
            if (_stopOnReload && LockstepClock.ReloadGeneration != _replayStartGen)
            {
                lock (_stateLock)
                {
                    _replaying = false;
                    _status = "STOPPED_ON_RELOAD";
                    ModLogger.Warn($"[Replay] STOPPED_ON_RELOAD at tick {nextSimTick}: reloadGeneration {_replayStartGen} -> {LockstepClock.ReloadGeneration}, injected={_replayInjected}, index={_replayIndex}/{_replay?.Count ?? 0}. Now idling (no further injection).");
                }
                return;
            }

            // Do not inject while the sync barrier/gameplay lock is up (matches how human input
            // only appears after InputEnabled=true). Keep the queue; ticks keep advancing.
            if (CoopSessionManager.IsGameplayInputLocked) return;

            int normalLead = (CoopSessionManager.IsSessionActive && CoopSessionManager.IsInSyncedLevel)
                ? Math.Max(1, CoopSessionManager.InputDelayTicks)
                : 0;

            while (true)
            {
                ReplayCommandDto dto;
                lock (_stateLock)
                {
                    if (!_replaying || _replay == null || _replayIndex >= _replay.Count) break;
                    dto = _replay[_replayIndex];
                    int lead = dto.type == (int)NetCommandType.MayorVoteOrSelect ? 0 : normalLead;
                    if (nextSimTick + lead < dto.tick) break;
                    _replayIndex++;
                    _lastReplayTick = nextSimTick;
                }

                try
                {
                    int targetTick = dto.tick;
                    if (nextSimTick - dto.tick > LateToleranceTicks)
                    {
                        ModLogger.Warn($"[Replay] LATE by {nextSimTick - dto.tick} ticks at tick {nextSimTick} (recorded tick {dto.tick}); clamping TargetSimTick to {nextSimTick}.");
                        targetTick = nextSimTick;
                    }
                    NetCommand cmd = ToNetCommand(dto, targetTick);
                    if (cmd == null) continue;

                    _injecting = true;
                    try { CommandInterceptor.Dispatch(cmd); }
                    finally { _injecting = false; }

                    lock (_stateLock) _replayInjected++;
                }
                catch (Exception ex)
                {
                    ModLogger.Warn($"[Replay] inject failed at tick {nextSimTick} (recorded {dto.tick}): {ex.Message}");
                }
            }

            lock (_stateLock)
            {
                if (_replaying && _replay != null && _replayIndex >= _replay.Count)
                {
                    _replaying = false;
                    _status = "COMPLETED";
                    ModLogger.Info($"[Replay] COMPLETED: injected {_replayInjected}/{_replay.Count} command(s) by tick {nextSimTick}.");
                }
            }
        }

        // ------------------------------------------------------------------
        // Conversion helpers
        // ------------------------------------------------------------------

        private static ReplayCommandDto ToDto(NetCommand cmd, int tick)
        {
            string[] ids = null;
            if (cmd.ExecutorEntityIds != null && cmd.ExecutorEntityIds.Length > 0)
            {
                ids = new string[cmd.ExecutorEntityIds.Length];
                for (int i = 0; i < ids.Length; i++) ids[i] = cmd.ExecutorEntityIds[i].ToString(CultureInfo.InvariantCulture);
            }
            return new ReplayCommandDto
            {
                tick = cmd.TargetSimTick != 0 ? cmd.TargetSimTick : tick,
                type = (int)cmd.Type,
                playerId = cmd.PlayerId,
                shift = cmd.IsShiftQueued,
                commandId = cmd.CommandId,
                buildingType = cmd.BuildingTypeName ?? string.Empty,
                ids = ids,
                targetId = cmd.TargetEntityId.ToString(CultureInfo.InvariantCulture),
                tx = cmd.TargetPosition.X,
                ty = cmd.TargetPosition.Y,
                sw = cmd.TargetSize.Width,
                sh = cmd.TargetSize.Height,
                ox = cmd.TargetOrigin.X,
                oy = cmd.TargetOrigin.Y,
                bonus = cmd.IsBonusBuilding,
                instant = cmd.InstantBuild,
                slot = cmd.QueueSlotIndex,
                paused = cmd.TargetPausedState,
                speed = cmd.GameSpeed,
                mayorId = cmd.MayorId ?? string.Empty,
                mayorOpt = cmd.MayorOptionIndex,
                mayorFinal = cmd.IsMayorFinalDecision,
                trace = cmd.TraceId
            };
        }

        private static NetCommand ToNetCommand(ReplayCommandDto d, int targetTick)
        {
            ulong[] ids = Array.Empty<ulong>();
            if (d.ids != null && d.ids.Length > 0)
            {
                var tmp = new List<ulong>(d.ids.Length);
                foreach (string s in d.ids)
                    if (ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong id)) tmp.Add(id);
                ids = tmp.ToArray();
            }
            ulong.TryParse(d.targetId, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong targetId);

            if (_entityIdOffset != 0)
            {
                for (int i = 0; i < ids.Length; i++)
                    ids[i] = unchecked((ulong)((long)ids[i] + _entityIdOffset));
                if (targetId != 0UL)
                    targetId = unchecked((ulong)((long)targetId + _entityIdOffset));
            }

            var cmd = new NetCommand
            {
                Type = (NetCommandType)d.type,
                PlayerId = (byte)d.playerId,
                TargetSimTick = targetTick,
                IsShiftQueued = d.shift,
                CommandId = d.commandId,
                BuildingTypeName = d.buildingType ?? string.Empty,
                ExecutorEntityIds = ids,
                TargetEntityId = targetId,
                TargetPosition = new PointF(d.tx, d.ty),
                TargetSize = new SizeF(d.sw, d.sh),
                TargetOrigin = new PointF(d.ox, d.oy),
                IsBonusBuilding = d.bonus,
                InstantBuild = d.instant,
                QueueSlotIndex = (byte)d.slot,
                TargetPausedState = d.paused,
                GameSpeed = d.speed <= 0f ? 1f : d.speed,
                MayorId = d.mayorId ?? string.Empty,
                MayorOptionIndex = (byte)d.mayorOpt,
                IsMayorFinalDecision = d.mayorFinal,
                TraceId = (uint)Math.Max(0, d.trace)
            };

            // Truncated GroupMove: the recorded id list is only the first <=6 anchors. Rebuild the full
            // selection as the N nearest player military units to the anchor cluster (the player
            // always box-selected the nearby army blob; N is known from the original command).
            if (cmd.Type == NetCommandType.GroupMoveOrPatrol && d.nearestCount > 0)
            {
                ulong[] resolved = ResolveNearbyArmy(cmd.TargetPosition, ids, d.nearestCount);
                if (resolved.Length > 0) cmd.ExecutorEntityIds = resolved;
            }

            // PlaceBuilding from logs only carries a short building name (no namespace) and no
            // footprint. Expand the name and restore TargetSize from the building type's CellArea
            // so placement is center-based (ResolveBuildCellArea treats Position as the center when
            // size > 0; with size 0 it would use floor(Position) as the top-left and shift multi-cell
            // buildings by half their footprint).
            if (cmd.Type == NetCommandType.PlaceBuilding && !string.IsNullOrEmpty(cmd.BuildingTypeName))
            {
                Type bt = FindTypeByShortName(cmd.BuildingTypeName);
                if (bt != null)
                {
                    if (cmd.BuildingTypeName.IndexOf('.') < 0) cmd.BuildingTypeName = bt.FullName;
                    if (cmd.TargetSize.Width <= 0f || cmd.TargetSize.Height <= 0f)
                    {
                        try
                        {
                            DXEntityTemplate tmpl = GameBridge.GetEntityTemplateByType(bt);
                            DXEntity te = tmpl?.Entity;
                            if (te != null && te.CellArea.Width > 0 && te.CellArea.Height > 0)
                                cmd.TargetSize = new SizeF(te.CellArea.Width, te.CellArea.Height);
                        }
                        catch { }
                    }
                }
            }

            // Train: command identity (and therefore the trained unit) is encoded in CommandId;
            // log-derived replays instead carry an explicit unitType.
            if (cmd.CommandId == 0 && !string.IsNullOrEmpty(d.unitType))
            {
                try
                {
                    Type ut = FindTypeByShortName(d.unitType);
                    object trainCmd = ut != null ? GameBridge.GetTrainCommandForType(ut) : null;
                    if (trainCmd != null) cmd.CommandId = GameBridge.GetCommandId(trainCmd);
                    else ModLogger.Warn($"[Replay] no Train command for unit '{d.unitType}'");
                }
                catch (Exception ex)
                {
                    ModLogger.Warn($"[Replay] resolve unit '{d.unitType}' failed: {ex.Message}");
                }
            }

            // Fallback for log-derived replays that only know the command type name.
            if (cmd.CommandId == 0 && !string.IsNullOrEmpty(d.commandName))
            {
                try
                {
                    Type t = GameBridge.FindCommandTypeByName(d.commandName) ?? FindTypeByShortName(d.commandName);
                    object inst = t != null ? GameBridge.GetCommandInstanceByType(t) : null;
                    if (inst != null) cmd.CommandId = GameBridge.GetCommandId(inst);
                    else ModLogger.Warn($"[Replay] command type '{d.commandName}' not found");
                }
                catch (Exception ex)
                {
                    ModLogger.Warn($"[Replay] could not resolve command '{d.commandName}': {ex.Message}");
                }
            }

            return cmd;
        }

        /// <summary>
        /// Resolve a truncated group-move selection: the N nearest player military units to the
        /// centroid of the known anchor ids (falls back to the target position if anchors are gone).
        /// </summary>
        private static ulong[] ResolveNearbyArmy(PointF target, ulong[] anchors, int count)
        {
            var game = DXGame.Current;
            if (game?.Entities == null || count <= 0) return Array.Empty<ulong>();

            float sx = 0f, sy = 0f; int n = 0;
            if (anchors != null)
            {
                foreach (ulong id in anchors)
                {
                    DXEntity a = game.GetEntityByID(id);
                    if (a == null || a.Disposed) continue;
                    sx += a.Position.X; sy += a.Position.Y; n++;
                }
            }
            float cx = n > 0 ? sx / n : target.X;
            float cy = n > 0 ? sy / n : target.Y;

            var cand = new List<KeyValuePair<DXEntity, float>>();
            foreach (DXEntity e in game.Entities)
            {
                if (e == null || e.Disposed) continue;
                if ((e.ID & 0x8000000000000000UL) != 0) continue;
                if (!GameBridge.IsPlayerEntity(e)) continue;
                if (GameBridge.IsColonistType(e.GetType())) continue; // never treat civilians as army
                if (!GameBridge.HasComponent(e, GameBridge.TypeCMovable)) continue;
                if (!GameBridge.HasComponent(e, GameBridge.TypeCCommandable)) continue;
                float dx = e.Position.X - cx, dy = e.Position.Y - cy;
                cand.Add(new KeyValuePair<DXEntity, float>(e, dx * dx + dy * dy));
            }
            cand.Sort((a, b) => a.Value.CompareTo(b.Value));

            var result = new List<ulong>(count);
            for (int i = 0; i < cand.Count && result.Count < count; i++)
                result.Add(cand[i].Key.ID);
            ModLogger.Info($"[Replay] GroupMove nearest-{count}: resolved {result.Count} unit(s) around ({cx:F1},{cy:F1}) [candidates={cand.Count}]");
            return result.ToArray();
        }

        private static readonly Dictionary<string, Type> _shortTypeCache = new Dictionary<string, Type>(StringComparer.Ordinal);

        /// <summary>Resolve a type by full name, or by simple name (scan the game assembly).</summary>
        private static Type FindTypeByShortName(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            lock (_shortTypeCache)
            {
                if (_shortTypeCache.TryGetValue(name, out Type cached)) return cached;

                Type found = null;
                var asm = GameBridge.GameAssembly;
                if (asm != null)
                {
                    if (name.IndexOf('.') >= 0)
                    {
                        try { found = asm.GetType(name); } catch { }
                    }
                    if (found == null)
                    {
                        try
                        {
                            foreach (Type t in asm.GetTypes())
                            {
                                if (t != null && string.Equals(t.Name, name, StringComparison.Ordinal)) { found = t; break; }
                            }
                        }
                        catch { }
                    }
                }
                _shortTypeCache[name] = found;
                return found;
            }
        }

        /// <summary>Default per-role/per-process recording filename (relative to TABCoopMod_Logs).</summary>
        public static string BuildDefaultRecordPath(string role)
        {
            string safeRole = string.IsNullOrWhiteSpace(role) ? "peer" : role.Trim();
            int pid = 0;
            try { pid = System.Diagnostics.Process.GetCurrentProcess().Id; } catch { }
            return $"record_{safeRole}_{DateTime.UtcNow:yyyyMMdd_HHmmss}_p{pid}.jsonl";
        }

        private static string ResolvePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (Path.IsPathRooted(path)) return path;
            string dir = ModLogger.LogDirectory;
            return string.IsNullOrEmpty(dir) ? Path.GetFullPath(path) : Path.Combine(dir, path);
        }
    }
}
