using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Config
{
    /// <summary>
    /// Human-readable progression and XP settings grouped into the Progression and XP Sources
    /// sections of Y4NGZUpgrades.cfg. Every award has an explicit enable switch; zero remains a
    /// supported amount, but the switch is the explicit way to disable a source.
    /// </summary>
    internal sealed class ProgressionSettings
    {
        private readonly Dictionary<string, HostXpSetting<float>> _contractCompletedMultipliers =
            new Dictionary<string, HostXpSetting<float>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, HostXpSetting<bool>> _contractSourceEnabled =
            new Dictionary<string, HostXpSetting<bool>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Every [XP Sources] setting below, in bind order. Each reads this player's own config entry,
        /// or in a lobby the host's value, which lives here in memory only and never in a config entry.
        /// </summary>
        internal readonly HostXpTable HostXp = new HostXpTable(
            m => Plugin.Log?.LogInfo(m), m => Plugin.Log?.LogWarning(m), ProgressionManager.LogDebug);

        internal ConfigEntry<bool> Enabled;
        internal ConfigEntry<bool> PurchasesCostTokens;
        internal ConfigEntry<bool> DebugLogging;
        internal ConfigEntry<LguUpgradeMode> LguMode;
        internal ConfigEntry<LguCatalogPreset> LguCatalogPreset;
        internal ConfigEntry<bool> IntegrateLgu;
        internal ConfigEntry<int> LguPerkUnlockEveryNRanks;
        internal ConfigEntry<string>[] RankNames;
        internal ConfigEntry<int>[] XpRequiredForNextRank;
        internal ConfigEntry<int> TokensRanks1To5;
        internal ConfigEntry<int> TokensRanks6To10;
        internal ConfigEntry<int> TokensRanks11To19;
        internal ConfigEntry<int> TokensRanks20To30;
        internal ConfigEntry<float> PerkStatusOffsetX;
        internal ConfigEntry<float> PerkStatusOffsetY;
        internal ConfigEntry<PlayerNameTagMode> PlayerNameTags;
        internal HostXpSetting<float> BaseSprintStaminaMultiplier;

        internal HostXpSetting<bool> ScrapPickupEnabled;
        internal HostXpSetting<float> ScrapPickupXpPerValue;
        internal HostXpSetting<bool> ScrapDeliveredEnabled;
        internal HostXpSetting<float> ScrapDeliveredXpPerValue;
        internal HostXpSetting<bool> MonsterKillEnabled;
        internal HostXpSetting<int> MonsterKillXpPerPower;
        internal HostXpSetting<int> MonsterKillMinXp;
        internal HostXpSetting<int> MonsterKillMaxXp;
        internal HostXpSetting<float> KillAttributionWindowSeconds;
        internal HostXpSetting<bool> SurvivalTimeEnabled;
        internal HostXpSetting<int> SurvivalXpPerMinute;
        internal HostXpSetting<int> SurvivalMaxMinutesPerRound;
        internal HostXpSetting<bool> SurvivalExtractBonusEnabled;
        internal HostXpSetting<int> SurvivalExtractBonus;
        internal HostXpSetting<bool> BodyRetrievalEnabled;
        internal HostXpSetting<int> BodyRetrievalXp;
        internal HostXpSetting<bool> MainframeHackEnabled;
        internal HostXpSetting<int> MainframeHackXp;
        internal HostXpSetting<bool> ClutchExtractEnabled;
        internal HostXpSetting<int> ClutchExtractXp;
        internal HostXpSetting<bool> ShipBatteryEnabled;
        internal HostXpSetting<int> ShipBatteryReplaceXp;
        internal HostXpSetting<int> ShipBatteryApparatusDockXp;
        internal HostXpSetting<int> ShipBatteryMaxPerRound;

        internal readonly Dictionary<string, HostXpSetting<int>> LguObjectiveXp = new Dictionary<string, HostXpSetting<int>>(StringComparer.Ordinal);
        internal HostXpSetting<bool> ContractXpEnabled;
        internal HostXpSetting<int> WhistleblowerDiscoveryXp;
        internal HostXpSetting<int> WhistleblowerKillXp;
        internal HostXpSetting<int> BlacksiteDrillPlacedXp;
        internal HostXpSetting<int> SurveyDronePlacedXp;
        internal HostXpSetting<int> BlackoutBreakerRestoredXp;
        internal HostXpSetting<int> BlackoutBreakerZoneRestoredXp;
        internal HostXpSetting<int> ShadowRaidDrillCompletedXp;
        internal HostXpSetting<int> PestControlCompletedXp;
        internal HostXpSetting<int> WasteDisposalCompletedXp;
        internal HostXpSetting<int> ContainmentWaveSurvivedXp;
        internal HostXpSetting<int> ShadowRaidHardDriveXp;
        internal HostXpSetting<int> WasteDisposalRepairedXp;
        internal HostXpSetting<int> WasteDisposalRepairMaxPerRound;
        internal HostXpSetting<int> PestControlCaptureXp;
        internal HostXpSetting<int> PestControlCaptureMaxPerRound;
        internal HostXpSetting<int> SideObjectiveStepXp;
        internal HostXpSetting<int> SideObjectiveCompletedXp;
        internal HostXpSetting<int> SideObjectiveRewardClaimedXp;
        internal HostXpSetting<float> ContractCompletionRankWidthFraction;
        internal HostXpSetting<float> ContractHeadlineRankWidthFraction;
        internal HostXpSetting<float> ContractStepRankWidthFraction;
        internal HostXpSetting<float> ContractCompletedDefaultMultiplier;
        internal HostXpSetting<int> ContractFailedXp;
        internal HostXpSetting<float> PayloadPilotXpPerSecond;
        internal HostXpSetting<int> PayloadPilotMaxXp;
        internal HostXpSetting<float> RiskMultiplierD;
        internal HostXpSetting<float> RiskMultiplierC;
        internal HostXpSetting<float> RiskMultiplierB;
        internal HostXpSetting<float> RiskMultiplierA;
        internal HostXpSetting<float> RiskMultiplierS;
        internal PerUpgradeConfig UpgradePrices;

        internal ProgressionSettings(Y4NGZConfigScope progression, Y4NGZConfigScope xpSources)
        {
            Enabled = Y4NGZConfigFiles.BindMigrated(
                progression, "General", "Progression Enabled", true,
                "Enable Y4NGZ ranks, XP, tokens from promotions, and perk purchases.");
            PurchasesCostTokens = Y4NGZConfigFiles.BindMigrated(
                progression, "General", "Purchases Cost Tokens", true,
                "When disabled, perks, LGU upgrades, suits, cosmetics, and emotes are free for this local player without changing their configured prices. External purchase APIs are unaffected.");
            DebugLogging = Y4NGZConfigFiles.BindMigrated(
                progression, "General", "Debug Logging", false,
                "Log detailed XP accounting and config migration information.");
            LguMode = Y4NGZConfigFiles.BindMigrated(
                Y4NGZConfigFiles.Lgu, "General", "LGU Upgrade Mode", LguUpgradeMode.NativePreferred,
                "Which catalog supplies the effects native perks and Late Game Upgrades both "
                + "offer. NativePreferred: every native perk, plus imported upgrades except Deeper "
                + "Pockets (the native side is Tool Belt) and Locksmith (Field Mechanic unlocks doors). "
                + "LguPreferred: every imported upgrade; Tool Belt keeps only its unique portion, "
                + "Expanded Hotbar, and every other native perk stays full, so Field Mechanic and "
                + "Locksmith both unlock doors. LguOnly: imported upgrades only, in the flat UPGRADES catalog "
                + "with PERKS hidden for ClassTrees and SeparateCatalog, or on PERKS for SingleTree; "
                + "every native perk is switched off. Walkie GPS is hidden in the first two modes "
                + "while Supervisor is enabled. Without Late Game Upgrades every mode offers every "
                + "native perk. Levels you own in a hidden row stay in your save and return when you "
                + "switch back; nothing is converted or refunded. Takes effect on restart. Local "
                + "setting only.");
            // One switch for the whole integration. Off, the plugin treats Late Game Upgrades as
            // absent everywhere the menu, the catalog and the bridge look.
            IntegrateLgu = Y4NGZConfigFiles.BindMigrated(
                Y4NGZConfigFiles.Lgu, "General", "Integrate LGU Into Player Menu", true,
                "Sell Late Game Upgrades' personal upgrades for tokens in this mod's player menu. "
                + "When off, Late Game Upgrades keeps all of its upgrades in its own terminal "
                + "store for credits, and the player menu shows every native perk as if Late "
                + "Game Upgrades were not installed: LGU Upgrade Mode does nothing, LGU Upgrade "
                + "Layout still sets the PERKS page (one flat page or the class trees) but no longer "
                + "affects imported rows, and there is no UPGRADES entry. Levels you own in imported rows stay in "
                + "your save and return when you switch it back on. Takes effect on restart. Local "
                + "setting only.");

            LguPerkUnlockEveryNRanks = Y4NGZConfigFiles.BindMigrated(
                Y4NGZConfigFiles.Lgu, "General", "Perk Unlock Every N LGU Ranks", 0,
                "For every N owned ranks in registered Late Game Upgrades rows of a class, "
                + "permanently grant one rank in an eligible native perk of that class, lowest "
                + "tier then catalog order. Zero or less disables grants. Existing grants are "
                + "never revoked or repeated when the setting changes. Local setting only.");

            BindRanks(progression);
            TokensRanks1To5 = BindTokenBand(progression, "Ranks 1-5", 5);
            TokensRanks6To10 = BindTokenBand(progression, "Ranks 6-10", 8);
            TokensRanks11To19 = BindTokenBand(progression, "Ranks 11-19", 12);
            TokensRanks20To30 = BindTokenBand(progression, "Ranks 20-30", 15);

            // Temporary: removed once the perk status placement is picked in game.
            PerkStatusOffsetX = Y4NGZConfigFiles.BindMigrated(
                progression, "HUD", "Perk Status Offset X", 0f,
                Range("Temporary; removed when the sprite placement is fixed (S7b-2). Moves the Lone Wolf and Buddy System status icons horizontally (right is positive), in pixels at 1080p. Local setting only.", -400f, 400f));
            // Temporary: removed once the perk status placement is picked in game.
            PerkStatusOffsetY = Y4NGZConfigFiles.BindMigrated(
                progression, "HUD", "Perk Status Offset Y", 0f,
                Range("Temporary; removed when the sprite placement is fixed (S7b-2). Moves the Lone Wolf and Buddy System status icons vertically (up is positive), in pixels at 1080p. Local setting only.", -400f, 400f));
            PlayerNameTags = Y4NGZConfigFiles.BindMigrated(
                progression, "HUD", "Player Name Tags", PlayerNameTagRules.Default,
                "How crewmate name tags appear. OrbitRankAndHover shows each crewmate's name and rank above their head while the ship is in orbit and the vanilla look-at name tag on moons; VanillaHoverOnly shows only the vanilla look-at name tag; Off hides all player name tags everywhere. Local setting only.");
            Y4NGZConfigFiles.MigrateLegacyOrbitNameTags(PlayerNameTags);

            BaseSprintStaminaMultiplier = BindXp(
                progression,
                string.Empty,
                "Base Sprint Stamina Multiplier",
                BaseSprintStaminaRules.DefaultMultiplier,
                "Multiplier applied to the player's base 11 s sprint stamina duration before additive upgrades such as Bigger Lungs.",
                BaseSprintStaminaRules.MinMultiplier,
                BaseSprintStaminaRules.MaxMultiplier);

            LguCatalogPreset = Y4NGZConfigFiles.BindMigrated(
                progression,
                string.Empty,
                LguCatalogPresetRules.ConfigKey,
                LguCatalogPresetRules.Default,
                "Which Late Game Upgrades personal rows appear in the Player Menu. Curated offers 14 high-impact, non-overlapping personal upgrades across the four classes; Full offers every non-overlapping personal upgrade from Late Game Upgrades. Levels you own in hidden rows stay in your save without refund and return when switched to Full. Local setting only.");
            LguCatalogPreset.SettingChanged += (_, _) =>
            {
                if (Plugin.Instance != null)
                    Y4NGZUpgradeCatalog.RegisterDefaults();
            };

            ScrapPickupEnabled = BindEnabled(xpSources, "Scrap Discovery", "Scrap discovery XP");
            ScrapPickupXpPerValue = BindXp(
                xpSources, "Scrap Discovery", "XP Per Scrap Value", 0.05f,
                "XP awarded per item value the first time you pick up a scrap item in a round. Scrap already in the ship when the round started pays nothing.", 0f, 10f);

            ScrapDeliveredEnabled = BindEnabled(xpSources, "Scrap Delivery", "Delivered scrap XP");
            ScrapDeliveredXpPerValue = BindXp(
                xpSources, "Scrap Delivery", "XP Per Delivered Value", 0.25f,
                "XP awarded per delivered scrap value to the last player who carried it aboard.", 0f, 10f);

            MonsterKillEnabled = BindEnabled(xpSources, "Monster Kills", "Monster kill XP");
            MonsterKillXpPerPower = BindXp(
                xpSources, "Monster Kills", "XP Per Power Level", 12,
                "XP per EnemyType power level for an attributed kill.", 0, 1000);
            MonsterKillMinXp = BindXp(
                xpSources, "Monster Kills", "Minimum XP", 8,
                "Minimum XP paid for an attributed monster kill.", 0, 10000);
            MonsterKillMaxXp = BindXp(
                xpSources, "Monster Kills", "Maximum XP", 80,
                "Maximum XP paid for an attributed monster kill.", 0, 10000);
            KillAttributionWindowSeconds = BindXp(
                xpSources, "Monster Kills", "Attribution Window Seconds", 30f,
                "Seconds after your last hit that an enemy death remains attributable to you.", 1f, 300f);

            SurvivalTimeEnabled = BindEnabled(xpSources, "Survival", "Time-survived XP", "Time XP Enabled");
            SurvivalXpPerMinute = BindXp(
                xpSources, "Survival", "XP Per Minute", 4,
                "XP paid per minute you are alive, from the round's start until you die or the round ends, up to Maximum Paid Minutes. Nothing on a level without enemies or scrap (the Company building).", 0, 1000);
            SurvivalMaxMinutesPerRound = BindXp(
                xpSources, "Survival", "Maximum Paid Minutes", 15,
                "Maximum survival minutes that can pay XP in one round.", 1, 240);
            SurvivalExtractBonusEnabled = BindEnabled(
                xpSources, "Survival", "Alive-at-extraction bonus XP", "Extraction Bonus Enabled");
            SurvivalExtractBonus = BindXp(
                xpSources, "Survival", "Extraction Bonus XP", 15,
                "Bonus XP paid when you are alive as the ship leaves. Nothing on a level without enemies or scrap (the Company building).", 0, 10000);

            BodyRetrievalEnabled = BindEnabled(xpSources, "Body Retrieval", "Body retrieval XP");
            BodyRetrievalXp = BindXp(
                xpSources, "Body Retrieval", "XP Per Body", 30,
                "Base XP paid for each eligible teammate body you carried aboard, before moon risk.", 0, 500);

            MainframeHackEnabled = BindEnabled(xpSources, "Mainframe Hacking", "Mainframe hacking XP");
            MainframeHackXp = BindXp(
                xpSources, "Mainframe Hacking", "XP Per Mainframe", 25,
                "XP paid once per distinct LethalCCTV mainframe you successfully hack.", 0, 500);

            ClutchExtractEnabled = BindEnabled(xpSources, "Clutch Extraction", "Clutch extraction XP");
            ClutchExtractXp = BindXp(
                xpSources, "Clutch Extraction", "Bonus XP", 30,
                "XP paid for extracting as the sole survivor of a multi-player facility entry.", 0, 500);

            // Ship Systems only. Flat like the mainframe and clutch awards: the restore is ship
            // work, not a moon objective, so the moon risk multiplier does not apply.
            ShipBatteryEnabled = BindEnabled(xpSources, "Ship Battery", "Ship battery restore XP");
            ShipBatteryReplaceXp = BindXp(
                xpSources, "Ship Battery", "XP Per Replace", 20,
                "XP paid for restoring ship power by docking a spare battery at the external socket. Never paid to the player whose hit broke the battery.", 0, 500);
            ShipBatteryApparatusDockXp = BindXp(
                xpSources, "Ship Battery", "XP Per Apparatus Dock", 25,
                "XP paid for restoring ship power by docking an apparatus at the external socket. Never paid to the player whose hit broke the battery.", 0, 500);
            ShipBatteryMaxPerRound = BindXp(
                xpSources, "Ship Battery", "Maximum Paid Per Round", 2,
                "Maximum battery restores that pay one player in a round.", 0, 20);

            ContractXpEnabled = BindEnabled(xpSources, "Contract Work", "All Y4NGZCompany contract XP");
            BindContractSources(xpSources);
            BindRiskMultipliers(xpSources);

            // Every XP source is bound, so a value that still holds a default the code has replaced
            // can be judged and replaced once.
            Y4NGZConfigFiles.MigrateXpSourceDefaults();

            RankCatalog.Configure(this);
            UpgradePrices = new PerUpgradeConfig();
        }

        internal string[] GetRankNames()
        {
            var names = new string[RankNames.Length];
            for (int i = 0; i < names.Length; i++)
            {
                string configured = RankNames[i]?.Value?.Trim();
                names[i] = string.IsNullOrWhiteSpace(configured)
                    ? RankCatalog.GetDefaultRankName(i)
                    : configured;
            }
            return names;
        }

        internal int[] GetRankWidths()
        {
            var widths = new int[XpRequiredForNextRank.Length];
            for (int i = 0; i < widths.Length; i++)
                widths[i] = Math.Max(1, XpRequiredForNextRank[i]?.Value ?? RankCatalog.GetDefaultRankWidth(i));
            return widths;
        }

        internal bool IsContractSourceEnabled(string eventKind)
        {
            if (ContractXpEnabled?.Value != true)
                return false;
            if (string.IsNullOrWhiteSpace(eventKind))
                return true;
            return !_contractSourceEnabled.TryGetValue(eventKind, out HostXpSetting<bool> entry)
                   || entry.Value;
        }

        internal float GetContractCompletedMultiplier(string contractType)
        {
            if (!string.IsNullOrWhiteSpace(contractType)
                && _contractCompletedMultipliers.TryGetValue(contractType.Trim(), out HostXpSetting<float> entry))
            {
                return entry.Value;
            }
            return ContractCompletedDefaultMultiplier.Value;
        }

        private void BindRanks(Y4NGZConfigScope progression)
        {
            int rankCount = RankCatalog.DefaultRankCount;
            RankNames = new ConfigEntry<string>[rankCount];
            XpRequiredForNextRank = new ConfigEntry<int>[rankCount - 1];

            for (int index = 0; index < rankCount; index++)
            {
                int number = index + 1;
                string rankKey = $"Rank {number:00}";
                RankNames[index] = Y4NGZConfigFiles.BindMigrated(
                    progression,
                    "Rank Names",
                    rankKey,
                    RankCatalog.GetDefaultRankName(index),
                    $"Display name for progression rank {number}.");

                if (index >= rankCount - 1)
                    continue;

                string widthKey = $"Rank {number:00} to Rank {number + 1:00}";
                XpRequiredForNextRank[index] = Y4NGZConfigFiles.BindMigrated(
                    progression,
                    "XP Required Per Promotion",
                    widthKey,
                    RankCatalog.GetDefaultRankWidth(index),
                    new ConfigDescription(
                        $"XP required to advance from rank {number} to rank {number + 1}.",
                        new AcceptableValueRange<int>(1, 1000000)));
            }
        }

        private void BindContractSources(Y4NGZConfigScope config)
        {
            foreach (LguContractXpCatalog.Award award in LguContractXpCatalog.Awards)
                LguObjectiveXp[award.Kind] = BindContractAward(config, award.Section, award.Kind,
                    award.BaseXp, "XP");
            WhistleblowerDiscoveryXp = BindContractAward(
                config, "Whistleblower Sightings", "WhistleblowerSighted", 10, "XP Per Sighting");
            WhistleblowerKillXp = BindContractAward(
                config, "Whistleblower Neutralized", "WhistleblowerNeutralized",
                ContractActCatalog.FlatDefaultXp("WhistleblowerNeutralized"), "XP");
            BlacksiteDrillPlacedXp = BindContractAward(
                config, "Shadow Raid Drill Mounted", "ShadowRaidDrillAttached", 25, "XP Per Drill");
            ShadowRaidDrillCompletedXp = BindContractAward(
                config, "Shadow Raid Container Opened", "ShadowRaidDrillCompleted",
                ContractActCatalog.FlatDefaultXp("ShadowRaidDrillCompleted"), "XP Per Container");
            ShadowRaidHardDriveXp = BindContractAward(
                config, "Shadow Raid Hard Drive", "ShadowRaidHardDriveRecovered", 15, "XP");
            SurveyDronePlacedXp = BindContractAward(
                config, "Survey Drone Placed", "SurveyDronePlaced",
                ContractActCatalog.FlatDefaultXp("SurveyDronePlaced"), "XP Per Drone");
            BlackoutBreakerRestoredXp = BindContractAward(
                config, "Blackout Power Restored", "BlackoutAuditRestored",
                ContractActCatalog.FlatDefaultXp("BlackoutAuditRestored"), "XP");
            // Per restored breaker zone, on top of the full-restore award above, so a partial
            // restore on a failed round still pays the one who did it.
            BlackoutBreakerZoneRestoredXp = BindContractAward(
                config, "Blackout Breaker Restored", "BlackoutBreakerRestored", 15, "XP Per Breaker");
            ContainmentWaveSurvivedXp = BindContractAward(
                config, "Containment Wave Survived", "ContainmentBreachWaveSurvived",
                ContractActCatalog.FlatDefaultXp("ContainmentBreachWaveSurvived"), "XP Per Wave");
            PestControlCompletedXp = BindContractAward(
                config, "Pest Control Completed", "PestControlCompleted",
                ContractActCatalog.FlatDefaultXp("PestControlCompleted"), "XP");
            PestControlCaptureXp = BindContractAward(
                config, "Extra Pest Captures", "PestControlCapture", 10, "XP Per Capture");
            PestControlCaptureMaxPerRound = BindXp(
                config, "Extra Pest Captures", "Maximum Paid Captures Per Round", 3,
                "Maximum repeat captures that pay one player in a round.", 0, 50);
            WasteDisposalCompletedXp = BindContractAward(
                config, "Waste Disposal Completed", "WasteDisposalCompleted",
                ContractActCatalog.FlatDefaultXp("WasteDisposalCompleted"), "XP");
            WasteDisposalRepairedXp = BindContractAward(
                config, "Waste Disposal Repairs", "WasteDisposalRepaired", 8, "XP Per Repair");
            WasteDisposalRepairMaxPerRound = BindXp(
                config, "Waste Disposal Repairs", "Maximum Paid Repairs Per Round", 5,
                "Maximum incinerator repairs that pay one player in a round.", 0, 100);

            // Contracted's side objectives.
            SideObjectiveStepXp = BindContractAward(
                config, "Side Objective Step", SideObjectiveXpPolicy.SideObjectiveStepCompleted,
                SideObjectiveXpPolicy.DefaultStepXp, "XP Per Step",
                description: "Base XP for each side-objective step a player is credited with (every player when no one is credited), before the moon-risk multiplier.");
            SideObjectiveCompletedXp = BindContractAward(
                config, "Side Objective Completed", SideObjectiveXpPolicy.SideObjectiveCompleted,
                SideObjectiveXpPolicy.DefaultCompletedXp, "XP",
                description: "Base XP paid to every player when the crew completes a side objective, before the moon-risk multiplier.");
            SideObjectiveRewardClaimedXp = BindContractAward(
                config, "Side Objective Reward Claimed", SideObjectiveXpPolicy.SideObjectiveRewardClaimed,
                SideObjectiveXpPolicy.DefaultRewardClaimedXp, "XP",
                description: "Base XP for claiming a side objective's reward (every player when no one is credited), before the moon-risk multiplier.");

            PayloadPilotXpPerSecond = BindContractAwardFloat(
                config, "Payload Piloting", "PayloadPilotSeconds", 0.1f, "XP Per Second");
            PayloadPilotMaxXp = BindXp(
                config, "Payload Piloting", "Maximum XP Per Round", 20,
                "Minimum ceiling on base Payload pilot XP for one player before moon risk. The actual ceiling is the larger of this and the actor's rank-band headline share.", 0, 500);

            // Acts are priced against the actor's own rank band, with the flat XP above as the
            // floor, so the player who did the work out-earns a crew mate who only collects the
            // completion share.
            ContractHeadlineRankWidthFraction = BindXp(
                config, "Contract Act Scaling", "Headline Rank Width Fraction", 0.10f,
                "Fraction of the acting player's current rank width paid for a contract's headline act, when that beats the act's flat XP; 0.10 means 10%. Also the ceiling on Payload pilot XP.", 0f, 1f);
            ContractStepRankWidthFraction = BindXp(
                config, "Contract Act Scaling", "Repeated Step Rank Width Fraction", 0.04f,
                "Fraction of the acting player's current rank width paid for ONE step of a repeated objective (survey beacons, containment waves), when that beats the step's flat XP; 0.04 means 4%.", 0f, 1f);

            _contractSourceEnabled["ContractCompleted"] = BindEnabled(
                config, "Contract Completion", "Generic contract completion XP");
            ContractCompletionRankWidthFraction = BindXp(
                config, "Contract Completion", "Rank Width Fraction", 0.10f,
                "Fraction of the completing player's current rank width paid before multipliers; 0.10 means 10%. Paid only to players who entered the facility or earned contract act XP this round.", 0f, 1f);
            ContractCompletedDefaultMultiplier = BindXp(
                config, "Contract Completion", "Unknown Contract Multiplier", 1f,
                "Completion multiplier for contract types without an explicit entry.", 0f, 10f);
            BindContractCompleted(config, "Whistleblower", 1f);
            // The restore is the completion, and it is already paid per breaker and on the full
            // restore; a completion multiplier on top would pay the same act twice.
            BindContractCompleted(config, "BlackoutAudit", 0f);
            BindContractCompleted(config, "ShadowRaid", 1f);
            BindContractCompleted(config, "Survey", 1f);
            BindContractCompleted(config, "ContainmentBreach", 0f);
            BindContractCompleted(config, "Payload", 0f);
            BindContractCompleted(config, "PestControl", 0f);
            BindContractCompleted(config, "WasteDisposal", 0f);
            // LGU final steps pay explicitly, just like native Pest Control.
            BindContractCompleted(config, "LguDataRetrieval", 0f);
            BindContractCompleted(config, "LguExtermination", 0f);
            BindContractCompleted(config, "LguExtraction", 0f);
            BindContractCompleted(config, "LguExorcism", 0f);
            BindContractCompleted(config, "LguDefusal", 0f);

            _contractSourceEnabled["ContractFailed"] = BindEnabled(
                config, "Failed Contracts", "Failed-contract XP");
            ContractFailedXp = BindXp(
                config, "Failed Contracts", "XP", 0,
                "XP paid for a failed contract. Zero by default.", 0, 500);
        }

        private const string ContractAwardDescription = "Base XP before the moon-risk multiplier.";

        /// <summary>Binds one contract award's Enabled switch and amount.</summary>
        private HostXpSetting<int> BindContractAward(
            Y4NGZConfigScope config,
            string section,
            string eventKind,
            int defaultValue,
            string valueKey,
            string description = ContractAwardDescription)
        {
            _contractSourceEnabled[eventKind] = BindEnabled(config, section, section + " XP");
            return BindXp(config, section, valueKey, defaultValue, description, 0, 10000);
        }

        private HostXpSetting<float> BindContractAwardFloat(
            Y4NGZConfigScope config,
            string section,
            string eventKind,
            float defaultValue,
            string valueKey)
        {
            _contractSourceEnabled[eventKind] = BindEnabled(config, section, section + " XP");
            return BindXp(config, section, valueKey, defaultValue, ContractAwardDescription, 0f, 100f);
        }

        private void BindContractCompleted(Y4NGZConfigScope config, string contractType, float defaultValue)
        {
            _contractCompletedMultipliers[contractType] = BindXp(
                config,
                "Contract Completion Multipliers",
                contractType,
                defaultValue,
                $"Multiplier for {contractType} contract completion XP.",
                0f,
                10f);
        }

        private void BindRiskMultipliers(Y4NGZConfigScope config)
        {
            RiskMultiplierD = BindRisk(config, "Risk D", 0.5f);
            RiskMultiplierC = BindRisk(config, "Risk C", 1f);
            RiskMultiplierB = BindRisk(config, "Risk B", 1.25f);
            RiskMultiplierA = BindRisk(config, "Risk A", 1.5f);
            RiskMultiplierS = BindRisk(config, "Risk S", 2f);
        }

        private HostXpSetting<float> BindRisk(
            Y4NGZConfigScope config,
            string key,
            float defaultValue)
        {
            return BindXp(
                config,
                "Contract and Body Risk Multipliers",
                key,
                defaultValue,
                "Multiplier applied to contract and body-retrieval XP at this moon risk.",
                0f,
                10f);
        }

        private static ConfigEntry<int> BindTokenBand(
            Y4NGZConfigScope progression,
            string key,
            int defaultValue)
        {
            return Y4NGZConfigFiles.BindMigrated(
                progression,
                "Promotion Token Rewards",
                key,
                defaultValue,
                Range("Tokens granted for each promotion in this rank band.", 0, 100));
        }

        private HostXpSetting<bool> BindEnabled(
            Y4NGZConfigScope config,
            string section,
            string sourceName,
            string key = "Enabled")
        {
            return BindXp(
                config,
                section,
                key,
                true,
                $"Enable {sourceName}.");
        }

        /// <summary>
        /// Binds one [XP Sources] key like any other key, with the lobby note added to its help text,
        /// and registers it in <see cref="HostXp"/>: the setting reads the entry, or the host's value
        /// in a lobby, and a change of the entry raises <see cref="HostXpTable.OwnRevision"/>.
        /// </summary>
        private HostXpSetting<bool> BindXp(
            Y4NGZConfigScope config, string section, string key, bool defaultValue, string description)
        {
            ConfigEntry<bool> entry = Y4NGZConfigFiles.BindMigrated(
                config, section, key, defaultValue, description + PerUpgradeConfig.LobbyNote);
            return Watch(entry, HostXp.Add(entry.Definition.Section, entry.Definition.Key, () => entry.Value));
        }

        /// <summary>As the bool overload; the host's value is clamped to the bound range.</summary>
        private HostXpSetting<int> BindXp(
            Y4NGZConfigScope config, string section, string key, int defaultValue, string description, int min, int max)
        {
            ConfigEntry<int> entry = Y4NGZConfigFiles.BindMigrated(
                config, section, key, defaultValue, Range(description + PerUpgradeConfig.LobbyNote, min, max));
            var range = (AcceptableValueRange<int>)entry.Description.AcceptableValues;
            return Watch(entry, HostXp.Add(
                entry.Definition.Section, entry.Definition.Key, () => entry.Value, range.MinValue, range.MaxValue));
        }

        /// <summary>As the bool overload; the host's value is clamped to the bound range.</summary>
        private HostXpSetting<float> BindXp(
            Y4NGZConfigScope config, string section, string key, float defaultValue, string description, float min, float max)
        {
            ConfigEntry<float> entry = Y4NGZConfigFiles.BindMigrated(
                config, section, key, defaultValue, Range(description + PerUpgradeConfig.LobbyNote, min, max));
            var range = (AcceptableValueRange<float>)entry.Description.AcceptableValues;
            return Watch(entry, HostXp.Add(
                entry.Definition.Section, entry.Definition.Key, () => entry.Value, range.MinValue, range.MaxValue));
        }

        private TSetting Watch<T, TSetting>(ConfigEntry<T> entry, TSetting setting)
        {
            entry.SettingChanged += OnOwnXpValueChanged;
            return setting;
        }

        private void OnOwnXpValueChanged(object sender, EventArgs e)
        {
            HostXp.OwnValueChanged();
            if (Plugin.LguIntegrationActive
                && LguUpgradeBridge.IsInstalled
                && sender is ConfigEntryBase changed
                && string.Equals(changed.Definition.Key, "Base Sprint Stamina Multiplier", StringComparison.Ordinal))
            {
                Y4NGZUpgradeCatalog.RegisterDefaults();
            }
        }

        private static ConfigDescription Range(string description, int min, int max)
        {
            return new ConfigDescription(description, new AcceptableValueRange<int>(min, max));
        }

        private static ConfigDescription Range(string description, float min, float max)
        {
            return new ConfigDescription(description, new AcceptableValueRange<float>(min, max));
        }
    }
}
