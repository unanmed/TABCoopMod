using System.Collections.Generic;
using TABCoopMod.Core;
using TABCoopMod.UI;
using Xunit;

namespace TABCoopMod.Tests
{
    public sealed class SwarmScheduleCalculatorTests
    {
        [Fact]
        public void BuildSchedule_ClassifiesMiniMajorFinalAndScalesRepetitions()
        {
            var events = new List<GameBridge.RawLevelEventEntry>
            {
                // Non-wave script event (no units) -> should be ignored
                new GameBridge.RawLevelEventEntry
                {
                    Name = "VictoryTrigger",
                    StartTimeH = 2400,
                    UnitRanges = new List<GameBridge.RawUnitRangeEntry>()
                },
                // Mini-raid: periodic, no advance warning (even though ShowAsNextSwarm defaults to true in TAB)
                new GameBridge.RawLevelEventEntry
                {
                    Name = "MiniRaid",
                    StartTimeH = 120,
                    RepeatTimeH = 72,
                    MaxRepetitions = 2,
                    FactorUnitsPerRep = 0.5f,
                    ShowAsNextSwarm = true,
                    ShowCountdown = false,
                    AutoNotifyPlayer = false,
                    TimeToNotifyInAdvanceH = 0,
                    GeneratorsExpr = "N or S",
                    UnitRanges = new List<GameBridge.RawUnitRangeEntry>
                    {
                        new GameBridge.RawUnitRangeEntry { TemplateName = "ZombieWeakA", EntityTypeName = "ZombieWeakA", Min = 10, Max = 14 },
                        new GameBridge.RawUnitRangeEntry { TemplateName = "ZombieWeakB", EntityTypeName = "ZombieWeakB", Min = 4, Max = 6 }
                    }
                },
                // Major swarm: ShowCountdown = true, currently notifying with confirmed generator
                new GameBridge.RawLevelEventEntry
                {
                    Name = "Wave1",
                    StartTimeH = 360,
                    AutoNotifyPlayer = true,
                    TimeToNotifyInAdvanceH = 8,
                    ShowCountdown = true,
                    ShowMiniMapIndicator = true,
                    ShowAsNextSwarm = true,
                    NTimesTriggered = 0,
                    NTimesNotified = 1,
                    GeneratorsExpr = "N or S or E or W",
                    ConfirmedGenerators = new List<string> { "E" },
                    UnitRanges = new List<GameBridge.RawUnitRangeEntry>
                    {
                        new GameBridge.RawUnitRangeEntry { TemplateName = "ZombieWorkerA", EntityTypeName = "ZombieWorkerA", Min = 50, Max = 50 },
                        new GameBridge.RawUnitRangeEntry { TemplateName = "ZombieMediumA", EntityTypeName = "ZombieMediumA", Min = 20, Max = 20 }
                    }
                },
                // Final swarm: 4 directions simultaneously (N & S & E & W)
                new GameBridge.RawLevelEventEntry
                {
                    Name = "FinalWave",
                    StartTimeH = 1920,
                    FinalSwarm = true,
                    ShowCountdown = true,
                    ShowMiniMapIndicator = true,
                    GeneratorsExpr = "N and S and E and W",
                    UnitRanges = new List<GameBridge.RawUnitRangeEntry>
                    {
                        new GameBridge.RawUnitRangeEntry { TemplateName = "ZombieStrongA", EntityTypeName = "ZombieStrongA", Min = 100, Max = 100 },
                        new GameBridge.RawUnitRangeEntry { TemplateName = "ZombieHarpy", EntityTypeName = "ZombieHarpy", Min = 50, Max = 50 }
                    }
                }
            };

            SwarmScheduleResult schedule = SwarmScheduleCalculator.BuildSchedule(events, colonyHours: 355);

            Assert.Equal(2, schedule.MiniRaids.Count);
            Assert.Single(schedule.MajorSwarms);
            Assert.Single(schedule.FinalSwarms);

            // MiniRaid occurrence 1 (1x)
            var mini1 = schedule.MiniRaids[0];
            Assert.Equal(120, mini1.TriggerHour);
            Assert.Equal(14, mini1.TotalMin);
            Assert.Equal(20, mini1.TotalMax);
            Assert.Equal(2, mini1.UnitBreakdown.Count);
            Assert.Equal("衰朽感染者", mini1.UnitBreakdown[0].DisplayName);
            Assert.Equal("年迈感染者", mini1.UnitBreakdown[1].DisplayName);
            Assert.Contains("北(N) / 南(S)", mini1.DirectionsText);

            // MiniRaid occurrence 2 (1.5x)
            var mini2 = schedule.MiniRaids[1];
            Assert.Equal(192, mini2.TriggerHour);
            Assert.Equal(21, mini2.TotalMin);
            Assert.Equal(30, mini2.TotalMax);

            // MajorSwarm notifying -> confirmed direction E
            var major = schedule.MajorSwarms[0];
            Assert.True(major.IsNotifying);
            Assert.False(major.IsTriggered);
            Assert.Equal(8, major.NotifyAdvanceHours);
            Assert.Contains("已锁定方向: 东(E)", major.DirectionsText);
            Assert.Equal(70, major.TotalMin);
            Assert.Equal(70, major.TotalMax);

            // FinalSwarm -> 4 generators simultaneously -> 4 * (100 + 50) = 600
            var final = schedule.FinalSwarms[0];
            Assert.Equal(SwarmCategory.FinalSwarm, final.Category);
            Assert.Equal(600, final.TotalMin);
            Assert.Equal(600, final.TotalMax);
            Assert.Contains("同时4路", final.DirectionsText);
        }

        [Fact]
        public void FormatGameHour_UsesZeroIndexedDays()
        {
            Assert.Equal("第 0 天 00:00", SwarmScheduleCalculator.FormatGameHour(0));
            Assert.Equal("第 1 天 06:00", SwarmScheduleCalculator.FormatGameHour(30));
            Assert.Equal("第 70 天 10:00", SwarmScheduleCalculator.FormatGameHour(70 * 24 + 10));
        }
    }
}
