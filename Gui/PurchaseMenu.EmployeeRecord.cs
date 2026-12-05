using System.Collections.Generic;
using Y4NGZUpgrades.UITheme;

namespace Y4NGZUpgrades.Gui;

public partial class PurchaseMenu
{
    private static readonly HashSet<string> _expandedRecordSections = new HashSet<string>
        { "EMPLOYEE RECORD", EmployeeFileQuotaRows.Title, "CCTV" };
    private static string _recordAnchorTitle;
    private static float _recordAnchorOffset;
    private static float _recordRestoreY;

    // Counters are grouped by the part of the job they describe rather than by declaration order.
    // Optional providers contribute complete blocks only when loaded, so the Employee File never
    // advertises unavailable work. Icon keys are the upgrade glyphs under Assets/UI/UpgradeIcons;
    // a row whose key does not resolve falls back to an ASCII marker, never a missing-texture box.
    private static PerformanceCluster[] BuildPerformanceClusters(EmployeeStatisticsData stats)
    {
        var sections = new List<PerformanceCluster>
        {
            new PerformanceCluster("EMPLOYEE RECORD", new[]
            {
                new PerformanceStat("stat.scrap", "scavenger", "SCRAP DELIVERED", "$" + stats.scrapValueDelivered.ToString("N0"), null),
                new PerformanceStat("stat.quotas", "veteran", "QUOTAS COMPLETED", stats.quotasCompleted.ToString("N0"), null),
                new PerformanceStat("stat.kills", "lethal_hands", "MONSTERS KILLED", stats.monstersKilled.ToString("N0"), null),
                new PerformanceStat("stat.deaths", "deathbound", "DEATHS", stats.timesDied.ToString("N0"), null),
                new PerformanceStat("stat.steps", "light_feet", "STEPS TAKEN", stats.stepsTaken.ToString("N0"), null)
            })
        };
        // QUOTA shows only while Core holds the host's quota facts; the money and the days are this
        // peer's live vanilla values, read when the view renders.
        TimeOfDay day = TimeOfDay.Instance;
        if (day != null && QuotaStatusBridge.TryRead(out QuotaBlockFacts quota))
            sections.Add(new PerformanceCluster(EmployeeFileQuotaRows.Title, EmployeeFileQuotaRows.Rows(
                quota, day.quotaFulfilled, day.profitQuota, day.daysUntilDeadline, day.timeUntilDeadline <= 0f)));
        if (OptionalPluginCapabilities.LethalCctv)
            sections.Add(new PerformanceCluster("CCTV", new[]
            {
                new PerformanceStat("stat.cctv_alarms", "escape_protocol", "ALARMS SET OFF", stats.cctvAlarmsSetOff.ToString("N0"), null),
                new PerformanceStat("stat.cctv_hacks", "turret_hacker", "DEVICES HACKED", stats.cctvDevicesHacked.ToString("N0"), null),
                new PerformanceStat("stat.cctv_time", "chameleon", "TIME SPENT ON CCTV", EmployeeStatistics.FormatDuration(stats.timeSpentOnCctvSeconds), null)
            }));
        if (OptionalPluginCapabilities.Contracted)
            sections.Add(new PerformanceCluster("CONTRACTED", new[]
            {
                new PerformanceStat("stat.payload", "courier_drone", "PAYLOAD DISTANCE PUSHED", stats.payloadDistancePushedMeters.ToString("N1") + " M", null),
                new PerformanceStat("stat.beacons", "worklight_beacon", "SURVEY BEACONS PLACED", stats.surveyBeaconsPlaced.ToString("N0"), null),
                new PerformanceStat("stat.incinerated", "scavenger", "ITEMS INCINERATED", stats.itemsIncinerated.ToString("N0"), null),
                new PerformanceStat("stat.whistleblower_damage", "lethal_hands", "WHISTLEBLOWER DAMAGE", stats.whistleblowerDamageDealt.ToString("N0"), null),
                new PerformanceStat("stat.pests", "lethal_hands", "PESTS TRAPPED", stats.pestsTrapped.ToString("N0"), null),
                new PerformanceStat("stat.breach_waves", "adrenaline_rush", "CONTAINMENT WAVES SURVIVED", stats.containmentWavesSurvived.ToString("N0"), null),
                new PerformanceStat("stat.drills", "turret_hacker", "DRILLS PLACED", stats.drillsPlaced.ToString("N0"), null),
                new PerformanceStat("stat.breakers", "field_operations", "BREAKERS RESTORED", stats.breakersRestored.ToString("N0"), null)
            }));
        return sections.ToArray();
    }

    /// <summary>
    /// <c>THIS RUN: +2 DEATHS  +758 STEPS</c> - the live round's share of the
    /// EMPLOYEE RECORD totals, nonzero counters only; null when there is nothing to
    /// show. Scrap delivered is left out: it is settled only when the round
    /// finalizes, so its live round counter is always zero.
    /// </summary>
    private static string BuildRoundDeltaSummary(EmployeeStatisticsData round)
    {
        if (round == null) return null;
        var parts = new List<string>(4);
        AddRoundDelta(parts, round.quotasCompleted, "QUOTAS");
        AddRoundDelta(parts, round.monstersKilled, "KILLS");
        AddRoundDelta(parts, round.timesDied, "DEATHS");
        AddRoundDelta(parts, round.stepsTaken, "STEPS");
        return parts.Count == 0 ? null : "THIS RUN: " + string.Join("  ", parts);
    }

    private static void AddRoundDelta(List<string> parts, int value, string label)
    {
        if (value > 0) parts.Add("+" + value.ToString("N0") + " " + label);
    }
}
