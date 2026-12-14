using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Y4NGZUpgrades.Gui;

/// <summary>How the inspector shows an upgrade's ranks.</summary>
internal enum UpgradeRankFormKind
{
    /// <summary>One rank: an <c>UNLOCK</c> row and its price.</summary>
    Single,

    /// <summary>Every rank is the same stats with other numbers: one line per stat, the value owned, an arrow, the next value.</summary>
    Number,

    /// <summary>Ranks add or change different effects: numbered rows, a tick on owned rows, the next row lit with its price.</summary>
    Mixed,
}

/// <summary>One stat of a <see cref="UpgradeRankFormKind.Number"/> upgrade: its label and its value at every rank.</summary>
internal sealed class UpgradeRankStat
{
    internal readonly string Label;
    internal readonly string[] Values;

    internal UpgradeRankStat(string label, string[] values)
    {
        Label = label;
        Values = values;
    }
}

/// <summary>
/// Picks an upgrade's rank form from its rank lines, Unity-free. A rank line is clauses split at <c>", "</c> and
/// <c>"; "</c>; a clause is a number (sign, decimals and a <c>%</c>, <c>s</c>, <c>m</c> or <c>x</c> unit allowed) then its
/// label. The form is <see cref="UpgradeRankFormKind.Number"/> when every rank has the same clause count and each clause's
/// label is the same at every rank, so only the numbers change; otherwise <see cref="UpgradeRankFormKind.Mixed"/>.
/// </summary>
internal static class UpgradeRankForm
{
    /// <summary>The rank number column of a mixed row, in menu units: the author's <c>DetailNumberIndent</c>.</summary>
    internal const int NumberIndent = 22;

    private static readonly Regex Clause = new Regex(
        @"^(?<value>[+-]?\d+(?:\.\d+)?(?:%|s|m|x)?)\s+(?<label>[^\d].*)$",
        RegexOptions.CultureInvariant);

    private static readonly string[] ClauseSeparators = { ", ", "; " };

    /// <summary>
    /// The form of an upgrade with <paramref name="rankEffects"/> (one line per rank, rank 1 first); for a number upgrade,
    /// <paramref name="stats"/> holds its stats in line order, else it is empty.
    /// </summary>
    internal static UpgradeRankFormKind Classify(IReadOnlyList<string> rankEffects, out IReadOnlyList<UpgradeRankStat> stats)
    {
        stats = Array.Empty<UpgradeRankStat>();
        if (rankEffects == null || rankEffects.Count <= 1)
            return UpgradeRankFormKind.Single;

        string[] labels = null;
        var values = new List<string[]>();
        for (int rank = 0; rank < rankEffects.Count; rank++)
        {
            string line = (rankEffects[rank] ?? "").Trim().TrimEnd('.');
            string[] clauses = line.Split(ClauseSeparators, StringSplitOptions.None);
            if (labels == null)
            {
                labels = new string[clauses.Length];
                for (int i = 0; i < clauses.Length; i++)
                    values.Add(new string[rankEffects.Count]);
            }
            else if (clauses.Length != labels.Length)
            {
                return UpgradeRankFormKind.Mixed;
            }

            for (int i = 0; i < clauses.Length; i++)
            {
                Match match = Clause.Match(clauses[i].Trim());
                if (!match.Success)
                    return UpgradeRankFormKind.Mixed;
                string label = match.Groups["label"].Value.Trim();
                if (rank == 0)
                    labels[i] = label;
                else if (!string.Equals(labels[i], label, StringComparison.OrdinalIgnoreCase))
                    return UpgradeRankFormKind.Mixed;
                values[i][rank] = match.Groups["value"].Value;
            }
        }

        var result = new UpgradeRankStat[labels.Length];
        for (int i = 0; i < labels.Length; i++)
            result[i] = new UpgradeRankStat(labels[i], values[i]);
        stats = result;
        return UpgradeRankFormKind.Number;
    }
}
