using System;
using System.Reflection;
using DXVision;
using HarmonyLib;
using TABCoopMod.Core;

namespace TABCoopMod.Determinism
{
    /// <summary>
    /// The engine drains DXGame.PostMethods_OnStartFrame / PostMethods_OnFinishFrame inside
    /// DXGame.OnRender() (i.e. once per render frame). Building-destruction / infected-unit spawns
    /// defer their AddToScene through those queues:
    ///   - ZX.Components.CUnitGenerator  -> DXGame.InvokeOnStartFrame(...)
    ///   - ZX.Entities.ZXEntity.SpawnInfectedUnits -> DXGame.InvokeOnFinishFrame(...)
    /// so the spawned units enter the scene on a frame-rate-dependent tick.
    ///
    /// LockstepClock already drains both queues at the end of every logic tick (deterministic
    /// context). While deterministic mode is active we skip the engine's render-frame drain so the
    /// tick-end drain is the only executor and the spawn tick cannot depend on frame timing.
    /// Paused/loading frames are left untouched so UI/visual callbacks still run.
    /// </summary>
    [HarmonyPatch]
    internal static class RenderFramePostMethodGatePatch
    {
        [ThreadStatic] private static bool _inOnRender;
        private static int _logCount;

        [HarmonyPatch(typeof(DXGame), "OnRender")]
        internal static class OnRenderPatch
        {
            [HarmonyPrefix]
            private static void Prefix() => _inOnRender = true;

            [HarmonyPostfix]
            private static void Postfix() => _inOnRender = false;
        }

        [HarmonyPatch]
        internal static class ExecuteAllPatch
        {
            public static MethodBase TargetMethod() =>
                AccessTools.Method(typeof(DXPostMethodManager), "ExecuteAll", Type.EmptyTypes);

            [HarmonyPrefix]
            private static bool Prefix(DXPostMethodManager __instance)
            {
                if (!_inOnRender || __instance == null || !LockstepClock.IsDeterministicModeActive)
                    return true;
                if (LockstepClock.PausedBySession || LockstepClock.LoadingLevel)
                    return true;

                var game = DXGame.Current;
                if (game == null)
                    return true;

                bool isStart = ReferenceEquals(__instance, game.PostMethods_OnStartFrame);
                bool isFinish = ReferenceEquals(__instance, game.PostMethods_OnFinishFrame);
                if (!isStart && !isFinish)
                    return true;

                int n = System.Threading.Interlocked.Increment(ref _logCount);
                if (n <= 5 || (n % 5000) == 0)
                    ModLogger.Info($"[RenderDrainGate] skipped engine OnRender {(isStart ? "Start" : "Finish")}-frame drain at tick={game.IAIterationInt} (tick-end drain owns it).");

                return false;
            }
        }
    }
}
