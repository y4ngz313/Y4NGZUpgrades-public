using System;
using System.Globalization;
using System.Text;

namespace Y4NGZUpgrades.Gui;

// The Employee File QUOTA rows. The quota number, its name and what completing it unlocks and grants
// are the host's facts from Core's QuotaStatusSnapshot; the money and the days left are this peer's
// live vanilla values. Every row is plain text, so markup in host-sent text prints as written.
// Unity-free so MenuInteractionChecks pins the rule.
internal static class EmployeeFileQuotaRows
{
    internal const string Title = "QUOTA";

    private const string None = "NONE";
    // The menu font's coverage of the middle dot is unchecked, so this separator shows as a colon.
    private const string DotSeparator = " \u00B7 ";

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
