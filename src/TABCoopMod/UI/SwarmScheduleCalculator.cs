using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TABCoopMod.Core;

namespace TABCoopMod.UI
{
    public enum SwarmCategory
    {
        MiniRaid = 0,
        MajorSwarm = 1,
        FinalSwarm = 2
    }

    public sealed class ZombieTypeCount
    {
        public string DisplayName { get; set; }
        public int MinCount { get; set; }
        public int MaxCount { get; set; }
    }

    public sealed class SwarmWaveItem
    {
        public SwarmCategory Category { get; set; }
        public string EventName { get; set; }
        public int TriggerHour { get; set; }
        public int NotifyAdvanceHours { get; set; }
        public bool IsTriggered { get; set; }
        public bool IsNotifying { get; set; }
        public bool HasCondition { get; set; }
        public bool IsRepeating { get; set; }
        public int RepeatPeriodH { get; set; }
        public int OccurrenceIndex { get; set; }
        public int TotalOccurrences { get; set; }
        public string DirectionsText { get; set; }
        public int TotalMin { get; set; }
        public int TotalMax { get; set; }
        public List<ZombieTypeCount> UnitBreakdown { get; set; } = new List<ZombieTypeCount>();
    }

    public sealed class SwarmScheduleResult
    {
        public int ColonyHours { get; set; }
        public List<SwarmWaveItem> MiniRaids { get; } = new List<SwarmWaveItem>();
        public List<SwarmWaveItem> MajorSwarms { get; } = new List<SwarmWaveItem>();
        public List<SwarmWaveItem> FinalSwarms { get; } = new List<SwarmWaveItem>();
    }

    public static class SwarmScheduleCalculator
    {
        public static SwarmScheduleResult BuildSchedule(IReadOnlyList<GameBridge.RawLevelEventEntry> events, int colonyHours)
        {
            var result = new SwarmScheduleResult { ColonyHours = colonyHours };
            if (events == null || events.Count == 0)
                return result;

            foreach (var ev in events)
            {
                if (ev.UnitRanges == null || ev.UnitRanges.Count == 0)
                    continue;

                SwarmCategory cat = ClassifyEvent(ev);
                ParseGeneratorsExpression(ev.GeneratorsExpr, out int minBranchGens, out int maxBranchGens, out string exprDirectionsText);

                int baseStartH = ev.StartTimeH > 0 ? ev.StartTimeH : ev.GameTimeH;
                bool isRepeating = ev.RepeatTimeH > 0;
                int totalOccurrences = isRepeating ? ev.MaxRepetitions : 1;

                int maxCountToGenerate;
                if (!isRepeating)
                {
                    maxCountToGenerate = 1;
                }
                else if (ev.MaxRepetitions > 0)
                {
                    maxCountToGenerate = Math.Min(ev.MaxRepetitions, 40);
                }
                else
                {
                    // Infinite periodic event: show triggered ones + up to 12 upcoming occurrences.
                    maxCountToGenerate = Math.Min(ev.NTimesTriggered + 12, 40);
                }

                for (int rep = 0; rep < maxCountToGenerate; rep++)
                {
                    int triggerH = baseStartH + rep * ev.RepeatTimeH;
                    if (isRepeating && ev.MaxTimeH > 0 && triggerH > ev.MaxTimeH)
                        break;

                    bool isTriggered = rep < ev.NTimesTriggered;
                    bool isNotifying = !isTriggered && rep == ev.NTimesTriggered && ev.NTimesNotified > ev.NTimesTriggered;

                    int multMin = minBranchGens;
                    int multMax = maxBranchGens;
                    string dirText = exprDirectionsText;

                    if ((isNotifying || (isTriggered && rep == ev.NTimesTriggered - 1))
                        && ev.ConfirmedGenerators != null && ev.ConfirmedGenerators.Count > 0)
                    {
                        multMin = ev.ConfirmedGenerators.Count;
                        multMax = ev.ConfirmedGenerators.Count;
                        dirText = (isNotifying ? "已锁定方向: " : "触发方向: ")
                            + string.Join(" + ", ev.ConfirmedGenerators.Select(FormatGeneratorName));
                    }

                    float repScale = 0f;
                    if (ev.FactorUnitsPerRep != 0f)
                    {
                        repScale = rep * ev.FactorUnitsPerRep;
                        if (ev.MaxFactorUnitsPerRep > 0f)
                            repScale = Math.Min(ev.MaxFactorUnitsPerRep, repScale);
                    }
                    float repMult = 1f + repScale;

                    var merged = new Dictionary<string, ZombieTypeCount>(StringComparer.Ordinal);
                    int totalMin = 0;
                    int totalMax = 0;

                    foreach (var ur in ev.UnitRanges)
                    {
                        int perGenMin = Math.Max(0, (int)Math.Round(ur.Min * repMult));
                        int perGenMax = Math.Max(perGenMin, (int)Math.Round(ur.Max * repMult));
                        int uMin = perGenMin * multMin;
                        int uMax = perGenMax * multMax;
                        if (uMax <= 0) continue;

                        string disp = GetZombieDisplayName(ur.EntityTypeName, ur.TemplateName, ur.LocalizedName);
                        if (!merged.TryGetValue(disp, out var zc))
                        {
                            zc = new ZombieTypeCount { DisplayName = disp };
                            merged[disp] = zc;
                        }
                        zc.MinCount += uMin;
                        zc.MaxCount += uMax;
                        totalMin += uMin;
                        totalMax += uMax;
                    }

                    if (totalMax <= 0) continue;

                    var item = new SwarmWaveItem
                    {
                        Category = cat,
                        EventName = string.IsNullOrWhiteSpace(ev.Name) ? "未命名尸潮" : ev.Name,
                        TriggerHour = triggerH,
                        NotifyAdvanceHours = ev.AutoNotifyPlayer ? ev.TimeToNotifyInAdvanceH : 0,
                        IsTriggered = isTriggered,
                        IsNotifying = isNotifying,
                        HasCondition = !string.IsNullOrWhiteSpace(ev.ConditionZXCode),
                        IsRepeating = isRepeating,
                        RepeatPeriodH = ev.RepeatTimeH,
                        OccurrenceIndex = rep + 1,
                        TotalOccurrences = totalOccurrences,
                        DirectionsText = dirText,
                        TotalMin = totalMin,
                        TotalMax = totalMax,
                        UnitBreakdown = merged.Values.ToList()
                    };

                    switch (cat)
                    {
                        case SwarmCategory.FinalSwarm:
                            result.FinalSwarms.Add(item);
                            break;
                        case SwarmCategory.MajorSwarm:
                            result.MajorSwarms.Add(item);
                            break;
                        default:
                            result.MiniRaids.Add(item);
                            break;
                    }
                }
            }

            result.MiniRaids.Sort((a, b) => a.TriggerHour.CompareTo(b.TriggerHour));
            result.MajorSwarms.Sort((a, b) => a.TriggerHour.CompareTo(b.TriggerHour));
            result.FinalSwarms.Sort((a, b) => a.TriggerHour.CompareTo(b.TriggerHour));
            return result;
        }

        public static SwarmCategory ClassifyEvent(GameBridge.RawLevelEventEntry ev)
        {
            if (ev.FinalSwarm)
                return SwarmCategory.FinalSwarm;
            // Major swarms always have advance warning & countdown; ShowAsNextSwarm defaults to true on all ZXLevelEvents.
            if (ev.ShowCountdown && ev.AutoNotifyPlayer && ev.TimeToNotifyInAdvanceH > 0)
                return SwarmCategory.MajorSwarm;
            return SwarmCategory.MiniRaid;
        }

        public static void ParseGeneratorsExpression(
            string expr,
            out int minBranchGenerators,
            out int maxBranchGenerators,
            out string formattedDirections)
        {
            if (string.IsNullOrWhiteSpace(expr))
            {
                minBranchGenerators = 1;
                maxBranchGenerators = 1;
                formattedDirections = "方向: 地图默认刷怪点";
                return;
            }

            string normalized = expr.Trim().ToUpperInvariant()
                .Replace(" AND ", "&")
                .Replace(" OR ", "|")
                .Replace(" ", "");

            string[] orBranches = normalized.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
            if (orBranches.Length == 0)
            {
                minBranchGenerators = 1;
                maxBranchGenerators = 1;
                formattedDirections = "方向: 未知";
                return;
            }

            minBranchGenerators = int.MaxValue;
            maxBranchGenerators = 0;
            var branchLabels = new List<string>(orBranches.Length);

            foreach (string branch in orBranches)
            {
                string[] andParts = branch.Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries);
                int count = Math.Max(1, andParts.Length);
                if (count < minBranchGenerators) minBranchGenerators = count;
                if (count > maxBranchGenerators) maxBranchGenerators = count;

                if (andParts.Length > 0)
                    branchLabels.Add(string.Join("+", andParts.Select(FormatGeneratorName)));
            }

            if (minBranchGenerators == int.MaxValue) minBranchGenerators = 1;
            if (maxBranchGenerators <= 0) maxBranchGenerators = 1;

            if (orBranches.Length == 1)
            {
                formattedDirections = maxBranchGenerators > 1
                    ? $"方向: {branchLabels[0]} (同时{maxBranchGenerators}路)"
                    : $"方向: {branchLabels[0]}";
            }
            else
            {
                string joined = string.Join(" / ", branchLabels);
                formattedDirections = minBranchGenerators == maxBranchGenerators && minBranchGenerators == 1
                    ? $"可能方向: {joined} (随机1路)"
                    : $"可能方向: {joined}";
            }
        }

        public static string FormatGeneratorName(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return "?";
            switch (code.Trim().ToUpperInvariant())
            {
                case "N": return "北(N)";
                case "S": return "南(S)";
                case "E": return "东(E)";
                case "W": return "西(W)";
                case "NE": return "东北(NE)";
                case "NW": return "西北(NW)";
                case "SE": return "东南(SE)";
                case "SW": return "西南(SW)";
                default: return code.Trim();
            }
        }

        public static string GetZombieDisplayName(string entityTypeName, string templateName, string localizedName = null)
        {
            if (!string.IsNullOrWhiteSpace(localizedName))
                return localizedName.Trim();

            string key = !string.IsNullOrWhiteSpace(entityTypeName) ? entityTypeName : (templateName ?? string.Empty);
            switch (key)
            {
                case "ZombieWeakA":
                    return "衰朽感染者";
                case "ZombieWeakB":
                case "ZombieWeakC":
                    return "年迈感染者";
                case "ZombieWorkerA":
                case "ZombieWorkerB":
                    return "被感染的聚居地居民";
                case "ZombieMediumA":
                case "ZombieMediumB":
                    return "新鲜感染者";
                case "ZombieDressedA":
                    return "感染者主管";
                case "ZombieStrongA":
                    return "肿胀感染者";
                case "ZombieVenom":
                    return "喷吐感染者";
                case "ZombieHarpy":
                    return "鹰身女妖";
                case "ZombieMutant":
                    return "变异感染者";
                case "ZombieGiant":
                    return "感染者巨人";
                default:
                    return string.IsNullOrWhiteSpace(templateName) ? key : templateName;
            }
        }

        public static string FormatGameHour(int totalHours)
        {
            if (totalHours < 0) totalHours = 0;
            int day = totalHours / 24;
            int hour = totalHours % 24;
            return $"第 {day} 天 {hour:D2}:00";
        }

        public static string FormatCountRange(int min, int max)
        {
            return min == max ? min.ToString() : $"{min}~{max}";
        }

        public static string FormatUnitBreakdownLine(IReadOnlyList<ZombieTypeCount> units)
        {
            if (units == null || units.Count == 0) return "无";
            var sb = new StringBuilder();
            for (int i = 0; i < units.Count; i++)
            {
                if (i > 0) sb.Append("  ");
                sb.Append(units[i].DisplayName).Append("×").Append(FormatCountRange(units[i].MinCount, units[i].MaxCount));
            }
            return sb.ToString();
        }
    }
}
