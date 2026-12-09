using System;
using System.Collections.Generic;
using DXVision;
using HarmonyLib;
using TABCoopMod.Core;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace TABCoopMod.Tests
{
    internal static class TestRuntimeBootstrap
    {
        private static readonly object Sync = new object();
        private static bool _initialized;

        public static void EnsureVanillaGameBridgeInitialized()
        {
            lock (Sync)
            {
                ObfuscatedSymbols.ApplyRuntimeProfile(false);
                if (_initialized && GameBridge.IsInitialized)
                    return;

                var fGameTypes = AccessTools.Field(typeof(DXProject), "GameTypes");
                if (fGameTypes != null && fGameTypes.GetValue(null) == null)
                {
                    fGameTypes.SetValue(null, new List<Type> { typeof(DXEntity) });
                }

                bool ok = GameBridge.InitializeAndValidate();
                Assert.True(ok, "GameBridge.InitializeAndValidate() failed against lib/TheyAreBillions.exe + DXVision.dll.");
                _initialized = true;
            }
        }
    }
}
