using System.Collections.Generic;
using GameNetcodeStuff;
using UnityEngine;
using Y4NGZInteractions.InteractionAnimationApi;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// What other clients see of a Worklight throw: the authored third-person pack on the thrower's
    /// body with the lamp in the right hand, or the vanilla PullGrenadePin throw when the pack is
    /// unavailable. Never runs for the local player. The lamp is mounted here and leaves the hand
    /// in the coroutine step that spawns the projectile (<see cref="ReleaseLamp"/>).
    /// </summary>
    internal static class WorklightObserverThrow
    {
        private const string RightHandPath =
            "spine/spine.001/spine.002/spine.003/shoulder.R/arm.R_upper/arm.R_lower/hand.R";

        // Hand seat from the third-person builder's report (handSeat): metres in the hand.R
        // rotation frame. The lamp's local position is this divided by the runtime hand's lossy
        // scale, its local scale is the reciprocal, so the lamp keeps its world size on any body.
        private static readonly Vector3 HandSeatPosition = new Vector3(
            WorklightBeaconThrowRules.HandSeatPositionX,
            WorklightBeaconThrowRules.HandSeatPositionY,
            WorklightBeaconThrowRules.HandSeatPositionZ);
        private static readonly Vector3 HandSeatEulerAngles = new Vector3(
            WorklightBeaconThrowRules.HandSeatEulerX,
            WorklightBeaconThrowRules.HandSeatEulerY,
            WorklightBeaconThrowRules.HandSeatEulerZ);

        // The lamp leaves the hand at the release frame; this only covers a throw that never gets there.
        private const float LampBackstopSeconds = 1f;
        private const float MinLossyScale = 1e-4f;
        private const string ObserverClipName = "Y4NGZ_WorklightThrow_TP";
        private const float ObserverOverlayDurationSeconds = 0.9f;
        private const float ObserverOverlayFadeInSeconds = 0.08f;
        private const float ObserverOverlayFadeOutSeconds = 0.15f;

        private static readonly Dictionary<InteractionAnimationHandle, GameObject> HandLamps =
            new Dictionary<InteractionAnimationHandle, GameObject>();
        private static readonly HashSet<string> LoggedOnce = new HashSet<string>();
        private static bool _endedSubscribed;
        private static bool _overlayRegistered;

        /// <summary>Registers the observer PlayableOverlay pack using the shared third-person throw bundle.</summary>
        internal static bool EnsurePackRegistered()
        {
            if (_overlayRegistered)
                return true;

            try
            {
                AssetBundle bundle = WorklightBeaconPatch.LoadSharedThirdPersonBundle();
                AnimationClip tpClip = WorklightBeaconPatch.ResolveBundleClip(bundle, ObserverClipName);
                if (tpClip == null)
                {
                    LogOnce("clip_missing", "[WorklightBeacon] observer throw clip not found in third-person bundle; using vanilla fallback.");
                    return false;
                }

                RuntimeInteractionPackDefinition pack = new RuntimeInteractionPackBuilder(
                        WorklightBeaconThrowRules.PackId, Plugin.Version)
                    .AddOverlayClip(WorklightBeaconThrowRules.InteractionId, tpClip, o =>
                    {
                        o.Mask = InteractionBodyMask.UpperBody;
                        o.Loop = false;
                        o.DurationSeconds = ObserverOverlayDurationSeconds;
                        o.FadeInSeconds = ObserverOverlayFadeInSeconds;
                        o.FadeOutSeconds = ObserverOverlayFadeOutSeconds;
                        o.StopOnVanillaSpecialAnimation = true;
                        o.Priority = InteractionAnimationPriority.AbilityAction;
                        o.ConflictPolicy = InteractionAnimationConflictPolicy.PreemptByPriority;
                    })
                    .Build();

                if (!LCInteractionAnimationAPI.TryRegisterRuntimePack(pack, out string reason)
                    && !string.Equals(reason, "pack_already_registered", System.StringComparison.OrdinalIgnoreCase))
                {
                    LogOnce("register:" + reason, "[WorklightBeacon] observer overlay pack registration failed: " + reason);
                    return false;
                }

                _overlayRegistered = true;
                return true;
            }
            catch (System.Exception ex)
            {
                LogOnce("register_ex:" + ex.GetType().Name, "[WorklightBeacon] observer overlay pack setup failed: " + ex.Message);
                return false;
            }
        }

        internal static void OnEndOfGame() => DestroyHandLamps();

        internal static void OnDisconnected()
        {
            DestroyHandLamps();
            _overlayRegistered = false;
            LoggedOnce.Clear();
        }

        /// <summary>
        /// Plays the throw on another player's body and returns the lamp mounted in their right hand,
        /// or null when there is none (vanilla throw, nothing, or no lamp bundle).
        /// </summary>
        internal static GameObject Play(PlayerControllerB player)
        {
            if (player == null)
                return null;

            SubscribeToSessionEnds();

            // Stow first: nulling currentlyHeldObjectServer is what releases a weapon's
            // third-person BodyWorld session before this throw claims the body.
            WorklightBeaconPatch.StowHeldItemForThrow(player);

            if (LCInteractionAnimationAPI.TryGetActiveInteraction(
                    player,
                    InteractionAnimationPresentationKind.BodyWorld,
                    out InteractionAnimationHandle activeBodyHandle))
            {
                LCInteractionAnimationAPI.TryStopInteraction(
                    activeBodyHandle,
                    InteractionAnimationStopReason.Interrupted);
            }

            ObserverThrow choice = WorklightBeaconThrowRules.Select(
                player.playerBodyAnimator != null,
                BodyOwnedExternally(player),
                EnsurePackRegistered());
            if (choice == ObserverThrow.Authored)
                return PlayAuthored(player);

            if (choice == ObserverThrow.Vanilla)
                WorklightBeaconPatch.PlayVanillaThrow(player);
            return null;
        }

        /// <summary>The lamp leaves the hand on the frame the projectile spawns. A lamp already
        /// destroyed with its session is a no-op.</summary>
        internal static void ReleaseLamp(GameObject lamp)
        {
            if (lamp != null)
                Object.Destroy(lamp);
        }

        /// <summary>The body's right hand by its exact path. A recursive name search can land on the
        /// first-person arms rig, which sits under the same transform.</summary>
        internal static Transform FindBodyRightHand(PlayerControllerB player)
        {
            if (player == null || player.playerBodyAnimator == null)
                return null;
            return player.playerBodyAnimator.transform.Find(RightHandPath);
        }

        private static GameObject PlayAuthored(PlayerControllerB player)
        {
            var request = new InteractionAnimationRequest
            {
                Player = player,
                PackId = WorklightBeaconThrowRules.PackId,
                InteractionId = WorklightBeaconThrowRules.InteractionId,
                Priority = InteractionAnimationPriority.AbilityAction,
                ConflictPolicy = InteractionAnimationConflictPolicy.PreemptByPriority,
            };

            if (LCInteractionAnimationAPI.TryStartInteraction(request, out InteractionAnimationHandle handle, out string reason))
                return MountBodyHandLamp(player, handle);

            LogOnce("refused:" + reason, "[WorklightBeacon] observer throw animation refused: " + reason);
            if (WorklightBeaconThrowRules.AfterAuthoredStartRefused(BodyOwnedExternally(player)) == ObserverThrow.Vanilla)
                WorklightBeaconPatch.PlayVanillaThrow(player);
            return null;
        }

        // A BodyWorld session still running, or a controller other than vanilla's remote one,
        // means another owner drives this body's animator.
        private static bool BodyOwnedExternally(PlayerControllerB player)
        {
            if (LCInteractionAnimationAPI.TryGetActiveInteraction(
                    player,
                    InteractionAnimationPresentationKind.BodyWorld,
                    out _))
            {
                return true;
            }

            RuntimeAnimatorController expected = StartOfRound.Instance != null
                ? StartOfRound.Instance.otherClientsAnimatorController
                : null;
            return expected != null
                && player.playerBodyAnimator != null
                && player.playerBodyAnimator.runtimeAnimatorController != expected;
        }

        /// <summary>Mounts the visual hand lamp on the third-person body's <c>hand.R</c> (used by
        /// remote observers and by the local thrower for third-person/mirror cameras).</summary>
        internal static GameObject MountBodyHandLamp(PlayerControllerB player, InteractionAnimationHandle handle)
        {
            SubscribeToSessionEnds();
            Transform hand = FindBodyRightHand(player);
            if (hand == null)
            {
                LogOnce("hand_missing", "[WorklightBeacon] observer throw: the body's hand.R was not found; no hand lamp.");
                return null;
            }

            GameObject lamp = WorklightBeaconProjectile.TryCreateLamp(hand);
            if (lamp == null)
                return null;

            Vector3 lossy = hand.lossyScale;
            var inverse = new Vector3(
                1f / Mathf.Max(lossy.x, MinLossyScale),
                1f / Mathf.Max(lossy.y, MinLossyScale),
                1f / Mathf.Max(lossy.z, MinLossyScale));
            Transform t = lamp.transform;
            t.localPosition = Vector3.Scale(HandSeatPosition, inverse);
            t.localEulerAngles = HandSeatEulerAngles;
            t.localScale = inverse;

            int layer = player.thisPlayerModel != null ? player.thisPlayerModel.gameObject.layer : hand.gameObject.layer;
            foreach (Transform child in lamp.GetComponentsInChildren<Transform>(true))
                child.gameObject.layer = layer;

            Object.Destroy(lamp, LampBackstopSeconds);
            HandLamps[handle] = lamp;
            return lamp;
        }

        private static void SubscribeToSessionEnds()
        {
            if (_endedSubscribed)
                return;
            _endedSubscribed = true;
            LCInteractionAnimationAPI.InteractionEnded += OnInteractionEnded;
        }

        // Death, disconnect, round unload, a second throw's eviction and a foreign controller swap
        // all end the session; the lamp goes with it.
        private static void OnInteractionEnded(object sender, InteractionAnimationEndedEventArgs args)
        {
            if (args == null
                || (!string.Equals(args.PackId, WorklightBeaconThrowRules.PackId, System.StringComparison.Ordinal)
                    && !string.Equals(args.PackId, "y4ngz.upgrades.worklight_beacon", System.StringComparison.Ordinal)))
            {
                return;
            }
            if (!HandLamps.TryGetValue(args.Handle, out GameObject lamp))
                return;

            HandLamps.Remove(args.Handle);
            ReleaseLamp(lamp);
        }

        private static void DestroyHandLamps()
        {
            foreach (GameObject lamp in HandLamps.Values)
                ReleaseLamp(lamp);
            HandLamps.Clear();
        }

        private static void LogOnce(string key, string message)
        {
            if (LoggedOnce.Add(key))
                Plugin.Log?.LogWarning(message);
        }
    }
}
