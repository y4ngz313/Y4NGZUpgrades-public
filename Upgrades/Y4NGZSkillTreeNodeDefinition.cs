using System;
using System.Collections.Generic;
using System.Linq;

namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>
    /// One registered upgrade's place in the skill trees, as the catalog pass resolved it from the
    /// row's Tree, Requires and first-rank price (#806). Nothing here is recomputed elsewhere.
    /// </summary>
    public sealed class Y4NGZSkillTreeNodeDefinition
    {
        public Y4NGZSkillTreeNodeDefinition(
            string upgradeId,
            UpgradeTree tree,
            int tier,
            int row,
            int catalogOrder,
            string iconKey,
            int gateRequirement,
            string displayName = null,
            IEnumerable<string> prerequisiteUpgradeIds = null,
            bool flatCatalog = false)
        {
            UpgradeId = Y4NGZUpgradeDefinition.NormalizeId(upgradeId);
            Tree = tree;
            Tier = Math.Max(1, Math.Min(UpgradeTreeRules.TierCount, tier));
            Row = Math.Max(Tier, Math.Min(UpgradeTreeRules.TierCount, row));
            CatalogOrder = Math.Max(0, catalogOrder);
            IconKey = string.IsNullOrWhiteSpace(iconKey)
                ? UpgradeId
                : Y4NGZUpgradeDefinition.NormalizeId(iconKey);
            GateRequirement = Math.Max(0, gateRequirement);
            FlatCatalog = flatCatalog;
            DisplayName = string.IsNullOrWhiteSpace(displayName)
                ? upgradeId ?? string.Empty
                : displayName;
            PrerequisiteUpgradeIds = NormalizeIds(prerequisiteUpgradeIds);
        }

        public string UpgradeId { get; }

        /// <summary>
        /// The tree the row's Tree setting resolved to. For a <see cref="FlatCatalog"/> row it only
        /// orders the UPGRADES page and decides which class its ranks count toward for perk unlocks.
        /// </summary>
        public UpgradeTree Tree { get; }

        /// <summary>The tier its first-rank price sets, 1 to 4.</summary>
        public int Tier { get; }

        /// <summary>
        /// The row the tree draws it in, 1 to 4: its tier, or deeper when an upgrade it requires
        /// is drawn deeper. Equal to <see cref="Tier"/> for a <see cref="FlatCatalog"/> row.
        /// </summary>
        public int Row { get; }

        /// <summary>The row's index in the catalog table; ties within a tier sort by it.</summary>
        public int CatalogOrder { get; }

        public string IconKey { get; }

        /// <summary>Class ranks its tree must hold before an unowned rank can be bought; 0 for none.</summary>
        public int GateRequirement { get; }

        /// <summary>
        /// This node lives in the flat UPGRADES catalog instead of a tree (#435): no class gate, no
        /// requirements, and it adds nothing to class investment.
        /// </summary>
        public bool FlatCatalog { get; }
        public string DisplayName { get; }

        /// <summary>The requirements that count (the effective Requires), in listed order.</summary>
        public IReadOnlyList<string> PrerequisiteUpgradeIds { get; }

        private static List<string> NormalizeIds(IEnumerable<string> ids)
        {
            var normalized = new List<string>();
            if (ids == null)
                return normalized;

            foreach (string raw in ids)
            {
                string id = Y4NGZUpgradeDefinition.NormalizeId(raw);
                if (string.IsNullOrWhiteSpace(id))
                    continue;
                if (normalized.Contains(id, StringComparer.OrdinalIgnoreCase))
                    continue;

                normalized.Add(id);
            }

            return normalized;
        }
    }
}
