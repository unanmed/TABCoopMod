using System;
using System.Reflection;
using DXVision;
using HarmonyLib;
using TABCoopMod.Core;

namespace TABCoopMod.Determinism
{
    /// <summary>
    /// ZXEntity.SpawnInfectedUnits() (building destroyed-by-zombie / building infected -> release
    /// zombies) defers each unit spawn through DXGame.InvokeOnFinishFrame(). The mod drains that
    /// queue at tick end, but it does so with InDeterministicContext=false, so the spawn's
    /// DXLinq.RandomElement() and PointF.GetRandom() draws land on DXRandom.Global /
    /// DXScene.GlobalRandom, which the getter patch routes to the frame-dependent RENDER stream.
    /// That makes the spawned unit types/positions depend on local render-frame counts -> desync
    /// whenever a spawnable building is destroyed or infected.
    ///
    /// Fix: while SpawnInfectedUnits is running, mark the finish-frame actions it queues so they
    /// execute inside LockstepClock.RunInDeterministicContext(). Sim-affecting draws then use the
    /// synced streams regardless of which frame boundary drains them.
    /// </summary>
    internal static class BuildingInfectionSpawnScope
    {
        [ThreadStatic] internal static int Depth;
        [ThreadStatic] private static int _lastLogTick;

        internal static bool ShouldWrapForDeterminism =>
            Depth > 0 && LockstepClock.IsDeterministicModeActive;

        internal static bool ClaimLog(int tick)
        {
            if (_lastLogTick == tick) return false;
            _lastLogTick = tick;
            return true;
        }
    }

    [HarmonyPatch]
    internal static class BuildingInfectionSpawnDepthPatch
    {
        public static MethodBase TargetMethod()
        {
            var type = GameBridge.GameAssembly?.GetType("ZX.Entities.ZXEntity");
            return type == null
                ? null
                : AccessTools.Method(type, ObfuscatedSymbols.Method_ZXEntity_SpawnInfectedUnits);
        }

        [HarmonyPrefix]
        private static void Prefix() => BuildingInfectionSpawnScope.Depth++;

        [HarmonyPostfix]
        private static void Postfix()
        {
            if (BuildingInfectionSpawnScope.Depth > 0)
                BuildingInfectionSpawnScope.Depth--;
        }
    }

    [HarmonyPatch(typeof(DXGame), "InvokeOnFinishFrame", new[] { typeof(Action) })]
    internal static class BuildingInfectionFinishFrameDeterminismPatch
    {
        [HarmonyPrefix]
        private static void Prefix(ref Action action)
        {
            if (action == null || !BuildingInfectionSpawnScope.ShouldWrapForDeterminism)
                return;

            int tick = DXGame.Current?.IAIterationInt ?? -1;
            var original = action;
            action = () => LockstepClock.RunInDeterministicContext(original);

            if (BuildingInfectionSpawnScope.ClaimLog(tick))
                ModLogger.Info($"[InfSpawnDet] tick={tick} wrapped SpawnInfectedUnits finish-frame spawn into deterministic context.");
        }
    }
}
