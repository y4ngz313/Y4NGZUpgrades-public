using System;
using BepInEx.Configuration;
using BepInEx.Logging;
using GameNetcodeStuff;
using UnityEngine;
using UnityEngine.InputSystem;
using Y4NGZUpgrades.UITheme;
using Y4NGZUpgrades.Config;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Gui
{
    internal sealed class Plugin : MonoBehaviour
    {
        public static ManualLogSource CustomLogger;
        internal static Y4NGZConfigScope ConfigScope;
        internal static IngameKeybinds Keybinds;
        internal static Plugin Instance { get; private set; }

        public static ConfigEntry<bool> onlyInOrbit;
        public static ConfigEntry<bool> onlyOnShip;
        public static ConfigEntry<bool> extendedLog;
        public static ConfigEntry<int> SuitPrice;
        public static ConfigEntry<int> CosmeticPrice;
        public static ConfigEntry<float> MenuSoundVolume;
        public static ConfigEntry<float> MenuScale;
        public static ConfigEntry<bool> ReduceMenuMotion;
        public static ConfigEntry<LguUpgradeLayout> LguUpgradeLayout;

        private int _lastPressFrame = -1;

        internal static void Initialize(Y4NGZConfigScope config, ManualLogSource logger, MonoBehaviour host)
        {
            if (host == null)
                return;

            CustomLogger = logger;
            TerminalFontLookup.Info = message => CustomLogger?.LogInfo("[Y4NGZMenu] " + message);
            TerminalFontLookup.Warn = message => CustomLogger?.LogWarning("[Y4NGZMenu] " + message);
            TerminalFontLookup.MissingFontFallback = "text falls back to the previous font lookup.";
            ConfigScope = config;

            Plugin component = host.GetComponent<Plugin>();
            if (component == null)
                component = host.gameObject.AddComponent<Plugin>();

            Instance = component;
            component.Configure(host);
        }

        internal static void Shutdown()
        {
            PlayerMenuPrewarm.Cancel();
            // Before anything else: a claim held at quit must not outlive the plugin.
            Y4NGZUpgrades.UITheme.OptionalStationHudHold.Shutdown();
            Y4NGZUpgrades.UITheme.OptionalPlayerMenuSizing.Instance.Reset();
            PlayerMenuHint.Shutdown();
            Y4NGZUpgrades.Patches.ExtraSlotManager.UnbindHotbarActions(Keybinds);

            Keybinds = null;
            Instance = null;
        }

        private void Configure(MonoBehaviour host)
        {
            ConfigSetup();

            if (Keybinds == null)
            {
                Keybinds = new IngameKeybinds();
                Y4NGZUpgrades.Patches.ExtraSlotManager.BindHotbarActions(Keybinds);
            }

            // Load the menu sound set well before the first P press so the first sounds are ready.
            MenuAudio.Preload();

            PlayerMenuHint.Initialize(host);

            CustomLogger?.LogInfo("Y4NGZ player menu host initialized.");
        }

        public static void ExtendedLogging(string msg, LogLevel level = LogLevel.Info)
        {
            if (extendedLog != null && extendedLog.Value)
                CustomLogger?.Log(level, msg);
        }


        public void ConfigSetup()
        {
            onlyInOrbit = Y4NGZConfigFiles.BindMigrated(
                ConfigScope,
                "Availability",
                "Only In Orbit",
                false,
                "Allow the player menu only while the ship is in orbit.");
            onlyOnShip = Y4NGZConfigFiles.BindMigrated(
                ConfigScope,
                "Availability",
                "Only On Ship",
                true,
                "Allow the player menu only while the local player is aboard the ship.");
            extendedLog = Y4NGZConfigFiles.BindMigrated(
                ConfigScope,
                "Troubleshooting",
                "Extended Logging",
                false,
                "Write extra player-menu diagnostics to the BepInEx log.");

            SuitPrice = Y4NGZConfigFiles.BindMigrated(
                ConfigScope,
                "Appearance Prices",
                "Suit Cost",
                5,
                new ConfigDescription(
                    "Token cost to unlock one suit.",
                    new AcceptableValueRange<int>(0, 999)));
            CosmeticPrice = Y4NGZConfigFiles.BindMigrated(
                ConfigScope,
                "Appearance Prices",
                "Cosmetic Cost",
                3,
                new ConfigDescription(
                    "Token cost to unlock one MoreCompany cosmetic.",
                    new AcceptableValueRange<int>(0, 999)));

            MenuSoundVolume = Y4NGZConfigFiles.BindMigrated(
                ConfigScope,
                "Appearance",
                "Sound Volume",
                1f,
                new ConfigDescription(
                    "Volume multiplier for every player-menu sound and the tokens-granted sound.",
                    new AcceptableValueRange<float>(0f, 1f)));
            MenuScale = Y4NGZConfigFiles.BindMigrated(
                ConfigScope,
                "Appearance",
                "Menu Scale",
                1f,
                new ConfigDescription(
                    "Size multiplier on top of the Player Menu Size (Normal or Large), limited to the available screen area.",
                    new AcceptableValueRange<float>(0.75f, 1.5f)));

            ReduceMenuMotion = Y4NGZConfigFiles.BindMigrated(
                ConfigScope, "Appearance", "Reduce Motion", false,
                new ConfigDescription("Keep menu movement still and replace tier unlock travel with a brief crossfade; skip purchase highlights."));

            // Lives in [LGU] with the imported rows; a value still under its earlier [Player Menu]
            // key carries over before the one-time class-integrated default migration.
            LguUpgradeLayout = Y4NGZConfigFiles.BindMigrated(
                Y4NGZConfigFiles.Lgu.MovedFrom(ConfigScope),
                "Appearance", "LGU Upgrade Layout", LguCatalogLayout.DefaultLayout,
                new ConfigDescription(
                    "SeparateCatalog keeps native class trees and a separate UPGRADES page. "
                    + "ClassTrees (default) adds imported upgrades to the class trees. SingleTree offers a fixed "
                    + "combined roster on one PERKS page, with four tiers, fixed requirements and prices; "
                    + "per-upgrade Tree, Requires and price keys do not apply there. Standalone players "
                    + "may select SingleTree too. Enabled switches and providers still control availability. "
                    + "LguOnly forces UPGRADES for ClassTrees and SeparateCatalog; SingleTree keeps its "
                    + "offered LGU rows on PERKS. Changes apply immediately. In a lobby the host's layout and tree rules apply."));
            Y4NGZConfigFiles.MigrateLguClassTreesDefault(LguUpgradeLayout);
            LguUpgradeLayout.SettingChanged += (_, _) =>
            {
                if (global::Y4NGZUpgrades.Plugin.Instance != null)
                    Y4NGZUpgradeCatalog.RegisterDefaults();
            };

            if (SuitPrice.Value == 50)
                SuitPrice.Value = 5;
            if (CosmeticPrice.Value == 25)
                CosmeticPrice.Value = 3;
        }

        public void tryShowMenu()
        {
            if (!CanOpenPurchaseMenu(out string reason))
            {
                ExtendedLogging($"[PMenu] P press ignored: {reason}");
                return;
            }

            long started = PlayerMenuTiming.Start();
            try
            {
                MenuAudio.Preload();
                if (PurchaseMenu.TryOpen(out bool prewarmed, out double attachMilliseconds))
                    PlayerMenuTiming.FirstOpen(started, prewarmed, attachMilliseconds);
            }
            catch (Exception e)
            {
                CustomLogger?.LogError($"[PMenu] Failed to open purchase menu: {e}");
            }
        }

        internal static bool CanOpenPurchaseMenu(out string reason)
        {
            reason = string.Empty;

            if (MenuController.IsOpen)
            {
                reason = "menu already open";
                return false;
            }

            StartOfRound round = StartOfRound.Instance;
            if (round == null)
            {
                reason = "StartOfRound unavailable";
                return false;
            }

            PlayerControllerB player = round.localPlayerController;
            if (player == null)
            {
                reason = "local player unavailable";
                return false;
            }

            if (player.quickMenuManager != null && player.quickMenuManager.isMenuOpen)
            {
                reason = "quick menu open";
                return false;
            }

            if (onlyInOrbit != null && onlyInOrbit.Value && !round.inShipPhase)
            {
                reason = "only-in-orbit enabled while not in orbit";
                return false;
            }

            if (onlyOnShip != null && onlyOnShip.Value && !IsPlayerShipSide(round, player))
            {
                reason = "only-on-ship enabled while not ship-side";
                return false;
            }

            if (player.inTerminalMenu)
            {
                reason = "terminal open";
                return false;
            }

            if (player.isTypingChat)
            {
                reason = "chat typing";
                return false;
            }

            return true;
        }

        private static bool IsPlayerShipSide(StartOfRound round, PlayerControllerB player)
        {
            if (round == null || player == null)
                return false;
            if (round.inShipPhase || player.isInHangarShipRoom || player.isInElevator)
                return true;

            try
            {
                Collider shipBounds = round.shipBounds;
                return shipBounds != null && shipBounds.bounds.Contains(player.transform.position + Vector3.up * 0.25f);
            }
            catch
            {
                return false;
            }
        }

        private void Update()
        {
            if (!UpgradeInput.WasPressed(Keybinds?.PurchaseMenu))
                return;
            if (_lastPressFrame == Time.frameCount)
                return;

            _lastPressFrame = Time.frameCount;
            tryShowMenu();
        }
    }
}
