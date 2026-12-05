using System;
using System.Collections.Generic;
using System.IO;
using GameNetcodeStuff;
using UnityEngine;
using Y4NGZInteractions.InteractionAnimationApi;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// Foreman Ping point and Inspire body gestures, played through <see cref="Y4NGZInteractions"/>'s
    /// non-swapping <c>PlayableOverlay</c> runtime pack. Because <c>PlayableOverlay</c> layers the
    /// gesture clips over the live vanilla Animator without replacing <c>runtimeAnimatorController</c>,
    /// crouch/jump/walk locomotion stays intact, vanilla <c>EmotesNoArms</c> layer weights never
    /// clobber the gesture, and higher-priority interactions cleanly preempt it via
    /// <see cref="InteractionAnimationPriority.AmbientGesture"/>.
    /// </summary>
    internal static class ForemanGesturePack
    {
        internal const string PackId = "y4ngz.upgrades.foreman_gestures";
        internal const string PointInteractionId = "y4ngz.foreman.point";
        internal const string InspireInteractionId = "y4ngz.foreman.inspire";
        private const string PointManifestFile = "y4ngz-foreman-gestures.manifest.json";
        private const string InspireManifestFile = "y4ngz-foreman-gestures-inspire.manifest.json";
        private const string DefaultBundleFile = "y4ngz-foreman-gestures.animationbundle";
        private const string PointClipName = "Y4NGZ_Foreman_Point";
        private const string InspireClipName = "Y4NGZ_Foreman_Inspire";

        private static readonly Dictionary<ulong, InteractionAnimationHandle> Handles =
            new Dictionary<ulong, InteractionAnimationHandle>();
        private static readonly InteractionAnimationPresentationKind[] BlockingKinds =
        {
            InteractionAnimationPresentationKind.BodyWorld,
            InteractionAnimationPresentationKind.DedicatedLocalViewmodel,
            InteractionAnimationPresentationKind.PlayableOverlay,
        };

        private static bool _initializeAttempted;
        private static AssetBundle _retainedBundle;

        internal static bool IsRegistered { get; private set; }

        // Shipped length of the Inspire clip (y4ngz-foreman-gestures-inspire.manifest.json): peers
        // with the assets play it even when this client's manifests are missing.
        private const float InspireDurationDefaultSeconds = 1.3f;
        private const float PointDurationDefaultSeconds = 1.0f;

        /// <summary>
        /// How long peers play the Inspire gesture this client broadcasts: the manifest's positive
        /// length, otherwise the shipped default. Never 0, so the owner's cancel window opens even
        /// when this client's manifests are missing or its registration fails.
        /// </summary>
        internal static float InspireDurationSeconds { get; private set; } = InspireDurationDefaultSeconds;

        internal static void Initialize()
        {
            if (_initializeAttempted)
                return;
            _initializeAttempted = true;

            try
            {
                string root = Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? string.Empty;
                string pointPath = Path.Combine(root, PointManifestFile);
                string inspirePath = Path.Combine(root, InspireManifestFile);

                ManifestShape pointShape = File.Exists(pointPath)
                    ? JsonUtility.FromJson<ManifestShape>(File.ReadAllText(pointPath))
                    : null;
                ManifestShape inspireShape = File.Exists(inspirePath)
                    ? JsonUtility.FromJson<ManifestShape>(File.ReadAllText(inspirePath))
                    : null;

                float pointDuration = pointShape != null && pointShape.durationSeconds > 0f
                    ? pointShape.durationSeconds
                    : PointDurationDefaultSeconds;
                float inspireDuration = inspireShape != null && inspireShape.durationSeconds > 0f
                    ? inspireShape.durationSeconds
                    : InspireDurationDefaultSeconds;
                InspireDurationSeconds = inspireDuration;

                float pointFadeIn = pointShape?.body != null && pointShape.body.layerWeightRampSeconds > 0f
                    ? pointShape.body.layerWeightRampSeconds
                    : 0.14f;
                float pointFadeOut = pointShape?.body != null && pointShape.body.exitSeconds > 0f
                    ? pointShape.body.exitSeconds
                    : 0.20f;
                float inspireFadeIn = inspireShape?.body != null && inspireShape.body.layerWeightRampSeconds > 0f
                    ? inspireShape.body.layerWeightRampSeconds
                    : 0.14f;
                float inspireFadeOut = inspireShape?.body != null && inspireShape.body.exitSeconds > 0f
                    ? inspireShape.body.exitSeconds
                    : 0.25f;

                string bundleFile = !string.IsNullOrEmpty(pointShape?.body?.bundleFileName)
                    ? pointShape.body.bundleFileName
                    : DefaultBundleFile;
                string bundlePath = Path.Combine(root, bundleFile);
                if (!File.Exists(bundlePath))
                {
                    Plugin.Log?.LogWarning(
                        "[ForemanGesture] gesture bundle missing beside the DLL; Ping uses the vanilla point and Inspire plays no gesture.");
                    return;
                }

                _retainedBundle = AssetBundle.LoadFromFile(bundlePath);
                if (_retainedBundle == null)
                {
                    Plugin.Log?.LogWarning(
                        "[ForemanGesture] gesture bundle could not be loaded; Ping uses the vanilla point and Inspire plays no gesture.");
                    return;
                }

                string pointClipName = !string.IsNullOrEmpty(pointShape?.body?.enterTrigger)
                    ? pointShape.body.enterTrigger
                    : PointClipName;
                string inspireClipName = !string.IsNullOrEmpty(inspireShape?.body?.enterTrigger)
                    ? inspireShape.body.enterTrigger
                    : InspireClipName;

                AnimationClip pointClip = ResolveClip(_retainedBundle, pointClipName);
                AnimationClip inspireClip = ResolveClip(_retainedBundle, inspireClipName);
                if (pointClip == null || inspireClip == null)
                {
                    Plugin.Log?.LogWarning(
                        "[ForemanGesture] gesture clips missing in bundle; Ping uses the vanilla point and Inspire plays no gesture.");
                    return;
                }

                RuntimeInteractionPackDefinition pack = new RuntimeInteractionPackBuilder(PackId, Plugin.Version)
                    .AddOverlayClip(PointInteractionId, pointClip, o =>
                    {
                        o.Mask = InteractionBodyMask.None;
                        o.Loop = false;
                        o.DurationSeconds = pointDuration;
                        o.FadeInSeconds = pointFadeIn;
                        o.FadeOutSeconds = pointFadeOut;
                        o.StopOnVanillaSpecialAnimation = true;
                        o.Priority = InteractionAnimationPriority.AmbientGesture;
                        o.ConflictPolicy = InteractionAnimationConflictPolicy.RejectIfBusy;
                    })
                    .AddOverlayClip(InspireInteractionId, inspireClip, o =>
                    {
                        o.Mask = InteractionBodyMask.None;
                        o.Loop = false;
                        o.DurationSeconds = inspireDuration;
                        o.FadeInSeconds = inspireFadeIn;
                        o.FadeOutSeconds = inspireFadeOut;
                        o.StopOnVanillaSpecialAnimation = true;
                        o.Priority = InteractionAnimationPriority.AmbientGesture;
                        o.ConflictPolicy = InteractionAnimationConflictPolicy.RejectIfBusy;
                    })
                    .Build();

                if (!LCInteractionAnimationAPI.TryRegisterRuntimePack(pack, out string reason)
                    && !string.Equals(reason, "pack_already_registered", StringComparison.OrdinalIgnoreCase))
                {
                    Plugin.Log?.LogWarning(
                        "[ForemanGesture] gesture runtime pack registration failed (" + reason
                        + "); Ping uses the vanilla point and Inspire plays no gesture.");
                    return;
                }

                IsRegistered = true;
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning(
                    "[ForemanGesture] gesture pack registration failed: " + e.Message
                    + "; Ping uses the vanilla point and Inspire plays no gesture.");
            }
        }

        internal static bool TryStartPoint(PlayerControllerB player) => TryStart(player, PointInteractionId);

        internal static bool TryStartInspire(PlayerControllerB player) => TryStart(player, InspireInteractionId);

        /// <summary>
        /// True when a Foreman gesture can start on this player now: the pack is registered, the
        /// player is alive, no grab is in flight, no external body claim is held, and no conflicting
        /// interaction holds the player. Because Foreman gestures run on <c>PlayableOverlay</c>
        /// (<c>BodyOverlay</c> resource, left-arm only), a held-item <c>BodyWorld</c> session
        /// (<see cref="InteractionAnimationPriority.HeldItem"/> or lower, such as Better Armory)
        /// does NOT block the point gesture — the left arm smoothly points while the weapon stays
        /// in hand. Higher-priority <c>BodyWorld</c> sessions (Slide/Mantle/CCTV/enemy cutscenes)
        /// still block.
        /// </summary>
        internal static bool CanStart(PlayerControllerB player, bool allowAlongsideHeldItem = true)
        {
            if (!IsRegistered || player == null || player.isPlayerDead)
                return false;
            if (player.isGrabbingObjectAnimation)
                return false;

            try
            {
                if (LCInteractionAnimationAPI.IsPlayerBodyClaimed(player, out _))
                    return false;

                Handles.TryGetValue(player.playerClientId, out InteractionAnimationHandle own);
                for (int i = 0; i < BlockingKinds.Length; i++)
                {
                    if (!LCInteractionAnimationAPI.TryGetActiveInteraction(
                            player, BlockingKinds[i], out InteractionAnimationHandle active)
                        || active == own)
                    {
                        continue;
                    }

                    if (allowAlongsideHeldItem
                        && BlockingKinds[i] == InteractionAnimationPresentationKind.BodyWorld
                        && LCInteractionAnimationAPI.TryGetInteractionInfo(active, out InteractionAnimationSessionInfo info)
                        && info.Priority <= InteractionAnimationPriority.HeldItem)
                    {
                        continue;
                    }

                    return false;
                }

                return true;
            }
            catch (Exception e)
            {
                Plugin.Log?.LogDebug("[ForemanGesture] availability check failed: " + e.Message);
                return false;
            }
        }

        internal static bool IsActive(PlayerControllerB player)
        {
            if (player == null || Handles.Count == 0)
                return false;

            ulong key = player.playerClientId;
            if (!Handles.TryGetValue(key, out InteractionAnimationHandle handle))
                return false;
            if (LCInteractionAnimationAPI.IsInteractionActive(handle))
                return true;

            Handles.Remove(key);
            return false;
        }

        internal static void Stop(PlayerControllerB player)
        {
            if (player == null || Handles.Count == 0)
                return;

            ulong key = player.playerClientId;
            if (!Handles.TryGetValue(key, out InteractionAnimationHandle handle))
                return;

            Handles.Remove(key);
            StopHandle(handle);
        }

        internal static void StopAll()
        {
            if (Handles.Count == 0)
                return;

            foreach (KeyValuePair<ulong, InteractionAnimationHandle> pair in Handles)
                StopHandle(pair.Value);
            Handles.Clear();
        }

        private static bool TryStart(PlayerControllerB player, string interactionId)
        {
            if (!IsRegistered || player == null)
                return false;

            try
            {
                ulong key = player.playerClientId;
                if (Handles.TryGetValue(key, out InteractionAnimationHandle previous))
                {
                    Handles.Remove(key);
                    LCInteractionAnimationAPI.TryStopInteraction(previous, InteractionAnimationStopReason.Interrupted);
                }

                var request = new InteractionAnimationRequest
                {
                    Player = player,
                    PackId = PackId,
                    InteractionId = interactionId,
                    ConflictPolicy = InteractionAnimationConflictPolicy.RejectIfBusy,
                    Priority = InteractionAnimationPriority.AmbientGesture,
                };
                if (LCInteractionAnimationAPI.TryStartInteraction(request, out InteractionAnimationHandle handle, out string reason))
                {
                    Handles[key] = handle;
                    return true;
                }

                LogStartFailureOnce(interactionId, reason);
                return false;
            }
            catch (Exception e)
            {
                LogStartFailureOnce(interactionId, e.GetType().Name + ": " + e.Message);
                return false;
            }
        }

        private static void StopHandle(InteractionAnimationHandle handle)
        {
            try
            {
                if (LCInteractionAnimationAPI.IsInteractionActive(handle))
                    LCInteractionAnimationAPI.TryStopInteraction(handle, InteractionAnimationStopReason.Interrupted);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogDebug("[ForemanGesture] stop failed: " + e.Message);
            }
        }

        private static AnimationClip ResolveClip(AssetBundle bundle, string clipName)
        {
            if (bundle == null || string.IsNullOrEmpty(clipName))
                return null;

            AnimationClip direct = bundle.LoadAsset<AnimationClip>(clipName);
            if (direct != null)
                return direct;

            AnimationClip[] allClips = bundle.LoadAllAssets<AnimationClip>();
            for (int i = 0; i < allClips.Length; i++)
            {
                if (allClips[i] != null && string.Equals(allClips[i].name, clipName, StringComparison.OrdinalIgnoreCase))
                    return allClips[i];
            }

            RuntimeAnimatorController[] controllers = bundle.LoadAllAssets<RuntimeAnimatorController>();
            for (int c = 0; c < controllers.Length; c++)
            {
                AnimationClip[] clips = controllers[c]?.animationClips;
                if (clips == null)
                    continue;
                for (int i = 0; i < clips.Length; i++)
                {
                    if (clips[i] != null && string.Equals(clips[i].name, clipName, StringComparison.OrdinalIgnoreCase))
                        return clips[i];
                }
            }

            return null;
        }

        private static void LogStartFailureOnce(string interactionId, string reason)
        {
            if (!LogGate.Once("Y4NGZUpgrades.ForemanGesture.start:" + interactionId + "|" + reason, LogScope.Session))
                return;

            string outcome = interactionId == PointInteractionId ? "using fallback" : "no fallback";
            Plugin.Log?.LogInfo($"[ForemanGesture] {interactionId} not started ({reason}); {outcome}");
        }

        [Serializable]
        private sealed class ManifestShape
        {
            public float durationSeconds = 0f;
            public ManifestBody body = new ManifestBody();
        }

        [Serializable]
        private sealed class ManifestBody
        {
            public string bundleFileName = string.Empty;
            public string enterTrigger = string.Empty;
            public float layerWeightRampSeconds = 0f;
            public float exitSeconds = 0f;
        }
    }
}
