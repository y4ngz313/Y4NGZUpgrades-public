using System;
using System.Collections.Generic;

namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>The combined tree's roster, tiers, requirements and seven-column placement.</summary>
    internal static class SingleUpgradeTree
    {
        internal readonly struct Entry
        {
            internal Entry(string id, int tier, int row, int column, string requires = null)
            {
                Id = id;
                Tier = tier;
                Row = row;
                Column = column;
                Requires = requires;
            }

            internal string Id { get; }
            internal int Tier { get; }
            internal int Row { get; }
            internal int Column { get; }
            internal string Requires { get; }
        }

        // Rows and columns are zero-based, starting at the top left of the purchase grid.
        internal static readonly Entry[] All =
        {
            new Entry("shadow_step", 4, 0, 0, "lone_wolf"),
            new Entry("courier_drone", 4, 0, 3, "field_operations"),
            new Entry("adrenaline_rush", 4, 0, 4, "lethal_hands_training"),
            new Entry("inspire", 4, 0, 5, "ping"),
            new Entry("lone_wolf", 3, 1, 0, "sixth_sense"),
            new Entry("panic_slide", 3, 1, 1, "light_feet"),
            new Entry("deathbound", 3, 1, 2, "turret_hacker"),
            new Entry("field_operations", 3, 1, 3),
            new Entry("veteran", 3, 1, 6, "command_net"),
            new Entry("lgu_mechanical_arms", 2, 2, 0),
            new Entry("lgu_running_shoes", 2, 2, 3),
            new Entry("lethal_hands_training", 2, 2, 4),
            new Entry("ping", 2, 2, 5, "buddy_system"),
            new Entry("command_net", 2, 2, 6, "buddy_system"),
            new Entry("worklight_beacon", 2, 3, 0),
            new Entry("lgu_protein_powder", 2, 3, 3, "lgu_back_muscles"),
            new Entry("extra_inventory_slot", 2, 3, 4, "pallbearer"),
            new Entry("lgu_stimpack", 2, 3, 5),
            new Entry("lgu_effective_bandaids", 2, 3, 6),
            new Entry("sixth_sense", 1, 4, 0),
            new Entry("light_feet", 1, 4, 1),
            new Entry("turret_hacker", 1, 4, 2),
            new Entry("lgu_back_muscles", 1, 4, 3),
            new Entry("pallbearer", 1, 4, 4),
            new Entry("chameleon", 1, 4, 5),
            new Entry("buddy_system", 1, 4, 6),
            new Entry("lgu_strong_legs", 1, 5, 0),
            new Entry("lgu_reinforced_boots", 1, 5, 1),
            new Entry("lgu_bigger_lungs", 1, 5, 2),
            new Entry("lgu_better_scanner", 1, 5, 3),
            new Entry("lgu_medical_nanobots", 1, 5, 4),
            new Entry("scavenger", 1, 5, 5),
            new Entry("lgu_lithium_batteries", 1, 5, 6)
        };

        private static readonly Dictionary<string, Entry> ById = Index();

        private static Dictionary<string, Entry> Index()
        {
            var index = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            foreach (Entry entry in All)
                index.Add(entry.Id, entry);
            return index;
        }

        internal static bool TryGet(string id, out Entry entry) => ById.TryGetValue(id, out entry);

        internal static int RankPrice(int tier, int ownedRanks) => tier + ownedRanks;

        internal static UpgradeRowSettings Settings(Entry entry, int ranks)
        {
            var prices = new int[Math.Max(0, ranks - 1)];
            for (int i = 0; i < prices.Length; i++)
                prices[i] = RankPrice(entry.Tier, i + 1);
            return new UpgradeRowSettings(UpgradeTree.Single,
                entry.Requires == null ? Array.Empty<string>() : new[] { entry.Requires }, entry.Tier, prices);
        }

        internal static int InvestmentBelowTier(IEnumerable<Y4NGZSkillTreeNodeDefinition> nodes,
            UpgradeTree tree, int tier, Func<string, int> level)
        {
            int ranks = 0;
            foreach (Y4NGZSkillTreeNodeDefinition node in nodes)
                if (node != null && !node.FlatCatalog && node.Tree == tree && node.Tier < tier)
                    ranks += Math.Max(0, level(node.UpgradeId));
            return ranks;
        }

        /// <summary>The ranks a node's tier gate counts: in the combined tree those below its tier, in a class tree the whole tree.</summary>
        internal static int GateInvestment(IEnumerable<Y4NGZSkillTreeNodeDefinition> nodes,
            Y4NGZSkillTreeNodeDefinition node, Func<string, int> level) =>
            InvestmentBelowTier(nodes, node.Tree, node.Tree == UpgradeTree.Single ? node.Tier : int.MaxValue, level);
    }
}
