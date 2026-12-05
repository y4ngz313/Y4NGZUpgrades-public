using System;
using System.Collections.Generic;

namespace Y4NGZUpgrades.Gui;

// Which Employee File COLLECTION and AMMUNITION rows show (#1523 D3). Unity-free so
// MenuInteractionChecks pins the rule.
internal static class EmployeeFileCollectionRows
{
    internal const string GeneralPerksLabel = "GENERAL PERKS";

    // #806: the perk rows of COLLECTION follow the PERKS page in both layouts. The four class rows come
    // as given (today's order); GENERAL PERKS follows them only when the General tree holds a node, so a
    // lobby whose rules put nothing in GENERAL never gains a row.
    internal static IReadOnlyList<(string label, int owned, int total)> PerkRows(
        IReadOnlyList<(string label, int owned, int total)> classRows, (int owned, int total) general)
    {
        if (general.total <= 0)
            return classRows;

        var rows = new List<(string label, int owned, int total)>(classRows.Count + 1);
        rows.AddRange(classRows);
        rows.Add((GeneralPerksLabel, general.owned, general.total));
        return rows;
    }

    // Sum all candidates before the visibility filters compact their lists in place.
    internal static (int owned, int total) Totals(IReadOnlyList<(string label, int owned, int total)> candidates)
    {
        int owned = 0;
        int total = 0;
        for (int i = 0; i < candidates.Count; i++)
        {
            owned += Math.Max(0, candidates[i].owned);
            total += Math.Max(0, candidates[i].total);
        }
        return (owned, total);
    }

    internal static void KeepOwned(List<(string label, int owned, int total)> rows)
        => rows.RemoveAll(row => row.owned <= 0);

    // Keep the reserve with its family index so binding never queries the provider twice.
    internal static void KeepStockedAmmo(List<(int index, int reserve)> rows)
        => rows.RemoveAll(row => row.reserve <= 0);
}
