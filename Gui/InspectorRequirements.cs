using System.Collections.Generic;

namespace Y4NGZUpgrades.Gui;

/// <summary>Which page an upgrade's side panel was opened from.</summary>
internal enum InspectorNodeKind
{
    /// <summary>The separate-mode UPGRADES page, or an upgrade with no tree node.</summary>
    Upgrades,
    /// <summary>A node of the GENERAL tab: no class, no gate, no requirements.</summary>
    General,
    /// <summary>A node of a class tree.</summary>
    ClassTree,
}

/// <summary>What the inspector's purchase button says, kept Unity-free.</summary>
internal enum InspectorPurchaseState
{
    /// <summary>The last rank is owned: <c>MAXED</c>.</summary>
    Owned,
    /// <summary>A client still waits for the host's settings.</summary>
    WaitingForHost,
    /// <summary>A node whose gate or requirement is shut.</summary>
    Locked,
    /// <summary>The gate is open but the wallet is short.</summary>
    Shortfall,
    /// <summary>The next rank is available at the quoted price.</summary>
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

/// <summary>One requirement line and whether it is met.</summary>
internal readonly struct InspectorRequirementRow
{
    internal readonly string Name;
    internal readonly bool Met;

    internal InspectorRequirementRow(string name, bool met)
    {
        Name = name;
        Met = met;
    }
}

/// <summary>
/// The upgrade side panel's requirements and purchase labels. A prerequisite is met at one owned rank.
/// </summary>
internal static class InspectorRequirements
{
    internal const string OwnedLabel = "MAXED";
    internal const string WaitingLabel = "WAITING FOR HOST SETTINGS";

    /// <summary>
    /// The button's state. Maxed wins, then the wait for the host, then a shut gate or requirement on a node
    /// that has a tree entry (a row with none has no lock to show), then the wallet check.
    /// </summary>
    internal static InspectorPurchaseState PurchaseState(bool maxed, bool waitingForHost, bool gateLocked,
        bool requirementLocked, bool hasTreeNode, int missingTokens = 0)
    {
        if (maxed)
            return InspectorPurchaseState.Owned;
        if (waitingForHost)
            return InspectorPurchaseState.WaitingForHost;
        if ((gateLocked || requirementLocked) && hasTreeNode)
            return InspectorPurchaseState.Locked;
        return missingTokens > 0 ? InspectorPurchaseState.Shortfall : InspectorPurchaseState.Buy;
    }

    /// <summary>The button's label; <paramref name="price"/> is the formatted price of rank <paramref name="nextRank"/>.</summary>
    internal static string PurchaseLabel(InspectorPurchaseState state, int nextRank, string price,
        int missingTokens = 0, string requirement = null)
    {
        switch (state)
        {
            case InspectorPurchaseState.Owned:
                return OwnedLabel;
            case InspectorPurchaseState.WaitingForHost:
                return WaitingLabel;
            case InspectorPurchaseState.Locked:
                return string.IsNullOrWhiteSpace(requirement) || requirement.Length > 28
                    ? "CHECK REQUIREMENTS" : requirement;
            case InspectorPurchaseState.Shortfall:
                return "NEED " + missingTokens + (missingTokens == 1 ? " MORE TOKEN" : " MORE TOKENS");
            default:
                if (price == "FREE")
                    return nextRank == 1 ? "UNLOCK FREE" : "RANK " + nextRank + " - FREE";
                return "BUY RANK " + nextRank + " - " + price;
        }
    }

    /// <summary>
    /// One line per prerequisite and one for a locked tier. Flat catalogs have neither.
    /// </summary>
    internal static IReadOnlyList<InspectorRequirementRow> Rows(
        InspectorNodeKind kind,
        IReadOnlyList<InspectorRequirement> requirements,
        int gateRequirement = 0,
        int lowerTierRanks = 0,
        bool combinedTree = true)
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
                    "NEEDS " + requirements[i].Name.ToUpperInvariant(), owned));
            }
        }

        if (gateRequirement > lowerTierRanks)
        {
            string progress = lowerTierRanks + "/" + gateRequirement;
            rows.Add(new InspectorRequirementRow(combinedTree
                ? "NEEDS " + gateRequirement + " RANKS IN LOWER TIERS (" + progress + ")"
                : "CLASS RANKS " + progress, false));
        }
        return rows;
    }
}
