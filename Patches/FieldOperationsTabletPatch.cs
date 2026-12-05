using System;
using System.Collections.Generic;
using System.IO;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using Y4NGZInteractions.InteractionAnimationApi;
using Y4NGZUpgrades.Effects;
using Y4NGZUpgrades.Interactive;
using Y4NGZUpgrades.Interactive.Hud;
using Y4NGZUpgrades.Upgrades;

#pragma warning disable Harmony003

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// F-TABLET-18: single source for the OPS cooldowns and the Company presence gate.
    /// FieldTabletMainframeNet enforces the cooldowns host-side and FieldTabletScreenRuntime
    /// mirrors them for the row UI; they used to be declared twice, which is a drift hazard
    /// (change one and the UI and the host disagree about when a row comes back).
    /// </summary>
    internal static class FieldTabletCooldowns
    {
        internal const float CameraDisableSeconds = 20f;
        internal const float LockdownSeconds = 30f;
        // The alarm rows had no cooldown at all, so a held Enter spammed SetAlarmServerRpc at
        // input rate (F-TABLET-10). Short by design: this is a spam guard, not a gameplay gate.
        internal const float AlarmSeconds = 2f;

        private static bool? _companyPresent;

        /// <summary>
        /// Every Company read behind this gate reaches CctvSupportApi or MainframeSupport, which
        /// Y4NGZCompany#393 moved into LethalCCTV.dll. Gating on com.y4ngz.company would let those
        /// JIT with the CCTV plugin absent, so the gate has to name the CCTV plugin.
        /// </summary>
        internal static bool IsCompanyPresent()
        {
            if (!_companyPresent.HasValue)
                _companyPresent = OptionalPluginCapabilities.LethalCctv;
            return _companyPresent.Value;
        }
    }

    [HarmonyPatch]
    internal static class FieldOperationsTabletPatch
    {
        private const string PackId = "y4ngz.upgrades.field_operations_tablet";
        private const string InteractionId = "y4ngz.drone_tablet.inspect_livebody";
        private const string ManifestFileName = "y4ngz-interactions-dronetablet-livebody.manifest.json";
        private const string PromptKey = "field_operations_tablet";
        private const string ActionReadyBoolName = "Y4NGZ_DroneTablet_ActionReady";
        private const string ActionIndexIntName = "Y4NGZ_DroneTablet_ActionIndex";
        private const string ActionTriggerName = "Y4NGZ_DroneTablet_Action";
        private const string MsgTabletStart = "Y4NGZ_FieldTabletStart";
        private const string MsgTabletStop = "Y4NGZ_FieldTabletStop";
        // Raise the tablet toward the face when the player is basically touching a wall;
        // hysteresis keeps the animation from flickering at the threshold.
        private const float WallRaiseEnterDistance = 1.25f;
        private const float WallRaiseExitDistance = 1.55f;
        private const float WallNormalMaxY = 0.45f;
        private const float WallCastRadius = 0.25f;
        private const float WallExtraPullDistanceWindow = 0.8f;
        private const float TabletOffsetLerpSpeed = 10f;
        private const float WallExtraPullLerpSpeed = 12f;
        private const float GestureRaiseSeconds = 1.2f;
        // Vanilla uses this exact near-focus boundary while inspecting a held item. The tablet is
        // another close-up held surface, but unlike GrabbableObject.InspectItem it has no vanilla
        // path that acquires the scope for it.
        private const float TabletNearFocusEnd = 0.2f;
        private const string StowReason = "field-tablet";
        private const string StowTabletCursorTip = "STOW TABLET";
        // The tablet stays open as long as the player wants it; this is only a leak backstop.
        private const float StowTimeoutSeconds = 900f;

        private static bool _packRegistered;
        private static bool _missingManifestLogged;
        private static bool _startFailureLogged;
        private static bool _hardwareOfflineTipShown;
        private static bool _savedDisableInteract;
        private static bool _savedDisableInteractValue;
        private static bool _wallRaiseActive;
        private static float _wallHitDistance = WallRaiseExitDistance;
        private static float _currentWallExtraPull;
        private static Vector3 _currentArmsOffset;
        private static bool _actionReadyApplied;
        private static bool _pilotActionReadyHold;
        private static bool _listActionReadyHold;
        private static float _gestureRaiseUntil;
        private static int _nextActionIndex = 1;
        private static float _nextRegistrationAttemptAt;
        private static InteractionAnimationHandle _activeHandle = InteractionAnimationHandle.Empty;
        private static readonly Dictionary<ulong, InteractionAnimationHandle> RemoteHandles =
            new Dictionary<ulong, InteractionAnimationHandle>();
        private static readonly List<TabletRendererState> ThirdPersonRendererStates =
            new List<TabletRendererState>();
        private static bool _thirdPersonPresentationSaved;
        // Set when the saved tablet renderers include Interactions' local body copy (#806).
        private static bool _thirdPersonBodyCopyPresent;
        private static HeldItemStowHandle _tabletStow;
        private static DepthOfField _tabletDepthOfField;
        private static float _savedNearFocusEnd;
        private static bool _savedNearFocusOverride;
        private static bool _ownsTabletNearFocus;
        private static bool _missingTabletDepthOfFieldLogged;

        internal static bool IsTabletActive => _activeHandle.IsValid
            && LCInteractionAnimationAPI.IsInteractionActive(_activeHandle);

        internal static bool IsTabletActiveForPlayer(PlayerControllerB player)
        {
            if (player == null)
                return false;
            if (IsLocalPlayer(player))
                return IsTabletActive;

            return RemoteHandles.TryGetValue(
                    player.playerClientId,
                    out InteractionAnimationHandle handle)
                && handle.IsValid
                && LCInteractionAnimationAPI.IsInteractionActive(handle);
        }

        internal static void Initialize()
        {
            EnsurePackRegistered();
            FieldTabletAudio.Preload();
        }

        internal static void Shutdown()
        {
            ReleaseTabletNearFocus();
            FieldTabletAudio.Shutdown();
        }

        internal static void TrySetPilotActionReadyHold(bool hold)
        {
            _pilotActionReadyHold = hold;
            if (!hold && !_listActionReadyHold)
                _gestureRaiseUntil = 0f;
            ApplyActionReadyState();
        }

        internal static void TrySetListActionReadyHold(bool hold)
        {
            _listActionReadyHold = hold;
            if (!hold && !_pilotActionReadyHold)
                _gestureRaiseUntil = 0f;
            ApplyActionReadyState();
        }

        private static void ApplyActionReadyState()
        {
            if (!_activeHandle.IsValid)
                return;

            bool wantRaised = _pilotActionReadyHold
                || _listActionReadyHold
                || _wallRaiseActive
                || Time.unscaledTime < _gestureRaiseUntil;
            if (wantRaised == _actionReadyApplied)
                return;

            LCInteractionAnimationAPI.TrySetInteractionBool(_activeHandle, ActionReadyBoolName, wantRaised);
            _actionReadyApplied = wantRaised;
        }

        internal static void TickLocalPlayer(PlayerControllerB player)
        {
            if (!IsLocalPlayer(player))
                return;

            UpdateLocalPlayer(player);
        }

        private static void UpdateLocalPlayer(PlayerControllerB player)
        {
            ClearInactiveHandle(player);
            ClearInactiveRemoteHandles();
            bool togglePressed = Gui.UpgradeInput.WasPressed(Gui.Plugin.Keybinds?.FieldTablet);
            UpdateTabletPrompt(player);
            FieldTabletScreenRuntime.TickBackground(player);

            if (togglePressed)
                ToggleTablet(player);

            if (!IsTabletActive)
                return;

            MaintainTabletNearFocus();
            player.disableInteract = true;
            UpdateTabletRaise(player);
            FieldTabletScreenRuntime.UpdateActive(player, FireTabletActionGesture);
        }

        [HarmonyPatch(typeof(PlayerControllerB), "LateUpdate")]
        [HarmonyPostfix]
        private static void PostPlayerLateUpdate(PlayerControllerB __instance)
        {
            if (!IsLocalPlayer(__instance))
                return;

            ApplyTabletArmsOffset(__instance);
            if (IsTabletActive)
                FieldTabletAudio.FollowBoundAnchor();
            UpdateLocalThirdPersonPresentation(__instance);
        }

        /// <summary>
        /// True while the tablet should keep the vanilla first-person arms shown over First-Person
        /// View, which hides them whenever the player stands still holding no item. PanicSlidePatch
        /// applies it after First-Person View's LateUpdate and render passes.
        /// </summary>
        internal static bool WantsFirstPersonArmsHold(PlayerControllerB player)
        {
            bool tabletActive = IsTabletActive;
            // With the tablet put away the rule refuses the hold without running the First-Person
            // View or debug-camera probe.
            return FirstPersonArmsHoldRules.TabletWantsArmsHeld(
                tabletActive,
                tabletActive && SlideAnimationBridge.IsFirstPersonViewLocalBodyShown(),
                player.isPlayerDead,
                CourierDronePatch.IsLocalPilotModeActive,
                tabletActive && LedgeMantlePatch.IsDebugThirdPersonCamActive());
        }

        /// <summary>
        /// The only thing that actually stops a pickup. <c>disableInteract</c> is checked inside
        /// <c>InteractTriggerUseConditionsMet</c>, but <c>Interact_performed</c> reaches
        /// <c>BeginGrabObject</c> before that gate, and <c>BeginGrabObject</c> only consults
        /// <c>inSpecialInteractAnimation</c>, which the tablet never sets. Grabbing here would
        /// rebuild a held-item presentation on top of the live tablet body animation.
        /// </summary>
        [HarmonyPatch(typeof(PlayerControllerB), "BeginGrabObject")]
        [HarmonyPrefix]
        private static bool BlockGrabWhileTabletActivePrefix(PlayerControllerB __instance)
        {
            return !IsTabletActive || !IsLocalPlayer(__instance);
        }

        /// <summary>
        /// Covers the empty-handed case that <c>disableItemActions</c> cannot: with nothing held,
        /// <c>HeldItemStowService.Begin</c> never creates an entry, so it never disables the input
        /// actions. Also covers third-party hotbar mods that call the handlers directly.
        /// <c>SwitchToItemSlot</c> is deliberately not blocked -- <c>ExtraSlotManager</c> calls it
        /// directly and blanket-blocking it would wedge the extra slot.
        /// </summary>
        [HarmonyPatch(typeof(PlayerControllerB), "ScrollMouse_performed")]
        [HarmonyPrefix]
        private static bool BlockSlotScrollWhileTabletActivePrefix(PlayerControllerB __instance)
        {
            return !IsTabletActive || !IsLocalPlayer(__instance);
        }

        [HarmonyPatch(typeof(PlayerControllerB), "UseUtilitySlot_performed")]
        [HarmonyPrefix]
        private static bool BlockUtilitySlotWhileTabletActivePrefix(PlayerControllerB __instance)
        {
            return !IsTabletActive || !IsLocalPlayer(__instance);
        }

        private static void UpdateTabletRaise(PlayerControllerB player)
        {
            _wallRaiseActive = IsFacingNearbyWall(player, out _wallHitDistance);
            ApplyActionReadyState();
        }

        private static bool IsFacingNearbyWall(PlayerControllerB player, out float hitDistance)
        {
            hitDistance = WallRaiseExitDistance;
            Camera camera = player != null ? player.gameplayCamera : null;
            if (camera == null)
                return false;

            float distance = _wallRaiseActive ? WallRaiseExitDistance : WallRaiseEnterDistance;
            int mask = StartOfRound.Instance != null ? StartOfRound.Instance.collidersAndRoomMask : Physics.DefaultRaycastLayers;
            if (!Physics.SphereCast(camera.transform.position, WallCastRadius, camera.transform.forward, out RaycastHit hit, distance, mask, QueryTriggerInteraction.Ignore))
                return false;

            if (Mathf.Abs(hit.normal.y) >= WallNormalMaxY)
                return false;

            hitDistance = hit.distance;
            return true;
        }

        private static float CalculateWallExtraPull()
        {
            float target = 0f;
            if (_wallRaiseActive)
            {
                float penetration01 = Mathf.Clamp01((WallRaiseEnterDistance - _wallHitDistance) / WallExtraPullDistanceWindow);
                target = penetration01 * Plugin.GetWallMaxExtraPullMeters();
            }

            _currentWallExtraPull = Mathf.Lerp(_currentWallExtraPull, target, SmoothFactor(WallExtraPullLerpSpeed));
            return _currentWallExtraPull;
        }

        private static void ApplyTabletArmsOffset(PlayerControllerB player)
        {
            Transform armsT = player != null ? player.localArmsTransform : null;
            Camera cam = player != null ? player.gameplayCamera : null;
            if (armsT == null || cam == null)
            {
                _currentArmsOffset = Vector3.zero;
                return;
            }

            Vector3 targetOffset = Vector3.zero;
            if (IsTabletActive)
            {
                bool raised = _actionReadyApplied;
                float pullMeters = (raised ? Plugin.GetTabletRaisedPullInMeters() : Plugin.GetTabletPullInMeters()) + CalculateWallExtraPull();
                float upMeters = raised ? 0f : Plugin.GetTabletPullUpMeters();
                targetOffset = -cam.transform.forward * pullMeters + cam.transform.up * upMeters;
            }
            else
            {
                _currentWallExtraPull = Mathf.Lerp(_currentWallExtraPull, 0f, SmoothFactor(WallExtraPullLerpSpeed));
            }

            _currentArmsOffset = Vector3.Lerp(_currentArmsOffset, targetOffset, SmoothFactor(TabletOffsetLerpSpeed));
            if (_currentArmsOffset.sqrMagnitude > 0.000001f)
                armsT.position += _currentArmsOffset;
        }

        private static float SmoothFactor(float speed)
        {
            return 1f - Mathf.Exp(-Mathf.Max(0.01f, speed) * Mathf.Max(0.0001f, Time.deltaTime));
        }

        /// <summary>
        /// Takes temporary ownership of the same HDRP near-focus parameter vanilla relaxes for
        /// inspected items. Only that parameter is touched: far focus and every other volume
        /// override continue to come from the active player graphics profile.
        /// </summary>
        private static void AcquireTabletNearFocus()
        {
            if (_ownsTabletNearFocus)
            {
                MaintainTabletNearFocus();
                return;
            }

            try
            {
                VolumeProfile profile = HUDManager.Instance != null
                    && HUDManager.Instance.playerGraphicsVolume != null
                    ? HUDManager.Instance.playerGraphicsVolume.sharedProfile
                    : null;
                if (profile == null
                    || !profile.TryGet<DepthOfField>(out DepthOfField depthOfField)
                    || depthOfField == null)
                {
                    if (!_missingTabletDepthOfFieldLogged)
                    {
                        _missingTabletDepthOfFieldLogged = true;
                        Plugin.Log?.LogWarning("[Field Tablet] player graphics DepthOfField was not available; near-focus ownership will retry.");
                    }
                    return;
                }

                _tabletDepthOfField = depthOfField;
                _savedNearFocusEnd = depthOfField.nearFocusEnd.value;
                _savedNearFocusOverride = depthOfField.nearFocusEnd.overrideState;
                _ownsTabletNearFocus = true;
                _missingTabletDepthOfFieldLogged = false;
                MaintainTabletNearFocus();
                Plugin.Log?.LogInfo(
                    $"[Field Tablet] near focus acquired saved={_savedNearFocusEnd:0.000}m "
                    + $"override={_savedNearFocusOverride} tablet={TabletNearFocusEnd:0.000}m");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug("[Field Tablet] near-focus acquire failed: " + ex.Message);
            }
        }

        private static void MaintainTabletNearFocus()
        {
            if (!_ownsTabletNearFocus)
            {
                AcquireTabletNearFocus();
                return;
            }
            if (_tabletDepthOfField == null)
            {
                _ownsTabletNearFocus = false;
                AcquireTabletNearFocus();
                return;
            }

            // Re-assert while deployed. Menu/action inputs move the prop across the near-focus
            // threshold, and vanilla or another camera owner may also rewrite the shared profile.
            _tabletDepthOfField.nearFocusEnd.overrideState = true;
            if (!Mathf.Approximately(_tabletDepthOfField.nearFocusEnd.value, TabletNearFocusEnd))
                _tabletDepthOfField.nearFocusEnd.value = TabletNearFocusEnd;
        }

        private static void ReleaseTabletNearFocus()
        {
            if (!_ownsTabletNearFocus)
                return;

            DepthOfField depthOfField = _tabletDepthOfField;
            float savedValue = _savedNearFocusEnd;
            bool savedOverride = _savedNearFocusOverride;
            _tabletDepthOfField = null;
            _ownsTabletNearFocus = false;
            _savedNearFocusEnd = 0f;
            _savedNearFocusOverride = false;

            try
            {
                if (depthOfField == null)
                    return;
                depthOfField.nearFocusEnd.value = savedValue;
                depthOfField.nearFocusEnd.overrideState = savedOverride;
                Plugin.Log?.LogInfo(
                    $"[Field Tablet] near focus restored value={savedValue:0.000}m override={savedOverride}");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug("[Field Tablet] near-focus restore failed: " + ex.Message);
            }
        }

        internal static void OnEndOfGame()
        {
            SendTabletState(MsgTabletStop);
            StopTabletImmediate();
            StopAllRemoteTablets(InteractionAnimationStopReason.Shutdown);
            FieldTabletScreenRuntime.ResetUplinkState();
        }

        internal static void OnDisconnected()
        {
            StopTabletImmediate();
            StopAllRemoteTablets(InteractionAnimationStopReason.Shutdown);
            FieldTabletScreenRuntime.ResetUplinkState();
            _packRegistered = false;
        }

        private static void ToggleTablet(PlayerControllerB player)
        {
            if (IsTabletActive)
            {
                CourierDronePatch.StopLocalPilotMode(notifyOwner: false);
                BeginTabletExit(player);
                return;
            }

            TryStartTablet(player);
        }

        // Republish cadence for an unchanged block. Y4NGZUI's ResetSession drops every producer
        // block, so a producer that only published on change would stay gone after a reset.
        private const float PromptRepublishSeconds = 0.5f;

        private static readonly FieldTabletPromptPlan PromptPlan = new FieldTabletPromptPlan();
        // EffectivePath per tablet and drone pilot binding, compared each frame so the display
        // labels (which allocate) are resolved again only after a rebind.
        private static readonly string[] CachedTabletBindingPaths = new string[15];
        // Vanilla Move is a composite: its own path never changes on a rebind, its parts' do, so
        // every one of its bindings' effective paths is folded into this hash.
        private static int _cachedPilotMovePathsHash;
        private static bool _tabletLabelsResolved;
        private static FieldTabletPromptLabels _promptLabels = FieldTabletPromptLabels.Defaults;
        private static bool _tabletPromptPublished;
        private static string[] _publishedTabletPrompt;
        private static string _publishedCursorTip;
        private static float _nextTabletPromptRepublishAt;

        /// <summary>
        /// The live tablet and pilot binding labels (the defaults until the first resolve), cached
        /// until a rebind. The drone HUD builds its control legend from this same set, so the HUD
        /// legend and the tablet's DronePilot block always show the same keys.
        /// </summary>
        internal static FieldTabletPromptLabels CurrentPromptLabels => _promptLabels;

        /// <summary>The "[key]" line above the world reticle on an aimed tablet target, from the
        /// same rebind-aware labels as the HUD block.</summary>
        internal static string TabletWorldKey => PromptPlan.WorldKey;

        /// <summary>The tablet screen's key legend for a state, from the same rebind-aware labels as
        /// the HUD block. The array is cached per state and replaced after a rebind.</summary>
        internal static FieldTabletLegendEntry[] TabletLegend(FieldTabletPromptState state, int seconds)
            => PromptPlan.GetLegend(state, seconds);

        private static void UpdateTabletPrompt(PlayerControllerB player)
        {
            if (!FieldOperationsUpgrade.IsUnlocked()
                || player == null
                || player.isPlayerDead
                || player.isTypingChat
                || player.inTerminalMenu
                || (player.quickMenuManager != null && player.quickMenuManager.isMenuOpen))
            {
                if (_tabletPromptPublished)
                    ClearTabletPrompt();
                return;
            }

            Gui.IngameKeybinds keybinds = Gui.Plugin.Keybinds;
            if (TabletBindingPathsChanged(keybinds))
            {
                _promptLabels = new FieldTabletPromptLabels(
                    Gui.UpgradeInput.DisplayLabel(keybinds?.FieldTablet, "Y"),
                    Gui.UpgradeInput.DisplayLabel(keybinds?.TabletPreviousTab, "LEFT"),
                    Gui.UpgradeInput.DisplayLabel(keybinds?.TabletNextTab, "RIGHT"),
                    Gui.UpgradeInput.DisplayLabel(keybinds?.TabletUp, "UP"),
                    Gui.UpgradeInput.DisplayLabel(keybinds?.TabletDown, "DOWN"),
                    Gui.UpgradeInput.DisplayLabel(keybinds?.TabletActivate, "ENTER"),
                    Gui.UpgradeInput.DisplayLabel(keybinds?.TabletPrimaryAction, "LMB"),
                    Gui.UpgradeInput.DisplayLabel(keybinds?.TabletBack, "BKSP"),
                    Gui.UpgradeInput.DisplayLabel(keybinds?.TabletZoomIn, "="),
                    Gui.UpgradeInput.DisplayLabel(keybinds?.TabletZoomOut, "-"),
                    Gui.UpgradeInput.VanillaCompositeDisplayLabel("Move", "W/A/S/D"),
                    Gui.UpgradeInput.DisplayLabel(keybinds?.DronePilotAscend, "SPACE"),
                    Gui.UpgradeInput.DisplayLabel(keybinds?.DronePilotDescend, "CTRL"),
                    Gui.UpgradeInput.DisplayLabel(keybinds?.DronePilotFlame, "LMB"),
                    Gui.UpgradeInput.DisplayLabel(keybinds?.DronePilotLift, "E"),
                    Gui.UpgradeInput.DisplayLabel(keybinds?.DronePilotExit, "BKSP"));
                PromptPlan.SetLabels(_promptLabels);
            }

            bool active = IsTabletActive;
            string[] block = active
                ? PromptPlan.GetLines(FieldTabletScreenRuntime.PromptState, FieldTabletScreenRuntime.PromptSeconds)
                : PromptPlan.GetLines(FieldTabletPromptState.Stowed);
            // Nothing can be interacted with or grabbed while the tablet is out, so any hover cue
            // vanilla still produces would be a lie. Say what the player actually has to do.
            string cursorTip = active ? StowTabletCursorTip : null;

            float now = Time.unscaledTime;
            bool republish = !_tabletPromptPublished || now >= _nextTabletPromptRepublishAt;
            if (republish || !ReferenceEquals(block, _publishedTabletPrompt))
            {
                _tabletPromptPublished = true;
                _publishedTabletPrompt = block;
                _nextTabletPromptRepublishAt = now + PromptRepublishSeconds;
                Y4ngzPromptOverlay.SetPostPlayerMenuPromptLines(PromptKey, block);
                // The held tablet's controls must not fade on the fallback stack; the stowed cue does.
                // Holding and stowing always change the block, so this runs on every transition.
                Y4ngzPromptOverlay.SetPostPlayerMenuPromptHoldOpen(PromptKey, active);
            }

            // The tablet is the one writer of this cursor-tip override (#806: the drone pointer no
            // longer writes one). It writes STOW TABLET while held (again on the republish cadence)
            // and null only on the edge where it holds the tip; it never republishes null while
            // stowed.
            if (cursorTip != null)
            {
                if (republish || !string.Equals(cursorTip, _publishedCursorTip, StringComparison.Ordinal))
                    Y4ngzPromptOverlay.SetCursorTipOverride(cursorTip);
            }
            else if (_publishedCursorTip != null)
            {
                Y4ngzPromptOverlay.SetCursorTipOverride(null);
            }

            _publishedCursorTip = cursorTip;
        }

        private static void ClearTabletPrompt()
        {
            // Clearing the key also drops its hold-open on the fallback stack.
            Y4ngzPromptOverlay.ClearPostPlayerMenuPrompt(PromptKey);
            // Null only the tip the tablet holds.
            if (_publishedCursorTip != null)
                Y4ngzPromptOverlay.SetCursorTipOverride(null);
            _tabletPromptPublished = false;
            _publishedTabletPrompt = null;
            _publishedCursorTip = null;
            _nextTabletPromptRepublishAt = 0f;
        }

        private static bool TabletBindingPathsChanged(Gui.IngameKeybinds keybinds)
        {
            bool changed = !_tabletLabelsResolved;
            changed |= TabletBindingPathChanged(0, keybinds?.FieldTablet);
            changed |= TabletBindingPathChanged(1, keybinds?.TabletPreviousTab);
            changed |= TabletBindingPathChanged(2, keybinds?.TabletNextTab);
            changed |= TabletBindingPathChanged(3, keybinds?.TabletUp);
            changed |= TabletBindingPathChanged(4, keybinds?.TabletDown);
            changed |= TabletBindingPathChanged(5, keybinds?.TabletActivate);
            changed |= TabletBindingPathChanged(6, keybinds?.TabletPrimaryAction);
            changed |= TabletBindingPathChanged(7, keybinds?.TabletBack);
            changed |= TabletBindingPathChanged(8, keybinds?.TabletZoomIn);
            changed |= TabletBindingPathChanged(9, keybinds?.TabletZoomOut);
            changed |= TabletBindingPathChanged(10, keybinds?.DronePilotAscend);
            changed |= TabletBindingPathChanged(11, keybinds?.DronePilotDescend);
            changed |= TabletBindingPathChanged(12, keybinds?.DronePilotFlame);
            changed |= TabletBindingPathChanged(13, keybinds?.DronePilotLift);
            changed |= TabletBindingPathChanged(14, keybinds?.DronePilotExit);
            changed |= PilotMovePathsChanged();
            _tabletLabelsResolved = true;
            return changed;
        }

        private static bool TabletBindingPathChanged(int index, InputAction action)
        {
            string path = Gui.UpgradeInput.EffectivePath(action);
            if (string.Equals(CachedTabletBindingPaths[index], path, StringComparison.Ordinal))
                return false;
            CachedTabletBindingPaths[index] = path;
            return true;
        }

        private static bool PilotMovePathsChanged()
        {
            InputAction move = Gui.UpgradeInput.ResolveVanillaAction("Move");
            int hash = 0;
            if (move != null)
            {
                unchecked
                {
                    hash = 17;
                    for (int index = 0; index < move.bindings.Count; index++)
                        hash = hash * 31 + (move.bindings[index].effectivePath?.GetHashCode() ?? 0);
                }
            }

            if (hash == _cachedPilotMovePathsHash)
                return false;
            _cachedPilotMovePathsHash = hash;
            return true;
        }

        private static void TryStartTablet(PlayerControllerB player)
        {
            if (!FieldOperationsUpgrade.IsUnlocked())
                return;
            if (!CanUse(player))
                return;
            if (!EnsurePackRegistered())
            {
                Plugin.Log?.LogWarning("[Field Tablet] Animation pack is not ready.");
                ShowHardwareOfflineTip();
                return;
            }
            if (!TryPocketHeldItem(player))
                return;

            // The tablet and fists both own the live-body presenter. Release a local fist
            // session before requesting the tablet so its model, input, and server state cannot
            // keep running behind the tablet screen.
            NativeFistsPatch.InterruptForTablet(player);

            var request = new InteractionAnimationRequest
            {
                Player = player,
                PackId = PackId,
                InteractionId = InteractionId,
            };

            if (!LCInteractionAnimationAPI.TryStartInteraction(request, out InteractionAnimationHandle handle, out string reason))
            {
                RestorePocketedItem(player);
                RestoreInteractInput(player);
                if (!_startFailureLogged)
                {
                    _startFailureLogged = true;
                    Plugin.Log?.LogWarning("[Field Tablet] start rejected: " + reason);
                }
                ShowHardwareOfflineTip();
                return;
            }

            _activeHandle = handle;
            _nextActionIndex = 1;
            _startFailureLogged = false;
            AcquireTabletNearFocus();
            FieldTabletScreenRuntime.OnTabletOpened();
            FieldTabletAudio.QueueEquip();
            SaveAndSuppressInteractInput(player);
            SendTabletState(MsgTabletStart);
        }

        /// <summary>
        /// F-TABLET-6: a failed open used to be log-only, so a player with the upgrade bought and
        /// the Interactions manifest missing pressed Y and got absolute silence. One tip per
        /// session is enough to point them at the log without nagging on every press.
        /// </summary>
        private static void ShowHardwareOfflineTip()
        {
            if (_hardwareOfflineTipShown)
                return;

            // Review pass: the latch used to be set before the tip was shown, so a first failed
            // open while HUDManager.Instance was still null had its tip swallowed by the
            // null-conditional AND burned the one-shot for the rest of the session - exactly the
            // silence this finding is about. Latch only once a tip has actually been delivered.
            HUDManager hud = HUDManager.Instance;
            if (hud == null)
                return;

            _hardwareOfflineTipShown = true;
            hud.DisplayTip("Field Operations", "Tablet hardware offline - see BepInEx log");
        }

        private static void BeginTabletExit(PlayerControllerB player)
        {
            if (!_activeHandle.IsValid)
                return;

            FieldTabletAudio.PlayEquip();
            SendTabletState(MsgTabletStop);

            if (!LCInteractionAnimationAPI.TryBeginInteractionExit(_activeHandle, out string reason))
            {
                Plugin.Log?.LogWarning("[Field Tablet] graceful exit rejected: " + reason);
                LCInteractionAnimationAPI.TryStopInteraction(_activeHandle, InteractionAnimationStopReason.Requested);
                ClearInactiveHandle(player);
            }
        }

        private static void StopTabletImmediate()
        {
            if (_activeHandle.IsValid)
                LCInteractionAnimationAPI.TryStopInteraction(_activeHandle, InteractionAnimationStopReason.Shutdown);

            PlayerControllerB player = GameNetworkManager.Instance?.localPlayerController
                ?? StartOfRound.Instance?.localPlayerController;
            ClearTabletState(player);
        }

        private static void ClearInactiveHandle(PlayerControllerB player)
        {
            if (!_activeHandle.IsValid)
                return;
            if (LCInteractionAnimationAPI.IsInteractionActive(_activeHandle))
                return;

            ClearTabletState(player);
        }

        private static void ClearTabletState(PlayerControllerB player)
        {
            RestoreLocalThirdPersonPresentation(player);
            CourierDronePatch.StopLocalPilotMode(notifyOwner: false);
            PanicSlidePatch.SetTabletArmsHold(player, hold: false, "tablet session ended");
            _activeHandle = InteractionAnimationHandle.Empty;
            ReleaseTabletNearFocus();
            FieldTabletScreenRuntime.Destroy();
            RestorePocketedItem(player);
            RestoreInteractInput(player);
            // Disconnect and end-of-game tear down without another PostPlayerUpdate, so the
            // takeover has to be released here rather than left for the prompt refresh.
            ClearTabletPrompt();
            _nextActionIndex = 1;
            _wallRaiseActive = false;
            _wallHitDistance = WallRaiseExitDistance;
            _currentWallExtraPull = 0f;
            _actionReadyApplied = false;
            _pilotActionReadyHold = false;
            _listActionReadyHold = false;
            _gestureRaiseUntil = 0f;
        }

        private static bool EnsurePackRegistered()
        {
            if (_packRegistered)
                return true;
            if (Time.realtimeSinceStartup < _nextRegistrationAttemptAt)
                return false;

            _nextRegistrationAttemptAt = Time.realtimeSinceStartup + 2f;

            string assetRootPath = GetConsumerAssetRoot();
            string manifestPath = Path.Combine(assetRootPath, ManifestFileName);
            if (!File.Exists(manifestPath))
            {
                if (!_missingManifestLogged)
                {
                    _missingManifestLogged = true;
                    Plugin.Log?.LogWarning("[Field Tablet] manifest not found: " + manifestPath);
                }
                return false;
            }

            string manifestJson;
            try
            {
                manifestJson = File.ReadAllText(manifestPath);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[Field Tablet] manifest read failed: " + ex.Message);
                return false;
            }

            var pack = new InteractionAnimationPackDefinition
            {
                PackId = PackId,
                Version = Plugin.Version,
                AssetRootPath = assetRootPath,
                Interactions = new[]
                {
                    new InteractionAnimationDefinition
                    {
                        InteractionId = InteractionId,
                        PresentationKind = InteractionAnimationPresentationKind.BodyWorld,
                        ManifestJson = manifestJson
                    }
                }
            };

            if (!LCInteractionAnimationAPI.TryRegisterInteractionPack(pack, out string reason))
            {
                if (string.Equals(reason, "pack_already_registered", StringComparison.OrdinalIgnoreCase))
                {
                    _packRegistered = true;
                    return true;
                }

                Plugin.Log?.LogWarning("[Field Tablet] pack registration failed: " + reason);
                return false;
            }

            _packRegistered = true;
            Plugin.Log?.LogInfo("[Field Tablet] registered Interactions animation pack.");
            return true;
        }

        private static string GetConsumerAssetRoot()
        {
            return Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? string.Empty;
        }

        private static void FireTabletActionGesture()
        {
            if (!_activeHandle.IsValid)
                return;

            LCInteractionAnimationAPI.TrySetInteractionBool(_activeHandle, ActionReadyBoolName, true);
            LCInteractionAnimationAPI.TrySetInteractionInt(_activeHandle, ActionIndexIntName, _nextActionIndex);
            LCInteractionAnimationAPI.TryFireInteractionTrigger(_activeHandle, ActionTriggerName);
            _actionReadyApplied = true;
            _gestureRaiseUntil = Time.unscaledTime + GestureRaiseSeconds;
            _nextActionIndex++;
            if (_nextActionIndex > 4)
                _nextActionIndex = 1;
        }

        // Two-handed and custom weapons are no longer refused: the shared stow puts whatever is
        // held away like a hotbar switch and hands it back when the tablet closes.
        private static bool TryPocketHeldItem(PlayerControllerB player)
        {
            if (player == null)
                return false;

            SaveAndSuppressInteractInput(player);
            // disableItemActions kills SwitchItem/UseUtilitySlot/ActivateItem/DiscardHeldObject for
            // the local player, so a scroll or slot key cannot re-equip on top of the tablet body
            // animation. It only engages when something was actually held -- Begin returns an inert
            // handle before creating an entry when the hands are empty -- so the input-action
            // prefixes below carry the empty-handed case.
            _tabletStow = HeldItemStowService.Begin(
                player,
                StowReason,
                StowTimeoutSeconds,
                disableItemActions: true,
                force: true);
            return true;
        }

        private static void RestorePocketedItem(PlayerControllerB player)
        {
            _tabletStow.Dispose();
            _tabletStow = default;
        }

        private static void SaveAndSuppressInteractInput(PlayerControllerB player)
        {
            if (player == null || _savedDisableInteract)
                return;

            _savedDisableInteract = true;
            _savedDisableInteractValue = player.disableInteract;
            player.disableInteract = true;
        }

        private static void RestoreInteractInput(PlayerControllerB player)
        {
            if (!_savedDisableInteract)
                return;

            if (player != null)
                player.disableInteract = _savedDisableInteractValue;
            _savedDisableInteract = false;
            _savedDisableInteractValue = false;
        }

        private static bool CanUse(PlayerControllerB player)
        {
            return player != null
                && !player.isPlayerDead
                && !player.isTypingChat
                && !player.inTerminalMenu
                && (player.quickMenuManager == null || !player.quickMenuManager.isMenuOpen);
        }

        private static bool IsLocalPlayer(PlayerControllerB player)
        {
            if (player == null)
                return false;

            PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController
                ?? StartOfRound.Instance?.localPlayerController;
            return player == local || (local == null && player.IsOwner && player.isPlayerControlled);
        }

        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            CustomMessagingManager messaging = network.CustomMessagingManager;
            messaging.RegisterNamedMessageHandler(MsgTabletStart, OnReceiveTabletStart);
            messaging.RegisterNamedMessageHandler(MsgTabletStop, OnReceiveTabletStop);
        }

        private static void SendTabletState(string messageName)
        {
            PlayerControllerB player = GameNetworkManager.Instance?.localPlayerController
                ?? StartOfRound.Instance?.localPlayerController;
            NetworkManager network = NetworkManager.Singleton;
            if (player == null || network == null || !network.IsClient || network.CustomMessagingManager == null)
                return;

            SendTabletState(messageName, player.playerClientId, network.IsServer ? (ulong?)null : NetworkManager.ServerClientId);
        }

        private static void SendTabletState(string messageName, ulong playerClientId, ulong? clientId)
        {
            CustomMessagingManager messaging = NetworkManager.Singleton?.CustomMessagingManager;
            if (messaging == null)
                return;

            using (var writer = new FastBufferWriter(sizeof(ulong), Allocator.Temp))
            {
                writer.WriteValueSafe(playerClientId);
                if (clientId.HasValue)
                    messaging.SendNamedMessage(messageName, clientId.Value, writer, NetworkDelivery.ReliableSequenced);
                else
                    messaging.SendNamedMessageToAll(messageName, writer, NetworkDelivery.ReliableSequenced);
            }
        }

        private static void OnReceiveTabletStart(ulong senderClientId, FastBufferReader reader)
        {
            try
            {
                reader.ReadValueSafe(out ulong playerClientId);
                if (!TryAuthenticateTabletState(senderClientId, requireTier: true, ref playerClientId))
                    return;
                ApplyRemoteTabletStart(playerClientId);
                RelayTabletStateIfHost(MsgTabletStart, senderClientId, playerClientId);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug("[Field Tablet] malformed start message: " + ex.Message);
            }
        }

        private static void OnReceiveTabletStop(ulong senderClientId, FastBufferReader reader)
        {
            try
            {
                reader.ReadValueSafe(out ulong playerClientId);
                // Stop is not tier-gated: a player who loses the upgrade mid-round still has to be
                // able to put the tablet away on every observer.
                if (!TryAuthenticateTabletState(senderClientId, requireTier: false, ref playerClientId))
                    return;
                ApplyRemoteTabletStop(playerClientId);
                RelayTabletStateIfHost(MsgTabletStop, senderClientId, playerClientId);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug("[Field Tablet] malformed stop message: " + ex.Message);
            }
        }

        /// <summary>
        /// F-TABLET-14: the host never trusts the payload-supplied player id. It resolves the
        /// sender's own <c>PlayerControllerB</c> by <c>actualClientId</c> (house pattern, see
        /// UpgradeTierSync) and overwrites the id with that player's slot, so a client can only
        /// ever present its own tablet - a forged id used to fake a crew member holding one, which
        /// also blocked that player's Native Fists on every observer. On a non-host client the
        /// message arrives from the server, which already validated it, so it is taken as-is.
        /// </summary>
        private static bool TryAuthenticateTabletState(ulong senderClientId, bool requireTier, ref ulong playerClientId)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer)
                return true;

            PlayerControllerB sender = ResolvePlayerByActualClientId(senderClientId);
            if (sender == null)
                return false;
            if (requireTier && UpgradeTierSync.GetTier(senderClientId, FieldOperationsUpgrade.UPGRADE_ID) < 1)
                return false;

            playerClientId = sender.playerClientId;
            return true;
        }

        private static void RelayTabletStateIfHost(string messageName, ulong senderClientId, ulong playerClientId)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network != null && network.IsServer && senderClientId != network.LocalClientId)
                SendTabletState(messageName, playerClientId, null);
        }

        private static void ApplyRemoteTabletStart(ulong playerClientId)
        {
            PlayerControllerB player = ResolvePlayer(playerClientId);
            if (player == null || IsLocalPlayer(player) || !EnsurePackRegistered())
                return;

            if (RemoteHandles.TryGetValue(playerClientId, out InteractionAnimationHandle existing))
            {
                if (existing.IsValid && LCInteractionAnimationAPI.IsInteractionActive(existing))
                    return;
                RemoteHandles.Remove(playerClientId);
            }

            var request = new InteractionAnimationRequest
            {
                Player = player,
                PackId = PackId,
                InteractionId = InteractionId,
            };

            if (LCInteractionAnimationAPI.TryStartInteraction(request, out InteractionAnimationHandle handle, out string reason))
            {
                RemoteHandles[playerClientId] = handle;
            }
            else
            {
                Plugin.Log?.LogWarning($"[Field Tablet] remote presentation start rejected for player {playerClientId}: {reason}");
            }
        }

        private static void ApplyRemoteTabletStop(ulong playerClientId)
        {
            if (!RemoteHandles.TryGetValue(playerClientId, out InteractionAnimationHandle handle))
                return;

            if (!handle.IsValid || !LCInteractionAnimationAPI.IsInteractionActive(handle) ||
                !LCInteractionAnimationAPI.TryBeginInteractionExit(handle, out _))
            {
                if (handle.IsValid)
                    LCInteractionAnimationAPI.TryStopInteraction(handle, InteractionAnimationStopReason.Requested);
                RemoteHandles.Remove(playerClientId);
            }
        }

        // F-TABLET-11: hoisted out of the method body. This runs from PlayerControllerB.Update for
        // the local player whenever any remote player has a tablet out, whether or not the local
        // player does, so a per-frame allocation here is a per-frame allocation for the whole crew.
        private static readonly List<ulong> StaleRemoteHandles = new List<ulong>();

        private static void ClearInactiveRemoteHandles()
        {
            if (RemoteHandles.Count == 0)
                return;

            StaleRemoteHandles.Clear();
            foreach (KeyValuePair<ulong, InteractionAnimationHandle> pair in RemoteHandles)
            {
                if (!pair.Value.IsValid || !LCInteractionAnimationAPI.IsInteractionActive(pair.Value))
                    StaleRemoteHandles.Add(pair.Key);
            }

            for (int i = 0; i < StaleRemoteHandles.Count; i++)
                RemoteHandles.Remove(StaleRemoteHandles[i]);
            StaleRemoteHandles.Clear();
        }

        private static void StopAllRemoteTablets(InteractionAnimationStopReason reason)
        {
            foreach (InteractionAnimationHandle handle in RemoteHandles.Values)
            {
                if (handle.IsValid)
                    LCInteractionAnimationAPI.TryStopInteraction(handle, reason);
            }
            RemoteHandles.Clear();
        }

        private static PlayerControllerB ResolvePlayer(ulong playerClientId)
        {
            PlayerControllerB[] players = StartOfRound.Instance?.allPlayerScripts;
            if (players == null)
                return null;

            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (player != null && player.playerClientId == playerClientId)
                    return player;
            }
            return null;
        }

        internal static PlayerControllerB ResolvePlayerByActualClientId(ulong actualClientId)
        {
            PlayerControllerB[] players = StartOfRound.Instance?.allPlayerScripts;
            if (players == null)
                return null;

            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                // No isPlayerControlled predicate: matches NativeFistsPatch.ResolvePlayer, so a
                // legitimate start arriving while the sender's player object is still settling
                // (late join) is authenticated rather than dropped.
                if (player != null && player.actualClientId == actualClientId)
                    return player;
            }
            return null;
        }

        internal static void ReleaseLocalThirdPersonPresentationForDrone()
        {
            PlayerControllerB player = GameNetworkManager.Instance?.localPlayerController
                ?? StartOfRound.Instance?.localPlayerController;
            RestoreLocalThirdPersonPresentation(player);
        }

        private static void UpdateLocalThirdPersonPresentation(PlayerControllerB player)
        {
            if (!IsTabletActive || CourierDronePatch.IsLocalPilotModeActive || !IsThirdPersonCamera(player))
            {
                RestoreLocalThirdPersonPresentation(player);
                return;
            }

            // The debug third-person camera (Y4NGZDebugTools) snapshots and restores the
            // body, first-person arms, and local head cosmetics itself, and its LateUpdate
            // postfix (Priority.Last) runs after this one. Touching those renderers here
            // poisons its "original" snapshot and leaves the body/head rendering into the
            // first-person camera after the debug camera exits. The tablet therefore only
            // owns its own prop renderers; everything else yields to the debug tool.
            if (!_thirdPersonPresentationSaved)
            {
                _thirdPersonPresentationSaved = true;
                ThirdPersonRendererStates.Clear();
                _thirdPersonBodyCopyPresent = false;
                Renderer[] renderers = player.GetComponentsInChildren<Renderer>(includeInactive: true);
                for (int i = 0; i < renderers.Length; i++)
                {
                    if (!IsTabletRenderer(renderers[i]))
                        continue;

                    ThirdPersonRendererStates.Add(new TabletRendererState(renderers[i]));
                    for (Transform current = renderers[i].transform;
                         current != null && !_thirdPersonBodyCopyPresent;
                         current = current.parent)
                    {
                        if ((current.name ?? string.Empty).IndexOf(FieldTabletScreenRuntime.BodyPropInstanceName, StringComparison.OrdinalIgnoreCase) >= 0)
                            _thirdPersonBodyCopyPresent = true;
                    }
                }
            }

            int defaultLayer = LayerMask.NameToLayer("Default");
            if (defaultLayer < 0)
                defaultLayer = 0;

            for (int i = 0; i < ThirdPersonRendererStates.Count; i++)
            {
                Renderer renderer = ThirdPersonRendererStates[i].Renderer;
                if (renderer == null)
                    continue;

                renderer.enabled = true;
                // While the body copy exists, Interactions owns forceRenderingOff on both the
                // first-person tablet and the copy and sets it per camera (#806). Saving,
                // forcing or restoring it here could write back a stale "hidden" and leave the
                // first-person tablet invisible after this camera exits.
                if (!_thirdPersonBodyCopyPresent)
                    renderer.forceRenderingOff = false;
                renderer.shadowCastingMode = ShadowCastingMode.On;
                renderer.gameObject.layer = defaultLayer;
            }
        }

        // Restores every renderer state the tablet still owns (tablet prop renderers only).
        // Runs unconditionally from ClearTabletState so ending the session while the debug
        // third-person camera is still active cannot strand a forced state.
        private static void RestoreLocalThirdPersonPresentation(PlayerControllerB player)
        {
            if (!_thirdPersonPresentationSaved)
                return;

            for (int i = 0; i < ThirdPersonRendererStates.Count; i++)
                ThirdPersonRendererStates[i].Restore(restoreForceRenderingOff: !_thirdPersonBodyCopyPresent);
            ThirdPersonRendererStates.Clear();
            _thirdPersonPresentationSaved = false;
            _thirdPersonBodyCopyPresent = false;
        }

        private static bool IsThirdPersonCamera(PlayerControllerB player)
        {
            // Never infer camera mode from an animated bone. Authored clips can move the head
            // far from the gameplay camera and previously triggered a false third-person switch.
            return player != null && LedgeMantlePatch.IsDebugThirdPersonCamActive();
        }

        private static bool IsTabletRenderer(Renderer renderer)
        {
            Transform current = renderer != null ? renderer.transform : null;
            while (current != null)
            {
                string name = current.name ?? string.Empty;
                if (name.IndexOf("Y4NGZ_FPSTabletProp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Y4NGZ_DroneTablet", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Tablet_01", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
                current = current.parent;
            }
            return false;
        }

        private readonly struct TabletRendererState
        {
            internal readonly Renderer Renderer;
            private readonly bool _enabled;
            private readonly bool _forceRenderingOff;
            private readonly ShadowCastingMode _shadowCastingMode;
            private readonly int _layer;

            internal TabletRendererState(Renderer renderer)
            {
                Renderer = renderer;
                _enabled = renderer != null && renderer.enabled;
                _forceRenderingOff = renderer != null && renderer.forceRenderingOff;
                _shadowCastingMode = renderer != null ? renderer.shadowCastingMode : ShadowCastingMode.Off;
                _layer = renderer != null && renderer.gameObject != null ? renderer.gameObject.layer : 0;
            }

            internal void Restore(bool restoreForceRenderingOff)
            {
                if (Renderer == null)
                    return;
                Renderer.enabled = _enabled;
                if (restoreForceRenderingOff)
                    Renderer.forceRenderingOff = _forceRenderingOff;
                Renderer.shadowCastingMode = _shadowCastingMode;
                if (Renderer.gameObject != null)
                    Renderer.gameObject.layer = _layer;
            }
        }

    }

    /// <summary>
    /// Client -> host routing for the Field Operations tablet OPS tab.
    /// The uplink itself is local-authoritative (client-side channel); the host
    /// validates the requester's Field Operations tier via UpgradeTierSync and
    /// enforces the per-function cooldowns before touching Company/vanilla state.
    /// </summary>
    [HarmonyPatch]
    internal static class FieldTabletMainframeNet
    {
        private const string MsgCameraDisable = "Y4NGZFieldTablet.CameraDisableServerRpc";
        private const string MsgAlarm = "Y4NGZFieldTablet.AlarmServerRpc";
        private const string MsgLockdown = "Y4NGZFieldTablet.LockdownServerRpc";
        // #806 S6a: DISABLE TRAPS is retired. The name stays registered on the host so an older
        // client's request is dropped with one warning instead of vanishing unexplained.
        private const string MsgTrapsDisable = "Y4NGZFieldTablet.TrapsDisableServerRpc";
        private const string MsgActionResult = "Y4NGZFieldTablet.ActionResultClientRpc";

        internal const byte ActionLockdownBegin = 1;
        internal const byte ActionLockdownEnd = 2;
        // 3 was DISABLE TRAPS (retired in #806 S6a). Never reuse it: an older client still reads 3
        // as a trap sweep result.
        // F-TABLET-4: camera and alarm used to have no action code at all, because the host never
        // replied on those paths. Append-only: never renumber an existing code.
        internal const byte ActionCamera = 4;
        internal const byte ActionAlarm = 5;
        // #806 S6a: aim-to-act results, handled by FieldTabletDeviceNet.
        internal const byte ActionDeviceDisable = 6;
        internal const byte ActionDoorToggle = 7;

        // F-TABLET-4: every host rejection now names itself, so the client can say why instead of
        // printing "SENT" over a request that was silently dropped. Append-only. The aim-to-act
        // results add 6-8 (FieldTabletDeviceRule).
        internal const byte ReasonNone = 0;
        internal const byte ReasonNoTier = 1;
        internal const byte ReasonCooldown = 2;
        internal const byte ReasonNoCompany = 3;
        internal const byte ReasonNotHacked = 4;
        internal const byte ReasonRefused = 5;

        internal const byte AlarmOpOff = 0;
        internal const byte AlarmOpOn = 1;
        internal const byte AlarmOpSilence = 2;

        private static float _hostCameraReadyAt;
        private static float _hostLockdownReadyAt;
        private static float _hostAlarmReadyAt;
        private static bool _retiredTrapsRequestLogged;

        internal static void OnDisconnected()
        {
            ClearHostState();
            FieldTabletDeviceNet.ClearAll();
        }

        // The level unloads with its devices: the host forgets its device records and cooldowns,
        // every peer its device mirrors and pending request. The camera, alarm and lockdown host
        // cooldowns keep their round-start reset.
        internal static void OnEndOfGame()
        {
            FieldTabletDeviceNet.ClearAll();
        }

        /// <summary>
        /// Per-round reset (RoundLifecycle.RoundStarted, every peer). The host cooldowns used to
        /// clear only on disconnect, so a cooldown carried into the next round. The device net
        /// first lets the host turn back on every device the tablet still holds off (a device from
        /// the previous level is already destroyed and skipped) and forgets its records; then the
        /// host cooldowns go, and every peer drops its tablet cooldown mirrors with them.
        /// </summary>
        internal static void OnRoundStarted()
        {
            FieldTabletDeviceNet.OnRoundStarted();
            ClearHostState();
            FieldTabletScreenRuntime.ResetMainframeCooldownMirrors();
        }

        private static void ClearHostState()
        {
            _hostCameraReadyAt = 0f;
            _hostLockdownReadyAt = 0f;
            _hostAlarmReadyAt = 0f;
        }

        // Host tick for the device net's re-enable queue (aim-to-act disables).
        [HarmonyPatch(typeof(StartOfRound), "Update")]
        [HarmonyPostfix]
        private static void PostStartOfRoundUpdate()
        {
            FieldTabletDeviceNet.HostTick();
        }

        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            CustomMessagingManager messaging = network.CustomMessagingManager;
            messaging.RegisterNamedMessageHandler(MsgActionResult, OnActionResult);
            if (network.IsServer)
            {
                messaging.RegisterNamedMessageHandler(MsgCameraDisable, OnCameraDisableRequest);
                messaging.RegisterNamedMessageHandler(MsgAlarm, OnAlarmRequest);
                messaging.RegisterNamedMessageHandler(MsgLockdown, OnLockdownRequest);
                messaging.RegisterNamedMessageHandler(MsgTrapsDisable, OnRetiredTrapsDisableRequest);
            }
            FieldTabletDeviceNet.RegisterHandlers(messaging, network.IsServer);
        }

        // - Client entry points (host handles locally) -

        internal static void RequestCameraDisable(int cameraId)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null)
                return;
            if (network.IsServer)
            {
                HandleCameraDisable(network.LocalClientId, cameraId);
                return;
            }

            CustomMessagingManager messaging = network.CustomMessagingManager;
            if (messaging == null)
                return;
            using (var writer = new FastBufferWriter(sizeof(int), Allocator.Temp))
            {
                writer.WriteValueSafe(cameraId);
                messaging.SendNamedMessage(MsgCameraDisable, NetworkManager.ServerClientId, writer);
            }
        }

        internal static void RequestAlarm(byte op)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null)
                return;
            if (network.IsServer)
            {
                HandleAlarm(network.LocalClientId, op);
                return;
            }

            CustomMessagingManager messaging = network.CustomMessagingManager;
            if (messaging == null)
                return;
            using (var writer = new FastBufferWriter(sizeof(byte), Allocator.Temp))
            {
                writer.WriteValueSafe(op);
                messaging.SendNamedMessage(MsgAlarm, NetworkManager.ServerClientId, writer);
            }
        }

        internal static void RequestLockdown(bool begin)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null)
                return;
            if (network.IsServer)
            {
                HandleLockdown(network.LocalClientId, begin);
                return;
            }

            CustomMessagingManager messaging = network.CustomMessagingManager;
            if (messaging == null)
                return;
            using (var writer = new FastBufferWriter(sizeof(byte), Allocator.Temp))
            {
                writer.WriteValueSafe(begin ? (byte)1 : (byte)0);
                messaging.SendNamedMessage(MsgLockdown, NetworkManager.ServerClientId, writer);
            }
        }

        // - Host handlers -

        private static bool SenderHasFieldOperations(ulong senderClientId)
        {
            return UpgradeTierSync.GetTier(senderClientId, FieldOperationsUpgrade.UPGRADE_ID) >= 1;
        }

        private static void OnCameraDisableRequest(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer)
                return;
            int cameraId;
            try
            {
                reader.ReadValueSafe(out cameraId);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[Field Tablet] malformed camera disable request: " + ex.Message);
                return;
            }
            HandleCameraDisable(senderClientId, cameraId);
        }

        private static void HandleCameraDisable(ulong senderClientId, int cameraId)
        {
            if (!SenderHasFieldOperations(senderClientId))
            {
                SendActionResult(senderClientId, ActionCamera, success: false, 0f, 0, ReasonNoTier);
                return;
            }
            float now = Time.unscaledTime;
            if (now < _hostCameraReadyAt)
            {
                SendActionResult(senderClientId, ActionCamera, success: false, _hostCameraReadyAt - now, 0, ReasonCooldown);
                return;
            }
            if (!FieldTabletCooldowns.IsCompanyPresent())
            {
                SendActionResult(senderClientId, ActionCamera, success: false, 0f, 0, ReasonNoCompany);
                return;
            }

            bool ok = HostTryDisableCamera(cameraId);
            if (ok)
                CctvEmployeeStatisticsNetwork.RecordHostConfirmedDeviceHack(
                    senderClientId,
                    "camera." + cameraId);
            // Only burn the shared cooldown on a shutdown that actually landed, so a miss (a stale
            // camera id from a client whose list has not caught up) does not lock the crew out.
            if (ok)
                _hostCameraReadyAt = now + FieldTabletCooldowns.CameraDisableSeconds;
            SendActionResult(senderClientId, ActionCamera, ok,
                ok ? FieldTabletCooldowns.CameraDisableSeconds : 0f, 0, ok ? ReasonNone : ReasonRefused);
        }

        private static void OnAlarmRequest(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer)
                return;
            byte op;
            try
            {
                reader.ReadValueSafe(out op);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[Field Tablet] malformed alarm request: " + ex.Message);
                return;
            }
            HandleAlarm(senderClientId, op);
        }

        /// <summary>
        /// F-TABLET-10: the alarm path had neither a cooldown nor a host-side check that the
        /// mainframe had actually been hacked - the "NEEDS HACK" lock was client-side row state
        /// only, and MainframeSupport.SetAlarmServerRpc is RequireOwnership = false, so a held
        /// Enter or a modified client could toggle the facility alarm at input rate.
        /// </summary>
        private static void HandleAlarm(ulong senderClientId, byte op)
        {
            if (!SenderHasFieldOperations(senderClientId))
            {
                SendActionResult(senderClientId, ActionAlarm, success: false, 0f, op, ReasonNoTier);
                return;
            }
            if (!FieldTabletCooldowns.IsCompanyPresent())
            {
                SendActionResult(senderClientId, ActionAlarm, success: false, 0f, op, ReasonNoCompany);
                return;
            }
            float now = Time.unscaledTime;
            if (now < _hostAlarmReadyAt)
            {
                SendActionResult(senderClientId, ActionAlarm, success: false, _hostAlarmReadyAt - now, op, ReasonCooldown);
                return;
            }
            // Silencing an alarm is the reactive half and stays available; arming or disarming the
            // facility alarm is what the mainframe hack pays for.
            if (op != AlarmOpSilence && !HostIsMainframeHacked())
            {
                SendActionResult(senderClientId, ActionAlarm, success: false, 0f, op, ReasonNotHacked);
                return;
            }

            // The cooldown is burned whether or not the op lands: F-TABLET-10's whole point is that
            // SetAlarmServerRpc is RequireOwnership = false, so a refused request must still cost
            // the sender its rate limit.
            _hostAlarmReadyAt = now + FieldTabletCooldowns.AlarmSeconds;
            bool ok;
            try
            {
                // Review pass: this used to be `HostApplyAlarmOp(op);` followed by an
                // unconditional success result. The bridge swallowed a missing MainframeSupport
                // and every reflection failure, so the catch below was unreachable and the client
                // printed ALARM SET while the facility alarm never moved.
                ok = HostApplyAlarmOp(op);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[Field Tablet] alarm op failed: " + ex.Message);
                ok = false;
            }

            if (!ok)
            {
                Plugin.Log?.LogWarning(
                    "[Field Tablet] alarm op refused: no live MainframeSupport, or its alarm RPC did not resolve.");
            }

            SendActionResult(senderClientId, ActionAlarm, ok,
                ok ? FieldTabletCooldowns.AlarmSeconds : 0f, op, ok ? ReasonNone : ReasonRefused);
        }

        private static void OnLockdownRequest(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer)
                return;
            byte begin;
            try
            {
                reader.ReadValueSafe(out begin);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[Field Tablet] malformed lockdown request: " + ex.Message);
                return;
            }
            HandleLockdown(senderClientId, begin != 0);
        }

        private static void HandleLockdown(ulong senderClientId, bool begin)
        {
            byte action = begin ? ActionLockdownBegin : ActionLockdownEnd;
            if (!SenderHasFieldOperations(senderClientId))
            {
                SendActionResult(senderClientId, action, success: false, 0f, 0, ReasonNoTier);
                return;
            }
            float now = Time.unscaledTime;
            if (now < _hostLockdownReadyAt)
            {
                SendActionResult(senderClientId, action, success: false, _hostLockdownReadyAt - now, 0, ReasonCooldown);
                return;
            }
            if (!FieldTabletCooldowns.IsCompanyPresent())
            {
                SendActionResult(senderClientId, action, success: false, 0f, 0, ReasonNoCompany);
                return;
            }

            _hostLockdownReadyAt = now + FieldTabletCooldowns.LockdownSeconds;
            bool ok = HostTryLockdown(begin);
            SendActionResult(senderClientId, action, ok, FieldTabletCooldowns.LockdownSeconds, 0,
                ok ? ReasonNone : ReasonRefused);
        }

        // DISABLE TRAPS is retired (#806 S6a): an older client's request gets no reply and no sweep.
        // One warning per game session, so a stale build in the lobby is diagnosable.
        private static void OnRetiredTrapsDisableRequest(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer)
                return;
            if (_retiredTrapsRequestLogged)
                return;
            _retiredTrapsRequestLogged = true;
            Plugin.Log?.LogWarning(
                "[Field Tablet] dropped a retired DISABLE TRAPS request from client " + senderClientId
                + " (an older Y4NGZUpgrades build); further ones are dropped silently.");
        }

        // - Result feedback -

        // F-TABLET-4: `reason` is appended to the existing action/success/value/count payload
        // (append-only wire format - nothing before it moved or changed meaning).
        internal static void SendActionResult(ulong targetClientId, byte action, bool success, float value, int count, byte reason)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null)
                return;

            if (targetClientId == network.LocalClientId)
            {
                DispatchActionResult(action, success, value, count, reason);
                return;
            }

            CustomMessagingManager messaging = network.CustomMessagingManager;
            if (messaging == null)
                return;
            // action(1) + success(1) + value(4) + count(1) + reason(1)
            using (var writer = new FastBufferWriter(sizeof(byte) * 4 + sizeof(float), Allocator.Temp))
            {
                writer.WriteValueSafe(action);
                writer.WriteValueSafe(success ? (byte)1 : (byte)0);
                writer.WriteValueSafe(value);
                writer.WriteValueSafe((byte)Mathf.Clamp(count, 0, byte.MaxValue));
                writer.WriteValueSafe(reason);
                messaging.SendNamedMessage(MsgActionResult, targetClientId, writer);
            }
        }

        private static void OnActionResult(ulong senderClientId, FastBufferReader reader)
        {
            // Only the host replies, and a host routes its own results locally (SendActionResult),
            // so a result from anyone else is forged: it must not move a mirror or credit a stat.
            if (senderClientId != NetworkManager.ServerClientId)
                return;
            try
            {
                reader.ReadValueSafe(out byte action);
                reader.ReadValueSafe(out byte success);
                reader.ReadValueSafe(out float value);
                reader.ReadValueSafe(out byte count);
                byte reason = ReasonNone;
                if (reader.TryBeginRead(sizeof(byte)))
                    reader.ReadValue(out reason);
                DispatchActionResult(action, success != 0, value, count, reason);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug("[Field Tablet] malformed action result: " + ex.Message);
            }
        }

        // The aim-to-act codes belong to the device net; every other code to the screen runtime.
        private static void DispatchActionResult(byte action, bool success, float value, int count, byte reason)
        {
            if (action == ActionDeviceDisable || action == ActionDoorToggle)
                FieldTabletDeviceNet.OnActionResult(action, success, value, count, reason);
            else
                FieldTabletScreenRuntime.OnMainframeActionResult(action, success, value, count, reason);
        }

        // - Company calls (non-inlined behind FieldTabletCooldowns.IsCompanyPresent, the
        //   soft-dependency idiom: the reads below only JIT once the gate has said the CCTV
        //   plugin is loaded) -

        private static bool HostIsMainframeHacked()
        {
            return OptionalCctvBridge.IsMainframeHacked;
        }

        private static bool HostTryDisableCamera(int cameraId)
        {
            bool wasDisabled = OptionalCctvBridge.IsCameraDisabled(cameraId);
            if (wasDisabled)
                return false;

            bool providerAccepted = OptionalCctvBridge.TryDisableCamera(cameraId);
            bool isDisabled = OptionalCctvBridge.IsCameraDisabled(cameraId);
            return CctvStatisticsEventGuard.IsNewCameraDisable(
                wasDisabled,
                providerAccepted,
                isDisabled);
        }

        private static bool HostTryLockdown(bool begin)
        {
            return OptionalCctvBridge.TrySetLockdown(begin);
        }

        private static bool HostApplyAlarmOp(byte op)
        {
            return OptionalCctvBridge.ApplyAlarmOperation(op, AlarmOpSilence);
        }
    }
}
