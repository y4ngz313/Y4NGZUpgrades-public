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
            // Before anything else: a claim held at quit must not outlive the plugin.
            Y4NGZUpgrades.UITheme.OptionalStationHudHold.Shutdown();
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

            // Warm the authored menu sound set well before the first P press so
            // the opening click is never the fallback clip.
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
                    "Volume multiplier for player-menu clicks, section changes, purchases, and exit sounds.",
                    new AcceptableValueRange<float>(0f, 1f)));
            MenuScale = Y4NGZConfigFiles.BindMigrated(
                ConfigScope,
                "Appearance",
                "Menu Scale",
                1f,
                new ConfigDescription(
                    "Size multiplier for the EMPLOYEE FILE menu, limited to the available screen area.",
                    new AcceptableValueRange<float>(0.75f, 1.5f)));

            ReduceMenuMotion = Y4NGZConfigFiles.BindMigrated(
                ConfigScope, "Appearance", "Reduce Motion", false,
                new ConfigDescription("Show menu state changes immediately without purchase highlights or menu fades."));

            // Lives in [LGU] with the imported rows; a value still under its earlier [Player Menu]
            // key carries over. The one-time migration below moves a profile still holding the
            // old ClassTrees default to SeparateCatalog before anything reads it.
            LguUpgradeLayout = Y4NGZConfigFiles.BindMigrated(
                Y4NGZConfigFiles.Lgu.MovedFrom(ConfigScope),
                "Appearance", "LGU Upgrade Layout", LguCatalogLayout.DefaultLayout,
                new ConfigDescription(
                    "How the player menu lays out imported Late Game Upgrades rows. Perks always sit "
                    + "in their class trees, where each tier opens once you hold enough ranks in that "
                    + "class. Default: SeparateCatalog, the imported rows on one UPGRADES page, never "
                    + "locked behind class ranks or requirements. ClassTrees puts the imported rows in "
                    + "the class trees with the perks, where each follows its Skill Tree settings like "
                    + "any perk. Takes effect on restart. When LGU Upgrade Mode is LguOnly and Late "
                    + "Game Upgrades is installed, every upgrade on sale is an imported row, so they "
                    + "always use the UPGRADES page and the PERKS page is hidden, regardless of this "
                    + "setting. In a lobby the host's choice applies to everyone."));
            Y4NGZConfigFiles.MigrateLguLayoutDefault(LguUpgradeLayout);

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

            try
            {
                MenuAudio.Preload();
                // Theme first: Refresh raises UiTheme.ThemeChanged, and an open menu answers that by
                // destroying its root and building it again, so refreshing after initMenu would build
                // the whole root twice on every open. With no root yet the menu ignores it.
                UiTheme.Refresh();
                PurchaseMenu.initMenu();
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
