using System.Collections.Generic;

namespace Y4NGZUpgrades.Gui;

/// <summary>Which page an upgrade's side panel was opened from (#806 A9).</summary>
internal enum InspectorNodeKind
{
    /// <summary>The separate-mode UPGRADES page, or an upgrade with no tree node.</summary>
    Upgrades,
    /// <summary>A node of the GENERAL tab: no class, no gate, no requirements.</summary>
    General,
    /// <summary>A node of a class tree.</summary>
    ClassTree,
}

/// <summary>What the inspector's purchase button says (#806 A9): the one label decision, kept Unity-free.</summary>
internal enum InspectorPurchaseState
{
    /// <summary>The last rank is owned: <c>OWNED</c>.</summary>
    Owned,
    /// <summary>A client still waits for the host's settings.</summary>
    WaitingForHost,
    /// <summary>A class-tree node whose gate or requirement is shut: <c>LOCKED</c>. The REQUIRES block names a missing perk; the tree's row plate shows the class-rank gate.</summary>
    Locked,
    /// <summary>The next rank can be bought, affordable or not: <c>BUY RANK n - price</c>.</summary>
    Buy,
}

/// <summary>One requirement of a node and how many ranks of it the player owns.</summary>
internal readonly struct InspectorRequirement
{
    internal readonly string Name;
    internal readonly int OwnedRanks;

    internal InspectorRequirement(string name, int ownedRanks)
    {
        Name = name ?? string.Empty;
        OwnedRanks = ownedRanks;
    }
}

/// <summary>One REQUIRES row: the text on the left, the word or count on the right, and whether it is met.</summary>
internal readonly struct InspectorRequirementRow
{
    internal readonly string Name;
    internal readonly string State;
    internal readonly bool Met;

    internal InspectorRequirementRow(string name, string state, bool met)
    {
        Name = name;
        State = state;
        Met = met;
    }
}

/// <summary>
/// The upgrade side panel's status line and REQUIRES rows (A9 "Side panel"), Unity-free so the checks
/// pin the text. A requirement is met at one owned rank, the rule <c>GetUpgradeLock</c> uses.
/// </summary>
internal static class InspectorRequirements
{
    internal const string OwnedWord = "OWNED";
    internal const string NotOwnedWord = "NOT OWNED";

    internal const string LockedLabel = "LOCKED";
    internal const string OwnedLabel = "OWNED";
    internal const string WaitingLabel = "WAITING FOR HOST SETTINGS";

    /// <summary>
    /// The button's state. Maxed wins, then the wait for the host, then a shut gate or requirement on a node
    /// that has a tree entry (a row with none has no lock to show), else the buy button.
    /// </summary>
    internal static InspectorPurchaseState PurchaseState(bool maxed, bool waitingForHost, bool gateLocked,
        bool requirementLocked, bool hasTreeNode)
    {
        if (maxed)
            return InspectorPurchaseState.Owned;
        if (waitingForHost)
            return InspectorPurchaseState.WaitingForHost;
        if ((gateLocked || requirementLocked) && hasTreeNode)
            return InspectorPurchaseState.Locked;
        return InspectorPurchaseState.Buy;
    }

    /// <summary>The button's label; <paramref name="price"/> is the formatted price of rank <paramref name="nextRank"/>.</summary>
    internal static string PurchaseLabel(InspectorPurchaseState state, int nextRank, string price)
    {
        switch (state)
        {
            case InspectorPurchaseState.Owned:
                return OwnedLabel;
            case InspectorPurchaseState.WaitingForHost:
                return WaitingLabel;
            case InspectorPurchaseState.Locked:
                return LockedLabel;
            default:
                return "BUY RANK " + nextRank + " - " + price;
        }
    }

    /// <summary><c>RANK n / m   GENERAL</c> on a GENERAL node, else <c>RANK n / m</c>.</summary>
    internal static string StatusLine(InspectorNodeKind kind, int rank, int maxRank)
    {
        string line = "RANK " + rank + " / " + maxRank;
        return kind == InspectorNodeKind.General ? line + "   GENERAL" : line;
    }

    /// <summary>
    /// The rows of the REQUIRES block: one per required upgrade, owned or not. Empty (no block) when the node
    /// requires nothing, and always empty for UPGRADES and GENERAL nodes.
    /// </summary>
    internal static IReadOnlyList<InspectorRequirementRow> Rows(
        InspectorNodeKind kind,
        IReadOnlyList<InspectorRequirement> requirements)
    {
        var rows = new List<InspectorRequirementRow>();
        if (kind != InspectorNodeKind.ClassTree)
            return rows;

        if (requirements != null)
        {
            for (int i = 0; i < requirements.Count; i++)
            {
                bool owned = requirements[i].OwnedRanks > 0;
                rows.Add(new InspectorRequirementRow(
                    requirements[i].Name.ToUpperInvariant(), owned ? OwnedWord : NotOwnedWord, owned));
            }
        }

        return rows;
    }
}
