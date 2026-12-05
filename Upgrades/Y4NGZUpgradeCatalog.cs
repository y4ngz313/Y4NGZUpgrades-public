using System;
using System.Collections.Generic;
using System.Linq;
using Y4NGZUpgrades.Gui;

namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>
    /// Registers the shipped upgrades. Every row of <see cref="UpgradeCatalogTable"/> builds both
    /// the skill-tree node and the upgrade definition in one pass, from one set of skill-tree
    /// settings (#806): each row's Tree, Requires and prices, and the LGU layout. Those come from
    /// this player's config, or in a lobby from the host's snapshot
    /// (<see cref="UpgradeTreeSettingsSource"/>), and <see cref="UpgradeTreeRules"/> turns them
    /// into trees, tiers, gates and requirements, so a node's tier and its first-rank price cannot
    /// drift apart (#217).
    ///
    /// A row the player switched off (`General - Enabled = false`, #417) takes the same road as a
    /// row whose optional provider is absent: it is never registered, so
    /// <see cref="Y4NGZUpgradeManager.GetLevel"/> reads zero, every effect stays off, the menu
    /// and tree never list it, and the tree's gate ladder is re-derived from what is left so no
    /// tier can ask for more levels than remain purchasable beneath it.
    /// </summary>
    internal static class Y4NGZUpgradeCatalog
    {
        // One line per distinct resolver note per process: every catalog pass re-runs the rules.
        private static readonly HashSet<string> LoggedNotes = new HashSet<string>(StringComparer.Ordinal);
        // Rows whose Skill Tree and Prices keys this process has bound. Bindings live for the
        // process, so a row stays captured from them after its section stops being offered (an LGU
        // bridge that fails closed after a pass bound its rows).
        private static readonly HashSet<string> RowsWithBoundSettings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // The layout the last pass registered, only to tell whether this pass changed it.
        private static bool _lastSeparate;

        /// <summary>
        /// Runs one catalog pass. Returns true when it raised <see cref="Y4NGZUpgradeManager.UpgradesChanged"/>.
        /// </summary>
        internal static bool RegisterDefaults()
        {
            Y4NGZUpgradeManager.ClearDefinitions();

            OptionalUpgradeProvider installedProviders =
                OptionalPluginCapabilities.LoadedUpgradeProviders;
            PerUpgradeConfig config = Plugin.ProgressionConfig?.UpgradePrices;
            // This method is idempotent by design: it may run a second time once patching reveals
            // that an optional provider is unusable (F-ENF-1), and again whenever the host's
            // skill-tree settings arrive or go (#806). Re-binding a config key returns the existing
            // entry and the migration-rule table is keyed by source id, so the only state that has
            // to be reset explicitly is the price audit.
            config?.BeginCatalogPass();

            // One resolved snapshot of the native families for the whole pass, published before a
            // single row is registered so the catalog, the effects, the prices, the gates and the
            // menu all read the same answer instead of each guessing the active mode (#435).
            // Late Game Upgrades counts only while it is integrated into the player menu (#493);
            // switched off, every mode resolves the no-LGU policy.
            LguUpgradeMode upgradeMode = Plugin.LguUpgradeMode;
            NativeUpgradePolicy policy = NativeUpgradeFamilies.Resolve(
                upgradeMode,
                Plugin.LguIntegrationActive,
                LguUpgradeBridge.IsReady,
                id => LguUpgradeBridge.TryGetSupportedLevels(id, out int supported) && supported >= 1,
                Y4NGZUpgradeManager.CurrentPolicy);
            int previousGeneration = Y4NGZUpgradeManager.CurrentPolicy.Generation;
            Y4NGZUpgradeManager.CurrentPolicy = policy;
            // Only Field Mechanic's battery rank needs Ship Systems. Plugin presence is fixed
            // for the process, so the catalog, gates, prices, menu and purchases share one answer
            // without changing the policy generation.
            bool fieldMechanicProviders = (installedProviders & OptionalUpgradeProvider.ShipSystems) != 0;

            HashSet<string> disabled = ResolveDisabledIds(config);

            // The pure part of the pass (#806), shared with the deterministic checks: which rows
            // register and how many ranks each sells, the settings, the layout and the rules'
            // answer. The local capture is built every pass, even while the host's snapshot is in
            // use, so every row's keys stay bound and a player's own values are never pruned as
            // orphans. Requirements only count between registered rows: a dependent whose
            // requirement is gone would otherwise lock forever behind a node nobody can buy.
            UpgradeTreePassResult pass = UpgradeTreePass.Run(
                new UpgradeTreePassFacts(
                    policy,
                    installedProviders,
                    fieldMechanicProviders,
                    disabled,
                    LguUpgradeBridge.IsBridgedUpgrade,
                    LguUpgradeBridge.IsSuppressed,
                    LguUpgradeBridge.TryGetSupportedLevels),
                rows => UpgradeTreeSettingsSource.Select(CaptureLocalSettings(config, rows)));
            UpgradeTreeSettings settings = pass.Settings;
            UpgradeTreeResolution resolution = pass.Resolution;
            bool separateChanged = _lastSeparate != pass.Separate;
            _lastSeparate = pass.Separate;
            LogNotes(resolution);
            RegisterSkillTrees(resolution);

            int suppressedImports = 0;
            int hiddenNatives = 0;
            foreach (UpgradeCatalogTable.Entry entry in UpgradeCatalogTable.All)
            {
                bool providerMet = entry.IsAvailable(installedProviders);
                if (pass.Rows.IsRegistered(entry.Id) && resolution.TryGet(entry.Id, out ResolvedUpgradeNode node))
                {
                    Register(
                        entry,
                        PricesFor(entry, settings),
                        node,
                        pass.Rows.LevelsOf(entry.Id),
                        policy,
                        fieldMechanicProviders);
                    continue;
                }

                // Imported rows a native row already supplies, and native rows the mode hides.
                // Both are counted rather than logged one by one: nothing went wrong.
                if (LguUpgradeBridge.IsSuppressed(entry.Id))
                {
                    suppressedImports++;
                    continue;
                }

                if (policy.NativeCatalogHidden && !entry.IsImported)
                {
                    hiddenNatives++;
                    continue;
                }

                if (!providerMet)
                {
                    Plugin.Log?.LogInfo(
                        $"[UpgradeCatalog] Hiding {entry.DisplayName}; provider requirement not met "
                        + $"(all={entry.RequiredProviders}, any={entry.AnyProviders}, "
                        + $"loaded={installedProviders}).");
                    continue;
                }

                if (policy.ModeOf(entry.Id) == NativeFamilyMode.Hidden
                    && NativeUpgradeFamilies.TryGet(entry.Id, out NativeUpgradeFamily hidden))
                {
                    Plugin.Log?.LogInfo(
                        $"[UpgradeCatalog] Hiding {entry.DisplayName}; LGU Upgrade Mode is {upgradeMode} and "
                        + $"{string.Join(", ", hidden.LguMemberIds)} supplies all of it. Levels "
                        + "already bought stay in the save and return in another mode.");
                    continue;
                }

                if (disabled.Contains(entry.Id))
                {
                    Plugin.Log?.LogInfo(
                        $"[UpgradeCatalog] Hiding {entry.DisplayName}; disabled in config "
                        + $"({Config.Y4NGZConfigLayout.UpgradeGroupName(entry)} - {entry.ConfigName} - General - Enabled = false).");
                    continue;
                }

                // The provider is installed but does not sell this row: the host switched the
                // matching Late Game Upgrades entry off, or priced it at nothing so it is free
                // and permanently on. Either way there is no rank for a token to buy.
                Plugin.Log?.LogInfo(
                    $"[UpgradeCatalog] Hiding {entry.DisplayName}; the installed provider does not "
                    + "offer it. Levels already bought stay in the save and return if it comes back.");
            }

            if (suppressedImports > 0)
            {
                Plugin.Log?.LogInfo(
                    $"[UpgradeCatalog] LGU Upgrade Mode is {upgradeMode}; hiding {suppressedImports} imported "
                    + "row(s) whose effects native upgrades already supply. Levels already bought "
                    + "stay in the save and return in another mode.");
            }

            if (hiddenNatives > 0)
            {
                Plugin.Log?.LogInfo(
                    $"[UpgradeCatalog] LGU Upgrade Mode is LguOnly; hiding and switching off {hiddenNatives} "
                    + "native row(s). Levels already bought stay in the save and return in another mode.");
            }

            RegisterMigrationDefaults();
            Plugin.Log?.LogInfo((UpgradeTreeSettingsSource.Source == UpgradeRulesSource.Host ? "[UpgradePrices] This player's local config (the host's settings apply in this lobby):\n" : "[UpgradePrices] Effective catalog:\n") +
                                config?.BuildAuditReport());

            // A mode change, a different set of skill-tree settings or a different layout is an
            // upgrade-set change for everyone downstream: the open menu, the inspector's dormant
            // line, the tier sync and the effects all re-read on this event. Same-answer passes
            // stay silent so in-flight quotes survive (#435). The first pass has no previous
            // settings or layout to differ from, so only a policy change raises there.
            bool firstPass = UpgradeTreeSettingsSource.Active == null;
            bool settingsChanged = UpgradeTreeSettingsSource.Publish(settings);
            bool changed = policy.Generation != previousGeneration
                || settingsChanged
                || (separateChanged && !firstPass);
            if (changed)
                Y4NGZUpgradeManager.RaiseUpgradesChanged();
            return changed;
        }

        /// <summary>
        /// This player's own settings for every catalog row: Tree and Requires from the row's
        /// `Skill Tree` keys, prices from its `Prices` keys, and the LGU layout. A row whose keys
        /// were never bound in this process (no config section of its own) uses the shipped
        /// defaults; once bound, a row is always read from its keys, so a later pass that no longer
        /// offers the section (LguUpgradeBridge failing closed) captures the same content.
        /// </summary>
        private static UpgradeTreeSettings CaptureLocalSettings(PerUpgradeConfig config, UpgradeTreePassRows registered)
        {
            var rows = new List<KeyValuePair<string, UpgradeRowSettings>>(UpgradeCatalogTable.All.Count);
            foreach (UpgradeCatalogTable.Entry entry in UpgradeCatalogTable.All)
            {
                UpgradeRowSettings row;
                if (config != null && (HasOwnConfigSection(entry) || RowsWithBoundSettings.Contains(entry.Id)))
                {
                    // Bound even for a row this pass does not register, so a player's customised
                    // settings and Enabled switch stay in the file instead of being pruned as orphans.
                    // Re-binding a bound key hands back the live entry untouched.
                    EffectiveUpgradePrices prices = config.Resolve(entry, registered.IsRegistered(entry.Id));
                    config.ResolveTreeSettings(entry, out UpgradeTree tree, out string[] requires);
                    RowsWithBoundSettings.Add(entry.Id);
                    row = new UpgradeRowSettings(tree, requires, prices.UnlockPrice, prices.TierPrices);
                }
                else
                {
                    row = UpgradeTreePass.DefaultRow(entry);
                }

                rows.Add(new KeyValuePair<string, UpgradeRowSettings>(entry.Id, row));
            }

            LguUpgradeLayout layout = Gui.Plugin.LguUpgradeLayout?.Value ?? LguCatalogLayout.DefaultLayout;
            if (!Enum.IsDefined(typeof(LguUpgradeLayout), layout))
                layout = LguCatalogLayout.DefaultLayout;
            return new UpgradeTreeSettings(layout, rows);
        }

        /// <summary>
        /// The row's prices from the settings, as the price keys hold them: one `Level N Cost` per
        /// authored level. A snapshot that carries a different count is fitted to the authored one,
        /// with the shipped default for a level it lacks.
        /// </summary>
        private static EffectiveUpgradePrices PricesFor(UpgradeCatalogTable.Entry entry, UpgradeTreeSettings settings)
        {
            UpgradeRowSettings row = UpgradeTreePass.RowFor(entry, settings);
            int[] authored = entry.TierPrices;
            var levels = new int[authored.Length];
            for (int i = 0; i < levels.Length; i++)
                levels[i] = i < row.LevelPrices.Length ? row.LevelPrices[i] : authored[i];
            return new EffectiveUpgradePrices(row.UnlockPrice, levels);
        }

        /// <summary>One log line per distinct ignored requirement per process: every pass re-runs the rules.</summary>
        private static void LogNotes(UpgradeTreeResolution resolution)
        {
            for (int i = 0; i < resolution.Notes.Count; i++)
            {
                string note = resolution.Notes[i];
                if (LoggedNotes.Add(note))
                    Plugin.Log?.LogInfo(note);
            }
        }

        /// <summary>
        /// Reads every row's `Enabled` switch and closes the disabled set over functional
        /// dependencies, logging each row that went missing because of one it depends on.
        /// </summary>
        private static HashSet<string> ResolveDisabledIds(PerUpgradeConfig config)
        {
            var configured = new List<string>();
            if (config != null)
            {
                foreach (UpgradeCatalogTable.Entry entry in UpgradeCatalogTable.All)
                {
                    if (!HasOwnConfigSection(entry))
                        continue;
                    if (!config.ResolveEnabled(entry))
                        configured.Add(entry.Id);
                }
            }

            var cascaded = new List<KeyValuePair<string, string>>();
            HashSet<string> disabled = UpgradeCatalogTable.ExpandDisabled(configured, cascaded);
            foreach (KeyValuePair<string, string> pair in cascaded)
            {
                Plugin.Log?.LogInfo(
                    $"[UpgradeCatalog] Disabling {UpgradeCatalogTable.Get(pair.Key).DisplayName} as well; "
                    + $"it cannot work without {UpgradeCatalogTable.Get(pair.Value).DisplayName}, "
                    + "which is disabled in config.");
            }

            return disabled;
        }

        /// <summary>
        /// Whether this row gets its own section in Y4NGZUpgrades.cfg. Shipped rows always do,
        /// including ones whose optional provider is absent, so a player can switch an upgrade off
        /// before installing the mod that supplies it (#417).
        ///
        /// A Late Game Upgrades row is the exception: there are 38 of them and each one already
        /// has an Enabled switch and a price list in Late Game Upgrades' own configuration, so
        /// binding a second set for a player who does not have that mod would add roughly two
        /// hundred keys that can never do anything (#435).
        /// </summary>
        private static bool HasOwnConfigSection(UpgradeCatalogTable.Entry entry)
        {
            return !LguUpgradeBridge.IsBridgedUpgrade(entry.Id) || LguUpgradeBridge.IsInstalled;
        }

        private static void Register(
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
            if (ladder != null)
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

        /// <summary>
        /// The four class trees with the gate ladders the rules derived from the rows that really
        /// sell levels (a disabled row lowers whatever sits above it), plus the General tab when
        /// a tree-page row resolved to General. General gates nothing.
        /// </summary>
        private static void RegisterSkillTrees(UpgradeTreeResolution resolution)
        {
            RegisterSkillTree(resolution, UpgradeTree.Enforcer, "Enforcer", 0);
            RegisterSkillTree(resolution, UpgradeTree.Ghost, "Ghost", 1);
            RegisterSkillTree(resolution, UpgradeTree.Technician, "Technician", 2);
            RegisterSkillTree(resolution, UpgradeTree.Foreman, "Foreman", 3);
            if (resolution.HasGeneral)
                RegisterSkillTree(resolution, UpgradeTree.General, "General", 4);
        }

        private static void RegisterSkillTree(
            UpgradeTreeResolution resolution,
            UpgradeTree tree,
            string displayName,
            int order)
        {
            Y4NGZUpgradeManager.RegisterSkillTree(new Y4NGZSkillTreeDefinition(
                tree, displayName, order, resolution.GatesFor(tree)));
        }

        private static void RegisterMigrationDefaults()
        {
            RegisterMigration("nine_lives", "adrenaline_rush", "Nine Lives retains the Adrenaline Rush purchase ID.");
            RegisterMigration("lethal_hands", "lethal_hands_training", "Lethal Hands Training display rename.");
            RegisterMigration("lethal_hands_haymaker", "lethal_hands_training", "Legacy Haymaker investment maps to native Lethal Hands.");
            RegisterMigration("deeper_pockets", "extra_inventory_slot", "Deeper Pockets legacy display-name save key.");
            RegisterMigration("glow_in_the_dark", "sixth_sense", "Glow in the Dark legacy save key became Sixth Sense.");
            RegisterMigration("night_vision", "sixth_sense", "Night Vision became Sixth Sense.");
            RegisterMigration("escape_reflex", "sixth_sense", "Escape Reflex investment became Sixth Sense.");
            RegisterMigration("escape_protocol", "sixth_sense", "Escape Protocol legacy slot now maps into Sixth Sense.");
            RegisterMigration("squad_sight", "buddy_system", "Squad Sight merged into Buddy System.");
            RegisterMigration("retaliation", "thick_skin", "Retaliation merged into Resilience.");
            RegisterMigration("force_field", "veteran", "Force Field retired; investment becomes Overachiever.");
        }

        private static void RegisterMigration(string sourceIdOrName, string targetId, string reason)
        {
            Y4NGZUpgradeManager.RegisterMigrationRule(new Y4NGZUpgradeMigrationRule(
                sourceIdOrName,
                targetId,
                reason));
        }
    }
}
