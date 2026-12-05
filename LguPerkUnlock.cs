using System;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Grants native perk ranks for ranks owned in registered LGU rows. Both the granted rank and
    /// its per-save threshold marker are written by the manager's single SetLevel save. The
    /// decisions (may this pass run, how many ranks a class holds, which perk a grant raises) are
    /// <see cref="LguPerkGrantRules"/>; this reads the live catalog and save for them.
    /// </summary>
    internal static class LguPerkUnlock
    {
        private static bool _initialized;
        private static bool _granting;

        internal static void Initialize()
        {
            if (_initialized)
                return;
            _initialized = true;
            Y4NGZUpgradeManager.UpgradesChanged += OnUpgradesChanged;
            OnUpgradesChanged();
        }

        private static void OnUpgradesChanged()
        {
            if (_granting)
                return;

            // In particular, the default-off path must never touch save state or write a file.
            int threshold = Plugin.ProgressionConfig?.LguPerkUnlockEveryNRanks?.Value ?? 0;
            if (threshold <= 0 || !Plugin.LguIntegrationActive || !LguUpgradeBridge.IsReady
                || Plugin.LguUpgradeMode == LguUpgradeMode.LguOnly
                || !Y4NGZUpgradeManager.HasCurrentSave)
                return;

            UpgradeSaveState state = Y4NGZUpgradeManager.CurrentSaveState;
            string saveKey = Y4NGZUpgradeManager.CurrentSaveKey;
            if (state == null || string.IsNullOrWhiteSpace(saveKey))
                return;

            // The skill-tree settings decide which perks are open, so a pass runs only on
            // settings that belong to this save: none while a lobby client waits for the host's,
            // and none while leaving or joining has moved one of the two but not yet the other.
            // The catalog pass, or the save switch, that completes the move raises this event again.
            bool lobbySave = saveKey.StartsWith(SaveIdentityNames.HostKeyPrefix, StringComparison.OrdinalIgnoreCase);
            if (!LguPerkGrantRules.SettingsMatchSave(UpgradeTreeSettingsSource.Source, lobbySave))
                return;

            _granting = true;
            try
            {
                for (int classIndex = 0; classIndex < state.LguPerkUnlockThresholds.Length; classIndex++)
                {
                    Y4NGZSkillTreeClass treeClass = (Y4NGZSkillTreeClass)classIndex;
                    int importedRanks = LguPerkGrantRules.CountLguRanks(treeClass, LiveCatalog.Instance);
                    int available = importedRanks / threshold;
                    while (state.LguPerkUnlockThresholds[classIndex] < available)
                    {
                        if (!SameSave(state, saveKey)
                            || !LguPerkGrantRules.TrySelectNativeRank(treeClass, LiveCatalog.Instance,
                                out UpgradeCatalogTable.Entry entry, out int previousLevel, out string perkName))
                            break;

                        // Stage the marker on this save before the manager writes its rank.
                        // The guarded setter refuses a newly resolved, different save scope.
                        state.Levels.TryGetValue(entry.Id, out int previousFullRank);
                        state.UniqueLevels.TryGetValue(entry.Id, out int previousUniqueRank);
                        int claimed = state.LguPerkUnlockThresholds[classIndex];
                        state.LguPerkUnlockThresholds[classIndex] = claimed + 1;
                        bool applied;
                        try
                        {
                            applied = Y4NGZUpgradeManager.TrySetLevelForSave(
                                entry.Id, previousLevel + 1, saveKey, state);
                        }
                        catch
                        {
                            // A listener can throw after the old save's rank and marker committed.
                            if (!HasRankAdvanced(state, entry.Id, previousFullRank, previousUniqueRank))
                            {
                                state.LguPerkUnlockThresholds[classIndex] = claimed;
                                Y4NGZUpgradeManager.Save();
                            }
                            throw;
                        }

                        if (!applied
                            || !HasRankAdvanced(state, entry.Id, previousFullRank, previousUniqueRank))
                        {
                            state.LguPerkUnlockThresholds[classIndex] = claimed;
                            // A scope switch can have persisted the staged marker; save its rollback.
                            Y4NGZUpgradeManager.Save();
                            break;
                        }

                        // Inspect the original state above, not GetLevel on the now-current save:
                        // another event listener may have switched saves after the grant committed.
                        Gui.PurchaseMenu.ShowPerkUnlockPopup(perkName);
                    }

                    if (!SameSave(state, saveKey))
                        break;
                }
            }
            finally
            {
                _granting = false;
            }
        }

        private static bool HasRankAdvanced(
            UpgradeSaveState state, string id, int previousFullRank, int previousUniqueRank)
        {
            state.Levels.TryGetValue(id, out int fullRank);
            state.UniqueLevels.TryGetValue(id, out int uniqueRank);
            return fullRank > previousFullRank || uniqueRank > previousUniqueRank;
        }

        private static bool SameSave(UpgradeSaveState state, string key)
        {
            return ReferenceEquals(state, Y4NGZUpgradeManager.CurrentSaveState)
                && string.Equals(key, Y4NGZUpgradeManager.CurrentSaveKey,
                    StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The live catalog and save, read through the upgrade manager.</summary>
        private sealed class LiveCatalog : ILguPerkGrantCatalog
        {
            internal static readonly LiveCatalog Instance = new LiveCatalog();

            public Y4NGZSkillTreeNodeDefinition NodeOf(string id) => Y4NGZUpgradeManager.GetSkillTreeNode(id);

            public Y4NGZUpgradeDefinition DefinitionOf(string id) => Y4NGZUpgradeManager.GetUpgradeNode(id)?.Definition;

            public bool IsFamilyPending(string id) => Y4NGZUpgradeManager.IsFamilyPending(id);

            public int LevelOf(string id) => Y4NGZUpgradeManager.GetLevel(id);

            public UpgradeLock LockOf(Y4NGZSkillTreeNodeDefinition node, int level) =>
                Y4NGZUpgradeManager.GetUpgradeLock(node, level);
        }
    }
}
