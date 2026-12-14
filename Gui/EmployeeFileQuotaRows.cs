using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Y4NGZUpgrades.Gui;

// The Employee File quota presentation. The quota number, its name and what completing it unlocks and grants
// are the host's facts from Core's QuotaStatusSnapshot when MonitorTakeover is present; the money and the
// days left are this peer's live vanilla TimeOfDay values (falling back cleanly when MonitorTakeover is absent
// so the pinned QUOTA & REWARDS card is never blank or missing). Every host-derived line is plain text, so
// markup in host-sent text prints as written. Unity-free so MenuInteractionChecks pins the rules.
internal static class EmployeeFileQuotaRows
{
    internal const string Title = "QUOTA";
    internal const string CardTitle = "QUOTA & REWARDS";
    internal const string DefaultQuotaCaption = "CURRENT QUOTA";

    private const string None = "NONE";
    // The menu font's coverage of the middle dot is unchecked, so this separator shows as a colon.
    private const string DotSeparator = " \u00B7 ";

    /// <summary>
    /// Builds the pinned <c>QUOTA &amp; REWARDS</c> card model shown above <c>PERFORMANCE RECORD</c>.
    /// Uses <paramref name="facts"/> when <c>MonitorTakeover</c> provides a snapshot, and falls back
    /// cleanly to vanilla <c>TimeOfDay</c> values when <paramref name="hasSnapshot"/> is false.
    /// </summary>
    internal static EmployeeFileQuotaCard BuildCard(
        bool hasSnapshot,
        in QuotaBlockFacts facts,
        bool hasTimeOfDay,
        int quotaFulfilled,
        int profitQuota,
        int daysUntilDeadline,
        bool deadlineReached)
    {
        string caption = DefaultQuotaCaption;
        if (hasSnapshot && facts.Quota > 0)
        {
            string quotaLabel = "QUOTA " + facts.Quota.ToString(CultureInfo.InvariantCulture);
            string cleanName = Clean(facts.QuotaName).ToUpperInvariant();
            caption = cleanName.Length == 0 ? quotaLabel : quotaLabel + ": " + cleanName;
        }

        int safeFulfilled = hasTimeOfDay ? quotaFulfilled : 0;
        int safeTarget = hasTimeOfDay ? profitQuota : 0;
        string progressText = hasTimeOfDay
            ? "$" + safeFulfilled.ToString(CultureInfo.InvariantCulture)
                + " / $" + safeTarget.ToString(CultureInfo.InvariantCulture)
            : "$0 / $0";

        float fill = 0f;
        if (hasTimeOfDay)
        {
            if (safeTarget > 0)
                fill = Math.Min(1f, Math.Max(0f, (float)safeFulfilled / safeTarget));
            else if (safeFulfilled > 0)
                fill = 1f;
        }

        bool quotaMet = hasTimeOfDay && safeTarget > 0 && safeFulfilled >= safeTarget;
        string daysText = !hasTimeOfDay
            ? "--"
            : deadlineReached
                ? "NOW"
                : Math.Max(0, daysUntilDeadline).ToString(CultureInfo.InvariantCulture);
        string daysBadge = "DAYS LEFT: " + daysText;
        bool daysUrgent = hasTimeOfDay && (deadlineReached || daysUntilDeadline <= 0);

        bool hasRewards = hasSnapshot && facts.ShowsNext;
        PerformanceStat unlockRow = hasRewards
            ? Next("stat.quota_unlock", "field_operations", "NEXT UNLOCK", facts.UnlockCount, facts.Unlocks)
            : default;
        PerformanceStat grantRow = hasRewards
            ? Next("stat.quota_grant", "deeper_pockets", "NEXT GRANT", facts.GrantCount, facts.Grants)
            : default;

        return new EmployeeFileQuotaCard(
            CardTitle,
            caption,
            progressText,
            fill,
            quotaMet,
            daysBadge,
            daysUrgent,
            hasRewards,
            unlockRow,
            grantRow);
    }

    // CURRENT QUOTA and DAYS LEFT always; NEXT UNLOCK and NEXT GRANT only while the host shows what
    // completing the quota gives. Numbers are invariant without thousands separators, as vanilla's
    // monitor writes them.
    internal static PerformanceStat[] Rows(
        in QuotaBlockFacts facts, int quotaFulfilled, int profitQuota, int daysUntilDeadline, bool deadlineReached)
    {
        string quota = "QUOTA " + facts.Quota.ToString(CultureInfo.InvariantCulture);
        string name = Clean(facts.QuotaName).ToUpperInvariant();
        var current = new PerformanceStat("stat.quota_current", "scavenger", "CURRENT QUOTA",
            "$" + quotaFulfilled.ToString(CultureInfo.InvariantCulture)
                + " / $" + profitQuota.ToString(CultureInfo.InvariantCulture),
            name.Length == 0 ? quota : quota + ": " + name, plainText: true);
        var days = new PerformanceStat("stat.quota_days", "adrenaline_rush", "DAYS LEFT",
            deadlineReached ? "NOW" : Math.Max(0, daysUntilDeadline).ToString(CultureInfo.InvariantCulture),
            null, plainText: true);
        if (!facts.ShowsNext)
            return new[] { current, days };

        return new[]
        {
            current,
            days,
            Next("stat.quota_unlock", "field_operations", "NEXT UNLOCK", facts.UnlockCount, facts.Unlocks),
            Next("stat.quota_grant", "deeper_pockets", "NEXT GRANT", facts.GrantCount, facts.Grants)
        };
    }

    // The count is the value and the list the context; an empty group, or a list that cleans to
    // nothing, reads NONE without a context line.
    private static PerformanceStat Next(string key, string iconKey, string label, int count, string text)
    {
        string context = Clean(text);
        return count <= 0 || context.Length == 0
            ? new PerformanceStat(key, iconKey, label, None, null, plainText: true)
            : new PerformanceStat(key, iconKey, label, count.ToString(CultureInfo.InvariantCulture), context, plainText: true);
    }

    // One line of plain text: each whitespace run (line breaks and tabs included) becomes one space,
    // other control characters are dropped, the ends are trimmed and " · " shows as ": ".
    private static string Clean(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var builder = new StringBuilder(text.Length);
        bool space = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                space = builder.Length > 0;
                continue;
            }
            if (char.IsControl(c))
                continue;
            if (space)
            {
                builder.Append(' ');
                space = false;
            }
            builder.Append(c);
        }
        return builder.Replace(DotSeparator, ": ").ToString();
    }
}

/// <summary>
/// Unity-free model for the pinned <c>QUOTA &amp; REWARDS</c> card on <c>EMPLOYEE FILE</c>.
/// </summary>
internal readonly struct EmployeeFileQuotaCard
{
    internal readonly string Title;
    internal readonly string QuotaCaption;
    internal readonly string ProgressText;
    internal readonly float ProgressFill;
    internal readonly bool QuotaMet;
    internal readonly string DaysLeftBadge;
    internal readonly bool DaysUrgent;
    internal readonly bool HasRewardRows;
    internal readonly PerformanceStat UnlockRow;
    internal readonly PerformanceStat GrantRow;

    internal EmployeeFileQuotaCard(
        string title,
        string quotaCaption,
        string progressText,
        float progressFill,
        bool quotaMet,
        string daysLeftBadge,
        bool daysUrgent,
        bool hasRewardRows,
        PerformanceStat unlockRow,
        PerformanceStat grantRow)
    {
        Title = title;
        QuotaCaption = quotaCaption;
        ProgressText = progressText;
        ProgressFill = progressFill;
        QuotaMet = quotaMet;
        DaysLeftBadge = daysLeftBadge;
        DaysUrgent = daysUrgent;
        HasRewardRows = hasRewardRows;
        UnlockRow = unlockRow;
        GrantRow = grantRow;
    }
}

/// <summary>
/// Builds the lifetime career statistics sections shown under <c>PERFORMANCE RECORD</c>.
/// Live quota state lives exclusively in the pinned <c>QUOTA &amp; REWARDS</c> card above it.
/// </summary>
internal static class EmployeeFileRecordSections
{
    internal static PerformanceCluster[] Build(EmployeeStatisticsData stats, bool lethalCctv, bool contracted)
    {
        stats ??= new EmployeeStatisticsData();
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
        if (lethalCctv)
        {
            sections.Add(new PerformanceCluster("CCTV", new[]
            {
                new PerformanceStat("stat.cctv_alarms", "escape_protocol", "ALARMS SET OFF", stats.cctvAlarmsSetOff.ToString("N0"), null),
                new PerformanceStat("stat.cctv_hacks", "turret_hacker", "DEVICES HACKED", stats.cctvDevicesHacked.ToString("N0"), null),
                new PerformanceStat("stat.cctv_time", "chameleon", "TIME SPENT ON CCTV", EmployeeStatisticsData.FormatDuration(stats.timeSpentOnCctvSeconds), null)
            }));
        }
        if (contracted)
        {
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
        }
        return sections.ToArray();
    }
}

/// <summary>The host's quota facts, in the order of Core's <c>QuotaStatusSnapshot.TryRead</c>.</summary>
internal readonly struct QuotaBlockFacts
{
    internal readonly int Quota;
    internal readonly string QuotaName;
    internal readonly bool ShowsNext;
    internal readonly int UnlockCount;
    internal readonly string Unlocks;
    internal readonly int GrantCount;
    internal readonly string Grants;

    internal QuotaBlockFacts(
        int quota, string quotaName, bool showsNext, int unlockCount, string unlocks, int grantCount, string grants)
    {
        Quota = quota;
        QuotaName = quotaName;
        ShowsNext = showsNext;
        UnlockCount = unlockCount;
        Unlocks = unlocks;
        GrantCount = grantCount;
        Grants = grants;
    }
}
