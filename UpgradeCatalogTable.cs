using System;
using System.Collections.Generic;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades
{
    [Flags]
    internal enum OptionalUpgradeProvider
    {
        None = 0,
        Contracted = 1 << 0,
        LethalCctv = 1 << 1,
        BetterArmory = 1 << 2,
        NativeInventory = 1 << 3,
        ShipSystems = 1 << 4,

        /// <summary>
        /// Late Game Upgrades (#435). Unlike the others this flag also requires
        /// <c>LguUpgradeBridge</c> to have installed cleanly, so a drifted signature hides
        /// the rows instead of selling a rank that cannot apply.
        /// </summary>
        LateGameUpgrades = 1 << 5
    }

    /// <summary>
    /// The single authored description of every upgrade: identity, home class, sub-tier count,
    /// prose, and the shipped skill-tree defaults (#806): Tree, Requires and the first rank's cost.
    /// Token prices are not authored per rank: the first rank costs <see cref="Entry.DefaultCost"/>
    /// and each later rank one token more. The first rank's configured price also sets the
    /// upgrade's tier, and <see cref="UpgradeTreeRules"/> turns a row's settings into its node, so a
    /// node's tier and its price can never drift apart.
    ///
    /// Unity-free on purpose: the deterministic checks sweep this exact table rather than a
    /// transcription of it.
    /// </summary>
    internal static class UpgradeCatalogTable
    {
        /// <summary>
        /// Rows that are always available: no optional-provider requirement. Optional rows are
        /// excluded from the gate supply so the ladder is identical in every supported mod
        /// combination.
        /// </summary>
        internal static bool AlwaysAvailable(Entry entry)
        {
            return entry != null && !entry.HasOptionalProviderRequirement;
        }

        /// <summary>
        /// Levels a native row contributes to its tree's registered gate ladder. Optional-provider
        /// rows supply nothing here, so this is the native-only ladder that is identical in every
        /// mod combination; Late Game Upgrades rows supply through the five-argument overload in
        /// the class-tree layout. A hidden row supplies nothing either, and a unique-only variant
        /// or a live ladder supplies only the levels it really sells - a gate can never ask for
        /// more investment than exists below it (#435, #441). Player-disabled rows are the
        /// caller's to exclude.
        /// </summary>
        internal static int GateSupply(
            Entry entry,
            NativeFamilyMode mode,
            bool fieldMechanicProvidersInstalled)
        {
            if (!AlwaysAvailable(entry) || mode == NativeFamilyMode.Hidden)
                return 0;

            LiveRankLadder ladder = NativeUpgradeFamilies.LiveLadderFor(
                entry.Id, mode, entry.MaxTier, fieldMechanicProvidersInstalled);
            if (ladder != null)
                return ladder.LiveCount;

            return mode == NativeFamilyMode.UniqueOnly
                   && NativeUpgradeFamilies.TryGet(entry.Id, out NativeUpgradeFamily family)
                   && family.UniqueVariant != null
                ? family.UniqueVariant.RankCount
                : entry.SubTierCount;
        }

        /// <summary>
        /// Levels a row contributes to its tree's registered gate ladder when Late Game Upgrades
        /// ranks may count (#701). A native row supplies what the three-argument overload says.
        /// An imported (Late Game Upgrades) row supplies <paramref name="importedLevels"/> - its
        /// live rank count - only when <paramref name="importedRanksSupplyGates"/> is true and its
        /// mode is not hidden; otherwise it supplies nothing. The class-tree layout passes true,
        /// so imported ranks fill the tree's price rows and count toward the gates. The separate layout
        /// (and LGU-only mode) passes false: its imported rows sit on the UPGRADES page, outside
        /// every tree. A row the caller disabled, suppressed or did not offer passes 0 levels, so
        /// the ladder clamps down to what is still purchasable and no tree can soft-lock.
        /// </summary>
        internal static int GateSupply(
            Entry entry,
            NativeFamilyMode mode,
            bool fieldMechanicProvidersInstalled,
            bool importedRanksSupplyGates,
            int importedLevels)
        {
            if (entry != null && entry.IsImported)
            {
                return importedRanksSupplyGates && mode != NativeFamilyMode.Hidden
                    ? Math.Max(0, importedLevels)
                    : 0;
            }

            return GateSupply(entry, mode, fieldMechanicProvidersInstalled);
        }

        /// <summary>
        /// Closes a set of player-disabled upgrade ids over functional dependencies: a row whose
        /// <see cref="Entry.DependsOnUpgradeIds"/> names a disabled row is disabled too, because it
        /// cannot work without it (Courier Drone is flown from the Field Operations tablet;
        /// Inspire is a Ping variant). Each cascade is reported through
        /// <paramref name="cascaded"/> as (dependent id, disabled dependency id) so the log can
        /// say why a row the player did not touch went missing. Unknown ids are ignored.
        /// </summary>
        internal static HashSet<string> ExpandDisabled(
            IEnumerable<string> disabledIds,
            List<KeyValuePair<string, string>> cascaded = null)
        {
            var disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (disabledIds != null)
            {
                foreach (string id in disabledIds)
                {
                    if (!string.IsNullOrWhiteSpace(id) && ById.ContainsKey(id.Trim()))
                        disabled.Add(id.Trim());
                }
            }

            bool changed = true;
            while (changed)
            {
                changed = false;
                for (int i = 0; i < Ordered.Length; i++)
                {
                    Entry entry = Ordered[i];
                    if (disabled.Contains(entry.Id))
                        continue;

                    for (int d = 0; d < entry.DependsOnUpgradeIds.Length; d++)
                    {
                        string dependency = entry.DependsOnUpgradeIds[d];
                        if (!disabled.Contains(dependency))
                            continue;

                        disabled.Add(entry.Id);
                        cascaded?.Add(new KeyValuePair<string, string>(entry.Id, dependency));
                        changed = true;
                        break;
                    }
                }
            }

            return disabled;
        }

        internal sealed class Entry
        {
            internal Entry(
                string id,
                string displayName,
                Y4NGZSkillTreeClass treeClass,
                int defaultCost,
                int subTierCount,
                string iconKey,
                string description,
                string[] defaultRequires = null,
                OptionalUpgradeProvider requiredProviders = OptionalUpgradeProvider.None,
                OptionalUpgradeProvider anyProviders = OptionalUpgradeProvider.None,
                string[] dependsOnUpgradeIds = null,
                string configName = null,
                UpgradeTree? defaultTree = null)
            {
                if (subTierCount < 1)
                    throw new ArgumentOutOfRangeException(nameof(subTierCount), $"Upgrade '{id}' needs at least one sub-tier.");
                if (defaultCost < 0)
                    throw new ArgumentOutOfRangeException(nameof(defaultCost), $"Upgrade '{id}' needs a cost of 0 or more.");

                Id = id;
                DisplayName = displayName;
                ConfigName = configName ?? displayName;
                TreeClass = treeClass;
                DefaultCost = defaultCost;
                DefaultTree = defaultTree ?? UpgradeTreeRules.FromClass(treeClass);
                DefaultRequires = defaultRequires ?? Array.Empty<string>();
                SubTierCount = subTierCount;
                IconKey = iconKey;
                Description = description ?? string.Empty;
                RequiredProviders = requiredProviders;
                AnyProviders = anyProviders;
                DependsOnUpgradeIds = dependsOnUpgradeIds ?? Array.Empty<string>();

                // The whole default pricing rule: the first rank costs DefaultCost, each later
                // rank one more.
                var tierPrices = new int[subTierCount - 1];
                for (int i = 0; i < tierPrices.Length; i++)
                    tierPrices[i] = defaultCost + 1 + i;
                TierPrices = tierPrices;
            }

            internal string Id { get; }
            internal string DisplayName { get; }
            internal string ConfigName { get; }

            /// <summary>
            /// The row's home class: its config group, its default Tree, and where its Late Game
            /// Upgrades ranks count for perk unlocks when its Tree is a class.
            /// </summary>
            internal Y4NGZSkillTreeClass TreeClass { get; }

            /// <summary>The shipped first-rank price; also the shipped tier.</summary>
            internal int DefaultCost { get; }

            /// <summary>The shipped Tree setting: the home class unless the row ships in General.</summary>
            internal UpgradeTree DefaultTree { get; }

            /// <summary>The shipped Requires setting, in listed order.</summary>
            internal string[] DefaultRequires { get; }

            /// <summary>The row's index in <see cref="All"/>; -1 for a row outside the table.</summary>
            internal int CatalogOrder { get; private set; } = -1;

            internal int SubTierCount { get; }
            internal string IconKey { get; }
            internal string Description { get; }
            internal OptionalUpgradeProvider RequiredProviders { get; }
            internal OptionalUpgradeProvider AnyProviders { get; }

            /// <summary>
            /// Rows this upgrade cannot function without. Unlike a requirement, which only gates
            /// the purchase, a functional dependency drags this row along when the player disables
            /// the dependency (#417). See <see cref="ExpandDisabled"/>.
            /// </summary>
            internal string[] DependsOnUpgradeIds { get; }
            internal bool HasOptionalProviderRequirement =>
                RequiredProviders != OptionalUpgradeProvider.None
                || AnyProviders != OptionalUpgradeProvider.None;

            /// <summary>A Late Game Upgrades row the bridge registers, as opposed to a native one.</summary>
            internal bool IsImported =>
                (RequiredProviders & OptionalUpgradeProvider.LateGameUpgrades) != OptionalUpgradeProvider.None;

            internal bool IsAvailable(OptionalUpgradeProvider installedProviders)
            {
                bool hasEveryRequired =
                    (RequiredProviders & installedProviders) == RequiredProviders;
                bool hasAnAlternative = AnyProviders == OptionalUpgradeProvider.None
                    || (AnyProviders & installedProviders) != OptionalUpgradeProvider.None;
                return hasEveryRequired && hasAnAlternative;
            }

            /// <summary>The shipped `Prices - Unlock Cost`.</summary>
            internal int UnlockPrice => DefaultCost;

            /// <summary>The shipped `Prices - Level N Cost` for each sub-tier after the unlock.</summary>
            internal int[] TierPrices { get; }

            internal int MaxTier => UpgradePriceMath.GetMaxTier(TierPrices);

            /// <summary>Tokens to take this upgrade from unowned to maxed.</summary>
            internal int TotalPrice
            {
                get
                {
                    int total = UnlockPrice;
                    for (int i = 0; i < TierPrices.Length; i++)
                        total += TierPrices[i];
                    return total;
                }
            }

            internal static void AssignCatalogOrder(Entry[] rows)
            {
                for (int i = 0; i < rows.Length; i++)
                    rows[i].CatalogOrder = i;
            }
        }

        private static readonly Entry[] Ordered =
        {
            // - Enforcer -
            new Entry("pallbearer", "Pallbearer", Y4NGZSkillTreeClass.Enforcer, 1, 1, "pallbearer",
                "Description: Carry a dead body with no slowdown and still use a one-handed item."),
            new Entry("lethal_hands_training", "Lethal Hands", Y4NGZSkillTreeClass.Enforcer, 2, 3, "lethal_hands",
                "Description: Punch enemies with your bare hands when empty-handed.\nLevel 1: 0.5 punch damage\nLevel 2: 1 punch damage\nLevel 3: 1.5 punch damage"),
            new Entry("extra_inventory_slot", "Tool Belt", Y4NGZSkillTreeClass.Enforcer, 3, 3, "deeper_pockets",
                "Description: Adds extra hotbar slots, plus a second two-handed carry at max rank.\nLevel 1: 5 hotbar slots\nLevel 2: 6 hotbar slots\nLevel 3: 7 hotbar slots, 2 two-handed items",
                defaultRequires: new[] { "pallbearer" },
                requiredProviders: OptionalUpgradeProvider.NativeInventory,
                configName: "Deeper Pockets"),
            new Entry("adrenaline_rush", "Nine Lives", Y4NGZSkillTreeClass.Enforcer, 4, 2, "adrenaline_rush",
                "Description: Gain a recharging shield and survive one lethal hit per round.\nLevel 1: Shield equal to max HP after 15s out of combat\nLevel 2: Survive 1 lethal hit at 1 HP with 4s invincibility",
                defaultRequires: new[] { "lethal_hands_training" }),

            // - Ghost -
            new Entry("light_feet", "Light Feet", Y4NGZSkillTreeClass.Ghost, 1, 3, "light_feet",
                "Description: Protects you from landmines, turrets and lightning.\nLevel 1: Ignore landmines\nLevel 2: +2.5s turret firing delay\nLevel 3: Immune to lightning"),
            new Entry("sixth_sense", "Sixth Sense", Y4NGZSkillTreeClass.Ghost, 1, 3, "sixth_sense",
                "Description: Outlines exits, objectives, hazards, items and enemies through walls.\nLevel 1: Exits and objectives 15m; hazards 5m\nLevel 2: Items 10m\nLevel 3: Enemies 15m"),
            new Entry("chameleon", "Chameleon", Y4NGZSkillTreeClass.Ghost, 1, 3, "chameleon",
                "Description: Security cameras take longer to detect you.\nLevel 1: +15% camera detection time\nLevel 2: +30% camera detection time\nLevel 3: +50% camera detection time",
                requiredProviders: OptionalUpgradeProvider.LethalCctv),
            new Entry("panic_slide", "Escape Artist", Y4NGZSkillTreeClass.Ghost, 2, 3, "panic_slide",
                "Description: Unlocks a sprint slide, ledge grab and double jump.\nLevel 1: Sprint slide\nLevel 2: Ledge grab\nLevel 3: Double jump",
                defaultRequires: new[] { "light_feet" }),
            new Entry("lone_wolf", "Lone Wolf", Y4NGZSkillTreeClass.Ghost, 3, 3, "lone_wolf",
                "Description: Boosts stamina recovery, defense and exit speed when away from teammates.\nLevel 1: +25% stamina recovery\nLevel 2: -15% damage taken\nLevel 3: +50% stamina recovery; +10% speed toward exit or ship",
                defaultRequires: new[] { "sixth_sense" }),
            new Entry("shadow_step", "Shadow Step", Y4NGZSkillTreeClass.Ghost, 4, 1, "shadow_step",
                "Description: Turn invisible with unlimited stamina for 6s once per round.",
                defaultRequires: new[] { "lone_wolf" }),

            // - Technician -
            new Entry("turret_hacker", "Field Mechanic", Y4NGZSkillTreeClass.Technician, 1, 2, "field_mechanic",
                "Description: Unlock locked doors by hand and repair the ship battery.\nLevel 1: Unlock locked doors\nLevel 2: Repair the ship battery"),
            new Entry("scavenger", "Scavenger", Y4NGZSkillTreeClass.Technician, 2, 3, "scavenger",
                "Description: Gain more rounds from ammo pickups.\nLevel 1: +10% ammo\nLevel 2: +25% ammo\nLevel 3: +40% ammo",
                requiredProviders: OptionalUpgradeProvider.BetterArmory),
            new Entry("field_operations", "Field Operations", Y4NGZSkillTreeClass.Technician, 2, 1, "field_operations",
                "Description: Equips a tablet with a map, live readouts, and trap and door controls."),
            new Entry("deathbound", "Deathbound", Y4NGZSkillTreeClass.Technician, 3, 1, "deathbound",
                "Description: Keep the item in your leftmost hotbar slot when you die.",
                defaultRequires: new[] { "turret_hacker" }),
            new Entry("courier_drone", "Courier Drone", Y4NGZSkillTreeClass.Technician, 4, 3, "courier_drone",
                "Description: Summon a tablet-controlled drone to haul scrap, guard teammates and fight.\nLevel 1: 25 lb carry; flame burst when hit\nLevel 2: Ranged weapon\nLevel 3: Manual piloting",
                defaultRequires: new[] { "field_operations" },
                dependsOnUpgradeIds: new[] { "field_operations" }),

            // - Foreman -
            new Entry("buddy_system", "Buddy System", Y4NGZSkillTreeClass.Foreman, 1, 2, "buddy_system",
                "Description: Buffs and outlines nearby teammates within 15m.\nLevel 1: +7% speed and -7% damage taken for nearby teammates\nLevel 2: Outline hidden teammates within 15m"),
            new Entry("ping", "Ping", Y4NGZSkillTreeClass.Foreman, 2, 2, "ping",
                "Description: Ping targets to outline them and reduce damage for 5s.\nLevel 1: Pinged enemies deal 25% less damage\nLevel 2: Pinged teammates take 25% less damage",
                defaultRequires: new[] { "buddy_system" }),
            new Entry("worklight_beacon", "Worklights", Y4NGZSkillTreeClass.Foreman, 2, 3, "worklight_beacon",
                "Description: Throw sticky worklights that attach to any surface.\nLevel 1: 3 lights, 10m radius\nLevel 2: 5 lights, 13m radius\nLevel 3: 7 lights, 17m radius",
                configName: "Worklight Beacon"),
            new Entry("command_net", "Supervisor", Y4NGZSkillTreeClass.Foreman, 2, 3, "command_net",
                "Description: Adds a built-in walkie-talkie, teammate injury outlines and a minimap.\nLevel 1: Built-in walkie-talkie\nLevel 2: Outline injured teammates for 5s\nLevel 3: HUD minimap",
                defaultRequires: new[] { "buddy_system" }, configName: "Command Net"),
            // Display rename only: id "veteran" is load-bearing (force_field save migration).
            new Entry("veteran", "Overachiever", Y4NGZSkillTreeClass.Foreman, 3, 3, "veteran",
                "Description: Earn extra upgrade tokens on every promotion.\nLevel 1: +1 token per promotion\nLevel 2: +2 tokens per promotion\nLevel 3: +3 tokens per promotion",
                defaultRequires: new[] { "command_net" }),
            new Entry("inspire", "Inspire", Y4NGZSkillTreeClass.Foreman, 4, 1, "inspire",
                "Description: Revive a dead teammate within 7m (50% chance, 5s cooldown).",
                defaultRequires: new[] { "ping" },
                dependsOnUpgradeIds: new[] { "ping" }),

            // - Late Game Upgrades (#435) -
            //
            // Every row below needs com.malco.lethalcompany.moreshipupgrades and is registered by
            // LguUpgradeBridge, which buys the matching Late Game Upgrades rank with Y4NGZ tokens
            // and applies it to the buying player alone. They carry an optional-provider
            // requirement, so they never supply the native-only ladder. In the class-tree layout
            // their live ranks supply their tree's gates instead (#701, GateSupply); LGU-only and
            // the separate catalog register them on the flat UPGRADES page, outside every tree.
            //
            // Display names drop the "LGU " prefix; ConfigName keeps the original title so
            // config sections and keys are unchanged.
            //
            // Sub-tier counts here are Late Game Upgrades' stock rank counts. The live count comes
            // from the Late Game Upgrades configuration at registration time, so a shortened or
            // lengthened price list is honoured and a switched-off upgrade never reaches the tree.
            // The per-level copy is generated then too, from the values the upgrade's own effect
            // code reads (LguUpgradeBridge.TryDescribe, #442). The descriptions below are only the
            // fallback when a value cannot be read, so they state no magnitudes of their own.
            //
            // Charging Booster is not imported (#442): it fits a station to every radar booster
            // and syncs its cooldown to the crew, so it stays in Late Game Upgrades' credit store.

            // - Enforcer -
            new Entry("lgu_back_muscles", "Back Muscles", Y4NGZSkillTreeClass.Enforcer, 1, 4, "lgu_back_muscles",
                "Description: Carry heavy items with less weight penalty.",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Back Muscles"),
            new Entry("lgu_stimpack", "Stimpack", Y4NGZSkillTreeClass.Enforcer, 1, 4, "lgu_stimpack",
                "Description: Increases your maximum health.",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Stimpack"),
            new Entry("lgu_beekeeper", "Beekeeper", Y4NGZSkillTreeClass.Enforcer, 1, 4, "lgu_beekeeper",
                "Description: Reduces bee and hornet sting damage and raises hive value at max rank.",
                defaultRequires: new[] { "lgu_stimpack" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Beekeeper"),
            new Entry("lgu_protein_powder", "Protein Powder", Y4NGZSkillTreeClass.Enforcer, 2, 2, "lgu_protein_powder",
                "Description: Increases melee damage with shovels, signs and kitchen knives.",
                defaultRequires: new[] { "lgu_back_muscles" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Protein Powder"),
            new Entry("lgu_deeper_pockets", "Deeper Pockets", Y4NGZSkillTreeClass.Enforcer, 2, 2, "lgu_deeper_pockets",
                "Description: Carry more two-handed items at once.",
                defaultRequires: new[] { "lgu_back_muscles" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Deeper Pockets"),
            new Entry("lgu_explosion_resistance", "Explosion Resistance", Y4NGZSkillTreeClass.Enforcer, 2, 3, "lgu_explosion_resistance",
                "Description: Reduces damage taken from explosions.",
                defaultRequires: new[] { "lgu_stimpack" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Explosion Resistance"),
            new Entry("lgu_effective_bandaids", "Effective Bandaids", Y4NGZSkillTreeClass.Enforcer, 2, 4, "lgu_effective_bandaids",
                "Description: Restores more health per natural healing tick.",
                defaultRequires: new[] { "lgu_stimpack" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Effective Bandaids"),
            new Entry("lgu_bullet_resistance", "Bullet Resistance", Y4NGZSkillTreeClass.Enforcer, 3, 3, "lgu_bullet_resistance",
                "Description: Reduces damage from turret and shotgun bullets.",
                defaultRequires: new[] { "lgu_explosion_resistance" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Bullet Resistance"),
            new Entry("lgu_hollow_point", "Hollow Point", Y4NGZSkillTreeClass.Enforcer, 3, 2, "lgu_hollow_point",
                "Description: Increases damage dealt by your firearms.",
                defaultRequires: new[] { "lgu_protein_powder" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Hollow Point"),
            new Entry("lgu_long_barrel", "Long Barrel", Y4NGZSkillTreeClass.Enforcer, 3, 3, "lgu_long_barrel",
                "Description: Increases firearm range and effective damage distance.",
                defaultRequires: new[] { "lgu_hollow_point" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Long Barrel"),
            new Entry("lgu_sleight_of_hand", "Sleight of Hand", Y4NGZSkillTreeClass.Enforcer, 4, 4, "lgu_sleight_of_hand",
                "Description: Reloads firearms faster.",
                defaultRequires: new[] { "lgu_long_barrel" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Sleight of Hand"),
            new Entry("lgu_silver_bullets", "Silver Bullets", Y4NGZSkillTreeClass.Enforcer, 4, 1, "lgu_silver_bullets",
                "Description: Your firearms can kill the Ghost Girl.",
                defaultRequires: new[] { "lgu_hollow_point" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Silver Bullets"),

            // - Ghost -
            new Entry("lgu_running_shoes", "Running Shoes", Y4NGZSkillTreeClass.Ghost, 1, 4, "lgu_running_shoes",
                "Description: Increases your movement speed and quiets footsteps at max rank.",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Running Shoes"),
            new Entry("lgu_strong_legs", "Strong Legs", Y4NGZSkillTreeClass.Ghost, 1, 4, "lgu_strong_legs",
                "Description: Increases your jump height.",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Strong Legs"),
            new Entry("lgu_bigger_lungs", "Bigger Lungs", Y4NGZSkillTreeClass.Ghost, 2, 4, "lgu_bigger_lungs",
                "Description: Increases sprint time, stamina recovery and jump efficiency.",
                defaultRequires: new[] { "lgu_running_shoes" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Bigger Lungs"),
            new Entry("lgu_carbon_kneejoints", "Carbon Kneejoints", Y4NGZSkillTreeClass.Ghost, 2, 4, "lgu_carbon_kneejoints",
                "Description: Move faster while crouching.",
                defaultRequires: new[] { "lgu_running_shoes" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Carbon Kneejoints"),
            new Entry("lgu_hiking_boots", "Hiking Boots", Y4NGZSkillTreeClass.Ghost, 2, 4, "lgu_hiking_boots",
                "Description: Reduces movement slowdown on uphill slopes.",
                defaultRequires: new[] { "lgu_strong_legs" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Hiking Boots"),
            new Entry("lgu_reinforced_boots", "Reinforced Boots", Y4NGZSkillTreeClass.Ghost, 3, 5, "lgu_reinforced_boots",
                "Description: Reduces damage from falls and jetpack crashes.",
                defaultRequires: new[] { "lgu_hiking_boots" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Reinforced Boots"),
            new Entry("lgu_rubber_boots", "Rubber Boots", Y4NGZSkillTreeClass.Ghost, 2, 4, "lgu_rubber_boots",
                "Description: Reduces movement slowdown in water and quicksand.",
                defaultRequires: new[] { "lgu_strong_legs" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Rubber Boots"),
            new Entry("lgu_traction_boots", "Traction Boots", Y4NGZSkillTreeClass.Ghost, 3, 4, "lgu_traction_boots",
                "Description: Increases traction for sharper turns and faster stops.",
                defaultRequires: new[] { "lgu_carbon_kneejoints" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Traction Boots"),
            new Entry("lgu_climbing_gloves", "Climbing Gloves", Y4NGZSkillTreeClass.Ghost, 3, 4, "lgu_climbing_gloves",
                "Description: Climb ladders faster.",
                defaultRequires: new[] { "lgu_bigger_lungs" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Climbing Gloves"),
            new Entry("lgu_oxygen_canisters", "Oxygen Canisters", Y4NGZSkillTreeClass.Ghost, 2, 4, "lgu_oxygen_canisters",
                "Description: Hold your breath longer underwater.",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Oxygen Canisters",
                defaultTree: UpgradeTree.General),
            new Entry("lgu_clay_glasses", "Clay Glasses", Y4NGZSkillTreeClass.Ghost, 2, 5, "lgu_clay_glasses",
                "Description: Spot the Clay Surgeon from farther away.",
                defaultRequires: new[] { "sixth_sense" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Clay Glasses"),
            new Entry("lgu_fedora_suit", "Fedora Suit", Y4NGZSkillTreeClass.Ghost, 2, 1, "lgu_fedora_suit",
                "Description: Butlers leave you alone when you are by yourself.",
                defaultRequires: new[] { "chameleon" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Fedora Suit"),

            // - Technician -
            new Entry("lgu_better_scanner", "Better Scanner", Y4NGZSkillTreeClass.Technician, 1, 3, "lgu_better_scanner",
                "Description: Extends scan range, adds terminal scan commands and scans through walls.\nLevel 1: Longer scan range\nLevel 2: Terminal scan commands (players, enemies, scrap, hives, doors)\nLevel 3: Scan scrap through walls",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Better Scanner"),
            new Entry("lgu_quick_hands", "Quick Hands", Y4NGZSkillTreeClass.Technician, 1, 5, "lgu_quick_hands",
                "Description: Speeds up hold interactions on objects.",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Quick Hands"),
            new Entry("lgu_mechanical_arms", "Mechanical Arms", Y4NGZSkillTreeClass.Technician, 2, 4, "lgu_mechanical_arms",
                "Description: Grab items and use interactables from farther away.",
                defaultRequires: new[] { "lgu_quick_hands" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Mechanical Arms"),
            new Entry("lgu_lithium_batteries", "Lithium Batteries", Y4NGZSkillTreeClass.Technician, 2, 5, "lgu_lithium_batteries",
                "Description: Battery-powered items you use drain slower.",
                defaultRequires: new[] { "lgu_better_scanner" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Lithium Batteries"),
            new Entry("lgu_nv_headset_batteries", "NV Headset Batteries", Y4NGZSkillTreeClass.Technician, 3, 3, "lgu_nv_headset_batteries",
                "Description: Night vision goggles last longer and recharge faster.",
                defaultRequires: new[] { "lgu_lithium_batteries" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU NV Headset Batteries"),
            new Entry("lgu_locksmith", "Locksmith", Y4NGZSkillTreeClass.Technician, 3, 1, "lgu_locksmith",
                "Description: Pick locked doors by hand with a pin minigame.",
                defaultRequires: new[] { "lgu_mechanical_arms" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Locksmith"),
            new Entry("lgu_aluminium_coils", "Aluminium Coils", Y4NGZSkillTreeClass.Technician, 3, 4, "lgu_aluminium_coils",
                "Description: Improves zap gun range, stun time, control and cooldown.",
                defaultRequires: new[] { "lgu_lithium_batteries" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Aluminium Coils"),
            new Entry("lgu_jet_fuel", "Jet Fuel", Y4NGZSkillTreeClass.Technician, 3, 4, "lgu_jet_fuel",
                "Description: Increases jetpack flight acceleration.",
                defaultRequires: new[] { "lgu_lithium_batteries" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Jet Fuel"),
            new Entry("lgu_jetpack_thrusters", "Jetpack Thrusters", Y4NGZSkillTreeClass.Technician, 3, 4, "lgu_jetpack_thrusters",
                "Description: Increases jetpack top flight speed.",
                defaultRequires: new[] { "lgu_jet_fuel" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Jetpack Thrusters"),

            // - Foreman -
            new Entry("lgu_medical_nanobots", "Medical Nanobots", Y4NGZSkillTreeClass.Foreman, 2, 4, "lgu_medical_nanobots",
                "Description: Raises the health limit for natural healing.",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Medical Nanobots"),
            // Walkie GPS is sold only while Supervisor is switched off or in LGU-only mode, so
            // requiring Supervisor could never apply.
            new Entry("lgu_walkie_gps", "Walkie GPS", Y4NGZSkillTreeClass.Foreman, 3, 1, "lgu_walkie_gps",
                "Description: Shows your position and the time while holding a walkie-talkie.",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Walkie GPS"),
            new Entry("lgu_sick_beats", "Sick Beats", Y4NGZSkillTreeClass.Foreman, 3, 1, "lgu_sick_beats",
                "Description: Nearby boombox or Cruiser radio music grants buffs.",
                defaultRequires: new[] { "buddy_system" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Sick Beats"),
            new Entry("lgu_tzp_buffer", "TZP Buffer", Y4NGZSkillTreeClass.Foreman, 3, 3, "lgu_tzp_buffer",
                "Description: Boosts TZP-Inhalant benefits and reduces its side effects.",
                defaultRequires: new[] { "lgu_medical_nanobots" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU TZP Buffer"),
            new Entry("lgu_weed_genetic_manipulation", "Weed Genetic Manipulation", Y4NGZSkillTreeClass.Foreman, 3, 4, "lgu_weed_genetic_manipulation",
                "Description: Makes Weed Killer clear plants faster.",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Weed Genetic Manipulation",
                defaultTree: UpgradeTree.General)
        };

        private static readonly Dictionary<string, Entry> ById = BuildIndex();

        internal static IReadOnlyList<Entry> All => Ordered;

        internal static Entry Get(string id)
        {
            if (TryGet(id, out Entry entry))
                return entry;

            throw new InvalidOperationException($"No catalog row for upgrade '{id}'.");
        }

        internal static bool TryGet(string id, out Entry entry)
        {
            entry = null;
            return !string.IsNullOrWhiteSpace(id)
                && ById.TryGetValue(id.Trim(), out entry);
        }

        private static Dictionary<string, Entry> BuildIndex()
        {
            Entry.AssignCatalogOrder(Ordered);
            var index = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Ordered.Length; i++)
                index[Ordered[i].Id] = Ordered[i];
            return index;
        }
    }
}
