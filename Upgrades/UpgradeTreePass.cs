using System;
using System.Collections.Generic;
using Y4NGZUpgrades.Gui;

namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>The ranks a provider sells for one of its rows; false when it sells none.</summary>
    internal delegate bool UpgradeTreePassLevels(string upgradeId, out int levels);

    /// <summary>
    /// What only the running game knows when a catalog pass runs (#806), handed in as plain values
    /// and delegates so <see cref="UpgradeTreePass"/> needs no Unity.
    /// </summary>
    internal sealed class UpgradeTreePassFacts
    {
        /// <param name="policy">The pass's resolved native-family policy.</param>
        /// <param name="installedProviders">The optional providers loaded in this game.</param>
        /// <param name="fieldMechanicProviders">Ship Systems is installed, so Field Mechanic sells its battery rank.</param>
        /// <param name="disabled">Rows switched off in config, closed over functional dependencies.</param>
        /// <param name="isBridged">The row is a Late Game Upgrades row the bridge sells.</param>
        /// <param name="isSuppressed">The row is a Late Game Upgrades row a native row already supplies.</param>
        /// <param name="bridgedLevels">The live rank count Late Game Upgrades sells for a bridged row.</param>
        internal UpgradeTreePassFacts(
            NativeUpgradePolicy policy,
            OptionalUpgradeProvider installedProviders,
            bool fieldMechanicProviders,
            ISet<string> disabled,
            Func<string, bool> isBridged,
            Func<string, bool> isSuppressed,
            UpgradeTreePassLevels bridgedLevels)
        {
            Policy = policy ?? throw new ArgumentNullException(nameof(policy));
            InstalledProviders = installedProviders;
            FieldMechanicProviders = fieldMechanicProviders;
            Disabled = disabled ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            IsBridged = isBridged ?? (_ => false);
            IsSuppressed = isSuppressed ?? (_ => false);
            BridgedLevels = bridgedLevels ?? NoLevels;
        }

        internal NativeUpgradePolicy Policy { get; }
        internal OptionalUpgradeProvider InstalledProviders { get; }
        internal bool FieldMechanicProviders { get; }
        internal ISet<string> Disabled { get; }
        internal Func<string, bool> IsBridged { get; }
        internal Func<string, bool> IsSuppressed { get; }
        internal UpgradeTreePassLevels BridgedLevels { get; }

        private static bool NoLevels(string upgradeId, out int levels)
        {
            levels = 0;
            return false;
        }
    }

    /// <summary>The rows one catalog pass registers and the ranks each sells.</summary>
    internal sealed class UpgradeTreePassRows
    {
        private readonly Dictionary<string, int> _levels;

        internal UpgradeTreePassRows(IReadOnlyList<UpgradeCatalogTable.Entry> registered, Dictionary<string, int> levels)
        {
            Registered = registered;
            _levels = levels;
        }

        /// <summary>The registered rows, in catalog order.</summary>
        internal IReadOnlyList<UpgradeCatalogTable.Entry> Registered { get; }

        internal bool IsRegistered(string upgradeId)
        {
            return upgradeId != null && _levels.ContainsKey(upgradeId);
        }

        /// <summary>
        /// The ranks a registered row sells; 0 for any other row. A native row sells its authored
        /// count, or its unique-only variant's; a bridged row what Late Game Upgrades sells. A
        /// native row's live ladder (#441) is applied later, when its definition is registered.
        /// </summary>
        internal int LevelsOf(string upgradeId)
        {
            return upgradeId != null && _levels.TryGetValue(upgradeId, out int levels) ? levels : 0;
        }
    }

    /// <summary>Everything the pure part of one catalog pass decided.</summary>
    internal sealed class UpgradeTreePassResult
    {
        internal UpgradeTreePassResult(
            UpgradeTreePassRows rows,
            UpgradeTreeSettings settings,
            bool separate,
            IReadOnlyList<UpgradeRuleInput> inputs,
            UpgradeTreeResolution resolution)
        {
            Rows = rows;
            Settings = settings;
            Separate = separate;
            Inputs = inputs;
            Resolution = resolution;
        }

        internal UpgradeTreePassRows Rows { get; }

        /// <summary>The settings the pass ran on: this player's own, or in a lobby the host's.</summary>
        internal UpgradeTreeSettings Settings { get; }

        /// <summary>
        /// Imported rows sit on the UPGRADES page instead of the class trees: the settings chose
        /// the separate layout, or LGU-only mode hides the native catalog (#701).
        /// </summary>
        internal bool Separate { get; }

        /// <summary>The rule input of each registered row, in catalog order.</summary>
        internal IReadOnlyList<UpgradeRuleInput> Inputs { get; }

        internal UpgradeTreeResolution Resolution { get; }
    }

    /// <summary>
    /// The pure part of one catalog pass (#806), shared by
    /// <c>Y4NGZUpgradeCatalog.RegisterDefaults</c> and the deterministic checks so the two
    /// cannot drift apart: which rows register and how many ranks each sells, the settings and the
    /// layout, each row's rule input, and <see cref="UpgradeTreeRules.Resolve"/>. What only the game
    /// knows comes in through <see cref="UpgradeTreePassFacts"/>; config binding, logging and
    /// registration stay with the caller.
    ///
    /// Unity-free on purpose: the deterministic checks run this exact pass.
    /// </summary>
    internal static class UpgradeTreePass
    {
        private static readonly Func<string, bool> IsCatalogId = id => UpgradeCatalogTable.TryGet(id, out _);

        /// <param name="selectSettings">
        /// Picks the settings the pass runs on once the registered rows are known. The catalog
        /// captures this player's config for them and lets the settings source choose between that
        /// and the host's snapshot.
        /// </param>
        internal static UpgradeTreePassResult Run(
            UpgradeTreePassFacts facts,
            Func<UpgradeTreePassRows, UpgradeTreeSettings> selectSettings)
        {
            if (facts == null)
                throw new ArgumentNullException(nameof(facts));
            if (selectSettings == null)
                throw new ArgumentNullException(nameof(selectSettings));

            UpgradeTreePassRows rows = RegisterRows(facts);
            UpgradeTreeSettings settings = selectSettings(rows)
                ?? throw new InvalidOperationException("The catalog pass got no skill-tree settings.");

            if (settings.Layout == LguUpgradeLayout.SingleTree)
            {
                var offered = new List<UpgradeCatalogTable.Entry>();
                var levels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (UpgradeCatalogTable.Entry entry in rows.Registered)
                {
                    if (!SingleUpgradeTree.TryGet(entry.Id, out _))
                        continue;
                    offered.Add(entry);
                    levels.Add(entry.Id, rows.LevelsOf(entry.Id));
                }
                rows = new UpgradeTreePassRows(offered, levels);
            }

            // The layout is one snapshot too (#701): it decides whether imported rows join the
            // class trees or sit on the UPGRADES page.
            bool separate = LguCatalogLayout.UsesFlatCatalog(settings.Layout, facts.Policy.NativeCatalogHidden);
            var inputs = new List<UpgradeRuleInput>(rows.Registered.Count);
            for (int i = 0; i < rows.Registered.Count; i++)
            {
                UpgradeCatalogTable.Entry entry = rows.Registered[i];
                UpgradeRowSettings row = RowFor(entry, settings);
                inputs.Add(new UpgradeRuleInput(
                    entry.Id,
                    entry.DisplayName,
                    row.Tree,
                    onTreePage: !(separate && facts.IsBridged(entry.Id)),
                    row.Requires,
                    row.UnlockPrice,
                    GateSupply(entry, facts, separate, rows)));
            }

            UpgradeTreeResolution resolution = UpgradeTreeRules.Resolve(inputs, IsCatalogId);
            return new UpgradeTreePassResult(rows, settings, separate, inputs, resolution);
        }

        /// <summary>The shipped settings of one row.</summary>
        internal static UpgradeRowSettings DefaultRow(UpgradeCatalogTable.Entry entry)
        {
            return new UpgradeRowSettings(entry.DefaultTree, entry.DefaultRequires, entry.DefaultCost, entry.TierPrices);
        }

        /// <summary>A row the settings do not carry (an older host's snapshot) uses the shipped defaults.</summary>
        internal static UpgradeRowSettings RowFor(UpgradeCatalogTable.Entry entry, UpgradeTreeSettings settings)
        {
            if (settings.Layout == LguUpgradeLayout.SingleTree && SingleUpgradeTree.TryGet(entry.Id, out var single))
                return SingleUpgradeTree.Settings(single, entry.MaxTier);
            return settings.Rows.TryGetValue(entry.Id, out UpgradeRowSettings row) && row != null
                ? row
                : DefaultRow(entry);
        }

        /// <summary>
        /// The registration filter, in catalog order. A row registers unless a native row already
        /// supplies it, the mode hides it, its provider is missing, it is switched off, or its
        /// provider sells no rank of it.
        /// </summary>
        private static UpgradeTreePassRows RegisterRows(UpgradeTreePassFacts facts)
        {
            IReadOnlyList<UpgradeCatalogTable.Entry> all = UpgradeCatalogTable.All;
            var registered = new List<UpgradeCatalogTable.Entry>(all.Count);
            var levels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < all.Count; i++)
            {
                UpgradeCatalogTable.Entry entry = all[i];
                if (facts.IsSuppressed(entry.Id))
                    continue;
                if (facts.Policy.ModeOf(entry.Id) == NativeFamilyMode.Hidden)
                    continue;
                if (!entry.IsAvailable(facts.InstalledProviders) || facts.Disabled.Contains(entry.Id))
                    continue;
                if (!TryResolveLevelCount(entry, facts, out int sold))
                    continue;

                levels[entry.Id] = sold;
                registered.Add(entry);
            }

            return new UpgradeTreePassRows(registered, levels);
        }

        /// <summary>
        /// How many levels a row actually sells. A native row sells what the table authored,
        /// unless the resolved policy reduced it to a unique-only variant (#435). A Late Game
        /// Upgrades row sells what the host's own Late Game Upgrades configuration supports, which
        /// may be fewer ranks, more ranks, or none at all - and "none" means the row must not be
        /// registered, so no token can be spent on it.
        /// </summary>
        private static bool TryResolveLevelCount(
            UpgradeCatalogTable.Entry entry,
            UpgradeTreePassFacts facts,
            out int levels)
        {
            if (!facts.IsBridged(entry.Id))
            {
                levels = facts.Policy.ModeOf(entry.Id) == NativeFamilyMode.UniqueOnly
                         && NativeUpgradeFamilies.TryGet(entry.Id, out NativeUpgradeFamily family)
                         && family.UniqueVariant != null
                    ? family.UniqueVariant.RankCount
                    : entry.MaxTier;
                return true;
            }

            return facts.BridgedLevels(entry.Id, out levels);
        }

        /// <summary>
        /// Levels this row contributes to its tree's gate ladder: the shared rule in
        /// <see cref="UpgradeCatalogTable.GateSupply(UpgradeCatalogTable.Entry, NativeFamilyMode, bool, bool, int)"/>,
        /// and nothing for a row the player disabled. An imported row supplies its live rank count
        /// in the class-tree layout; the separate layout keeps imported rows off the trees, so it
        /// passes false (#701).
        /// </summary>
        private static int GateSupply(
            UpgradeCatalogTable.Entry entry,
            UpgradeTreePassFacts facts,
            bool separate,
            UpgradeTreePassRows rows)
        {
            if (facts.Disabled.Contains(entry.Id))
                return 0;

            return UpgradeCatalogTable.GateSupply(
                entry,
                facts.Policy.ModeOf(entry.Id),
                facts.FieldMechanicProviders,
                importedRanksSupplyGates: !separate,
                importedLevels: rows.LevelsOf(entry.Id));
        }
    }
}
