using System;
using System.Drawing;
using System.Reflection;
using DXVision;
using HarmonyLib;
using TABCoopMod.Core;
using TABCoopMod.Determinism;

namespace TABCoopMod.Patches
{
    /// <summary>
    /// Guards Dwelling.#=zc79$InrAZEEj6AnLM9kicU8=() (get_ColonistStartPosition) against a vanilla
    /// Z-order initialization race in Campaign Colony missions where ColonistsFromTrain is enabled.
    ///
    /// Vanilla bug:
    ///   During DXScene.Init(), DXObject.SetSceneRecursive() traverses entities sorted ascending by
    ///   SceneObject.Z (~10*(X+Y)) and registers each entity in DXGame._EntitiesByID inside
    ///   DXEntity.SceneChanged() right before calling OnSceneAdded(). If a mid-game snapshot was
    ///   saved while a Locomotive + TrainCarriages span across an enabled Dwelling's Z depth, the
    ///   Locomotive enters scene first (making Locomotive.#=zUbucWLPI9IUV() non-null), then Dwelling
    ///   OnSceneAdded() accesses Locomotive.Carriages.Entities while trailing TrainCarriage entities
    ///   are not yet registered in DXGame._EntitiesByID. DXEntityRefList&lt;T&gt;.Entities resolves missing
    ///   IDs as null, permanently nulls _RefEntites, and RandomElement().Area throws NullReferenceException.
    /// </summary>
    [HarmonyPatch]
    public static class DwellingColonistStartPosGuardPatch
    {
        private static int _lastLoggedGuardTick = int.MinValue;

        public static MethodBase TargetMethod()
        {
            Type t = GameBridge.GameAssembly?.GetType("ZX.Entities.Dwelling");
            return t != null
                ? AccessTools.Method(t, ObfuscatedSymbols.Method_Dwelling_GetColonistStartPos, Type.EmptyTypes)
                : null;
        }

        [HarmonyPrefix]
        [HarmonyPriority(Priority.Low)]
        public static bool Prefix(DXEntity __instance, ref PointF __result)
        {
            if (__instance == null)
                return true;

            if (!GameBridge.IsColonistsFromTrainSafeToCheck(out bool colonistsFromTrain))
            {
                __result = __instance.Position;
                return false;
            }

            if (!colonistsFromTrain)
                return true;

            if (!GameBridge.AreAllLocomotiveCarriagesReadyForDwellingSpawn(out int unreadyLocomotives))
            {
                int tick = LockstepClock.CurrentSimTick;
                if (_lastLoggedGuardTick != tick)
                {
                    _lastLoggedGuardTick = tick;
                    ModLogger.Info(
                        $"[DwellingTrainGuard] Guarded Dwelling colonist spawn fallback during load/train resolution (unreadyLocos={unreadyLocomotives}, tick={tick}, loading={LockstepClock.LoadingLevel}).");
                }
                __result = __instance.Position;
                return false;
            }

            return true;
        }
    }
}
