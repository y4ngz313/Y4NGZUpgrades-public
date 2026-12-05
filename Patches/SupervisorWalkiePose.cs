using System;
using System.Collections.Generic;
using System.IO;
using GameNetcodeStuff;
using UnityEngine;
using Y4NGZInteractions.InteractionAnimationApi;
using Y4NGZUpgrades.Effects;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// The Supervisor walkie pose: while a player transmits on the virtual walkie, their left hand
    /// goes to the side of the helmet, on the body every peer sees and on the speaker's own
    /// first-person arms. Backed by <see cref="Y4NGZInteractions"/>'s <c>PlayableOverlay</c>
    /// (two clip layers on one handle: layer 0 = third-person body, layer 1 = first-person arms).
    /// Nothing is sent: every peer derives the pose each frame from the speaking record it already
    /// keeps, so whatever clears the record lowers the hand. The voice path never reads this class.
    /// </summary>
    internal static class SupervisorWalkiePose
    {
        private const string ManifestFile = "y4ngz-supervisor-walkie.manifest.json";
        private const int BodyLayerIndex = 0;
        private const int FirstPersonLayerIndex = 1;

        private struct SlotTrack
        {
            internal InteractionAnimationHandle Handle;
            internal float BodyRaised;
            internal float FirstPersonRaised;
            // This player's rig lacks a transform the clip keys: not tried again in this lobby.
            internal bool RigLacksKeyedPath;
        }

        private sealed class PoseClip
        {
            internal AnimationClip Clip;
            internal string[] KeyedPaths;
        }

        private static SlotTrack[] _tracks = Array.Empty<SlotTrack>();
        private static int _activeCount;
        private static bool _loadAttempted;
        private static bool _failed;
        private static bool _layerFailureLogged;
        private static PoseClip _body;
        private static PoseClip _firstPerson;
        private static string[] _combinedKeyedPaths = Array.Empty<string>();
        private static float _raiseEndSeconds;
        private static float _lowerStartSeconds;
        private static float _lengthSeconds;

        /// <summary>
        /// Called once a frame on every peer. <paramref name="transmitting"/> is the speaking record
        /// by player slot and <paramref name="transmittingCount"/> how many of its slots are set.
        /// A failure here never reaches the caller, which runs the walkie's voice, clicks and prompt
        /// in the same frame: it ends every pose, warns once, and the pose stays off until the game
        /// restarts.
        /// </summary>
        internal static void Update(PlayerControllerB[] players, bool[] transmitting, int transmittingCount)
        {
            if (_failed || (transmittingCount == 0 && _activeCount == 0))
                return;

            try
            {
                if (EnsureLoaded())
                    UpdateSlots(players, transmitting);
            }
            catch (Exception e)
            {
                Fail(e);
                Clear();
            }
        }

        private static void UpdateSlots(PlayerControllerB[] players, bool[] transmitting)
        {
            int slots = Math.Max(players != null ? players.Length : 0, _tracks.Length);
            if (_tracks.Length < slots)
                Array.Resize(ref _tracks, slots);

            PlayerControllerB local = GameNetworkManager.Instance != null ? GameNetworkManager.Instance.localPlayerController : null;
            for (int slot = 0; slot < slots; slot++)
            {
                bool speaking = slot < transmitting.Length && transmitting[slot];
                if (!speaking && !_tracks[slot].Handle.IsValid)
                    continue;

                PlayerControllerB player = players != null && slot < players.Length ? players[slot] : null;
                Animator animator = player != null ? player.playerBodyAnimator : null;
                if (animator == null)
                {
                    End(ref _tracks[slot]);
                    continue;
                }

                bool alive = player.isPlayerControlled && !player.isPlayerDead;
                WalkieArmUse use = speaking && alive ? ArmUse(player) : WalkieArmUse.Free;
                bool bodyRaises = SupervisorWalkiePoseRules.BodyRaises(speaking, alive, use);
                bool isLocal = player == local;
                bool bodyDrawnInFirstPerson = speaking && isLocal && SlideAnimationBridge.IsFirstPersonViewLocalBodyShown();
                bool fpRaises = SupervisorWalkiePoseRules.FirstPersonRaises(
                    transmitting: speaking,
                    aliveAndControlled: alive,
                    localPlayer: isLocal,
                    bodyDrawnInFirstPerson: bodyDrawnInFirstPerson,
                    use: use);

                Drive(ref _tracks[slot], player, animator, bodyRaises, fpRaises);
            }
        }

        /// <summary>
        /// The lobby is gone: no hand stays up into the menu or the next lobby, whose player rigs
        /// are new. Never throws: the disconnect and shutdown paths call it between their own steps.
        /// </summary>
        internal static void Clear()
        {
            for (int slot = 0; slot < _tracks.Length; slot++)
            {
                EndGuarded(ref _tracks[slot]);
                _tracks[slot].RigLacksKeyedPath = false;
            }
        }

        private static void EndGuarded(ref SlotTrack track)
        {
            try
            {
                End(ref track);
            }
            catch (Exception e)
            {
                Fail(e);
            }
        }

        private static void Fail(Exception e)
        {
            if (_failed)
                return;

            _failed = true;
            Plugin.Log?.LogWarning(
                "[Command Net] the walkie hand pose failed and stays off until the game restarts; voice and clicks are not affected: " + e);
        }

        private static void Drive(
            ref SlotTrack track,
            PlayerControllerB player,
            Animator animator,
            bool bodyRaises,
            bool fpRaises)
        {
            if (track.Handle.IsValid && !LCInteractionAnimationAPI.IsInteractionActive(track.Handle))
            {
                track.Handle = InteractionAnimationHandle.Empty;
                track.BodyRaised = 0f;
                track.FirstPersonRaised = 0f;
                if (_activeCount > 0)
                    _activeCount--;
            }

            if (!track.Handle.IsValid)
            {
                if ((!bodyRaises && !fpRaises) || track.RigLacksKeyedPath || !LCInteractionAnimationAPI.IsInitialized)
                    return;

                if (!HasAllKeyedPaths(animator.transform, _body.KeyedPaths)
                    || (fpRaises && !HasAllKeyedPaths(animator.transform, _firstPerson.KeyedPaths)))
                {
                    track.RigLacksKeyedPath = true;
                    if (!_layerFailureLogged)
                    {
                        _layerFailureLogged = true;
                        Plugin.Log?.LogWarning(
                            $"[Command Net] walkie pose {_body.Clip.name} keys a transform this player rig lacks; that pose is not shown.");
                    }

                    return;
                }

                var options = new PlayClipOptions
                {
                    Clips = new[] { _body.Clip, _firstPerson.Clip },
                    Mask = InteractionBodyMask.None,
                    CustomBonePaths = _combinedKeyedPaths,
                    Loop = true,
                    FadeInSeconds = 0f,
                    FadeOutSeconds = 0f,
                    PlaybackSpeed = 0f,
                    StopOnVanillaSpecialAnimation = true,
                    Priority = InteractionAnimationPriority.AmbientGesture,
                    ConflictPolicy = InteractionAnimationConflictPolicy.RejectIfBusy,
                };
                if (!LCInteractionAnimationAPI.TryPlayClip(player, options, out InteractionAnimationHandle handle, out _))
                    return;

                track.Handle = handle;
                track.BodyRaised = 0f;
                track.FirstPersonRaised = 0f;
                _activeCount++;
            }

            float lowerDuration = _lengthSeconds - _lowerStartSeconds;
            track.BodyRaised = SupervisorWalkiePoseRules.Step(
                track.BodyRaised, bodyRaises, Time.deltaTime, _raiseEndSeconds, lowerDuration);
            track.FirstPersonRaised = SupervisorWalkiePoseRules.Step(
                track.FirstPersonRaised, fpRaises, Time.deltaTime, _raiseEndSeconds, lowerDuration);

            if (!bodyRaises && !fpRaises && track.BodyRaised <= 0f && track.FirstPersonRaised <= 0f)
            {
                End(ref track);
                return;
            }

            float bodyTime = SupervisorWalkiePoseRules.ClipSeconds(
                track.BodyRaised, bodyRaises, _raiseEndSeconds, _lowerStartSeconds, _lengthSeconds);
            float bodyWeight = SupervisorWalkiePoseRules.Weight(track.BodyRaised);
            LCInteractionAnimationAPI.TrySetOverlayClipTime(track.Handle, bodyTime, BodyLayerIndex);
            LCInteractionAnimationAPI.TrySetOverlayLayerWeight(track.Handle, BodyLayerIndex, bodyWeight);

            float fpTime = SupervisorWalkiePoseRules.ClipSeconds(
                track.FirstPersonRaised, fpRaises, _raiseEndSeconds, _lowerStartSeconds, _lengthSeconds);
            float fpWeight = SupervisorWalkiePoseRules.Weight(track.FirstPersonRaised);
            LCInteractionAnimationAPI.TrySetOverlayClipTime(track.Handle, fpTime, FirstPersonLayerIndex);
            LCInteractionAnimationAPI.TrySetOverlayLayerWeight(track.Handle, FirstPersonLayerIndex, fpWeight);
        }

        private static void End(ref SlotTrack track)
        {
            InteractionAnimationHandle handle = track.Handle;
            if (!handle.IsValid)
                return;

            track.Handle = InteractionAnimationHandle.Empty;
            track.BodyRaised = 0f;
            track.FirstPersonRaised = 0f;
            if (_activeCount > 0)
                _activeCount--;

            if (LCInteractionAnimationAPI.IsInteractionActive(handle))
                LCInteractionAnimationAPI.TryStopInteraction(handle, InteractionAnimationStopReason.Requested);
        }

        private static bool HasAllKeyedPaths(Transform root, string[] keyedPaths)
        {
            if (root == null || keyedPaths == null)
                return false;
            for (int i = 0; i < keyedPaths.Length; i++)
            {
                if (root.Find(keyedPaths[i]) == null)
                    return false;
            }

            return true;
        }

        private static WalkieArmUse ArmUse(PlayerControllerB player)
        {
            return SupervisorWalkiePoseRules.ArmUse(
                twoHandedItem: player.twoHanded,
                twoHandedAnimation: player.twoHandedAnimation,
                zapGunMinigame: player.inShockingMinigame,
                fieldTablet: FieldOperationsTabletPatch.IsTabletActiveForPlayer(player),
                ladder: player.isClimbingLadder,
                realWalkie: CommandNetPatch.IsTransmittingOnRealWalkie(player),
                emote: player.performingEmote,
                grenadePinPull: player.doingUpperBodyEmote > 0f,
                pingGesture: ForemanGesturePack.IsActive(player),
                slideOrMantle: SlideAnimationBridge.IsActive(player),
                terminalOrLever: player.inSpecialInteractAnimation,
                heldByEnemy: player.inAnimationWithEnemy != null,
                vehicleSeat: player.inVehicleAnimation,
                bodySession: LCInteractionAnimationAPI.TryGetActiveInteraction(player, InteractionAnimationPresentationKind.BodyWorld, out _),
                firstPersonSession: LCInteractionAnimationAPI.TryGetActiveInteraction(
                    player, InteractionAnimationPresentationKind.DedicatedLocalViewmodel, out _));
        }

        private static bool EnsureLoaded()
        {
            if (_loadAttempted)
                return _body != null;
            _loadAttempted = true;

            try
            {
                string root = Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? string.Empty;
                string manifestPath = Path.Combine(root, ManifestFile);
                if (!File.Exists(manifestPath))
                {
                    Plugin.Log?.LogWarning("[Command Net] " + ManifestFile + " is missing beside the DLL; the walkie shows no pose.");
                    return false;
                }

                ManifestShape manifest = JsonUtility.FromJson<ManifestShape>(File.ReadAllText(manifestPath));
                if (manifest == null
                    || !(0f < manifest.raiseEndSeconds
                         && manifest.raiseEndSeconds <= manifest.lowerStartSeconds
                         && manifest.lowerStartSeconds < manifest.lengthSeconds))
                {
                    Plugin.Log?.LogWarning("[Command Net] " + ManifestFile + " has no usable raise, hold and lower times; the walkie shows no pose.");
                    return false;
                }

                AssetBundle bundle = AssetBundle.LoadFromFile(Path.Combine(root, manifest.bundle));
                if (bundle == null)
                {
                    Plugin.Log?.LogWarning("[Command Net] " + manifest.bundle + " could not be loaded beside the DLL; the walkie shows no pose.");
                    return false;
                }

                PoseClip body = Resolve(bundle, manifest.body);
                PoseClip firstPerson = Resolve(bundle, manifest.firstPerson);
                bundle.Unload(false);
                if (body == null || firstPerson == null)
                {
                    Plugin.Log?.LogWarning("[Command Net] " + manifest.bundle + " lacks a clip its manifest names; the walkie shows no pose.");
                    return false;
                }

                var combined = new List<string>(body.KeyedPaths.Length + firstPerson.KeyedPaths.Length);
                combined.AddRange(body.KeyedPaths);
                combined.AddRange(firstPerson.KeyedPaths);

                _raiseEndSeconds = manifest.raiseEndSeconds;
                _lowerStartSeconds = manifest.lowerStartSeconds;
                _lengthSeconds = manifest.lengthSeconds;
                _firstPerson = firstPerson;
                _body = body;
                _combinedKeyedPaths = combined.ToArray();
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("[Command Net] walkie pose assets could not be read: " + e.Message + "; the walkie shows no pose.");
                return false;
            }
        }

        private static PoseClip Resolve(AssetBundle bundle, ManifestClip shape)
        {
            if (shape == null || string.IsNullOrEmpty(shape.clip) || shape.keyedPaths == null || shape.keyedPaths.Length == 0)
                return null;

            AnimationClip clip = bundle.LoadAsset<AnimationClip>(shape.clip);
            return clip != null ? new PoseClip { Clip = clip, KeyedPaths = shape.keyedPaths } : null;
        }

        [Serializable]
        private sealed class ManifestShape
        {
            public string bundle = string.Empty;
            public float raiseEndSeconds = 0f;
            public float lowerStartSeconds = 0f;
            public float lengthSeconds = 0f;
            public ManifestClip body = new ManifestClip();
            public ManifestClip firstPerson = new ManifestClip();
        }

        [Serializable]
        private sealed class ManifestClip
        {
            public string clip = string.Empty;
            public string[] keyedPaths = Array.Empty<string>();
        }
    }
}
