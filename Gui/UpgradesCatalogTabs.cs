using System;
using System.Collections.Generic;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Gui;

internal enum UpgradesSubTab
{
    Enforcer,
    Ghost,
    Technician,
    Foreman,
    Owned,
}

/// <summary>
/// Pure, Unity-free class and owned sub-tab filtering for the <c>UPGRADES</c> (<c>SeparateCatalog</c>)
/// page (#2226 D12). Empty sub-tabs (0 matching entries) are hidden automatically.
/// </summary>
internal static class UpgradesCatalogTabs
{
    private static readonly UpgradesSubTab[] OrderedCandidates =
    {
        UpgradesSubTab.Enforcer,
        UpgradesSubTab.Ghost,
        UpgradesSubTab.Technician,
        UpgradesSubTab.Foreman,
        UpgradesSubTab.Owned,
    };

    internal static string DisplayName(UpgradesSubTab tab)
    {
        switch (tab)
        {
            case UpgradesSubTab.Enforcer:
                return "ENFORCER";
            case UpgradesSubTab.Ghost:
                return "GHOST";
            case UpgradesSubTab.Technician:
                return "TECHNICIAN";
            case UpgradesSubTab.Foreman:
                return "FOREMAN";
            case UpgradesSubTab.Owned:
                return "OWNED";
            default:
                return tab.ToString().ToUpperInvariant();
        }
    }

    /// <summary>
    /// Resolves which class sub-tab owns an imported row: honours any configured class tree
    /// (<c>Enforcer</c>, <c>Ghost</c>, <c>Technician</c>, <c>Foreman</c>), and falls back to the
    /// row's authored home class when its tree is <see cref="UpgradeTree.General"/> so no row is
    /// orphaned under <see cref="LguCatalogPreset.Full"/>.
    /// </summary>
    internal static UpgradeTree ClassifyTree(UpgradeTree configuredTree, UpgradeTree authoredHomeTree)
    {
        switch (configuredTree)
        {
            case UpgradeTree.Enforcer:
            case UpgradeTree.Ghost:
            case UpgradeTree.Technician:
            case UpgradeTree.Foreman:
                return configuredTree;
            default:
                return authoredHomeTree;
        }
    }

    internal static bool Matches(UpgradesSubTab tab, UpgradeTree classifiedTree, int ownedLevel)
    {
        switch (tab)
        {
            case UpgradesSubTab.Enforcer:
                return classifiedTree == UpgradeTree.Enforcer;
            case UpgradesSubTab.Ghost:
                return classifiedTree == UpgradeTree.Ghost;
            case UpgradesSubTab.Technician:
                return classifiedTree == UpgradeTree.Technician;
            case UpgradesSubTab.Foreman:
                return classifiedTree == UpgradeTree.Foreman;
            case UpgradesSubTab.Owned:
                return ownedLevel > 0;
            default:
                return false;
        }
    }

    internal static List<UpgradesSubTab> AvailableTabs<T>(
        IReadOnlyList<T> nodes,
        Func<T, UpgradeTree> classifiedTreeOf,
        Func<T, int> ownedLevelOf)
    {
        var result = new List<UpgradesSubTab>(OrderedCandidates.Length);
        if (nodes == null || nodes.Count == 0 || classifiedTreeOf == null || ownedLevelOf == null)
            return result;

        for (int t = 0; t < OrderedCandidates.Length; t++)
        {
            UpgradesSubTab candidate = OrderedCandidates[t];
            for (int i = 0; i < nodes.Count; i++)
            {
                T node = nodes[i];
                if (Matches(candidate, classifiedTreeOf(node), ownedLevelOf(node)))
                {
                    result.Add(candidate);
                    break;
                }
            }
        }

        return result;
    }

    internal static UpgradesSubTab ResolveActiveTab(
        IReadOnlyList<UpgradesSubTab> availableTabs,
        UpgradesSubTab rememberedTab)
    {
        if (availableTabs == null || availableTabs.Count == 0)
            return UpgradesSubTab.Enforcer;
        for (int i = 0; i < availableTabs.Count; i++)
        {
            if (availableTabs[i] == rememberedTab)
                return rememberedTab;
        }
        return availableTabs[0];
    }

    internal static List<T> FilterNodes<T>(
        IReadOnlyList<T> nodes,
        UpgradesSubTab activeTab,
        Func<T, UpgradeTree> classifiedTreeOf,
        Func<T, int> ownedLevelOf)
    {
        var result = new List<T>(nodes?.Count ?? 0);
        if (nodes == null || nodes.Count == 0 || classifiedTreeOf == null || ownedLevelOf == null)
            return result;

        for (int i = 0; i < nodes.Count; i++)
        {
            T node = nodes[i];
            if (Matches(activeTab, classifiedTreeOf(node), ownedLevelOf(node)))
                result.Add(node);
        }

        return result;
    }
}
