using System;
using System.Collections;
using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;
using Y4NGZUpgrades.Effects;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    internal static partial class CourierDronePatch
    {
        [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.Crouch), new[] { typeof(bool) })]
        [HarmonyPrefix]
        private static bool PrePlayerCrouch(PlayerControllerB __instance, bool crouch)
        {
            if (!_manualControlActive || !crouch || !LocalPlayerCheck.IsLocal(__instance))
                return true;

            return false;
        }

        /// <summary>
        /// True only on the machine whose local player is piloting the drone. Every gameplay
        /// input gate reads this instead of saving input state: StopManualControl clears it on
        /// every teardown path, so there is no state to restore.
        /// </summary>
        internal static bool IsLocalInputCaptured => _manualControlActive;

        /// <summary>
        /// The capture covers the live local player only. Remote copies keep their owner's
        /// input, and a pilot who just died still needs Interact to switch the spectate target in
        /// the frame before the pilot tick tears the link down.
        /// </summary>
        internal static bool IsLocalInputCapturedFor(PlayerControllerB player)
        {
            return _manualControlActive && LocalPlayerCheck.IsLocal(player) && !player.isPlayerDead;
        }

        // Vanilla's input handlers never read disableMoveInput, so the pilot keys' shared
        // defaults (Space, Ctrl, E, LMB) also drove the parked body. Priority.First refuses the
        // press before any other prefix, so later ones that honour __runOriginal see it. HarmonyX
        // still runs every prefix after one returns false, which is why this mod's own prefixes
        // with side effects on these handlers check IsLocalInputCapturedFor themselves.
        [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.Jump_performed))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool PreJumpWhilePiloting(PlayerControllerB __instance)
        {
            return !IsLocalInputCapturedFor(__instance);
        }

        [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.Crouch_performed))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool PreCrouchInputWhilePiloting(PlayerControllerB __instance)
        {
            return !IsLocalInputCapturedFor(__instance);
        }

        [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.PerformEmote))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool PreEmoteWhilePiloting(PlayerControllerB __instance)
        {
            return !IsLocalInputCapturedFor(__instance);
        }

        [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.Interact_performed))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool PreInteractWhilePiloting(PlayerControllerB __instance)
        {
            return !IsLocalInputCapturedFor(__instance);
        }

        [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.ActivateItem_performed))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool PreActivateItemWhilePiloting(PlayerControllerB __instance)
        {
            return !IsLocalInputCapturedFor(__instance);
        }

        [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.ItemSecondaryUse_performed))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool PreItemSecondaryUseWhilePiloting(PlayerControllerB __instance)
        {
            return !IsLocalInputCapturedFor(__instance);
        }

        [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.ItemTertiaryUse_performed))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool PreItemTertiaryUseWhilePiloting(PlayerControllerB __instance)
        {
            return !IsLocalInputCapturedFor(__instance);
        }

        [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.Discard_performed))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool PreDiscardWhilePiloting(PlayerControllerB __instance)
        {
            return !IsLocalInputCapturedFor(__instance);
        }

        [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.InspectItem_performed))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool PreInspectItemWhilePiloting(PlayerControllerB __instance)
        {
            return !IsLocalInputCapturedFor(__instance);
        }

        [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.ScrollMouse_performed))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool PreScrollMouseWhilePiloting(PlayerControllerB __instance)
        {
            return !IsLocalInputCapturedFor(__instance);
        }

        [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.UseUtilitySlot_performed))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool PreUseUtilitySlotWhilePiloting(PlayerControllerB __instance)
        {
            return !IsLocalInputCapturedFor(__instance);
        }

        private static void TryStartManualControl(PlayerControllerB player)
        {
            if (player == null)
                return;
            if (_droneVisual == null || _droneDestroyedThisRound || _mode != DroneMode.ManualControl)
            {
                DisplayOwnerTip((int)player.playerClientId, "Drone link unavailable.", isWarning: true);
                return;
            }
            if (_manualControlActive)
                return;

            _manualControlActive = true;
            _manualControlCameraActivated = false;
            _manualControlPlayerId = (int)player.playerClientId;
            _manualDroneStartupUntil = 0f;
            _manualNextPoseSyncAt = 0f;
            InitializeManualAngles(player);
            SaveAndLockPlayerInput(player);
            SuppressManualPlayerPhysicalControls(player);
            FieldOperationsTabletPatch.TrySetPilotActionReadyHold(true);
            CreateManualCamera(player);
            ActivateManualCamera(player);
            DisplayOwnerTip((int)player.playerClientId, "Remote drone link active.", isWarning: false);
        }

        private static void TickManualControl(PlayerControllerB player)
        {
            // #782: Exit and Tablet Back share the Backspace default. While the tablet is out, its
            // pilot branch (FieldTabletScreenRuntime.HandleTabletInputs) is the one Exit read, so
            // a press acts once whichever Update postfix runs first.
            if (!FieldOperationsTabletPatch.IsTabletActive
                && Gui.UpgradeInput.WasPressed(Gui.Plugin.Keybinds?.DronePilotExit))
            {
                StopManualControl(resumeDrone: true, notifyOwner: false);
                return;
            }

            if (!CanContinueManualControl(player))
            {
                StopManualControl(resumeDrone: true, notifyOwner: false);
                return;
            }

            SaveAndLockPlayerInput(player);
            SuppressManualPlayerPhysicalControls(player);
            FieldOperationsTabletPatch.TrySetPilotActionReadyHold(true);
            if (!_manualControlCameraActivated)
                ActivateManualCamera(player);

            ApplyManualPlayerPresentation(player);
            SuppressManualPlayerPhysicalControls(player);
            // #782: the boot screen hides the feed, so nothing may steer, fire or lift under it;
            // the drone still takes its zero-input step so it holds its hover. Exit stays live above.
            bool booting = IsManualDroneBooting;
            if (!booting)
                UpdateManualLook();
            UpdateManualDroneMovement(player, acceptInput: !booting);
            UpdateManualCameraTransform();
            UpdateManualHud();
            if (!booting)
                HandleManualDroneActions(player);

            if (Time.time >= _manualNextPoseSyncAt)
            {
                _manualNextPoseSyncAt = Time.time + MANUAL_POSE_SYNC_INTERVAL;
                BroadcastManualPose(active: true);
            }
        }

        private static bool CanContinueManualControl(PlayerControllerB player)
        {
            return player != null
                && !player.isPlayerDead
                && !player.isTypingChat
                && !player.inTerminalMenu
                && (!player.inSpecialInteractAnimation || FieldOperationsTabletPatch.IsTabletActive)
                && (player.quickMenuManager == null || !player.quickMenuManager.isMenuOpen)
                && !_droneDestroyedThisRound
                && _droneVisual != null
                && _mode == DroneMode.ManualControl;
        }

        private static void InitializeManualAngles(PlayerControllerB player)
        {
            Transform basis = _droneVisual != null ? _droneVisual.transform : player?.transform;
            Vector3 forward = basis != null ? basis.forward : Vector3.forward;
            Vector3 flat = new Vector3(forward.x, 0f, forward.z);
            if (flat.sqrMagnitude <= 0.001f && player != null)
                flat = new Vector3(player.transform.forward.x, 0f, player.transform.forward.z);
            if (flat.sqrMagnitude <= 0.001f)
                flat = Vector3.forward;

            _manualYaw = Quaternion.LookRotation(flat.normalized, Vector3.up).eulerAngles.y;
            _manualPitch = 0f;
        }

        private static void SaveAndLockPlayerInput(PlayerControllerB player)
        {
            if (player == null)
                return;

            if (!_manualSavedInputState)
            {
                _restoreMoveInput = player.disableMoveInput;
                _restoreLookInput = player.disableLookInput;
                _restoreInteractInput = player.disableInteract;
                _restoreGameplayCameraEnabled = player.gameplayCamera == null || player.gameplayCamera.enabled;
                _manualSavedInputState = true;
            }

            player.disableMoveInput = true;
            player.disableLookInput = true;
            player.disableInteract = true;
            player.externalForceAutoFade = Vector3.zero;
        }

        private static void CreateManualCamera(PlayerControllerB player)
        {
            if (_manualCameraObject != null)
                UnityEngine.Object.Destroy(_manualCameraObject);

            Camera source = player != null && player.gameplayCamera != null ? player.gameplayCamera : Camera.main;
            _manualCameraObject = new GameObject("Y4NGZ_CourierDroneManualCamera");
            _manualCamera = _manualCameraObject.AddComponent<Camera>();
            if (source != null)
            {
                _manualCamera.fieldOfView = source.fieldOfView;
                _manualCamera.nearClipPlane = source.nearClipPlane;
                _manualCamera.farClipPlane = source.farClipPlane;
                _manualCamera.cullingMask = source.cullingMask;
                _manualCamera.clearFlags = source.clearFlags;
                _manualCamera.backgroundColor = source.backgroundColor;
                _manualCamera.allowHDR = source.allowHDR;
                _manualCamera.allowMSAA = source.allowMSAA;
                _manualCamera.depth = source.depth + 1f;
            }
            else
            {
                _manualCamera.fieldOfView = 66f;
                _manualCamera.nearClipPlane = 0.03f;
                _manualCamera.farClipPlane = 1000f;
            }

            _manualCamera.enabled = false;
            _manualCamera.targetTexture = null;
            UpdateManualCameraTransform();
        }

        private static void ActivateManualCamera(PlayerControllerB player)
        {
            if (_manualCamera == null)
                CreateManualCamera(player);

            ApplyManualPlayerPresentation(player);
            _manualDroneStartupUntil = Time.unscaledTime + MANUAL_DRONE_BOOT_SCREEN_SECONDS;
            CreateManualHud();
            UpdateManualCameraTransform();
            if (player != null && player.gameplayCamera != null)
                player.gameplayCamera.enabled = false;
            if (_manualCamera != null)
            {
                _manualCamera.targetTexture = null;
                _manualCamera.enabled = true;
            }

            ActivateManualAudioListener(player);
            _manualControlCameraActivated = true;
            BroadcastManualPose(active: true);
        }

        /// <summary>
        /// F-DRONE-11: disabling the gameplay Camera left the AudioListener riding on the player, so
        /// a pilot 30 m away still heard the world from their own body. Unity allows exactly one
        /// active listener, so the player's is disabled (not destroyed) while the drone camera owns
        /// one, and restored verbatim on exit.
        /// </summary>
        private static void ActivateManualAudioListener(PlayerControllerB player)
        {
            if (_manualCameraObject == null)
                return;

            if (_savedAudioListener == null)
            {
                AudioListener listener = player != null && player.gameplayCamera != null
                    ? player.gameplayCamera.GetComponent<AudioListener>()
                    : null;
                if (listener == null)
                    listener = UnityEngine.Object.FindFirstObjectByType<AudioListener>();

                if (listener != null && listener.gameObject != _manualCameraObject)
                {
                    _savedAudioListener = listener;
                    _savedAudioListenerEnabled = listener.enabled;
                    listener.enabled = false;
                }
            }

            if (_manualAudioListener == null)
            {
                AudioListener existing = _manualCameraObject.GetComponent<AudioListener>();
                _manualAudioListener = existing != null ? existing : _manualCameraObject.AddComponent<AudioListener>();
            }

            _manualAudioListener.enabled = true;
        }

        private static void RestoreAudioListener()
        {
            if (_manualAudioListener != null)
            {
                UnityEngine.Object.Destroy(_manualAudioListener);
                _manualAudioListener = null;
            }

            if (_savedAudioListener != null)
            {
                _savedAudioListener.enabled = _savedAudioListenerEnabled;
                _savedAudioListener = null;
            }
        }

        private static void SuppressManualPlayerPhysicalControls(PlayerControllerB player)
        {
            if (player == null)
                return;

            player.disableMoveInput = true;
            player.disableLookInput = true;
            player.disableInteract = true;
            player.externalForceAutoFade = Vector3.zero;
            // #782: vanilla polls Sprint in Update (no Sprint_performed to prefix), and with
            // toggleSprint a press flips inputHoldingSprint even while move input is disabled.
            // This runs after vanilla Update, so a toggle never survives a piloted frame.
            player.isSprinting = false;
            player.inputHoldingSprint = false;
            try
            {
                if (player.isCrouching)
                    player.Crouch(crouch: false);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"Courier Drone manual crouch suppression skipped: {ex.Message}");
            }

            if (player.playerBodyAnimator != null)
            {
                player.playerBodyAnimator.SetBool("crouching", false);
                player.playerBodyAnimator.SetBool("Walking", false);
                player.playerBodyAnimator.SetBool("Sprinting", false);
                player.playerBodyAnimator.SetBool("Sideways", false);
            }
        }

        private static void ApplyManualPlayerPresentation(PlayerControllerB player)
        {
            if (player == null)
                return;

            FieldOperationsTabletPatch.ReleaseLocalThirdPersonPresentationForDrone();
            SaveManualPlayerPresentation(player);

            SetOriginalPlayerRenderersForDroneView(player);
            player.localArmsMatchCamera = false;

            if (player.playerBodyAnimator != null)
            {
                player.playerBodyAnimator.SetBool("Walking", false);
                player.playerBodyAnimator.SetBool("Sprinting", false);
                player.playerBodyAnimator.SetBool("Sideways", false);
                player.playerBodyAnimator.SetBool("Grab", true);
                player.playerBodyAnimator.SetBool("GrabValidated", true);
            }

        }

        private static void SaveManualPlayerPresentation(PlayerControllerB player)
        {
            if (_manualSavedPresentationState || player == null)
                return;

            _manualSavedPresentationState = true;
            _restoreBodyModelEnabled = player.thisPlayerModel != null && player.thisPlayerModel.enabled;
            _restoreBodyModelLod1Enabled = player.thisPlayerModelLOD1 != null && player.thisPlayerModelLOD1.enabled;
            _restoreBodyModelLod2Enabled = player.thisPlayerModelLOD2 != null && player.thisPlayerModelLOD2.enabled;
            _restoreBodyModelArmsEnabled = player.thisPlayerModelArms != null && player.thisPlayerModelArms.enabled;
            _restoreBodyShadowMode = player.thisPlayerModel != null ? player.thisPlayerModel.shadowCastingMode : UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
            _restoreBodyLod1ShadowMode = player.thisPlayerModelLOD1 != null ? player.thisPlayerModelLOD1.shadowCastingMode : UnityEngine.Rendering.ShadowCastingMode.Off;
            _restoreBodyLod2ShadowMode = player.thisPlayerModelLOD2 != null ? player.thisPlayerModelLOD2.shadowCastingMode : UnityEngine.Rendering.ShadowCastingMode.Off;
            _restoreLocalArmsMatchCamera = player.localArmsMatchCamera;
            ManualRendererStates.Clear();
            Renderer[] renderers = GetCachedRenderers(player.gameObject, ref _manualPlayerRendererCacheRoot, ref _manualPlayerRendererCache);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null)
                    continue;

                ManualRendererStates.Add(new RendererPresentationState(renderer, renderer.enabled, renderer.shadowCastingMode, renderer.gameObject.layer));
            }

            if (player.playerBodyAnimator != null)
            {
                _restoreAnimatorGrab = player.playerBodyAnimator.GetBool("Grab");
                _restoreAnimatorGrabValidated = player.playerBodyAnimator.GetBool("GrabValidated");
                _manualSavedAnimatorFlags = true;
            }
        }

        private static void RestoreManualPlayerPresentation()
        {
            PlayerControllerB player = ResolvePlayer(_manualControlPlayerId)
                ?? GameNetworkManager.Instance?.localPlayerController
                ?? StartOfRound.Instance?.localPlayerController;

            if (player == null || !_manualSavedPresentationState)
            {
                ManualRendererStates.Clear();
                _manualSavedPresentationState = false;
                return;
            }

            // #782: a player who died mid-link keeps vanilla's death presentation: KillPlayer's
            // DisablePlayerModel turned every SkinnedMeshRenderer off, and Update's camera-disable
            // branch set the body's shadow to On. Layers, the other shadow modes and non-skinned
            // renderers are this link's own overrides, so they are restored either way; left
            // alone they would outlive the revive.
            bool dead = player.isPlayerDead;
            for (int i = 0; i < ManualRendererStates.Count; i++)
            {
                RendererPresentationState state = ManualRendererStates[i];
                Renderer renderer = state.Renderer;
                if (renderer == null)
                    continue;

                if (!dead || !(renderer is SkinnedMeshRenderer))
                    renderer.enabled = state.Enabled;
                if (!dead || renderer != player.thisPlayerModel)
                    renderer.shadowCastingMode = state.ShadowCastingMode;
                renderer.gameObject.layer = state.Layer;
            }
            ManualRendererStates.Clear();

            if (!dead)
            {
                SetSkinnedRenderer(player.thisPlayerModel, _restoreBodyModelEnabled, _restoreBodyShadowMode);
                SetSkinnedRenderer(player.thisPlayerModelLOD1, _restoreBodyModelLod1Enabled, _restoreBodyLod1ShadowMode);
                SetSkinnedRenderer(player.thisPlayerModelLOD2, _restoreBodyModelLod2Enabled, _restoreBodyLod2ShadowMode);
                SetSkinnedRenderer(player.thisPlayerModelArms, _restoreBodyModelArmsEnabled, UnityEngine.Rendering.ShadowCastingMode.Off);
            }
            player.localArmsMatchCamera = _restoreLocalArmsMatchCamera;

            if (player.playerBodyAnimator != null)
            {
                if (_manualSavedAnimatorFlags)
                {
                    player.playerBodyAnimator.SetBool("Grab", _restoreAnimatorGrab);
                    player.playerBodyAnimator.SetBool("GrabValidated", _restoreAnimatorGrabValidated);
                }
                player.playerBodyAnimator.SetBool("cancelHolding", false);
            }

            _manualSavedPresentationState = false;
            _manualSavedAnimatorFlags = false;
        }

        private static void SetSkinnedRenderer(SkinnedMeshRenderer renderer, bool enabled, UnityEngine.Rendering.ShadowCastingMode shadowMode)
        {
            if (renderer == null)
                return;

            renderer.enabled = enabled;
            renderer.shadowCastingMode = shadowMode;
        }

        private static void SetOriginalPlayerRenderersForDroneView(PlayerControllerB player)
        {
            if (player == null)
                return;

            int defaultLayer = LayerMask.NameToLayer("Default");
            if (defaultLayer < 0)
                defaultLayer = 0;

            for (int i = 0; i < ManualRendererStates.Count; i++)
            {
                Renderer renderer = ManualRendererStates[i].Renderer;
                if (renderer == null)
                    continue;

                bool firstPersonArms = IsFirstPersonArmsRenderer(player, renderer);
                bool mainBody = player.thisPlayerModel != null && renderer == player.thisPlayerModel;
                bool bodyLod = (player.thisPlayerModelLOD1 != null && renderer == player.thisPlayerModelLOD1)
                    || (player.thisPlayerModelLOD2 != null && renderer == player.thisPlayerModelLOD2);

                if (IsDroneTabletRenderer(renderer))
                {
                    renderer.enabled = true;
                    renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                    renderer.gameObject.layer = defaultLayer;
                    continue;
                }

                if (firstPersonArms)
                {
                    renderer.enabled = false;
                    renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    continue;
                }

                if (mainBody)
                {
                    renderer.enabled = true;
                    renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                    renderer.gameObject.layer = defaultLayer;
                    continue;
                }

                if (bodyLod)
                {
                    renderer.enabled = false;
                    renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    continue;
                }

                renderer.enabled = false;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }

            SetSkinnedRenderer(player.thisPlayerModel, true, UnityEngine.Rendering.ShadowCastingMode.On);
            SetSkinnedRenderer(player.thisPlayerModelLOD1, false, UnityEngine.Rendering.ShadowCastingMode.Off);
            SetSkinnedRenderer(player.thisPlayerModelLOD2, false, UnityEngine.Rendering.ShadowCastingMode.Off);
            SetSkinnedRenderer(player.thisPlayerModelArms, false, UnityEngine.Rendering.ShadowCastingMode.Off);
            SetFirstPersonArmsRenderersVisible(player, visible: false);
        }

        private static bool IsFirstPersonArmsRenderer(PlayerControllerB player, Renderer renderer)
        {
            if (renderer == null)
                return false;
            if (player != null && player.thisPlayerModelArms != null && renderer == player.thisPlayerModelArms)
                return true;

            Transform current = renderer.transform;
            Transform stop = player != null ? player.transform : null;
            while (current != null && current != stop)
            {
                string name = current.name;
                if (!string.IsNullOrEmpty(name) &&
                    (name.IndexOf("ScavengerModelArmsOnly", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     name.IndexOf("ArmsOnly", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    return true;
                }

                current = current.parent;
            }

            return false;
        }

        private static void SetFirstPersonArmsRenderersVisible(PlayerControllerB player, bool visible)
        {
            if (player == null)
                return;

            for (int i = 0; i < ManualRendererStates.Count; i++)
            {
                Renderer renderer = ManualRendererStates[i].Renderer;
                if (!IsFirstPersonArmsRenderer(player, renderer))
                    continue;

                renderer.enabled = visible;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }

        private static bool IsDroneTabletRenderer(Renderer renderer)
        {
            if (renderer == null)
                return false;

            Transform current = renderer.transform;
            while (current != null)
            {
                string name = current.name ?? string.Empty;
                if (name.IndexOf("Y4NGZ_DroneTablet", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Y4NGZ_FPSTabletProp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Tablet_01", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
                current = current.parent;
            }
            return false;
        }

        private static Renderer[] GetCachedDroneRenderers()
        {
            return GetCachedRenderers(_droneVisual, ref _droneRendererCacheRoot, ref _droneRendererCache);
        }

        private static Renderer[] GetCachedRenderers(GameObject root, ref GameObject cacheRoot, ref Renderer[] cache)
        {
            if (root == null)
                return Array.Empty<Renderer>();

            if (cacheRoot != root || cache == null)
            {
                cacheRoot = root;
                cache = root.GetComponentsInChildren<Renderer>(includeInactive: true);
            }

            return cache;
        }

        private static void ClearDroneRendererCache()
        {
            _droneRendererCacheRoot = null;
            _droneRendererCache = null;
            _droneForwardExtent = -1f;
            _carryAnchorCacheRoot = null;
            _carryAnchorCache = null;
            _gunMuzzleCacheRoot = null;
            _gunMuzzleCache = null;
            _gunMuzzleControllerCache = null;
        }

        /// <summary>
        /// #782: the drone turns at vanilla's rate for the player's own Look Sensitivity and Invert
        /// Y settings (PlayerControllerB.PlayerLookInput). Vanilla's flipCamera negation of x is
        /// deliberately not copied: it compensates for HUDManager mirroring the player screen, and
        /// the drone camera renders straight to the display, unmirrored.
        /// </summary>
        private static void UpdateManualLook()
        {
            Vector2 delta = Gui.UpgradeInput.ReadVanillaVector2("Look");
            IngamePlayerSettings.Settings settings = IngamePlayerSettings.Instance?.settings;
            int sensitivity = settings != null ? settings.lookSensitivity : VANILLA_DEFAULT_LOOK_SENSITIVITY;
            delta *= VANILLA_LOOK_INPUT_SCALE * sensitivity;
            if (settings != null && settings.invertYAxis)
                delta.y = -delta.y;

            _manualYaw += delta.x;
            _manualPitch = Mathf.Clamp(_manualPitch - delta.y, -38f, 42f);
        }

        /// <summary>
        /// Moves the drone by the pilot's input, then clamps it to the hover band and the ship.
        /// With <paramref name="acceptInput"/> false (the boot screen) the input is zero, so only
        /// the clamp, the heading settle and the carried items run.
        /// </summary>
        private static void UpdateManualDroneMovement(PlayerControllerB player, bool acceptInput)
        {
            if (_droneVisual == null || Time.time < _manualPickupLockedUntil)
                return;

            Vector2 move = acceptInput ? Gui.UpgradeInput.ReadVanillaVector2("Move") : Vector2.zero;
            float x = move.x;
            float z = move.y;
            float y = 0f;
            if (acceptInput)
            {
                if (Gui.UpgradeInput.IsPressed(Gui.Plugin.Keybinds?.DronePilotAscend)) y += 1f;
                if (Gui.UpgradeInput.IsPressed(Gui.Plugin.Keybinds?.DronePilotDescend)) y -= 1f;
            }

            Quaternion yawRotation = Quaternion.Euler(0f, _manualYaw, 0f);
            Vector3 horizontal = yawRotation * new Vector3(x, 0f, z);
            if (horizontal.sqrMagnitude > 1f)
                horizontal.Normalize();

            Vector3 previous = _droneVisual.transform.position;
            Vector3 desired = previous
                + horizontal * (MANUAL_MOVE_SPEED * Time.deltaTime)
                + Vector3.up * (y * MANUAL_VERTICAL_SPEED * Time.deltaTime);

            desired = ClampManualDronePosition(previous, desired, player);
            _droneVisual.transform.position = desired;
            _droneGroundPosition = ResolveManualGroundPosition(desired);
            if (player != null)
                _droneIsInside = player.isInsideFactory;

            Quaternion desiredRotation = Quaternion.Euler(0f, _manualYaw, 0f);
            _droneVisual.transform.rotation = Quaternion.Slerp(_droneVisual.transform.rotation, desiredRotation, Mathf.Clamp01(Time.deltaTime * VISUAL_TURN_SPEED));
            UpdateCarriedItemTransforms();
        }

        private static Vector3 ClampManualDronePosition(Vector3 current, Vector3 requested, PlayerControllerB player)
        {
            Vector3 desired = requested;
            int mask = StartOfRound.Instance != null ? StartOfRound.Instance.collidersAndRoomMaskAndDefault : ~0;
            Vector3 delta = desired - current;
            float distance = delta.magnitude;
            if (distance > 0.001f && Physics.SphereCast(current, MANUAL_COLLISION_RADIUS, delta.normalized, out RaycastHit hit, distance + 0.05f, mask, QueryTriggerInteraction.Ignore))
                desired = current + delta.normalized * Mathf.Max(0f, hit.distance - 0.08f);

            float groundY = _droneGroundPosition != Vector3.zero
                ? _droneGroundPosition.y
                : player != null && player.transform != null
                    ? player.transform.position.y
                    : desired.y;
            Vector3 probe = desired + Vector3.up * 2.25f;
            if (Physics.Raycast(probe, Vector3.down, out RaycastHit groundHit, 9f, mask, QueryTriggerInteraction.Ignore))
                groundY = groundHit.point.y;

            desired.y = Mathf.Clamp(desired.y, groundY + MANUAL_MIN_GROUND_HEIGHT, groundY + MANUAL_MAX_GROUND_HEIGHT);

            StartOfRound round = StartOfRound.Instance;
            if (player != null && IsPlayerInShip(player) && round != null && round.shipInnerRoomBounds != null)
            {
                Bounds bounds = round.shipInnerRoomBounds.bounds;
                desired.x = ClampInsideBounds(desired.x, bounds.min.x, bounds.max.x, SHIP_DRONE_EDGE_MARGIN);
                desired.z = ClampInsideBounds(desired.z, bounds.min.z, bounds.max.z, SHIP_DRONE_EDGE_MARGIN);
                desired.y = Mathf.Clamp(desired.y, bounds.min.y + MANUAL_MIN_GROUND_HEIGHT, bounds.max.y - 0.35f);
            }

            return desired;
        }

        private static Vector3 ResolveManualGroundPosition(Vector3 dronePosition)
        {
            int mask = StartOfRound.Instance != null ? StartOfRound.Instance.collidersAndRoomMaskAndDefault : ~0;
            if (Physics.Raycast(dronePosition + Vector3.up * 0.8f, Vector3.down, out RaycastHit hit, 8f, mask, QueryTriggerInteraction.Ignore))
                return hit.point + Vector3.up * 0.05f;

            return _droneGroundPosition != Vector3.zero ? _droneGroundPosition : Vector3.zero;
        }

        private static void UpdateManualCameraTransform()
        {
            if (_manualCamera == null || _droneVisual == null)
                return;

            Quaternion rotation = Quaternion.Euler(_manualPitch, _manualYaw, 0f);
            Vector3 yawForward = Quaternion.Euler(0f, _manualYaw, 0f) * Vector3.forward;
            Vector3 cameraPosition = CalculateManualCameraPosition(_droneVisual.transform.position, yawForward);
            _manualCamera.nearClipPlane = 0.045f;
            _manualCamera.transform.position = cameraPosition;
            _manualCamera.transform.rotation = rotation;
        }

        private static Vector3 CalculateManualCameraPosition(Vector3 dronePosition, Vector3 yawForwardInput)
        {
            Vector3 yawForward = yawForwardInput;
            if (yawForward.sqrMagnitude <= 0.001f)
                yawForward = Vector3.forward;
            yawForward.Normalize();

            // F-DRONE-9: the nose offset used to be re-measured from a fresh Vector3[8] per renderer
            // per frame while piloting. The mesh does not change while the drone lives, so measure it
            // once per drone (the cache is dropped alongside the renderer cache).
            if (_droneForwardExtent < 0f)
                _droneForwardExtent = CalculateDroneForwardExtent(dronePosition, yawForward);

            return dronePosition + yawForward * _droneForwardExtent + Vector3.up * 0.11f;
        }

        private static float CalculateDroneForwardExtent(Vector3 dronePosition, Vector3 yawForward)
        {
            Renderer[] renderers = GetCachedDroneRenderers();
            if (renderers == null || renderers.Length == 0)
                return 0.62f;

            Vector3 direction = yawForward;
            float furthest = 0f;
            bool measured = false;
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null || !renderer.enabled)
                    continue;

                // max over the eight AABB corners of dot(corner, direction), without building them.
                Bounds bounds = renderer.bounds;
                Vector3 extents = bounds.extents;
                Vector3 centerOffset = bounds.center - dronePosition;
                Vector3 absExtentProjection = new Vector3(
                    Mathf.Abs(extents.x * direction.x),
                    Mathf.Abs(extents.y * direction.y),
                    Mathf.Abs(extents.z * direction.z));
                float reach = Vector3.Dot(centerOffset, direction)
                    + absExtentProjection.x + absExtentProjection.y + absExtentProjection.z;
                furthest = Mathf.Max(furthest, reach);
                measured = true;
            }

            return measured ? Mathf.Clamp(furthest + MANUAL_CAMERA_CLEARANCE, 0.68f, 1.75f) : 0.62f;
        }

        // #782: how long a host-side flame refusal (owner, unavailable) stays on the HUD's flame cue.
        private const float MANUAL_FLAME_REFUSAL_SECONDS = 1.5f;

        private enum ManualFlameStatus
        {
            None,
            NeedsRank,
            NotOwner,
            Unavailable,
            // Host or solo: the real cooldown, in tenths of a second.
            Cooldown,
            // Client: the host sends no reply, so this estimate (whole seconds) is all there is.
            Recharging
        }

        private static ManualFlameStatus _manualFlameRefusal;
        private static float _manualFlameRefusalUntil;
        private static float _manualFlameEstimatedReadyAt;

        private static ManualFlameStatus ResolveManualFlameStatus(out int value)
        {
            value = 0;
            if (CourierDroneUpgrade.GetTier() < 3)
                return ManualFlameStatus.NeedsRank;

            float now = Time.time;
            if (now < _manualFlameRefusalUntil)
                return _manualFlameRefusal;

            if (IsManualFireHandledLocally())
            {
                if (now >= _nextFlameAt)
                    return ManualFlameStatus.None;
                value = Mathf.CeilToInt((_nextFlameAt - now) * 10f);
                return ManualFlameStatus.Cooldown;
            }

            if (now >= _manualFlameEstimatedReadyAt)
                return ManualFlameStatus.None;
            value = Mathf.CeilToInt(_manualFlameEstimatedReadyAt - now);
            return ManualFlameStatus.Recharging;
        }

        /// <summary>
        /// Where the pilot's flame is decided: here on the host or in solo, by the host for a client.
        /// </summary>
        private static bool IsManualFireHandledLocally()
        {
            NetworkManager network = NetworkManager.Singleton;
            return network == null || !network.IsClient || network.IsServer;
        }

        /// <summary>
        /// HandleManualFireRequest logs the refusal reason ([Y4NGZ.Drone] manual-flame refused) but only
        /// returns false, so the HUD status is read back from the state it checked. A refusal by the
        /// cooldown alone needs nothing: the countdown is already shown.
        /// </summary>
        private static void NoteManualFlameRefused(int playerId)
        {
            if (playerId != _ownerPlayerId)
                _manualFlameRefusal = ManualFlameStatus.NotOwner;
            else if (GetManualCombatBlockReason() != null)
                _manualFlameRefusal = ManualFlameStatus.Unavailable;
            else
                return;

            _manualFlameRefusalUntil = Time.time + MANUAL_FLAME_REFUSAL_SECONDS;
        }

        /// <summary>
        /// A client's request gets no reply, so the HUD estimates the host's cooldown from this
        /// machine's Flame Cooldown setting. A press during a running estimate was most likely
        /// refused by the host, so it does not restart the estimate; it is still sent.
        /// </summary>
        private static void NoteManualFlameRequestSent()
        {
            if (Time.time >= _manualFlameEstimatedReadyAt)
                _manualFlameEstimatedReadyAt = Time.time + Plugin.GetDroneFlameCooldownSeconds();
        }

        // The 1 s boot screen is up: it covers the feed, and the pilot tick reads no input under it.
        private static bool IsManualDroneBooting =>
            _manualControlCameraActivated && Time.unscaledTime < _manualDroneStartupUntil;
    }
}
