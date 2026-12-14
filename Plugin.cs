using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using System;
using UnityEngine;
using UnityEngine.InputSystem;
using Y4NGZUpgrades.Config;
using Y4NGZUpgrades.Interactive.Feedback;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades
{
    [BepInPlugin(Guid, Name, Version)]
    [BepInDependency("com.y4ngz.ui", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.y4ngz.company", BepInDependency.DependencyFlags.SoftDependency)]
    // Y4NGZCore 1.0.12+ HUD surface slots, bound by reflection only (OptionalHudSurfaces); soft so Core chainloads first.
    [BepInDependency("com.y4ngz.core", BepInDependency.DependencyFlags.SoftDependency)]
    // Ship Systems owns fuel, power, layout and monitor-row integrations after Y4NGZCompany#613.
    // Keep load ordering soft so Upgrades remains independently installable.
    [BepInDependency("com.y4ngz.company.shipsystems", BepInDependency.DependencyFlags.SoftDependency)]
    // Y4NGZCompany#393 split the CCTV and blood systems out of Y4NGZCompany.dll into their own
    // plugins. They stay soft dependencies — every integration that touches them is gated on the
    // GUID — but they must be declared so BepInEx chainloads them *before* this plugin: the
    // Chameleon provider install and the Field Tablet's presence caches run in Awake and would
    // otherwise read PluginInfos before those entries exist.
    [BepInDependency("com.y4ngz.company.lethalcctv", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.y4ngz.bloodfx", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.y4ngz.betterarmory", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.rune580.LethalCompanyInputUtils", BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency("FlipMods.HotbarPlus", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.y4ngz.interactions", BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency("com.github.teamxiaolan.dawnlib", BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency("me.swipez.melonloader.morecompany", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("FlipMods.TooManyEmotes", BepInDependency.DependencyFlags.SoftDependency)]
    // Late Game Upgrades (#435). Soft, but declared so BepInEx chainloads it first: the bridge
    // reads its live per-upgrade configuration while building the catalog in Awake, which only
    // exists once MoreShipUpgrades' own Awake has run.
    [BepInDependency("com.malco.lethalcompany.moreshipupgrades", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.y4ngz.upgrades";
        public const string Name = "Y4NGZUpgrades";
        public const string Version = "1.2.6";

        internal static Plugin Instance { get; private set; }
        internal static ManualLogSource Log { get; private set; }
        internal static ProgressionSettings ProgressionConfig { get; private set; }
        internal static bool PurchasesCostTokens => ProgressionConfig?.PurchasesCostTokens?.Value != false;
        internal static float EffectiveBaseSprintStaminaMultiplier =>
            BaseSprintStaminaRules.ClampMultiplier(
                ProgressionConfig?.BaseSprintStaminaMultiplier?.Value ?? BaseSprintStaminaRules.DefaultMultiplier);

        /// <summary>
        /// Which catalog supplies the effects the native tree and Late Game Upgrades both offer
        /// (#435). NativePreferred until the config is bound, and for any value outside the enum.
        /// </summary>
        internal static LguUpgradeMode LguUpgradeMode
        {
            get
            {
                LguUpgradeMode mode = ProgressionConfig?.LguMode?.Value ?? LguUpgradeMode.NativePreferred;
                return Enum.IsDefined(typeof(LguUpgradeMode), mode) ? mode : LguUpgradeMode.NativePreferred;
            }
        }

        internal static LguCatalogPreset LguCatalogPreset =>
            LguCatalogPresetRules.Normalize(
                ProgressionConfig?.LguCatalogPreset?.Value ?? LguCatalogPresetRules.Default);

        /// <summary>
        /// Late Game Upgrades installed and integrated into the player menu (#493), fixed at
        /// startup because the switch is restart-only. The policy, the catalog and the bridge read
        /// only this, so switched off they take exactly the path an install without Late Game
        /// Upgrades takes. False until <see cref="Awake"/> has bound the config.
        /// </summary>
        internal static bool LguIntegrationActive { get; private set; }

        public static ConfigEntry<int> DroneFlameDamagePerTick;
        public static ConfigEntry<int> DroneFlameTicksPerBurst;
        public static ConfigEntry<float> DroneFlameCooldownSeconds;
        public static ConfigEntry<float> TabletPullInMeters;
        public static ConfigEntry<float> TabletPullUpMeters;
        public static ConfigEntry<float> TabletRaisedPullInMeters;
        public static ConfigEntry<float> WallMaxExtraPullMeters;
        public static ConfigEntry<float> TabletScreenOffsetX;
        public static ConfigEntry<float> TabletScreenOffsetY;
        public static ConfigEntry<float> TabletScreenWidth;
        public static ConfigEntry<float> TabletScreenHeight;
        public static ConfigEntry<bool> TabletScreenCalibration;
        public static ConfigEntry<bool> RemoteSlideTerrainConformance;
        public static ConfigEntry<bool> RemoteMantleBodyGrabIk;
        // #701 S12a: [Y4NGZ.S12] latency lines for slide, mantle and air jump; read live by Effects.EscapeArtistLatencyProbe.
        public static ConfigEntry<bool> EscapeArtistLatencyProbe;


        // The whole Weapons/Ammo config surface moved to BetterArmory.Plugin (#266), key for key.


        public static ConfigEntry<bool> BurningDebugLogging;
        // Burn panic (#608), bound in the [Fire] group; read by Effects.BurnReaction.
        internal static ConfigEntry<bool> BurnPanicEnabled;
        internal static ConfigEntry<float> BurnPanicSpeedMultiplier;
        internal static ConfigEntry<float> BurnPanicMaxSeconds;
        internal static ConfigEntry<float> BurnPanicCooldownSeconds;





        /// <summary>
        /// Set by Unity's process-level quit signal. BepInEx's manager GameObject can be destroyed
        /// during the first scene transition, so component destruction alone is not a quit signal.
        /// Static state outlives that component and lets the real quit path save and clean up later.
        /// </summary>
        private static bool _applicationQuitting;
        private static bool _shutdown;
        private static Harmony _harmony;

        /// <summary>The plugin's Harmony instance for patches applied after Awake; the shutdown
        /// <c>UnpatchSelf</c> removes them with the rest. Null once shut down.</summary>
        internal static Harmony HarmonyInstance => _harmony;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            _applicationQuitting = false;
            _shutdown = false;
            Application.quitting -= OnApplicationQuitting;
            Application.quitting += OnApplicationQuitting;
            Y4NGZConfigFiles.Initialize(Info.Metadata);
            ProgressionConfig = new ProgressionSettings(
                Y4NGZConfigFiles.Progression,
                Y4NGZConfigFiles.XpSources);
            bool lguInstalled = OptionalPluginCapabilities.IsLoaded(OptionalPluginCapabilities.LateGameUpgradesGuid);
            LguIntegrationActive = NativeUpgradeFamilies.IntegrationActive(
                lguInstalled, ProgressionConfig.IntegrateLgu.Value);
            if (lguInstalled && !LguIntegrationActive)
                Log.LogInfo("[LGU] Integrate LGU Into Player Menu is off: Late Game Upgrades keeps its own store and the player menu treats it as absent.");
            // Hosts every session-lifetime component and coroutine that must outlive scenes, player
            // objects and BepInEx_Manager itself (#211, #313).
            Y4NGZPersistentRunner.Ensure();
            MonoBehaviour sessionHost = Y4NGZPersistentRunner.Host;
            if (sessionHost == null)
            {
                Log.LogError(
                    "[Y4NGZUpgrades] Persistent session host could not be created; falling back to " +
                    "the BepInEx plugin host. Scene-lifetime services may stop if " +
                    "HideManagerGameObject is false.");
                sessionHost = this;
            }
            BindCustomUpgradeConfig();
            BindFireConfig();
            Y4NGZUpgrades.Interactive.Plugin.Initialize(Logger, sessionHost);
            Y4NGZUpgrades.Gui.Plugin.Initialize(Y4NGZConfigFiles.PlayerMenu, Logger, sessionHost);
            RefreshReservedKeyNames();
            // Before the catalog: the bridge decides which Late Game Upgrades rows exist and how
            // many ranks each one sells, and its readiness is the LateGameUpgrades provider flag.
            _harmony = new Harmony(Guid);
            LguUpgradeBridge.Initialize(_harmony);
            Y4NGZUpgradeCatalog.RegisterDefaults();
            Effects.MovementPlayerAnimationRuntimeAssets.Prewarm();

            ProgressionManager.Load();
            Y4NGZUpgrades.Patches.ForemanGesturePack.Initialize();
            // Before CompleteMigration, so the coin weights are bound into the file it saves.
            try
            {
                TokenCoins.TokenCoinRegistry.RegisterAll();
            }
            catch (Exception e)
            {
                Log.LogError($"[Y4NGZUpgrades.TokenCoins] Coin registration failed: {e.Message}; no token coins this session; check the lines above.");
            }
            Y4NGZConfigFiles.CompleteMigration();
            EffectiveConfigInventory.Write(Y4NGZConfigFiles.All);
            ProgressionOrbitNameTags.InitializeHudSettingsBridge();
            ProgressionXpBarUi.Initialize(sessionHost);
            Y4NGZUpgradeManager.Load();
            LguPerkUnlock.Initialize();
            SaveDataLifecycle.ReconcileOrphans();

            // Must run before PatchAll: RoundLifecycle's hooks can fire as soon as they exist.
            RoundLifecycle.Install(_harmony);
            ApplyPatchClasses();
            ProgressionPatches.ContractProgressionEventXp.Subscribe();
            // #608: the DoAIInterval scan waits one frame, by which time the chainloader has loaded
            // every later plugin, so modded enemies' overrides are patched too.
            sessionHost.StartCoroutine(Y4NGZUpgrades.Patches.BurnReactionPatch.ApplyAfterOneFrame(_harmony));
            Y4NGZUpgrades.Patches.ExtraSlotManager.Initialize();
            Y4NGZUpgrades.Patches.FieldOperationsTabletPatch.Initialize();
            Y4NGZUpgrades.Patches.ChameleonCompanyPatch.Initialize();
            RetireDeeperPocketsIfNativeInventoryFailed();

            // The entire weapon block - dev spawn hosts, creature blood, impact tints, VFX
            // diagnostics, ballistics toggle, bullet-hole decals, visual/FP-prop config and weapon
            // registration - moved to BetterArmory.Plugin.Awake (#266).

            Effects.EscapeArtistLatencyProbe.LogStartup();
            Log.LogMessage($"{Name} v{Version} loaded. Native progression enabled.");
        }

        /// <summary>
        /// Applies one patch class at a time (F-INFRA-1). HarmonyX's <c>PatchAll(Assembly)</c> is a
        /// bare <c>foreach</c> with no per-type try/catch and <c>PatchClassProcessor.Patch()</c>
        /// rethrows as a <c>HarmonyException</c>, so a single class that cannot apply - a transpiler
        /// whose IL shape is gone, a <c>TargetMethod()</c> that resolves to null (the 2026-07-30
        /// incident documented in ProgressionPatches) - aborts every class after it in metadata
        /// order AND the rest of <see cref="Awake"/>. That reads to the player as "nothing works".
        /// The summary line is the one-line grep target for a bug report.
        /// </summary>
        private static void ApplyPatchClasses()
        {
            int applied = 0;
            int failed = 0;
            foreach (Type type in AccessTools.GetTypesFromAssembly(typeof(ProgressionPatches).Assembly))
            {
                try
                {
                    System.Collections.Generic.List<System.Reflection.MethodInfo> patched =
                        _harmony.CreateClassProcessor(type).Patch();
                    if (patched != null && patched.Count > 0)
                        applied++;
                }
                catch (Exception exception)
                {
                    failed++;
                    Log.LogError(
                        $"[Y4NGZUpgrades] Patch class '{type.FullName}' could not be applied; its hooks "
                        + $"are inactive and every other patch is unaffected: {exception}");
                }
            }

            Log.LogMessage($"[Y4NGZUpgrades] Applied {applied} patch classes, {failed} failed.");
        }

        /// <summary>
        /// F-ENF-1. The Tool Belt catalog row (the native extra_inventory_slot; its save key and
        /// the method name still say Deeper Pockets) gates on the NativeInventory provider, but the
        /// flag that actually turns extra slots on is the v81 slot-RPC IL contract validated by
        /// ExtraSlotPatch's transpiler - which only runs during patching, i.e. after the catalog was
        /// built. If that contract failed, the row has to leave the catalog too; otherwise the
        /// player spends three tier-3 tokens on a node that can never grant a slot.
        /// <see cref="Y4NGZUpgradeCatalog.RegisterDefaults"/> is idempotent (it opens with
        /// ClearDefinitions and re-binds the same config keys, which BepInEx returns unchanged), so
        /// a second pass is safe.
        /// </summary>
        private static void RetireDeeperPocketsIfNativeInventoryFailed()
        {
            if (!OptionalPluginCapabilities.NativeInventoryAvailable
                || Y4NGZUpgrades.Patches.ExtraSlotManager.NativeSlotsEnabled)
            {
                return;
            }

            OptionalPluginCapabilities.SuppressNativeInventory(
                "the v81 slot-switch IL contract did not validate during patching");
            Y4NGZUpgradeCatalog.RegisterDefaults();
        }

        /// <summary>
        /// Component destruction is incidental when BepInEx runs with its raw
        /// HideManagerGameObject=false default. Preserve the session in that case; the static
        /// Application.quitting subscription remains alive and performs real teardown at process
        /// exit even though this component is already gone (#313).
        /// </summary>
        private void OnDestroy()
        {
            if (!_applicationQuitting)
            {
                Log?.LogWarning(
                    "[Y4NGZUpgrades] The plugin host GameObject was destroyed mid-session (BepInEx " +
                    "[Chainloader] HideManagerGameObject is false). Harmony patches, keybinds and " +
                    "session services remain ACTIVE; cleanup is deferred until application quit.");
                return;
            }

            Shutdown();
        }

        private static void OnApplicationQuitting()
        {
            _applicationQuitting = true;
            Shutdown();
        }

        private static void Shutdown()
        {
            if (_shutdown)
                return;

            _shutdown = true;
            Application.quitting -= OnApplicationQuitting;

            // Keep every step independent. A best-effort presentation cleanup must never prevent
            // either save from reaching disk during the one real application-quit signal.
            RunShutdownStep("progression save", ProgressionManager.Save);
            RunShutdownStep("upgrade save", Y4NGZUpgradeManager.Save);
            RunShutdownStep(
                "Field Operations tablet",
                Y4NGZUpgrades.Patches.FieldOperationsTabletPatch.Shutdown);
            RunShutdownStep("extra slots", Y4NGZUpgrades.Patches.ExtraSlotManager.Shutdown);
            RunShutdownStep("player menu", Y4NGZUpgrades.Gui.Plugin.Shutdown);
            RunShutdownStep("HUD settings bridge", UITheme.OptionalHudSettingsBridge.Shutdown);
            RunShutdownStep("interactive systems", Y4NGZUpgrades.Interactive.Plugin.Shutdown);
            // Before UnpatchSelf so the bridge removes its own Late Game Upgrades hooks and stops
            // its settle coroutine while its state is still addressable.
            RunShutdownStep("Late Game Upgrades bridge", LguUpgradeBridge.Shutdown);
            RunShutdownStep("contract progression events", ProgressionPatches.ContractProgressionEventXp.Unsubscribe);

            Harmony harmony = _harmony;
            _harmony = null;
            if (harmony != null)
                RunShutdownStep("Harmony patches", harmony.UnpatchSelf);
        }

        private static void RunShutdownStep(string name, Action action)
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                Log?.LogError($"[Y4NGZUpgrades] Application-quit {name} teardown failed safely: {exception}");
            }
        }

        public static float GetTabletPullInMeters() => ClampConfig(TabletPullInMeters, 0.10f, 0f, 0.25f);
        public static float GetTabletPullUpMeters() => ClampConfig(TabletPullUpMeters, 0.02f, 0f, 0.25f);
        public static float GetTabletRaisedPullInMeters() => ClampConfig(TabletRaisedPullInMeters, 0.05f, 0f, 0.25f);
        public static float GetWallMaxExtraPullMeters() => ClampConfig(WallMaxExtraPullMeters, 0.18f, 0f, 0.25f);
        // Tablet screen aperture. The authored mesh has one material and no screen submesh, so the
        // render-texture quad's rect cannot be measured at runtime; it is calibrated in game and baked
        // as the defaults below. Live-applied so it can be nudged without a rebuild.
        public static float GetTabletScreenOffsetX() => ClampConfig(TabletScreenOffsetX, 0.01229f, -0.20f, 0.20f);
        public static float GetTabletScreenOffsetY() => ClampConfig(TabletScreenOffsetY, 0.108905f, -0.20f, 0.40f);
        public static float GetTabletScreenWidth() => ClampConfig(TabletScreenWidth, 0.21328f, 0.04f, 0.60f);
        public static float GetTabletScreenHeight() => ClampConfig(TabletScreenHeight, 0.14803f, 0.03f, 0.40f);
        public static bool GetTabletScreenCalibration() => TabletScreenCalibration != null && TabletScreenCalibration.Value;
        public static int GetDroneFlameDamagePerTick() => ClampConfig(DroneFlameDamagePerTick, 1, 1, 10);
        public static int GetDroneFlameTicksPerBurst() => ClampConfig(DroneFlameTicksPerBurst, 2, 1, 10);
        public static float GetDroneFlameCooldownSeconds() => ClampConfig(DroneFlameCooldownSeconds, 6.5f, 1f, 60f);
        private void BindCustomUpgradeConfig()
        {
            Y4NGZConfigScope droneConfig = Y4NGZConfigFiles.Upgrade("courier_drone");
            DroneFlameDamagePerTick = Y4NGZConfigFiles.BindMigrated(
                droneConfig, "Combat", "Flame Damage Per Tick", 1,
                new ConfigDescription(
                    "Enemy damage per flame tick. Host's value applies. Old fixed value 1.",
                    new AcceptableValueRange<int>(1, 10)));
            DroneFlameTicksPerBurst = Y4NGZConfigFiles.BindMigrated(
                droneConfig, "Combat", "Flame Ticks Per Burst", 2,
                new ConfigDescription(
                    "Damage ticks per flame burst. The first tick lands at once; the rest follow at intervals of 1.2 s divided by this value (default 2: ticks at 0 s and 0.6 s). Host's value applies. Old fixed value 3.",
                    new AcceptableValueRange<int>(1, 10)));
            DroneFlameCooldownSeconds = Y4NGZConfigFiles.BindMigrated(
                droneConfig, "Combat", "Flame Cooldown Seconds", 6.5f,
                new ConfigDescription(
                    "Seconds between piloted flame bursts. Host's value applies. Old fixed value 5.",
                    new AcceptableValueRange<float>(1f, 60f)));

            Y4NGZConfigScope tabletConfig = Y4NGZConfigFiles.Upgrade("field_operations");
            TabletPullInMeters = BindTabletSetting(
                tabletConfig, "Tablet Placement", "Pull Toward Camera", 0.10f,
                "Regular tablet pull toward the camera, in metres.", 0f, 0.25f);
            TabletPullUpMeters = BindTabletSetting(
                tabletConfig, "Tablet Placement", "Move Up", 0.02f,
                "Regular tablet upward camera-space offset, in metres.", 0f, 0.25f);
            TabletRaisedPullInMeters = BindTabletSetting(
                tabletConfig, "Tablet Placement", "Raised Pull Toward Camera", 0.05f,
                "Raised tablet pull toward the camera, in metres.", 0f, 0.25f);
            WallMaxExtraPullMeters = BindTabletSetting(
                tabletConfig, "Tablet Placement", "Maximum Wall Avoidance Pull", 0.18f,
                "Maximum extra pull toward the camera when the tablet is near a wall, in metres.", 0f, 0.25f);
            TabletScreenOffsetX = BindTabletSetting(
                tabletConfig, "Screen Placement", "Horizontal Offset", 0.01229f,
                "Screen overlay centre offset along the tablet's local X axis, in metres.", -0.20f, 0.20f);
            TabletScreenOffsetY = BindTabletSetting(
                tabletConfig, "Screen Placement", "Vertical Offset", 0.108905f,
                "Screen overlay centre offset along the tablet's local Y axis, in metres.", -0.20f, 0.40f);
            TabletScreenWidth = BindTabletSetting(
                tabletConfig, "Screen Placement", "Width", 0.21328f,
                "Screen overlay width, in metres.", 0.04f, 0.60f);
            TabletScreenHeight = BindTabletSetting(
                tabletConfig, "Screen Placement", "Height", 0.14803f,
                "Screen overlay height, in metres.", 0.03f, 0.40f);
            TabletScreenCalibration = Y4NGZConfigFiles.BindMigrated(
                tabletConfig,
                "Screen Placement",
                "Show Calibration Pattern",
                false,
                "Show a temporary border, corner marks, crosshair, and live measurements for aligning the tablet screen.");

            RemoteSlideTerrainConformance = BindUpgradeSetting(
                "panic_slide", "Presentation", "Remote Slide Terrain Conformance", true,
                "Ground and slope-align the presentation-only body of remote players during panic slides.");
            RemoteMantleBodyGrabIk = BindUpgradeSetting(
                "panic_slide", "Presentation", "Remote Mantle Body Grab IK", true,
                "Plant remote mantle hands near the replicated ledge grip while preserving the authored arm bend.");
            EscapeArtistLatencyProbe = Y4NGZConfigFiles.BindMigrated(
                Y4NGZConfigFiles.Upgrade("panic_slide"),
                "Troubleshooting",
                "Latency Probe",
                false,
                "Log [Y4NGZ.S12] timing lines for slide, mantle and air jump starts (diagnostics only).");

        }

        /// <summary>
        /// The [Fire] group (#608). New keys with no earlier home, so nothing migrates. Burn
        /// Diagnostics binds the long-declared <see cref="BurningDebugLogging"/> gate, which was
        /// never bound or persisted before.
        /// </summary>
        private static void BindFireConfig()
        {
            Y4NGZConfigScope fire = Y4NGZConfigFiles.Fire;
            BurnPanicEnabled = Y4NGZConfigFiles.BindMigrated(
                fire, "Burn Panic", "Enabled", true,
                "Burning enemies that can be stunned flee from the fire for a few seconds (host decides).");
            BurnPanicSpeedMultiplier = Y4NGZConfigFiles.BindMigrated(
                fire, "Burn Panic", "Speed Multiplier", Effects.BurnReactionRules.DefaultSpeedMultiplier,
                new ConfigDescription(
                    "How much faster a panicking enemy moves than its own speed (enemies slower than 3.5 m/s "
                    + "count as 3.5). Host's value applies.",
                    new AcceptableValueRange<float>(
                        Effects.BurnReactionRules.MinSpeedMultiplier, Effects.BurnReactionRules.MaxSpeedMultiplier)));
            BurnPanicMaxSeconds = Y4NGZConfigFiles.BindMigrated(
                fire, "Burn Panic", "Max Seconds", Effects.BurnReactionRules.DefaultMaxPanicSeconds,
                new ConfigDescription(
                    "Longest one panic lasts, however often the burn is refreshed. Host's value applies.",
                    new AcceptableValueRange<float>(
                        Effects.BurnReaction.MinMaxPanicSeconds, Effects.BurnReaction.MaxMaxPanicSeconds)));
            BurnPanicCooldownSeconds = Y4NGZConfigFiles.BindMigrated(
                fire, "Burn Panic", "Cooldown Seconds", Effects.BurnReactionRules.DefaultCooldownSeconds,
                new ConfigDescription(
                    "Seconds after a panic ends before the same enemy can panic again. Host's value applies.",
                    new AcceptableValueRange<float>(
                        Effects.BurnReaction.MinCooldownSeconds, Effects.BurnReaction.MaxCooldownSeconds)));
            BurningDebugLogging = Y4NGZConfigFiles.BindMigrated(
                fire, "Troubleshooting", "Burn Diagnostics", false,
                "Log burn sync ([BurnDebug]) and burn panic decisions ([BurnPanic]).");
        }

        private static ConfigEntry<T> BindUpgradeSetting<T>(
            string upgradeId,
            string section,
            string key,
            T defaultValue,
            string description)
        {
            return Y4NGZConfigFiles.BindMigrated(
                Y4NGZConfigFiles.Upgrade(upgradeId),
                section,
                key,
                defaultValue,
                description);
        }

        private static ConfigEntry<float> BindTabletSetting(
            Y4NGZConfigScope config,
            string section,
            string key,
            float defaultValue,
            string description,
            float minimum,
            float maximum)
        {
            return Y4NGZConfigFiles.BindMigrated(
                config,
                section,
                key,
                defaultValue,
                new ConfigDescription(
                    description,
                    new AcceptableValueRange<float>(minimum, maximum)));
        }

        private static float ClampConfig(ConfigEntry<float> entry, float fallback, float min, float max)
        {
            float value = entry != null ? entry.Value : fallback;
            return Mathf.Clamp(value, min, max);
        }

        private static int ClampConfig(ConfigEntry<int> entry, int fallback, int min, int max)
        {
            int value = entry != null ? entry.Value : fallback;
            return Mathf.Clamp(value, min, max);
        }



        private static Vector3 ParseVec(string s, Vector3 fallback)
        {
            if (string.IsNullOrWhiteSpace(s))
                return fallback;
            string[] p = s.Split(',');
            if (p.Length != 3)
                return fallback;

            var ci = System.Globalization.CultureInfo.InvariantCulture;
            const System.Globalization.NumberStyles ns = System.Globalization.NumberStyles.Float;
            if (float.TryParse(p[0].Trim(), ns, ci, out float x)
                && float.TryParse(p[1].Trim(), ns, ci, out float y)
                && float.TryParse(p[2].Trim(), ns, ci, out float z))
                return new Vector3(x, y, z);
            return fallback;
        }

        /// <summary>
        /// Effective InputUtils keyboard paths published for Better Armory's startup conflict
        /// resolver. Rebinding in-game is an explicit player choice, so no hidden fallback key is
        /// assigned and no config value is rewritten.
        /// </summary>
        internal static string[] ReservedKeyNames { get; private set; } = new string[0];

        private static void RefreshReservedKeyNames()
        {
            var used = new System.Collections.Generic.HashSet<Key>();
            Gui.IngameKeybinds keybinds = Gui.Plugin.Keybinds;
            if (keybinds != null)
            {
                foreach (InputAction action in keybinds.GameplayReservationActions)
                    ReserveActionKeys(used, action);
            }

            var names = new string[used.Count];
            int next = 0;
            foreach (Key key in used)
                names[next++] = key.ToString();
            Array.Sort(names, StringComparer.Ordinal);
            ReservedKeyNames = names;
        }

        private static void ReserveActionKeys(System.Collections.Generic.HashSet<Key> used, InputAction action)
        {
            if (action == null)
                return;

            foreach (InputBinding binding in action.bindings)
            {
                Key? key = ParseKeyboardBindingPath(binding.effectivePath);
                if (key.HasValue)
                    used.Add(key.Value);
            }
        }

        private static Key? ParseKeyboardBindingPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            const string prefix = "<Keyboard>/";
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return null;

            string control = path.Substring(prefix.Length).Trim();
            if (control.Length == 1 && control[0] >= '1' && control[0] <= '9')
                return Key.Digit1 + (control[0] - '1');
            if (control == "0")
                return Key.Digit0;

            return Enum.TryParse(control, ignoreCase: true, out Key parsed) ? parsed : (Key?)null;
        }
    }
}
