using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Y4NGZUpgrades.Upgrades
{
    public static partial class Y4NGZUpgradeManager
    {
        // Sprinter is removed; the merge stays so legacy ranks reach its refund.
        private static readonly string[] PhysicalConditioningMergeIds =
        {
            "physical_conditioning",
            "reinforced_boots",
            "climbing_gloves"
        };
        private static readonly string[] LightFeetMergeIds =
        {
            "light_feet",
            "dont_shoot",
            "don_t_shoot",
            "grounded",
            "spatial_awareness"
        };
        private static readonly string[] RemovedUpgradeIds =
        {
            "aluminium_coils",
            "escape_protocol",
            "glow_in_the_dark",
            "lithium_batteries",
            "npc",
            "locksmith",
            "mechanical_arms",
            "sleight_of_hand",
            "predator_instinct",
            "salvager",
            "bandaids",
            "stimpack",
            "deeper_pockets",
            "shoulder_check",
            "pipe_bomb",
            "bait_bomb",
            "bait_beacon",
            "flare_burst",
            "rally_call",
            // Cut because Late Game Upgrades sells the same effects, plus Veteran. Every
            // owned rank is refunded by RemovedRankRefunds; the ids are save keys, never reused.
            "back_muscles",
            "protein_powder",
            "thick_skin",
            "physical_conditioning",
            "surefooted",
            "better_scanner",
            "quick_hands",
            "quota_guard"
        };

        internal static void NormalizeStateLevels(UpgradeSaveState state)
        {
            if (state == null)
                return;

            ApplyLegacyLevelMerges(state);

            for (int i = 0; i < RemovedUpgradeIds.Length; i++)
            {
                string removedId = RemovedUpgradeIds[i];
                if (!SkillTreeNodes.ContainsKey(removedId))
                    state.Levels.Remove(removedId);
            }

            foreach (string id in state.Levels.Keys.ToList())
            {
                // LGU's host can expose more ranks than the authored default, or
                // temporarily expose fewer. Only the live view is capped; owned
                // ranks survive provider/config changes in the persisted state.
                if (LguUpgradeBridge.IsBridgedUpgrade(id))
                {
                    if (state.Levels[id] <= 0)
                        state.Levels.Remove(id);
                    continue;
                }
                if (!Definitions.TryGetValue(id, out Y4NGZUpgradeDefinition definition))
                {
                    // A catalog row can be unregistered on purpose: its optional provider is
                    // absent, or the player switched it off in config. Keep those
                    // purchased levels dormant in the save so neither uninstalling an
                    // integration nor flipping a switch destroys progress. GetLevel still
                    // returns zero without a live definition, so the hidden upgrade cannot apply.
                    if (UpgradeCatalogTable.TryGet(id, out UpgradeCatalogTable.Entry catalogEntry))
                    {
                        int dormantLevel = Mathf.Clamp(state.Levels[id], 0, catalogEntry.MaxTier);
                        if (dormantLevel <= 0)
                            state.Levels.Remove(id);
                        else
                            state.Levels[id] = dormantLevel;
                        continue;
                    }

                    if (!SkillTreeNodes.ContainsKey(id))
                        state.Levels.Remove(id);
                    continue;
                }

                // Always the authored catalog cap, never the live definition's: a unique-only
                // variant sells fewer ranks than the row was authored with, and clamping the full
                // record to it would read a reduced MaxTier as a save migration.
                int clamped = Mathf.Clamp(state.Levels[id], 0, CatalogCapFor(id, definition));
                if (clamped <= 0)
                    state.Levels.Remove(id);
                else
                    state.Levels[id] = clamped;
            }

            NormalizeUniqueLevels(state);
        }

        /// <summary>
        /// Folds legacy ids into the rows that replaced them. RecordRemovedRankRefunds runs these
        /// same steps on a copy first, so the refund reads the full ranks normalization sees.
        /// </summary>
        private static void ApplyLegacyLevelMerges(UpgradeSaveState state)
        {
            ApplyMigrationRules(state);
            MergeLevels(state, "physical_conditioning", PhysicalConditioningMergeIds);
            MergeLevels(state, "light_feet", LightFeetMergeIds);
        }

        /// <summary>
        /// The authored rank count for a row, which is what the persisted full record is measured
        /// in. Falls back to the live definition for ids the catalog does not carry (migrated
        /// legacy keys).
        /// </summary>
        private static int CatalogCapFor(string id, Y4NGZUpgradeDefinition definition)
        {
            return UpgradeCatalogTable.TryGet(id, out UpgradeCatalogTable.Entry entry)
                ? entry.MaxTier
                : definition.MaxTier;
        }

        /// <summary>
        /// Keeps the unique-only record inside its variant's rank count and writes the credit the
        /// save's full-native ranks have already earned straight through. Writing it through is
        /// what makes the credit idempotent and independent of any one-time marker: a full rank
        /// bought later still grants its milestone, and a unique rank bought on its own is never
        /// promoted back into a full-native rank. A record whose family no longer exists (Stagger,
        /// Firm Footing, Field Lighting) is dropped: RemovedRankRefunds already recorded its
        /// refund from the raw save before normalization.
        /// </summary>
        private static void NormalizeUniqueLevels(UpgradeSaveState state)
        {
            foreach (string id in state.UniqueLevels.Keys.ToList())
            {
                if (!NativeUpgradeFamilies.TryGet(id, out NativeUpgradeFamily owner)
                    || owner.UniqueVariant == null)
                {
                    state.UniqueLevels.Remove(id);
                }
            }

            IReadOnlyList<NativeUpgradeFamily> families = NativeUpgradeFamilies.All;
            for (int i = 0; i < families.Count; i++)
            {
                NativeUpgradeFamily family = families[i];
                NativeUpgradeVariant variant = family.UniqueVariant;
                if (variant == null)
                    continue;

                state.UniqueLevels.TryGetValue(family.NativeId, out int stored);
                state.Levels.TryGetValue(family.NativeId, out int fullRank);
                int earned = Mathf.Clamp(
                    Mathf.Max(stored, variant.ProjectFullRank(fullRank)), 0, variant.RankCount);
                if (earned > 0)
                    state.UniqueLevels[family.NativeId] = earned;
                else
                    state.UniqueLevels.Remove(family.NativeId);
            }
        }

        private static void MergeLevels(UpgradeSaveState state, string targetId, string[] sourceIds)
        {
            if (state == null || sourceIds == null)
                return;

            // A row hidden by its Enabled switch (or by a missing optional provider) is never
            // registered, so a merge keyed on Definitions alone would skip it, and the sweep in
            // NormalizeStateLevels would then delete every legacy sub-id, because they are neither
            // catalog rows nor tree nodes. The catalog table has every live target row, so the levels
            // stay in the save and come back when the row is switched on again. The cap comes from
            // the table first because this is a legacy full-record repair, measured in authored ranks
            // even when the live definition is a smaller unique-only variant. A removed target
            // (Sprinter) merges uncapped: its rank only feeds the refund planner, which pays at most
            // the ranks the row sold, and the removed-id sweep in NormalizeStateLevels then drops it.
            int maxTier;
            if (UpgradeCatalogTable.TryGet(targetId, out UpgradeCatalogTable.Entry catalogEntry))
                maxTier = catalogEntry.MaxTier;
            else if (Definitions.TryGetValue(targetId, out Y4NGZUpgradeDefinition target))
                maxTier = target.MaxTier;
            else
                maxTier = int.MaxValue;

            int mergedLevel = state.Levels.TryGetValue(targetId, out int existing) ? existing : 0;
            for (int i = 0; i < sourceIds.Length; i++)
            {
                string sourceId = sourceIds[i];
                if (state.Levels.TryGetValue(sourceId, out int sourceLevel))
                    mergedLevel = Mathf.Max(mergedLevel, sourceLevel);
            }

            for (int i = 0; i < sourceIds.Length; i++)
            {
                if (!string.Equals(sourceIds[i], targetId, StringComparison.OrdinalIgnoreCase))
                    state.Levels.Remove(sourceIds[i]);
            }

            mergedLevel = Mathf.Clamp(mergedLevel, 0, maxTier);
            if (mergedLevel > 0)
                state.Levels[targetId] = mergedLevel;
            else
                state.Levels.Remove(targetId);
        }

        private static void ApplyMigrationRules(UpgradeSaveState state)
        {
            if (state == null || MigrationRules.Count == 0)
                return;

            foreach (Y4NGZUpgradeMigrationRule rule in MigrationRules.Values)
            {
                if (!state.Levels.TryGetValue(rule.SourceId, out int sourceLevel))
                    continue;

                int mergedLevel = sourceLevel;
                if (state.Levels.TryGetValue(rule.TargetId, out int targetLevel))
                    mergedLevel = Mathf.Max(mergedLevel, targetLevel);

                if (UpgradeCatalogTable.TryGet(rule.TargetId, out UpgradeCatalogTable.Entry targetEntry))
                    mergedLevel = Mathf.Clamp(mergedLevel, 0, targetEntry.MaxTier);
                else if (Definitions.TryGetValue(rule.TargetId, out Y4NGZUpgradeDefinition targetDefinition))
                    mergedLevel = Mathf.Clamp(mergedLevel, 0, targetDefinition.MaxTier);

                state.Levels.Remove(rule.SourceId);
                if (mergedLevel > 0)
                    state.Levels[rule.TargetId] = mergedLevel;
            }
        }

    }
}
