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
                "Description: Carry a dead body and still hold a one-handed item. Carried bodies do not slow you.\nLevel 1: While you carry a dead body, you can switch to and use a one-handed item in another slot. The body's weight does not slow you."),
            new Entry("lethal_hands_training", "Lethal Hands", Y4NGZSkillTreeClass.Enforcer, 2, 3, "lethal_hands",
                "Description: Left click while empty-handed to put your fists up.\nLevel 1: Punches deal 0.5 damage\nLevel 2: Punches deal 1 damage\nLevel 3: Punches deal 1.5 damage."),
            new Entry("extra_inventory_slot", "Tool Belt", Y4NGZSkillTreeClass.Enforcer, 3, 3, "deeper_pockets",
                "Description: Adds hotbar slots to the standard four.\nLevel 1: Five hotbar slots.\nLevel 2: Six hotbar slots.\nLevel 3: Seven hotbar slots, and you can carry two two-handed items at once.",
                defaultRequires: new[] { "pallbearer" },
                requiredProviders: OptionalUpgradeProvider.NativeInventory,
                configName: "Deeper Pockets"),
            new Entry("adrenaline_rush", "Nine Lives", Y4NGZSkillTreeClass.Enforcer, 4, 2, "adrenaline_rush",
                "Description: Grants a passive shield that also gives a temporary period of invincibility upon taking lethal damage once a round.\nLevel 1: After 15 seconds without taking damage, gain a separate shield equal to your health.\nLevel 2: Damage that would otherwise be lethal will now leave you at 1 HP with a period of 4 seconds of invincibility. Only works once per round.",
                defaultRequires: new[] { "lethal_hands_training" }),

            // - Ghost -
            new Entry("light_feet", "Light Feet", Y4NGZSkillTreeClass.Ghost, 1, 3, "light_feet",
                "Description: Traps and hazards are easier to avoid\nLevel 1: You no longer set off landmines.\nLevel 2: Turrets take 2.5s longer to notice you.\nLevel 3: Lightning strikes no longer damage or kill you."),
            new Entry("sixth_sense", "Sixth Sense", Y4NGZSkillTreeClass.Ghost, 1, 3, "sixth_sense",
                "Description: Outlines scrap, exits and enemies through walls.\nLevel 1: Entrances, objectives and hazards are outlined when within a 15m range.\nLevel 2: Scrap and items are outlined when within a 10m range.\nLevel 3: Enemies within 15m are outlined"),
            new Entry("chameleon", "Chameleon", Y4NGZSkillTreeClass.Ghost, 1, 3, "chameleon",
                "Description: CCTV cameras take longer to detect you.\nLevel 1: Cameras take 15% longer to detect you.\nLevel 2: Cameras take 30% longer to detect you.\nLevel 3: Cameras take 50% longer to detect you.",
                requiredProviders: OptionalUpgradeProvider.LethalCctv),
            new Entry("panic_slide", "Escape Artist", Y4NGZSkillTreeClass.Ghost, 2, 3, "panic_slide",
                "Description: Unlocks new movement abilities including a power slide, ledge grab and an extra jump\nLevel 1: Unlocks the ability to crouch while sprinting to power slide.\nLevel 2: Unlocks ability to jump into a ledge to automatically pull yourself up.\nLevel 3: Unlocks a second jump.",
                defaultRequires: new[] { "light_feet" }),
            new Entry("lone_wolf", "Lone Wolf", Y4NGZSkillTreeClass.Ghost, 3, 3, "lone_wolf",
                "Description: When you are alone, gain extra stamina, damage reduction and extra movement speed towards the ship.\nLevel 1: Gain stamina back 25% when alone.\nLevel 2: Take 15% less damage when alone.\nLevel 3: Gain an additional 25% stamina as well as bonus movement speed in the direction of the main entrance when inside of the facility and the ship when outside of the facility",
                defaultRequires: new[] { "sixth_sense" }),
            new Entry("shadow_step", "Shadow Step", Y4NGZSkillTreeClass.Ghost, 4, 1, "shadow_step",
                "Description: Adds the ability to go invisible for 6 seconds, gaining unlimited stamina for the duration of the ability. Once per round.\nLevel 1: Go invisible and gain unlimited stamina for a period of 6 seconds. Once per round.",
                defaultRequires: new[] { "lone_wolf" }),

            // - Technician -
            new Entry("turret_hacker", "Field Mechanic", Y4NGZSkillTreeClass.Technician, 1, 2, "field_mechanic",
                "Description: Unlock locked doors and repair the ship battery.\nLevel 1: Unlock locked doors\nLevel 2: The ship battery can be repaired."),
            new Entry("scavenger", "Scavenger", Y4NGZSkillTreeClass.Technician, 2, 3, "scavenger",
                "Description: Get extra value out of ammo pickups.\nLevel 1: Ammo pickups grant 10% more rounds.\nLevel 2: Ammo pickups grant 25% more rounds.\nLevel 3: Ammo pickups grant 40% more rounds.",
                requiredProviders: OptionalUpgradeProvider.BetterArmory),
            new Entry("field_operations", "Field Operations", Y4NGZSkillTreeClass.Technician, 2, 1, "field_operations",
                "Description: Unlocks a portable tablet that shows a map of the facility\nLevel 1: Unlocks the tablet: interior map, drone link, scan, and an uplink that takes 10 seconds to establish and then offers a scrap sweep and a trap shutdown. The tablet also carries stash codes, the camera list and camera shutdown, alarm control and lockdown."),
            new Entry("deathbound", "Deathbound", Y4NGZSkillTreeClass.Technician, 3, 1, "deathbound",
                "Description: The item in the hotbar furthest to your left will not be dropped on death and will return with you on respawn.\nLevel 1: Unlocks the deathbound slot.",
                defaultRequires: new[] { "turret_hacker" }),
            new Entry("courier_drone", "Courier Drone", Y4NGZSkillTreeClass.Technician, 4, 3, "courier_drone",
                "Description: Unlocks a commandable drone that is summoned via the Field Operations Tablet. Command the drone to pickup scrap, defend you or another player, attack a monster, or return to the ship.\nLevel 1: The drone can carry up to 25lb of scrap and will emit a burst of flames upon taking damage.\nLevel 2: The drone now has access to a ranged weapon and can attack monsters from a distance.\nLevel 3: The drone can now be piloted by the player via the Field Operations tablet.",
                defaultRequires: new[] { "field_operations" },
                dependsOnUpgradeIds: new[] { "field_operations" }),

            // - Foreman -
            new Entry("buddy_system", "Buddy System", Y4NGZSkillTreeClass.Foreman, 1, 2, "buddy_system",
                "Description: Nearby teammates receive bonus stats when they are within a certain range.\nLevel 1: Teammates within 15m gain a 7% movement boost and a 7% reduction to damage.\nLevel 2: Teammates within 15m that are not in the players line of sight are highlighted."),
            new Entry("ping", "Ping", Y4NGZSkillTreeClass.Foreman, 2, 2, "ping",
                "Description: Unlocks the ability to ping enemies, objectives, teammates, and monsters to apply an outline and a temporary stat change.\nLevel 1: Pinged enemies deal 25% less damage.\nLevel 2: Pinged teammates receive a 25% damage reduction.",
                defaultRequires: new[] { "buddy_system" }),
            new Entry("worklight_beacon", "Worklights", Y4NGZSkillTreeClass.Foreman, 2, 3, "worklight_beacon",
                "Description: Unlocks the ability to throw sticky worklights that attach onto any surface to light the area.\nLevel 1: Access to three worklights with a 10m lit radius\nLevel 2: Access to five worklights with a 13m lit radius\nLevel 3: Access to seven worklights with a 17m lit radius",
                configName: "Worklight Beacon"),
            new Entry("command_net", "Supervisor", Y4NGZSkillTreeClass.Foreman, 2, 3, "command_net",
                "Description: Unlocks improved communication tools.\nLevel 1: Unlocks a permanent walkie-talkie.\nLevel 2: Teammates that take damage are outlined for 5 seconds.\nLevel 3: Unlocks a mini-map.",
                defaultRequires: new[] { "buddy_system" }, configName: "Command Net"),
            // Display rename only: id "veteran" is load-bearing (force_field save migration).
            new Entry("veteran", "Overachiever", Y4NGZSkillTreeClass.Foreman, 3, 3, "veteran",
                "Description: Gain extra tokens for every promotion.\nLevel 1: Each promotion grants 1 extra token.\nLevel 2: Each promotion grants 2 extra tokens.\nLevel 3: Each promotion grants 3 extra tokens.",
                defaultRequires: new[] { "command_net" }),
            new Entry("inspire", "Inspire", Y4NGZSkillTreeClass.Foreman, 4, 1, "inspire",
                "Description: Unlocks the ability to revive a teammate with a swift movement of the hand.\nLevel 1: Inspire has a 5s cooldown and will only work 50% of the time.",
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
                "Description: Reduces the movement and stamina penalty from the scrap you are carrying.\nLevel 1: Carried weight penalty reduced.",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Back Muscles"),
            new Entry("lgu_stimpack", "Stimpack", Y4NGZSkillTreeClass.Enforcer, 1, 4, "lgu_stimpack",
                "Description: Raises your own maximum health.\nLevel 1: Maximum health raised.",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Stimpack"),
            new Entry("lgu_beekeeper", "Beekeeper", Y4NGZSkillTreeClass.Enforcer, 1, 4, "lgu_beekeeper",
                "Description: Circuit bees and Butler Hornets do significantly less damage to you.\nLevel 4: The commission on a nest you sell rises.",
                defaultRequires: new[] { "lgu_stimpack" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Beekeeper"),
            new Entry("lgu_protein_powder", "Protein Powder", Y4NGZSkillTreeClass.Enforcer, 2, 2, "lgu_protein_powder",
                "Description: Increases damage dealt with shovels and signs.\nLevel 1: Melee damage increased.",
                defaultRequires: new[] { "lgu_back_muscles" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Protein Powder"),
            new Entry("lgu_deeper_pockets", "Deeper Pockets", Y4NGZSkillTreeClass.Enforcer, 2, 2, "lgu_deeper_pockets",
                "Description: Increases the amount of two-handed items you can carry in your inventory.\nLevel 1: One extra two-handed item.",
                defaultRequires: new[] { "lgu_back_muscles" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Deeper Pockets"),
            new Entry("lgu_explosion_resistance", "Explosion Resistance", Y4NGZSkillTreeClass.Enforcer, 2, 3, "lgu_explosion_resistance",
                "Description: Increases your damage resistance to explosions.\nLevel 1: Explosion damage reduced.",
                defaultRequires: new[] { "lgu_stimpack" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Explosion Resistance"),
            // #435 fresh design: moved from Foreman tier 2 with the same ranks and prices.
            new Entry("lgu_effective_bandaids", "Effective Bandaids", Y4NGZSkillTreeClass.Enforcer, 2, 4, "lgu_effective_bandaids",
                "Description: Natural healing restores more health per tick. Your maximum health and the healing limit do not change.\nLevel 1: Health recovered per tick increased.",
                defaultRequires: new[] { "lgu_stimpack" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Effective Bandaids"),
            new Entry("lgu_bullet_resistance", "Bullet Resistance", Y4NGZSkillTreeClass.Enforcer, 3, 3, "lgu_bullet_resistance",
                "Description: Reduces damage from turret bullets and shotguns.\nLevel 1: Bullet damage reduced.",
                defaultRequires: new[] { "lgu_explosion_resistance" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Bullet Resistance"),
            new Entry("lgu_hollow_point", "Hollow Point", Y4NGZSkillTreeClass.Enforcer, 3, 2, "lgu_hollow_point",
                "Description: Your firearms deal more damage.\nLevel 1: Firearm damage increased.",
                defaultRequires: new[] { "lgu_protein_powder" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Hollow Point"),
            new Entry("lgu_long_barrel", "Long Barrel", Y4NGZSkillTreeClass.Enforcer, 3, 3, "lgu_long_barrel",
                "Description: Longer firearm range and damage falloff.\nLevel 1: Firearm range increased.",
                defaultRequires: new[] { "lgu_hollow_point" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Long Barrel"),
            new Entry("lgu_sleight_of_hand", "Sleight of Hand", Y4NGZSkillTreeClass.Enforcer, 4, 4, "lgu_sleight_of_hand",
                "Description: Faster firearm reloads.\nLevel 1: Firearm reloads take less time.",
                defaultRequires: new[] { "lgu_long_barrel" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Sleight of Hand"),
            new Entry("lgu_silver_bullets", "Silver Bullets", Y4NGZSkillTreeClass.Enforcer, 4, 1, "lgu_silver_bullets",
                "Description: Your firearms can kill the Ghost Girl.\nLevel 1: Firearm hits can kill the Ghost Girl.",
                defaultRequires: new[] { "lgu_hollow_point" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Silver Bullets"),

            // - Ghost -
            new Entry("lgu_running_shoes", "Running Shoes", Y4NGZSkillTreeClass.Ghost, 1, 4, "lgu_running_shoes",
                "Description: Increases your movement speed.\nLevel 4: Footstep noise reduced.",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Running Shoes"),
            new Entry("lgu_strong_legs", "Strong Legs", Y4NGZSkillTreeClass.Ghost, 1, 4, "lgu_strong_legs",
                "Description: Increases your jump force.\nLevel 1: Jump height increased.",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Strong Legs"),
            new Entry("lgu_bigger_lungs", "Bigger Lungs", Y4NGZSkillTreeClass.Ghost, 2, 4, "lgu_bigger_lungs",
                "Description: Increases your sprint duration.\nLevel 3: Stamina recovers faster and jumping costs less stamina.",
                defaultRequires: new[] { "lgu_running_shoes" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Bigger Lungs"),
            new Entry("lgu_carbon_kneejoints", "Carbon Kneejoints", Y4NGZSkillTreeClass.Ghost, 2, 4, "lgu_carbon_kneejoints",
                "Description: Decreases the movement speed loss when crouching.\nLevel 1: Crouch penalty reduced.",
                defaultRequires: new[] { "lgu_running_shoes" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Carbon Kneejoints"),
            new Entry("lgu_hiking_boots", "Hiking Boots", Y4NGZSkillTreeClass.Ghost, 2, 4, "lgu_hiking_boots",
                "Description: Reduces the movement speed penalty on slopes.\nLevel 1: Uphill penalty reduced.",
                defaultRequires: new[] { "lgu_strong_legs" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Hiking Boots"),
            new Entry("lgu_reinforced_boots", "Reinforced Boots", Y4NGZSkillTreeClass.Ghost, 3, 5, "lgu_reinforced_boots",
                "Description: Reduces incoming fall damage.\nLevel 1: Fall damage reduced.",
                defaultRequires: new[] { "lgu_hiking_boots" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Reinforced Boots"),
            new Entry("lgu_rubber_boots", "Rubber Boots", Y4NGZSkillTreeClass.Ghost, 2, 4, "lgu_rubber_boots",
                "Description: Reduces movement hindrance when walking on water and quicksand.\nLevel 1: Water and quicksand hinder you less.",
                defaultRequires: new[] { "lgu_strong_legs" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Rubber Boots"),
            new Entry("lgu_traction_boots", "Traction Boots", Y4NGZSkillTreeClass.Ghost, 3, 4, "lgu_traction_boots",
                "Description: Increases your traction for easier direction changes and stopping.\nLevel 1: Traction increased.",
                defaultRequires: new[] { "lgu_carbon_kneejoints" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Traction Boots"),
            new Entry("lgu_climbing_gloves", "Climbing Gloves", Y4NGZSkillTreeClass.Ghost, 3, 4, "lgu_climbing_gloves",
                "Description: Increases your ladder climbing speed.\nLevel 1: Ladder speed increased.",
                defaultRequires: new[] { "lgu_bigger_lungs" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Climbing Gloves"),
            new Entry("lgu_oxygen_canisters", "Oxygen Canisters", Y4NGZSkillTreeClass.Ghost, 2, 4, "lgu_oxygen_canisters",
                "Description: Decreases your oxygen consumption rate.\nLevel 1: Oxygen lasts longer.",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Oxygen Canisters",
                defaultTree: UpgradeTree.General),
            new Entry("lgu_clay_glasses", "Clay Glasses", Y4NGZSkillTreeClass.Ghost, 2, 5, "lgu_clay_glasses",
                "Description: Increases the maximum distance from which you can spot a Clay Surgeon entity.\nLevel 1: Spotting distance increased.",
                defaultRequires: new[] { "sixth_sense" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Clay Glasses"),
            new Entry("lgu_fedora_suit", "Fedora Suit", Y4NGZSkillTreeClass.Ghost, 2, 1, "lgu_fedora_suit",
                "Description: Butlers no longer attack you for being alone. They still retaliate if attacked.\nLevel 1: Butlers treat you as staff and leave you alone.",
                defaultRequires: new[] { "chameleon" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Fedora Suit"),

            // - Technician -
            new Entry("lgu_better_scanner", "Better Scanner", Y4NGZSkillTreeClass.Technician, 1, 3, "lgu_better_scanner",
                "Description: Extends your scanner range and adds scan commands. At max level you can scan scrap through walls.\nLevel 1: Ship and entrance pings reach further. All other pings also reach further.\nLevel 2: Unlocks five new scan commands: scan player, scan enemies, scan scrap, scan hives, scan doors.\nLevel 3: Scan scrap through walls.",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Better Scanner"),
            new Entry("lgu_quick_hands", "Quick Hands", Y4NGZSkillTreeClass.Technician, 1, 5, "lgu_quick_hands",
                "Description: Increases your interaction speed on objects.\nLevel 1: Interaction speed increased.",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Quick Hands"),
            new Entry("lgu_mechanical_arms", "Mechanical Arms", Y4NGZSkillTreeClass.Technician, 2, 4, "lgu_mechanical_arms",
                "Description: Increases your reach when grabbing items and using interactables.\nLevel 1: Reach increased.",
                defaultRequires: new[] { "lgu_quick_hands" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Mechanical Arms"),
            new Entry("lgu_lithium_batteries", "Lithium Batteries", Y4NGZSkillTreeClass.Technician, 2, 5, "lgu_lithium_batteries",
                "Description: Battery-powered items you carry drain more slowly.\nLevel 1: Battery drain reduced.",
                defaultRequires: new[] { "lgu_better_scanner" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Lithium Batteries"),
            new Entry("lgu_nv_headset_batteries", "NV Headset Batteries", Y4NGZSkillTreeClass.Technician, 3, 3, "lgu_nv_headset_batteries",
                "Description: Increases regen speed and decreases depletion speed of the night vision headset.\nLevel 1: Headset battery life improved.",
                defaultRequires: new[] { "lgu_lithium_batteries" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU NV Headset Batteries"),
            new Entry("lgu_locksmith", "Locksmith", Y4NGZSkillTreeClass.Technician, 3, 1, "lgu_locksmith",
                "Description: Allows you to pick locked doors by completing a minigame.\nLevel 1: You can pick a locked door by hand, with no lockpicker.",
                defaultRequires: new[] { "lgu_mechanical_arms" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Locksmith"),
            new Entry("lgu_aluminium_coils", "Aluminium Coils", Y4NGZSkillTreeClass.Technician, 3, 4, "lgu_aluminium_coils",
                "Description: Provides buffs to the zap gun: increased stun range, longer stun timer, and reduced cooldown.\nLevel 1: Zap gun handling improved.",
                defaultRequires: new[] { "lgu_lithium_batteries" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Aluminium Coils"),
            // #435 fresh design: Jet Fuel and Jetpack Thrusters open at tier 3 (3/4/5/6).
            new Entry("lgu_jet_fuel", "Jet Fuel", Y4NGZSkillTreeClass.Technician, 3, 4, "lgu_jet_fuel",
                "Description: Increases the acceleration rate of the jetpack while in flight.\nLevel 1: Jetpack acceleration increased.",
                defaultRequires: new[] { "lgu_lithium_batteries" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Jet Fuel"),
            new Entry("lgu_jetpack_thrusters", "Jetpack Thrusters", Y4NGZSkillTreeClass.Technician, 3, 4, "lgu_jetpack_thrusters",
                "Description: Increases the maximum speed of the jetpack while in flight.\nLevel 1: Jetpack top speed increased.",
                defaultRequires: new[] { "lgu_jet_fuel" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Jetpack Thrusters"),

            // - Foreman -
            new Entry("lgu_medical_nanobots", "Medical Nanobots", Y4NGZSkillTreeClass.Foreman, 2, 4, "lgu_medical_nanobots",
                "Description: Natural healing continues up to a higher health limit. It does not change how much each tick heals.\nLevel 1: Healing limit raised.",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Medical Nanobots"),
            // No default requirement (#806): Walkie GPS is sold only while Supervisor is switched
            // off or in LGU-only mode, so requiring Supervisor could never apply.
            new Entry("lgu_walkie_gps", "Walkie GPS", Y4NGZSkillTreeClass.Foreman, 3, 1, "lgu_walkie_gps",
                "Description: Displays your position and time when holding a walkie talkie.\nLevel 1: Walkie talkie shows position and time.",
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Walkie GPS"),
            new Entry("lgu_sick_beats", "Sick Beats", Y4NGZSkillTreeClass.Foreman, 3, 1, "lgu_sick_beats",
                "Description: Boomboxes playing music near you grant movement speed, damage boost and damage reduction.\nLevel 1: Music buffs active near you.",
                defaultRequires: new[] { "buddy_system" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU Sick Beats"),
            new Entry("lgu_tzp_buffer", "TZP Buffer", Y4NGZSkillTreeClass.Foreman, 3, 3, "lgu_tzp_buffer",
                "Description: Increases the effectiveness of the TZP-Inhalant positive effects while decreasing negative effects.\nLevel 1: TZP inhaler works better for you.",
                defaultRequires: new[] { "lgu_medical_nanobots" },
                requiredProviders: OptionalUpgradeProvider.LateGameUpgrades,
                configName: "LGU TZP Buffer"),
            new Entry("lgu_weed_genetic_manipulation", "Weed Genetic Manipulation", Y4NGZSkillTreeClass.Foreman, 3, 4, "lgu_weed_genetic_manipulation",
                "Description: Increases the effectiveness of the Weed Killer item in eradicating plants.\nLevel 1: Weed killer works faster.",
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
