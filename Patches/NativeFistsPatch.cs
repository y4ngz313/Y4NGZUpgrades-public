using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using Y4NGZInteractions.InteractionAnimationApi;
using Y4NGZUpgrades.Effects;
using Y4NGZUpgrades.Upgrades;

#pragma warning disable Harmony003

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// Y4NGZ-owned fists. Owners predict presentation, while the server owns hand selection,
    /// timing, hit resolution, damage, noise, and the phase stream seen by every peer.
    /// </summary>
    [HarmonyPatch]
    internal static class NativeFistsPatch
    {
        private const string StateRequestMessage = "Y4NGZ.NativeFists.StateRequest.v1";
        private const string SprintExitRequestMessage = "Y4NGZ.NativeFists.SprintExitRequest.v1";
        private const string PunchRequestMessage = "Y4NGZ.NativeFists.PunchRequest.v1";
        private const string EventMessage = "Y4NGZ.NativeFists.Event.v1";
        private const string ImpactMessage = "Y4NGZ.NativeFists.Impact.v1";
        private const string SnapshotMessage = "Y4NGZ.NativeFists.Snapshot.v1";
        private const string HitConfirmMessage = "Y4NGZ.NativeFists.HitConfirm.v1";

        private const string PackId = "y4ngz.upgrades.native-fists";
        // The vanilla wall pose's layer on every player's body animator.
        private const string UpperBodyLayer = "UpperBodyEmotes";
        private const string FirstPersonViewmodelRootPrefix = "Y4NGZ_Viewmodel_y4ngz_native-fists_firstperson";

        private const float RangeMeters = 1.2f;
        private const float SphereRadiusMeters = 0.8f;
        // F-FIST-16: byte-for-byte vanilla Shovel.shovelMask (Assembly-CSharp v81). Keeping the
        // literal - rather than rebuilding it from LayerMask.GetMask - means a fist cast hits
        // exactly what a shovel swing hits, including the trigger colliders vanilla relies on.
        private const int CollisionMask = 11012424;
        private const int PlayerDamage = 10;
        private const float MaxAimOriginErrorMeters = 0.75f;
        // F-FIST-5: the 0.75 m clamp is compared against the host's interpolated copy of the
        // client's camera, which trails the client's send-time origin by roughly one replication
        // step plus one RTT. Widen it by the distance a sprinting player (vanilla max ~8 m/s)
        // covers in that RTT so latency cannot silently eat punches, and cap the widening so the
        // gate still clamps a teleporting client.
        private const float AimOriginRttSpeedMetersPerSecond = 8f;
        private const float MaxAimOriginRttToleranceMeters = 2.5f;
        private const float MinAimForwardDot = 0.25f;
        private const int FistNoiseId = 9011;
        private const float RejectionLogThrottleSeconds = 1f;

        private static readonly Dictionary<ulong, ServerSession> ServerSessions = new Dictionary<ulong, ServerSession>();
        private static readonly Dictionary<ulong, PresentationSession> Presentations = new Dictionary<ulong, PresentationSession>();
        private static readonly HashSet<ulong> PendingSnapshotPlayers = new HashSet<ulong>();
        // A session of any presentation kind on a player's body holds it against a fist restart.
        private static readonly InteractionAnimationPresentationKind[] PresentationKinds =
            (InteractionAnimationPresentationKind[])Enum.GetValues(typeof(InteractionAnimationPresentationKind));
        private static readonly NativeFistFractionalDamage<EnemyAI> FractionalEnemyDamage = new NativeFistFractionalDamage<EnemyAI>();
        private static readonly System.Reflection.FieldInfo NutcrackerIsInspectingField =
            AccessTools.Field(typeof(NutcrackerEnemyAI), "isInspecting");
        private static readonly System.Reflection.MethodInfo BushWolfHitTongueLocalClientMethod =
            AccessTools.Method(typeof(BushWolfEnemy), "HitTongueLocalClient");
        private static readonly System.Reflection.FieldInfo BushWolfDraggingField =
            AccessTools.Field(typeof(BushWolfEnemy), "dragging");
        private static readonly System.Reflection.FieldInfo BushWolfStartedShootingTongueField =
            AccessTools.Field(typeof(BushWolfEnemy), "startedShootingTongue");
        // F-FIST-6: cached so the per-punch stale sweep never allocates a closure.
        private static readonly Predicate<EnemyAI> StaleFractionalTarget =
            enemy => enemy == null || enemy.isEnemyDead;
        private static readonly BundledAudioClips FistAudio = new BundledAudioClips(NativeFistImpactAudioRules.BundleFileName, "Y4NGZUpgrades.FistAudio");

        private static bool _messagesRegistered;
        private static NetworkManager callbackManager;
        private static bool packRegistered;
        private static bool missingManifestLogged;
        private static float nextPackRegistrationAttemptAt;
        private static uint nextLocalSequence = 1;
        private static NativeFistPhase localPhase = NativeFistPhase.Inactive;
        // The sequence of the owner's last own leave request (sprint put-away or interrupt).
        private static bool hasLocalLeaveSequence;
        private static uint localLeaveSequence;
        private static NativeFistHand localNextHand = NativeFistHand.Left;
        private static uint localActivePunchSequence;
        private static int localGeneration;
        private static float localNextPunchAllowedAt;
        // Unscaled time before which a raise click is ignored: the end of the last sprint put-away.
        private static float localRaiseAllowedAt;
        private static AudioClip vanillaSwingClip;
        private static bool vanillaAudioResolved;
        private static bool vanillaAudioFailureLogged;
        private static bool presentationUnavailableTipShown;
        private static bool presentationStartFailureLogged;
        private static bool presentationStartWaitLogged;
        private static string lastRejectionReason;
        private static float nextRejectionLogAt;

        private sealed class ServerSession
        {
            internal readonly NativeFistSessionModel Model = new NativeFistSessionModel();
            internal Vector3 QueuedOrigin;
            internal Vector3 QueuedForward;
            internal uint ActivePunchSequence;
        }

        /// <summary>
        /// One player's fist presentation on this client. The record also stands without a
        /// session (no pack, a refused start): it keeps phase tracking and punch-sequence
        /// de-duplication, so a punch is never presented twice by owner prediction and then again
        /// by the authoritative event. The fields from <see cref="Viewmodel"/> to
        /// <see cref="SwapPending"/> belong to one session and start over in <see cref="Bind"/>.
        /// </summary>
        private sealed class PresentationSession
        {
            internal InteractionAnimationHandle Handle = InteractionAnimationHandle.Empty;
            // The live session is the local first-person viewmodel (triggers and the wall bool),
            // not a body session (the two int parameters).
            internal bool Viewmodel;
            // The viewmodel has left its controller's Hidden state (the first Enter or SyncIdle
            // fired on it); it never gets either again.
            internal bool LeftHidden;
            // The live session's graceful exit has begun; it is never begun twice.
            internal bool ExitBegun;
            // The wall bool last sent to this session, once one was sent.
            internal bool HasNearWall;
            internal bool NearWall;
            // The LateUpdate pass stopped a session of the other kind for the debug camera; the
            // wanted kind's start skips the restart throttle until a session binds, the library
            // refuses the start or the record is stopped.
            internal bool SwapPending;
            internal NativeFistPhase Phase = NativeFistPhase.Inactive;
            internal bool HasPunchSequence;
            internal uint LastPunchSequence;
            // The last start was refused for a reason other than a wait; the LateUpdate pass leaves
            // the record alone until an event, the owner's click or the snapshot starts it again, or
            // the debug camera changes the local player's wanted kind.
            internal bool StartRefused;
            // The kind the last refused start was for: the viewmodel, or a body session.
            internal bool RefusedViewmodel;
            internal float LastRestartAttemptAt = float.NegativeInfinity;
            // The body animator and controller UpperBodyEmotesLayer was read from; it is read
            // again when either changes.
            internal Animator WallAnimator;
            internal RuntimeAnimatorController WallController;
            internal int UpperBodyEmotesLayer = -1;

            /// <summary>Binds a started session, or none with <see cref="InteractionAnimationHandle.Empty"/>.</summary>
            internal void Bind(InteractionAnimationHandle handle, bool viewmodel)
            {
                Handle = handle;
                Viewmodel = viewmodel;
                LeftHidden = false;
                ExitBegun = false;
                HasNearWall = false;
                NearWall = false;
                SwapPending = false;
            }
        }

        [HarmonyPatch(typeof(PlayerControllerB), "ConnectClientToPlayerObject")]
        [HarmonyPostfix]
        private static void ConnectClientToPlayerObjectPostfix()
        {
            EnsurePackRegistered();
        }

        // Per-round reset, dispatched by RoundLifecycle.RoundStarted.
        internal static void OnRoundStarted()
        {
            ResetRuntime(false);
            EnsurePackRegistered();
        }

        internal static void OnRunReset() => ResetRuntime(false);

        internal static void OnDisconnected() => ResetRuntime(true);

        /// <summary>Use vanilla's LMB activation path; RMB/scanning is never subscribed or patched.</summary>
        [HarmonyPatch(typeof(PlayerControllerB), "ActivateItem_performed")]
        [HarmonyPrefix]
        private static bool ActivateItemPerformedPrefix(PlayerControllerB __instance, InputAction.CallbackContext context)
        {
            if (__instance == null || __instance != GameNetworkManager.Instance?.localPlayerController)
                return true;
            // The drone pilot owns LMB (Flame). The capture prefix already refused vanilla's
            // activation, but HarmonyX still runs this one: no punch.
            if (CourierDronePatch.IsLocalInputCapturedFor(__instance))
                return false;
            if (!context.performed || !NativeFistsUpgrade.IsUnlocked())
                return true;
            if (!CanUseFists(__instance, true, "local-activate"))
                return true;

            try
            {
                EnsurePackRegistered();
                if (localPhase == NativeFistPhase.Inactive)
                {
                    if (!NativeFistsPresentationRules.MayRaiseAfterSprintExit(Time.realtimeSinceStartup, localRaiseAllowedAt))
                        return false;
                    ShadowStepPatch.BreakCloakForAction(__instance);
                    uint stateSequence = NextLocalSequence();
                    uint punchSequence = NextLocalSequence();
                    localPhase = NativeFistPhase.Equipping;
                    localNextHand = NativeFistHand.Right;
                    localGeneration++;
                    int generation = localGeneration;
                    PresentEquip(__instance);
                    SendStateRequest(stateSequence, true);
                    SendPunchRequest(punchSequence, __instance);
                    Host()?.StartCoroutine(PredictInitialPunch(punchSequence, generation));
                    return false;
                }

                if (localPhase != NativeFistPhase.Idle || Time.realtimeSinceStartup + 0.0001f < localNextPunchAllowedAt)
                    return false;

                ShadowStepPatch.BreakCloakForAction(__instance);
                uint sequence = NextLocalSequence();
                NativeFistHand hand = localNextHand;
                localNextHand = hand == NativeFistHand.Left ? NativeFistHand.Right : NativeFistHand.Left;
                PresentPunch(__instance.actualClientId, sequence, hand);
                SendPunchRequest(sequence, __instance);
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log?.LogError("NativeFists: local activation failed: " + e);
                InterruptLocal(true);
                return false;
            }
        }

        /// <summary>Only the actual punch window suppresses pickup; every other fist phase yields.</summary>
        [HarmonyPatch(typeof(PlayerControllerB), "BeginGrabObject")]
        [HarmonyPrefix]
        private static bool BeginGrabObjectPrefix(PlayerControllerB __instance)
        {
            if (__instance == null || __instance != GameNetworkManager.Instance?.localPlayerController)
                return true;
            if (localPhase == NativeFistPhase.Punching)
                return false;
            if (localPhase != NativeFistPhase.Inactive)
                InterruptLocal(true);
            return true;
        }

        [HarmonyPatch(typeof(PlayerControllerB), "LateUpdate")]
        [HarmonyPostfix]
        private static void PlayerLateUpdatePostfix(PlayerControllerB __instance)
        {
            // Every step below reaches its state through actualClientId. Only the player object
            // that id resolves to, as for every event, acts on it: never an unused or left slot
            // that carries the same id.
            if (__instance == null || ResolvePlayer(__instance.actualClientId) != __instance)
                return;
            RetryPendingSnapshot(__instance);
            if (__instance == GameNetworkManager.Instance?.localPlayerController &&
                localPhase != NativeFistPhase.Inactive)
            {
                if (__instance.isSprinting)
                    BeginLocalSprintExit(__instance);
                else if (!CanUseFists(__instance, true, "local-update"))
                    InterruptLocal(true);
            }
            UpdateServerSession(__instance);
            // After the host's checks: an interrupt they broadcast in this call never stops a
            // session this call has just started.
            RestartLostPresentation(__instance);
            if (Presentations.TryGetValue(__instance.actualClientId, out PresentationSession presentation))
                UpdateNearWall(__instance, presentation);
        }

        private static void UpdateServerSession(PlayerControllerB player)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer)
                return;
            ulong clientId = player.actualClientId;
            if (!ServerSessions.TryGetValue(clientId, out ServerSession session) || session.Model.Phase == NativeFistPhase.Inactive)
                return;
            if (player.isSprinting)
            {
                BeginServerUnequip(clientId, session);
                return;
            }
            if (!CanUseFists(player, true, "server-update") || UpgradeTierSync.GetTier(clientId, NativeFistsUpgrade.UPGRADE_ID) <= 0)
            {
                InterruptServer(clientId, session);
                return;
            }
            if (session.Model.ShouldBeginUnequip(NetworkTime()))
                BeginServerUnequip(clientId, session);
        }

        [HarmonyPatch(typeof(PlayerControllerB), "KillPlayer")]
        [HarmonyPostfix]
        private static void KillPlayerPostfix(PlayerControllerB __instance)
        {
            if (__instance == null || !__instance.isPlayerDead)
                return;
            ulong clientId = __instance.actualClientId;
            if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer && ServerSessions.TryGetValue(clientId, out ServerSession session))
                InterruptServer(clientId, session);
            StopPresentation(clientId, true);
            if (__instance == GameNetworkManager.Instance?.localPlayerController)
                ResetLocalState();
        }

        private static IEnumerator PredictInitialPunch(uint sequence, int generation)
        {
            yield return new WaitForSeconds((float)NativeFistSessionModel.InitialPunchLeadSeconds);
            if (generation != localGeneration || localPhase == NativeFistPhase.Inactive || localPhase == NativeFistPhase.Unequipping)
                yield break;
            PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController;
            if (local != null)
                PresentPunch(local.actualClientId, sequence, NativeFistHand.Left);
        }

        private static IEnumerator PredictPunchFinished(uint sequence, int generation)
        {
            yield return new WaitForSeconds((float)NativeFistSessionModel.PunchCadenceSeconds);
            if (generation == localGeneration && localPhase == NativeFistPhase.Punching && localActivePunchSequence == sequence)
            {
                localPhase = NativeFistPhase.Idle;
                PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController;
                if (local != null && Presentations.TryGetValue(local.actualClientId, out PresentationSession presentation) &&
                    presentation.Phase == NativeFistPhase.Punching && presentation.LastPunchSequence == sequence)
                {
                    // This is exactly the authored 0.75 s cadence, never an early contact or a
                    // shortened clip. Returning a body controller to the guard here avoids the final
                    // punch frame lingering while the server's Idle event travels back to the
                    // owner; the viewmodel's controller returns from the punch by itself.
                    presentation.Phase = NativeFistPhase.Idle;
                    SetIdleParameters(presentation);
                }
            }
        }

        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            CustomMessagingManager messaging = network.CustomMessagingManager;
            DetachConnectionCallbacks();
            if (network.IsServer)
            {
                messaging.RegisterNamedMessageHandler(StateRequestMessage, OnStateRequest);
                messaging.RegisterNamedMessageHandler(SprintExitRequestMessage, OnSprintExitRequest);
                messaging.RegisterNamedMessageHandler(PunchRequestMessage, OnPunchRequest);
            }
            messaging.RegisterNamedMessageHandler(EventMessage, OnEvent);
            messaging.RegisterNamedMessageHandler(ImpactMessage, OnImpact);
            messaging.RegisterNamedMessageHandler(SnapshotMessage, OnSnapshot);
            messaging.RegisterNamedMessageHandler(HitConfirmMessage, OnHitConfirm);
            network.OnClientConnectedCallback += OnClientConnected;
            network.OnClientDisconnectCallback += OnClientDisconnected;
            callbackManager = network;
            Plugin.Log?.LogInfo("NativeFists: reliable-sequenced handlers registered.");
            _messagesRegistered = true;
        }

        private static void DetachConnectionCallbacks()
        {
            if (callbackManager != null)
            {
                callbackManager.OnClientConnectedCallback -= OnClientConnected;
                callbackManager.OnClientDisconnectCallback -= OnClientDisconnected;
            }
            callbackManager = null;
        }

        private static void OnClientConnected(ulong clientId)
        {
            if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer)
                Host()?.StartCoroutine(SendSnapshotAfterJoin(clientId));
        }

        private static IEnumerator SendSnapshotAfterJoin(ulong clientId)
        {
            // The connection callback precedes ConnectClientToPlayerObject on a late joiner.
            // Delay the snapshot until its named-message handlers and player object exist.
            float deadline = Time.realtimeSinceStartup + 5f;
            while (Time.realtimeSinceStartup < deadline && ResolvePlayer(clientId) == null)
                yield return null;
            yield return new WaitForSeconds(0.25f);
            if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer &&
                NetworkManager.Singleton.ConnectedClients.ContainsKey(clientId))
                SendSnapshot(clientId);
        }

        private static void OnClientDisconnected(ulong clientId)
        {
            // F-FIST-8: InterruptServer interrupts *and* publishes Inactive. The bare Interrupt()
            // this used to do left every other client holding a third-person fist presentation for
            // a player who is already gone, until the next ResetRuntime tore it down.
            if (ServerSessions.TryGetValue(clientId, out ServerSession session))
            {
                InterruptServer(clientId, session);
                // Bump the generation for an already-inactive session too, so a pending
                // FinishServerUnequip cannot resolve for a client that is gone.
                session.Model.Interrupt();
            }
            ServerSessions.Remove(clientId);
            PendingSnapshotPlayers.Remove(clientId);
            StopPresentation(clientId, true);
        }

        private static void SendStateRequest(uint sequence, bool desiredActive)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network?.CustomMessagingManager == null)
                return;
            using (var writer = new FastBufferWriter(5, Allocator.Temp))
            {
                writer.WriteValueSafe(sequence);
                writer.WriteValueSafe(desiredActive);
                network.CustomMessagingManager.SendNamedMessage(StateRequestMessage, NetworkManager.ServerClientId, writer, NetworkDelivery.ReliableSequenced);
            }
        }

        private static void SendSprintExitRequest(uint sequence)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network?.CustomMessagingManager == null)
                return;
            using (var writer = new FastBufferWriter(4, Allocator.Temp))
            {
                writer.WriteValueSafe(sequence);
                network.CustomMessagingManager.SendNamedMessage(
                    SprintExitRequestMessage,
                    NetworkManager.ServerClientId,
                    writer,
                    NetworkDelivery.ReliableSequenced);
            }
        }

        private static void SendPunchRequest(uint sequence, PlayerControllerB player)
        {
            NetworkManager network = NetworkManager.Singleton;
            Transform camera = player?.gameplayCamera != null ? player.gameplayCamera.transform : null;
            if (network?.CustomMessagingManager == null || camera == null)
                return;
            Vector3 origin = camera.position;
            Vector3 forward = camera.forward.normalized;
            using (var writer = new FastBufferWriter(32, Allocator.Temp))
            {
                writer.WriteValueSafe(sequence);
                writer.WriteValueSafe(origin);
                writer.WriteValueSafe(forward);
                network.CustomMessagingManager.SendNamedMessage(PunchRequestMessage, NetworkManager.ServerClientId, writer, NetworkDelivery.ReliableSequenced);
            }
        }

        private static void OnStateRequest(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer)
                return;
            try
            {
                reader.ReadValueSafe(out uint sequence);
                reader.ReadValueSafe(out bool desiredActive);
                PlayerControllerB player = ResolvePlayer(senderClientId);
                if (player == null || player.actualClientId != senderClientId)
                    return;
                ServerSession session = GetServerSession(senderClientId);
                if (!desiredActive)
                {
                    if (session.Model.TrySetActive(sequence, false))
                        BroadcastEvent(senderClientId, sequence, NativeFistPhase.Inactive, NativeFistHand.None);
                    return;
                }
                if (UpgradeTierSync.GetTier(senderClientId, NativeFistsUpgrade.UPGRADE_ID) <= 0 ||
                    !CanUseFists(player, true, "server-activate"))
                {
                    BroadcastEvent(senderClientId, sequence, NativeFistPhase.Inactive, NativeFistHand.None);
                    return;
                }
                if (!session.Model.TrySetActive(sequence, true))
                    return;
                BroadcastEvent(senderClientId, sequence, NativeFistPhase.Equipping, NativeFistHand.None);
                int generation = session.Model.Generation;
                Host()?.StartCoroutine(FinishServerEquip(senderClientId, session, generation));
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("NativeFists: invalid StateRequest: " + e.Message);
            }
        }

        private static void OnSprintExitRequest(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer)
                return;
            try
            {
                reader.ReadValueSafe(out uint sequence);
                PlayerControllerB player = ResolvePlayer(senderClientId);
                if (player == null || player.actualClientId != senderClientId)
                    return;
                ServerSession session = GetServerSession(senderClientId);
                BeginServerUnequip(senderClientId, session, sequence);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("NativeFists: invalid SprintExitRequest: " + e.Message);
            }
        }

        private static void OnPunchRequest(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer)
                return;
            try
            {
                reader.ReadValueSafe(out uint sequence);
                reader.ReadValueSafe(out Vector3 origin);
                reader.ReadValueSafe(out Vector3 forward);
                PlayerControllerB player = ResolvePlayer(senderClientId);
                if (player == null || player.actualClientId != senderClientId)
                    return;
                ServerSession session = GetServerSession(senderClientId);
                if (UpgradeTierSync.GetTier(senderClientId, NativeFistsUpgrade.UPGRADE_ID) <= 0 ||
                    !CanUseFists(player, true, "server-punch") ||
                    !ValidateAim(senderClientId, player, origin, forward))
                {
                    BroadcastEvent(senderClientId, sequence, session.Model.Phase,
                        session.Model.ActiveHand);
                    return;
                }
                NativeFistPhase before = session.Model.Phase;
                origin = ServerAimOrigin(player);
                forward.Normalize();
                if (!session.Model.TryQueueOrStartPunch(sequence, NetworkTime(), out NativeFistHand hand))
                    return;
                if (before == NativeFistPhase.Equipping)
                {
                    session.QueuedOrigin = origin;
                    session.QueuedForward = forward;
                    return;
                }
                StartServerPunch(senderClientId, session, sequence, hand, origin, forward);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("NativeFists: invalid PunchRequest: " + e.Message);
            }
        }

        private static IEnumerator FinishServerEquip(ulong clientId, ServerSession session, int generation)
        {
            yield return new WaitForSeconds((float)NativeFistSessionModel.InitialPunchLeadSeconds);
            if (session == null || session.Model.Generation != generation || session.Model.Phase != NativeFistPhase.Equipping)
                yield break;
            if (!session.Model.FinishEquip(NetworkTime(), out uint sequence, out NativeFistHand hand))
                yield break;
            if (hand == NativeFistHand.None)
            {
                BroadcastEvent(clientId, sequence, NativeFistPhase.Idle, NativeFistHand.None);
                BeginServerUnequip(clientId, session);
                yield break;
            }
            StartServerPunch(clientId, session, sequence, hand, session.QueuedOrigin, session.QueuedForward);
        }

        private static void StartServerPunch(ulong clientId, ServerSession session, uint sequence, NativeFistHand hand, Vector3 origin, Vector3 forward)
        {
            session.ActivePunchSequence = sequence;
            int generation = session.Model.Generation;
            BroadcastEvent(clientId, sequence, NativeFistPhase.Punching, hand);
            Host()?.StartCoroutine(ResolveServerPunch(clientId, session, sequence, origin, forward, generation));
        }

        private static IEnumerator ResolveServerPunch(ulong clientId, ServerSession session, uint sequence, Vector3 origin, Vector3 forward, int generation)
        {
            yield return new WaitForSeconds((float)NativeFistSessionModel.PunchContactSeconds);
            if (!IsCurrentPunch(session, sequence, generation))
                yield break;
            PlayerControllerB attacker = ResolvePlayer(clientId);
            if (attacker == null)
            {
                InterruptServer(clientId, session);
                yield break;
            }
            if (attacker.isSprinting)
            {
                BeginServerUnequip(clientId, session);
                yield break;
            }
            if (!CanUseFists(attacker, true, "server-contact"))
            {
                InterruptServer(clientId, session);
                yield break;
            }
            ResolveAuthoritativeHit(clientId, sequence, attacker, origin, forward);
            yield return new WaitForSeconds((float)(NativeFistSessionModel.PunchCadenceSeconds - NativeFistSessionModel.PunchContactSeconds));
            if (!IsCurrentPunch(session, sequence, generation))
                yield break;
            if (session.Model.FinishPunch())
                BroadcastEvent(clientId, sequence, NativeFistPhase.Idle, NativeFistHand.None);
        }

        private static bool IsCurrentPunch(ServerSession session, uint sequence, int generation)
        {
            return session != null && session.Model.Generation == generation && session.Model.Phase == NativeFistPhase.Punching && session.ActivePunchSequence == sequence;
        }

        private static void BeginServerUnequip(
            ulong clientId,
            ServerSession session,
            uint? requestedSequence = null)
        {
            if (session == null)
                return;
            bool began = requestedSequence.HasValue
                ? session.Model.TryBeginUnequip(requestedSequence.Value)
                : session.Model.BeginUnequip();
            if (!began)
                return;
            int generation = session.Model.Generation;
            uint sequence = requestedSequence ?? session.Model.LastPunchSequence;
            BroadcastEvent(clientId, sequence, NativeFistPhase.Unequipping, NativeFistHand.None);
            Host()?.StartCoroutine(FinishServerUnequip(clientId, session, sequence, generation));
        }

        private static IEnumerator FinishServerUnequip(ulong clientId, ServerSession session, uint sequence, int generation)
        {
            yield return new WaitForSeconds((float)NativeFistSessionModel.UnequipSeconds);
            if (session == null || session.Model.Generation != generation || session.Model.Phase != NativeFistPhase.Unequipping)
                yield break;
            session.Model.FinishUnequip();
            BroadcastEvent(clientId, sequence, NativeFistPhase.Inactive, NativeFistHand.None);
        }

        private static void InterruptServer(ulong clientId, ServerSession session)
        {
            if (session == null || session.Model.Phase == NativeFistPhase.Inactive)
                return;
            uint sequence = session.Model.LastStateSequence;
            session.Model.Interrupt();
            BroadcastEvent(clientId, sequence, NativeFistPhase.Inactive, NativeFistHand.None);
        }

        private static void ResolveAuthoritativeHit(ulong clientId, uint sequence, PlayerControllerB attacker, Vector3 origin, Vector3 forward)
        {
            forward.Normalize();
            // F-FIST-6: sweep remainders whose enemy died or despawned. Punches are 0.75 s apart, so
            // this is nowhere near a per-frame path, and it stops destroyed EnemyAI references from
            // living in the accumulator until the next ResetRuntime.
            FractionalEnemyDamage.PurgeTargets(StaleFractionalTarget);
            RaycastHit[] hits = Physics.SphereCastAll(origin, SphereRadiusMeters, forward, RangeMeters, CollisionMask, QueryTriggerInteraction.Collide);
            Array.Sort(hits, (left, right) => left.distance.CompareTo(right.distance));
            for (int i = 0; i < hits.Length; i++)
            {
                RaycastHit hit = hits[i];
                Collider collider = hit.collider;
                if (collider == null)
                    continue;
                Vector3 point = hit.point == Vector3.zero ? collider.ClosestPoint(origin + forward * Mathf.Max(hit.distance, 0.01f)) : hit.point;
                int layer = collider.gameObject.layer;
                if ((layer == 8 || layer == 11) && !collider.isTrigger)
                {
                    BroadcastImpact(clientId, sequence, NativeFistHitKind.Surface, FistSurfaceClassifier.ResolveSurfaceIndex(collider), point);
                    EmitAuthorityNoise(attacker, point);
                    return;
                }

                if (!IsWorldBlocked(origin, point) && TryHitClingingTongue(collider, attacker))
                {
                    BroadcastImpact(clientId, sequence, NativeFistHitKind.ClingingEnemy, FistSurfaceClassifier.UnknownSurface, point);
                    EmitAuthorityNoise(attacker, point);
                    return;
                }
                PlayerControllerB targetPlayer = collider.GetComponent<PlayerControllerB>() ?? collider.GetComponentInParent<PlayerControllerB>();
                EnemyAICollisionDetect collision = collider.GetComponent<EnemyAICollisionDetect>() ?? collider.GetComponentInParent<EnemyAICollisionDetect>();
                EnemyAI enemy = collision != null ? collision.mainScript : collider.GetComponent<EnemyAI>() ?? collider.GetComponentInParent<EnemyAI>();
                if (enemy != null)
                {
                    if (IsWorldBlocked(origin, point))
                        continue;
                    if (enemy.isEnemyDead)
                    {
                        FractionalEnemyDamage.Remove(enemy);
                        continue;
                    }
                    if (StartOfRound.Instance.hangarDoorsClosed && enemy.isInsidePlayerShip != attacker.isInHangarShipRoom)
                        continue;
                    bool clinging = IsClingingEnemy(enemy, attacker);
                    int tier = UpgradeTierSync.GetTier(clientId, NativeFistsUpgrade.UPGRADE_ID);
                    bool canDamage = CanDamageEnemy(enemy);
                    int wholeDamage = canDamage
                        ? FractionalEnemyDamage.Add(clientId, enemy, NativeFistsUpgrade.GetDamageForTier(tier))
                        : 0;
                    // F-FIST-6/F-FIST-10: always enter vanilla HitEnemy, even for a sub-threshold
                    // level-1 punch or an armoured Nutcracker. A shovel that deals no damage still
                    // plays the body/armour clip and still aggros (HoarderBugAI.angryAtPlayer,
                    // NutcrackerEnemyAI.SeeMovingThreatServerRpc); short-circuiting on zero made half
                    // the level-1 punches and every armour bounce completely inert.
                    ApplyMirroredHitEnemy(enemy, wholeDamage, attacker);
                    if (enemy.isEnemyDead)
                        FractionalEnemyDamage.Remove(enemy);
                    NativeFistHitKind kind = clinging ? NativeFistHitKind.ClingingEnemy : NativeFistHitKind.Enemy;
                    BroadcastImpact(clientId, sequence, kind, FistSurfaceClassifier.UnknownSurface, point);
                    EmitAuthorityNoise(attacker, point);
                    return;
                }

                if (targetPlayer == attacker || IsWorldBlocked(origin, point))
                    continue;
                if (targetPlayer != null && targetPlayer.isPlayerControlled && !targetPlayer.isPlayerDead && !targetPlayer.inAnimationWithEnemy)
                {
                    targetPlayer.DamagePlayerFromOtherClientClientRpc(PlayerDamage, forward, (int)attacker.playerClientId, Mathf.Max(0, targetPlayer.health - PlayerDamage));
                    BroadcastImpact(clientId, sequence, NativeFistHitKind.Player, FistSurfaceClassifier.UnknownSurface, point);
                    EmitAuthorityNoise(attacker, point);
                    return;
                }
            }
            BroadcastImpact(clientId, sequence, NativeFistHitKind.Miss, FistSurfaceClassifier.UnknownSurface, origin + forward * RangeMeters);
        }

        /// <summary>
        /// F-FIST-17: routes one authoritative enemy hit the way vanilla
        /// <c>EnemyAI.HitEnemyOnLocalClient</c> routes a shovel swing, so every peer applies each
        /// punch exactly once, credited to the puncher. F-FIST-1 mirrored with the host's own id,
        /// which stopped the host applying its punches twice (it also runs the ClientRpc body
        /// locally) but made every client, the puncher included, apply a client's punch credited to
        /// the host. XP and kill attribution only record a <c>HitEnemy</c> whose
        /// <c>playerWhoHit</c> is the local player, so a client's punch kills earned that client
        /// nothing. The RPC now carries the attacker's slot (vanilla <c>HitEnemyClientRpc</c> skips
        /// that peer and credits it everywhere else), the host calls <c>HitEnemy</c> itself only
        /// when it is the puncher, and a client puncher gets its own copy through HitConfirm.
        /// </summary>
        private static void ApplyMirroredHitEnemy(EnemyAI enemy, int damage, PlayerControllerB attacker)
        {
            if (enemy == null || attacker == null)
                return;
            PlayerControllerB hostPlayer = GameNetworkManager.Instance?.localPlayerController;
            // Vanilla's HitEnemyClientRpc body dereferences localPlayerController, so with no local
            // player on the server the hit applies on the server only, as before F-FIST-17.
            if (hostPlayer == null)
            {
                enemy.HitEnemy(damage, attacker, true, 1);
                return;
            }
            int hostSlot = (int)hostPlayer.playerClientId;
            int attackerSlot = (int)attacker.playerClientId;
            NativeFistHitRoute route = NativeFistHitRoute.For(attackerSlot, hostSlot);
            if (route.ConfirmToAttacker)
                SendHitConfirm(attacker, enemy, damage, attackerSlot);
            // RPC before the host's own HitEnemy, so an enemy override that throws on the host
            // cannot cost the clients their copy.
            enemy.HitEnemyClientRpc(damage, route.RpcPlayerWhoHit, true, 1);
            if (route.HostAppliesDirectly)
                enemy.HitEnemy(damage, attacker, true, 1);
        }

        private static bool CanDamageEnemy(EnemyAI enemy)
        {
            if (!(enemy is NutcrackerEnemyAI nutcracker))
                return true;
            bool isInspecting = NutcrackerIsInspectingField != null &&
                                NutcrackerIsInspectingField.GetValue(nutcracker) is bool value && value;
            return isInspecting || nutcracker.currentBehaviourStateIndex == 2;
        }

        private static bool IsClingingEnemy(EnemyAI enemy, PlayerControllerB player)
        {
            if (enemy is CentipedeAI centipede)
                return centipede.clingingToPlayer == player;
            if (enemy is FlowerSnakeEnemy flowerSnake)
                return flowerSnake.clingingToPlayer == player;
            return false;
        }

        private static bool TryHitClingingTongue(Collider collider, PlayerControllerB attacker)
        {
            BushWolfTongueCollider tongue = collider.GetComponent<BushWolfTongueCollider>() ??
                                             collider.GetComponentInParent<BushWolfTongueCollider>();
            BushWolfEnemy bushWolf = tongue != null ? tongue.bushWolfScript : null;
            if (bushWolf == null || bushWolf.draggingPlayer != attacker ||
                BushWolfHitTongueLocalClientMethod == null)
                return false;
            // F-FIST-7: vanilla BushWolfEnemy.HitTongue refuses the hit unless the wolf is actually
            // reeling a player in and the tongue is not still being shot out. The fist path only
            // checked draggingPlayer, so a mid-shot tongue could be "hit".
            if (!IsBushWolfTongueHittable(bushWolf))
                return false;

            try
            {
                // HitTongue normally starts on the attacking client. Native fists start on the
                // server, so apply the vanilla local primitive there and mirror it to every client.
                BushWolfHitTongueLocalClientMethod.Invoke(bushWolf, null);
                // F-FIST-7: same double-apply as F-FIST-1 - HitTongueClientRpc runs
                // HitTongueLocalClient on every receiver whose id differs from playerWhoHit, and the
                // host executes the RPC body locally, so -1 replayed the hit SFX and the behaviour
                // state switch on the host. Skip the host's own local player.
                PlayerControllerB localPlayer = GameNetworkManager.Instance?.localPlayerController;
                if (localPlayer != null)
                    bushWolf.HitTongueClientRpc((int)localPlayer.playerClientId);
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("NativeFists: fox tongue hit failed: " + e.Message);
                return false;
            }
        }

        /// <summary>Mirrors vanilla <c>BushWolfEnemy.HitTongue</c>'s own guard (#F-FIST-7).</summary>
        private static bool IsBushWolfTongueHittable(BushWolfEnemy bushWolf)
        {
            if (BushWolfDraggingField == null || BushWolfStartedShootingTongueField == null)
                return true;
            bool dragging = BushWolfDraggingField.GetValue(bushWolf) is bool draggingValue && draggingValue;
            bool startedShootingTongue =
                BushWolfStartedShootingTongueField.GetValue(bushWolf) is bool shootingValue && shootingValue;
            return dragging && !startedShootingTongue;
        }

        private static bool IsWorldBlocked(Vector3 origin, Vector3 point)
        {
            return point != Vector3.zero && StartOfRound.Instance != null && Physics.Linecast(origin, point, StartOfRound.Instance.collidersAndRoomMaskAndDefault, QueryTriggerInteraction.Ignore);
        }

        private static void EmitAuthorityNoise(PlayerControllerB attacker, Vector3 point)
        {
            RoundManager.Instance?.PlayAudibleNoise(point, 17f, 0.8f, 0, attacker != null && attacker.isInElevator && StartOfRound.Instance != null && StartOfRound.Instance.hangarDoorsClosed, FistNoiseId);
        }

        private static void BroadcastEvent(ulong playerId, uint sequence, NativeFistPhase phase, NativeFistHand hand)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network?.CustomMessagingManager == null || !network.IsServer)
                return;
            using (var writer = new FastBufferWriter(14, Allocator.Temp))
            {
                writer.WriteValueSafe(playerId);
                writer.WriteValueSafe(sequence);
                writer.WriteValueSafe((byte)phase);
                writer.WriteValueSafe((byte)hand);
                network.CustomMessagingManager.SendNamedMessageToAll(EventMessage, writer, NetworkDelivery.ReliableSequenced);
            }
        }

        private static void OnEvent(ulong senderClientId, FastBufferReader reader)
        {
            if (senderClientId != NetworkManager.ServerClientId)
                return;
            try
            {
                reader.ReadValueSafe(out ulong playerId);
                reader.ReadValueSafe(out uint sequence);
                reader.ReadValueSafe(out byte phaseValue);
                reader.ReadValueSafe(out byte handValue);
                if (phaseValue > (byte)NativeFistPhase.Unequipping || handValue > (byte)NativeFistHand.Right)
                    return;
                ApplyAuthoritativeEvent(playerId, sequence, (NativeFistPhase)phaseValue, (NativeFistHand)handValue);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("NativeFists: invalid Event: " + e.Message);
            }
        }

        private static void ApplyAuthoritativeEvent(ulong playerId, uint sequence, NativeFistPhase phase, NativeFistHand hand)
        {
            PlayerControllerB player = ResolvePlayer(playerId);
            if (player == null)
            {
                // The pending set holds only players who still have fists out when they resolve.
                if (phase == NativeFistPhase.Inactive || phase == NativeFistPhase.Unequipping)
                    PendingSnapshotPlayers.Remove(playerId);
                else
                    PendingSnapshotPlayers.Add(playerId);
                return;
            }
            bool local = player == GameNetworkManager.Instance?.localPlayerController;
            // The owner leaves Inactive only through its own click. While it is Inactive, an event
            // older than its last own leave echoes the session it left and is dropped; a newer one
            // answers a click whose raise a stale Inactive cut, and applies.
            if (local && localPhase == NativeFistPhase.Inactive && phase != NativeFistPhase.Inactive &&
                !NativeFistsPresentationRules.IsEventAfterLeave(hasLocalLeaveSequence, localLeaveSequence, sequence))
                return;
            // A guard event for an older punch never cuts the owner's chained punch now playing.
            if (local && phase == NativeFistPhase.Idle &&
                Presentations.TryGetValue(playerId, out PresentationSession current) &&
                NativeFistsPresentationRules.IsStaleIdle(current.HasPunchSequence, current.LastPunchSequence, sequence))
                return;
            if (phase == NativeFistPhase.Inactive)
                StopPresentation(playerId, true);
            else
            {
                if (phase == NativeFistPhase.Equipping)
                    PresentEquip(player);
                else if (phase == NativeFistPhase.Punching)
                    PresentPunch(playerId, sequence, hand);
                else if (phase == NativeFistPhase.Idle)
                    PresentIdle(player);
                else
                    // A put-away never starts a session: it would begin its exit in the same call.
                    StopPresentation(playerId, false);
                if (Presentations.TryGetValue(playerId, out PresentationSession presentation))
                    presentation.Phase = phase;
            }
            if (local)
            {
                if (phase == NativeFistPhase.Unequipping && player.isSprinting)
                {
                    // Sprint is a one-way interruption locally. Keep input inactive while
                    // the presentation finishes its authored exit instead of re-entering
                    // the active fist state machine.
                    ResetLocalState();
                    return;
                }
                localPhase = phase;
                if (phase == NativeFistPhase.Punching)
                    localNextHand = hand == NativeFistHand.Left ? NativeFistHand.Right : NativeFistHand.Left;
                else if (phase == NativeFistPhase.Inactive)
                    ResetLocalState();
            }
        }

        /// <summary>
        /// Sends one resolved punch to every peer. The host picks the clip variant at random from
        /// the hit kind's fist clip family, so every peer plays the same clip; a kind with no
        /// family (a miss) sends <see cref="NativeFistImpactAudioRules.NoClip"/>.
        /// </summary>
        private static void BroadcastImpact(ulong playerId, uint sequence, NativeFistHitKind kind, int surfaceIndex, Vector3 point)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network?.CustomMessagingManager == null || !network.IsServer)
                return;
            int variants = NativeFistImpactAudioRules.Family(kind).Count;
            byte clipVariant = variants == 0 ? NativeFistImpactAudioRules.NoClip : (byte)UnityEngine.Random.Range(0, variants);
            using (var writer = new FastBufferWriter(32, Allocator.Temp))
            {
                writer.WriteValueSafe(playerId);
                writer.WriteValueSafe(sequence);
                writer.WriteValueSafe((byte)kind);
                writer.WriteValueSafe((short)surfaceIndex);
                writer.WriteValueSafe(clipVariant);
                writer.WriteValueSafe(point);
                network.CustomMessagingManager.SendNamedMessageToAll(ImpactMessage, writer, NetworkDelivery.ReliableSequenced);
            }
        }

        private static void OnImpact(ulong senderClientId, FastBufferReader reader)
        {
            if (senderClientId != NetworkManager.ServerClientId)
                return;
            try
            {
                reader.ReadValueSafe(out ulong playerId);
                reader.ReadValueSafe(out uint sequence);
                reader.ReadValueSafe(out byte kindValue);
                reader.ReadValueSafe(out short surfaceIndex);
                reader.ReadValueSafe(out byte clipVariant);
                reader.ReadValueSafe(out Vector3 point);
                if (kindValue <= (byte)NativeFistHitKind.Player)
                    PlayImpactPresentation(ResolvePlayer(playerId), (NativeFistHitKind)kindValue, surfaceIndex, clipVariant, point);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("NativeFists: invalid Impact: " + e.Message);
            }
        }

        private static void SendHitConfirm(PlayerControllerB attacker, EnemyAI enemy, int damage, int attackerSlot)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network?.CustomMessagingManager == null || !network.IsServer || attacker == null || enemy == null)
                return;
            using (var writer = new FastBufferWriter(16, Allocator.Temp))
            {
                writer.WriteValueSafe(enemy.NetworkObjectId);
                writer.WriteValueSafe(damage);
                writer.WriteValueSafe(attackerSlot);
                network.CustomMessagingManager.SendNamedMessage(HitConfirmMessage, attacker.actualClientId, writer, NetworkDelivery.ReliableSequenced);
            }
        }

        /// <summary>
        /// F-FIST-17: the punching client's own copy of its hit, credited to itself the way vanilla
        /// <c>EnemyAI.HitEnemyOnLocalClient</c> credits a shovel swing. HitEnemyClientRpc skips the
        /// puncher, so this is the only place that client applies the hit.
        /// </summary>
        private static void OnHitConfirm(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || senderClientId != NetworkManager.ServerClientId || network.IsServer)
                return;
            ulong enemyNetworkObjectId;
            int damage;
            int attackerSlot;
            try
            {
                reader.ReadValueSafe(out enemyNetworkObjectId);
                reader.ReadValueSafe(out damage);
                reader.ReadValueSafe(out attackerSlot);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("NativeFists: invalid HitConfirm: " + e.Message);
                return;
            }
            PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController;
            if (local == null || (int)local.playerClientId != attackerSlot)
                return;
            if (network.SpawnManager == null ||
                !network.SpawnManager.SpawnedObjects.TryGetValue(enemyNetworkObjectId, out NetworkObject networkObject) ||
                networkObject == null)
                return;
            EnemyAI enemy = networkObject.GetComponent<EnemyAI>();
            if (enemy != null)
                enemy.HitEnemy(damage, local, true, 1);
        }

        private static void SendSnapshot(ulong recipientClientId)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network?.CustomMessagingManager == null || !network.IsServer)
                return;
            var active = new List<ulong>();
            foreach (KeyValuePair<ulong, ServerSession> pair in ServerSessions)
            {
                NativeFistPhase phase = pair.Value.Model.Phase;
                if (phase != NativeFistPhase.Inactive && phase != NativeFistPhase.Unequipping)
                    active.Add(pair.Key);
            }
            using (var writer = new FastBufferWriter(2 + active.Count * 8, Allocator.Temp))
            {
                writer.WriteValueSafe((ushort)active.Count);
                for (int i = 0; i < active.Count; i++)
                    writer.WriteValueSafe(active[i]);
                network.CustomMessagingManager.SendNamedMessage(SnapshotMessage, recipientClientId, writer, NetworkDelivery.ReliableSequenced);
            }
        }

        private static void OnSnapshot(ulong senderClientId, FastBufferReader reader)
        {
            if (senderClientId != NetworkManager.ServerClientId)
                return;
            try
            {
                reader.ReadValueSafe(out ushort count);
                for (int i = 0; i < count; i++)
                {
                    reader.ReadValueSafe(out ulong playerId);
                    PlayerControllerB player = ResolvePlayer(playerId);
                    if (player == null)
                        PendingSnapshotPlayers.Add(playerId);
                    else
                        EnsurePresentation(player, true);
                }
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("NativeFists: invalid Snapshot: " + e.Message);
            }
        }

        private static void RetryPendingSnapshot(PlayerControllerB player)
        {
            if (player != null && PendingSnapshotPlayers.Remove(player.actualClientId))
                EnsurePresentation(player, true);
        }

        private static bool EnsurePackRegistered()
        {
            if (packRegistered)
                return true;
            if (Time.realtimeSinceStartup < nextPackRegistrationAttemptAt)
                return false;
            nextPackRegistrationAttemptAt = Time.realtimeSinceStartup + 2f;
            string root = Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? string.Empty;
            string firstPersonPath = Path.Combine(root, NativeFistsPresentationRules.FirstPersonManifestFile);
            string ownerPath = Path.Combine(root, NativeFistsPresentationRules.OwnerManifestFile);
            string remotePath = Path.Combine(root, NativeFistsPresentationRules.RemoteManifestFile);
            if (!File.Exists(firstPersonPath) || !File.Exists(ownerPath) || !File.Exists(remotePath))
            {
                if (!missingManifestLogged)
                {
                    missingManifestLogged = true;
                    ReportPresentationUnavailable(
                        "animation manifests missing; combat is active but presentation cannot start.");
                }
                return false;
            }
            try
            {
                var pack = new InteractionAnimationPackDefinition
                {
                    PackId = PackId,
                    Version = Plugin.Version,
                    AssetRootPath = root,
                    Interactions = new[]
                    {
                        new InteractionAnimationDefinition { InteractionId = NativeFistsPresentationRules.FirstPersonInteractionId, PresentationKind = InteractionAnimationPresentationKind.DedicatedLocalViewmodel, ManifestJson = File.ReadAllText(firstPersonPath) },
                        new InteractionAnimationDefinition { InteractionId = NativeFistsPresentationRules.OwnerInteractionId, PresentationKind = InteractionAnimationPresentationKind.BodyWorld, ManifestJson = File.ReadAllText(ownerPath) },
                        new InteractionAnimationDefinition { InteractionId = NativeFistsPresentationRules.RemoteInteractionId, PresentationKind = InteractionAnimationPresentationKind.BodyWorld, ManifestJson = File.ReadAllText(remotePath) },
                    },
                };
                if (!LCInteractionAnimationAPI.TryRegisterInteractionPack(pack, out string reason) && !string.Equals(reason, "pack_already_registered", StringComparison.OrdinalIgnoreCase))
                {
                    ReportPresentationUnavailable("pack registration failed: " + reason);
                    return false;
                }
                packRegistered = true;
                missingManifestLogged = false;
                presentationStartFailureLogged = false;
                PreloadPresentationAssets();
                return true;
            }
            catch (Exception e)
            {
                ReportPresentationUnavailable("pack registration failed: " + e.Message);
                return false;
            }
        }

        /// <summary>
        /// Runs once per registration, which is once per lobby on every machine: the player object's
        /// connect (host and client) and the round start register the pack first, so the fist
        /// bundles are loaded before any click and the first raise never loads one inside the
        /// input callback. The first-person bundle loads asynchronously; a start during that load
        /// is refused as a wait and retried. The library reuses a bundle it already holds, and keeps
        /// a preloaded first-person bundle loaded when a viewmodel stops.
        /// </summary>
        private static void PreloadPresentationAssets()
        {
            try
            {
                string[] interactionIds =
                {
                    NativeFistsPresentationRules.FirstPersonInteractionId,
                    NativeFistsPresentationRules.OwnerInteractionId,
                    NativeFistsPresentationRules.RemoteInteractionId,
                };
                for (int i = 0; i < interactionIds.Length; i++)
                {
                    if (!LCInteractionAnimationAPI.TryPreloadInteractionAssets(PackId, interactionIds[i], out string reason))
                        Plugin.Log?.LogWarning("NativeFists: preload of '" + interactionIds[i] + "' failed: " + reason);
                }
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("NativeFists: preload failed: " + e.Message);
            }
        }

        /// <summary>
        /// F-FIST-2: a failed pack registration or presentation start used to be a single LogWarning,
        /// and the punch then returned before it played anything. That is verbatim the reported
        /// "no fists or anything, but I could hear a shovel sound" failure: the player concluded the
        /// upgrade was dead while enemies were quietly taking damage. Say so loudly in the log and
        /// tell the player once, in the HUD, that only the visuals are missing.
        /// </summary>
        private static void ReportPresentationUnavailable(string detail)
        {
            Plugin.Log?.LogError("NativeFists: " + detail);
            if (presentationUnavailableTipShown)
                return;
            presentationUnavailableTipShown = true;
            HUDManager.Instance?.DisplayTip(
                "LETHAL HANDS",
                "Fist visuals are unavailable - punches still land. Check the BepInEx log.",
                true);
        }

        /// <summary>
        /// Returns the player's fist record, creating it when missing, and starts a session when
        /// none is live. Events, clicks and the late-join snapshot start here directly; a session
        /// lost later comes back through <see cref="RestartLostPresentation"/>.
        /// </summary>
        private static PresentationSession EnsurePresentation(PlayerControllerB player, bool lateJoin)
        {
            ulong playerId = player.actualClientId;
            if (!Presentations.TryGetValue(playerId, out PresentationSession presentation))
            {
                presentation = new PresentationSession
                {
                    Phase = lateJoin ? NativeFistPhase.Idle : NativeFistPhase.Equipping,
                };
                Presentations[playerId] = presentation;
            }
            else if (IsLive(presentation))
            {
                return presentation;
            }
            TryStartPresentation(player, presentation, lateJoin);
            // A late-join start shows the guard; every other caller presents its own phase.
            if (lateJoin)
                LeaveHidden(presentation, presentation.Phase);
            return presentation;
        }

        /// <summary>
        /// Raises the fists for an equip: the owner's first click or the host's Equipping event.
        /// A put-away still playing is stopped and left for the next LateUpdate pass to start
        /// again, so a fist session is never stopped and started in the same call. A viewmodel
        /// already out of Hidden gets nothing: only Hidden consumes Enter.
        /// </summary>
        private static void PresentEquip(PlayerControllerB player)
        {
            if (Presentations.TryGetValue(player.actualClientId, out PresentationSession presentation))
            {
                if (IsLive(presentation))
                {
                    if (presentation.Phase == NativeFistPhase.Unequipping)
                    {
                        LCInteractionAnimationAPI.TryStopInteraction(
                            presentation.Handle,
                            InteractionAnimationStopReason.Requested);
                        presentation.Bind(InteractionAnimationHandle.Empty, false);
                    }
                    else if (presentation.Viewmodel)
                    {
                        LeaveHidden(presentation, NativeFistPhase.Equipping);
                    }
                    else if (presentation.Phase != NativeFistPhase.Equipping)
                    {
                        LCInteractionAnimationAPI.TrySetInteractionInt(
                            presentation.Handle,
                            NativeFistsPresentationRules.GuardParameter,
                            NativeFistsPresentationRules.GuardRaise);
                    }
                    presentation.Phase = NativeFistPhase.Equipping;
                    return;
                }
                presentation.Phase = NativeFistPhase.Equipping;
            }
            LeaveHidden(EnsurePresentation(player, false), NativeFistPhase.Equipping);
        }

        /// <summary>
        /// Returns the fists to the guard for the host's Idle event. A viewmodel still in Hidden
        /// leaves it for the guard whatever the record's phase; once out of Hidden it gets nothing
        /// (<see cref="SetIdleParameters"/>).
        /// </summary>
        private static void PresentIdle(PlayerControllerB player)
        {
            PresentationSession presentation = EnsurePresentation(player, false);
            if (presentation.Viewmodel || presentation.Phase != NativeFistPhase.Idle)
                SetIdleParameters(presentation);
        }

        /// <summary>
        /// The one place a lost fist session comes back, for every player with a record, local or
        /// remote: the record wants fists, its last start was not refused for good, it has no live
        /// session, and nothing else holds that body
        /// (<see cref="NativeFistsPresentationRules.ShouldStartSession"/>). Those checks run every
        /// frame and call nothing in the library's start, so a record waiting behind another
        /// interaction starts on the first free frame. The library's start then runs at most once
        /// per <see cref="NativeFistsPresentationRules.RestartAttemptIntervalSeconds"/> per record:
        /// a record whose start was refused as a wait, or held back by the local slide or mantle
        /// (<see cref="TryStartPresentation"/>), is retried at most every 0.25 s, so it can return
        /// up to 0.25 s after the body is free. The session comes back in the guard, or raising for
        /// a record still equipping; a punch in flight is not replayed.
        /// For the local player the pass also follows the debug third-person camera
        /// (<see cref="NativeFistsPresentationRules.ShouldSwapKind"/>): a live session of the other
        /// kind is stopped and the wanted kind starts in the same pass, retried every frame until
        /// one starts, the library refuses it or the record is stopped. A lasting refusal holds
        /// only the kind it refused, so the camera's change lets the other kind start. The swap is
        /// this machine's presentation only: it sends nothing, and the record keeps its phase and
        /// punch sequence. A new viewmodel leaves Hidden by the record's phase.
        /// </summary>
        private static void RestartLostPresentation(PlayerControllerB player)
        {
            if (!Presentations.TryGetValue(player.actualClientId, out PresentationSession presentation))
                return;
            bool local = player == GameNetworkManager.Instance?.localPlayerController;
            bool handleActive = IsLive(presentation);
            // Only the local player's kind changes, with the debug camera.
            bool wantViewmodel = NativeFistsPresentationRules.UsesViewmodel(
                local,
                local && LedgeMantlePatch.IsDebugThirdPersonCamActive());
            presentation.StartRefused = NativeFistsPresentationRules.RefusalHolds(
                presentation.StartRefused, presentation.RefusedViewmodel, wantViewmodel);
            if (local && handleActive &&
                NativeFistsPresentationRules.ShouldSwapKind(presentation.Phase, presentation.Viewmodel, wantViewmodel))
            {
                LCInteractionAnimationAPI.TryStopInteraction(presentation.Handle, InteractionAnimationStopReason.Interrupted);
                presentation.Bind(InteractionAnimationHandle.Empty, false);
                presentation.SwapPending = true;
                handleActive = false;
            }
            // A live fist handle is itself an active interaction on this player.
            bool anyInteractionActive = handleActive || HasActiveInteraction(player);
            if (!NativeFistsPresentationRules.ShouldStartSession(
                    presentation.Phase,
                    presentation.StartRefused,
                    handleActive,
                    anyInteractionActive,
                    player.isPlayerDead,
                    player.isClimbingLadder,
                    player.inSpecialInteractAnimation))
                return;
            float now = Time.realtimeSinceStartup;
            if (!presentation.SwapPending &&
                !NativeFistsPresentationRules.MayAttemptRestart(now, presentation.LastRestartAttemptAt))
                return;
            presentation.LastRestartAttemptAt = now;
            TryStartPresentation(player, presentation, false);
            LeaveHidden(presentation, presentation.Phase);
        }

        private static bool HasActiveInteraction(PlayerControllerB player)
        {
            for (int i = 0; i < PresentationKinds.Length; i++)
            {
                if (LCInteractionAnimationAPI.TryGetActiveInteraction(player, PresentationKinds[i], out _))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Starts the fist session for a record with no live one
        /// (<see cref="NativeFistsPresentationRules.UsesViewmodel"/>): the first-person viewmodel for
        /// the local player, its own body session while the debug third-person camera shows it, and
        /// the remote body session for everyone else. A refused start leaves the record without a
        /// handle, marked refused unless the refusal is a wait. The local player's start waits while
        /// the slide or the mantle holds the body
        /// (<see cref="NativeFistsPresentationRules.MayStartLocalSession"/>); the fists come back
        /// after it through <see cref="RestartLostPresentation"/>. A new viewmodel gets the player's
        /// sleeves and its wall bool, and stays in Hidden until its caller presents a phase
        /// (<see cref="LeaveHidden"/>); a new body session gets its phase's guard value.
        /// </summary>
        private static void TryStartPresentation(PlayerControllerB player, PresentationSession presentation, bool lateJoin)
        {
            if (!EnsurePackRegistered())
                return;
            bool local = player == GameNetworkManager.Instance?.localPlayerController;
            if (local && !NativeFistsPresentationRules.MayStartLocalSession(
                    SlideAnimationBridge.IsActive(player),
                    PanicSlidePatch.IsSlideActive(),
                    LedgeMantlePatch.IsMantleActive))
                return;
            bool viewmodel = NativeFistsPresentationRules.UsesViewmodel(local, LedgeMantlePatch.IsDebugThirdPersonCamActive());
            var request = new InteractionAnimationRequest
            {
                Player = player,
                PackId = PackId,
                InteractionId = viewmodel
                    ? NativeFistsPresentationRules.FirstPersonInteractionId
                    : local
                        ? NativeFistsPresentationRules.OwnerInteractionId
                        : NativeFistsPresentationRules.RemoteInteractionId,
            };
            if (!LCInteractionAnimationAPI.TryStartInteraction(request, out InteractionAnimationHandle handle, out string reason))
            {
                presentation.StartRefused = !NativeFistsPresentationRules.IsWaitRefusal(reason);
                presentation.RefusedViewmodel = viewmodel;
                // A refused start ends a camera swap's per-frame retries; the throttled restart
                // takes over.
                presentation.SwapPending = false;
                ReportStartRefused(player.actualClientId, local, reason);
                return;
            }
            presentationStartFailureLogged = false;
            presentationStartWaitLogged = false;
            presentation.StartRefused = false;
            presentation.Bind(handle, viewmodel);
            if (lateJoin)
                presentation.Phase = NativeFistPhase.Idle;
            if (viewmodel)
            {
                // The model is a copy of the game's arms and its prefab carries the game's NetworkObject on
                // LocalItemHolder. Netcode's join sync collects every active NetworkObject under a spawned
                // root, spawned or not, and throws on one that never spawned. The strip keeps the model
                // free of one.
                int removed = StripFirstPersonModelNetworking(player);
                if (removed > 0)
                {
                    Plugin.Log?.LogDebug(
                        $"NativeFists: removed {removed} network component(s) from the first-person model player={player.actualClientId}.");
                }
                UpdateNearWall(player, presentation);
                SynchronizeFirstPersonSleeves(player);
                return;
            }
            int guard = NativeFistsPresentationRules.GuardAfterStart(presentation.Phase, lateJoin);
            if (!SetFistParameters(presentation, guard, NativeFistsPresentationRules.PunchNone))
            {
                Plugin.Log?.LogWarning(
                    $"NativeFists: presentation parameters rejected after start player={player.actualClientId} guard={guard}.");
            }
        }

        private static void ReportStartRefused(ulong playerId, bool local, string reason)
        {
            if (NativeFistsPresentationRules.IsWaitRefusal(reason))
            {
                // Something else holds the body or the camera, or the first-person bundle is still
                // loading; the LateUpdate pass retries without a word to the player. One line keeps
                // a hold that never ends diagnosable.
                if (!presentationStartWaitLogged)
                {
                    presentationStartWaitLogged = true;
                    Plugin.Log?.LogInfo($"NativeFists: presentation for player {playerId} waits: {reason}.");
                }
                return;
            }
            // Latched so a repeating failure does not flood the log, but an error because this
            // player has no fists on screen at all.
            if (presentationStartFailureLogged)
                return;
            presentationStartFailureLogged = true;
            if (local)
                ReportPresentationUnavailable("owner presentation failed: " + reason);
            else
                Plugin.Log?.LogError("NativeFists: remote presentation failed: " + reason);
        }

        private static bool IsLive(PresentationSession presentation)
        {
            return presentation.Handle.IsValid && LCInteractionAnimationAPI.IsInteractionActive(presentation.Handle);
        }

        /// <summary>Sets both body-controller fist parameters; false when the record has no live session or the controller refuses either.</summary>
        private static bool SetFistParameters(PresentationSession presentation, int guard, int punch)
        {
            bool guardSet = LCInteractionAnimationAPI.TrySetInteractionInt(
                presentation.Handle, NativeFistsPresentationRules.GuardParameter, guard);
            bool punchSet = LCInteractionAnimationAPI.TrySetInteractionInt(
                presentation.Handle, NativeFistsPresentationRules.PunchParameter, punch);
            return guardSet && punchSet;
        }

        /// <summary>
        /// Returns the fists to the guard: a body session's guard value; a viewmodel's SyncIdle only
        /// while it is still in Hidden, since its controller returns from the raise and the punches
        /// to Idle by itself.
        /// </summary>
        private static void SetIdleParameters(PresentationSession presentation)
        {
            if (presentation.Viewmodel)
                LeaveHidden(presentation, NativeFistPhase.Idle);
            else
                SetFistParameters(presentation, NativeFistsPresentationRules.GuardIdle, NativeFistsPresentationRules.PunchNone);
        }

        /// <summary>
        /// Takes a live viewmodel out of its controller's Hidden state for the phase it presents
        /// (<see cref="NativeFistsPresentationRules.ViewmodelLeaveHiddenTrigger"/>): Enter or
        /// SyncIdle, once per session. A body session, or a viewmodel already out of Hidden, gets
        /// nothing.
        /// </summary>
        private static void LeaveHidden(PresentationSession presentation, NativeFistPhase phase)
        {
            if (!presentation.Viewmodel || !IsLive(presentation))
                return;
            string trigger = NativeFistsPresentationRules.ViewmodelLeaveHiddenTrigger(presentation.LeftHidden, phase);
            if (trigger == null)
                return;
            if (LCInteractionAnimationAPI.TryFireInteractionTrigger(presentation.Handle, trigger))
                presentation.LeftHidden = true;
            else
                Plugin.Log?.LogWarning($"NativeFists: viewmodel trigger rejected trigger={trigger}.");
        }

        /// <summary>
        /// Drives the live viewmodel's wall bool from the local player's body: the vanilla wall
        /// pose's <c>UpperBodyEmotes</c> layer weight
        /// (<see cref="NativeFistsPresentationRules.IsNearWall"/>). Body sessions get nothing. The
        /// bool is set once right after a start and then only when it changes; a set the controller
        /// refuses is not tried again before the next change. The layer index is cached on the
        /// record with the animator and controller it was read from and read again when either is a
        /// different object.
        /// </summary>
        private static void UpdateNearWall(PlayerControllerB player, PresentationSession presentation)
        {
            if (!presentation.Viewmodel ||
                presentation.Phase == NativeFistPhase.Inactive ||
                presentation.Phase == NativeFistPhase.Unequipping ||
                !IsLive(presentation))
            {
                return;
            }

            float upperBodyWeight = 0f;
            Animator bodyAnimator = player.playerBodyAnimator;
            if (bodyAnimator != null)
            {
                RuntimeAnimatorController controller = bodyAnimator.runtimeAnimatorController;
                if (!ReferenceEquals(bodyAnimator, presentation.WallAnimator) ||
                    !ReferenceEquals(controller, presentation.WallController))
                {
                    presentation.WallAnimator = bodyAnimator;
                    presentation.WallController = controller;
                    presentation.UpperBodyEmotesLayer = controller != null ? bodyAnimator.GetLayerIndex(UpperBodyLayer) : -1;
                }
                if (presentation.UpperBodyEmotesLayer >= 0)
                    upperBodyWeight = bodyAnimator.GetLayerWeight(presentation.UpperBodyEmotesLayer);
            }
            bool nearWall = NativeFistsPresentationRules.IsNearWall(
                presentation.HasNearWall && presentation.NearWall,
                upperBodyWeight);
            if (presentation.HasNearWall && presentation.NearWall == nearWall)
                return;
            presentation.HasNearWall = true;
            presentation.NearWall = nearWall;
            LCInteractionAnimationAPI.TrySetInteractionBool(
                presentation.Handle, NativeFistsPresentationRules.NearWallBool, nearWall);
        }

        /// <summary>
        /// The authored fist bundle has sleeve renderers of its own. Reuse the live first-person
        /// arm materials after the viewmodel is created so the selected suit is reflected in the
        /// fists instead of leaving the bundle's authoring suit visible.
        /// </summary>
        private static void SynchronizeFirstPersonSleeves(PlayerControllerB player)
        {
            Transform armsMetarig = player != null ? player.playerModelArmsMetarig : null;
            Transform armsRoot = armsMetarig != null ? armsMetarig.parent : null;
            Transform cameraRoot = player != null && player.gameplayCamera != null
                ? player.gameplayCamera.transform
                : null;
            if (armsRoot == null || cameraRoot == null)
                return;

            Material[] sourceMaterials = null;
            Renderer[] sourceRenderers = armsRoot.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < sourceRenderers.Length; i++)
            {
                Material[] materials = sourceRenderers[i] != null
                    ? sourceRenderers[i].sharedMaterials
                    : null;
                if (materials != null && materials.Length > 0)
                {
                    sourceMaterials = materials;
                    break;
                }
            }
            if (sourceMaterials == null || sourceMaterials.Length == 0)
                return;

            Renderer[] cameraRenderers = cameraRoot.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < cameraRenderers.Length; i++)
            {
                Renderer renderer = cameraRenderers[i];
                if (renderer == null || !IsInFirstPersonViewmodel(renderer.transform, cameraRoot))
                    continue;

                Material[] destination = renderer.sharedMaterials;
                if (destination == null || destination.Length == 0)
                    continue;
                var remapped = new Material[destination.Length];
                for (int materialIndex = 0; materialIndex < remapped.Length; materialIndex++)
                    remapped[materialIndex] = sourceMaterials[Mathf.Min(materialIndex, sourceMaterials.Length - 1)];
                renderer.sharedMaterials = remapped;
            }
        }

        /// <summary>
        /// Strips the network components from the first-person model the library builds as a direct
        /// child of the player's camera, and returns how many it removed.
        /// </summary>
        private static int StripFirstPersonModelNetworking(PlayerControllerB player)
        {
            Transform cameraRoot = player.gameplayCamera != null ? player.gameplayCamera.transform : null;
            if (cameraRoot == null)
                return 0;
            int removed = 0;
            for (int i = 0; i < cameraRoot.childCount; i++)
            {
                Transform child = cameraRoot.GetChild(i);
                if (IsInFirstPersonViewmodel(child, cameraRoot))
                    removed += VanillaCloneStaging.StripNetworking(child.gameObject);
            }
            return removed;
        }

        private static bool IsInFirstPersonViewmodel(Transform transform, Transform cameraRoot)
        {
            for (Transform current = transform; current != null && current != cameraRoot; current = current.parent)
            {
                if (current.name.StartsWith(FirstPersonViewmodelRootPrefix, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static void PresentPunch(ulong playerId, uint sequence, NativeFistHand hand)
        {
            PlayerControllerB player = ResolvePlayer(playerId);
            if (player == null)
                return;
            PresentationSession presentation = EnsurePresentation(player, false);
            // A viewmodel still in Hidden leaves it first: only Equip, Idle and the wall pose
            // consume a punch trigger.
            LeaveHidden(presentation, NativeFistsPresentationRules.PunchLeaveHiddenPhase(presentation.Phase));
            if (presentation.HasPunchSequence && presentation.LastPunchSequence == sequence)
                return;
            presentation.HasPunchSequence = true;
            presentation.LastPunchSequence = sequence;
            presentation.Phase = NativeFistPhase.Punching;
            bool hasLiveHandle = IsLive(presentation);
            bool animationStarted = hasLiveHandle && (presentation.Viewmodel
                ? presentation.LeftHidden && LCInteractionAnimationAPI.TryFireInteractionTrigger(
                    presentation.Handle,
                    hand == NativeFistHand.Right
                        ? NativeFistsPresentationRules.PunchRightTrigger
                        : NativeFistsPresentationRules.PunchLeftTrigger)
                : LCInteractionAnimationAPI.TrySetInteractionInt(
                    presentation.Handle, NativeFistsPresentationRules.PunchParameter, (int)hand));
            if (animationStarted || !hasLiveHandle)
            {
                // Swing audio is suppressed only for a live session that refused the punch, so no
                // swing plays without a punch on screen. With no session at all the punch still
                // reads as a combat action; silence is strictly worse.
                PlayVanillaSwing(player);
            }
            else
            {
                Plugin.Log?.LogWarning(
                    $"NativeFists: punch presentation rejected player={playerId} " +
                    $"sequence={sequence} hand={hand}; suppressing orphan swing audio.");
            }
            if (player == GameNetworkManager.Instance?.localPlayerController)
            {
                localPhase = NativeFistPhase.Punching;
                localActivePunchSequence = sequence;
                localNextPunchAllowedAt = Time.realtimeSinceStartup + (float)NativeFistSessionModel.PunchCadenceSeconds;
                localGeneration++;
                Host()?.StartCoroutine(PredictPunchFinished(sequence, localGeneration));
            }
        }

        private static void StopPresentation(ulong playerId, bool immediate)
        {
            if (!Presentations.TryGetValue(playerId, out PresentationSession presentation))
                return;
            presentation.SwapPending = false;
            if (!immediate && presentation.Phase == NativeFistPhase.Unequipping)
                return;
            if (IsLive(presentation))
            {
                if (immediate)
                    LCInteractionAnimationAPI.TryStopInteraction(presentation.Handle, InteractionAnimationStopReason.Interrupted);
                else
                    BeginExitOnce(presentation);
            }
            if (immediate)
            {
                Presentations.Remove(playerId);
                presentationStartWaitLogged = false;
            }
            else
                presentation.Phase = NativeFistPhase.Unequipping;
        }

        /// <summary>
        /// Puts a live session's fists away once. A body session gets the put-away guard value (its
        /// manifests have no exit trigger); the library's graceful exit then fires the viewmodel
        /// manifest's Exit trigger and stops the session after the manifest's exitSeconds. A second
        /// exit on one session would restart that timer at zero (an exited presenter answers with
        /// zero seconds) and cut the put-away short, so a late event that set the phase back never
        /// begins it again.
        /// </summary>
        private static void BeginExitOnce(PresentationSession presentation)
        {
            if (presentation.ExitBegun)
                return;
            if (!presentation.Viewmodel)
                SetFistParameters(presentation, NativeFistsPresentationRules.GuardPutAway, NativeFistsPresentationRules.PunchNone);
            if (LCInteractionAnimationAPI.TryBeginInteractionExit(presentation.Handle, out string reason))
            {
                presentation.ExitBegun = true;
                return;
            }
            Plugin.Log?.LogWarning("NativeFists: graceful Unequip presentation rejected: " + reason);
            LCInteractionAnimationAPI.TryStopInteraction(presentation.Handle, InteractionAnimationStopReason.Requested);
        }

        private static void BeginLocalSprintExit(PlayerControllerB local)
        {
            if (local == null || localPhase == NativeFistPhase.Inactive)
                return;
            uint sequence = NextLocalSequence();
            hasLocalLeaveSequence = true;
            localLeaveSequence = sequence;
            localRaiseAllowedAt = Time.realtimeSinceStartup + (float)NativeFistSessionModel.UnequipSeconds;
            StopPresentation(local.actualClientId, false);
            ResetLocalState();
            if (_messagesRegistered)
                SendSprintExitRequest(sequence);
        }

        private static void InterruptLocal(bool sendRequest)
        {
            PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController;
            if (sendRequest && _messagesRegistered)
            {
                uint sequence = NextLocalSequence();
                hasLocalLeaveSequence = true;
                localLeaveSequence = sequence;
                SendStateRequest(sequence, false);
            }
            if (local != null)
                StopPresentation(local.actualClientId, true);
            ResetLocalState();
        }

        internal static void InterruptForTablet(PlayerControllerB player)
        {
            PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController;
            if (player == null || player != local || localPhase == NativeFistPhase.Inactive)
                return;

            InterruptLocal(true);
        }

        private static void ResetLocalState()
        {
            localGeneration++;
            localPhase = NativeFistPhase.Inactive;
            localNextHand = NativeFistHand.Left;
            localActivePunchSequence = 0;
            localNextPunchAllowedAt = 0f;
        }

        private static void ResetRuntime(bool unregisterNetwork)
        {
            foreach (ulong playerId in new List<ulong>(Presentations.Keys))
                StopPresentation(playerId, true);
            Presentations.Clear();
            PendingSnapshotPlayers.Clear();
            // F-FIST-8: Interrupt() is what bumps Generation, and FinishServerEquip /
            // ResolveServerPunch / FinishServerUnequip all captured the session object plus a
            // generation. Clearing the dictionary alone left those coroutines - which run on
            // StartOfRound and survive the reset - still passing IsCurrentPunch, so a punch could
            // resolve damage and broadcast for a session that no longer exists.
            foreach (ServerSession session in ServerSessions.Values)
                session.Model.Interrupt();
            ServerSessions.Clear();
            FractionalEnemyDamage.Clear();
            nextLocalSequence = 1;
            hasLocalLeaveSequence = false;
            localLeaveSequence = 0;
            localRaiseAllowedAt = 0f;
            ResetLocalState();
            vanillaSwingClip = null;
            vanillaAudioResolved = false;
            vanillaAudioFailureLogged = false;
            FistAudio.ClearClips();
            lastRejectionReason = null;
            nextRejectionLogAt = 0f;
            presentationStartWaitLogged = false;
            if (unregisterNetwork)
            {
                _messagesRegistered = false;
                DetachConnectionCallbacks();
                packRegistered = false;
                missingManifestLogged = false;
                presentationStartFailureLogged = false;
                presentationUnavailableTipShown = false;
                nextPackRegistrationAttemptAt = 0f;
            }
        }

        private static ServerSession GetServerSession(ulong clientId)
        {
            if (!ServerSessions.TryGetValue(clientId, out ServerSession session))
            {
                session = new ServerSession();
                ServerSessions[clientId] = session;
            }
            return session;
        }

        private static PlayerControllerB ResolvePlayer(ulong clientId)
        {
            PlayerControllerB[] players = StartOfRound.Instance?.allPlayerScripts;
            if (players == null)
                return null;
            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (player != null && player.actualClientId == clientId)
                    return player;
            }
            return null;
        }

        private static bool CanUseFists(PlayerControllerB player, bool requireEmptyHands, string context = null)
        {
            string reason = FistBlockReason(player, requireEmptyHands);
            if (reason == null)
                return true;
            LogFistRejection(context, reason);
            return false;
        }

        /// <summary>
        /// F-FIST-16: the eligibility gate was one ~700-character boolean, so a refused punch could
        /// never say which term rejected it. Returns null when fists are allowed, otherwise the name
        /// of the first gate that closed.
        /// </summary>
        private static string FistBlockReason(PlayerControllerB player, bool requireEmptyHands)
        {
            if (player == null)
                return "no-player";
            string replicated = ReplicatedFistBlockReason(player, requireEmptyHands);
            if (replicated != null)
                return replicated;
            // F-FIST-3/F-FIST-9: the remaining gates live on fields vanilla only ever assigns on the
            // machine that owns the player. PlayerControllerB.quickMenuManager in particular is a
            // single shared scene reference, so reading it off a remote player on the host returned
            // the *host's* pause-menu state and cancelled everyone else's fists. These are
            // owner-trusted: only the local player is evaluated against them.
            if (player != GameNetworkManager.Instance?.localPlayerController)
                return null;
            return LocalInputFistBlockReason(player);
        }

        /// <summary>
        /// Gates the server genuinely owns or that vanilla replicates, so they are valid for any
        /// player on any machine. This is the set the host enforces for remote clients.
        /// </summary>
        private static string ReplicatedFistBlockReason(PlayerControllerB player, bool requireEmptyHands)
        {
            if (!player.isPlayerControlled)
                return "not-controlled";
            if (player.isPlayerDead)
                return "dead";
            if (player.inAnimationWithEnemy)
                return "in-animation-with-enemy";
            if (FieldOperationsTabletPatch.IsTabletActiveForPlayer(player))
                return "tablet-active";
            if (requireEmptyHands && (player.currentlyHeldObjectServer != null || player.isHoldingObject))
                return "hands-occupied";
            return null;
        }

        /// <summary>
        /// Owner-trusted local input/animation state. Sprint is listed here for completeness, but the
        /// authoritative sprint interruption travels over SprintExitRequest precisely because the
        /// host never sees a remote client's isSprinting flag flip.
        /// </summary>
        private static string LocalInputFistBlockReason(PlayerControllerB player)
        {
            if (player.quickMenuManager != null && player.quickMenuManager.isMenuOpen)
                return "quick-menu-open";
            if (player.isTypingChat)
                return "typing-chat";
            if (player.inTerminalMenu)
                return "terminal-menu";
            if (player.inSpecialMenu)
                return "special-menu";
            if (player.isHoldingInteract)
                return "holding-interact";
            if (player.isSprinting)
                return "sprinting";
            if (player.isClimbingLadder)
                return "ladder";
            if (player.inVehicleAnimation)
                return "vehicle";
            if (player.inSpecialInteractAnimation || player.enteringSpecialAnimation || player.playingQuickSpecialAnimation)
                return "special-animation";
            if (player.performingEmote || player.doingUpperBodyEmote > 0f)
                return "emote";
            if (player.teleportedLastFrame)
                return "teleported";
            if (player.isGrabbingObjectAnimation)
                return "grabbing-object";
            return null;
        }

        private static void LogFistRejection(string context, string reason)
        {
            if (context == null || Plugin.Log == null)
                return;
            float now = Time.realtimeSinceStartup;
            if (string.Equals(lastRejectionReason, reason, StringComparison.Ordinal) && now < nextRejectionLogAt)
                return;
            lastRejectionReason = reason;
            nextRejectionLogAt = now + RejectionLogThrottleSeconds;
            Plugin.Log.LogDebug($"NativeFists: {context} rejected by gate '{reason}'.");
        }

        private static Vector3 ServerAimOrigin(PlayerControllerB player)
        {
            return player.gameplayCamera != null
                ? player.gameplayCamera.transform.position
                : player.transform.position + Vector3.up * 1.5f;
        }

        private static bool ValidateAim(ulong clientId, PlayerControllerB player, Vector3 origin, Vector3 forward)
        {
            if (!IsFinite(origin) || !IsFinite(forward) || forward.magnitude < 0.8f || forward.magnitude > 1.2f)
            {
                Plugin.Log?.LogInfo($"NativeFists: aim rejected for client {clientId}: non-finite or denormalised forward (magnitude={forward.magnitude:F3}).");
                return false;
            }
            Vector3 expectedOrigin = ServerAimOrigin(player);
            Vector3 expectedForward = player.gameplayCamera != null ? player.gameplayCamera.transform.forward : player.transform.forward;
            float originError = Vector3.Distance(origin, expectedOrigin);
            float tolerance = AimOriginToleranceMeters(clientId);
            if (originError > tolerance)
            {
                // F-FIST-5: an over-tolerance origin is the one rejection a normal, laggy player can
                // trip, and it costs them a punch they already saw and heard. Log the measured error
                // against the tolerance actually applied so a run's log says whether the clamp or a
                // real desync is at fault.
                Plugin.Log?.LogInfo($"NativeFists: aim rejected for client {clientId}: origin error {originError:F2} m > {tolerance:F2} m tolerance.");
                return false;
            }
            float facingDot = Vector3.Dot(forward.normalized, expectedForward.normalized);
            if (facingDot < MinAimForwardDot)
            {
                Plugin.Log?.LogInfo($"NativeFists: aim rejected for client {clientId}: facing dot {facingDot:F2} < {MinAimForwardDot:F2}.");
                return false;
            }
            return true;
        }

        /// <summary>
        /// F-FIST-5: the static clamp plus however far a sprinting player travels in one RTT.
        /// NetworkTransport.GetCurrentRtt is a cached counter on the transport, so this is a field
        /// read rather than a measurement; the host's own loopback reports 0 and keeps the base value.
        /// </summary>
        private static float AimOriginToleranceMeters(ulong clientId)
        {
            float tolerance = MaxAimOriginErrorMeters;
            NetworkManager network = NetworkManager.Singleton;
            NetworkTransport transport = network?.NetworkConfig?.NetworkTransport;
            if (transport == null || clientId == NetworkManager.ServerClientId)
                return tolerance;
            try
            {
                float rttSeconds = transport.GetCurrentRtt(clientId) / 1000f;
                if (rttSeconds > 0f && rttSeconds < 2f)
                    tolerance += Mathf.Min(rttSeconds * AimOriginRttSpeedMetersPerSecond, MaxAimOriginRttToleranceMeters);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogDebug("NativeFists: RTT unavailable for aim tolerance: " + e.Message);
            }
            return tolerance;
        }

        private static bool IsFinite(Vector3 value) => IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);
        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static double NetworkTime() => NetworkManager.Singleton != null ? NetworkManager.Singleton.ServerTime.Time : Time.realtimeSinceStartupAsDouble;

        private static uint NextLocalSequence()
        {
            uint value = nextLocalSequence++;
            return value == 0 ? nextLocalSequence++ : value;
        }

        private static MonoBehaviour Host()
        {
            if (StartOfRound.Instance != null)
                return StartOfRound.Instance;
            if (GameNetworkManager.Instance != null)
                return GameNetworkManager.Instance;
            return HUDManager.Instance;
        }

        private static void PlayVanillaSwing(PlayerControllerB player)
        {
            ResolveVanillaSwingClip();
            if (player?.movementAudio != null && vanillaSwingClip != null)
                player.movementAudio.PlayOneShot(vanillaSwingClip);
        }

        private static void PlayImpactPresentation(PlayerControllerB attacker, NativeFistHitKind kind, int surfaceIndex, byte clipVariant, Vector3 point)
        {
            if (kind == NativeFistHitKind.Miss)
                return;
            AudioClip clip = FistAudio.Get(NativeFistImpactAudioRules.ClipName(kind, clipVariant));
            AudioSource source = attacker?.movementAudio;
            if (source != null)
            {
                if (clip != null)
                    source.PlayOneShot(clip);
                if (kind == NativeFistHitKind.Surface)
                {
                    AudioClip surfaceClip = FistSurfaceClassifier.HitSurfaceClip(surfaceIndex);
                    if (surfaceClip != null)
                        source.PlayOneShot(surfaceClip);
                }
            }
            PulseLocalHitConfirmation(attacker, kind, clip);
        }

        /// <summary>
        /// Fists resolve on the server through HitEnemy/HitEnemyClientRpc, so they never reach
        /// EnemyAI.HitEnemyOnLocalClient and never fire the reticle hit marker every other damage
        /// source in the mod gets. On an enemy hit the attacker alone hears the fist clip again
        /// through the HUD's own UIAudio at half volume: a non-positional, unmistakably local
        /// "that connected" cue.
        /// </summary>
        private static void PulseLocalHitConfirmation(PlayerControllerB attacker, NativeFistHitKind kind, AudioClip clip)
        {
            if (clip == null || (kind != NativeFistHitKind.Enemy && kind != NativeFistHitKind.ClingingEnemy))
                return;
            if (attacker == null || attacker != GameNetworkManager.Instance?.localPlayerController)
                return;
            AudioSource uiAudio = HUDManager.Instance?.UIAudio;
            if (uiAudio != null)
                uiAudio.PlayOneShot(clip, 0.5f);
        }

        private static void ResolveVanillaSwingClip()
        {
            if (vanillaAudioResolved)
                return;
            // Latches only once a Shovel prefab is found: with no item list yet, or a modpack's
            // item list without a Shovel, the swing stays silent, the failure is logged once, and
            // the next punch looks again.
            AllItemsList itemList = StartOfRound.Instance?.allItemsList;
            if (itemList?.itemsList != null)
            {
                for (int i = 0; i < itemList.itemsList.Count; i++)
                {
                    Item item = itemList.itemsList[i];
                    Shovel shovel = item?.spawnPrefab != null ? item.spawnPrefab.GetComponent<Shovel>() : null;
                    if (shovel == null)
                        continue;
                    vanillaSwingClip = shovel.swing;
                    vanillaAudioResolved = true;
                    return;
                }
            }
            if (vanillaAudioFailureLogged)
                return;
            vanillaAudioFailureLogged = true;
            Plugin.Log?.LogWarning(
                "NativeFists: no vanilla Shovel prefab in allItemsList; swing audio is unavailable. " +
                "Retrying on the next punch.");
        }
    }
}
