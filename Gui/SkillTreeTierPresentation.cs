using System;
using System.Collections.Generic;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Gui;

internal static class SkillTreeTierPresentation
{
    internal const int NoTier = -1;

    /// <summary>The tree row a tier names: the drawn tree has rows 1-4, so authored tiers clamp to them.</summary>
    internal static int BandTier(int tier) => Math.Max(1, Math.Min(4, tier));

    /// <summary>
    /// The tab the PERKS page opens on (#806): the tab of the node last selected on a tree page when
    /// that tab exists (GENERAL's included), else the remembered tab when it still exists, else the
    /// first tab - a host snapshot can empty GENERAL out from under a remembered selection. With
    /// <paramref name="keepRemembered"/> (a catalog redraw moved the tab off the selection's, see
    /// <see cref="PinsSelectionTab"/>) the remembered tab wins over the selection's tree, but only while it
    /// exists and <paramref name="hasNodes"/> says it still holds a node (null: every tab does); a vanished or
    /// emptied pinned tab falls back to the selection's own tab, and only then to the first tab. Unpinned, an
    /// empty remembered tab is kept like any other.
    /// </summary>
    internal static UpgradeTree ActiveTab(IReadOnlyList<UpgradeTree> tabs, UpgradeTree remembered,
        UpgradeTree? selectedNodeTree, bool keepRemembered = false, Func<UpgradeTree, bool> hasNodes = null)
    {
        bool selectionTab = selectedNodeTree.HasValue && Contains(tabs, selectedNodeTree.Value);
        if (!keepRemembered && selectionTab)
            return selectedNodeTree.Value;
        if (Contains(tabs, remembered) && (!keepRemembered || hasNodes == null || hasNodes(remembered)))
            return remembered;
        return selectionTab ? selectedNodeTree.Value : tabs[0];
    }

    /// <summary>
    /// True when a catalog redraw draws the focused upgrade's tab (<paramref name="focusedTree"/>) although the
    /// selected upgrade sits on another one (<paramref name="selectionTree"/>, null when it is on no tab): the
    /// selection then pins that tab, so repaints keep the focused upgrade on screen.
    /// </summary>
    internal static bool PinsSelectionTab(UpgradeTree? selectionTree, UpgradeTree focusedTree) =>
        selectionTree.HasValue && selectionTree.Value != focusedTree;

    private static bool Contains(IReadOnlyList<UpgradeTree> tabs, UpgradeTree tree)
    {
        for (int i = 0; i < tabs.Count; i++)
        {
            if (tabs[i] == tree)
                return true;
        }
        return false;
    }

    /// <summary>
    /// The planned-node copy of a locked row, the one with no upgrade behind it (#806; DescribeSkillTreeLock).
    /// A shut gate wins and says how many more class ranks it needs (<c>NEEDS 3 MORE ENFORCER RANKS</c>); else
    /// unmet requirements are named (<c>REQUIRES PALLBEARER + LONE WOLF</c>). Null when nothing is shut. A live
    /// upgrade's button and state come from <see cref="InspectorRequirements.PurchaseState"/> and
    /// <see cref="InspectorRequirements.PurchaseLabel"/>.
    /// </summary>
    internal static string LockText(UpgradeLock locks, string className, int ranksNeeded,
        IReadOnlyList<string> missingRequirementNames)
    {
        if ((locks & UpgradeLock.Gate) != 0)
            return GateLockText(className, ranksNeeded);
        if ((locks & UpgradeLock.Requires) != 0)
            return RequiresLockText(missingRequirementNames);
        return null;
    }

    /// <summary>One class rank is <c>RANK</c>, more are <c>RANKS</c>; at least one is always needed.</summary>
    internal static string GateLockText(string className, int ranksNeeded)
    {
        int needed = Math.Max(1, ranksNeeded);
        return "NEEDS " + needed + " MORE " + (className ?? string.Empty).ToUpperInvariant() +
            (needed == 1 ? " RANK" : " RANKS");
    }

    /// <summary><c>REQUIRES </c> and the names not yet owned, upper-case, joined with <c> + </c>.</summary>
    internal static string RequiresLockText(IReadOnlyList<string> missingRequirementNames)
    {
        if (missingRequirementNames == null || missingRequirementNames.Count == 0)
            return null;
        var names = new string[missingRequirementNames.Count];
        for (int i = 0; i < names.Length; i++)
            names[i] = (missingRequirementNames[i] ?? string.Empty).ToUpperInvariant();
        return "REQUIRES " + string.Join(" + ", names);
    }
}
