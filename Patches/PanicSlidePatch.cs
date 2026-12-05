using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using Y4NGZInteractions.InteractionAnimationApi;
using Y4NGZUpgrades.Effects;
using Y4NGZUpgrades.Upgrades;

#pragma warning disable Harmony003

namespace Y4NGZUpgrades.Patches
{
    [HarmonyPatch]
    internal static class PanicSlidePatch
    {
        private const string MSG_SLIDE_START = "Y4NGZ_SlideStart";
        private const string MSG_SLIDE_STOP = "Y4NGZ_SlideStop";
        private const float MOVEMENT_LOOK_YAW_DEGREES_PER_SECOND = 300f;
        private const float MOVEMENT_LOOK_PITCH_DEGREES_PER_SECOND = 220f;
        private const float REMOTE_SLIDE_GROUND_RAY_START_METERS = 1.5f;
        private const float REMOTE_SLIDE_GROUND_RAY_DISTANCE_METERS = 4f;
        // Base, UpperBodyEmotes, EmotesNoArms, HoldingItemsRightHand, HoldingItemsBothHands, SpecialAnimations.
        private const int VANILLA_PLAYER_ANIMATOR_LAYERS = 6;

        private enum SlideState
        {
            None,
            Sliding,
            Exiting,
        }

        private struct RendererPresentationState
        {
            internal Renderer Renderer;
            internal PresentationRestoreTarget<int> ShadowMode;
            internal PresentationRestoreTarget<int> Layer;

            internal RendererPresentationState(Renderer renderer)
            {
                Renderer = renderer;
                ShadowMode = new PresentationRestoreTarget<int>(
                    renderer != null ? (int)renderer.shadowCastingMode : (int)ShadowCastingMode.Off,
                    PresentationRestoreRule.LastOutsideWrite);
                Layer = new PresentationRestoreTarget<int>(
                    renderer != null && renderer.gameObject != null ? renderer.gameObject.layer : 0,
                    PresentationRestoreRule.LastOutsideWrite);
            }
        }

        private static float _cooldownEnd;
        private static readonly Dictionary<ulong, RemoteSlideTerrainPresentation> RemoteSlidePresentations =
            new Dictionary<ulong, RemoteSlideTerrainPresentation>();

        private static SlideState _localSlideState;
        private static PlayerControllerB _localSlidePlayer;
        private static Vector3 _slideDirection;
        private static float _slideStartedAt;
        private static float _slideExitStartedAt;
        private static float _airborneSeconds;
        private static bool _stopSent;
        private static bool _slideForcedCrouch;

        private static PlayerControllerB _lookLimitedPlayer;
        private static bool _lookLimiterInitialized;
        private static float _lastLimitedBodyYaw;
        private static float _lastLimitedCameraPitch;

        private static Transform _cameraOffsetTransform;
        private static Vector3 _cameraBaseLocalPosition;
        private static float _cameraAppliedOffset;
        private static bool _cameraOffsetApplied;
        private static bool _cameraRotationApplied;

        private static PlayerControllerB _armsPresentationPlayer;
        private static FirstPersonArmsOwner _armsPresentationOwner;
        // Put back when a slide or mantle ends; the tablet hold restores nothing.
        private static PresentationRestoreTarget<bool> _armsRendererEnabled;
        private static PresentationRestoreTarget<bool> _localArmsMatchCamera;
        private static bool _armsRenderHookSubscribed;
        // Vanilla gameplay-camera local position, captured at spawn BEFORE First-Person View's
        // first Tick moves the camera. FPV keeps its own copy of the same baseline; during a
        // movement session we re-anchor the camera to this so dip/roll compose from the vanilla
        // baseline with or without FPV.
        private static bool _vanillaCameraBaseCaptured;
        private static Vector3 _vanillaCameraBaseLocal;

        private static PlayerControllerB _presentationPlayer;
        private static RendererPresentationState _playerModelPresentation;
        private static RendererPresentationState _playerModelLod1Presentation;
        private static RendererPresentationState _playerModelLod2Presentation;
        private static bool _presentationLayerRedirectActive;
        private static int _presentationVisibleLayer = -1;
        private static bool _presentationSaved;

        // F-ESCAPE-9: throttle for the "why did nothing happen" feedback tip.
        private const float SLIDE_FAILURE_TIP_THROTTLE_SECONDS = 4f;
        private static float _nextSlideFailureTipAt;
        // F-ESCAPE-3: one HUD tip per round when the authored movement clip is unavailable.
        private static bool _movementAnimationTipShown;

        [HarmonyPatch(typeof(PlayerControllerB), "ConnectClientToPlayerObject")]
        [HarmonyPostfix]
        private static void PostConnectClientToPlayerObject()
        {
            // Before First-Person View's first local LateUpdate, so its tablet steer is in place
            // for every frame it runs. Never let an install failure touch the connect postfix.
            try
            {
                SlideAnimationBridge.EnsureFirstPersonViewBodyArmSteer();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[Field Tablet] First-Person View body-arm steer install aborted: {ex.Message}");
            }

            // One-time JIT warm-up of the Escape Artist paths while the lobby loads, before the
            // first slide. Never let a prewarm failure touch the connect postfix.
            try
            {
                EscapeArtistJitPrewarm.RunOnce();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[Escape Artist] JIT prewarm aborted: {ex.Message}");
            }
        }

        // Per-round reset, dispatched by RoundLifecycle.RoundStarted.
        internal static void OnRoundStarted()
        {
            _cooldownEnd = 0f;
            _nextSlideFailureTipAt = 0f;
            // The HUD tip for a slide without its animation may fire again, and a movement pack that
            // failed to register or preload gets a fresh attempt.
            _movementAnimationTipShown = false;
            MovementPlayerAnimationRuntimeAssets.RetryRegistration();
            ForceEndLocalSlide("start-game", MovementEndPath.RoundReset, sendStop: false);
            SlideAnimationBridge.EndAll(MovementEndPath.RoundReset);
            ClearRemoteSlideTerrainPresentations("start-game");
        }

        internal static void OnEndOfGame()
        {
            ForceEndLocalSlide("end-of-game", MovementEndPath.RoundReset, sendStop: true);
            SlideAnimationBridge.EndAll(MovementEndPath.RoundReset);
            ClearRemoteSlideTerrainPresentations("end-of-game");
        }

        [HarmonyPatch(typeof(PlayerControllerB), "ConnectClientToPlayerObject")]
        [HarmonyPostfix]
        private static void PostConnectCaptureCameraBase(PlayerControllerB __instance)
        {
            if (!LocalPlayerCheck.IsLocal(__instance) || __instance.gameplayCamera == null)
                return;

            // This runs before any LateUpdate, so the camera local position is still vanilla.
            _vanillaCameraBaseLocal = __instance.gameplayCamera.transform.localPosition;
            _vanillaCameraBaseCaptured = true;
        }

        internal static void TickLocalPlayer(PlayerControllerB player)
        {
            if (!LocalPlayerCheck.IsLocal(player))
                return;

            UpdateLocalSlide(player);
            SlideAnimationBridge.Tick();
        }

        // Priority -100: run after First-Person View's priority-0 LateUpdate postfix so the slide
        // camera treatment and the first-person arms presentation (slide, mantle or tablet hold) are
        // the frame's final writes (see LedgeMantlePatch).
        [HarmonyPatch(typeof(PlayerControllerB), "LateUpdate")]
        [HarmonyPostfix]
        [HarmonyPriority(-100)]
        private static void PostPlayerLateUpdate(PlayerControllerB __instance)
        {
            // #701 S12a latency probe: first-pose lines for slide/mantle sessions and the air-jump
            // pose tracker, for every player.
            if (EscapeArtistLatencyProbe.Enabled)
            {
                SlideAnimationBridge.ProbeLateUpdate(__instance);
                EscapeArtistLatencyProbe.LateUpdate(__instance);
            }

            if (__instance == null)
                return;

            if (!LocalPlayerCheck.IsLocal(__instance))
            {
                ApplyRemoteSlideTerrainConformance(__instance);
                return;
            }

            if (__instance == _localSlidePlayer && _localSlideState != SlideState.None)
            {
                ReapplyFirstPersonMovementPresentation(__instance);
                ApplySlideCameraTreatment(__instance);
                ApplyMovementLookLimit(__instance);
                return;
            }

            SetTabletArmsHold(
                __instance,
                FieldOperationsTabletPatch.WantsFirstPersonArmsHold(__instance),
                "hold conditions ended");
        }

        // Vanilla sends one changed body-animator layer state per tick, and observers cross-fade into
        // it. While the local player's slide or mantle session runs, its movement layers' states exist
        // only in this client's movement controller, so they count as already sent: vanilla keeps
        // sending its own layers and never one an observer cannot play. Priority.Low runs this after
        // the interaction library's prefix, which pads the same lists; padding here as well keeps
        // either order safe.
        [HarmonyPatch(typeof(PlayerControllerB), "UpdatePlayerAnimationsToOtherClients")]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Low)]
        private static void PreUpdatePlayerAnimationsToOtherClients(
            PlayerControllerB __instance,
            ref List<int> ___currentAnimationStateHash,
            ref List<int> ___previousAnimationStateHash)
        {
            Animator animator = __instance != null ? __instance.playerBodyAnimator : null;
            if (animator == null)
                return;

            int layerCount = animator.layerCount;
            PadAnimationStateHashes(ref ___currentAnimationStateHash, layerCount);
            PadAnimationStateHashes(ref ___previousAnimationStateHash, layerCount);
            if (!LocalPlayerCheck.IsLocal(__instance) || !SlideAnimationBridge.HasSession(__instance))
                return;

            SlideAnimationBridge.GetMovementLayers(__instance, out int fullBody, out int firstPersonArms, out int localBody);
            MarkLayerStateSent(animator, ___previousAnimationStateHash, fullBody);
            MarkLayerStateSent(animator, ___previousAnimationStateHash, firstPersonArms);
            MarkLayerStateSent(animator, ___previousAnimationStateHash, localBody);
        }

        private static void PadAnimationStateHashes(ref List<int> hashes, int layerCount)
        {
            if (hashes == null)
                hashes = new List<int>(layerCount);
            while (hashes.Count < layerCount)
                hashes.Add(0);
        }

        // The movement controller keeps vanilla's six layers first; an index below them is never a
        // movement layer.
        private static void MarkLayerStateSent(Animator animator, List<int> previousHashes, int layer)
        {
            if (layer < VANILLA_PLAYER_ANIMATOR_LAYERS || layer >= previousHashes.Count)
                return;

            previousHashes[layer] = animator.GetCurrentAnimatorStateInfo(layer).fullPathHash;
        }

        [HarmonyPatch(typeof(PlayerControllerB), "Crouch_performed")]
        [HarmonyPrefix]
        private static bool PreCrouchPerformed(PlayerControllerB __instance, InputAction.CallbackContext context)
        {
            // The drone pilot owns this press (Descend). The capture prefix already refused
            // vanilla's crouch, but HarmonyX still runs this one: no slide start or exit.
            if (CourierDronePatch.IsLocalInputCapturedFor(__instance))
                return false;

            if (!context.performed)
                return true;

            if (LocalPlayerCheck.IsLocal(__instance) && IsLocalSlideActive())
            {
                StartLocalExit("crouch-cancel");
                return false;
            }

            if (!LocalPlayerCheck.IsLocal(__instance) || !PanicSlideUpgrade.IsUnlocked())
                return true;

            if (!CanSlide(__instance))
                return true;

            if (EscapeArtistLatencyProbe.Enabled && LocalPlayerCheck.IsLocal(__instance))
                EscapeArtistLatencyProbe.Input(EscapeProbeKind.Slide, __instance);

            // F-ESCAPE-9: only swallow the crouch input when the slide actually started. Every
            // other path (cooldown, a live Interactions session, vanilla refusing the crouch)
            // used to eat the press and leave the player with no slide AND no crouch, which is
            // the everyday source of the "the upgrade does nothing" report.
            return !TrySlide(__instance);
        }

        private static bool CanSlide(PlayerControllerB player)
        {
            if (player == null || player.isPlayerDead)
                return false;
            if (_localSlideState != SlideState.None)
                return false;
            if (!player.isSprinting || player.isCrouching)
                return false;
            if (player.thisController == null || !player.thisController.isGrounded)
                return false;
            if (player.sprintMeter < PanicSlideUpgrade.MIN_SPRINT_METER)
            {
                // F-ESCAPE-9: the player is sprinting at a ledge-worthy speed and pressed crouch;
                // say why the slide did not fire instead of silently falling through.
                NotifySlideUnavailable("Not enough stamina to slide.");
                return false;
            }
            if (player.quickMenuManager != null && player.quickMenuManager.isMenuOpen)
                return false;
            if (player.isTypingChat || player.inTerminalMenu || player.inSpecialInteractAnimation)
                return false;
            return true;
        }

        /// <summary>
        /// Interrupts the player's active BodyWorld and DedicatedLocalViewmodel interaction
        /// animations. Returns true when one is still active afterwards.
        /// </summary>
        internal static bool StopActiveInteractions(PlayerControllerB player)
        {
            if (LCInteractionAnimationAPI.TryGetActiveInteraction(
                    player,
                    InteractionAnimationPresentationKind.BodyWorld,
                    out InteractionAnimationHandle activeBodyHandle))
            {
                LCInteractionAnimationAPI.TryStopInteraction(
                    activeBodyHandle,
                    InteractionAnimationStopReason.Interrupted);
            }
            if (LCInteractionAnimationAPI.TryGetActiveInteraction(
                    player,
                    InteractionAnimationPresentationKind.DedicatedLocalViewmodel,
                    out InteractionAnimationHandle activeViewmodelHandle))
            {
                LCInteractionAnimationAPI.TryStopInteraction(
                    activeViewmodelHandle,
                    InteractionAnimationStopReason.Interrupted);
            }
            return LCInteractionAnimationAPI.TryGetActiveInteraction(
                    player,
                    InteractionAnimationPresentationKind.BodyWorld,
                    out _) ||
                LCInteractionAnimationAPI.TryGetActiveInteraction(
                    player,
                    InteractionAnimationPresentationKind.DedicatedLocalViewmodel,
                    out _);
        }

        private static Interactive.HeldItemStowHandle _fallbackSlideStow;
        private static InteractionBodyClaimHandle _fallbackSlideBodyClaim;

        private static void ReleaseFallbackSlideHold()
        {
            if (_fallbackSlideBodyClaim.IsValid)
            {
                LCInteractionAnimationAPI.TryReleasePlayerBody(_fallbackSlideBodyClaim);
                _fallbackSlideBodyClaim = InteractionBodyClaimHandle.Empty;
            }
            _fallbackSlideStow.Dispose();
            _fallbackSlideStow = default;
        }

        /// <summary>Returns true only when the slide actually started (F-ESCAPE-9).</summary>
        private static bool TrySlide(PlayerControllerB player)
        {
            if (Time.time < _cooldownEnd)
            {
                NotifySlideUnavailable($"Slide recharging ({_cooldownEnd - Time.time:0.0}s).");
                return false;
            }

            Vector3 forward = ResolveCameraForward(player);

            // End any active movement/mantle session of our own first; lower-priority held-item
            // sessions are preempted cleanly by SlideAnimationBridge's StationOrMovement priority
            // without tripping external-stop backoff.
            SlideAnimationBridge.End(player, MovementEndPath.Cancelled);
            ReleaseFallbackSlideHold();

            // The authored clip is presentation, the impulse is gameplay. A slide session that does
            // not start must not delete the ability (force, stamina, cooldown, crouch, message): run
            // the slide either way, keep the held item stowed and claim the body until slide exit,
            // and tell the player once why it looks wrong.
            if (!SlideAnimationBridge.Begin(player))
            {
                _fallbackSlideStow = Interactive.HeldItemStowService.Begin(
                    player, "escape_artist_fallback_slide", 6f, force: true);
                LCInteractionAnimationAPI.TryClaimPlayerBody(
                    player,
                    "Y4NGZUpgrades.EscapeArtistSlideFallback",
                    InteractionAnimationPriority.StationOrMovement,
                    out _fallbackSlideBodyClaim,
                    out _);
                NotifyMovementAnimationUnavailableOnce();
            }

            BeginLocalAnimatedSlide(player, forward);

            // Use vanilla crouch as the gameplay posture for the entire slide. Besides setting
            // the replicated crouch state, PlayerControllerB.Update shrinks the CharacterController
            // from 2.5 m to 1.5 m, so the slide can pass anywhere vanilla crouch can. Vanilla's
            // Crouch(false) also refuses to stand beneath an obstruction, which gives us a safe
            // exit without inventing a second clearance system.
            player.Crouch(crouch: true);
            _slideForcedCrouch = player.isCrouching;
            if (!_slideForcedCrouch)
            {
                ForceEndLocalSlide("crouch-rejected", MovementEndPath.Cancelled, sendStop: false);
                return false;
            }

            // F-ESCAPE-10: named + retuned so "a heavy load weakens the slide" is a real mechanic
            // (see the constants in PanicSlideUpgrade for the numbers and the reachable floor).
            float weightMultiplier = Mathf.Clamp(
                PanicSlideUpgrade.SLIDE_WEIGHT_BASE_MULTIPLIER
                    - (player.carryWeight - 1f) * PanicSlideUpgrade.SLIDE_WEIGHT_PENALTY_PER_CARRY_UNIT,
                PanicSlideUpgrade.SLIDE_WEIGHT_MIN_MULTIPLIER,
                PanicSlideUpgrade.SLIDE_WEIGHT_BASE_MULTIPLIER);
            player.externalForceAutoFade += forward * PanicSlideUpgrade.SLIDE_FORCE * weightMultiplier;
            player.sprintMeter = Mathf.Clamp01(player.sprintMeter - PanicSlideUpgrade.STAMINA_COST);
            if (player.sprintMeterUI != null)
                player.sprintMeterUI.fillAmount = player.sprintMeter;

            _cooldownEnd = Time.time + PanicSlideUpgrade.COOLDOWN_SECONDS;
            HUDManager.Instance?.ShakeCamera(ScreenShakeType.Small);
            SendSlideStart(player.playerClientId);
            return true;
        }

        // F-ESCAPE-9: throttled so a mashed crouch key cannot spam the HUD.
        private static void NotifySlideUnavailable(string message)
        {
            if (Time.time < _nextSlideFailureTipAt)
                return;

            _nextSlideFailureTipAt = Time.time + SLIDE_FAILURE_TIP_THROTTLE_SECONDS;
            HUDManager.Instance?.DisplayTip("ESCAPE ARTIST", message, isWarning: true);
        }

        // F-ESCAPE-3: the ability still runs without the authored clip; this only explains the
        // missing animation, once per round.
        internal static void NotifyMovementAnimationUnavailableOnce()
        {
            if (_movementAnimationTipShown)
                return;

            _movementAnimationTipShown = true;
            HUDManager.Instance?.DisplayTip(
                "ESCAPE ARTIST",
                "Movement animations are unavailable; the ability still works.",
                isWarning: true);
        }

        /// <summary>
        /// F-ESCAPE-11: a jump cancels an active slide. The slide holds vanilla crouch for its
        /// whole duration and vanilla Jump_performed refuses while <c>isCrouching</c>, so the
        /// stand-up has to happen on this same input frame for the jump to be accepted. Returns
        /// false (slide left running, jump handled normally) when vanilla refuses to stand the
        /// player up — under an obstruction there is no headroom to jump into either.
        /// </summary>
        internal static bool TryCancelSlideForJump(PlayerControllerB player)
        {
            if (player == null || player != _localSlidePlayer || !IsLocalSlideActive())
                return false;

            // Mirror the parts of vanilla Jump_performed's gate that would reject the jump anyway,
            // so the slide is never cancelled for a press vanilla is going to ignore.
            if (player.isExhausted || player.isTypingChat || player.inTerminalMenu
                || player.inSpecialInteractAnimation || player.isClimbingLadder)
            {
                return false;
            }
            if (player.quickMenuManager != null && player.quickMenuManager.isMenuOpen)
                return false;

            if (_slideForcedCrouch && player.isCrouching)
            {
                player.Crouch(crouch: false);
                if (player.isCrouching)
                    return false;

                _slideForcedCrouch = false;
            }

            StartLocalExit("jump");
            return true;
        }

        private static void BeginLocalAnimatedSlide(PlayerControllerB player, Vector3 direction)
        {
            RestoreCameraOffset();

            _localSlidePlayer = player;
            _localSlideState = SlideState.Sliding;
            _slideDirection = direction.sqrMagnitude > 0.001f ? direction.normalized : player.transform.forward;
            _slideStartedAt = Time.time;
            _slideExitStartedAt = 0f;
            _airborneSeconds = 0f;
            _stopSent = false;
            BeginMovementLookLimit(player);
            // Body-visible FP slide: the body cam clips keep the head pinned to the eye anchor.
            BeginFirstPersonMovementPresentation(player, showBody: true);
        }

        private static void UpdateLocalSlide(PlayerControllerB player)
        {
            if (_localSlideState == SlideState.None)
            {
                RestoreCameraOffset();
                return;
            }

            if (player == null || player != _localSlidePlayer)
            {
                ForceEndLocalSlide("player-changed", MovementEndPath.Cancelled, sendStop: true);
                return;
            }

            if (player.isPlayerDead)
            {
                ForceEndLocalSlide("player-dead", MovementEndPath.PlayerDied, sendStop: true);
                return;
            }

            if (_localSlideState == SlideState.Exiting)
            {
                if (Time.time - _slideExitStartedAt >= PanicSlideUpgrade.SLIDE_EXIT_ANIMATION_SECONDS)
                    FinishLocalSlideState();
                return;
            }

            float elapsed = Time.time - _slideStartedAt;
            if (ShouldExitSlide(player, elapsed, out string reason))
            {
                // Vanilla special interactions own this same Animator. Do not play our graceful
                // exit on top of a lever/ladder/terminal animation; hand ownership back now.
                if (string.Equals(reason, "special-interact", StringComparison.Ordinal))
                {
                    ForceEndLocalSlide(reason, MovementEndPath.SpecialInteract, sendStop: true);
                    return;
                }

                StartLocalExit(reason);
                return;
            }

            UpdateSlideDirection(player);
            ApplySustainForce(player, elapsed);

            if (elapsed >= PanicSlideUpgrade.SLIDE_DURATION_SECONDS)
                StartLocalExit("duration");
        }

        private static bool ShouldExitSlide(PlayerControllerB player, float elapsed, out string reason)
        {
            reason = null;

            if (player == null || player.isPlayerDead)
            {
                reason = "player-dead";
                return true;
            }

            if (player.inSpecialInteractAnimation)
            {
                reason = "special-interact";
                return true;
            }

            if (IsPlayerJumping(player))
            {
                reason = "jump";
                return true;
            }

            bool grounded = player.thisController != null && player.thisController.isGrounded;
            if (grounded)
            {
                _airborneSeconds = 0f;
            }
            else
            {
                _airborneSeconds += Time.deltaTime;
                if (_airborneSeconds > PanicSlideUpgrade.SLIDE_AIRBORNE_CANCEL_SECONDS)
                {
                    reason = "airborne";
                    return true;
                }
            }

            if (elapsed > PanicSlideUpgrade.SLIDE_MIN_SPEED_GRACE_SECONDS &&
                GetHorizontalSpeed(player) < PanicSlideUpgrade.SLIDE_MIN_HORIZONTAL_SPEED)
            {
                reason = "low-speed";
                return true;
            }

            return false;
        }

        // F-ESCAPE-6: read the publicized field directly. The reflection resolver boxed a bool
        // through FieldInfo.GetValue on every frame of every slide.
        private static bool IsPlayerJumping(PlayerControllerB player)
        {
            return player != null && player.isJumping;
        }

        private static void UpdateSlideDirection(PlayerControllerB player)
        {
            Vector3 target = ResolveCameraForward(player);
            if (target.sqrMagnitude < 0.001f)
                return;

            float maxRadians = PanicSlideUpgrade.SLIDE_STEERING_DEGREES_PER_SECOND * Mathf.Deg2Rad * Time.deltaTime;
            _slideDirection = Vector3.RotateTowards(_slideDirection, target, maxRadians, 0f).normalized;
        }

        private static void ApplySustainForce(PlayerControllerB player, float elapsed)
        {
            if (player == null || _slideDirection.sqrMagnitude < 0.001f)
                return;

            float fade = Mathf.Clamp01(1f - elapsed / PanicSlideUpgrade.SLIDE_DURATION_SECONDS);
            player.externalForceAutoFade += _slideDirection * (PanicSlideUpgrade.SLIDE_SUSTAIN_FORCE * fade * Time.deltaTime);
        }

        private static void StartLocalExit(string reason)
        {
            if (_localSlideState == SlideState.None)
                return;

            _localSlideState = SlideState.Exiting;
            _slideExitStartedAt = Time.time;
            _airborneSeconds = 0f;

            ClearSlideHorizontalMomentum(_localSlidePlayer);

            if (EscapeArtistLatencyProbe.Enabled && _localSlidePlayer != null)
                EscapeArtistLatencyProbe.Mark("exit_trigger", EscapeProbeKind.Slide, _localSlidePlayer.playerClientId, EscapeProbeRole.Owner, "reason=" + reason);
            if (_localSlidePlayer != null)
                SlideAnimationBridge.TriggerExit(_localSlidePlayer);

            PlayerControllerB player = _localSlidePlayer;
            bool grounded = player != null && player.thisController != null && player.thisController.isGrounded;
            if (!EscapeArtistMovementRules.SlideExitShowsBody(string.Equals(reason, "jump", StringComparison.Ordinal), grounded))
                BeginFirstPersonMovementPresentation(player, showBody: false);

            if (!_stopSent && _localSlidePlayer != null)
            {
                _stopSent = true;
                SendSlideStop(_localSlidePlayer.playerClientId);
            }
        }

        private static void ReleaseSlideForcedCrouch(PlayerControllerB player)
        {
            if (_slideForcedCrouch && player != null && player.isCrouching)
            {
                // If there is not enough room, vanilla intentionally leaves isCrouching true.
                player.Crouch(crouch: false);
            }
        }

        private static void FinishLocalSlideState()
        {
            PlayerControllerB player = _localSlidePlayer;
            RestoreCameraOffset();
            EndFirstPersonMovementPresentation();

            ClearSlideHorizontalMomentum(player);
            ReleaseSlideForcedCrouch(player);
            ReleaseFallbackSlideHold();

            _localSlideState = SlideState.None;
            _localSlidePlayer = null;
            _slideDirection = Vector3.zero;
            _slideStartedAt = 0f;
            _slideExitStartedAt = 0f;
            _airborneSeconds = 0f;
            _stopSent = false;
            _slideForcedCrouch = false;
            EndMovementLookLimit(player);
        }

        internal static void BeginMovementLookLimit(PlayerControllerB player)
        {
            _lookLimitedPlayer = player;
            _lookLimiterInitialized = false;
            if (player == null || player.gameplayCamera == null)
                return;

            Transform body = player.thisPlayerBody != null ? player.thisPlayerBody : player.transform;
            _lastLimitedBodyYaw = body != null ? body.eulerAngles.y : 0f;
            _lastLimitedCameraPitch = ReadVanillaCameraPitch(player);
            _lookLimiterInitialized = true;
        }

        // Vanilla's look-pitch accumulator (cameraUp), NOT the camera transform's current euler:
        // this postfix runs at priority -100, after Camera_Overhaul's priority-0 tilt pass, so
        // the transform euler carries CO's per-frame visual offset. Reading that and writing it
        // back into cameraUp integrates CO's offset every frame — a runaway pitch dive that
        // pinned the slide view at the ground clamp. cameraUp only ever contains vanilla input.
        private static float ReadVanillaCameraPitch(PlayerControllerB player)
        {
            return NormalizeSignedAngle(player.cameraUp);
        }

        internal static void ApplyMovementLookLimit(PlayerControllerB player)
        {
            if (player == null || player.gameplayCamera == null || player != _lookLimitedPlayer)
                return;
            // The debug third-person cam (Y4NGZDebugTools, priority 0 — before us) poses the
            // camera itself; at priority -100 writing pitch here would fight it every frame.
            if (LedgeMantlePatch.IsDebugThirdPersonCamActive())
                return;
            if (!_lookLimiterInitialized)
            {
                BeginMovementLookLimit(player);
                return;
            }

            float deltaTime = Mathf.Max(0.0001f, Time.unscaledDeltaTime);
            Transform body = player.thisPlayerBody != null ? player.thisPlayerBody : player.transform;
            if (body != null)
            {
                float currentYaw = body.eulerAngles.y;
                float maxYawDelta = MOVEMENT_LOOK_YAW_DEGREES_PER_SECOND * deltaTime;
                float limitedYaw = _lastLimitedBodyYaw + Mathf.Clamp(
                    Mathf.DeltaAngle(_lastLimitedBodyYaw, currentYaw),
                    -maxYawDelta,
                    maxYawDelta);
                Vector3 bodyEuler = body.eulerAngles;
                bodyEuler.y = limitedYaw;
                body.eulerAngles = bodyEuler;
                _lastLimitedBodyYaw = limitedYaw;
            }

            Transform camera = player.gameplayCamera.transform;
            float currentPitch = ReadVanillaCameraPitch(player);
            float maxPitchDelta = MOVEMENT_LOOK_PITCH_DEGREES_PER_SECOND * deltaTime;
            float limitedPitch = _lastLimitedCameraPitch + Mathf.Clamp(
                Mathf.DeltaAngle(_lastLimitedCameraPitch, currentPitch),
                -maxPitchDelta,
                maxPitchDelta);
            limitedPitch = Mathf.Clamp(limitedPitch, -80f, 80f);
            Vector3 cameraEuler = camera.localEulerAngles;
            cameraEuler.x = limitedPitch;
            camera.localEulerAngles = cameraEuler;
            _lastLimitedCameraPitch = limitedPitch;

            player.cameraUp = limitedPitch;
        }

        internal static void EndMovementLookLimit(PlayerControllerB player)
        {
            if (player != null && _lookLimitedPlayer != null && player != _lookLimitedPlayer)
                return;

            _lookLimitedPlayer = null;
            _lookLimiterInitialized = false;
            _lastLimitedBodyYaw = 0f;
            _lastLimitedCameraPitch = 0f;
        }

        private static float NormalizeSignedAngle(float angle)
        {
            return Mathf.DeltaAngle(0f, angle);
        }

        private static void ClearSlideHorizontalMomentum(PlayerControllerB player)
        {
            if (player == null)
                return;

            // Panic Slide injects only horizontal externalForceAutoFade. Clearing that plane at
            // exit prevents the long exponential tail that caused input-free gliding, while
            // retaining vertical knockback/fall impulses owned by the game or other systems.
            Vector3 force = player.externalForceAutoFade;
            force.x = 0f;
            force.z = 0f;
            player.externalForceAutoFade = force;
        }

        private static void ForceEndLocalSlide(string reason, MovementEndPath path, bool sendStop)
        {
            PlayerControllerB player = _localSlidePlayer;
            if (sendStop && !_stopSent && player != null)
                SendSlideStop(player.playerClientId);

            // Stand up before the session ends so the restored animator reads the released crouch
            // state instead of the slide's crouching=true.
            ReleaseSlideForcedCrouch(player);

            if (player != null)
            {
                Plugin.Log?.LogDebug($"[Panic Slide] local slide force-ended: reason={reason}.");
                SlideAnimationBridge.End(player, path);
            }

            FinishLocalSlideState();
        }

        private static void ApplySlideCameraTreatment(PlayerControllerB player)
        {
            float envelope = CalculateSlideCameraEnvelope();
            ApplyFirstPersonMovementCamera(
                player,
                PanicSlideUpgrade.SLIDE_CAMERA_DIP * envelope,
                -PanicSlideUpgrade.SLIDE_CAMERA_ROLL_DEGREES * envelope);
        }

        internal static void ApplyFirstPersonMovementCamera(PlayerControllerB player, float dip, float rollDegrees)
        {
            if (player == null || player.gameplayCamera == null)
                return;

            // The debug third-person cam (Y4NGZDebugTools, priority 0 — before us) poses the
            // camera itself; at priority -100 our reset/dip/roll would yank it back toward first
            // person every frame. Historically (priority 400) it simply overwrote us — skipping
            // reproduces that composition.
            if (LedgeMantlePatch.IsDebugThirdPersonCamActive())
            {
                RestoreCameraOffset();
                ReapplyFirstPersonArmsPresentation(player);
                return;
            }

            Transform cameraTransform = player.gameplayCamera.transform;
            // First-Person View's eye-anchor follow (applied before us at priority 0) does not
            // ride the head through our authored clips: at slide start it dives toward the
            // blending head pose (clamped 0.5 m), which stacked under our dip plunged the view
            // into the ground. During a movement session the camera is ours — reset it to the
            // vanilla spawn-time baseline so dip/roll compose identically with or without FPV.
            // FPV re-takes the camera the frame the session ends.
            if (_vanillaCameraBaseCaptured && SlideAnimationBridge.IsFirstPersonViewLocalBodyShown())
                cameraTransform.localPosition = _vanillaCameraBaseLocal;
            ReapplyFirstPersonArmsPresentation(player);
            ApplyCameraRoll(cameraTransform, rollDegrees);
            ApplyCameraDip(cameraTransform, dip);
        }

        private static void ApplyCameraDip(Transform cameraTransform, float dip)
        {
            if (cameraTransform == null)
                return;

            if (dip <= 0.0001f)
            {
                RestoreCameraPositionOffset();
                return;
            }

            if (_cameraOffsetTransform != null && _cameraOffsetTransform != cameraTransform)
                RestoreCameraOffset();

            Vector3 baseLocalPosition = cameraTransform.localPosition;
            if (_cameraOffsetApplied && _cameraOffsetTransform == cameraTransform)
            {
                Vector3 expected = _cameraBaseLocalPosition;
                expected.y += _cameraAppliedOffset;
                if ((baseLocalPosition - expected).sqrMagnitude < 0.0004f)
                {
                    baseLocalPosition = _cameraBaseLocalPosition;
                    cameraTransform.localPosition = baseLocalPosition;
                }
            }

            _cameraOffsetTransform = cameraTransform;
            _cameraBaseLocalPosition = baseLocalPosition;
            _cameraAppliedOffset = -dip;
            _cameraOffsetApplied = dip > 0.0001f;

            Vector3 adjusted = baseLocalPosition;
            adjusted.y -= dip;
            if (_cameraOffsetApplied)
                cameraTransform.localPosition = adjusted;
        }

        private static void ApplyCameraRoll(Transform cameraTransform, float rollDegrees)
        {
            if (cameraTransform == null)
                return;

            if (_cameraOffsetTransform != null && _cameraOffsetTransform != cameraTransform)
                RestoreCameraOffset();

            _cameraOffsetTransform = cameraTransform;
            if (Mathf.Abs(rollDegrees) <= 0.001f)
                rollDegrees = 0f;
            bool writeRoll = Mathf.Abs(rollDegrees) > 0.001f || _cameraRotationApplied;
            if (writeRoll)
            {
                Vector3 euler = cameraTransform.localEulerAngles;
                euler.z = rollDegrees;
                cameraTransform.localEulerAngles = euler;
            }
            _cameraRotationApplied = Mathf.Abs(rollDegrees) > 0.001f;
            if (!_cameraOffsetApplied && !_cameraRotationApplied)
                _cameraOffsetTransform = null;
        }

        private static float CalculateSlideCameraEnvelope()
        {
            if (_localSlideState == SlideState.None)
                return 0f;

            if (_localSlideState == SlideState.Exiting)
            {
                float exitT = Mathf.Clamp01((Time.time - _slideExitStartedAt) / PanicSlideUpgrade.SLIDE_CAMERA_DIP_OUT_SECONDS);
                return 1f - Mathf.SmoothStep(0f, 1f, exitT);
            }

            float enterT = Mathf.Clamp01((Time.time - _slideStartedAt) / PanicSlideUpgrade.SLIDE_CAMERA_DIP_IN_SECONDS);
            return Mathf.SmoothStep(0f, 1f, enterT);
        }

        internal static void RestoreCameraOffset()
        {
            if (!_cameraOffsetApplied && !_cameraRotationApplied)
                return;

            if (_cameraOffsetTransform != null)
            {
                if (_cameraOffsetApplied)
                    _cameraOffsetTransform.localPosition = _cameraBaseLocalPosition;
                if (_cameraRotationApplied)
                {
                    Vector3 euler = _cameraOffsetTransform.localEulerAngles;
                    euler.z = 0f;
                    _cameraOffsetTransform.localEulerAngles = euler;
                }
            }

            _cameraOffsetTransform = null;
            _cameraBaseLocalPosition = Vector3.zero;
            _cameraAppliedOffset = 0f;
            _cameraOffsetApplied = false;
            _cameraRotationApplied = false;
        }

        private static void RestoreCameraPositionOffset()
        {
            if (!_cameraOffsetApplied)
                return;

            if (_cameraOffsetTransform != null)
                _cameraOffsetTransform.localPosition = _cameraBaseLocalPosition;

            _cameraBaseLocalPosition = Vector3.zero;
            _cameraAppliedOffset = 0f;
            _cameraOffsetApplied = false;
            if (!_cameraRotationApplied)
                _cameraOffsetTransform = null;
        }

        internal static void BeginFirstPersonMovementPresentation(PlayerControllerB player, bool showBody = true)
        {
            if (!LocalPlayerCheck.IsLocal(player))
                return;

            if (!showBody)
            {
                // Pure arms-viewmodel presentation: leave LC's vanilla local body hiding
                // untouched so no body parts can swing through the fixed FP camera, but FORCE
                // the FP arms visible — vanilla hides them while empty-handed, which would
                // leave the authored arms clips playing on an invisible mesh.
                EndFirstPersonMovementPresentation();
                BeginFirstPersonArmsPresentation(player);
                return;
            }

            if (_presentationSaved && _presentationPlayer == player)
            {
                ReapplyFirstPersonMovementPresentation(player);
                return;
            }

            EndFirstPersonMovementPresentation();
            _presentationPlayer = player;
            _presentationSaved = true;
            _playerModelPresentation = new RendererPresentationState(player.thisPlayerModel);
            _playerModelLod1Presentation = new RendererPresentationState(player.thisPlayerModelLOD1);
            _playerModelLod2Presentation = new RendererPresentationState(player.thisPlayerModelLOD2);
            _presentationVisibleLayer = ResolveFirstPersonVisibleLayer(player);

            int cameraMask = player.gameplayCamera != null ? player.gameplayCamera.cullingMask : ~0;
            _presentationLayerRedirectActive = _presentationVisibleLayer >= 0 &&
                (RendererLayerNeedsRedirect(player.thisPlayerModel, cameraMask) ||
                 RendererLayerNeedsRedirect(player.thisPlayerModelLOD1, cameraMask) ||
                 RendererLayerNeedsRedirect(player.thisPlayerModelLOD2, cameraMask));

            BeginFirstPersonArmsPresentation(player);
            LogFirstPersonPresentationDiagnostics(player, cameraMask);
            ReapplyFirstPersonMovementPresentation(player);
        }

        /// <summary>True while the slide draws <paramref name="player"/>'s own body around the first-person camera.</summary>
        internal static bool IsFirstPersonBodyPresentationActive(PlayerControllerB player)
        {
            return _presentationSaved && player != null && player == _presentationPlayer;
        }

        internal static void ReapplyFirstPersonMovementPresentation(PlayerControllerB player)
        {
            if (!_presentationSaved || player == null || player != _presentationPlayer)
                return;

            ApplyBodyRendererPresentation(ref _playerModelPresentation);
            ApplyBodyRendererPresentation(ref _playerModelLod1Presentation);
            ApplyBodyRendererPresentation(ref _playerModelLod2Presentation);
            ReapplyFirstPersonArmsPresentation(player);

            if (_presentationLayerRedirectActive)
            {
                ApplyPresentationLayer(ref _playerModelPresentation);
                ApplyPresentationLayer(ref _playerModelLod1Presentation);
                ApplyPresentationLayer(ref _playerModelLod2Presentation);
            }
        }

        private static void BeginFirstPersonArmsPresentation(PlayerControllerB player)
        {
            if (player == null)
                return;

            FirstPersonArmsOwner current = _armsPresentationOwner;
            if (current != FirstPersonArmsOwner.Movement || _armsPresentationPlayer != player)
            {
                if (current == FirstPersonArmsOwner.Tablet)
                    LogTabletArmsHold("end: a slide or mantle took the arms");
                _armsPresentationOwner = FirstPersonArmsHoldRules.NextOwner(current, FirstPersonArmsRequest.MovementBegin);
                _armsPresentationPlayer = player;
                _armsRendererEnabled = new PresentationRestoreTarget<bool>(
                    player.thisPlayerModelArms == null || player.thisPlayerModelArms.enabled,
                    PresentationRestoreRule.OutsideWriteWhileHeld);
                _localArmsMatchCamera = new PresentationRestoreTarget<bool>(
                    player.localArmsMatchCamera, PresentationRestoreRule.LastOutsideWrite);
            }

            SubscribeArmsRenderHook();
            ReapplyFirstPersonArmsPresentation(player);
        }

        /// <summary>
        /// The tablet's request for the first-person arms. A hold never takes them from a slide or
        /// mantle; a release changes nothing unless the tablet holds them, and restores nothing because
        /// First-Person View re-derives the arms every LateUpdate and per camera. A null player releases.
        /// </summary>
        internal static void SetTabletArmsHold(PlayerControllerB player, bool hold, string releaseReason)
        {
            FirstPersonArmsOwner current = _armsPresentationOwner;
            FirstPersonArmsOwner next = FirstPersonArmsHoldRules.NextOwner(
                current,
                hold && player != null ? FirstPersonArmsRequest.TabletHold : FirstPersonArmsRequest.TabletRelease);

            if (next == FirstPersonArmsOwner.Tablet)
            {
                if (current != FirstPersonArmsOwner.Tablet || _armsPresentationPlayer != player)
                {
                    _armsPresentationOwner = next;
                    _armsPresentationPlayer = player;
                    SubscribeArmsRenderHook();
                    LogTabletArmsHold("begin: First-Person View shows the body, idle arms held shown");
                }

                // First-Person View shifts the arms to its moved camera only on frames it shows them
                // itself; a still-disabled renderer here means it skipped that shift. Like its own
                // shift, this one is skipped during special-interact animations.
                if (player.thisPlayerModelArms != null
                    && !player.thisPlayerModelArms.enabled
                    && !player.inSpecialInteractAnimation
                    && player.localArmsTransform != null
                    && player.gameplayCamera != null
                    && player.cameraContainerTransform != null)
                {
                    player.localArmsTransform.position +=
                        player.gameplayCamera.transform.position - player.cameraContainerTransform.position;
                }

                ReapplyFirstPersonArmsPresentation(player);
                return;
            }

            if (current != FirstPersonArmsOwner.Tablet)
                return;

            UnsubscribeArmsRenderHook();
            _armsPresentationOwner = next;
            _armsPresentationPlayer = null;
            LogTabletArmsHold("end: " + releaseReason);
        }

        /// <summary>
        /// The arms owner this frame's tablet request leaves, read by First-Person View's body-arm
        /// steer from inside First-Person View's LateUpdate, before <see cref="PostPlayerLateUpdate"/>
        /// applies that request. Like that postfix, it makes no request without a local player or during
        /// a local slide. With the tablet put away the hold is refused without any probe.
        /// </summary>
        internal static FirstPersonArmsOwner FirstPersonArmsOwnerThisFrame()
        {
            FirstPersonArmsOwner owner = _armsPresentationOwner;
            PlayerControllerB player = GameNetworkManager.Instance?.localPlayerController;
            if (player == null || (player == _localSlidePlayer && _localSlideState != SlideState.None))
                return owner;

            return FirstPersonArmsHoldRules.NextOwner(
                owner,
                FieldOperationsTabletPatch.WantsFirstPersonArmsHold(player)
                    ? FirstPersonArmsRequest.TabletHold
                    : FirstPersonArmsRequest.TabletRelease);
        }

        private static void LogTabletArmsHold(string transition)
        {
            Plugin.Log?.LogDebug("[Field Tablet] first-person arms hold " + transition + ".");
        }

        // First-Person View disables the vanilla arms renderer for the gameplay camera from its
        // OWN beginCameraRendering pass (FirstPersonBody.ApplyForCamera), which runs after every
        // LateUpdate — a LateUpdate-priority win is not enough. This hook subscribes when a slide,
        // mantle or tablet hold begins, which is always AFTER FPV's session-long subscription, so
        // delegate order makes ours the final render-time writer for the gameplay camera.
        private static void SubscribeArmsRenderHook()
        {
            if (_armsRenderHookSubscribed)
                return;

            _armsRenderHookSubscribed = true;
            RenderPipelineManager.beginCameraRendering += OnArmsBeginCameraRendering;
        }

        private static void UnsubscribeArmsRenderHook()
        {
            if (!_armsRenderHookSubscribed)
                return;

            _armsRenderHookSubscribed = false;
            RenderPipelineManager.beginCameraRendering -= OnArmsBeginCameraRendering;
        }

        private static void OnArmsBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            PlayerControllerB player = _armsPresentationPlayer;
            if (player == null || camera == null || player.gameplayCamera != camera)
                return;

            ReapplyFirstPersonArmsPresentation(player);
        }

        internal static void ReapplyFirstPersonArmsPresentation(PlayerControllerB player)
        {
            if (_armsPresentationOwner == FirstPersonArmsOwner.None || player == null || player != _armsPresentationPlayer)
                return;

            // First-Person View hides the vanilla arms from its priority-0 LateUpdate postfix
            // whenever its movement gate is idle; this reapply runs at priority -100 (after it)
            // and again from the render hook, so it is the frame's final visibility state.
            if (_armsPresentationOwner == FirstPersonArmsOwner.Tablet)
            {
                // The tablet hold only shows the arms: they keep the animated tablet pose (no
                // camera lock), and the hold never runs under the debug third-person camera.
                if (player.thisPlayerModelArms != null)
                    player.thisPlayerModelArms.enabled = true;
                return;
            }

            // The FP arms are a LOCAL-ONLY viewmodel glued to the gameplay camera: when the
            // debug third-person cam (the same camera moved behind the player) is active they
            // read as a phantom extra pair of arms floating over the body, so force them off
            // there — forceRenderingOff also wins against FPV's render-time re-enable — and leave
            // `enabled` to the camera's owner. Remote players never render this mesh either way.
            if (player.thisPlayerModelArms != null)
            {
                bool debugThirdPerson = LedgeMantlePatch.IsDebugThirdPersonCamActive();
                player.thisPlayerModelArms.forceRenderingOff = debugThirdPerson;
                // Under the debug camera its owner holds `enabled`; a dead player keeps the false vanilla's
                // death set. Writing over either would let the end treat it as released.
                if (debugThirdPerson || player.isPlayerDead)
                    _armsRendererEnabled.Observe(player.thisPlayerModelArms.enabled);
                else
                    player.thisPlayerModelArms.enabled = _armsRendererEnabled.Apply(player.thisPlayerModelArms.enabled, true);
            }
            player.localArmsMatchCamera = _localArmsMatchCamera.Apply(player.localArmsMatchCamera, true);
        }

        // Ends a slide or mantle's arms presentation; a tablet hold outlives a stray end (round
        // start, end of game) and releases itself.
        private static void EndFirstPersonArmsPresentation()
        {
            FirstPersonArmsOwner next = FirstPersonArmsHoldRules.NextOwner(
                _armsPresentationOwner, FirstPersonArmsRequest.MovementEnd);
            if (next == _armsPresentationOwner)
                return;

            UnsubscribeArmsRenderHook();
            PlayerControllerB player = _armsPresentationPlayer;
            if (player != null)
            {
                if (player.thisPlayerModelArms != null)
                {
                    player.thisPlayerModelArms.forceRenderingOff = false;
                    player.thisPlayerModelArms.enabled = _armsRendererEnabled.End(player.thisPlayerModelArms.enabled);
                }
                player.localArmsMatchCamera = _localArmsMatchCamera.End(player.localArmsMatchCamera);
            }

            _armsPresentationPlayer = null;
            _armsPresentationOwner = next;
            _armsRendererEnabled = default;
            _localArmsMatchCamera = default;
        }

        internal static void EndFirstPersonMovementPresentation()
        {
            EndFirstPersonArmsPresentation();

            if (!_presentationSaved)
                return;

            RestoreBodyRendererPresentation(ref _playerModelPresentation);
            RestoreBodyRendererPresentation(ref _playerModelLod1Presentation);
            RestoreBodyRendererPresentation(ref _playerModelLod2Presentation);

            _presentationPlayer = null;
            _playerModelPresentation = default;
            _playerModelLod1Presentation = default;
            _playerModelLod2Presentation = default;
            _presentationLayerRedirectActive = false;
            _presentationVisibleLayer = -1;
            _presentationSaved = false;
        }

        private static void ApplyBodyRendererPresentation(ref RendererPresentationState state)
        {
            if (state.Renderer == null)
                return;

            state.Renderer.shadowCastingMode = (ShadowCastingMode)state.ShadowMode.Apply(
                (int)state.Renderer.shadowCastingMode, (int)ShadowCastingMode.On);
        }

        private static void ApplyPresentationLayer(ref RendererPresentationState state)
        {
            if (state.Renderer == null || state.Renderer.gameObject == null || _presentationVisibleLayer < 0)
                return;

            state.Renderer.gameObject.layer = state.Layer.Apply(state.Renderer.gameObject.layer, _presentationVisibleLayer);
        }

        private static void RestoreBodyRendererPresentation(ref RendererPresentationState state)
        {
            if (state.Renderer == null)
                return;

            state.Renderer.shadowCastingMode = (ShadowCastingMode)state.ShadowMode.End((int)state.Renderer.shadowCastingMode);
            if (state.Renderer.gameObject != null)
                state.Renderer.gameObject.layer = state.Layer.End(state.Renderer.gameObject.layer);
        }

        private static bool RendererLayerNeedsRedirect(Renderer renderer, int cameraMask)
        {
            return renderer != null && !IsLayerRenderedByMask(renderer.gameObject.layer, cameraMask);
        }

        private static bool IsLayerRenderedByMask(int layer, int cameraMask)
        {
            return layer >= 0 && layer < 32 && (cameraMask & (1 << layer)) != 0;
        }

        private static int ResolveFirstPersonVisibleLayer(PlayerControllerB player)
        {
            if (player != null && player.thisPlayerModelArms != null && player.thisPlayerModelArms.gameObject != null)
                return player.thisPlayerModelArms.gameObject.layer;

            int cameraMask = player != null && player.gameplayCamera != null ? player.gameplayCamera.cullingMask : ~0;
            for (int layer = 0; layer < 32; layer++)
            {
                if (IsLayerRenderedByMask(layer, cameraMask))
                    return layer;
            }

            return 0;
        }

        private static void LogFirstPersonPresentationDiagnostics(PlayerControllerB player, int cameraMask)
        {
            Plugin.Log?.LogDebug(
                "[Panic Slide] First-person movement presentation active. " +
                $"gameplayCamera.cullingMask=0x{cameraMask:X8}; " +
                $"redirectLayer={(_presentationLayerRedirectActive ? _presentationVisibleLayer.ToString() : "<none>")}; " +
                $"{FormatRendererForPresentationLog("thisPlayerModel", player?.thisPlayerModel, cameraMask)}; " +
                $"{FormatRendererForPresentationLog("thisPlayerModelLOD1", player?.thisPlayerModelLOD1, cameraMask)}; " +
                $"{FormatRendererForPresentationLog("thisPlayerModelLOD2", player?.thisPlayerModelLOD2, cameraMask)}; " +
                $"{FormatRendererForPresentationLog("thisPlayerModelArms", player?.thisPlayerModelArms, cameraMask)}");
        }

        private static string FormatRendererForPresentationLog(string label, Renderer renderer, int cameraMask)
        {
            if (renderer == null)
                return label + "=<null>";

            int layer = renderer.gameObject != null ? renderer.gameObject.layer : -1;
            return label +
                $" name='{renderer.name}'" +
                $" enabled={renderer.enabled}" +
                $" shadowCastingMode={renderer.shadowCastingMode}" +
                $" gameObject.layer={layer}" +
                $" renderedByGameplayCamera={IsLayerRenderedByMask(layer, cameraMask)}";
        }

        private static Vector3 ResolveCameraForward(PlayerControllerB player)
        {
            Transform camera = player != null && player.gameplayCamera != null ? player.gameplayCamera.transform : player?.transform;
            Vector3 forward = camera != null ? Vector3.ProjectOnPlane(camera.forward, Vector3.up) : Vector3.zero;
            if (forward.sqrMagnitude < 0.01f && player != null)
                forward = Vector3.ProjectOnPlane(player.transform.forward, Vector3.up);
            if (forward.sqrMagnitude < 0.01f)
                forward = Vector3.forward;
            return forward.normalized;
        }

        private static float GetHorizontalSpeed(PlayerControllerB player)
        {
            if (player == null || player.thisController == null)
                return 0f;

            Vector3 velocity = player.thisController.velocity;
            velocity.y = 0f;
            return velocity.magnitude;
        }

        internal static bool IsSlideActive()
        {
            // Treat the exit animation as slide-owned too. Starting a mantle or air jump while
            // crouch/controller restoration is still in flight creates conflicting collider and
            // Animator ownership for roughly half a second.
            return _localSlideState != SlideState.None;
        }

        private static bool IsLocalSlideActive()
        {
            return _localSlideState == SlideState.Sliding;
        }

        internal static void OnDisconnected()
        {
            ForceEndLocalSlide("disconnect", MovementEndPath.Disconnect, sendStop: false);
            SlideAnimationBridge.EndAll(MovementEndPath.Disconnect);
            // Restore every remote slide presentation, dropping its PlayerControllerB reference
            // and captured metarig base pose before the next lobby.
            ClearRemoteSlideTerrainPresentations("disconnect");
        }

        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            CustomMessagingManager messages = network.CustomMessagingManager;
            messages.RegisterNamedMessageHandler(MSG_SLIDE_START, OnReceiveSlideStart);
            messages.RegisterNamedMessageHandler(MSG_SLIDE_STOP, OnReceiveSlideStop);
        }

        private static void SendSlideStart(ulong playerClientId)
        {
            SendSlideMessage(MSG_SLIDE_START, playerClientId);
        }

        private static void SendSlideStop(ulong playerClientId)
        {
            SendSlideMessage(MSG_SLIDE_STOP, playerClientId);
        }

        private static void SendSlideMessage(string messageName, ulong playerClientId)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsClient || network.CustomMessagingManager == null)
                return;

            if (network.IsServer)
                SendSlideMessage(messageName, playerClientId, null);
            else
                SendSlideMessage(messageName, playerClientId, NetworkManager.ServerClientId);
        }

        private static void SendSlideMessage(string messageName, ulong playerClientId, ulong? clientId)
        {
            if (NetworkManager.Singleton == null || NetworkManager.Singleton.CustomMessagingManager == null)
                return;

            FastBufferWriter writer = new FastBufferWriter(sizeof(ulong), Allocator.Temp);
            try
            {
                writer.WriteValueSafe(playerClientId);
                if (clientId.HasValue)
                {
                    if (EscapeArtistLatencyProbe.Enabled)
                        ProbeSlideSend(messageName, playerClientId);
                    NetworkManager.Singleton.CustomMessagingManager.SendNamedMessage(
                        messageName,
                        clientId.Value,
                        writer,
                        NetworkDelivery.ReliableSequenced);
                }
                else
                {
                    if (EscapeArtistLatencyProbe.Enabled)
                        ProbeSlideSend(messageName, playerClientId);
                    NetworkManager.Singleton.CustomMessagingManager.SendNamedMessageToAll(
                        messageName,
                        writer,
                        NetworkDelivery.ReliableSequenced);
                }
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void OnReceiveSlideStart(ulong senderClientId, FastBufferReader reader)
        {
            try
            {
                ulong playerClientId;
                reader.ReadValueSafe(out playerClientId);
                if (EscapeArtistLatencyProbe.Enabled)
                    EscapeArtistLatencyProbe.Recv(EscapeProbeKind.Slide, playerClientId, EscapeArtistLatencyProbe.RoleFor(ResolvePlayer(playerClientId)), "msg=start");
                if (!IsAcceptedMovementSender(senderClientId, playerClientId, MSG_SLIDE_START))
                    return;
                ApplyRemoteSlideStart(playerClientId);
                RelaySlideMessageIfHost(MSG_SLIDE_START, senderClientId, playerClientId);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"PanicSlidePatch: malformed slide start message: {ex.Message}");
            }
        }

        private static void OnReceiveSlideStop(ulong senderClientId, FastBufferReader reader)
        {
            try
            {
                ulong playerClientId;
                reader.ReadValueSafe(out playerClientId);
                if (EscapeArtistLatencyProbe.Enabled)
                    EscapeArtistLatencyProbe.Recv(EscapeProbeKind.Slide, playerClientId, EscapeArtistLatencyProbe.RoleFor(ResolvePlayer(playerClientId)), "msg=stop");
                if (!IsAcceptedMovementSender(senderClientId, playerClientId, MSG_SLIDE_STOP))
                    return;
                ApplyRemoteSlideStop(playerClientId);
                RelaySlideMessageIfHost(MSG_SLIDE_STOP, senderClientId, playerClientId);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"PanicSlidePatch: malformed slide stop message: {ex.Message}");
            }
        }

        /// <summary>
        /// F-ESCAPE-4: a movement event is only accepted from the connection that owns the named
        /// player, or from the server (the host relay). Matches UpgradeTierSync's house rule, and
        /// resolves the payload's player SLOT to its <c>actualClientId</c> rather than comparing a
        /// slot index against a connection id (the BetterArmory 1.0.8 lesson, #416).
        /// </summary>
        internal static bool IsAcceptedMovementSender(
            ulong senderClientId,
            ulong playerClientId,
            string messageName)
        {
            if (senderClientId == NetworkManager.ServerClientId)
                return true;

            PlayerControllerB player = ResolvePlayer(playerClientId);
            if (player != null && player.actualClientId == senderClientId)
                return true;

            Plugin.Log?.LogDebug(
                $"PanicSlidePatch: dropped {messageName} for playerClientId={playerClientId} " +
                $"from senderClientId={senderClientId} (sender does not own that player).");
            return false;
        }

        private static void RelaySlideMessageIfHost(string messageName, ulong senderClientId, ulong playerClientId)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network != null
                && network.IsServer
                && senderClientId != network.LocalClientId)
            {
                if (EscapeArtistLatencyProbe.Enabled)
                    EscapeArtistLatencyProbe.Mark("relay", EscapeProbeKind.Slide, playerClientId, EscapeProbeRole.Host, ProbeSlideMessageExtra(messageName));
                SendSlideMessage(messageName, playerClientId, null);
            }
        }

        private static void ApplyRemoteSlideStart(ulong playerClientId)
        {
            bool terrainConfigured = Plugin.RemoteSlideTerrainConformance?.Value ?? true;
            PlayerControllerB player = ResolvePlayer(playerClientId);
            if (player == null)
            {
                Plugin.Log?.LogDebug(
                    "[Panic Slide.remote-slide] start_gate: " +
                    $"playerClientId={playerClientId} bridgeStarted=False " +
                    $"terrainConfigured={terrainConfigured} " +
                    "terrainPresentationStarted=False reason='player_missing'.");
                return;
            }
            if (LocalPlayerCheck.IsLocal(player))
            {
                Plugin.Log?.LogDebug(
                    "[Panic Slide.remote-slide] start_gate: " +
                    $"playerClientId={playerClientId} bridgeStarted=False " +
                    $"terrainConfigured={terrainConfigured} " +
                    "terrainPresentationStarted=False reason='local_player'.");
                return;
            }

            // A start while this player's slide runs and has not begun its exit repeats it: the host
            // receives the owner's start and then its own relay of it. The running slide keeps going.
            if (!SlideAnimationBridge.SlideStartBeginsSession(player))
            {
                Plugin.Log?.LogDebug(
                    "[Panic Slide.remote-slide] start_gate: " +
                    $"playerClientId={playerClientId} reason='slide_running'.");
                return;
            }

            // End any interaction session first, this player's exiting slide or mantle included, so
            // the slide session can start; one that refuses to end leaves the start to fail and log.
            if (StopActiveInteractions(player))
            {
                Plugin.Log?.LogDebug(
                    "[Panic Slide.remote-slide] start_gate: " +
                    $"playerClientId={playerClientId} reason='interaction_still_active'.");
            }

            bool bridgeStarted = SlideAnimationBridge.Begin(player);
            bool terrainPresentationStarted = false;
            string reason;

            if (!bridgeStarted)
            {
                RemoveRemoteSlideTerrainPresentation(playerClientId, "bridge_start_failed");
                reason = "bridge_start_failed";
            }
            else if (!terrainConfigured)
            {
                RemoveRemoteSlideTerrainPresentation(playerClientId, "config_disabled");
                reason = "config_disabled";
            }
            else if (RemoteSlidePresentations.TryGetValue(
                         playerClientId,
                         out RemoteSlideTerrainPresentation existing)
                     && ReferenceEquals(existing.Player, player))
            {
                // A presentation still easing off the ground from the last slide continues from
                // where it is.
                reason = existing.Resume() ? "resumed" : "already_active";
                terrainPresentationStarted = true;
            }
            else
            {
                RemoveRemoteSlideTerrainPresentation(playerClientId, "replaced");
                var presentation = new RemoteSlideTerrainPresentation(player);
                if (presentation.IsReady)
                {
                    RemoteSlidePresentations[playerClientId] = presentation;
                    terrainPresentationStarted = true;
                    reason = "ready";
                }
                else
                {
                    reason = "presentation_root_missing";
                }
            }

            Plugin.Log?.LogDebug(
                "[Panic Slide.remote-slide] start_gate: " +
                $"playerClientId={playerClientId} bridgeStarted={bridgeStarted} " +
                $"terrainConfigured={terrainConfigured} " +
                $"terrainPresentationStarted={terrainPresentationStarted} reason='{reason}'.");
            if (EscapeArtistLatencyProbe.Enabled && bridgeStarted)
                EscapeArtistLatencyProbe.Mark("remote_begin_done", EscapeProbeKind.Slide, playerClientId, EscapeArtistLatencyProbe.RoleFor(player));
        }

        private static void ApplyRemoteSlideStop(ulong playerClientId)
        {
            PlayerControllerB player = ResolvePlayer(playerClientId);
            bool bridgeExitTriggered = player != null && !LocalPlayerCheck.IsLocal(player);
            if (EscapeArtistLatencyProbe.Enabled && bridgeExitTriggered)
                EscapeArtistLatencyProbe.Mark("exit_trigger", EscapeProbeKind.Slide, playerClientId, EscapeArtistLatencyProbe.RoleFor(player), "reason=remote-stop");
            if (bridgeExitTriggered)
                SlideAnimationBridge.TriggerExit(player);

            // The body stays on the ground through the exit hold; the conformance pass releases it
            // once the session ends.
            bool terrainPresentationActive = RemoteSlidePresentations.ContainsKey(playerClientId);
            if (!bridgeExitTriggered)
                RemoveRemoteSlideTerrainPresentation(playerClientId, "stop_without_remote_player");

            Plugin.Log?.LogDebug(
                "[Panic Slide.remote-slide] stop_gate: " +
                $"playerClientId={playerClientId} bridgeExitTriggered={bridgeExitTriggered} " +
                $"terrainPresentationActive={terrainPresentationActive} " +
                $"reason='{(player == null ? "player_missing" : LocalPlayerCheck.IsLocal(player) ? "local_player" : "exit_started")}'.");
        }

        private static void ApplyRemoteSlideTerrainConformance(PlayerControllerB player)
        {
            ulong playerClientId = player.playerClientId;
            if (!RemoteSlidePresentations.TryGetValue(
                    playerClientId,
                    out RemoteSlideTerrainPresentation presentation))
            {
                return;
            }

            if (!ReferenceEquals(presentation.Player, player))
            {
                RemoveRemoteSlideTerrainPresentation(playerClientId, "player_replaced");
                return;
            }

            if (player.isPlayerDead)
            {
                RemoveRemoteSlideTerrainPresentation(playerClientId, "player_dead");
                return;
            }

            if (!(Plugin.RemoteSlideTerrainConformance?.Value ?? true))
            {
                RemoveRemoteSlideTerrainPresentation(playerClientId, "config_disabled");
                return;
            }

            if (!presentation.IsReady)
            {
                RemoveRemoteSlideTerrainPresentation(playerClientId, "presentation_root_missing");
                return;
            }

            // Once the slide session ends, or a mantle replaces it, the body eases off the ground
            // instead of snapping back.
            if (!SlideAnimationBridge.IsSlideActive(player))
                presentation.BeginRelease();

            if (!presentation.Apply())
                RemoveRemoteSlideTerrainPresentation(playerClientId, "released");
        }

        private static bool RemoveRemoteSlideTerrainPresentation(
            ulong playerClientId,
            string reason)
        {
            if (!RemoteSlidePresentations.TryGetValue(
                    playerClientId,
                    out RemoteSlideTerrainPresentation presentation))
            {
                return false;
            }

            RemoteSlidePresentations.Remove(playerClientId);
            presentation.Restore();
            Plugin.Log?.LogDebug(
                "[Panic Slide.remote-slide] terrain_end_gate: " +
                $"playerClientId={playerClientId} reason='{reason}'.");
            return true;
        }

        private static void ClearRemoteSlideTerrainPresentations(string reason)
        {
            int restored = 0;
            foreach (RemoteSlideTerrainPresentation presentation in RemoteSlidePresentations.Values)
            {
                presentation.Restore();
                restored++;
            }

            RemoteSlidePresentations.Clear();
            EscapeArtistBodyMetarig.Clear();
            Plugin.Log?.LogDebug(
                "[Panic Slide.remote-slide] terrain_clear_gate: " +
                $"restored={restored} reason='{reason}'.");
        }

        // Lays an observed slide body on the ground under it: each frame, from the metarig's base pose,
        // tilts it to the ground under the hips and feet and eases it down onto that ground, never
        // letting the hips sink below the player's root. When the slide ends, the tilt and offset ease
        // back to rest over REMOTE_SLIDE_PIN_RELEASE_SECONDS.
        private sealed class RemoteSlideTerrainPresentation
        {
            private readonly Transform _presentationRoot;
            private readonly Transform _hips;
            private readonly Transform _footL;
            private readonly Transform _footR;
            private readonly Vector3 _baseLocalPosition;
            private readonly Quaternion _baseLocalRotation;
            private Vector3 _smoothedUp = Vector3.up;
            private float _offset;
            private bool _releasing;
            private float _releaseStartedAt;
            private float _releaseFromOffset;
            private Vector3 _releaseFromUp;
            private string _lastGateResult;

            internal PlayerControllerB Player { get; }
            internal bool IsReady => Player != null && _presentationRoot != null;

            internal RemoteSlideTerrainPresentation(PlayerControllerB player)
            {
                Player = player;
                _presentationRoot = EscapeArtistBodyMetarig.Resolve(player);
                if (_presentationRoot != null)
                {
                    _baseLocalPosition = _presentationRoot.localPosition;
                    _baseLocalRotation = _presentationRoot.localRotation;
                    _hips = _presentationRoot.Find("spine");
                    _footL = LedgeMantlePatch.FindDeep(_hips, "foot.L");
                    _footR = LedgeMantlePatch.FindDeep(_hips, "foot.R");
                }
            }

            /// <summary>Stops a running release so the slide continues from the current offset and tilt.</summary>
            internal bool Resume()
            {
                bool wasReleasing = _releasing;
                _releasing = false;
                return wasReleasing;
            }

            internal void BeginRelease()
            {
                if (_releasing)
                    return;

                _releasing = true;
                _releaseStartedAt = Time.time;
                _releaseFromOffset = _offset;
                _releaseFromUp = _smoothedUp;
            }

            /// <summary>Poses the body for this frame; false once a release has finished.</summary>
            internal bool Apply()
            {
                _presentationRoot.localPosition = _baseLocalPosition;
                _presentationRoot.localRotation = _baseLocalRotation;

                Vector3 baseWorldPosition = _presentationRoot.position;
                Quaternion baseWorldRotation = _presentationRoot.rotation;
                float rootY = Player.transform.position.y;

                if (_releasing)
                {
                    float weight = EscapeArtistMovementRules.ReleaseWeight(
                        Time.time - _releaseStartedAt,
                        PanicSlideUpgrade.REMOTE_SLIDE_PIN_RELEASE_SECONDS);
                    _smoothedUp = Vector3.Slerp(Vector3.up, _releaseFromUp, weight);
                    _presentationRoot.rotation = Quaternion.FromToRotation(Vector3.up, _smoothedUp) * baseWorldRotation;
                    _offset = EscapeArtistMovementRules.HipFloor(_releaseFromOffset * weight, rootY, HipsY());
                    _presentationRoot.position = new Vector3(baseWorldPosition.x, baseWorldPosition.y + _offset, baseWorldPosition.z);
                    LogGate("releasing");
                    return weight > 0f;
                }

                int mask = StartOfRound.Instance != null
                    ? StartOfRound.Instance.collidersAndRoomMaskAndDefault
                    : ~0;
                bool groundHit = Physics.Raycast(
                    baseWorldPosition + Vector3.up * REMOTE_SLIDE_GROUND_RAY_START_METERS,
                    Vector3.down,
                    out RaycastHit hipGround,
                    REMOTE_SLIDE_GROUND_RAY_DISTANCE_METERS,
                    mask,
                    QueryTriggerInteraction.Ignore);
                Vector3 targetUp = Vector3.up;
                if (groundHit)
                {
                    bool footHit = false;
                    RaycastHit footGround = default;
                    if (_footL != null && _footR != null)
                    {
                        Vector3 feet = (_footL.position + _footR.position) * 0.5f;
                        footHit = Physics.Raycast(
                            new Vector3(feet.x, baseWorldPosition.y + REMOTE_SLIDE_GROUND_RAY_START_METERS, feet.z),
                            Vector3.down,
                            out footGround,
                            REMOTE_SLIDE_GROUND_RAY_DISTANCE_METERS,
                            mask,
                            QueryTriggerInteraction.Ignore);
                    }

                    System.Numerics.Vector3 up = EscapeArtistMovementRules.TiltUp(
                        ToNumerics(hipGround.point), ToNumerics(hipGround.normal), footHit, ToNumerics(footGround.point));
                    targetUp = new Vector3(up.X, up.Y, up.Z);
                }

                _smoothedUp = Vector3.Slerp(
                    _smoothedUp, targetUp, EscapeArtistMovementRules.SmoothingBlend(Time.deltaTime)).normalized;
                _presentationRoot.rotation = Quaternion.FromToRotation(Vector3.up, _smoothedUp) * baseWorldRotation;

                float target = EscapeArtistMovementRules.PinTarget(groundHit, rootY, hipGround.point.y, baseWorldPosition.y);
                _offset = EscapeArtistMovementRules.PinOffset(_offset, target, rootY, HipsY(), Time.deltaTime);
                _presentationRoot.position = new Vector3(baseWorldPosition.x, baseWorldPosition.y + _offset, baseWorldPosition.z);

                if (groundHit)
                    LogGate("applied", hipGround.point.y, _offset, _smoothedUp);
                else
                    LogGate("ground_miss");
                return true;
            }

            internal void Restore()
            {
                if (_presentationRoot == null)
                    return;

                _presentationRoot.localPosition = _baseLocalPosition;
                _presentationRoot.localRotation = _baseLocalRotation;
            }

            // The hips' world height with the metarig still at its base height; without the bone
            // the hip floor never binds.
            private float HipsY()
            {
                return _hips != null ? _hips.position.y : float.PositiveInfinity;
            }

            private static System.Numerics.Vector3 ToNumerics(Vector3 value)
            {
                return new System.Numerics.Vector3(value.x, value.y, value.z);
            }

            private void LogGate(
                string result,
                float groundY = 0f,
                float presentationDeltaY = 0f,
                Vector3 groundNormal = default)
            {
                if (string.Equals(_lastGateResult, result, StringComparison.Ordinal))
                    return;

                _lastGateResult = result;
                Plugin.Log?.LogDebug(
                    "[Panic Slide.remote-slide] terrain_gate: " +
                    $"playerClientId={Player?.playerClientId.ToString() ?? "<null>"} " +
                    $"result='{result}' groundY={groundY:0.######} " +
                    $"presentationDeltaY={presentationDeltaY:0.######} " +
                    $"groundNormal=({groundNormal.x:0.######},{groundNormal.y:0.######},{groundNormal.z:0.######}).");
            }
        }

        private static PlayerControllerB ResolvePlayer(ulong playerClientId)
        {
            StartOfRound round = StartOfRound.Instance;
            if (round == null || round.allPlayerScripts == null)
                return null;

            for (int i = 0; i < round.allPlayerScripts.Length; i++)
            {
                PlayerControllerB player = round.allPlayerScripts[i];
                if (player != null && player.playerClientId == playerClientId)
                    return player;
            }

            return null;
        }

        // #701 S12a latency probe helpers; called only while EscapeArtistLatencyProbe.Enabled.
        private static void ProbeSlideSend(string messageName, ulong playerClientId)
        {
            PlayerControllerB player = ResolvePlayer(playerClientId);
            EscapeArtistLatencyProbe.Mark(
                "send",
                EscapeProbeKind.Slide,
                playerClientId,
                player != null ? EscapeArtistLatencyProbe.RoleFor(player) : EscapeProbeRole.Owner,
                ProbeSlideMessageExtra(messageName));
        }

        private static string ProbeSlideMessageExtra(string messageName)
        {
            return messageName == MSG_SLIDE_STOP ? "msg=stop" : "msg=start";
        }
    }
}

#pragma warning restore Harmony003
