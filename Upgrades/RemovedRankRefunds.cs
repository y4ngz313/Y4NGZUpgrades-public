using System;
using System.Collections.Generic;
using System.Globalization;

namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>
    /// The tokens a save is owed for perk ranks that no longer exist (#701, and the #364 and
    /// Veteran rank cuts before it). Each owed rank is one grant, paid once per save through the
    /// ProgressionManager token ledger, worth the tier-derived price that rank cost (#217:
    /// unlocking costs the tree tier, rank n costs tier + n - 1). Player price overrides are not
    /// reproduced; the refund is the authored price.
    ///
    /// Full ranks: rank N of a listed row is owed when the save's full rank is at least N. The
    /// caller passes full ranks after the legacy migration rules and merges (Retaliation into
    /// Resilience, Reinforced Boots and Climbing Gloves into Sprinter) and before any removal or
    /// clamp. Grant id <c>&lt;id&gt;_tier&lt;N&gt;_refund</c>; the two grants that shipped before
    /// #701 (quota_guard_tier3_refund = 6, protein_powder_tier3_refund = 4) keep their ids and
    /// amounts, so a save already paid is never paid again.
    ///
    /// Unique-only ranks of the deleted families (Stagger, Firm Footing, Field Lighting): the
    /// families are gone, so their milestones are copied here. NormalizeUniqueLevels writes the
    /// milestone credit full ranks earn straight into the stored unique record, so a stored unique
    /// rank can be pure credit. The save keeps no purchase history, so unique rank N is owed when
    /// the stored unique rank is at least N and pays the full-rank step prices for every rank in
    /// [milestone N-1 (0 for N = 1), milestone N), independent of the full rank, because a refund
    /// never takes away tokens a player paid. A save that bought full ranks first may get the
    /// overlapping steps back twice, bounded by Stagger 5 + Firm Footing 3 + Field Lighting 6 =
    /// 14 tokens. Grant id <c>&lt;id&gt;_unique&lt;N&gt;_refund</c>.
    ///
    /// Field Mechanic (#806) loses its turret rank: the old ladder was doors, turrets, battery and
    /// the new one is doors, battery. A full rank 3 keeps both effects as rank 2 and is paid the
    /// old rank 3's price (turret_hacker_tier3_refund, 3 tokens at tier 1); a full rank 2 keeps
    /// its rank and is owed nothing. Its retired LGU-preferred unique record is not refunded but
    /// carried into the full rank first, see <see cref="CarryOverFieldMechanicUniqueRank"/>.
    ///
    /// Pure on purpose: no Unity, no BepInEx and no manager types, so a check can plan against
    /// the shipped table.
    /// </summary>
    internal static class RemovedRankRefunds
    {
        internal sealed class Grant
        {
            internal Grant(string grantId, int tokens, string upgradeId, string displayName, string detail)
            {
                GrantId = grantId;
                Tokens = tokens;
                UpgradeId = upgradeId;
                DisplayName = displayName;
                Detail = detail;
            }

            /// <summary>The per-save ledger id; a grant already in the ledger is never paid again.</summary>
            internal string GrantId { get; }

            internal int Tokens { get; }

            internal string UpgradeId { get; }

            /// <summary>The name the player bought the rank under.</summary>
            internal string DisplayName { get; }

            /// <summary>Which rank was taken, for the log: "level 3" or "Stagger level 1".</summary>
            internal string Detail { get; }
        }

        private sealed class RemovedFullRanks
        {
            internal RemovedFullRanks(string id, string displayName, int tier, int firstRank, int lastRank)
            {
                Id = id;
                DisplayName = displayName;
                Tier = tier;
                FirstRank = firstRank;
                LastRank = lastRank;
            }

            internal string Id { get; }
            internal string DisplayName { get; }

            /// <summary>The tree tier the row sat in while these ranks were sold; it prices them.</summary>
            internal int Tier { get; }

            internal int FirstRank { get; }
            internal int LastRank { get; }
        }

        private sealed class RemovedVariant
        {
            internal RemovedVariant(string id, string displayName, string variantName, int tier, int[] milestones)
            {
                Id = id;
                DisplayName = displayName;
                VariantName = variantName;
                Tier = tier;
                Milestones = milestones;
            }

            internal string Id { get; }
            internal string DisplayName { get; }
            internal string VariantName { get; }

            /// <summary>The full row's tree tier; the unique rank paid that row's full-rank steps.</summary>
            internal int Tier { get; }

            /// <summary>Unique rank k stood for the full rank <c>Milestones[k - 1]</c>.</summary>
            internal int[] Milestones { get; }
        }

        private static readonly RemovedFullRanks[] FullRanks =
        {
            // #701: rows cut because Late Game Upgrades sells the same effects.
            new RemovedFullRanks("back_muscles", "Transporter", 1, 1, 3),
            // Rank 3 went in #364 (4 tokens); #701 takes ranks 1 and 2.
            new RemovedFullRanks("protein_powder", "Pumping Iron", 2, 1, 3),
            new RemovedFullRanks("thick_skin", "Resilience", 2, 1, 3),
            new RemovedFullRanks("physical_conditioning", "Sprinter", 3, 1, 3),
            new RemovedFullRanks("surefooted", "Surefooted", 3, 1, 3),
            new RemovedFullRanks("better_scanner", "Field Optics", 1, 1, 3),
            new RemovedFullRanks("quick_hands", "Quick Hands", 1, 1, 3),
            // Veteran's rank 3 was a no-op removed before #701 (6 tokens); #701 cuts the row.
            new RemovedFullRanks("quota_guard", "Veteran", 4, 1, 3),
            // #701 rank cuts: Shadow Step keeps one rank, Ping two.
            new RemovedFullRanks("shadow_step", "Shadow Step", 4, 2, 3),
            new RemovedFullRanks("ping", "Ping", 2, 3, 3),
            // #806: Field Mechanic's turret rank moved to the Field Operations tablet; a save at
            // rank 3 drops to rank 2 (doors and battery) and gets the old rank 3's price back.
            new RemovedFullRanks("turret_hacker", "Field Mechanic", 1, 3, 3)
        };

        private static readonly RemovedVariant[] UniqueRanks =
        {
            new RemovedVariant("protein_powder", "Pumping Iron", "Stagger", 2, new[] { 2 }),
            new RemovedVariant("surefooted", "Surefooted", "Firm Footing", 3, new[] { 1 }),
            new RemovedVariant("better_scanner", "Field Optics", "Field Lighting", 1, new[] { 1, 2, 3 })
        };

        private const string FieldMechanicId = "turret_hacker";

        /// <summary>
        /// Field Mechanic's retired LGU-preferred variant (#435, retired in #806): unique rank k
        /// stood for the old full rank <c>FieldMechanicUniqueMilestones[k - 1]</c>, 2 (turrets) or
        /// 3 (battery).
        /// </summary>
        private static readonly int[] FieldMechanicUniqueMilestones = { 2, 3 };

        /// <summary>
        /// Folds Field Mechanic's retired unique-only record into its full rank (#806). Runs on the
        /// raw decoded save, before <see cref="Plan"/> reads it: a stored unique rank k raises a
        /// lower full rank to the old full rank it stood for (unique 1 -> full 2, unique 2 ->
        /// full 3), so a carried-over full rank 3 is refunded once like a bought one and the
        /// normal clamp then brings it to rank 2. A full rank already at or above that milestone
        /// (the credit NormalizeUniqueLevels wrote for every full-rank save) is left alone. The
        /// unique record is removed in every case, so nothing can apply or credit it again.
        /// Idempotent; true when the save changed.
        /// </summary>
        internal static bool CarryOverFieldMechanicUniqueRank(
            IDictionary<string, int> levels,
            IDictionary<string, int> uniqueLevels)
        {
            if (levels == null
                || uniqueLevels == null
                || !uniqueLevels.TryGetValue(FieldMechanicId, out int unique))
            {
                return false;
            }

            uniqueLevels.Remove(FieldMechanicId);
            if (unique <= 0)
                return true;

            int milestone = FieldMechanicUniqueMilestones[
                Math.Min(unique, FieldMechanicUniqueMilestones.Length) - 1];
            if (!levels.TryGetValue(FieldMechanicId, out int full) || full < milestone)
                levels[FieldMechanicId] = milestone;
            return true;
        }

        /// <summary>
        /// Every grant a save is owed, full ranks first in table order and then unique ranks, each
        /// rank ascending. Empty when nothing is owed. A stored unique rank N pays every step in
        /// [milestone N-1 (0 for N = 1), milestone N) at the tier-derived price, whatever the full
        /// rank: the save keeps no purchase history, and a refund never takes away tokens a player
        /// paid.
        /// </summary>
        /// <param name="levels">Full ranks after the legacy migrations, before removal or clamp.</param>
        /// <param name="uniqueLevels">The raw stored unique-only ranks.</param>
        internal static IReadOnlyList<Grant> Plan(
            IReadOnlyDictionary<string, int> levels,
            IReadOnlyDictionary<string, int> uniqueLevels)
        {
            List<Grant> grants = null;
            for (int i = 0; i < FullRanks.Length; i++)
            {
                RemovedFullRanks row = FullRanks[i];
                int owned = LevelOf(levels, row.Id);
                for (int rank = row.FirstRank; rank <= row.LastRank && rank <= owned; rank++)
                {
                    (grants ??= new List<Grant>()).Add(new Grant(
                        row.Id + "_tier" + Format(rank) + "_refund",
                        StepPrice(row.Tier, rank - 1),
                        row.Id,
                        row.DisplayName,
                        "level " + Format(rank)));
                }
            }

            for (int i = 0; i < UniqueRanks.Length; i++)
            {
                RemovedVariant variant = UniqueRanks[i];
                int stored = LevelOf(uniqueLevels, variant.Id);
                for (int rank = 1; rank <= variant.Milestones.Length && rank <= stored; rank++)
                {
                    int start = rank == 1 ? 0 : variant.Milestones[rank - 2];
                    int tokens = 0;
                    for (int step = start; step < variant.Milestones[rank - 1]; step++)
                        tokens += StepPrice(variant.Tier, step);
                    if (tokens <= 0)
                        continue;

                    (grants ??= new List<Grant>()).Add(new Grant(
                        variant.Id + "_unique" + Format(rank) + "_refund",
                        tokens,
                        variant.Id,
                        variant.DisplayName,
                        variant.VariantName + " level " + Format(rank)));
                }
            }

            return grants ?? (IReadOnlyList<Grant>)Array.Empty<Grant>();
        }

        /// <summary>The tier-derived price of the step from <paramref name="fromRank"/> to the next rank (#217).</summary>
        private static int StepPrice(int tier, int fromRank)
        {
            return tier + fromRank;
        }

        private static int LevelOf(IReadOnlyDictionary<string, int> ranks, string id)
        {
            return ranks != null && ranks.TryGetValue(id, out int level) && level > 0 ? level : 0;
        }

        private static string Format(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
