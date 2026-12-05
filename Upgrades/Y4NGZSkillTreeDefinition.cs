using System;

namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>
    /// A row's home class: its config group, its default Tree and its LGU perk-unlock counter.
    /// The skill trees themselves are keyed by <see cref="UpgradeTree"/>, whose four class values
    /// equal these.
    /// </summary>
    public enum Y4NGZSkillTreeClass
    {
        Enforcer,
        Ghost,
        Technician,
        Foreman
    }

    public sealed class Y4NGZSkillTreeDefinition
    {
        public Y4NGZSkillTreeDefinition(
            UpgradeTree tree,
            string displayName,
            int order,
            int[] tierGateRequirements)
        {
            Tree = tree;
            DisplayName = string.IsNullOrWhiteSpace(displayName)
                ? tree.ToString()
                : displayName;
            Id = Y4NGZUpgradeDefinition.NormalizeId(DisplayName);
            Order = Math.Max(0, order);

            var gates = new int[UpgradeTreeRules.TierCount];
            if (tierGateRequirements != null)
            {
                for (int i = 0; i < gates.Length && i < tierGateRequirements.Length; i++)
                    gates[i] = Math.Max(0, tierGateRequirements[i]);
            }
            TierGateRequirements = gates;
        }

        public UpgradeTree Tree { get; }
        public string Id { get; }
        public string DisplayName { get; }
        public int Order { get; }

        /// <summary>Class ranks each tier needs, indexed by (tier - 1); always four entries.</summary>
        public int[] TierGateRequirements { get; }

        /// <summary>
        /// Class ranks this tree must hold before <paramref name="tier"/> opens. The tier is
        /// clamped to 1..4, so this never throws.
        /// </summary>
        public int GetGateRequirement(int tier)
        {
            int clamped = Math.Max(1, Math.Min(UpgradeTreeRules.TierCount, tier));
            return TierGateRequirements[clamped - 1];
        }
    }
}
