using System.Collections.Generic;

namespace Y4NGZUpgrades.Gui;

public partial class PurchaseMenu
{
    private static readonly HashSet<string> _expandedRecordSections = new HashSet<string>
        { "EMPLOYEE RECORD", "CCTV" };
    private static string _recordAnchorTitle;
    private static float _recordAnchorOffset;
    private static float _recordRestoreY;

    // Lifetime career counters grouped by job domain; live quota progress and upcoming rewards sit
    // in the pinned QUOTA & REWARDS card above PERFORMANCE RECORD.
    private static PerformanceCluster[] BuildPerformanceClusters(EmployeeStatisticsData stats) =>
        EmployeeFileRecordSections.Build(
            stats,
            OptionalPluginCapabilities.LethalCctv,
            OptionalPluginCapabilities.Contracted);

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
