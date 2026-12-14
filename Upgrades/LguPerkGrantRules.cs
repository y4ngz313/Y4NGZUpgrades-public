using System.Collections.Generic;

namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>
    /// What a perk grant reads from the live catalog and save. The plugin answers from the upgrade
    /// manager; the checks answer from a resolved fixture.
    /// </summary>
    internal interface ILguPerkGrantCatalog
    {
        /// <summary>The registered row's tree node; null when the row is not registered.</summary>
        Y4NGZSkillTreeNodeDefinition NodeOf(string id);

        /// <summary>The registered row's definition (the ladder sold here); null when not registered.</summary>
        Y4NGZUpgradeDefinition DefinitionOf(string id);

        /// <summary>True while the row's native family waits for its provider to decide its mode.</summary>
        bool IsFamilyPending(string id);

        /// <summary>The row's live level on the current save.</summary>
        int LevelOf(string id);

        /// <summary>The one lock rule every buy path uses (gate and requirements).</summary>
        UpgradeLock LockOf(Y4NGZSkillTreeNodeDefinition node, int level);
    }

    /// <summary>
    /// The decisions of the LGU perk unlock (#806), Unity-free so the checks run them: whether a
    /// grant pass may write into the live save at all, how many LGU ranks count toward a class, and
    /// which native rank a grant raises. <c>LguPerkUnlock</c> owns the save writes and the popup.
    /// </summary>
    internal static class LguPerkGrantRules
    {
        /// <summary>
        /// Whether a grant pass may run: the settings that decide which perks are open must belong
        /// to the save the grant writes into. This player's own settings (<see cref="UpgradeRulesSource.Local"/>)
        /// grant only into this player's own save, the host's settings only into the lobby save
        /// (the host-keyed one). A client whose host sent no usable settings runs the lobby on its
        /// own settings by design, so either save is theirs. A client still waiting for the host's
        /// settings grants nothing. Leaving or joining a lobby moves the settings and the save one
        /// after the other; this refuses every pass in between.
        /// </summary>
        /// <param name="lobbySave">The live save is keyed to a lobby host's save identity.</param>
        internal static bool SettingsMatchSave(UpgradeRulesSource source, bool lobbySave)
        {
            switch (source)
            {
                case UpgradeRulesSource.Local:
                    return !lobbySave;
                case UpgradeRulesSource.Host:
                    return lobbySave;
                case UpgradeRulesSource.LocalFallback:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Ranks owned in registered LGU rows for this class. SingleTree uses the row's home class;
        /// otherwise the resolved tree of a row in the class trees, the Tree setting of a row on the UPGRADES
        /// page. A row whose Tree is GENERAL counts toward no class.
        /// </summary>
        internal static int CountLguRanks(Y4NGZSkillTreeClass treeClass, ILguPerkGrantCatalog catalog)
        {
            UpgradeTree tree = UpgradeTreeRules.FromClass(treeClass);
            int ranks = 0;
            IReadOnlyList<UpgradeCatalogTable.Entry> entries = UpgradeCatalogTable.All;
            for (int i = 0; i < entries.Count; i++)
            {
                UpgradeCatalogTable.Entry entry = entries[i];
                if (!entry.IsImported)
                    continue;
                Y4NGZSkillTreeNodeDefinition node = catalog.NodeOf(entry.Id);
                if (node != null && (node.Tree == UpgradeTree.Single ? entry.TreeClass == treeClass : node.Tree == tree))
                    ranks += catalog.LevelOf(entry.Id);
            }
            return ranks;
        }

        /// <summary>
        /// The native perk a grant raises: an unmaxed tree node of this class that the one lock rule
        /// leaves open (gate and requirements), lowest tier first, then catalog order. False when
        /// none is open.
        /// </summary>
        internal static bool TrySelectNativeRank(
            Y4NGZSkillTreeClass treeClass,
            ILguPerkGrantCatalog catalog,
            out UpgradeCatalogTable.Entry selected,
            out int previousLevel,
            out string selectedName)
        {
            selected = null;
            previousLevel = 0;
            selectedName = null;
            UpgradeTree tree = UpgradeTreeRules.FromClass(treeClass);
            int lowestTier = int.MaxValue;
            // Catalog order, so the first row of the lowest tier wins a tie.
            IReadOnlyList<UpgradeCatalogTable.Entry> entries = UpgradeCatalogTable.All;
            for (int i = 0; i < entries.Count; i++)
            {
                UpgradeCatalogTable.Entry entry = entries[i];
                if (entry.IsImported || catalog.IsFamilyPending(entry.Id))
                    continue;

                Y4NGZSkillTreeNodeDefinition node = catalog.NodeOf(entry.Id);
                if (node == null || node.FlatCatalog
                    || (node.Tree == UpgradeTree.Single ? entry.TreeClass != treeClass : node.Tree != tree)
                    || node.Tier >= lowestTier)
                    continue;

                Y4NGZUpgradeDefinition definition = catalog.DefinitionOf(entry.Id);
                if (definition == null)
                    continue;
                int level = catalog.LevelOf(entry.Id);
                if (level >= definition.MaxTier || catalog.LockOf(node, level) != UpgradeLock.None)
                    continue;

                selected = entry;
                previousLevel = level;
                selectedName = definition.Name;
                lowestTier = node.Tier;
            }
            return selected != null;
        }
    }
}
