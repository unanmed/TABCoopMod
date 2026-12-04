using System;
using System.Reflection;
using System.Text;
using DXVision;
using HarmonyLib;
using TABCoopMod.Core;

namespace TABCoopMod.Determinism
{
    /// <summary>
    /// Debug-only: after a snapshot reload, emit a per-tick state fingerprint for ~30s so two peers'
    /// logs can be diffed by tick to find the first diverging category (zombies / corpses / units /
    /// projectiles / pickables / structures) without repeated test runs.
    /// </summary>
    internal static class ReloadFingerprint
    {
        private const int DefaultTicks = 36000; // 1200s (20 min) @ 30Hz (overridable via TABCOOP_RELOAD_FP_TICKS)
        private const int DetailTicks = 30;    // per-entity (zombie) detail for the first 1s after reload
        private const int SparseUnitDetailInterval = 30; // unit detail every 1s over the whole window
        private const int ProjectileDetailTicks = 300;   // full projectile detail for the first 10s
        private const int TargetLogTicks = 6000;         // log target/path changes for the first ~3.3 min
        private const int TargetSampleInterval = 30;     // sample target/path every 1s
        private static int _remainingTicks;
        private static int _tickIndex;
        private static Type _typeProyectile;
        private static bool _projTypeResolved;
        private static ulong _prevCorpseSum;
        private static int _prevCorpseCount = -1;
        private static readonly System.Collections.Generic.Dictionary<ulong, string> _prevTargetState =
            new System.Collections.Generic.Dictionary<ulong, string>();

        private static bool _movableProbeInit;
        private static Type _cMovableType;
        private static PropertyInfo _pMovableTarget;
        private static PropertyInfo _pMovablePath;
        private static FieldInfo _fMovableGait;
        private static PropertyInfo _pMovableJump;

        private static bool _animProbeInit;
        private static Type _typeCSprite;
        private static PropertyInfo _pSpriteAnimStart;
        private static FieldInfo _fSpriteAnimProgress;
        private static FieldInfo _fCurAnim;
        private static PropertyInfo _pAnimAction;
        private static PropertyInfo _pAnimDuration;
        private static PropertyInfo _pCanBePulled;

        private static bool _animTraceInit;
        private static bool _animTrace;
        private static readonly System.Collections.Generic.HashSet<ulong> _animTraceIds =
            new System.Collections.Generic.HashSet<ulong>();

        private static bool _rawTraceInit;
        private static bool _rawDump;
        private static bool _rawDeep;
        private static System.IO.StreamWriter _rawWriter;
        private static readonly System.Collections.Generic.HashSet<ulong> _rawDumpIds =
            new System.Collections.Generic.HashSet<ulong>();
        private static readonly System.Collections.Generic.Dictionary<ulong, ulong> _prevRawHash =
            new System.Collections.Generic.Dictionary<ulong, ulong>();

        private static bool _pathTrace;
        private static System.IO.StreamWriter _pathWriter;
        private static readonly System.Collections.Generic.Dictionary<ulong, ulong> _prevPathHash =
            new System.Collections.Generic.Dictionary<ulong, ulong>();

        internal static void Start(int ticks = -1)
        {
            if (ticks < 0)
            {
                string env = Environment.GetEnvironmentVariable("TABCOOP_RELOAD_FP_TICKS");
                ticks = int.TryParse(env, out int v) && v > 0 ? v : DefaultTicks;
            }
            _remainingTicks = Math.Max(0, ticks);
            _tickIndex = 0;
            _prevCorpseSum = 0UL;
            _prevCorpseCount = -1;
            _prevTargetState.Clear();
            _prevRawHash.Clear();
            _prevPathHash.Clear();
            if (_remainingTicks <= 0) return;
            var game = DXGame.Current;
            string role = Sync.CoopSessionManager.Transport != null && Sync.CoopSessionManager.Transport.IsHost ? "Host" : "Client";
            ModLogger.Info($"[ReloadFP] BEGIN role={role} tick={game?.IAIterationInt ?? -1} gt={game?.GameTimeInt ?? 0} ticks={_remainingTicks}");
        }

        internal static void OnLogicTick(DXGame game)
        {
            if (_remainingTicks <= 0 || game == null || LockstepClock.LoadingLevel) return;
            _remainingTicks--;
            _tickIndex++;
            EnsureAnimTrace();
            EnsureRawTrace();

            if (!_projTypeResolved)
            {
                _projTypeResolved = true;
                _typeProyectile = GameBridge.GameAssembly?.GetType("ZX.Entities.Proyectile");
            }

            ulong allSum = 0, zSum = 0, cSum = 0, uSum = 0, pSum = 0, kSum = 0, sSum = 0, oSum = 0;
            ulong rawAll = 0, rawZ = 0, rawU = 0, rawS = 0, rawC = 0, rawP = 0, rawK = 0, rawO = 0;
            ulong rawNV = 0, rawNF = 0, rawTG = 0, rawPN = 0, rawPW = 0;
            int allN = 0, zN = 0, cN = 0, uN = 0, pN = 0, kN = 0, sN = 0, oN = 0;
            var projSb = new StringBuilder(256);
            var corpseSb = new StringBuilder(256);
            var uDetail = new StringBuilder(2048);
            var zDetail = new StringBuilder(8192);
            var oDetail = new StringBuilder(1024);
            var animSb = new StringBuilder(2048);
            int animN = 0, animNormalSample = 0;
            bool animTick = _tickIndex <= DetailTicks || (_tickIndex % SparseUnitDetailInterval == 0);

            var list = game.Entities;

            // Order-sensitive fingerprints: FNV over entity/body IDs *in list iteration order*.
            // The category hashes are order-independent sums, so they cannot tell whether the
            // physics/update iteration order diverged (which changes FP accumulation order).
            ulong ordE = 14695981039346656037UL;
            ulong ordB = 14695981039346656037UL;
            var bodiesForOrder = DXPhysicWorld.Bodies;
            if (bodiesForOrder != null)
            {
                for (int bi = 0; bi < bodiesForOrder.Count; bi++)
                {
                    var body = bodiesForOrder[bi];
                    ulong bid = body?.GameEntity?.ID ?? 0UL;
                    if ((bid & 0x8000000000000000UL) != 0UL) continue;
                    ordB ^= bid; ordB *= 1099511628211UL;
                }
            }

            if (list != null)
            {
                foreach (var e in list)
                {
                    if (e == null || e.Disposed) continue;
                    if ((e.ID & 0x8000000000000000UL) != 0UL) continue; // local UI/VFX
                    ordE ^= e.ID; ordE *= 1099511628211UL;

                    bool isZombie = GameBridge.IsZombieType(e.GetType());
                    bool isStructure = GameBridge.IsStructureType(e.GetType());
                    bool isPick = GameBridge.TypePickableItem != null && GameBridge.TypePickableItem.IsInstanceOfType(e);
                    bool isProj = IsProjectile(e);
                    bool isCorpse = false;
                    if (isZombie)
                    {
                        int life = GameBridge.GetLifeValue(e);
                        isCorpse = life <= 0;
                    }
                    bool isUnit = !isZombie && !isStructure && !isPick && !isProj && GameBridge.IsPlayerEntity(e);

                    // Bit-exact (raw float32) position/velocity fingerprint (no rounding). Any ULP-level
                    // divergence changes rawAll/rawZ/rawU, revealing the exact first divergent tick before
                    // the 1e-3 / 1-256 quantization in [ReloadFP] z and the packed position snapshot hides it.
                    {
                        uint px, py, ppx, ppy, vx, vy;
                        ulong rh = RawStateHash(e, out px, out py, out ppx, out ppy, out vx, out vy);
                        ulong rb = Mix(rh);
                        rawAll += rb;
                        if (isZombie) rawZ += rb;
                        if (isUnit) rawU += rb;
                        if (isCorpse) rawC += rb;
                        if (isProj) rawP += rb;
                        if (isPick) rawK += rb;
                        if (isStructure) rawS += rb;
                        if (!isZombie && !isUnit && !isProj && !isPick && !isStructure) rawO += rb;

                        if (_rawDeep && isZombie)
                        {
                            var nb = e.Body;
                            if (nb != null && LockstepClock.NativePhysicsDirectAccessor.IsEnabled && nb.Handle != IntPtr.Zero)
                            {
                                try { var nv = LockstepClock.NativePhysicsDirectAccessor.ReadVel(nb.Handle); rawNV += Mix(((ulong)FBits(nv.X) << 32) | (uint)FBits(nv.Y)); } catch { }
                                try { var ff = LockstepClock.NativePhysicsDirectAccessor.ReadForce(nb.Handle); rawNF += Mix(((ulong)FBits(ff.X) << 32) | (uint)FBits(ff.Y)); } catch { }
                            }
                            EnsureMovableProbe();
                            var comps2 = e.Components;
                            if (comps2 != null && _cMovableType != null)
                            {
                                for (int ci = 0; ci < comps2.Count; ci++)
                                {
                                    var mc = comps2[ci];
                                    if (mc == null || !_cMovableType.IsInstanceOfType(mc)) continue;
                                    ulong tgb = 0UL; bool hasT = false;
                                    if (_pMovableTarget != null) { try { object tv = _pMovableTarget.GetValue(mc); if (tv is System.Drawing.PointF tp) { hasT = true; tgb = ((ulong)FBits(tp.X) << 32) | (uint)FBits(tp.Y); } } catch { } }
                                    int pc = 0; ulong pw = 0UL;
                                    if (_pMovablePath != null) { try { object pv = _pMovablePath.GetValue(mc); if (pv is System.Collections.ICollection col) { pc = col.Count; int pi = 0; foreach (object po in col) { if (po is System.Drawing.Point ppt) pw += Mix(((ulong)(uint)ppt.X << 32) | (uint)ppt.Y); if (++pi >= 256) break; } } } catch { } }
                                    rawTG += Mix(hasT ? (tgb | (1UL << 63)) : 0UL);
                                    rawPN += Mix((ulong)(uint)pc);
                                    rawPW += Mix(pw ^ (ulong)(uint)pc);
                                    if (_pathTrace && _pathWriter != null)
                                    {
                                        ulong cur = pw ^ ((ulong)(uint)pc << 1);
                                        if (!_prevPathHash.TryGetValue(e.ID, out ulong prevP) || prevP != cur)
                                        {
                                            _prevPathHash[e.ID] = cur;
                                            try { _pathWriter.Write(game.IAIterationInt); _pathWriter.Write(' '); _pathWriter.Write(e.ID); _pathWriter.Write(' '); _pathWriter.Write(pc); _pathWriter.Write(' '); _pathWriter.Write(cur.ToString("X16")); _pathWriter.Write('\n'); } catch { }
                                        }
                                    }
                                    break;
                                }
                            }
                        }

                        if (_rawDump && (isZombie || isUnit) && (_rawDumpIds.Count == 0 || _rawDumpIds.Contains(e.ID)))
                        {
                            bool changed = !_prevRawHash.TryGetValue(e.ID, out ulong prev) || prev != rh;
                            _prevRawHash[e.ID] = rh;
                            if (changed && _rawWriter != null)
                                AppendRawState(_rawWriter, e, game.IAIterationInt, isZombie, px, py, ppx, ppy, vx, vy);
                        }
                    }

                    if ((isZombie || isUnit) && _tickIndex <= TargetLogTicks && (_tickIndex % TargetSampleInterval == 0)
                        && TryReadTarget(e, out string tgtDesc, out string tgtPacked))
                    {
                        if (!_prevTargetState.TryGetValue(e.ID, out string prevTgt) || prevTgt != tgtPacked)
                        {
                            _prevTargetState[e.ID] = tgtPacked;
                            ModLogger.Info($"[ReloadFP-TGT] t={game.IAIterationInt} id={e.ID} Type={e.GetType().Name} pos={F2(e.Position.X)},{F2(e.Position.Y)} {tgtDesc}");
                        }
                    }

                    bool detailed = _tickIndex <= DetailTicks;
                    bool sparseUnit = detailed || (_tickIndex % SparseUnitDetailInterval == 0);
                    if (isUnit && sparseUnit) AppendDetail(uDetail, e, false, full: true);
                    else if (isZombie && detailed) AppendDetail(zDetail, e, isCorpse, full: false);

                    if (_animTrace && (isZombie || isUnit) &&
                        ((_animTraceIds.Count > 0 && _animTraceIds.Contains(e.ID)) ||
                         (_animTraceIds.Count == 0 && IsAnimActive(e))))
                    {
                        if (animN < 600)
                        {
                            AppendAnim(animSb, e, e.GetType() == GameBridge.TypeZombieHarpy || e.GetType() == GameBridge.TypeZombieVenom);
                            animN++;
                        }
                    }
                    else if (isZombie && animTick)
                    {
                        bool special = e.GetType() == GameBridge.TypeZombieHarpy || e.GetType() == GameBridge.TypeZombieVenom;
                        if (special || animNormalSample < 5)
                        {
                            if (!special) animNormalSample++;
                            AppendAnim(animSb, e, special);
                            animN++;
                        }
                    }

                    ulong h = HashEntity(e, isProj);
                    allSum += h; allN++;

                    if (isProj)
                    {
                        pSum += h; pN++;
                        if (pN <= 200) AppendProj(projSb, e);
                    }
                    else if (isCorpse)
                    {
                        cSum += h; cN++;
                        if (cN <= 256) corpseSb.Append(e.ID).Append(':').Append(F2(e.Position.X)).Append(',').Append(F2(e.Position.Y)).Append(';');
                    }
                    else if (isZombie) { zSum += h; zN++; }
                    else if (isUnit) { uSum += h; uN++; }
                    else if (isPick) { kSum += h; kN++; }
                    else if (isStructure) { sSum += h; sN++; }
                    else { oSum += h; oN++; if (detailed && oN <= 256) AppendOther(oDetail, e); }
                }
            }

            ModLogger.Info($"[ReloadFP] t={game.IAIterationInt} i={_tickIndex} gt={game.GameTimeInt} all={allN}/{allSum:X16} z={zN}/{zSum:X16} c={cN}/{cSum:X16} u={uN}/{uSum:X16} p={pN}/{pSum:X16} k={kN}/{kSum:X16} s={sN}/{sSum:X16} o={oN}/{oSum:X16} rngS={LockstepClock.SyncedRngFingerprint:X16} rngA={LockstepClock.AuxRngFingerprint:X16} rngR={LockstepClock.RenderRngFingerprint:X16} rngSc={LockstepClock.SyncedSceneRngFingerprint:X16} ordE={ordE:X16} ordB={ordB:X16} dyn={LockstepClock.SyncedDynamicBodyCount} mod={LockstepClock.SyncedModifiedBodyCount} dorm={ZombieSimulationLodManager.LastTickDormantZombieCount} iter={AdaptivePhysicsStepPatch.CurrentIterations} async={(DeterministicSandboxPatches.IsAsyncTickInFlight ? 1 : 0)} rawA={rawAll:X16} rawZ={rawZ:X16} rawU={rawU:X16} rawS={rawS:X16} rawC={rawC:X16} rawP={rawP:X16} rawK={rawK:X16} rawO={rawO:X16} rawNV={rawNV:X16} rawNF={rawNF:X16} rawTG={rawTG:X16} rawPN={rawPN:X16} rawPW={rawPW:X16} seedC={DXRandomCtorPatch.SyncedSeedCounter} seedN={DXRandomCtorPatch.NonSimSeedCounter}");
            if (_pathTrace && _pathWriter != null) { try { _pathWriter.Flush(); } catch { } }

            if (_tickIndex <= DetailTicks || (_tickIndex % SparseUnitDetailInterval == 0))
                ModLogger.Info($"[ReloadFP-U] t={game.IAIterationInt} n={uN} {uDetail}");

            if (_tickIndex <= DetailTicks)
            {
                ModLogger.Info($"[ReloadFP-Z] t={game.IAIterationInt} n={zN + cN} {zDetail}");
                if (oN > 0)
                    ModLogger.Info($"[ReloadFP-O] t={game.IAIterationInt} n={oN} {oDetail}");
            }

            if ((animTick || _animTrace) && animN > 0)
                ModLogger.Info($"[ReloadFP-ANIM] t={game.IAIterationInt} n={animN}{(_animTrace ? " trace=1" : "")} {animSb}");

            if (pN > 0 && _tickIndex <= ProjectileDetailTicks)
                ModLogger.Info($"[ReloadFP-Proj] t={game.IAIterationInt} n={pN} {projSb}");

            if (cN != _prevCorpseCount || cSum != _prevCorpseSum)
            {
                _prevCorpseCount = cN;
                _prevCorpseSum = cSum;
                if (cN > 0)
                    ModLogger.Info($"[ReloadFP-Corpse] t={game.IAIterationInt} n={cN} {corpseSb}");
            }
        }

        private static void AppendProj(StringBuilder sb, DXEntity e)
        {
            float vx = 0f, vy = 0f;
            var b = e.Body;
            if (b != null) { vx = b.Velocity.X; vy = b.Velocity.Y; }
            sb.Append(e.ID).Append(':').Append(F2(e.Position.X)).Append(',').Append(F2(e.Position.Y))
              .Append(':').Append(F2(vx)).Append(',').Append(F2(vy)).Append(';');
        }

        internal static bool IsActive => _remainingTicks > 0;
        private static bool RoamLogActive => _remainingTicks > 0 && _tickIndex <= 9000;

        internal static void LogRoam(DXEntity owner, System.Drawing.PointF? tgt)
        {
            if (!RoamLogActive || owner == null) return;
            float nvx = 0f, nvy = 0f;
            var b = owner.Body;
            if (b != null)
            {
                if (LockstepClock.NativePhysicsDirectAccessor.IsEnabled && b.Handle != IntPtr.Zero)
                {
                    var nv = LockstepClock.NativePhysicsDirectAccessor.ReadVel(b.Handle);
                    nvx = nv.X; nvy = nv.Y;
                }
                else { nvx = b.Velocity.X; nvy = b.Velocity.Y; }
            }
            float v2 = nvx * nvx + nvy * nvy;
            int bt = v2 < 0.0025f ? 1 : 0;
            string tg = tgt.HasValue ? (F2(tgt.Value.X) + "," + F2(tgt.Value.Y)) : "-";
            ModLogger.Info($"[ReloadFP-ROAM] t={DXGame.Current?.IAIterationInt ?? -1} id={owner.ID} Type={owner.GetType().Name} pos={F2(owner.Position.X)},{F2(owner.Position.Y)} v2={F2(v2)} bt={bt} tgt={tg}");
        }

        private static bool TryReadTarget(DXEntity e, out string desc, out string packed)
        {
            desc = string.Empty;
            packed = string.Empty;
            if (e == null) return false;
            EnsureMovableProbe();
            var comps = e.Components;
            if (comps == null || _cMovableType == null) return false;
            for (int i = 0; i < comps.Count; i++)
            {
                var c = comps[i];
                if (c == null || !_cMovableType.IsInstanceOfType(c)) continue;
                object tv = _pMovableTarget?.GetValue(c);
                bool has = tv is System.Drawing.PointF;
                float tx = 0f, ty = 0f;
                if (has) { var p = (System.Drawing.PointF)tv; tx = p.X; ty = p.Y; }
                object pv = _pMovablePath?.GetValue(c);
                int pn = 0;
                int hx = -1, hy = -1;
                if (pv is System.Collections.IList list)
                {
                    pn = list.Count;
                    if (pn > 0 && list[0] is System.Drawing.Point hp) { hx = hp.X; hy = hp.Y; }
                }
                desc = $"tgt={(has ? F2(tx) + "," + F2(ty) : "-")} pn={pn} head={(hx >= 0 ? hx + "," + hy : "-")}";
                packed = $"{(has ? 1 : 0)}|{tx:F2}|{ty:F2}|{pn}|{hx}|{hy}";
                return true;
            }
            return false;
        }

        /// <summary>
        /// Read-only onset diagnostic: dump the drifting entity's sub-state (native velocity/force,
        /// rest/sleep/idle flags, CMovable target/path) so two peers' logs can be compared to see
        /// which sub-state diverges first (position is only the result).
        /// </summary>
        internal static void LogEntityStateOnset(string role, DXEntity e, int tick, string tag)
        {
            if (e == null) return;
            try
            {
                var sb = new StringBuilder(320);
                sb.Append("[OnsetState] role=").Append(role)
                  .Append(" tag=").Append(tag)
                  .Append(" tick=").Append(tick)
                  .Append(" id=").Append(e.ID)
                  .Append(" type=").Append(e.GetType().Name)
                  .Append(" pos=").Append(e.Position.X.ToString("F3")).Append(',').Append(e.Position.Y.ToString("F3"))
                  .Append(" physDis=").Append(e.PhysicsDisabled ? 1 : 0);

                var body = e.Body;
                IntPtr h = body != null ? body.Handle : IntPtr.Zero;
                if (h != IntPtr.Zero && LockstepClock.NativePhysicsDirectAccessor.IsEnabled)
                {
                    var v = LockstepClock.NativePhysicsDirectAccessor.ReadVel(h);
                    var f = LockstepClock.NativePhysicsDirectAccessor.ReadForce(h);
                    float idle = LockstepClock.NativePhysicsDirectAccessor.ReadIdleTime(h);
                    bool sleeping = LockstepClock.NativePhysicsDirectAccessor.IsBodySleeping(h);
                    float v2 = v.X * v.X + v.Y * v.Y;
                    sb.Append(" vel=").Append(v.X.ToString("F4")).Append(',').Append(v.Y.ToString("F4"))
                      .Append(" v2=").Append(v2.ToString("F5"))
                      .Append(" atRest=").Append(v2 < 0.0025f ? 1 : 0)
                      .Append(" force=").Append(f.X.ToString("F4")).Append(',').Append(f.Y.ToString("F4"))
                      .Append(" idle=").Append(idle.ToString("F3"))
                      .Append(" sleeping=").Append(sleeping ? 1 : 0);
                }

                try { if (TryReadTarget(e, out string tgtDesc, out _)) sb.Append(' ').Append(tgtDesc); } catch { }

                ModLogger.Info(sb.ToString());
            }
            catch { }
        }

        private static void EnsureRawTrace()
        {
            if (_rawTraceInit) return;
            _rawTraceInit = true;
            string env = Environment.GetEnvironmentVariable("TABCOOP_RAW_DUMP");
            _rawDump = env == "1" || string.Equals(env, "true", StringComparison.OrdinalIgnoreCase);
            _rawDeep = string.Equals(Environment.GetEnvironmentVariable("TABCOOP_RAW_DEEP"), "1", StringComparison.Ordinal);
            _pathTrace = string.Equals(Environment.GetEnvironmentVariable("TABCOOP_PATH_TRACE"), "1", StringComparison.Ordinal);
            if (_pathTrace)
            {
                try
                {
                    string role = Sync.CoopSessionManager.Transport != null && Sync.CoopSessionManager.Transport.IsHost ? "Host" : "Client";
                    _pathWriter = new System.IO.StreamWriter(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TABCoopMod.pathtrace_" + role + ".log"), false);
                    _pathWriter.AutoFlush = false;
                }
                catch { _pathWriter = null; }
            }
            string ids = Environment.GetEnvironmentVariable("TABCOOP_RAW_DUMP_IDS");
            if (!string.IsNullOrEmpty(ids))
                foreach (string s in ids.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    if (ulong.TryParse(s.Trim(), out ulong id)) _rawDumpIds.Add(id);
            if (_rawDump)
            {
                try
                {
                    string role = Sync.CoopSessionManager.Transport != null && Sync.CoopSessionManager.Transport.IsHost ? "Host" : "Client";
                    string path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TABCoopMod.rawdump_" + role + ".log");
                    _rawWriter = new System.IO.StreamWriter(path, false);
                    _rawWriter.AutoFlush = true;
                }
                catch { _rawWriter = null; }
            }
        }

        private static ulong RawStateHash(DXEntity e, out uint px, out uint py, out uint ppx, out uint ppy, out uint vx, out uint vy)
        {
            px = (uint)FBits(e.Position.X);
            py = (uint)FBits(e.Position.Y);
            var b = e.Body;
            ppx = b != null ? (uint)FBits(b.PhysicPosition.X) : 0u;
            ppy = b != null ? (uint)FBits(b.PhysicPosition.Y) : 0u;
            vx = b != null ? (uint)FBits(b.Velocity.X) : 0u;
            vy = b != null ? (uint)FBits(b.Velocity.Y) : 0u;
            ulong h = 14695981039346656037UL;
            h = (h ^ px) * 1099511628211UL;
            h = (h ^ py) * 1099511628211UL;
            h = (h ^ ppx) * 1099511628211UL;
            h = (h ^ ppy) * 1099511628211UL;
            h = (h ^ vx) * 1099511628211UL;
            h = (h ^ vy) * 1099511628211UL;
            return h;
        }

        private static void AppendRawState(System.IO.TextWriter w, DXEntity e, int tick, bool isZombie,
            uint px, uint py, uint ppx, uint ppy, uint vx, uint vy)
        {
            float nvx = 0f, nvy = 0f, fxx = 0f, fyy = 0f, idle = 0f;
            bool slp = false;
            var b = e.Body;
            if (b != null && LockstepClock.NativePhysicsDirectAccessor.IsEnabled && b.Handle != IntPtr.Zero)
            {
                try
                {
                    var nv = LockstepClock.NativePhysicsDirectAccessor.ReadVel(b.Handle); nvx = nv.X; nvy = nv.Y;
                    var ff = LockstepClock.NativePhysicsDirectAccessor.ReadForce(b.Handle); fxx = ff.X; fyy = ff.Y;
                    idle = LockstepClock.NativePhysicsDirectAccessor.ReadIdleTime(b.Handle);
                    slp = LockstepClock.NativePhysicsDirectAccessor.IsBodySleeping(b.Handle);
                }
                catch { }
            }
            float gait = 0f; int pn = 0; bool hasTgt = false; uint txb = 0, tyb = 0;
            int animStart = 0; float animProg = 0f; string animAction = "-"; int animDur = 0;
            var comps = e.Components;
            EnsureMovableProbe(); EnsureAnimProbe();
            if (comps != null)
            {
                for (int i = 0; i < comps.Count; i++)
                {
                    var c = comps[i];
                    if (c == null) continue;
                    if (_cMovableType != null && _cMovableType.IsInstanceOfType(c))
                    {
                        if (_fMovableGait != null) { try { object gv = _fMovableGait.GetValue(c); if (gv is float gf) gait = gf; } catch { } }
                        if (_pMovableTarget != null) { try { object tv = _pMovableTarget.GetValue(c); if (tv is System.Drawing.PointF tp) { hasTgt = true; txb = (uint)FBits(tp.X); tyb = (uint)FBits(tp.Y); } } catch { } }
                        if (_pMovablePath != null) { try { object pv = _pMovablePath.GetValue(c); pn = pv is System.Collections.ICollection col ? col.Count : 0; } catch { } }
                    }
                    else if (_typeCSprite != null && _typeCSprite.IsInstanceOfType(c))
                    {
                        try
                        {
                            if (_pSpriteAnimStart != null) animStart = (int)_pSpriteAnimStart.GetValue(c);
                            if (_fSpriteAnimProgress != null) animProg = (float)_fSpriteAnimProgress.GetValue(c);
                            if (_fCurAnim != null)
                            {
                                object ao = _fCurAnim.GetValue(c);
                                if (ao != null)
                                {
                                    if (_pAnimAction != null) animAction = _pAnimAction.GetValue(ao)?.ToString() ?? "-";
                                    if (_pAnimDuration != null) { object dv = _pAnimDuration.GetValue(ao); if (dv != null) animDur = Convert.ToInt32(dv); }
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            float v2 = nvx * nvx + nvy * nvy;
            int life = 0;
            try { life = GameBridge.GetLifeValue(e); } catch { }
            var sb = new StringBuilder(360);
            sb.Append("t=").Append(tick).Append(" id=").Append(e.ID).Append(' ').Append(e.GetType().Name)
              .Append(" z=").Append(isZombie ? 1 : 0)
              .Append(" p=").Append(px.ToString("X8")).Append(',').Append(py.ToString("X8"))
              .Append(" pp=").Append(ppx.ToString("X8")).Append(',').Append(ppy.ToString("X8"))
              .Append(" v=").Append(vx.ToString("X8")).Append(',').Append(vy.ToString("X8"))
              .Append(" nv=").Append(FBits(nvx).ToString("X8")).Append(',').Append(FBits(nvy).ToString("X8"))
              .Append(" f=").Append(FBits(fxx).ToString("X8")).Append(',').Append(FBits(fyy).ToString("X8"))
              .Append(" idle=").Append(F3(idle)).Append(" slp=").Append(slp ? 1 : 0)
              .Append(" rest=").Append(v2 < 0.0025f ? 1 : 0).Append(" pd=").Append(e.PhysicsDisabled ? 1 : 0)
              .Append(" g=").Append(F3(gait))
              .Append(" tg=").Append(hasTgt ? txb.ToString("X8") + "," + tyb.ToString("X8") : "-").Append(" pn=").Append(pn)
              .Append(" as=").Append(animStart).Append(" aa=").Append(animAction).Append('/').Append(animDur)
              .Append(" ap=").Append(FBits(animProg).ToString("X8"))
              .Append(" life=").Append(life);
            w.WriteLine(sb.ToString());
        }

        private static void EnsureAnimProbe()
        {
            if (_animProbeInit) return;
            _animProbeInit = true;
            _typeCSprite = GameBridge.GameAssembly?.GetType("ZX.Components.CSprite");
            if (_typeCSprite != null)
            {
                const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                _pSpriteAnimStart = _typeCSprite.GetProperty("TimeAnimationStart", F);
                _fSpriteAnimProgress = _typeCSprite.GetField("#=zbBN4HvXVWuDv", F);
                _fCurAnim = _typeCSprite.GetField("#=za7pUzvqbWjrs", F);
                _pCanBePulled = _typeCSprite.GetProperty("CanBePulled", F);
                Type tAnim = _fCurAnim?.FieldType;
                if (tAnim != null)
                {
                    _pAnimAction = tAnim.GetProperty("Action", F);
                    _pAnimDuration = tAnim.GetProperty("Duration", F);
                }
            }
        }

        private static void EnsureAnimTrace()
        {
            if (_animTraceInit) return;
            _animTraceInit = true;
            string env = Environment.GetEnvironmentVariable("TABCOOP_ANIM_TRACE");
            _animTrace = env == "1" || string.Equals(env, "true", StringComparison.OrdinalIgnoreCase);
            string ids = Environment.GetEnvironmentVariable("TABCOOP_ANIM_TRACE_IDS");
            if (!string.IsNullOrEmpty(ids))
            {
                foreach (string s in ids.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    if (ulong.TryParse(s.Trim(), out ulong id)) _animTraceIds.Add(id);
            }
        }

        private static bool IsAnimActive(DXEntity e)
        {
            var comps = e.Components;
            if (comps == null) return false;
            EnsureMovableProbe();
            if (_cMovableType == null) return false;
            for (int i = 0; i < comps.Count; i++)
            {
                var c = comps[i];
                if (c == null || !_cMovableType.IsInstanceOfType(c)) continue;
                if (_fMovableGait != null)
                {
                    try { object g = _fMovableGait.GetValue(c); if (g is float gf && gf > 0f) return true; } catch { }
                }
                if (_pMovableJump != null)
                {
                    try { object j = _pMovableJump.GetValue(c); if (j is System.Drawing.PointF) return true; } catch { }
                }
                return false;
            }
            return false;
        }

        private static void AppendAnim(StringBuilder sb, DXEntity e, bool special)
        {
            float nvx = 0f, nvy = 0f;
            var b = e.Body;
            if (b != null)
            {
                if (LockstepClock.NativePhysicsDirectAccessor.IsEnabled && b.Handle != IntPtr.Zero)
                {
                    var nv = LockstepClock.NativePhysicsDirectAccessor.ReadVel(b.Handle);
                    nvx = nv.X; nvy = nv.Y;
                }
                else { nvx = b.Velocity.X; nvy = b.Velocity.Y; }
            }
            int animStart = 0;
            float animProg = 0f;
            bool found = false;
            bool canPulled = false;
            string animAction = "-";
            int animDur = 0;
            float gait = 0f;
            bool hasJump = false;
            float jumpx = 0f, jumpy = 0f;
            EnsureAnimProbe();
            var comps = e.Components;
            if (comps != null && _typeCSprite != null)
            {
                for (int i = 0; i < comps.Count; i++)
                {
                    var comp = comps[i];
                    if (comp == null || !_typeCSprite.IsInstanceOfType(comp)) continue;
                    try
                    {
                        if (_pSpriteAnimStart != null) animStart = (int)_pSpriteAnimStart.GetValue(comp);
                        if (_fSpriteAnimProgress != null) animProg = (float)_fSpriteAnimProgress.GetValue(comp);
                        if (_pCanBePulled != null) { object cpv = _pCanBePulled.GetValue(comp); canPulled = cpv is bool cpb && cpb; }
                        if (_fCurAnim != null)
                        {
                            object animObj = _fCurAnim.GetValue(comp);
                            if (animObj != null)
                            {
                                if (_pAnimAction != null) animAction = _pAnimAction.GetValue(animObj)?.ToString() ?? "-";
                                if (_pAnimDuration != null) { object dv = _pAnimDuration.GetValue(animObj); if (dv != null) animDur = Convert.ToInt32(dv); }
                            }
                        }
                        found = true;
                    }
                    catch { }
                    break;
                }
            }
            float v2 = nvx * nvx + nvy * nvy;
            int bt = v2 < 0.0025f ? 1 : 0;
            bool hasTgt = false;
            float tgtx = 0f, tgty = 0f;
            int pn = -1;
            EnsureMovableProbe();
            if (comps != null && _cMovableType != null)
            {
                for (int i = 0; i < comps.Count; i++)
                {
                    var mc = comps[i];
                    if (mc == null || !_cMovableType.IsInstanceOfType(mc)) continue;
                    object tv = _pMovableTarget?.GetValue(mc);
                    if (tv is System.Drawing.PointF ptp) { tgtx = ptp.X; tgty = ptp.Y; hasTgt = true; }
                    object pv = _pMovablePath?.GetValue(mc);
                    pn = pv is System.Collections.ICollection col ? col.Count : 0;
                    if (_fMovableGait != null) { object gv = _fMovableGait.GetValue(mc); if (gv is float gf) gait = gf; }
                    if (_pMovableJump != null) { object jv = _pMovableJump.GetValue(mc); if (jv is System.Drawing.PointF jp) { hasJump = true; jumpx = jp.X; jumpy = jp.Y; } }
                    break;
                }
            }
            if (special) sb.Append('*');
            sb.Append(e.ID).Append(':').Append(e.GetType().Name).Append(':').Append(F2(e.Position.X)).Append(',').Append(F2(e.Position.Y))
              .Append(":nv=").Append(F2(nvx)).Append(',').Append(F2(nvy))
              .Append(":v2=").Append(F2(v2)).Append(":bt=").Append(bt)
              .Append(":as=").Append(animStart).Append(":ap=").Append(F2(animProg))
              .Append(":aa=").Append(animAction).Append('/').Append(animDur)
              .Append(":cp=").Append(canPulled ? 1 : 0)
              .Append(":g=").Append(F2(gait))
              .Append(hasJump ? ":jd=" + F2(jumpx) + "," + F2(jumpy) : ":jd=-");
            if (hasTgt) sb.Append(":tgt=").Append(F2(tgtx)).Append(',').Append(F2(tgty));
            else sb.Append(":tgt=-");
            sb.Append(":pn=").Append(pn);
            if (!found) sb.Append(":nosprite");
            sb.Append(';');
        }

        private static void AppendOther(StringBuilder sb, DXEntity e)
        {
            string team = string.Empty;
            try
            {
                var p = e.GetType().GetProperty("Team", BindingFlags.Public | BindingFlags.Instance);
                team = p?.GetValue(e)?.ToString() ?? string.Empty;
            }
            catch { }
            sb.Append(e.ID).Append(':').Append(e.GetType().Name).Append(':')
              .Append(F2(e.Position.X)).Append(',').Append(F2(e.Position.Y)).Append(':').Append(team).Append(';');
        }

        private static void AppendDetail(StringBuilder sb, DXEntity e, bool dead, bool full)
        {
            float mvx = 0f, mvy = 0f, nvx = 0f, nvy = 0f;
            var b = e.Body;
            if (b != null)
            {
                mvx = b.Velocity.X; mvy = b.Velocity.Y;
                if (LockstepClock.NativePhysicsDirectAccessor.IsEnabled && b.Handle != IntPtr.Zero)
                {
                    var nv = LockstepClock.NativePhysicsDirectAccessor.ReadVel(b.Handle);
                    nvx = nv.X; nvy = nv.Y;
                }
            }
            if (dead) sb.Append('d');
            sb.Append(e.ID).Append(':').Append(e.GetType().Name).Append(':')
              .Append(F2(e.Position.X)).Append(',').Append(F2(e.Position.Y))
              .Append(":mv=").Append(F2(mvx)).Append(',').Append(F2(mvy))
              .Append(":nv=").Append(F2(nvx)).Append(',').Append(F2(nvy));
            if (full && b != null)
            {
                sb.Append(":pc=").Append(F2(b.PositionComputed.X)).Append(',').Append(F2(b.PositionComputed.Y))
                  .Append(":lpc=").Append(F2(b.LastPositionComputed.X)).Append(',').Append(F2(b.LastPositionComputed.Y))
                  .Append(":pp=").Append(F2(b.PhysicPosition.X)).Append(',').Append(F2(b.PhysicPosition.Y));
                try
                {
                    EnsureMovableProbe();
                    var comps = e.Components;
                    if (comps != null && _cMovableType != null)
                    {
                        for (int i = 0; i < comps.Count; i++)
                        {
                            var comp = comps[i];
                            if (comp == null || !_cMovableType.IsInstanceOfType(comp)) continue;
                            object tv = _pMovableTarget?.GetValue(comp);
                            if (tv is System.Drawing.PointF ptp) sb.Append(":tgt=").Append(F2(ptp.X)).Append(',').Append(F2(ptp.Y));
                            else sb.Append(":tgt=-");
                            object pv = _pMovablePath?.GetValue(comp);
                            if (pv is System.Collections.ICollection col) sb.Append(":pn=").Append(col.Count);
                            else sb.Append(":pn=-");
                            break;
                        }
                    }
                }
                catch { }
            }
            sb.Append(';');
        }

        private static void EnsureMovableProbe()
        {
            if (_movableProbeInit) return;
            _movableProbeInit = true;
            _cMovableType = GameBridge.TypeCMovable;
            if (_cMovableType != null)
            {
                _pMovableTarget = _cMovableType.GetProperty("TargetPosition", BindingFlags.Public | BindingFlags.Instance);
                _pMovablePath = _cMovableType.GetProperty("Path", BindingFlags.Public | BindingFlags.Instance);
                _fMovableGait = _cMovableType.GetField("#=z0l82Y9z76YJp58yPhQ==", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                _pMovableJump = _cMovableType.GetProperty("JumpDestiny", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            }
        }

        private static bool IsProjectile(DXEntity e)
        {
            if (_typeProyectile != null && _typeProyectile.IsInstanceOfType(e)) return true;
            string n = e.GetType().Name;
            return n.IndexOf("Proyectile", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("Projectile", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static ulong HashEntity(DXEntity e, bool includeVel)
        {
            int x = (int)Math.Round(e.Position.X * 1000.0);
            int y = (int)Math.Round(e.Position.Y * 1000.0);
            ulong h = Mix(e.ID ^ ((ulong)(uint)x << 32) ^ (uint)y);
            if (includeVel)
            {
                var b = e.Body;
                if (b != null)
                {
                    int vx = (int)Math.Round(b.Velocity.X * 1000.0);
                    int vy = (int)Math.Round(b.Velocity.Y * 1000.0);
                    h = Mix(h ^ ((ulong)(uint)vx << 32) ^ (uint)vy);
                }
            }
            return h;
        }

        private static ulong Mix(ulong z)
        {
            z += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        private static string F2(float v) => v.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
        private static string F3(float v) => v.ToString("F3", System.Globalization.CultureInfo.InvariantCulture);
        private static unsafe uint FBits(float v) => *(uint*)&v;
    }

    /// <summary>
    /// Debug-only: log every roaming-cell pick (ZXBehaviour's PickRoamingCell OnOpen) with tick,
    /// owner id/type/pos, native speedﾂｲ/at-rest, and the chosen target cell. Confirms whether the
    /// same zombie picks a roam cell on different ticks / with a different target across peers.
    /// </summary>
    [HarmonyPatch]
    internal static class ReloadFingerprintRoamPatch
    {
        private static MethodBase TargetMethod()
        {
            var tBeh = GameBridge.GameAssembly?.GetType(ObfuscatedSymbols.Type_ZXBehaviour);
            if (tBeh == null) return null;
            var fRoam = tBeh.GetField(ObfuscatedSymbols.Field_ZXBehaviour_PickRoamingCell,
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            object nRoam = fRoam?.GetValue(null);
            var dOpen = nRoam != null
                ? AccessTools.Property(nRoam.GetType(), "OnOpen")?.GetValue(nRoam) as Delegate
                : null;
            return dOpen?.Method;
        }

        [HarmonyPostfix]
        public static void Postfix(object __0)
        {
            if (!ReloadFingerprint.IsActive || __0 == null) return;
            try
            {
                DXEntity owner = GameBridge.GetBDataOwner(__0);
                System.Drawing.PointF? tgt = GameBridge.GetBDataTargetPosition(__0);
                ReloadFingerprint.LogRoam(owner, tgt);
            }
            catch { }
        }
    }
}
