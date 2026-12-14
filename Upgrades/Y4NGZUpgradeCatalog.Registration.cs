using System;
using System.Linq;

namespace Y4NGZUpgrades.Upgrades
{
    internal static partial class Y4NGZUpgradeCatalog
    {
        internal static void Register(
            UpgradeCatalogTable.Entry entry,
            EffectiveUpgradePrices prices,
            ResolvedUpgradeNode node,
            int levels,
            NativeUpgradePolicy policy,
            bool fieldMechanicProviders)
        {
            NativeUpgradeVariant variant = null;
            if (policy.ModeOf(entry.Id) == NativeFamilyMode.UniqueOnly
                && NativeUpgradeFamilies.TryGet(entry.Id, out NativeUpgradeFamily family))
            {
                variant = family.UniqueVariant;
            }

            // The stable id never changes: saves, icons and every runtime lookup are keyed on it.
            // Only the title, the copy and the rank count follow the resolved variant (#435).
            string displayName = variant?.DisplayName ?? entry.DisplayName;
            // An imported row's per-level copy is generated from the live Late Game Upgrades
            // configuration for the rank count it actually sells (#442); the authored row copy
            // is only the fallback when a value cannot be read.
            string description = variant != null
                ? variant.Description
                : LguUpgradeBridge.IsBridgedUpgrade(entry.Id)
                  && LguUpgradeBridge.TryDescribe(entry.Id, levels, out string generated)
                    ? generated
                    : entry.Description;

            int unlockPrice;
            int[] tierPrices;
            LiveRankLadder ladder = NativeUpgradeFamilies.LiveLadderFor(
                entry.Id, policy.ModeOf(entry.Id), entry.MaxTier, fieldMechanicProviders);
            if (node.Tree == UpgradeTree.Single)
            {
                int sold = ladder?.LiveCount ?? variant?.RankCount ?? levels;
                SingleUpgradeTree.TryGet(entry.Id, out var single);
                UpgradeRowSettings fixedPrices = SingleUpgradeTree.Settings(single, sold);
                unlockPrice = fixedPrices.UnlockPrice;
                tierPrices = fixedPrices.LevelPrices;
            }
            else if (ladder != null)
            {
                // Each live level costs its stored rank's own step; a skipped rank is dropped,
                // never folded into the next price (#441).
                int[] live = ladder.LivePrices(variant == null
                    ? (Func<int, int>)(stored => UpgradePriceMath.GetPriceForLevel(
                        stored, entry.MaxTier, prices.UnlockPrice, prices.TierPrices))
                    : stored => NativeUpgradeFamilies.UniqueRankPrice(
                        variant, stored, 0, prices.UnlockPrice, prices.TierPrices));
                unlockPrice = live[0];
                tierPrices = live.Skip(1).ToArray();
            }
            else if (variant == null)
            {
                unlockPrice = prices.UnlockPrice;
                tierPrices = FitTierPrices(entry, prices.TierPrices, levels);
            }
            else
            {
                unlockPrice = NativeUpgradeFamilies.UniqueRankPrice(
                    variant, 0, 0, prices.UnlockPrice, prices.TierPrices);
                tierPrices = FreshSaveVariantPrices(variant, prices);
            }

            Y4NGZUpgradeManager.RegisterDefinition(new Y4NGZUpgradeDefinition(
                entry.Id,
                displayName,
                description,
                unlockPrice,
                tierPrices,
                sharedUpgrade: false,
                visible: true,
                purchaseMode: Y4NGZPurchaseMode.UpgradeCurrency,
                variant: variant == null
                    ? null
                    : new NativeVariantBinding(variant, prices.UnlockPrice, prices.TierPrices),
                liveLadder: ladder));

            // Everything about the node comes from the rules' resolution of this pass's settings,
            // so its gate follows the tree that was actually registered and a disabled row below
            // it can never leave a tier unreachable. A row on the UPGRADES page has no gate and no
            // requirements (#701).
            Y4NGZUpgradeManager.RegisterSkillTreeNode(new Y4NGZSkillTreeNodeDefinition(
                entry.Id,
                node.Tree,
                node.Tier,
                node.Row,
                entry.CatalogOrder,
                entry.IconKey,
                node.Gate,
                displayName,
                node.Requires,
                flatCatalog: !node.OnTreePage));
        }

        /// <summary>
        /// The sub-tier prices a unique-only variant advertises on a fresh save: each rank costs
        /// the full-native steps up to its milestone. A live quote re-aggregates against the
        /// full-native ranks the save owns, so these are the ceiling, never a second price table.
        /// </summary>
        private static int[] FreshSaveVariantPrices(
            NativeUpgradeVariant variant,
            EffectiveUpgradePrices prices)
        {
            var tierPrices = new int[Math.Max(0, variant.RankCount - 1)];
            for (int i = 0; i < tierPrices.Length; i++)
            {
                tierPrices[i] = NativeUpgradeFamilies.UniqueRankPrice(
                    variant, i + 1, 0, prices.UnlockPrice, prices.TierPrices);
            }

            return tierPrices;
        }

        /// <summary>
        /// Trims or extends a row's sub-tier prices to the number of levels it really sells. A
        /// provider that supports fewer ranks than the table authored must never have tokens spent
        /// on the missing ones; one that supports more gets them at the shipped default price rule
        /// (one token more per rank than the first rank's default cost, #217), since there is no
        /// authored key to read for a rank the table never knew about.
        /// </summary>
        private static int[] FitTierPrices(UpgradeCatalogTable.Entry entry, int[] authored, int levels)
        {
            authored = authored ?? Array.Empty<int>();
            int wanted = Math.Max(0, levels - 1);
            if (authored.Length == wanted)
                return authored;

            var fitted = new int[wanted];
            for (int i = 0; i < wanted; i++)
                fitted[i] = i < authored.Length ? authored[i] : entry.DefaultCost + 1 + i;

            Plugin.Log?.LogInfo(
                $"[UpgradeCatalog] {entry.DisplayName} sells {levels} level(s) here instead of the "
                + $"authored {entry.MaxTier}; the provider's configuration decides.");
            return fitted;
        }

    }
}
