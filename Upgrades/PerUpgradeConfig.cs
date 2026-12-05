using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using BepInEx.Configuration;
using Y4NGZUpgrades.Config;

namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>
    /// Binds prices inside each upgrade's class-first sections in Y4NGZUpgrades.cfg: players edit
    /// one plainly named integer for each purchase step.
    /// </summary>
    internal readonly struct EffectiveUpgradePrices
    {
        internal EffectiveUpgradePrices(int unlockPrice, int[] tierPrices)
        {
            UnlockPrice = Math.Max(0, unlockPrice);
            TierPrices = tierPrices ?? Array.Empty<int>();
        }

        internal int UnlockPrice { get; }
        internal int[] TierPrices { get; }
    }

    internal sealed class PerUpgradeConfig
    {
        private const string SkillTreeSection = "Skill Tree";
        internal const string LobbyNote = " In a lobby the host's value counts.";

        // One warning per distinct (key, value) per process: every catalog pass re-reads the keys.
        private static readonly TreeSettingValues TreeValues =
            new TreeSettingValues(message => Plugin.Log?.LogWarning(message));

        private readonly List<AuditRow> _audit = new List<AuditRow>();

        /// <summary>
        /// The audit report is a snapshot of one catalog pass. F-ENF-1 can make
        /// <see cref="Y4NGZUpgradeCatalog.RegisterDefaults"/> run a second time, so start clean or
        /// every row is counted twice and the token-margin warning fires on a phantom shortfall.
        /// </summary>
        internal void BeginCatalogPass()
        {
            _audit.Clear();
        }

        /// <summary>
        /// Binds `General - Enabled` inside the upgrade's section. It is bound for every
        /// shipped catalog row, including ones an absent optional provider hides, so the key is
        /// always present to edit. The one exception is a Late Game Upgrades row with that mod
        /// absent: see <see cref="Y4NGZUpgradeCatalog"/>. The switch is local config only; it is
        /// not host-synchronised.
        /// </summary>
        internal bool ResolveEnabled(UpgradeCatalogTable.Entry catalogEntry)
        {
            if (catalogEntry == null)
                throw new ArgumentNullException(nameof(catalogEntry));

            Y4NGZConfigScope config = Y4NGZConfigFiles.Upgrade(catalogEntry);
            ConfigEntry<bool> enabled = Y4NGZConfigFiles.BindMigrated(
                config,
                "General",
                "Enabled",
                true,
                $"Set to false to remove {catalogEntry.DisplayName} from the skill tree and the "
                + "player menu and switch its effects off. Levels already bought stay in the save "
                + "and return when it is enabled again; nothing is refunded. Local setting only.");
            return enabled.Value;
        }

        /// <summary>
        /// Binds `Skill Tree - Tree` and `Skill Tree - Requires` inside the upgrade's section.
        /// Plain strings on purpose: an AcceptableValueList would clamp a bad value to the
        /// list's first item, not to the shipped default. <see cref="TreeSettingValues"/> turns the
        /// values into settings: a bad value falls back to the shipped default with one warning per
        /// distinct value. In a lobby the host's settings are used instead, in memory only; nothing
        /// here is ever assigned.
        /// </summary>
        internal void ResolveTreeSettings(
            UpgradeCatalogTable.Entry catalogEntry,
            out UpgradeTree tree,
            out string[] requires)
        {
            if (catalogEntry == null)
                throw new ArgumentNullException(nameof(catalogEntry));

            Y4NGZConfigScope config = Y4NGZConfigFiles.Upgrade(catalogEntry);
            // An imported row sits on the UPGRADES page in the separate layout. There it has no
            // rank gate, but its Tree still orders the page and names the class its ranks count
            // toward for perk unlocks; only Requires does nothing there.
            string treeImportedNote = catalogEntry.IsImported
                ? " Its ranks count toward this class for [LGU] General - Perk Unlock Every N LGU Ranks "
                  + "(GENERAL: no class). With the separate LGU layout this upgrade is on the UPGRADES "
                  + "page, which has no rank gates; there this setting only decides where it is listed "
                  + "and which class its ranks count toward."
                : string.Empty;
            string requiresImportedNote = catalogEntry.IsImported
                ? " With the separate LGU layout this upgrade is on the UPGRADES page, and this setting "
                  + "is ignored there."
                : string.Empty;

            string treeDefault = UpgradeTreeRules.FormatTree(catalogEntry.DefaultTree);
            ConfigEntry<string> treeEntry = Y4NGZConfigFiles.BindMigrated(
                config,
                SkillTreeSection,
                "Tree",
                treeDefault,
                $"Skill tree for {catalogEntry.DisplayName} (id {catalogEntry.Id}): ENFORCER, GHOST, "
                + "TECHNICIAN, FOREMAN or GENERAL (no tree: no rank gate, no requirements). Its tier "
                + "comes from Prices - Unlock Cost (1 to 4+)."
                + LobbyNote
                + treeImportedNote);
            tree = TreeValues.ResolveTree(
                treeEntry.Definition.Section, treeEntry.Definition.Key, treeEntry.Value, catalogEntry.DefaultTree);

            string requiresDefault = UpgradeTreeRules.FormatRequires(catalogEntry.DefaultRequires);
            ConfigEntry<string> requiresEntry = Y4NGZConfigFiles.BindMigrated(
                config,
                SkillTreeSection,
                "Requires",
                requiresDefault,
                $"Upgrade ids that must be owned (rank 1 or more) before {catalogEntry.DisplayName} can "
                + "be bought, separated by commas; empty for none. Only upgrades in the same tree "
                + "count; others are ignored with a log line."
                + LobbyNote
                + requiresImportedNote);
            requires = TreeValues.ResolveRequires(
                requiresEntry.Definition.Section, requiresEntry.Definition.Key, requiresEntry.Value,
                catalogEntry.DefaultRequires);
        }

        internal EffectiveUpgradePrices Resolve(UpgradeCatalogTable.Entry catalogEntry, bool active)
        {
            if (catalogEntry == null)
                throw new ArgumentNullException(nameof(catalogEntry));

            Y4NGZConfigScope config = Y4NGZConfigFiles.Upgrade(catalogEntry);
            int priceDefaultsStamp = Y4NGZConfigFiles.UpgradePriceDefaultsStampFor(catalogEntry.Id);
            bool unlockAlreadyDefined = Y4NGZConfigFiles.TargetAlreadyDefines(
                config, "Prices", "Unlock Cost");
            ConfigEntry<int> unlock = Y4NGZConfigFiles.BindMigrated(
                config,
                "Prices",
                "Unlock Cost",
                Math.Max(0, catalogEntry.UnlockPrice),
                new ConfigDescription(
                    $"Tokens required to unlock {catalogEntry.DisplayName} at level 1."
                    + VariantPricingNote(catalogEntry)
                    + ProviderOnlyUnlockNote(catalogEntry)
                    + LobbyNote,
                    new AcceptableValueRange<int>(0, 999)));
            if (unlockAlreadyDefined)
                MigrateRetieredDefault(unlock, catalogEntry, 0, Math.Max(0, catalogEntry.UnlockPrice), priceDefaultsStamp);

            int[] authoredTiers = catalogEntry.TierPrices ?? Array.Empty<int>();
            var resolvedTiers = new int[authoredTiers.Length];
            for (int index = 0; index < authoredTiers.Length; index++)
            {
                string key = $"Level {index + 2} Cost";
                bool targetAlreadyDefined = Y4NGZConfigFiles.TargetAlreadyDefines(config, "Prices", key);
                ConfigEntry<int> tier = Y4NGZConfigFiles.BindMigrated(
                    config,
                    "Prices",
                    key,
                    Math.Max(0, authoredTiers[index]),
                    new ConfigDescription(
                        $"Tokens required to purchase {catalogEntry.DisplayName} level {index + 2}."
                        + VariantPricingNote(catalogEntry)
                        + LobbyNote,
                        new AcceptableValueRange<int>(0, 999)));
                if (targetAlreadyDefined)
                    MigrateRetieredDefault(tier, catalogEntry, index + 1, Math.Max(0, authoredTiers[index]), priceDefaultsStamp);
                resolvedTiers[index] = Math.Max(0, tier.Value);
            }

            var effective = new EffectiveUpgradePrices(Math.Max(0, unlock.Value), resolvedTiers);
            if (active)
            {
                _audit.Add(new AuditRow(
                    catalogEntry.Id,
                    catalogEntry.DisplayName,
                    effective,
                    catalogEntry.HasOptionalProviderRequirement));
            }
            return effective;
        }

        /// <summary>
        /// Moves a price key that still holds its row's former tier default onto the row's
        /// current default, once per profile. BindMigrated hands an existing key back untouched, so without
        /// this a re-tiered row would keep charging the prices of the tier it moved from.
        /// </summary>
        /// <param name="priceIndex">0 for `Unlock Cost`, N - 1 for `Level N Cost`.</param>
        private static void MigrateRetieredDefault(
            ConfigEntry<int> price,
            UpgradeCatalogTable.Entry catalogEntry,
            int priceIndex,
            int newDefault,
            int stamp)
        {
            if (!UpgradePriceDefaultsMigration.TryMigrate(
                    stamp, catalogEntry.Id, priceIndex, price.Value, newDefault, out int migrated))
            {
                return;
            }

            Plugin.Log?.LogInfo(
                $"[Config] Migrated [{price.Definition.Section}] {price.Definition.Key}: {price.Value} -> {migrated} "
                + $"({catalogEntry.ConfigName} moved to tier {catalogEntry.DefaultCost}; the old tier's default price no longer applies).");
            price.Value = migrated;
        }

        /// <summary>
        /// The native rows that keep a reduced unique-only variant in LGU-preferred mode
        /// still price that variant from these keys, so the player's own numbers decide what a
        /// residual milestone costs.
        /// </summary>
        private static string VariantPricingNote(UpgradeCatalogTable.Entry catalogEntry)
        {
            return NativeUpgradeFamilies.TryGet(catalogEntry.Id, out NativeUpgradeFamily family)
                   && family.UniqueVariant != null
                ? " In LguPreferred mode the unique-only rank's price is the sum of the full-rank "
                  + "steps up to its milestone, less the steps already owned."
                : string.Empty;
        }

        /// <summary>
        /// Field Mechanic always sells rank I. Without Ship Systems, rank II is not sold, but its
        /// configured price is retained for when the provider is installed.
        /// </summary>
        private static string ProviderOnlyUnlockNote(UpgradeCatalogTable.Entry catalogEntry)
        {
            return string.Equals(catalogEntry.Id, NativeUpgradeFamilies.FieldMechanicId, StringComparison.Ordinal)
                ? " Rank I is always sold. Without Y4NGZ Ship Systems, rank II (battery repair) is not sold."
                : string.Empty;
        }

        internal string BuildAuditReport()
        {
            var builder = new StringBuilder();
            int catalogTotal = 0;
            int alwaysAvailableTotal = 0;
            int optionalTotal = 0;
            foreach (AuditRow row in _audit.OrderBy(value => value.Id, StringComparer.Ordinal))
            {
                int total = row.Prices.UnlockPrice + row.Prices.TierPrices.Sum();
                catalogTotal += total;
                if (row.Optional)
                    optionalTotal += total;
                else
                    alwaysAvailableTotal += total;
                builder.Append(row.Id)
                    .Append(" | ").Append(row.DisplayName)
                    .Append(" | unlock=").Append(row.Prices.UnlockPrice)
                    .Append(" | tiers=").Append(string.Join(",", row.Prices.TierPrices.Select(
                        price => price.ToString(CultureInfo.InvariantCulture))))
                    .Append(" | total=").Append(total)
                    .AppendLine();
            }
            builder.Append("CATALOG TOTAL = ").Append(catalogTotal).AppendLine();
            builder.Append("OPTIONAL PROVIDER TOTAL = ").Append(optionalTotal).AppendLine();

            int earnableRanks = RankCatalog.EarnableRankCount;
            int rankTokens = RankCatalog.GetTokenGrantForRankRange(1, earnableRanks);
            int overachieverTokens = Y4NGZUpgradeManager.CurrentPolicy.ModeOf(OverachieverUpgrade.UPGRADE_ID)
                == NativeFamilyMode.Hidden ? 0 : earnableRanks * OverachieverUpgrade.MaxBonusTokensPerRank;
            int lifetimeTokens = rankTokens + overachieverTokens;

            // The margin is the native economy's, not the whole catalog's. Rows that need an
            // optional provider are extra choices a player opted into by installing that mod
            // (38 imported personal upgrades), and they are deliberately more than a career's tokens
            // can buy - that is the point of a skill tree. Folding them in would make the shortfall
            // warning fire on every launch and stop saying anything about the shipped balance.
            int margin = lifetimeTokens - alwaysAvailableTotal;

            builder.Append("LIFETIME TOKEN INCOME = ").Append(lifetimeTokens)
                .Append(" (ranks 1-").Append(earnableRanks).Append(" = ").Append(rankTokens)
                .Append(" + Overachiever max ").Append(overachieverTokens).Append(")").AppendLine();
            builder.Append("MARGIN = ").Append(margin);

            if (margin < 0)
            {
                Plugin.Log?.LogWarning(
                    $"[UpgradePrices] Lifetime token income ({lifetimeTokens}) no longer covers "
                    + $"the always-available catalog cost ({alwaysAvailableTotal}); shortfall "
                    + $"{-margin} token(s).");
            }

            return builder.ToString();
        }

        private readonly struct AuditRow
        {
            internal AuditRow(string id, string displayName, EffectiveUpgradePrices prices, bool optional)
            {
                Id = id;
                DisplayName = displayName;
                Prices = prices;
                Optional = optional;
            }

            internal string Id { get; }
            internal string DisplayName { get; }
            internal EffectiveUpgradePrices Prices { get; }

            /// <summary>The row needs an optional provider, so it is not part of the shipped economy.</summary>
            internal bool Optional { get; }
        }
    }
}
