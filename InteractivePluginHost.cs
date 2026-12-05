using BepInEx.Logging;
using UnityEngine;
using Y4NGZUpgrades.Interactive.Feedback;
using Y4NGZUpgrades.HUD;
using Y4NGZUpgrades.Interactive.Hud;
using Y4NGZUpgrades.Patches;
using Y4NGZUpgrades.UITheme;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Interactive
{
    public static class Plugin
    {
        public const string ModuleName = "Y4NGZUpgrades Interactive Systems";

        public static ManualLogSource Log { get; private set; }

        private static bool _initialized;

        internal static void Initialize(ManualLogSource log, MonoBehaviour coroutineHost)
        {
            if (_initialized)
                return;

            _initialized = true;
            Log = log;
            UiTheme.Initialize();
            OptionalHudSurfaces.Info = message => Log?.LogInfo(message);
            OptionalHudSurfaces.Warn = message => Log?.LogWarning(message);
            RoundEndRankBridge.Info = message => Log?.LogInfo(message);
            RoundEndRankBridge.Warn = message => Log?.LogWarning(message);
            QuotaStatusBridge.Info = message => Log?.LogInfo(message);
            QuotaStatusBridge.Warn = message => Log?.LogWarning(message);
            GameplayUiVisibility.Initialize();
            Y4ngzPromptOverlay.Initialize();
            GameplayHudMotion.Initialize();
            // The local facade owns standalone defaults, probes Y4NGZUI first, and retains the
            // Contracted facade as compatibility fallback. This side registers the gameplay hook
            // that tints protected hotbar slots.
            UiTheme.ProtectedSlotResolver = slot =>
                DeathboundUpgrade.IsUnlocked() && slot == DeathboundUpgrade.PROTECTED_SLOT_INDEX;
            UiTheme.ThemeChanged += OnThemeChanged;
            GameplayUiVisibility.VisibilityChanged += OnGameplayUiVisibilityChanged;
            GameplayHudMotion.MotionSampled += OnHudMotionSampled;
            OnThemeChanged(UiTheme.CurrentPreset);
            OnGameplayUiVisibilityChanged(GameplayUiVisibility.IsVisible);
            OnHudMotionSampled(GameplayHudMotion.CurrentOffset);
            Log?.LogInfo($"{ModuleName} initialized.");
        }

        internal static void Shutdown()
        {
            // BetterArmory shuts down its provider/fallback renderer, classifier, and signal
            // bridge. Upgrades owns only the prompt/danger producer bridges here.
            OptionalDangerHudBridge.Shutdown();
            Y4ngzPromptOverlay.Shutdown();
            CommandNetPatch.ShutdownPresentation();
            UiTheme.ThemeChanged -= OnThemeChanged;
            GameplayUiVisibility.VisibilityChanged -= OnGameplayUiVisibilityChanged;
            GameplayHudMotion.MotionSampled -= OnHudMotionSampled;
            UiTheme.ProtectedSlotResolver = null;
            GameplayHudMotion.Shutdown();
            GameplayUiVisibility.Shutdown();
            OptionalHudSurfaces.Shutdown();
            RoundEndRankBridge.Shutdown();
            QuotaStatusBridge.Shutdown();
            UiTheme.Shutdown();
            _initialized = false;
        }

        private static void OnThemeChanged(HudColorPreset preset)
        {
            Y4ngzPromptOverlay.RefreshTheme();
            UpgradeHUDManager.RefreshTheme();
            CommandNetPatch.RefreshPresentationTheme();
        }

        private static void OnGameplayUiVisibilityChanged(bool visible)
        {
            Y4ngzPromptOverlay.SetPresentationVisible(visible);
            // The ammo counter and selected reticle renderer also follow BetterArmory's poll of the
            // Y4NGZUI-first visibility bridge (#266, #267).
            OptionalDangerHudBridge.SetPresentationVisible(visible);
            CommandNetPatch.SetPresentationVisible(visible);
        }

        private static void OnHudMotionSampled(Vector2 offset)
        {
            CommandNetPatch.SetHudMotionOffset(offset);
        }

    }
}
