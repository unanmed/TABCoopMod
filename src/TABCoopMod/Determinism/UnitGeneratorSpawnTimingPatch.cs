using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using DXVision;
using HarmonyLib;
using TABCoopMod.Core;
using TABCoopMod.Sync;

namespace TABCoopMod.Determinism
{
    /// <summary>
    /// Read-only diagnostic. ZX.Components.CUnitGenerator (Doom / infection-nest spawner) queues
    /// its units and adds them to the scene from an OnStartFrame callback:
    ///   private void #=zAZJ4tgeYrmPbJ8GzhCRqLYY=() { for (...) list[i].AddToScene(); list.Clear(); flag = true; }
    /// The engine runs that queue on render frames; the mod also drains it at tick end. Logging the
    /// actual AddToScene tick + unit IDs lets two peers be diffed to see whether a spawned unit enters
    /// the scene on a different tick (frame-coupled spawn timing) without changing any behaviour.
    /// </summary>
    [HarmonyPatch]
    internal static class UnitGeneratorSpawnTimingPatch
    {
        private const string GeneratorTypeName = "ZX.Components.CUnitGenerator";
        private const string AddToSceneCallbackName = "#=zAZJ4tgeYrmPbJ8GzhCRqLYY=";
        private const string UnitsFieldName = "#=zPC3qgqTa864Y";

        private static Type _generatorType;
        private static FieldInfo _unitsField;

        public static MethodBase TargetMethod()
        {
            _generatorType = GameBridge.GameAssembly?.GetType(GeneratorTypeName);
            return _generatorType == null ? null : AccessTools.Method(_generatorType, AddToSceneCallbackName);
        }

        [HarmonyPrefix]
        private static void Prefix(object __instance)
        {
            try
            {
                if (!LockstepClock.IsDeterministicModeActive || __instance == null)
                    return;
                if (_unitsField == null)
                    _unitsField = AccessTools.Field(_generatorType, UnitsFieldName);
                var units = _unitsField?.GetValue(__instance) as List<DXEntity>;
                if (units == null || units.Count == 0)
                    return;

                int tick = DXGame.Current?.IAIterationInt ?? -1;
                var sb = new StringBuilder(256);
                for (int i = 0; i < units.Count; i++)
                {
                    var e = units[i];
                    if (e == null) continue;
                    sb.Append(e.ID).Append(':').Append(e.GetType().Name).Append('@')
                      .Append(e.Position.X.ToString("F2")).Append(',').Append(e.Position.Y.ToString("F2")).Append(';');
                }

                string role = (CoopSessionManager.Transport != null && CoopSessionManager.Transport.IsHost) ? "Host" : "Client";
                ModLogger.Info($"[GenSpawn] role={role} tick={tick} n={units.Count} det={(LockstepClock.InDeterministicContext ? 1 : 0)} ids=[{sb}]");
            }
            catch
            {
                // Diagnostics must never affect gameplay.
            }
        }
    }
}
