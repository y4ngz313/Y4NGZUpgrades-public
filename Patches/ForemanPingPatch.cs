using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using Y4NGZUpgrades.Effects;
using Y4NGZUpgrades.Interactive;
using Y4NGZUpgrades.Interactive.Hud;
using Y4NGZUpgrades.Upgrades;

#pragma warning disable Harmony003

namespace Y4NGZUpgrades.Patches
{
    [HarmonyPatch]
    internal static partial class ForemanPingPatch
    {
        private const string MSG_MARK_SYNC = "ForemanPing_Mark";
        private const string MSG_REVIVE_REQUEST = "ForemanPing_InspireRequest";
        private const string MSG_REVIVE_RESULT = "ForemanPing_InspireResult";
        private const string MSG_REVIVE_SYNC = "ForemanPing_Revive";
        private const string MSG_POINT_SYNC = "ForemanPing_Point";
        private const string MSG_INSPIRE_GESTURE = "ForemanPing_InspireGesture";
        private const string MSG_GESTURE_CANCEL = "ForemanPing_GestureCancel";
        private const int POINT_EMOTE_ID = 2;
        private const float POINT_DURATION = 1.0f;
        private const float POINT_RAISE_SECONDS = 0.14f;
        private const float POINT_RETURN_SECONDS = 0.20f;
        private const string STOW_REASON = "foreman-ping-point";
        private const string PROMPT_KEY = "foreman_ping";
        // Backstop for a pointing layer that never finishes fading out.
        private const float POINT_STOW_TIMEOUT_SECONDS = 4f;
        private const float TARGET_SPHERE_RADIUS = 0.75f;
        private const float TARGET_MAX_ANGLE = 22f;
        private const float TARGET_NETWORK_FALLBACK_RADIUS = 4f;
        // Vanilla StartOfRound.collidersAndRoomMaskAndDefault (Default, Room, Colliders, Terrain, Vehicle).
        private const int LEVEL_GEOMETRY_MASK_FALLBACK = 1107298561;
        // Vanilla layer 28 Railing: interior catwalks, stairs and rails, ship railings; vanilla's drop and walkable rays include it.
        private const int RAILING_LAYER_MASK = 1 << 28;
        // Inspire's floor probe under a revived body: straight down from this far above its centre, this far.
        private const float REVIVE_FLOOR_PROBE_LIFT = 0.3f;
        private const float REVIVE_FLOOR_PROBE_LENGTH = 4f;
        // F-FOREMAN-A-19: melee that routes through a ServerRpc -> ClientRpc round trip
        // (Nutcracker's leg kick) can land well after OnCollideWithPlayer on a laggy link,
        // so the contact window has to outlive one RTT rather than a single physics step.
        private const float ENEMY_CONTACT_WINDOW_SECONDS = 1.5f;

        // Wire byte of MSG_REVIVE_RESULT: values are fixed and append-only. 2 is retired (the
        // once-per-round limit removed in #701); never reuse it.
        internal enum InspireResult : byte
        {
            Success = 0,
            NoResponse = 1,
            InvalidTarget = 3,
            OutOfRange = 4,
            // The host's own attempt stamp rejected the request (F-FOREMAN-A-2).
            OnCooldown = 5,
            // #701: BloodFX gibbed the body, so the host refuses it before rolling.
            BodyTooDamaged = 6
        }

        private struct PingTarget
        {
            internal MarkKind Kind;
            internal GameObject Root;
            internal ulong NetworkObjectId;
            internal int PlayerId;
            internal Vector3 Position;
            internal string Label;
        }

        private struct PingCandidate
        {
            internal PingTarget Target;
            internal Collider Collider;
            internal float Distance;
            internal float Angle;
            internal float Score;
            internal string Source;
        }

        private struct RemotePointState
        {
            internal float Until;
            internal float Weight;
            internal float BlendFrom;
            internal float BlendTarget;
            internal float BlendStartedAt;
            internal HeldItemStowHandle Stow;
            internal bool UsesGesture;
        }

        // Another machine's Inspire-revived player while it waits for the wake-up: the kept corpse
        // and whether each chest badge was active before the wait hid it.
        private struct PendingReveal
        {
            internal DeadBodyInfo Corpse;
            internal bool BadgeActive;
            internal bool BetaBadgeActive;
        }

        private static readonly Dictionary<ulong, float> MarkedEnemies = new Dictionary<ulong, float>();
        private static readonly Dictionary<int, float> MarkedPlayers = new Dictionary<int, float>();
        private static readonly Dictionary<int, RemotePointState> RemotePointStates = new Dictionary<int, RemotePointState>();
        private static HeldItemStowHandle _localPointStow;
        // #701: bound once so the host's revive decision allocates nothing per request.
        private static readonly Func<int, bool> InspireBodyGibbed = OptionalBloodFxBridge.IsBodyGibbed;
        private static readonly Func<float> InspireRoll = () => UnityEngine.Random.value;
        // F-FOREMAN-A-19: keyed per enemy instead of a single "most recent" slot, so a second
        // enemy touching the player cannot evict the marked one out of the window.
        private static readonly Dictionary<EnemyAI, float> RecentEnemyContacts = new Dictionary<EnemyAI, float>();
        private static readonly List<EnemyAI> ExpiredContactBuffer = new List<EnemyAI>();
        // #806: ForemanPing_Mark is encoded into and decoded from these, so a mark allocates
        // nothing beyond the writer it always used.
        private static readonly byte[] MarkSendBuffer = new byte[MARK_PAYLOAD_WITH_PINGER_BYTES];
        private static readonly byte[] MarkReceiveBuffer = new byte[MARK_PAYLOAD_WITH_PINGER_BYTES];
        // #806: bound once so a received mark's pinger check allocates nothing.
        private static readonly Func<int, bool> IsRealPlayerSlot = IsRealPlayer;
        // #806: reused by every location ping's hit pick; grows to the largest hit count seen.
        private static LocationHit[] _locationHits = new LocationHit[16];
        // Another machine's Inspire-revived player, by allPlayerScripts slot: the kept corpse, the
        // badge states and the revive time, until this copy of the player plays the owner's wake-up.
        private static readonly RevealSlots<PendingReveal> PendingReveals = new RevealSlots<PendingReveal>();
        private static readonly Action<int, PendingReveal> ReleasePendingRevealAction = ReleasePendingReveal;
        // Vanilla's wake-up state on the SpecialAnimations layer.
        private static readonly int SpawnPlayerStateHash = Animator.StringToHash("SpawnPlayer");

        private static float _nextPingTime;
        private static float _nextInspireTipTime;
        // The body the local player's latest revive request named; the host's answer's tip reads it.
        private static DeadBodyInfo _inspireRequestBody;
        private static bool _pointingLayerActive;
        private static float _localPointUntil;
        private static float _localPointWeight;
        private static float _localPointBlendFrom;
        private static float _localPointBlendTarget;
        private static float _localPointBlendStartedAt;
        // The pack's point interaction owns EmotesNoArms; the vanilla layer writes stand down.
        private static bool _localPointUsesGesture;
        // Until when peers may still play a Foreman gesture the local player broadcast (0: none).
        // The first cancel inside it tells them to stop, whether the local copy ran the pack's
        // gesture or the vanilla point.
        private static float _peerGestureUntil;
        private static string _cachedPromptText;
        private static string _cachedPromptPath;

        // Per-round reset, dispatched by RoundLifecycle.RoundStarted.
        internal static void OnRoundStarted()
        {
            _nextPingTime = 0f;
            InspireAttemptRules.ResetClient();
            _nextInspireTipTime = 0f;
            _inspireRequestBody = null;
            ResetServerInspireCooldowns();
            _pointingLayerActive = false;
            _localPointUntil = 0f;
            _localPointWeight = 0f;
            _localPointBlendFrom = 0f;
            _localPointBlendTarget = 0f;
            _localPointBlendStartedAt = 0f;
            _localPointUsesGesture = false;
            _peerGestureUntil = 0f;
            ForemanGesturePack.StopAll();
            _localPointStow.Dispose();
            _localPointStow = default;
            RemotePointStates.Clear();
            MarkedEnemies.Clear();
            MarkedPlayers.Clear();
            RecentEnemyContacts.Clear();
            ForemanPingScanNodes.ClearAll();
            PendingReveals.ClearAll(ReleasePendingRevealAction);
        }

        // Subscribed to RoundLifecycle.EndOfGameFirst, which runs before every EndOfGame subscriber
        // (HeldItemStowPatches among them), so a Foreman gesture stops (and restores its animator
        // snapshot) before AbortAll restores held items.
        internal static void OnEndOfGame()
        {
            InspireAttemptRules.ResetClient();
            _nextInspireTipTime = 0f;
            _inspireRequestBody = null;
            ResetServerInspireCooldowns();
            _pointingLayerActive = false;
            _localPointUntil = 0f;
            _localPointWeight = 0f;
            _localPointBlendFrom = 0f;
            _localPointBlendTarget = 0f;
            _localPointBlendStartedAt = 0f;
            _localPointUsesGesture = false;
            _peerGestureUntil = 0f;
            ForemanGesturePack.StopAll();
            _localPointStow.Dispose();
            _localPointStow = default;
            RemotePointStates.Clear();
            MarkedEnemies.Clear();
            MarkedPlayers.Clear();
            RecentEnemyContacts.Clear();
            ForemanPingScanNodes.ClearAll();
            PendingReveals.ClearAll(ReleasePendingRevealAction);
            Y4ngzPromptOverlay.ClearPostPlayerMenuPrompt(PROMPT_KEY);
        }

        // Subscribed to RoundLifecycle.DisconnectedFirst, which runs before every Disconnected
        // subscriber (HeldItemStowPatches among them), so a Foreman gesture stops (and restores its
        // animator snapshot) before AbortAll restores held items.
        internal static void OnDisconnected()
        {
            InspireAttemptRules.ResetClient();
            _nextInspireTipTime = 0f;
            _inspireRequestBody = null;
            InspireAttemptRules.ResetHost();
            RecentEnemyContacts.Clear();
            ForemanPingScanNodes.ClearAll();
            ForemanGesturePack.StopAll();
            _localPointUsesGesture = false;
            _peerGestureUntil = 0f;
            PendingReveals.ClearAll(ReleasePendingRevealAction);
            Y4ngzPromptOverlay.ClearPostPlayerMenuPrompt(PROMPT_KEY);
        }

        private static void ResetServerInspireCooldowns()
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || network.IsServer)
                InspireAttemptRules.ResetHost();
        }

        [HarmonyPatch(typeof(PlayerControllerB), "Update")]
        [HarmonyPostfix]
        private static void PostPlayerUpdate(PlayerControllerB __instance)
        {
            try
            {
                if (__instance == null)
                    return;

                if (__instance.isPlayerDead)
                    ForemanGesturePack.Stop(__instance);

                UpdatePendingReveal(__instance);

                PlayerControllerB player = GameNetworkManager.Instance?.localPlayerController;
                if (__instance != player)
                {
                    UpdateRemotePointingLayer(__instance, advanceWeight: true);
                    return;
                }

                UpdateLocalPointingLayer(player, advanceWeight: true);
                UpdatePrompt(player);

                if (!Gui.UpgradeInput.WasPressed(Gui.Plugin.Keybinds?.ForemanPing))
                    return;

                if (!CanUsePingInput(player))
                    return;

                if (!HasAnyPingFeature())
                    return;

                if (TryHandleInspire(player))
                    return;

                if (Time.time < _nextPingTime)
                    return;

                // F-FOREMAN-A-10: only a ping that actually produced a mark charges the 3s
                // cooldown. Aiming at nothing used to cost a silent three-second lockout.
                if (!TryHandlePing(player))
                    return;

                _nextPingTime = Time.time + PingUpgrade.COOLDOWN_SECONDS;
                PulsePointing(player);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"ForemanPingPatch: PostPlayerUpdate failed: {ex}");
            }
        }

        [HarmonyPatch(typeof(PlayerControllerB), "LateUpdate")]
        [HarmonyPostfix]
        private static void PostPlayerLateUpdate(PlayerControllerB __instance)
        {
            if (__instance == null)
                return;

            PlayerControllerB player = GameNetworkManager.Instance?.localPlayerController;
            if (__instance == player)
                UpdateLocalPointingLayer(player, advanceWeight: false);
            else
                UpdateRemotePointingLayer(__instance, advanceWeight: false);
        }

        /// <summary>
        /// The single cancel entry point: ends this body's Foreman gesture before another
        /// animation writes over it (<see cref="ForemanGestureCancelPatch"/>). Stopping restores
        /// every animator parameter Interactions captured at the start, so the stop has to land
        /// before the other animation's writes, not after them. On the local player, while peers
        /// may still play a gesture it broadcast, the first cancel also tells them to stop
        /// (<c>ForemanPing_GestureCancel</c>); a copy of another player never sends. Never throws.
        /// </summary>
        internal static void CancelGestureForOtherAnimation(PlayerControllerB player)
        {
            try
            {
                ForemanGesturePack.Stop(player);
                if (IsPeerGestureWindowOpen(player))
                {
                    _peerGestureUntil = 0f;
                    SendPlayerIdToPeers(MSG_GESTURE_CANCEL, (int)player.playerClientId);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"ForemanPingPatch: gesture stop before another animation failed: {ex.Message}");
            }
        }

        /// <summary>
        /// True when a cancel hook has something to end on this body: a running Foreman gesture,
        /// or, on the local player, a gesture peers may still play.
        /// </summary>
        internal static bool HasGestureToCancel(PlayerControllerB player)
        {
            return ForemanGesturePack.IsActive(player) || IsPeerGestureWindowOpen(player);
        }

        private static bool IsPeerGestureWindowOpen(PlayerControllerB player)
        {
            if (_peerGestureUntil <= 0f || player == null)
                return false;
            if (Time.time >= _peerGestureUntil)
            {
                _peerGestureUntil = 0f;
                return false;
            }

            PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController;
            return local != null && player == local;
        }

        // Peers start a broadcast gesture one relay later than this client and play it for its
        // full length; cancel messages take the same route, so the window is that length.
        private static void OpenPeerGestureWindow(float seconds)
        {
            if (seconds > 0f)
                _peerGestureUntil = Time.time + seconds;
        }

        [HarmonyPatch(typeof(EnemyAI), "OnCollideWithPlayer")]
        [HarmonyPrefix]
        private static void PreEnemyCollideWithPlayer(EnemyAI __instance, Collider other)
        {
            if (__instance == null || other == null)
                return;

            PlayerControllerB player = other.GetComponent<PlayerControllerB>();
            PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController;
            if (player == null || player != local)
                return;

            PruneExpiredContacts();
            RecentEnemyContacts[__instance] = Time.time + ENEMY_CONTACT_WINDOW_SECONDS;
        }

        // Runs per physics contact, not per frame, and reuses a static buffer so the wider
        // window does not trade a bug for allocation churn.
        private static void PruneExpiredContacts()
        {
            if (RecentEnemyContacts.Count <= 0)
                return;

            float now = Time.time;
            ExpiredContactBuffer.Clear();
            foreach (KeyValuePair<EnemyAI, float> pair in RecentEnemyContacts)
            {
                if (now < pair.Value && pair.Key != null)
                    continue;

                ExpiredContactBuffer.Add(pair.Key);
            }

            for (int i = 0; i < ExpiredContactBuffer.Count; i++)
                RecentEnemyContacts.Remove(ExpiredContactBuffer[i]);
            ExpiredContactBuffer.Clear();
        }

        internal static float GetMarkedTeammateDamageReduction(PlayerControllerB player)
        {
            if (player == null)
                return 0f;

            int playerId = (int)player.playerClientId;
            if (!MarkedPlayers.TryGetValue(playerId, out float expiresAt))
                return 0f;

            if (Time.time >= expiresAt)
            {
                MarkedPlayers.Remove(playerId);
                return 0f;
            }

            return PingUpgrade.TEAMMATE_DAMAGE_REDUCTION;
        }

        internal static float GetRecentMarkedEnemyDamageReduction()
        {
            if (RecentEnemyContacts.Count <= 0)
                return 0f;

            // Dictionary<K,V> has a struct enumerator, so this stays allocation-free on the
            // damage path. First marked, still-fresh contact wins.
            float now = Time.time;
            foreach (KeyValuePair<EnemyAI, float> pair in RecentEnemyContacts)
            {
                if (now >= pair.Value || pair.Key == null)
                    continue;

                if (IsEnemyMarked(pair.Key))
                    return PingUpgrade.ENEMY_DAMAGE_REDUCTION;
            }

            return 0f;
        }

        private static bool IsEnemyMarked(EnemyAI enemy)
        {
            if (enemy == null)
                return false;

            ulong id = enemy.NetworkObjectId;
            if (!MarkedEnemies.TryGetValue(id, out float expiresAt))
                return false;

            if (Time.time >= expiresAt)
            {
                MarkedEnemies.Remove(id);
                return false;
            }

            return true;
        }

        private static bool CanUsePingInput(PlayerControllerB player)
        {
            return player != null
                && player.IsOwner
                && player.isPlayerControlled
                && !player.isPlayerDead
                && !player.isTypingChat
                && !player.inTerminalMenu
                && !player.inSpecialInteractAnimation
                && !CourierDronePatch.IsLocalInputCaptured
                && !Y4NGZInteractions.InteractionAnimationApi.LCInteractionAnimationAPI.IsPlayerBodyClaimed(player, out _)
                && (player.quickMenuManager == null || !player.quickMenuManager.isMenuOpen);
        }

        private static bool HasAnyPingFeature()
        {
            return PingUpgrade.IsUnlocked() || InspireUpgrade.IsUnlocked();
        }

        /// <summary>
        /// Returns true only when a mark was actually produced (F-FOREMAN-A-10). A miss (open air,
        /// or a surface closer than <see cref="MIN_PING_DISTANCE"/>) does nothing at all: no mark,
        /// scan node, tip, gesture or cooldown (#806).
        /// </summary>
        private static bool TryHandlePing(PlayerControllerB player)
        {
            if (!PingUpgrade.IsUnlocked())
                return false;

            if (!TryFindPingTarget(player, out PingTarget target))
                return false;

            ApplyMark(target, PingUpgrade.GetTier(), fromNetwork: false, showScanNode: true, pinger: player);
            BroadcastMark(target, PingUpgrade.GetTier(), player);
            return true;
        }

        private static bool TryHandleInspire(PlayerControllerB player)
        {
            if (!InspireUpgrade.IsUnlocked())
                return false;

            DeadBodyInfo body = FindLookedAtDeadBody(player);
            if (body == null || body.playerScript == null)
                return false;

            // F-FOREMAN-A-10: on cooldown the press used to be swallowed, so a player standing
            // near any corpse could not ping at all. Fall through to the normal ping instead,
            // with a throttled tip explaining why no revive was attempted.
            // #701: an attempt that starts pays its cooldown here, before the request and the
            // host's roll, whatever the host answers.
            if (!InspireAttemptRules.TryStartClientAttempt(Time.time))
            {
                if (Time.time >= _nextInspireTipTime)
                {
                    _nextInspireTipTime = Time.time + 5f;
                    int remainingSeconds = Mathf.CeilToInt(InspireAttemptRules.ClientReadyAt - Time.time);
                    HUDManager.Instance?.DisplayTip(
                        "INSPIRE",
                        $"Ready in {remainingSeconds}s.",
                        isWarning: true);
                }

                return false;
            }

            int playerId = (int)body.playerScript.playerClientId;
            _inspireRequestBody = body;
            RequestRevive(playerId);
            StartInspireGesture(player);
            BroadcastInspireGesture(player);
            return true;
        }

        private static DeadBodyInfo FindLookedAtDeadBody(PlayerControllerB player)
        {
            Camera camera = player.gameplayCamera != null ? player.gameplayCamera : Camera.main;
            if (camera == null)
                return null;

            Ray ray = new Ray(camera.transform.position, camera.transform.forward);
            RaycastHit[] hits = Physics.RaycastAll(ray, InspireUpgrade.REVIVE_RANGE, ~0, QueryTriggerInteraction.Collide);
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            for (int i = 0; i < hits.Length; i++)
            {
                DeadBodyInfo hitBody = hits[i].collider != null
                    ? hits[i].collider.GetComponentInParent<DeadBodyInfo>()
                    : null;
                if (hitBody != null && hitBody.playerScript != null && hitBody.playerScript.isPlayerDead)
                    return hitBody;
            }

            DeadBodyInfo best = null;
            float bestAngle = 6f;
            DeadBodyInfo[] bodies = UnityEngine.Object.FindObjectsOfType<DeadBodyInfo>();
            for (int i = 0; i < bodies.Length; i++)
            {
                DeadBodyInfo body = bodies[i];
                if (body == null || body.playerScript == null || !body.playerScript.isPlayerDead)
                    continue;

                Vector3 center = ResolveBodyCenter(body);
                if (Vector3.Distance(player.transform.position, center) > InspireUpgrade.REVIVE_RANGE)
                    continue;

                float angle = Vector3.Angle(camera.transform.forward, center - camera.transform.position);
                if (angle < bestAngle)
                {
                    best = body;
                    bestAngle = angle;
                }
            }

            return best;
        }

        private static bool TryFindPingTarget(PlayerControllerB player, out PingTarget target)
        {
            target = default;

            Camera camera = player.gameplayCamera != null ? player.gameplayCamera : Camera.main;
            if (camera == null)
                return false;

            Ray ray = new Ray(camera.transform.position, camera.transform.forward);
            RaycastHit[] rayHits = Physics.RaycastAll(ray, PingUpgrade.TARGET_RANGE, ~0, QueryTriggerInteraction.Collide);
            RaycastHit[] sphereHits = Physics.SphereCastAll(
                ray,
                TARGET_SPHERE_RADIUS,
                PingUpgrade.TARGET_RANGE,
                ~0,
                QueryTriggerInteraction.Collide);

            List<PingCandidate> candidates = new List<PingCandidate>(rayHits.Length + sphereHits.Length);
            AddPingCandidates(player, ray, rayHits, "ray", candidates);
            AddPingCandidates(player, ray, sphereHits, "sphere", candidates);

            if (candidates.Count <= 0)
            {
                // F-FOREMAN-A-3: pinging a wall, a floor or any unrecognised object marks the
                // spot the aim ray hit. #806: open air, or a surface at the pinger's feet, is a miss.
                if (TryBuildLocationTarget(player, ray, out target))
                {
                    Plugin.Log?.LogDebug(
                        $"ForemanPingPatch: no object target; marking location at {target.Position}.");
                    return true;
                }

                Plugin.Log?.LogDebug(
                    $"ForemanPingPatch: target resolution missed. rayHits={rayHits.Length}, sphereHits={sphereHits.Length}");
                return false;
            }

            candidates.Sort((a, b) => a.Score.CompareTo(b.Score));
            PingCandidate best = candidates[0];
            target = best.Target;
            Plugin.Log?.LogDebug(
                $"ForemanPingPatch: target={target.Kind}:{target.Label} source={best.Source} collider={DescribeCollider(best.Collider)} distance={best.Distance:F1} angle={best.Angle:F1} root={(target.Root != null ? target.Root.name : "null")} net={target.NetworkObjectId}");
            return true;
        }

        /// <summary>
        /// F-FOREMAN-A-3: the Location half of "Mark a location, or outline ...". #806: marks the
        /// nearest hit of the aim ray on vanilla's level-geometry mask plus the Railing layer that
        /// is not the pinger's own body (<see cref="PickLocationHit"/>); open air, or a nearest
        /// surface closer than <see cref="MIN_PING_DISTANCE"/> to the pinger's feet, is a miss.
        /// The mark message carries the position and ResolveNetworkTarget tolerates a null root, so
        /// this replicates like any other mark.
        /// </summary>
        private static bool TryBuildLocationTarget(PlayerControllerB player, Ray ray, out PingTarget target)
        {
            target = default;

            RaycastHit[] hits = Physics.RaycastAll(
                ray,
                PingUpgrade.TARGET_RANGE,
                LevelGeometryAndRailingMask(),
                QueryTriggerInteraction.Ignore);
            if (_locationHits.Length < hits.Length)
                _locationHits = new LocationHit[hits.Length];

            Vector3 feet = player.transform.position;
            for (int i = 0; i < hits.Length; i++)
            {
                Collider collider = hits[i].collider;
                _locationHits[i] = new LocationHit
                {
                    RayDistance = hits[i].distance,
                    FeetDistance = Vector3.Distance(feet, hits[i].point),
                    // A hit without a collider is nothing solid to mark.
                    IsTrigger = collider == null || collider.isTrigger,
                    IsSelf = collider != null && IsPingerCollider(collider, player)
                };
            }

            int chosen = PickLocationHit(_locationHits, hits.Length);
            if (chosen < 0)
                return false;

            target = BuildTarget(MarkKind.Location, null, 0UL, -1, hits[chosen].point, "location");
            return true;
        }

        /// <summary>Vanilla's level-geometry mask plus the Railing layer.</summary>
        private static int LevelGeometryAndRailingMask()
        {
            StartOfRound round = StartOfRound.Instance;
            return (round != null ? round.collidersAndRoomMaskAndDefault : LEVEL_GEOMETRY_MASK_FALLBACK) | RAILING_LAYER_MASK;
        }

        private static bool IsPingerCollider(Collider collider, PlayerControllerB pinger)
        {
            return collider.transform.IsChildOf(pinger.transform)
                || collider.GetComponentInParent<PlayerControllerB>() == pinger;
        }

        private static void AddPingCandidates(
            PlayerControllerB player,
            Ray ray,
            RaycastHit[] hits,
            string source,
            List<PingCandidate> candidates)
        {
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            HashSet<GameObject> seenRoots = new HashSet<GameObject>();
            for (int i = 0; i < hits.Length; i++)
            {
                Collider collider = hits[i].collider;
                if (collider == null)
                    continue;

                PlayerControllerB hitPlayer = collider.GetComponentInParent<PlayerControllerB>();
                if (hitPlayer == player)
                    continue;

                PingTarget resolved;
                if (!TryResolveTarget(collider, hits[i].point, out resolved))
                    continue;

                GameObject key = resolved.Root != null ? resolved.Root : collider.gameObject;
                if (key != null && seenRoots.Contains(key))
                    continue;

                if (key != null)
                    seenRoots.Add(key);

                Vector3 aimPoint = resolved.Position;
                if (aimPoint == Vector3.zero)
                    aimPoint = hits[i].point;

                Vector3 toTarget = aimPoint - ray.origin;
                float distance = Mathf.Max(0f, toTarget.magnitude);
                float angle = distance > 0.01f
                    ? Vector3.Angle(ray.direction, toTarget / distance)
                    : 0f;

                if (angle > TARGET_MAX_ANGLE)
                    continue;

                // F-FOREMAN-A-9: both casts collect every hit and TryResolveTarget simply skips
                // geometry, so a wall never blocked anything - Ping doubled as an 80m through-wall
                // radar and Ping L2's damage cut could be pre-applied to an unseen enemy. Same mask
                // the vanilla scanner (and SquadSightPatch) uses for line of sight.
                if (!HasLineOfSight(ray.origin, aimPoint, resolved.Root, collider))
                    continue;

                float sourcePenalty = source == "ray" ? 0f : 3f;
                float score = distance + angle * 1.75f + KindScorePenalty(resolved.Kind) + sourcePenalty;
                candidates.Add(new PingCandidate
                {
                    Target = resolved,
                    Collider = collider,
                    Distance = distance,
                    Angle = angle,
                    Score = score,
                    Source = source
                });
            }
        }

        /// <summary>
        /// Mirrors <c>SquadSightPatch.HasReliableDirectVisibility</c>: the candidate is visible
        /// when nothing on the line-of-sight mask sits between the camera and it, or when the
        /// only thing hit belongs to the candidate itself.
        /// </summary>
        private static bool HasLineOfSight(Vector3 origin, Vector3 aimPoint, GameObject root, Collider candidate)
        {
            RaycastHit blocking;
            if (!Physics.Linecast(
                    origin,
                    aimPoint,
                    out blocking,
                    SquadSightPatch.ScannerLineOfSightMask,
                    QueryTriggerInteraction.Ignore))
            {
                return true;
            }

            if (blocking.collider == null || blocking.collider == candidate)
                return true;

            return root != null && blocking.collider.transform.IsChildOf(root.transform);
        }

        private static bool TryResolveTarget(Collider collider, Vector3 hitPoint, out PingTarget target)
        {
            target = default;

            EnemyAI enemy = collider.GetComponentInParent<EnemyAI>();
            if (enemy != null && !enemy.isEnemyDead)
            {
                target = BuildTarget(MarkKind.Enemy, enemy.gameObject, enemy.NetworkObjectId, -1, RenderableTargetGeometry.ResolveEnemyCenter(enemy), "enemy");
                return true;
            }

            PlayerControllerB player = collider.GetComponentInParent<PlayerControllerB>();
            if (player != null && player.isPlayerControlled && !player.isPlayerDead && PingUpgrade.CanMarkTeammates())
            {
                target = BuildTarget(MarkKind.Player, player.gameObject, player.NetworkObjectId, (int)player.playerClientId, RenderableTargetGeometry.ResolvePlayerCenter(player), player.playerUsername);
                return true;
            }

            GrabbableObject item = collider.GetComponentInParent<GrabbableObject>();
            if (item != null)
            {
                GameObject root = RenderableTargetGeometry.ResolveRenderableRoot(item.gameObject, item.gameObject);
                target = BuildTarget(MarkKind.Item, root, item.NetworkObjectId, -1, RenderableTargetGeometry.ResolveRendererCenter(root, item.transform.position), item.itemProperties != null ? item.itemProperties.itemName : "item");
                return true;
            }

            EntranceTeleport entrance = collider.GetComponentInParent<EntranceTeleport>();
            if (entrance != null)
            {
                GameObject root = RenderableTargetGeometry.ResolveRenderableRoot(entrance.gameObject, entrance.gameObject);
                string label = entrance.entranceId == 0 ? "main entrance" : "fire exit";
                target = BuildTarget(MarkKind.Entrance, root, entrance.NetworkObjectId, -1, RenderableTargetGeometry.ResolveRendererCenter(root, RenderableTargetGeometry.ResolveEntranceCenter(entrance)), label);
                return true;
            }

            // F-FOREMAN-A-3: turrets, mines and spike traps are neither EnemyAI nor
            // GrabbableObject, so no branch could ever reach them - MarkKind.Trap was dead.
            if (TryResolveTrap(collider, out target))
                return true;

            // F-FOREMAN-A-3: levers, doors and terminals likewise. Checked last so an entrance
            // (which carries its own InteractTrigger) still resolves as an entrance.
            InteractTrigger interact = collider.GetComponentInParent<InteractTrigger>();
            if (interact != null)
            {
                GameObject root = RenderableTargetGeometry.ResolveRenderableRoot(interact.gameObject, interact.gameObject);
                target = BuildTarget(
                    MarkKind.Interactable,
                    root,
                    interact.NetworkObjectId,
                    -1,
                    RenderableTargetGeometry.ResolveRendererCenter(root, interact.transform.position),
                    string.IsNullOrWhiteSpace(interact.hoverTip) ? "interactable" : interact.hoverTip);
                return true;
            }

            return false;
        }

        private static bool TryResolveTrap(Collider collider, out PingTarget target)
        {
            target = default;

            Turret turret = collider.GetComponentInParent<Turret>();
            if (turret != null)
            {
                GameObject root = RenderableTargetGeometry.ResolveRenderableRoot(turret.gameObject, turret.gameObject);
                target = BuildTarget(MarkKind.Trap, root, turret.NetworkObjectId, -1, RenderableTargetGeometry.ResolveRendererCenter(root, turret.transform.position), "turret");
                return true;
            }

            Landmine mine = collider.GetComponentInParent<Landmine>();
            if (mine != null && !mine.hasExploded)
            {
                GameObject root = RenderableTargetGeometry.ResolveRenderableRoot(mine.gameObject, mine.gameObject);
                target = BuildTarget(MarkKind.Trap, root, mine.NetworkObjectId, -1, RenderableTargetGeometry.ResolveRendererCenter(root, mine.transform.position), "landmine");
                return true;
            }

            SpikeRoofTrap spikes = collider.GetComponentInParent<SpikeRoofTrap>();
            if (spikes != null)
            {
                GameObject root = RenderableTargetGeometry.ResolveRenderableRoot(spikes.gameObject, spikes.gameObject);
                target = BuildTarget(MarkKind.Trap, root, spikes.NetworkObjectId, -1, RenderableTargetGeometry.ResolveRendererCenter(root, spikes.transform.position), "spike trap");
                return true;
            }

            return false;
        }

        private static float KindScorePenalty(MarkKind kind)
        {
            switch (kind)
            {
                case MarkKind.Enemy:
                case MarkKind.Player:
                    return 0f;
                case MarkKind.Trap:
                    return 2f;
                case MarkKind.Entrance:
                    return 4f;
                case MarkKind.Item:
                    return 5f;
                case MarkKind.Interactable:
                    return 8f;
                default:
                    return 12f;
            }
        }

        private static PingTarget BuildTarget(MarkKind kind, GameObject root, ulong networkObjectId, int playerId, Vector3 position, string label)
        {
            return new PingTarget
            {
                Kind = kind,
                Root = root,
                NetworkObjectId = networkObjectId,
                PlayerId = playerId,
                Position = position,
                Label = string.IsNullOrWhiteSpace(label) ? kind.ToString().ToLowerInvariant() : label
            };
        }

        private static ulong ResolveNetworkObjectId(GameObject root)
        {
            NetworkObject net = root != null ? root.GetComponentInParent<NetworkObject>() : null;
            return net != null ? net.NetworkObjectId : 0UL;
        }

        private static void ApplyMark(PingTarget target, int pingTier, bool fromNetwork, bool showScanNode, PlayerControllerB pinger)
        {
            float expiresAt = Time.time + PingUpgrade.MARK_DURATION;

            if (target.Kind == MarkKind.Enemy && target.NetworkObjectId != 0UL && pingTier >= 1)
                MarkedEnemies[target.NetworkObjectId] = expiresAt;

            if (target.Kind == MarkKind.Player && target.PlayerId >= 0 && pingTier >= 2)
                MarkedPlayers[target.PlayerId] = expiresAt;

            // #806: every real ping shows one vanilla scan node, with or without a root. A Command
            // Net damage outline is not a ping and shows none.
            if (showScanNode)
                ForemanPingScanNodes.Show(target.Kind, target.Root, target.Position, pinger);

            if (target.Root != null)
            {
                bool shown = OutlineEffectBridge.Show(
                    target.Root,
                    OutlineChannelFor(target.Kind),
                    PingUpgrade.MARK_DURATION,
                    UpgradeOutlineSource.Ping);
                // WP12: one line per mark at Info spammed the log at the 3 s ping cadence for
                // every crew member; marks are routine, so this is diagnostic only.
                Plugin.Log?.LogDebug(
                    $"ForemanPingPatch: mark {(fromNetwork ? "recv" : "local")} kind={target.Kind} label={target.Label} root={target.Root.name} shown={shown} net={target.NetworkObjectId} player={target.PlayerId}");
                return;
            }

            // A Location mark (or an object mark whose root did not survive replication) has
            // nothing to outline; its scan node is the whole presentation.
            Plugin.Log?.LogDebug(
                $"ForemanPingPatch: mark {(fromNetwork ? "recv" : "local")} kind={target.Kind} label={target.Label} had no root; position {target.Position}.");
        }

        /// <summary>
        /// F-FOREMAN-B-3: the receive-only half of the Command Net damage mark. Command
        /// Net's damage notice is already fanned out to every client and gated on the receiver
        /// owning level 2, so each eligible player paints their own outline; re-broadcasting a mark
        /// from every receiver amplified O(N^2) and, because the mark receive path has no ownership
        /// check, painted the outline on players who own neither upgrade.
        /// F-FOREMAN-B-12: <paramref name="outlineSeconds"/> lets Command Net source its advertised
        /// 5 s from its own constant instead of inheriting whatever Ping's MARK_DURATION is tuned
        /// to. Pass 0 to keep the Ping duration.
        /// </summary>
        internal static void MarkTeammateFromCommandNetLocal(PlayerControllerB damaged, float outlineSeconds = 0f)
        {
            if (damaged == null)
                return;

            PingTarget target = BuildTarget(
                MarkKind.Player,
                damaged.gameObject,
                ResolveNetworkObjectId(damaged.gameObject),
                (int)damaged.playerClientId,
                RenderableTargetGeometry.ResolvePlayerCenter(damaged),
                "damaged teammate");

            // Command Net grants an outline only: not Ping's rank-2 teammate resistance, and no
            // scan node, because it is not a ping.
            ApplyMark(target, pingTier: 1, fromNetwork: true, showScanNode: false, pinger: null);

            if (outlineSeconds > 0f && target.Root != null)
            {
                OutlineEffectBridge.Show(
                    target.Root,
                    OutlineChannelFor(MarkKind.Player),
                    outlineSeconds,
                    UpgradeOutlineSource.Ping);
            }
        }

        private static bool ShouldStowHeldItemForPoint(PlayerControllerB player, bool willUseOverlayGesture)
        {
            GrabbableObject held = player != null ? player.currentlyHeldObjectServer : null;
            if (held == null)
                return false;

            if (!willUseOverlayGesture)
                return true;

            // Y4NGZ_Foreman_Point runs on PlayableOverlay and strictly animates ONLY the left arm
            // (never touching the right arm or weapon prop). Keeping Better Armory weapons and
            // one-handed items in hand avoids tearing down the weapon session and flashing a
            // sideways re-equip; only vanilla two-handed non-weapon items need stowing.
            if (ArmoryItemProbe.IsArmoryWeapon(held))
                return false;

            return held.itemProperties != null && held.itemProperties.twoHandedAnimation;
        }

        private static void UpdatePrompt(PlayerControllerB player)
        {
            if (!HasAnyPingFeature()
                || !CanUsePingInput(player))
            {
                Y4ngzPromptOverlay.ClearPostPlayerMenuPrompt(PROMPT_KEY);
                return;
            }

            string bindingPath = Gui.UpgradeInput.EffectivePath(Gui.Plugin.Keybinds?.ForemanPing);
            if (_cachedPromptText == null
                || !string.Equals(_cachedPromptPath, bindingPath, StringComparison.Ordinal))
            {
                _cachedPromptPath = bindingPath;
                string key = Gui.UpgradeInput.DisplayLabel(Gui.Plugin.Keybinds?.ForemanPing, "Q");
                _cachedPromptText = $"Ping: [{key}]";
            }

            Y4ngzPromptOverlay.SetPostPlayerMenuPrompt(PROMPT_KEY, _cachedPromptText);
        }

        private static void PulsePointing(PlayerControllerB player)
        {
            if (player == null || player.playerBodyAnimator == null)
                return;

            bool canUseOverlay = ForemanGesturePack.CanStart(player, allowAlongsideHeldItem: true);
            if (!_localPointStow.IsActive && ShouldStowHeldItemForPoint(player, canUseOverlay))
            {
                // A running Inspire restores its own (holding) snapshot when TryStartPoint
                // interrupts it, so it ends before the stow writes the stowed parameters.
                ForemanGesturePack.Stop(player);
                _localPointStow = HeldItemStowService.Begin(
                    player,
                    STOW_REASON,
                    POINT_STOW_TIMEOUT_SECONDS,
                    force: true);
            }

            _localPointUntil = Time.time + POINT_DURATION;
            Animator animator = player.playerBodyAnimator;
            _localPointUsesGesture = false;
            if (canUseOverlay && ForemanGesturePack.CanStart(player, allowAlongsideHeldItem: true))
            {
                // The interaction snapshots the body animator as it starts, so a vanilla point
                // still fading from an earlier ping is cleared first.
                ClearLocalVanillaPoint(player);
                _localPointUsesGesture = ForemanGesturePack.TryStartPoint(player);
            }

            if (!_localPointUsesGesture)
            {
                if (!_localPointStow.IsActive && ShouldStowHeldItemForPoint(player, willUseOverlayGesture: false))
                {
                    ForemanGesturePack.Stop(player);
                    _localPointStow = HeldItemStowService.Begin(
                        player,
                        STOW_REASON,
                        POINT_STOW_TIMEOUT_SECONDS,
                        force: true);
                }
                _pointingLayerActive = true;
                SetLocalPointBlendTarget(1f);
                animator.SetInteger("emoteNumber", POINT_EMOTE_ID);
                ApplyPointingLayer(player, animator, EvaluateLocalPointWeight());
            }

            BroadcastPointing(player, POINT_DURATION);
        }

        private static void UpdateLocalPointingLayer(PlayerControllerB player, bool advanceWeight)
        {
            if (player == null || player.playerBodyAnimator == null)
                return;

            if (_localPointUsesGesture)
            {
                if (advanceWeight && Time.time >= _localPointUntil && !ForemanGesturePack.IsActive(player))
                {
                    _localPointUsesGesture = false;
                    _localPointStow.Dispose();
                    _localPointStow = default;
                }
                return;
            }

            Animator animator = player.playerBodyAnimator;
            bool shouldPoint = Time.time < _localPointUntil;
            if (shouldPoint)
            {
                animator.SetInteger("emoteNumber", POINT_EMOTE_ID);
                _pointingLayerActive = true;
                SetLocalPointBlendTarget(1f);
            }

            if (!_pointingLayerActive && _localPointWeight <= 0f)
                return;

            if (!shouldPoint)
                SetLocalPointBlendTarget(0f);

            float weight = EvaluateLocalPointWeight();
            if (advanceWeight)
                _localPointWeight = weight;
            ApplyPointingLayer(player, animator, weight);
            if (advanceWeight && !shouldPoint && weight <= 0.001f)
            {
                _localPointWeight = 0f;
                _pointingLayerActive = false;
                animator.SetInteger("emoteNumber", 0);
                ApplyPointingLayer(player, animator, 0f);
                _localPointStow.Dispose();
                _localPointStow = default;
            }
        }

        private static void StartRemotePointing(int playerId, float duration)
        {
            if (playerId < 0)
                return;

            PlayerControllerB player = ResolvePlayerById(playerId);
            RemotePointState state;
            bool hadState = RemotePointStates.TryGetValue(playerId, out state);
            state.Until = Time.time + Mathf.Clamp(duration, 0.1f, POINT_DURATION + 0.25f);
            bool canUseOverlay = ForemanGesturePack.CanStart(player, allowAlongsideHeldItem: true);
            if (!state.Stow.IsActive && ShouldStowHeldItemForPoint(player, canUseOverlay))
            {
                // A running Inspire restores its own (holding) snapshot when TryStartPoint
                // interrupts it, so it ends before the stow writes the stowed parameters.
                ForemanGesturePack.Stop(player);
                state.Stow = HeldItemStowService.Begin(
                    player,
                    STOW_REASON,
                    POINT_STOW_TIMEOUT_SECONDS,
                    force: true);
            }

            bool usesGesture = false;
            if (canUseOverlay && ForemanGesturePack.CanStart(player, allowAlongsideHeldItem: true))
            {
                if (hadState && !state.UsesGesture)
                    ClearRemoteVanillaPoint(player, ref state);
                usesGesture = ForemanGesturePack.TryStartPoint(player);
            }

            state.UsesGesture = usesGesture;
            if (!state.UsesGesture)
            {
                if (!state.Stow.IsActive && ShouldStowHeldItemForPoint(player, willUseOverlayGesture: false))
                {
                    ForemanGesturePack.Stop(player);
                    state.Stow = HeldItemStowService.Begin(
                        player,
                        STOW_REASON,
                        POINT_STOW_TIMEOUT_SECONDS,
                        force: true);
                }
                SetRemotePointBlendTarget(ref state, 1f);
            }
            RemotePointStates[playerId] = state;
        }

        private static void UpdateRemotePointingLayer(PlayerControllerB player, bool advanceWeight)
        {
            if (player == null || player.playerBodyAnimator == null)
                return;

            int playerId = (int)player.playerClientId;
            RemotePointState state;
            if (!RemotePointStates.TryGetValue(playerId, out state))
                return;

            if (state.UsesGesture)
            {
                if (advanceWeight && Time.time >= state.Until && !ForemanGesturePack.IsActive(player))
                {
                    state.Stow.Dispose();
                    RemotePointStates.Remove(playerId);
                }
                return;
            }

            Animator animator = player.playerBodyAnimator;
            bool shouldPoint = Time.time < state.Until;
            if (shouldPoint)
            {
                animator.SetInteger("emoteNumber", POINT_EMOTE_ID);
                SetRemotePointBlendTarget(ref state, 1f);
            }
            else
            {
                SetRemotePointBlendTarget(ref state, 0f);
            }

            float weight = EvaluateRemotePointWeight(state);
            if (advanceWeight)
                state.Weight = weight;
            ApplyPointingLayer(player, animator, weight);
            if (advanceWeight && !shouldPoint && weight <= 0.001f)
            {
                animator.SetInteger("emoteNumber", 0);
                ApplyPointingLayer(player, animator, 0f);
                state.Stow.Dispose();
                RemotePointStates.Remove(playerId);
                return;
            }

            RemotePointStates[playerId] = state;
        }

        // Shared by the local inspirer and relayed remote inspirers; failure plays nothing.
        private static void StartInspireGesture(PlayerControllerB player)
        {
            // An unavailable gesture leaves the body (and any vanilla point) untouched.
            if (!ForemanGesturePack.CanStart(player))
                return;

            // End any Foreman interaction and point on this body first so two writers never
            // drive EmotesNoArms. Stop comes before the point's stow is disposed: Interactions
            // restores the animator snapshot it took when the point started (the stowed
            // parameters), and that restore must land before the stow writes its holding
            // parameters back, not over them.
            ForemanGesturePack.Stop(player);

            GameNetworkManager gameNetwork = GameNetworkManager.Instance;
            PlayerControllerB local = gameNetwork != null ? gameNetwork.localPlayerController : null;
            if (player == local)
                EndLocalPoint(player);
            else
                EndRemotePoint(player);

            ForemanGesturePack.TryStartInspire(player);
        }

        private static void EndLocalPoint(PlayerControllerB player)
        {
            ClearLocalVanillaPoint(player);
            _localPointUntil = 0f;
            _localPointUsesGesture = false;
            _localPointStow.Dispose();
            _localPointStow = default;
        }

        private static void EndRemotePoint(PlayerControllerB player)
        {
            int playerId = (int)player.playerClientId;
            RemotePointState state;
            if (!RemotePointStates.TryGetValue(playerId, out state))
                return;

            if (!state.UsesGesture)
                ClearRemoteVanillaPoint(player, ref state);
            state.Stow.Dispose();
            RemotePointStates.Remove(playerId);
        }

        // The same animator reset the vanilla fade-out ends with, applied at once. A gesture
        // point never raises the vanilla layer, so this writes nothing while one runs.
        private static void ClearLocalVanillaPoint(PlayerControllerB player)
        {
            Animator animator = player.playerBodyAnimator;
            if (animator != null && (_pointingLayerActive || _localPointWeight > 0f))
            {
                animator.SetInteger("emoteNumber", 0);
                ApplyPointingLayer(player, animator, 0f);
            }

            _pointingLayerActive = false;
            _localPointWeight = 0f;
            _localPointBlendFrom = 0f;
            _localPointBlendTarget = 0f;
            _localPointBlendStartedAt = 0f;
        }

        private static void ClearRemoteVanillaPoint(PlayerControllerB player, ref RemotePointState state)
        {
            Animator animator = player.playerBodyAnimator;
            if (animator != null)
            {
                animator.SetInteger("emoteNumber", 0);
                ApplyPointingLayer(player, animator, 0f);
            }

            state.Weight = 0f;
            state.BlendFrom = 0f;
            state.BlendTarget = 0f;
            state.BlendStartedAt = 0f;
        }

        private static PlayerControllerB ResolvePlayerById(int playerId)
        {
            PlayerControllerB[] players = StartOfRound.Instance?.allPlayerScripts;
            if (players == null || playerId < 0 || playerId >= players.Length)
                return null;
            return players[playerId];
        }

        // #806: a slot a received pinger field may name: a seated player, alive or dead.
        private static bool IsRealPlayer(int slot)
        {
            PlayerControllerB player = ResolvePlayerById(slot);
            return player != null && (player.isPlayerControlled || player.isPlayerDead);
        }

        private static void SetLocalPointBlendTarget(float target)
        {
            target = Mathf.Clamp01(target);
            if (Mathf.Approximately(_localPointBlendTarget, target))
                return;
            _localPointWeight = EvaluateLocalPointWeight();
            _localPointBlendFrom = _localPointWeight;
            _localPointBlendTarget = target;
            _localPointBlendStartedAt = Time.time;
        }

        private static float EvaluateLocalPointWeight()
        {
            float duration = _localPointBlendTarget >= _localPointBlendFrom
                ? POINT_RAISE_SECONDS
                : POINT_RETURN_SECONDS;
            return ForemanPingGestureMath.Evaluate(
                _localPointBlendFrom,
                _localPointBlendTarget,
                Time.time - _localPointBlendStartedAt,
                duration);
        }

        private static void SetRemotePointBlendTarget(ref RemotePointState state, float target)
        {
            target = Mathf.Clamp01(target);
            if (Mathf.Approximately(state.BlendTarget, target))
                return;
            state.Weight = EvaluateRemotePointWeight(state);
            state.BlendFrom = state.Weight;
            state.BlendTarget = target;
            state.BlendStartedAt = Time.time;
        }

        private static float EvaluateRemotePointWeight(RemotePointState state)
        {
            float duration = state.BlendTarget >= state.BlendFrom
                ? POINT_RAISE_SECONDS
                : POINT_RETURN_SECONDS;
            return ForemanPingGestureMath.Evaluate(
                state.BlendFrom,
                state.BlendTarget,
                Time.time - state.BlendStartedAt,
                duration);
        }

        private static void ApplyPointingLayer(PlayerControllerB player, Animator animator, float weight)
        {
            if (player == null || animator == null)
                return;

            weight = Mathf.Clamp01(weight);
            player.emoteLayerWeight = weight;
            SetLayerWeight(animator, "EmotesNoArms", weight);
        }

        private static void SetLayerWeight(Animator animator, string layerName, float weight)
        {
            if (animator == null || string.IsNullOrWhiteSpace(layerName))
                return;

            int layer = animator.GetLayerIndex(layerName);
            if (layer >= 0)
                animator.SetLayerWeight(layer, weight);
        }

        private static Vector3 ResolveBodyCenter(DeadBodyInfo body)
        {
            if (body == null) return Vector3.zero;
            if (body.bodyParts != null && body.bodyParts.Length > 5 && body.bodyParts[5] != null)
                return body.bodyParts[5].position;
            return body.transform.position + Vector3.up * 0.8f;
        }

        private static void RevivePlayerLocal(int playerId, Vector3 bodyCentre, float standHeight)
        {
            if (StartOfRound.Instance == null || playerId < 0 || playerId >= StartOfRound.Instance.allPlayerScripts.Length)
                return;

            PlayerControllerB player = StartOfRound.Instance.allPlayerScripts[playerId];
            if (player == null || !player.isPlayerDead)
                return;

            player.isPlayerDead = false;
            player.isPlayerControlled = true;
            // This stands in for vanilla's StartOfRound.ReviveDeadPlayers, whose health literal an
            // external provider may rewrite - LGU's Stimpack restores its flat health exactly
            // there. Reviving to the bare literal would delete that health until the next round.
            // Compose the vanilla ceiling with Stimpack's synchronized health bonus.
            player.health = LguEffectCompatibility.TryComposeMaxHealth(100, out int revivedHealth)
                ? revivedHealth
                : 100;
            player.criticallyInjured = false;
            player.hasBeenCriticallyInjured = false;
            player.bleedingHeavily = false;
            player.disableMoveInput = false;
            player.disableLookInput = false;
            player.disableInteract = false;
            player.inSpecialInteractAnimation = false;
            player.isClimbingLadder = false;
            player.isHoldingObject = false;
            player.currentlyHeldObjectServer = null;
            player.carryWeight = 1f;
            player.externalForceAutoFade = Vector3.zero;
            player.spectatedPlayerScript = null;
            player.overrideGameOverSpectatePivot = null;
            player.hasBegunSpectating = false;
            player.setPositionOfDeadPlayer = false;

            // F-FOREMAN-A-4: the rest of what vanilla's StartOfRound.ReviveDeadPlayers resets.
            // Without these a player who died sinking came back permanently crawling (and still
            // sinking), a two-handed carry stayed flagged, and blood stayed smeared on the visor.
            player.ResetPlayerBloodObjects(true);
            player.enemyWaitingForBodyRagdoll = null;
            player.overridePoisonValue = false;
            player.clampLooking = false;
            player.inVehicleAnimation = false;
            // Vanilla's revive also zeroes the gameplay camera's local yaw.
            if (player.gameplayCamera != null)
            {
                Vector3 cameraAngles = player.gameplayCamera.transform.localEulerAngles;
                player.gameplayCamera.transform.localEulerAngles = new Vector3(cameraAngles.x, 0f, cameraAngles.z);
            }
            player.ResetZAndXRotation();
            player.activatingItem = false;
            player.twoHanded = false;
            player.inShockingMinigame = false;
            player.freeRotationInInteractAnimation = false;
            player.disableSyncInAnimation = false;
            player.inAnimationWithEnemy = null;
            player.holdingWalkieTalkie = false;
            player.speakingToWalkieTalkie = false;
            player.isSinking = false;
            player.isUnderwater = false;
            player.sinkingValue = 0f;
            player.parentedToElevatorLastFrame = false;
            if (player.statusEffectAudio != null)
                player.statusEffectAudio.Stop();
            if (player.nightVisionRadar != null)
                player.nightVisionRadar.enabled = false;
            if (player.helmetLight != null)
                player.helmetLight.enabled = false;
            player.DisableJetpackControlsLocally();
            StartOfRound.Instance.SetPlayerObjectExtrapolate(enable: false);

            // F-FOREMAN-A-4: these were hardcoded to false regardless of where the body actually
            // lay, so reviving someone inside the ship desynced every isInHangarShipRoom check.
            ApplyRevivePositionFlags(player, bodyCentre);

            if (player.thisController != null)
                player.thisController.enabled = true;

            // Another machine shows the player once its copy plays the wake-up (UpdatePendingReveal).
            // The owner's wake-up layer starts at full weight, so its camera's first frame is already
            // the wake-up pose rather than a blend from standing.
            if (player.IsOwner)
            {
                player.DisablePlayerModel(player.gameObject, enable: true, disableLocalArms: true);
                player.specialAnimationWeight = 1f;
            }
            player.Crouch(crouch: false);
            // Vanilla applies no gravity during the wake-up lock, so the revive starts on the floor.
            player.TeleportPlayer(new Vector3(bodyCentre.x, standHeight, bodyCentre.z));

            if (player.playerBodyAnimator != null)
            {
                player.playerBodyAnimator.SetBool("Limp", false);
                player.playerBodyAnimator.SetBool("crouching", false);
            }

            if (player.mapRadarDotAnimator != null)
                player.mapRadarDotAnimator.SetBool("dead", false);

            // A corpse the item's despawn already took (it reached this machine before the revive)
            // is null here; the player then waits below with no corpse.
            DeadBodyInfo body = player.deadBody;
            player.deadBody = null;
            RagdollGrabbableObject bodyItem = BodyItemOf(body, out bool bodyHeld);
            DetachBodyItem(body, bodyItem, bodyHeld);
            if (InspireReviveRules.KeepsCorpse(player.IsOwner, bodyHeld))
            {
                KeepCorpseStill(body);
                MoveKeptCorpse(body, playerId, bodyCentre, standHeight);
            }
            else
            {
                DestroyCorpse(body);
                body = null;
            }

            // Another machine keeps the player hidden, chest badges included, until
            // UpdatePendingReveal shows it; a second revive before that removes the older kept corpse
            // and keeps the badge states saved before the first.
            if (!player.IsOwner)
            {
                PendingReveal reveal = PendingReveals.TryGet(playerId, out PendingReveal pending, out _)
                    ? pending
                    : HideBadges(player);
                reveal.Corpse = body;
                DestroyCorpse(PendingReveals.Start(playerId, reveal, Time.time, StartOfRound.Instance.allPlayerScripts.Length).Corpse);
            }

            StartOfRound.Instance.livingPlayers = Mathf.Min(
                StartOfRound.Instance.connectedPlayersAmount + 1,
                StartOfRound.Instance.livingPlayers + 1);
            StartOfRound.Instance.allPlayersDead = false;
            StartOfRound.Instance.SendChangedWeightEvent();
            // Lifts the enemy muffle and resets the voice pitch as vanilla's revive does;
            // UpdatePlayerVoiceEffects then clears the voice low-pass.
            player.voiceMuffledByEnemy = false;
            if (SoundManager.Instance != null)
            {
                SoundManager.Instance.playerVoicePitchTargets[playerId] = 1f;
                SoundManager.Instance.SetPlayerPitch(1f, playerId);
            }
            StartOfRound.Instance.UpdatePlayerVoiceEffects();

            if (InspireReviveRules.RestoresOwnScreen(player.IsOwner))
            {
                // F-FOREMAN-A-4: vanilla only resets these on the owner - they are the movement
                // state that made a quicksand death revive into a permanent crawl.
                player.hinderedMultiplier = 1f;
                player.isMovementHindered = 0;
                player.sourcesCausingSinking = 0;

                HUDManager hud = HUDManager.Instance;
                if (hud != null)
                {
                    hud.RemoveSpectateUI();
                    hud.gameOverAnimator.SetTrigger("revive");
                    hud.UpdateHealthUI(player.health, hurtPlayer: false);
                    hud.SetCracksOnVisor(100f);
                    if (hud.gasHelmetAnimator != null)
                        hud.gasHelmetAnimator.SetBool("gasEmitting", false);
                    // The owner's own screen and ear effects that vanilla's revive clears.
                    if (InspireReviveRules.UnhidesHud(player.IsOwner, StartOfRound.Instance.shipIsLeaving))
                        hud.HideHUD(false);
                    if (hud.audioListenerLowPass != null)
                        hud.audioListenerLowPass.enabled = false;
                    hud.spitOnCameraAlpha = 1f;
                    hud.cadaverFilter = 0f;
                    StartOfRound.Instance.SetSpectateCameraToGameOverMode(false, player);
                    if (SoundManager.Instance != null)
                    {
                        SoundManager.Instance.earsRingingTimer = 0f;
                        SoundManager.Instance.alternateEarsRinging = false;
                    }
                }
            }
            else if (GameNetworkManager.Instance?.localPlayerController != null
                     && GameNetworkManager.Instance.localPlayerController.isPlayerDead)
            {
                HUDManager.Instance?.UpdateBoxesSpectateUI();
            }
        }

        /// <summary>
        /// On a machine other than the revived player's own: shows the player in the frame its
        /// copy plays the owner's wake-up, or at the timeout, and removes the kept corpse and puts
        /// the chest badges back in that frame. A player who died again only loses the corpse; one
        /// no longer controlled loses the corpse and shows.
        /// </summary>
        private static void UpdatePendingReveal(PlayerControllerB player)
        {
            int slot = (int)player.playerClientId;
            if (!PendingReveals.TryGet(slot, out PendingReveal reveal, out float startedAt))
                return;

            float elapsed = Time.time - startedAt;
            InspireRevealRules.Outcome outcome = InspireRevealRules.Decide(
                player.isPlayerDead, player.isPlayerControlled, IsWakeUpShowing(player), elapsed);
            if (outcome == InspireRevealRules.Outcome.Wait)
                return;

            PendingReveals.Take(slot);
            RestoreBadges(player, reveal);
            if (InspireRevealRules.ShowsModelOnRelease(player.isPlayerDead))
                player.DisablePlayerModel(player.gameObject, enable: true, disableLocalArms: true);
            DestroyCorpse(reveal.Corpse);

            string result = outcome == InspireRevealRules.Outcome.RevealStateSeen ? "state seen"
                : outcome == InspireRevealRules.Outcome.RevealTimeout ? "timeout"
                : player.isPlayerDead ? "corpse dropped (dead)"
                : "corpse dropped (not controlled)";
            Plugin.Log?.LogInfo($"ForemanPingPatch: revive reveal player {slot} {result} after {Mathf.RoundToInt(elapsed * 1000f)} ms");
        }

        // The wake-up as vanilla's animation sync plays it on this copy of another player.
        private static bool IsWakeUpShowing(PlayerControllerB player)
        {
            Animator animator = player.playerBodyAnimator;
            if (animator == null)
                return false;

            int layer = animator.GetLayerIndex("SpecialAnimations");
            if (layer < 0)
                return false;

            return InspireRevealRules.StateSeen(
                player.inSpecialInteractAnimation,
                animator.GetCurrentAnimatorStateInfo(layer).shortNameHash == SpawnPlayerStateHash,
                animator.GetLayerWeight(layer));
        }

        // A round boundary or disconnect ends a pending reveal at once: the kept corpse goes, the
        // chest badges come back and a player who is not dead shows.
        private static void ReleasePendingReveal(int slot, PendingReveal reveal)
        {
            DestroyCorpse(reveal.Corpse);

            PlayerControllerB[] players = StartOfRound.Instance != null ? StartOfRound.Instance.allPlayerScripts : null;
            PlayerControllerB player = players != null && slot < players.Length ? players[slot] : null;
            if (player == null)
                return;

            RestoreBadges(player, reveal);
            if (InspireRevealRules.ShowsModelOnRelease(player.isPlayerDead))
                player.DisablePlayerModel(player.gameObject, enable: true, disableLocalArms: true);
        }

        // Vanilla's death leaves the chest badges (plain renderers, not the hidden skinned model) on,
        // so another machine hides their objects for the wait and returns their active states.
        // Vanilla owns the renderers' enabled flags; they stay untouched.
        private static PendingReveal HideBadges(PlayerControllerB player)
        {
            PendingReveal reveal = default;
            if (player.playerBadgeMesh != null)
            {
                reveal.BadgeActive = player.playerBadgeMesh.gameObject.activeSelf;
                player.playerBadgeMesh.gameObject.SetActive(false);
            }
            if (player.playerBetaBadgeMesh != null)
            {
                reveal.BetaBadgeActive = player.playerBetaBadgeMesh.gameObject.activeSelf;
                player.playerBetaBadgeMesh.gameObject.SetActive(false);
            }
            return reveal;
        }

        private static void RestoreBadges(PlayerControllerB player, PendingReveal reveal)
        {
            if (player.playerBadgeMesh != null)
                player.playerBadgeMesh.gameObject.SetActive(reveal.BadgeActive);
            if (player.playerBetaBadgeMesh != null)
                player.playerBetaBadgeMesh.gameObject.SetActive(reveal.BetaBadgeActive);
        }

        // The corpse's grabbable item on this machine, and whether a player or an enemy holds it.
        private static RagdollGrabbableObject BodyItemOf(DeadBodyInfo body, out bool held)
        {
            RagdollGrabbableObject item = body != null ? body.grabBodyObject as RagdollGrabbableObject : null;
            held = item != null && (item.isHeld || item.heldByEnemy);
            return item;
        }

        // Whether a player or an enemy holds this machine's copy of the body item, which the host
        // refuses a revive for. Only the host reads the server's hold flag: vanilla sets it when the
        // host accepts a grab, before the host's copy of the grab runs, and clears it on every drop.
        private static bool IsRefusedAsHeld(DeadBodyInfo body)
        {
            RagdollGrabbableObject item = BodyItemOf(body, out _);
            if (item == null)
                return false;

            NetworkManager network = NetworkManager.Singleton;
            bool grabbedOnServer = network != null && network.IsServer && item.heldByPlayerOnServer;
            return InspireReviveRules.RefusesHeldBody(item.isHeld, grabbedOnServer, item.heldByEnemy);
        }

        // The body item is a spawned network object only the host removes, so it leaves the
        // corpse's hierarchy before the corpse can be destroyed (an enemy's hold keeps it there).
        // An unheld item is cut loose for good: its OnDestroy no longer takes the corpse, its
        // Update stops at the missing ragdoll, it follows no body part, nobody can grab it, and
        // it rests where it is, as GrabbableObject.Start leaves an item that does not fall,
        // until the host's despawn removes it. The corpse no longer makes it grabbable again.
        private static void DetachBodyItem(DeadBodyInfo body, RagdollGrabbableObject item, bool held)
        {
            if (item == null)
                return;

            if (item.transform.IsChildOf(body.transform))
                item.transform.SetParent(null, worldPositionStays: true);
            if (held)
                return;

            item.ragdoll = null;
            item.parentObject = null;
            item.grabbable = false;
            item.grabbableToEnemies = false;
            item.fallTime = 1f;
            item.hasHitGround = true;
            item.reachedFloorTarget = true;
            item.targetFloorPosition = item.transform.localPosition;
            body.grabBodyObject = null;
        }

        // A kept corpse lies still where it is (moving with the ship when parented to it) and
        // cannot be scanned.
        private static void KeepCorpseStill(DeadBodyInfo body)
        {
            if (body == null)
                return;

            body.SetBodyPartsKinematic(setKinematic: true);
            ScanNodeProperties[] scanNodes = body.GetComponentsInChildren<ScanNodeProperties>(includeInactive: true);
            for (int i = 0; i < scanNodes.Length; i++)
            {
                Collider scanCollider = scanNodes[i].GetComponent<Collider>();
                if (scanCollider != null)
                    scanCollider.enabled = false;
            }
        }

        // A kept corpse moves in world space (it may lie in the ship) by the host's body centre minus
        // this copy's, so the revived player rises from it; on the host the move is 0. The frozen
        // parts follow the root, a detached head kept outside the corpse moves by the same amount,
        // and the physics sync puts them there before the centre is read again. The floor blood
        // lies outside the corpse and stays; the blood decals on the corpse itself move with it.
        private static void MoveKeptCorpse(DeadBodyInfo body, int playerId, Vector3 bodyCentre, float standHeight)
        {
            if (body == null)
                return;

            Vector3 before = ResolveBodyCenter(body);
            Vector3 delta = bodyCentre - before;
            body.transform.position += delta;
            if (body.detachedHead && body.detachedHeadObject != null && !body.detachedHeadObject.IsChildOf(body.transform))
                body.detachedHeadObject.position += delta;
            Physics.SyncTransforms();
            Plugin.Log?.LogInfo(
                $"ForemanPingPatch: revive corpse player {playerId} moved from {before.ToString("F2")} to {ResolveBodyCenter(body).ToString("F2")}, stand spot {new Vector3(bodyCentre.x, standHeight, bodyCentre.z).ToString("F2")}");
        }

        private static void DestroyCorpse(DeadBodyInfo body)
        {
            if (body != null)
                UnityEngine.Object.Destroy(body.gameObject);
        }

        // Run by the host after the revive sync left, so every client has cut the item loose from
        // its corpse before the despawn reaches it.
        private static void RemoveBodyItemAfterRevive(RagdollGrabbableObject item, bool held)
        {
            bool hasItem = item != null;
            switch (InspireReviveRules.BodyItemRemovalAfterRevive(hasItem, held, hasItem && item.NetworkObject.IsSpawned))
            {
                case InspireReviveRules.BodyItemRemoval.Despawn:
                    item.NetworkObject.Despawn();
                    break;
                case InspireReviveRules.BodyItemRemoval.Destroy:
                    UnityEngine.Object.Destroy(item.gameObject);
                    break;
            }
        }

        /// <summary>
        /// F-FOREMAN-A-4: derive the location flags from where the body actually lies. Vanilla's
        /// revive always lands in the ship and so can hardcode them; an Inspire revive happens at
        /// the corpse, which may be in the ship, outdoors, or in the interior.
        /// </summary>
        private static void ApplyRevivePositionFlags(PlayerControllerB player, Vector3 revivePosition)
        {
            StartOfRound round = StartOfRound.Instance;
            bool inElevator = round != null
                && round.shipBounds != null
                && round.shipBounds.bounds.Contains(revivePosition);
            bool inShipRoom = inElevator
                && round.shipInnerRoomBounds != null
                && round.shipInnerRoomBounds.bounds.Contains(revivePosition);

            player.isInElevator = inElevator;
            player.isInHangarShipRoom = inShipRoom;
            player.isInsideFactory = !inElevator && FacilityPositionQuery.IsInsideFactory(revivePosition);
        }

        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            CustomMessagingManager messages = network.CustomMessagingManager;
            messages.RegisterNamedMessageHandler(MSG_MARK_SYNC, OnReceiveMark);
            messages.RegisterNamedMessageHandler(MSG_REVIVE_REQUEST, OnReceiveReviveRequest);
            messages.RegisterNamedMessageHandler(MSG_REVIVE_RESULT, OnReceiveReviveResult);
            messages.RegisterNamedMessageHandler(MSG_REVIVE_SYNC, OnReceiveRevive);
            messages.RegisterNamedMessageHandler(MSG_POINT_SYNC, OnReceivePointing);
            messages.RegisterNamedMessageHandler(MSG_INSPIRE_GESTURE, OnReceiveInspireGesture);
            messages.RegisterNamedMessageHandler(MSG_GESTURE_CANCEL, OnReceiveGestureCancel);
        }

        private static void RequestRevive(int playerId)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || network.CustomMessagingManager == null)
                return;

            if (network.IsServer)
            {
                HandleReviveRequestOnServer(network.LocalClientId, playerId);
                return;
            }

            if (!network.IsClient)
                return;

            FastBufferWriter writer = new FastBufferWriter(sizeof(int), Allocator.Temp);
            try
            {
                writer.WriteValueSafe(playerId);
                network.CustomMessagingManager.SendNamedMessage(
                    MSG_REVIVE_REQUEST,
                    NetworkManager.ServerClientId,
                    writer,
                    NetworkDelivery.ReliableSequenced);
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void BroadcastPointing(PlayerControllerB player, float duration)
        {
            if (player == null)
                return;

            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsClient || network.CustomMessagingManager == null)
                return;

            int playerId = (int)player.playerClientId;
            if (network.IsServer)
                SendPointMessage(playerId, duration, null);
            else
                SendPointMessage(playerId, duration, NetworkManager.ServerClientId);
            OpenPeerGestureWindow(duration);
        }

        private static void SendPointMessage(int playerId, float duration, ulong? clientId)
        {
            if (NetworkManager.Singleton == null || NetworkManager.Singleton.CustomMessagingManager == null)
                return;

            FastBufferWriter writer = new FastBufferWriter(sizeof(int) + sizeof(float), Allocator.Temp);
            try
            {
                writer.WriteValueSafe(playerId);
                writer.WriteValueSafe(duration);
                if (clientId.HasValue)
                {
                    NetworkManager.Singleton.CustomMessagingManager.SendNamedMessage(
                        MSG_POINT_SYNC,
                        clientId.Value,
                        writer,
                        NetworkDelivery.ReliableSequenced);
                }
                else
                {
                    NetworkManager.Singleton.CustomMessagingManager.SendNamedMessageToAll(
                        MSG_POINT_SYNC,
                        writer,
                        NetworkDelivery.ReliableSequenced);
                }
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void OnReceivePointing(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkManager.Singleton != null && senderClientId == NetworkManager.Singleton.LocalClientId)
                return;

            try
            {
                int playerId;
                float duration;
                reader.ReadValueSafe(out playerId);
                reader.ReadValueSafe(out duration);

                PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController;
                bool isLocalPlayer = local != null && (int)local.playerClientId == playerId;
                if (!isLocalPlayer)
                    StartRemotePointing(playerId, duration);

                if (NetworkManager.Singleton != null
                    && NetworkManager.Singleton.IsServer
                    && senderClientId != NetworkManager.Singleton.LocalClientId)
                {
                    SendPointMessage(playerId, duration, null);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"ForemanPingPatch: malformed point sync: {ex.Message}");
            }
        }

        private static void BroadcastInspireGesture(PlayerControllerB player)
        {
            if (player == null)
                return;

            if (SendPlayerIdToPeers(MSG_INSPIRE_GESTURE, (int)player.playerClientId))
                OpenPeerGestureWindow(ForemanGesturePack.InspireDurationSeconds);
        }

        // A local player's message for every peer: a client sends it to the host, which checks and
        // relays it; the host sends it to every client itself. True when it was sent.
        private static bool SendPlayerIdToPeers(string messageName, int playerId)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsClient || network.CustomMessagingManager == null)
                return false;

            if (network.IsServer)
            {
                RelayToClients(messageName, playerId, NetworkManager.ServerClientId);
                return true;
            }

            FastBufferWriter writer = new FastBufferWriter(sizeof(int), Allocator.Temp);
            try
            {
                writer.WriteValueSafe(playerId);
                network.CustomMessagingManager.SendNamedMessage(
                    messageName,
                    NetworkManager.ServerClientId,
                    writer,
                    NetworkDelivery.ReliableSequenced);
            }
            finally
            {
                writer.Dispose();
            }

            return true;
        }

        // Host fan-out to every client except the originator and the host, which already applied it.
        private static void RelayToClients(string messageName, int playerId, ulong excludeClientId)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer || network.CustomMessagingManager == null)
                return;

            IReadOnlyList<ulong> clients = network.ConnectedClientsIds;
            FastBufferWriter writer = new FastBufferWriter(sizeof(int), Allocator.Temp);
            try
            {
                writer.WriteValueSafe(playerId);
                for (int i = 0; i < clients.Count; i++)
                {
                    ulong clientId = clients[i];
                    if (clientId == excludeClientId || clientId == NetworkManager.ServerClientId)
                        continue;

                    network.CustomMessagingManager.SendNamedMessage(
                        messageName,
                        clientId,
                        writer,
                        NetworkDelivery.ReliableSequenced);
                }
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void OnReceiveInspireGesture(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || senderClientId == network.LocalClientId)
                return;

            try
            {
                int playerId;
                reader.ReadValueSafe(out playerId);

                if (network.IsServer)
                {
                    // Same ownership gate as a revive request: the transport sender, never the payload.
                    PlayerControllerB sender = FindPlayerByClientId(senderClientId);
                    InspireGestureVerdict verdict = ForemanGestureRelayRules.EvaluateHostInspireGesture(
                        sender != null,
                        sender != null && !sender.isPlayerDead && sender.isPlayerControlled,
                        sender != null ? (int)sender.playerClientId : -1,
                        playerId,
                        UpgradeTierSync.GetTier(senderClientId, InspireUpgrade.UPGRADE_ID));
                    if (verdict != InspireGestureVerdict.Relay)
                    {
                        Plugin.Log?.LogWarning(
                            $"ForemanPingPatch: inspire gesture from client {senderClientId} for player {playerId} refused ({verdict}).");
                        return;
                    }

                    StartInspireGesture(ResolvePlayerById(playerId));
                    RelayToClients(MSG_INSPIRE_GESTURE, playerId, senderClientId);
                    return;
                }

                if (senderClientId != NetworkManager.ServerClientId)
                    return;

                GameNetworkManager gameNetwork = GameNetworkManager.Instance;
                PlayerControllerB local = gameNetwork != null ? gameNetwork.localPlayerController : null;
                if (local != null && (int)local.playerClientId == playerId)
                    return;

                StartInspireGesture(ResolvePlayerById(playerId));
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"ForemanPingPatch: malformed inspire gesture sync: {ex.Message}");
            }
        }

        private static void OnReceiveGestureCancel(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || senderClientId == network.LocalClientId)
                return;

            try
            {
                int playerId;
                reader.ReadValueSafe(out playerId);

                if (network.IsServer)
                {
                    // The transport sender, never the payload, names whose gesture ends.
                    PlayerControllerB sender = FindPlayerByClientId(senderClientId);
                    GestureCancelVerdict verdict = ForemanGestureRelayRules.EvaluateHostGestureCancel(
                        sender != null,
                        sender != null ? (int)sender.playerClientId : -1,
                        playerId);
                    if (verdict != GestureCancelVerdict.Relay)
                    {
                        Plugin.Log?.LogWarning(
                            $"ForemanPingPatch: gesture cancel from client {senderClientId} for player {playerId} refused ({verdict}).");
                        return;
                    }

                    // The sender's player is never the host's local player, so this never re-sends.
                    CancelGestureForOtherAnimation(ResolvePlayerById(playerId));
                    RelayToClients(MSG_GESTURE_CANCEL, playerId, senderClientId);
                    return;
                }

                if (senderClientId != NetworkManager.ServerClientId)
                    return;

                GameNetworkManager gameNetwork = GameNetworkManager.Instance;
                PlayerControllerB local = gameNetwork != null ? gameNetwork.localPlayerController : null;
                if (local != null && (int)local.playerClientId == playerId)
                    return;

                CancelGestureForOtherAnimation(ResolvePlayerById(playerId));
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"ForemanPingPatch: malformed gesture cancel: {ex.Message}");
            }
        }

        private static void BroadcastMark(PingTarget target, int pingTier, PlayerControllerB pinger)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsClient) return;
            if (network.CustomMessagingManager == null) return;

            if (network.IsServer)
            {
                // #806: the host is the only writer of the pinger slot.
                int pingerSlot = pinger != null ? (int)pinger.playerClientId : -1;
                SendMarkMessageToAll(BuildMarkPayload(target, pingTier, hasPinger: true, pingerSlot));
            }
            else
            {
                // A client's ping carries the seven fields only; the host credits the sender.
                SendMarkMessage(BuildMarkPayload(target, pingTier, hasPinger: false, -1), NetworkManager.ServerClientId);
            }
        }

        private static void SendMarkMessageToAll(MarkPayload payload)
        {
            if (NetworkManager.Singleton == null || NetworkManager.Singleton.CustomMessagingManager == null) return;
            SendMarkMessage(payload, null);
        }

        /// <summary>
        /// F-FOREMAN-A-13: host re-broadcast of a client's mark, skipping the originator (whose
        /// own ApplyMark already ran) and the host itself. Mirrors
        /// <c>ForemanSupportPatch.RelaySupportState</c>; SendNamedMessageToAll would echo the
        /// mark back to the sender, refreshing its 5s timer and re-running the outline work.
        /// #806: the relay names the originator's slot as the pinger.
        /// </summary>
        private static void RelayMark(ulong excludeClientId, PingTarget target, int pingTier, int pingerSlot)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer || network.CustomMessagingManager == null) return;

            MarkPayload payload = BuildMarkPayload(target, pingTier, hasPinger: true, pingerSlot);
            foreach (ulong clientId in network.ConnectedClientsIds)
            {
                if (clientId == excludeClientId || clientId == network.LocalClientId)
                    continue;

                SendMarkMessage(payload, clientId);
            }
        }

        private static MarkPayload BuildMarkPayload(PingTarget target, int pingTier, bool hasPinger, int pingerSlot)
        {
            return new MarkPayload
            {
                Kind = (int)target.Kind,
                NetworkObjectId = target.NetworkObjectId,
                PlayerId = target.PlayerId,
                X = target.Position.x,
                Y = target.Position.y,
                Z = target.Position.z,
                Tier = pingTier,
                HasPinger = hasPinger,
                PingerSlot = pingerSlot
            };
        }

        private static void SendMarkMessage(MarkPayload payload, ulong? clientId)
        {
            if (NetworkManager.Singleton == null || NetworkManager.Singleton.CustomMessagingManager == null) return;

            int length = WriteMarkPayload(payload, MarkSendBuffer);
            FastBufferWriter writer = new FastBufferWriter(MARK_PAYLOAD_WITH_PINGER_BYTES, Allocator.Temp);
            try
            {
                writer.WriteBytesSafe(MarkSendBuffer, length);
                if (clientId.HasValue)
                {
                    NetworkManager.Singleton.CustomMessagingManager.SendNamedMessage(
                        MSG_MARK_SYNC,
                        clientId.Value,
                        writer,
                        NetworkDelivery.ReliableSequenced);
                }
                else
                {
                    NetworkManager.Singleton.CustomMessagingManager.SendNamedMessageToAll(
                        MSG_MARK_SYNC,
                        writer,
                        NetworkDelivery.ReliableSequenced);
                }
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void OnReceiveMark(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network != null && senderClientId == network.LocalClientId)
                return;

            try
            {
                // #806: the seven fields, then the host-written pinger slot; under 32 bytes is dropped.
                byte[] buffer = MarkReceiveBuffer;
                int length = Math.Min(reader.Length - reader.Position, buffer.Length);
                if (length < MARK_PAYLOAD_BYTES)
                    return;
                reader.ReadBytesSafe(ref buffer, length);
                if (!TryReadMarkPayload(buffer, length, out MarkPayload payload))
                    return;

                bool isServer = network != null && network.IsServer;
                PlayerControllerB sender = FindPlayerByClientId(senderClientId);
                int senderSlot = sender != null ? (int)sender.playerClientId : -1;
                PlayerControllerB[] players = StartOfRound.Instance != null ? StartOfRound.Instance.allPlayerScripts : null;
                int pingerSlot = ResolvePingerSlot(
                    isServer,
                    senderSlot,
                    payload.HasPinger,
                    payload.PingerSlot,
                    players != null ? players.Length : 0,
                    IsRealPlayerSlot);

                PingTarget target = ResolveNetworkTarget(
                    (MarkKind)payload.Kind,
                    payload.NetworkObjectId,
                    payload.PlayerId,
                    new Vector3(payload.X, payload.Y, payload.Z));
                ApplyMark(target, payload.Tier, fromNetwork: true, showScanNode: true, pinger: ResolvePlayerById(pingerSlot));
                if (isServer && senderClientId != network.LocalClientId)
                {
                    RelayMark(senderClientId, target, payload.Tier, senderSlot);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"ForemanPingPatch: malformed mark sync: {ex.Message}");
            }
        }

        private static PingTarget ResolveNetworkTarget(MarkKind kind, ulong netId, int playerId, Vector3 position)
        {
            GameObject root = null;
            if (kind == MarkKind.Player && StartOfRound.Instance != null && playerId >= 0 && playerId < StartOfRound.Instance.allPlayerScripts.Length)
            {
                PlayerControllerB player = StartOfRound.Instance.allPlayerScripts[playerId];
                if (player != null)
                    root = player.gameObject;
            }

            if (root == null && netId != 0UL && NetworkManager.Singleton != null)
            {
                NetworkObject netObject;
                if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(netId, out netObject) && netObject != null)
                    root = netObject.gameObject;
            }

            if (root == null)
                root = FindTargetNear(kind, position);

            return new PingTarget
            {
                Kind = kind,
                Root = root,
                NetworkObjectId = netId,
                PlayerId = playerId,
                Position = position,
                Label = kind.ToString().ToLowerInvariant()
            };
        }

        private static GameObject FindTargetNear(MarkKind kind, Vector3 position)
        {
            if (position == Vector3.zero)
                return null;

            GameObject best = null;
            float bestSqr = TARGET_NETWORK_FALLBACK_RADIUS * TARGET_NETWORK_FALLBACK_RADIUS;

            switch (kind)
            {
                case MarkKind.Enemy:
                    FindClosestEnemy(position, ref best, ref bestSqr);
                    break;
                case MarkKind.Item:
                    FindClosestComponent<GrabbableObject>(position, ref best, ref bestSqr);
                    break;
                case MarkKind.Entrance:
                    FindClosestComponent<EntranceTeleport>(position, ref best, ref bestSqr);
                    break;
                // F-FOREMAN-A-3: the new kinds need the same position fallback the others have,
                // or a client that has not spawned the NetworkObject yet drops the mark.
                case MarkKind.Trap:
                    FindClosestComponent<Turret>(position, ref best, ref bestSqr);
                    FindClosestComponent<Landmine>(position, ref best, ref bestSqr);
                    FindClosestComponent<SpikeRoofTrap>(position, ref best, ref bestSqr);
                    break;
                case MarkKind.Interactable:
                    FindClosestComponent<InteractTrigger>(position, ref best, ref bestSqr);
                    break;
            }

            return best;
        }

        private static void FindClosestEnemy(Vector3 position, ref GameObject best, ref float bestSqr)
        {
            EnemyAI[] enemies = UnityEngine.Object.FindObjectsOfType<EnemyAI>();
            for (int i = 0; i < enemies.Length; i++)
            {
                EnemyAI enemy = enemies[i];
                if (enemy == null || enemy.isEnemyDead)
                    continue;

                ConsiderClosest(enemy.gameObject, RenderableTargetGeometry.ResolveEnemyCenter(enemy), position, ref best, ref bestSqr);
            }
        }

        private static void FindClosestComponent<T>(Vector3 position, ref GameObject best, ref float bestSqr) where T : Component
        {
            T[] components = UnityEngine.Object.FindObjectsOfType<T>();
            for (int i = 0; i < components.Length; i++)
            {
                T component = components[i];
                if (component == null)
                    continue;

                GameObject root = RenderableTargetGeometry.ResolveRenderableRoot(component.gameObject, component.gameObject);
                ConsiderClosest(root, RenderableTargetGeometry.ResolveRendererCenter(root, component.transform.position), position, ref best, ref bestSqr);
            }
        }

        private static void ConsiderClosest(
            GameObject root,
            Vector3 center,
            Vector3 position,
            ref GameObject best,
            ref float bestSqr)
        {
            if (root == null)
                return;

            float sqr = (center - position).sqrMagnitude;
            if (sqr >= bestSqr)
                return;

            best = root;
            bestSqr = sqr;
        }

        private static string DescribeCollider(Collider collider)
        {
            if (collider == null)
                return "null";

            return $"{collider.gameObject.name}/{collider.GetType().Name}";
        }

        private static void OnReceiveReviveRequest(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer)
                return;

            try
            {
                int playerId;
                reader.ReadValueSafe(out playerId);
                HandleReviveRequestOnServer(senderClientId, playerId);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"ForemanPingPatch: malformed revive request: {ex.Message}");
            }
        }

        private static void HandleReviveRequestOnServer(ulong requesterClientId, int playerId)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer)
                return;

            PlayerControllerB requester = FindPlayerByClientId(requesterClientId);
            if (requester == null || requester.isPlayerDead || !requester.isPlayerControlled)
            {
                SendReviveResult(requesterClientId, InspireResult.InvalidTarget);
                return;
            }

            // F-FOREMAN-A-20: everything else on this path was already server-authoritative;
            // ownership was the one gap. The tier comes from the broadcast UpgradeTierSync table,
            // keyed by the connection's actualClientId (never a payload-supplied id).
            if (UpgradeTierSync.GetTier(requesterClientId, InspireUpgrade.UPGRADE_ID) < 1)
            {
                Plugin.Log?.LogWarning(
                    $"ForemanPingPatch: revive request from client {requesterClientId} without the Inspire upgrade; ignoring.");
                SendReviveResult(requesterClientId, InspireResult.InvalidTarget);
                return;
            }

            // F-FOREMAN-A-2: the cooldown used to be purely client-side, so a modified client could
            // re-roll the 50% every frame until it succeeded. #701: the host charges it on every
            // attempt by a valid owner, before any target, range, gib or roll decision.
            if (!InspireAttemptRules.TryStartHostAttempt(requesterClientId, Time.time))
            {
                SendReviveResult(requesterClientId, InspireResult.OnCooldown);
                return;
            }

            PlayerControllerB target = null;
            if (StartOfRound.Instance != null
                && playerId >= 0
                && playerId < StartOfRound.Instance.allPlayerScripts.Length)
            {
                target = StartOfRound.Instance.allPlayerScripts[playerId];
            }

            DeadBodyInfo body = target != null ? target.deadBody : null;
            if (target == null
                || !target.isPlayerDead
                || body == null
                || body.playerScript != target)
            {
                SendReviveResult(requesterClientId, InspireResult.InvalidTarget);
                return;
            }

            // A body a player or an enemy holds is refused before the roll: the revive would leave
            // the holder an empty body item. The attempt has already paid its cooldown above.
            if (IsRefusedAsHeld(body))
            {
                SendReviveResult(requesterClientId, InspireResult.InvalidTarget);
                return;
            }

            Vector3 bodyPosition = ResolveBodyCenter(body);
            if (Vector3.Distance(requester.transform.position, bodyPosition) > InspireUpgrade.REVIVE_RANGE)
            {
                SendReviveResult(requesterClientId, InspireResult.OutOfRange);
                return;
            }

            // #701: a body BloodFX gibbed is refused before the roll; without BloodFX the roll
            // alone decides. Either way the attempt has already paid its cooldown above.
            InspireResult result = InspireAttemptRules.ResolveAttempt(playerId, InspireBodyGibbed, InspireRoll);
            if (result == InspireResult.Success)
            {
                // The host finds the floor under the body once; every machine stands the player at
                // rest height on it.
                bool floorFound = Physics.Raycast(
                    bodyPosition + Vector3.up * REVIVE_FLOOR_PROBE_LIFT,
                    Vector3.down,
                    out RaycastHit floorHit,
                    REVIVE_FLOOR_PROBE_LENGTH,
                    LevelGeometryAndRailingMask(),
                    QueryTriggerInteraction.Ignore);
                float standHeight = InspireReviveRules.StandHeight(
                    floorFound, floorHit.point.y + InspireReviveRules.STAND_FLOOR_CLEARANCE, bodyPosition.y);
                // Read before the revive cuts the item loose from the corpse.
                RagdollGrabbableObject bodyItem = BodyItemOf(body, out bool bodyHeld);
                RevivePlayerLocal(playerId, bodyPosition, standHeight);
                BroadcastRevive(playerId, bodyPosition, standHeight);
                RemoveBodyItemAfterRevive(bodyItem, bodyHeld);
            }

            SendReviveResult(requesterClientId, result);
        }

        private static PlayerControllerB FindPlayerByClientId(ulong clientId)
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

        private static void SendReviveResult(ulong requesterClientId, InspireResult result)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer || network.CustomMessagingManager == null)
                return;

            if (network.IsClient && requesterClientId == network.LocalClientId)
            {
                ShowReviveResult(result);
                return;
            }

            FastBufferWriter writer = new FastBufferWriter(sizeof(byte), Allocator.Temp);
            try
            {
                writer.WriteValueSafe((byte)result);
                network.CustomMessagingManager.SendNamedMessage(
                    MSG_REVIVE_RESULT,
                    requesterClientId,
                    writer,
                    NetworkDelivery.ReliableSequenced);
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void OnReceiveReviveResult(ulong senderClientId, FastBufferReader reader)
        {
            if (senderClientId != NetworkManager.ServerClientId)
                return;

            try
            {
                byte result;
                reader.ReadValueSafe(out result);
                ShowReviveResult((InspireResult)result);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"ForemanPingPatch: malformed revive result: {ex.Message}");
            }
        }

        private static void ShowReviveResult(InspireResult result)
        {
            // #701: the client paid its cooldown when it sent the attempt; this only reports.
            // Success shows nothing: the revive itself is the feedback.
            switch (result)
            {
                case InspireResult.NoResponse:
                    HUDManager.Instance?.DisplayTip("INSPIRE", "No response...", isWarning: true);
                    break;
                case InspireResult.OnCooldown:
                    HUDManager.Instance?.DisplayTip("INSPIRE", "Still recovering.", isWarning: true);
                    break;
                case InspireResult.BodyTooDamaged:
                    HUDManager.Instance?.DisplayTip("INSPIRE", "Body too damaged.", isWarning: true);
                    break;
                case InspireResult.OutOfRange:
                    HUDManager.Instance?.DisplayTip("INSPIRE", "Move closer to the body.", isWarning: true);
                    break;
                case InspireResult.InvalidTarget:
                    // The host answers a held body the same way; this machine's copy of the body the
                    // request named tells the carried case apart.
                    HUDManager.Instance?.DisplayTip(
                        "INSPIRE",
                        IsRefusedAsHeld(_inspireRequestBody) ? "Body is being carried." : "Target is no longer available.",
                        isWarning: true);
                    break;
            }
        }

        /// <summary>
        /// #701: Inspire's attempt cooldown and the host's revive decision. Free of Unity, BepInEx
        /// and Harmony (callers pass the clock, the gib check and the roll) so a harness can drive
        /// it by reflection on the built DLL. Every attempt pays the cooldown, success or not, on
        /// both sides: the client stamps before it sends the request, the host stamps before it
        /// looks at the target. The host's stamp is the one that counts.
        /// </summary>
        internal static class InspireAttemptRules
        {
            // The host refuses only when a request lands this far inside the requester's window,
            // so a client retry sent the moment its own window ends is not eaten by latency jitter.
            internal const float HostCooldownGraceSeconds = 0.25f;

            // The local player's next allowed attempt, on the local clock.
            internal static float ClientReadyAt;

            // Host only: each requester's next allowed attempt on the host clock, keyed by the
            // connection's actualClientId.
            internal static readonly Dictionary<ulong, float> HostReadyAtByClient = new Dictionary<ulong, float>();

            internal static bool TryStartClientAttempt(float now)
            {
                if (now < ClientReadyAt)
                    return false;

                ClientReadyAt = now + InspireUpgrade.COOLDOWN_SECONDS;
                return true;
            }

            internal static bool TryStartHostAttempt(ulong requesterClientId, float now)
            {
                if (HostReadyAtByClient.TryGetValue(requesterClientId, out float readyAt)
                    && now < readyAt - HostCooldownGraceSeconds)
                {
                    return false;
                }

                HostReadyAtByClient[requesterClientId] = now + InspireUpgrade.COOLDOWN_SECONDS;
                return true;
            }

            /// <summary>A gibbed body is refused without rolling; otherwise a roll above
            /// <see cref="InspireUpgrade.REVIVE_CHANCE"/> gets no response.</summary>
            internal static InspireResult ResolveAttempt(int targetSlot, Func<int, bool> isBodyGibbed, Func<float> roll)
            {
                if (isBodyGibbed != null && isBodyGibbed(targetSlot))
                    return InspireResult.BodyTooDamaged;

                return roll() > InspireUpgrade.REVIVE_CHANCE ? InspireResult.NoResponse : InspireResult.Success;
            }

            internal static void ResetClient() => ClientReadyAt = 0f;

            internal static void ResetHost() => HostReadyAtByClient.Clear();
        }

        private static void BroadcastRevive(int playerId, Vector3 bodyCentre, float standHeight)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer || network.CustomMessagingManager == null)
                return;

            FastBufferWriter writer = new FastBufferWriter(sizeof(int) + sizeof(float) * 3 + InspireReviveRules.STAND_HEIGHT_BYTES, Allocator.Temp);
            try
            {
                writer.WriteValueSafe(playerId);
                writer.WriteValueSafe(bodyCentre.x);
                writer.WriteValueSafe(bodyCentre.y);
                writer.WriteValueSafe(bodyCentre.z);
                writer.WriteValueSafe(standHeight);
                network.CustomMessagingManager.SendNamedMessageToAll(
                    MSG_REVIVE_SYNC,
                    writer,
                    NetworkDelivery.ReliableSequenced);
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void OnReceiveRevive(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || network.IsServer || senderClientId != NetworkManager.ServerClientId)
                return;

            try
            {
                int playerId;
                float x, y, z;
                reader.ReadValueSafe(out playerId);
                reader.ReadValueSafe(out x);
                reader.ReadValueSafe(out y);
                reader.ReadValueSafe(out z);
                bool hasStandHeight = InspireReviveRules.HasStandHeight(reader.Length - reader.Position);
                float standHeight = 0f;
                if (hasStandHeight)
                    reader.ReadValueSafe(out standHeight);
                RevivePlayerLocal(playerId, new Vector3(x, y, z), InspireReviveRules.StandHeight(hasStandHeight, standHeight, y));
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"ForemanPingPatch: malformed revive sync: {ex.Message}");
            }
        }
    }
}

#pragma warning restore Harmony003
