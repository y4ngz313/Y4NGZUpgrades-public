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
using Y4NGZUpgrades.Interactive;
using Y4NGZUpgrades.Interactive.Hud;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    [HarmonyPatch]
    internal static class WorklightBeaconPatch
    {
        private const string MSG_THROW_SYNC = "WorklightBeacon_Throw";
        private const string MSG_PICKUP_SYNC = "WorklightBeacon_Pickup";
        private const string MSG_STICK_SYNC = "WorklightBeacon_Stick";
        private const string PROMPT_KEY = "worklight_beacon";
        private const string PackId = "y4ngz.upgrades.worklight_beacon";
        private const string InteractionId = "y4ngz.worklight_beacon.throw";
        private const string LocalBundleFileName = "y4ngz-interactions-worklightbeacon-playeranimations.animationbundle";
        private const string ThirdPersonBundleFileName = "y4ngz-interactions-worklightbeacon-thirdperson.animationbundle";
        private const string FirstPersonClipName = "WorklightBeacon_FirstPersonArms_Throw";
        private const string ThirdPersonClipName = "Y4NGZ_WorklightThrow_TP";
        private const string PropPrefabName = "Y4NGZ_WorklightBeacon_Prop";
        private const float LocalOverlayDurationSeconds = 1.0f;
        private const float LocalOverlayFadeInSeconds = 0.08f;
        private const float LocalOverlayFadeOutSeconds = 0.15f;

        private const string THROW_ANIMATION = "PullGrenadePin";
        private const string THROW_ANIMATION_FULL_PATH = "UpperBodyEmotes.PullGrenadePin";
        private const int UPPER_BODY_EMOTES_LAYER = 3;
        private const float UPPER_BODY_SECONDS = 1.16f;
        private const string STOW_REASON = "worklight-beacon-throw";
        // Backstop for a coroutine that dies with its player mid-throw.
        private const float STOW_TIMEOUT_SECONDS = 4f;

        private static readonly int ThrowAnimationHash = Animator.StringToHash(THROW_ANIMATION);
        private static readonly int ThrowAnimationFullPathHash = Animator.StringToHash(THROW_ANIMATION_FULL_PATH);

        private static int _chargesRemaining;
        private static float _cooldownTimer;
        // The local first-person throw's session (Empty after a vanilla fallback). TryThrow waits for
        // it to end, so a throw never starts while the previous one still holds the body and arms.
        private static InteractionAnimationHandle _throwHandle = InteractionAnimationHandle.Empty;
        private static bool _roundChargeGranted;
        private static int _grantedMaxCharges;
        private static bool _localOverlayRegistered;
        private static bool _localOverlayWarned;
        private static AssetBundle _localThrowBundle;
        private static AssetBundle _localThirdPersonBundle;
        private static uint _nextBeaconId = 1u;
        // F-FOREMAN-B-20: host-side throw gate: when each sender's next throw is due, keyed by the
        // connection the message arrived on.
        private static readonly Dictionary<ulong, float> HostThrowDueAtByClient = new Dictionary<ulong, float>();

        private static void StopAndClearThrowHandle(InteractionAnimationStopReason reason)
        {
            if (_throwHandle.IsValid)
            {
                LCInteractionAnimationAPI.TryStopInteraction(_throwHandle, reason);
                _throwHandle = InteractionAnimationHandle.Empty;
            }
        }

        // Per-round reset, dispatched by RoundLifecycle.RoundStarted. It used to postfix
        // StartOfRound.StartGame, which never runs on a client (#214).
        internal static void OnRoundStarted()
        {
            int maxCharges = WorklightBeaconUpgrade.GetMaxCharges();
            _chargesRemaining = maxCharges;
            _roundChargeGranted = maxCharges > 0;
            _grantedMaxCharges = maxCharges;
            _cooldownTimer = 0f;
            StopAndClearThrowHandle(InteractionAnimationStopReason.RoundUnloaded);
            _nextBeaconId = 1u;
            HostThrowDueAtByClient.Clear();
            EnsureLocalOverlayRegistered();
            WorklightObserverThrow.EnsurePackRegistered();
        }

        internal static void OnEndOfGame()
        {
            WorklightBeaconProjectile.DestroyAllActive();
            WorklightObserverThrow.OnEndOfGame();
            Y4ngzPromptOverlay.ClearPostPlayerMenuPrompt(PROMPT_KEY);
            _chargesRemaining = 0;
            _roundChargeGranted = false;
            _grantedMaxCharges = 0;
            _cooldownTimer = 0f;
            StopAndClearThrowHandle(InteractionAnimationStopReason.RoundUnloaded);
            HostThrowDueAtByClient.Clear();
        }

        internal static void OnDisconnected()
        {
            _localOverlayRegistered = false;
            _localOverlayWarned = false;
            WorklightObserverThrow.OnDisconnected();
            HostThrowDueAtByClient.Clear();
            _cooldownTimer = 0f;
            StopAndClearThrowHandle(InteractionAnimationStopReason.PlayerInvalidated);
            Y4ngzPromptOverlay.ClearPostPlayerMenuPrompt(PROMPT_KEY);
        }

        internal static void TickLocalPlayer(PlayerControllerB player)
        {
            if (player == null) return;
            if (!player.IsOwner || !player.isPlayerControlled) return;
            if (player != GameNetworkManager.Instance?.localPlayerController) return;

            if (_cooldownTimer > 0f)
                _cooldownTimer = Mathf.Max(0f, _cooldownTimer - Time.deltaTime);

            UpdatePrompt(player);

            if (player.isPlayerDead) return;
            if (player.quickMenuManager != null && player.quickMenuManager.isMenuOpen) return;
            if (player.isTypingChat) return;
            if (player.inTerminalMenu) return;
            if (player.inSpecialInteractAnimation) return;
            if (CourierDronePatch.IsLocalInputCaptured) return;
            if (LCInteractionAnimationAPI.IsPlayerBodyClaimed(player, out _)) return;

            if (Gui.UpgradeInput.WasPressed(Gui.Plugin.Keybinds?.WorklightBeacon))
                TryThrow(player);
        }

        [HarmonyPatch(typeof(PlayerControllerB), "Interact_performed")]
        [HarmonyPrefix]
        private static bool PreInteractPerformed(PlayerControllerB __instance)
        {
            // The drone pilot owns this press (Lift). The capture prefix already refused vanilla's
            // interact, but HarmonyX still runs this one: no beacon pickup.
            if (CourierDronePatch.IsLocalInputCapturedFor(__instance))
                return false;

            if (__instance == null
                || __instance != GameNetworkManager.Instance?.localPlayerController
                || !WorklightBeaconProjectile.TryGetAimedBeacon(__instance, out WorklightBeaconProjectile beacon))
            {
                return true;
            }

            TryPickupBeacon(beacon, __instance);
            return false;
        }

        private static void TryThrow(PlayerControllerB player)
        {
            if (StartOfRound.Instance == null) return;
            if (!WorklightBeaconUpgrade.IsUnlocked()) return;
            if (player.isInHangarShipRoom) return;
            if (StartOfRound.Instance.inShipPhase) return;
            if (_cooldownTimer > 0f) return;
            if (WorklightBeaconThrowRules.ThrowWaitsForPreviousThrow(
                    _throwHandle.IsValid,
                    _throwHandle.IsValid && LCInteractionAnimationAPI.IsInteractionActive(_throwHandle)))
                return;

            int max = WorklightBeaconUpgrade.GetMaxCharges();
            EnsureRoundChargeAvailable(max);
            if (_chargesRemaining <= 0) return;

            _chargesRemaining--;
            _cooldownTimer = WorklightBeaconThrowRules.ThrowCooldownSeconds;

            PlayThrowAnimation(player);

            Vector3 spawnPosition = player.gameplayCamera != null
                ? player.gameplayCamera.transform.position + player.gameplayCamera.transform.forward * 0.4f
                : player.transform.position + player.transform.forward * 0.4f + Vector3.up * 1.2f;
            Vector3 throwDirection = player.gameplayCamera != null
                ? player.gameplayCamera.transform.forward
                : player.transform.forward;

            ulong playerNetObjId = player.NetworkObjectId;
            uint beaconId = _nextBeaconId++;
            int tier = WorklightBeaconUpgrade.GetTier();
            // Spawn locally first: the charge is already spent, so a failure inside the send path
            // must not be able to swallow the beacon the thrower paid for.
            player.StartCoroutine(DelayedSpawn(playerNetObjId, beaconId, tier, spawnPosition, throwDirection, isLocalThrower: true));
            BroadcastThrow(playerNetObjId, beaconId, tier, spawnPosition, throwDirection);
        }

#pragma warning disable Harmony003
        private const int THROW_PAYLOAD_BYTES = sizeof(ulong) + sizeof(uint) + sizeof(int) + sizeof(float) * 6;
        private const int PICKUP_PAYLOAD_BYTES = sizeof(ulong) + sizeof(uint);

        private static void WriteThrow(FastBufferWriter writer, ulong playerNetObjId, uint beaconId, int tier, Vector3 position, Vector3 direction)
        {
            writer.WriteValueSafe(playerNetObjId);
            writer.WriteValueSafe(beaconId);
            writer.WriteValueSafe(tier);
            writer.WriteValueSafe(position.x);
            writer.WriteValueSafe(position.y);
            writer.WriteValueSafe(position.z);
            writer.WriteValueSafe(direction.x);
            writer.WriteValueSafe(direction.y);
            writer.WriteValueSafe(direction.z);
        }

        /// <summary>
        /// Netcode has no client-to-all primitive - SendNamedMessageToAll reads ConnectedClientsIds,
        /// whose getter throws off-host. The host broadcasts; a client sends to the host, which
        /// relays. Send failures are logged, never thrown: the caller has already spent a charge.
        /// </summary>
        private static void BroadcastThrow(ulong playerNetObjId, uint beaconId, int tier, Vector3 position, Vector3 direction)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsClient) return;
            CustomMessagingManager messaging = network.CustomMessagingManager;
            if (messaging == null) return;

            FastBufferWriter writer = new FastBufferWriter(THROW_PAYLOAD_BYTES, Allocator.Temp);
            try
            {
                WriteThrow(writer, playerNetObjId, beaconId, tier, position, direction);
                if (network.IsServer)
                    messaging.SendNamedMessageToAll(MSG_THROW_SYNC, writer);
                else
                    messaging.SendNamedMessage(MSG_THROW_SYNC, NetworkManager.ServerClientId, writer);
            }
            catch (System.Exception ex)
            {
                Plugin.Log?.LogWarning($"[WorklightBeacon] throw send failed: {ex.Message}");
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void RelayThrow(ulong excludeClientId, ulong playerNetObjId, uint beaconId, int tier, Vector3 position, Vector3 direction)
        {
            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messaging = network?.CustomMessagingManager;
            if (network == null || messaging == null || !network.IsServer) return;

            foreach (ulong clientId in network.ConnectedClientsIds)
            {
                if (clientId == excludeClientId || clientId == network.LocalClientId)
                    continue;

                FastBufferWriter writer = new FastBufferWriter(THROW_PAYLOAD_BYTES, Allocator.Temp);
                try
                {
                    WriteThrow(writer, playerNetObjId, beaconId, tier, position, direction);
                    messaging.SendNamedMessage(MSG_THROW_SYNC, clientId, writer);
                }
                catch (System.Exception ex)
                {
                    Plugin.Log?.LogWarning($"[WorklightBeacon] throw relay to {clientId} failed: {ex.Message}");
                }
                finally
                {
                    writer.Dispose();
                }
            }
        }

        /// <summary>
        /// F-FOREMAN-B-20: the host drops a relay that comes ahead of the sender's throw schedule
        /// (<see cref="WorklightBeaconThrowRules.HostAcceptsThrow"/>: one throw per cooldown, up to
        /// <see cref="WorklightBeaconThrowRules.HostThrowToleranceSeconds"/> early for network jitter)
        /// or that would push the sender past the level-3 charge count of live beacons, and commits the
        /// sender's next due time only when both pass. This cannot check upgrade ownership:
        /// worklight_beacon is not one of UpgradeTierSync.SyncedUpgradeIds, so the host has no
        /// authoritative tier for a client.
        /// </summary>
        private static bool HostAllowsThrow(ulong senderClientId, ulong throwerNetObjId)
        {
            float dueAt = HostThrowDueAtByClient.TryGetValue(senderClientId, out float scheduled)
                ? scheduled
                : float.NegativeInfinity;
            if (!WorklightBeaconThrowRules.HostAcceptsThrow(Time.realtimeSinceStartup, dueAt, out float nextDueAt))
                return false;

            if (WorklightBeaconProjectile.CountActiveFor(throwerNetObjId)
                >= WorklightBeaconUpgrade.MAX_LIVE_BEACONS_PER_THROWER)
            {
                return false;
            }

            HostThrowDueAtByClient[senderClientId] = nextDueAt;
            return true;
        }

        private static PlayerControllerB ResolvePlayerByActualClientId(ulong clientId)
        {
            PlayerControllerB[] players = StartOfRound.Instance?.allPlayerScripts;
            if (players == null)
                return null;

            for (int i = 0; i < players.Length; i++)
            {
                if (players[i] != null && players[i].actualClientId == clientId)
                    return players[i];
            }

            return null;
        }

        private static void OnReceiveThrowEvent(ulong senderClientId, FastBufferReader reader)
        {
            try
            {
                ulong playerNetObjId;
                uint beaconId;
                int tier;
                float px, py, pz, dx, dy, dz;
                reader.ReadValueSafe(out playerNetObjId);
                reader.ReadValueSafe(out beaconId);
                reader.ReadValueSafe(out tier);
                reader.ReadValueSafe(out px);
                reader.ReadValueSafe(out py);
                reader.ReadValueSafe(out pz);
                reader.ReadValueSafe(out dx);
                reader.ReadValueSafe(out dy);
                reader.ReadValueSafe(out dz);

                NetworkManager network = NetworkManager.Singleton;
                if (network != null && network.IsServer && senderClientId != network.LocalClientId)
                {
                    // The thrower id in the payload is attacker-controlled. The host replaces it
                    // with the player behind the connection the message arrived on, so a client
                    // can only ever throw a beacon as itself.
                    PlayerControllerB sender = ResolvePlayerByActualClientId(senderClientId);
                    if (sender == null)
                        return;

                    playerNetObjId = sender.NetworkObjectId;
                    // F-FOREMAN-B-20: worklight_beacon is not in UpgradeTierSync, so the host has
                    // no synced tier to resolve for the sender - clamp the attacker-supplied tier
                    // to the real range and bound the damage by rate and by live count instead.
                    tier = Mathf.Clamp(tier, 1, 3);
                    if (!HostAllowsThrow(senderClientId, playerNetObjId))
                        return;

                    RelayThrow(
                        senderClientId,
                        playerNetObjId,
                        beaconId,
                        tier,
                        new Vector3(px, py, pz),
                        new Vector3(dx, dy, dz));
                }

                PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController;
                if (local != null && local.NetworkObjectId == playerNetObjId)
                    return;

                MonoBehaviour host = HUDManager.Instance != null
                    ? HUDManager.Instance
                    : StartOfRound.Instance;
                if (host == null)
                {
                    WorklightBeaconProjectile.Spawn(new Vector3(px, py, pz), new Vector3(dx, dy, dz), WorklightBeaconUpgrade.THROW_FORCE, playerNetObjId, beaconId, tier);
                    return;
                }

                host.StartCoroutine(DelayedSpawn(
                    playerNetObjId,
                    beaconId,
                    tier,
                    new Vector3(px, py, pz),
                    new Vector3(dx, dy, dz),
                    isLocalThrower: false));
            }
            catch (System.Exception ex)
            {
                Plugin.Log?.LogWarning($"[WorklightBeacon] malformed throw sync: {ex.Message}");
            }
        }
#pragma warning restore Harmony003

        private static IEnumerator DelayedSpawn(ulong playerNetObjId, uint beaconId, int tier, Vector3 position, Vector3 direction, bool isLocalThrower)
        {
            GameObject handLamp = isLocalThrower
                ? MountLocalBodyHandLamp(playerNetObjId)
                : PlayObserverThrow(playerNetObjId);
            yield return new WaitForSeconds(WorklightBeaconThrowRules.ReleaseDelaySeconds);
            ResolveReleasePose(playerNetObjId, ref position, ref direction);
            // The hand lamp, when there is one, leaves the hand in the step that spawns the projectile, so no frame shows both.
            WorklightObserverThrow.ReleaseLamp(handLamp);
            WorklightBeaconProjectile.Spawn(position, direction, WorklightBeaconUpgrade.THROW_FORCE, playerNetObjId, beaconId, tier);
        }

        private static GameObject MountLocalBodyHandLamp(ulong playerNetObjId)
        {
            if (!_throwHandle.IsValid)
                return null;

            PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController;
            if (local == null || local.NetworkObjectId != playerNetObjId)
                return null;

            return WorklightObserverThrow.MountBodyHandLamp(local, _throwHandle);
        }

        private static GameObject PlayObserverThrow(ulong playerNetObjId)
        {
            PlayerControllerB[] players = StartOfRound.Instance != null ? StartOfRound.Instance.allPlayerScripts : null;
            if (players == null)
                return null;

            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (player != null && player.NetworkObjectId == playerNetObjId)
                    return WorklightObserverThrow.Play(player);
            }

            return null;
        }

        private static void ResolveReleasePose(ulong playerNetObjId, ref Vector3 position, ref Vector3 direction)
        {
            PlayerControllerB[] players = StartOfRound.Instance?.allPlayerScripts;
            if (players == null)
                return;

            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (player == null || player.NetworkObjectId != playerNetObjId)
                    continue;

                bool isLocal = player == GameNetworkManager.Instance?.localPlayerController;
                Transform hand;
                if (isLocal)
                {
                    Transform searchRoot = player.playerModelArmsMetarig != null
                        ? player.playerModelArmsMetarig
                        : player.playerBodyAnimator?.transform;
                    hand = FindChildRecursive(searchRoot, "hand.R");
                }
                else
                {
                    hand = WorklightObserverThrow.FindBodyRightHand(player);
                }

                // F-FOREMAN-B-2: only the thrower may re-derive the aim. Observers used to fall
                // back to player.transform.forward - body yaw with the pitch discarded - so a
                // beacon thrown up a stairwell landed metres away on their screens. Everyone else
                // uses the transmitted direction verbatim and only moves the *origin* to the hand
                // they can actually see.
                if (isLocal && player.gameplayCamera != null)
                    direction = player.gameplayCamera.transform.forward;
                Vector3 aim = direction.sqrMagnitude > 0.0001f
                    ? direction.normalized
                    : player.transform.forward;

                if (hand != null)
                    position = hand.position + aim * 0.12f;
                else if (isLocal && player.gameplayCamera != null)
                    position = player.gameplayCamera.transform.position + aim * 0.35f;
                else
                    position = player.transform.position + Vector3.up * 1.2f + aim * 0.25f;
                return;
            }
        }

        private static Transform FindChildRecursive(Transform root, string childName)
        {
            if (root == null || string.IsNullOrWhiteSpace(childName))
                return null;
            if (string.Equals(root.name, childName, StringComparison.OrdinalIgnoreCase))
                return root;

            for (int i = 0; i < root.childCount; i++)
            {
                Transform found = FindChildRecursive(root.GetChild(i), childName);
                if (found != null)
                    return found;
            }

            return null;
        }

        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            CustomMessagingManager messages = network.CustomMessagingManager;
            messages.RegisterNamedMessageHandler(MSG_THROW_SYNC, OnReceiveThrowEvent);
            messages.RegisterNamedMessageHandler(MSG_PICKUP_SYNC, OnReceivePickupEvent);
            messages.RegisterNamedMessageHandler(MSG_STICK_SYNC, OnReceiveStickEvent);
        }

        private static void UpdatePrompt(PlayerControllerB player)
        {
            if (!WorklightBeaconUpgrade.IsUnlocked()
                || player == null
                || player.isPlayerDead
                || player.isTypingChat
                || player.inTerminalMenu
                || player.inSpecialInteractAnimation
                || player.isInHangarShipRoom
                || CourierDronePatch.IsLocalInputCaptured
                || LCInteractionAnimationAPI.IsPlayerBodyClaimed(player, out _)
                || (StartOfRound.Instance != null && StartOfRound.Instance.inShipPhase)
                || (player.quickMenuManager != null && player.quickMenuManager.isMenuOpen))
            {
                Y4ngzPromptOverlay.ClearPostPlayerMenuPrompt(PROMPT_KEY);
                return;
            }

            int max = WorklightBeaconUpgrade.GetMaxCharges();
            EnsureRoundChargeAvailable(max);

            string bindingPath = Gui.UpgradeInput.EffectivePath(Gui.Plugin.Keybinds?.WorklightBeacon);
            if (_cachedPromptText == null
                || !string.Equals(_cachedPromptPath, bindingPath, StringComparison.Ordinal)
                || _cachedPromptCharges != _chargesRemaining
                || _cachedPromptMax != max)
            {
                _cachedPromptPath = bindingPath;
                _cachedPromptCharges = _chargesRemaining;
                _cachedPromptMax = max;
                string key = Gui.UpgradeInput.DisplayLabel(Gui.Plugin.Keybinds?.WorklightBeacon, "V");
                _cachedPromptText = $"Worklights: [{key}] {_chargesRemaining}/{max}";
            }

            Y4ngzPromptOverlay.SetPostPlayerMenuPrompt(PROMPT_KEY, _cachedPromptText);
        }

        private static string _cachedPromptText;
        private static string _cachedPromptPath;
        private static int _cachedPromptCharges = -1;
        private static int _cachedPromptMax = -1;

        internal static void TryPickupBeacon(WorklightBeaconProjectile beacon, PlayerControllerB player)
        {
            if (beacon == null || player == null)
                return;

            PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController;
            if (local != null && player != local)
                return;
            if (!WorklightBeaconUpgrade.IsUnlocked())
                return;
            // A second interact before the end of the frame, through this or the InteractTrigger,
            // finds the beacon already taken.
            if (!WorklightBeaconProjectile.IsLive(beacon))
                return;

            ulong throwerNetObjId = beacon.ThrowerNetObjId;
            uint pickedBeaconId = beacon.BeaconId;

            // F-FOREMAN-B-9: the refund goes to the player who spent the charge. Only the
            // thrower's client increments; a teammate reclaiming someone else's beacon just
            // clears it from the world, and the thrower gets the charge back when the pickup
            // notice reaches them. Without this, two owners could farm each other's beacons.
            bool localIsThrower = local != null && local.NetworkObjectId == throwerNetObjId;
            int max = 0;
            if (localIsThrower)
            {
                max = WorklightBeaconUpgrade.GetMaxCharges();
                EnsureRoundChargeAvailable(max);
                if (WorklightBeaconThrowRules.HarnessFull(_chargesRemaining, max))
                {
                    HUDManager.Instance?.DisplayTip("WORKLIGHTS", "Worklight harness is full.", isWarning: true);
                    return;
                }
            }

            // The removal decides the refund and comes first: on a host the pickup broadcast runs the
            // host's own pickup handler inside the send, and that second removal finds nothing. Both
            // happen before the send, so a failure there cannot leave the beacon standing here.
            bool removed = WorklightBeaconProjectile.DestroySynced(throwerNetObjId, pickedBeaconId);
            if (!removed)
                return;
            if (WorklightBeaconThrowRules.RefundsCharge(removed, localIsThrower, _chargesRemaining, max))
                _chargesRemaining++;
            BroadcastPickup(throwerNetObjId, pickedBeaconId);
        }

        private static void BroadcastPickup(ulong playerNetObjId, uint beaconId)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsClient) return;
            CustomMessagingManager messaging = network.CustomMessagingManager;
            if (messaging == null) return;

            FastBufferWriter writer = new FastBufferWriter(PICKUP_PAYLOAD_BYTES, Allocator.Temp);
            try
            {
                writer.WriteValueSafe(playerNetObjId);
                writer.WriteValueSafe(beaconId);
                if (network.IsServer)
                    messaging.SendNamedMessageToAll(MSG_PICKUP_SYNC, writer);
                else
                    messaging.SendNamedMessage(MSG_PICKUP_SYNC, NetworkManager.ServerClientId, writer);
            }
            catch (System.Exception ex)
            {
                Plugin.Log?.LogWarning($"[WorklightBeacon] pickup send failed: {ex.Message}");
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void RelayPickup(ulong excludeClientId, ulong playerNetObjId, uint beaconId)
        {
            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messaging = network?.CustomMessagingManager;
            if (network == null || messaging == null || !network.IsServer) return;

            foreach (ulong clientId in network.ConnectedClientsIds)
            {
                if (clientId == excludeClientId || clientId == network.LocalClientId)
                    continue;

                FastBufferWriter writer = new FastBufferWriter(PICKUP_PAYLOAD_BYTES, Allocator.Temp);
                try
                {
                    writer.WriteValueSafe(playerNetObjId);
                    writer.WriteValueSafe(beaconId);
                    messaging.SendNamedMessage(MSG_PICKUP_SYNC, clientId, writer);
                }
                catch (System.Exception ex)
                {
                    Plugin.Log?.LogWarning($"[WorklightBeacon] pickup relay to {clientId} failed: {ex.Message}");
                }
                finally
                {
                    writer.Dispose();
                }
            }
        }

#pragma warning disable Harmony003
        private static void OnReceivePickupEvent(ulong senderClientId, FastBufferReader reader)
        {
            try
            {
                ulong playerNetObjId;
                uint beaconId;
                reader.ReadValueSafe(out playerNetObjId);
                reader.ReadValueSafe(out beaconId);

                // The payload names a beacon, not a claimed identity, so there is nothing to
                // re-derive from the sender here; the host just fans the removal out so the
                // beacon disappears on every machine rather than only the picker's.
                NetworkManager network = NetworkManager.Singleton;
                if (network != null && network.IsServer && senderClientId != network.LocalClientId)
                    RelayPickup(senderClientId, playerNetObjId, beaconId);

                // F-FOREMAN-B-9: the charge belongs to whoever spent it. DestroySynced only reports
                // true when a live beacon was actually removed here, which is what keeps a
                // redundant relay (or the thrower's own loopback) from refunding twice.
                bool removed = WorklightBeaconProjectile.DestroySynced(playerNetObjId, beaconId);
                PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController;
                if (local == null || local.NetworkObjectId != playerNetObjId)
                    return;

                int max = WorklightBeaconUpgrade.GetMaxCharges();
                EnsureRoundChargeAvailable(max);
                if (WorklightBeaconThrowRules.RefundsCharge(removed, localIsThrower: true, _chargesRemaining, max))
                    _chargesRemaining++;
            }
            catch (System.Exception ex)
            {
                Plugin.Log?.LogWarning($"[WorklightBeacon] malformed pickup sync: {ex.Message}");
            }
        }

        private const int STICK_PAYLOAD_BYTES = sizeof(ulong) * 2 + sizeof(uint) + sizeof(float) * 6;

        private static void WriteStick(
            FastBufferWriter writer,
            ulong playerNetObjId,
            uint beaconId,
            Vector3 point,
            Vector3 normal,
            ulong parentNetObjId)
        {
            writer.WriteValueSafe(playerNetObjId);
            writer.WriteValueSafe(beaconId);
            writer.WriteValueSafe(point.x);
            writer.WriteValueSafe(point.y);
            writer.WriteValueSafe(point.z);
            writer.WriteValueSafe(normal.x);
            writer.WriteValueSafe(normal.y);
            writer.WriteValueSafe(normal.z);
            writer.WriteValueSafe(parentNetObjId);
        }

        /// <summary>
        /// F-FOREMAN-B-2: each client used to simulate the flight itself and stick on its own first
        /// collision, so the beacon ended up in a different place on every machine. The thrower's
        /// simulation is the authority; this fans out the pose it settled on and everyone snaps.
        /// Same host-relay topology as the throw: host broadcasts, a client sends to the host.
        /// </summary>
        internal static void BroadcastStick(ulong playerNetObjId, uint beaconId, Vector3 point, Vector3 normal, ulong parentNetObjId)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsClient) return;
            CustomMessagingManager messaging = network.CustomMessagingManager;
            if (messaging == null) return;

            FastBufferWriter writer = new FastBufferWriter(STICK_PAYLOAD_BYTES, Allocator.Temp);
            try
            {
                WriteStick(writer, playerNetObjId, beaconId, point, normal, parentNetObjId);
                if (network.IsServer)
                    messaging.SendNamedMessageToAll(MSG_STICK_SYNC, writer);
                else
                    messaging.SendNamedMessage(MSG_STICK_SYNC, NetworkManager.ServerClientId, writer);
            }
            catch (System.Exception ex)
            {
                Plugin.Log?.LogWarning($"[WorklightBeacon] stick send failed: {ex.Message}");
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void RelayStick(ulong excludeClientId, ulong playerNetObjId, uint beaconId, Vector3 point, Vector3 normal, ulong parentNetObjId)
        {
            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messaging = network?.CustomMessagingManager;
            if (network == null || messaging == null || !network.IsServer) return;

            foreach (ulong clientId in network.ConnectedClientsIds)
            {
                if (clientId == excludeClientId || clientId == network.LocalClientId)
                    continue;

                FastBufferWriter writer = new FastBufferWriter(STICK_PAYLOAD_BYTES, Allocator.Temp);
                try
                {
                    WriteStick(writer, playerNetObjId, beaconId, point, normal, parentNetObjId);
                    messaging.SendNamedMessage(MSG_STICK_SYNC, clientId, writer);
                }
                catch (System.Exception ex)
                {
                    Plugin.Log?.LogWarning($"[WorklightBeacon] stick relay to {clientId} failed: {ex.Message}");
                }
                finally
                {
                    writer.Dispose();
                }
            }
        }

        private static void OnReceiveStickEvent(ulong senderClientId, FastBufferReader reader)
        {
            try
            {
                ulong playerNetObjId;
                uint beaconId;
                float px, py, pz, nx, ny, nz;
                ulong parentNetObjId;
                reader.ReadValueSafe(out playerNetObjId);
                reader.ReadValueSafe(out beaconId);
                reader.ReadValueSafe(out px);
                reader.ReadValueSafe(out py);
                reader.ReadValueSafe(out pz);
                reader.ReadValueSafe(out nx);
                reader.ReadValueSafe(out ny);
                reader.ReadValueSafe(out nz);
                reader.ReadValueSafe(out parentNetObjId);

                NetworkManager network = NetworkManager.Singleton;
                if (network != null && network.IsServer && senderClientId != network.LocalClientId)
                {
                    // Only the thrower may move their own beacon: the claimed thrower has to be
                    // the player behind the connection this arrived on.
                    PlayerControllerB sender = ResolvePlayerByActualClientId(senderClientId);
                    if (sender == null || sender.NetworkObjectId != playerNetObjId)
                        return;

                    RelayStick(
                        senderClientId,
                        playerNetObjId,
                        beaconId,
                        new Vector3(px, py, pz),
                        new Vector3(nx, ny, nz),
                        parentNetObjId);
                }

                PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController;
                if (local != null && local.NetworkObjectId == playerNetObjId)
                    return;

                WorklightBeaconProjectile.ApplyStickFromNetwork(
                    playerNetObjId,
                    beaconId,
                    new Vector3(px, py, pz),
                    new Vector3(nx, ny, nz),
                    parentNetObjId);
            }
            catch (System.Exception ex)
            {
                Plugin.Log?.LogWarning($"[WorklightBeacon] malformed stick sync: {ex.Message}");
            }
        }
#pragma warning restore Harmony003

        private static void EnsureRoundChargeAvailable(int maxCharges)
        {
            if (maxCharges <= 0)
                return;

            if (!_roundChargeGranted)
            {
                _chargesRemaining = maxCharges;
                _roundChargeGranted = true;
                _grantedMaxCharges = maxCharges;
                return;
            }

            // F-FOREMAN-B-11: buying a level mid-round raises GetMaxCharges(), so hand over the
            // difference; the prompt used to sit at 3/5 until the player reclaimed a beacon.
            if (maxCharges > _grantedMaxCharges)
            {
                _chargesRemaining = Mathf.Min(maxCharges, _chargesRemaining + (maxCharges - _grantedMaxCharges));
                _grantedMaxCharges = maxCharges;
            }
        }

        private static void PlayThrowAnimation(PlayerControllerB player)
        {
            // Stow first: nulling currentlyHeldObjectServer is what releases a weapon's
            // third-person BodyWorld session before this throw claims the body.
            StowHeldItemForThrow(player);

            if (TryPlayInteractionThrow(player, out string interactionReason))
                return;

            // A direct animator owner (for example Escape Artist) must remain untouched. The
            // gameplay throw can still happen, but firing a vanilla trigger/state into that
            // owner's custom controller would recreate the same overlapping-owner corruption.
            if (string.Equals(
                    interactionReason,
                    "player_animator_owned_externally",
                    StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // Keep the existing readable world-body animation as a fallback until the
            // independently packaged retargeted interaction is present and valid.
            PlayVanillaThrow(player);
        }

        // The vanilla world-body throw: the local thrower's fallback and the observers' fallback.
        internal static void PlayVanillaThrow(PlayerControllerB player)
        {
            if (player == null || player.playerBodyAnimator == null)
                return;

            try
            {
                player.doingUpperBodyEmote = Mathf.Max(player.doingUpperBodyEmote, UPPER_BODY_SECONDS);
                player.playerBodyAnimator.SetTrigger(THROW_ANIMATION);
                TryPlayThrowState(player.playerBodyAnimator);
            }
            catch (System.Exception ex)
            {
                Plugin.Log?.LogWarning($"[WorklightBeacon] throw animation failed: {ex.Message}");
            }
        }

        // Shared by the local throw and the remote presentation, so observers see the same
        // put-away/re-equip the thrower does.
        internal static void StowHeldItemForThrow(PlayerControllerB player)
        {
            if (player == null)
                return;

            HeldItemStowHandle stow = HeldItemStowService.Begin(
                player,
                STOW_REASON,
                STOW_TIMEOUT_SECONDS,
                force: true);
            if (!stow.IsActive)
                return;

            try
            {
                player.StartCoroutine(ReleaseThrowStow(stow));
            }
            catch (System.Exception ex)
            {
                stow.Dispose();
                Plugin.Log?.LogWarning($"[WorklightBeacon] throw stow release could not start: {ex.Message}");
            }
        }

        // Harmony003 reads the handle parameter as a patch argument; it is a plain coroutine
        // argument and Dispose only releases the refcount.
#pragma warning disable Harmony003
        private static IEnumerator ReleaseThrowStow(HeldItemStowHandle stow)
        {
            yield return new WaitForSeconds(UPPER_BODY_SECONDS);
            stow.Dispose();
        }
#pragma warning restore Harmony003

        // Local thrower only: observers go through WorklightObserverThrow.
        // Uses PlayableOverlay (non-swapping PlayableGraph layered over the live vanilla Animator)
        // with both the third-person upper-body throw clip and the first-person arms throw clip,
        // eliminating controller swaps, RigBuilder rebuilds, camera stabilization conflicts with
        // DebugThirdPerson, and 1-frame start/end flicker while moving.
        private static bool EnsureLocalOverlayRegistered()
        {
            if (_localOverlayRegistered)
                return true;

            try
            {
                string pluginDirectory = Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? string.Empty;
                if (_localThrowBundle == null)
                {
                    string fpPath = Path.Combine(pluginDirectory, LocalBundleFileName);
                    if (File.Exists(fpPath))
                        _localThrowBundle = AssetBundle.LoadFromFile(fpPath);
                }

                if (_localThirdPersonBundle == null)
                {
                    _localThirdPersonBundle = LoadSharedThirdPersonBundle();
                }

                AnimationClip fpClip = ResolveBundleClip(_localThrowBundle, FirstPersonClipName);
                AnimationClip tpClip = ResolveBundleClip(_localThirdPersonBundle, ThirdPersonClipName)
                    ?? ResolveBundleClip(_localThrowBundle, "ThrowOneHandedItem");
                GameObject propPrefab = _localThrowBundle != null
                    ? _localThrowBundle.LoadAsset<GameObject>(PropPrefabName)
                    : null;

                if (fpClip == null && tpClip == null)
                {
                    if (!_localOverlayWarned)
                    {
                        _localOverlayWarned = true;
                        Plugin.Log?.LogWarning("[WorklightBeacon] overlay throw clips not found in bundles; using vanilla throw fallback.");
                    }
                    return false;
                }

                AnimationClip primaryClip = tpClip != null ? tpClip : fpClip;
                AnimationClip armsClip = tpClip != null ? fpClip : null;
                InteractionBodyMask mask = tpClip != null && fpClip != null
                    ? InteractionBodyMask.UpperBodyAndFirstPersonArms
                    : (tpClip != null ? InteractionBodyMask.UpperBody : InteractionBodyMask.FirstPersonArms);

                RuntimeInteractionPackDefinition pack = new RuntimeInteractionPackBuilder(PackId, Plugin.Version)
                    .AddOverlayClip(InteractionId, primaryClip, o =>
                    {
                        o.FirstPersonArmsClip = armsClip;
                        o.Mask = mask;
                        o.Loop = false;
                        o.DurationSeconds = LocalOverlayDurationSeconds;
                        o.FadeInSeconds = LocalOverlayFadeInSeconds;
                        o.FadeOutSeconds = LocalOverlayFadeOutSeconds;
                        o.StopOnVanillaSpecialAnimation = true;
                        o.Priority = InteractionAnimationPriority.AbilityAction;
                        o.ConflictPolicy = InteractionAnimationConflictPolicy.PreemptByPriority;
                        if (propPrefab != null)
                        {
                            o.PropPrefab = propPrefab;
                            o.PropAttachBonePath = "hand.R";
                            o.PropLocalPosition = new Vector3(0.015f, 0.045f, 0.015f);
                            o.PropLocalEuler = new Vector3(83.8561f, 94.8368f, 80.7272f);
                            o.PropLocalScale = new Vector3(0.881038f, 0.881038f, 0.881038f);
                            o.PropLocalBodyCopy = false;
                            o.PropReleaseSeconds = WorklightBeaconThrowRules.ReleaseDelaySeconds;
                        }
                    })
                    .Build();

                if (!LCInteractionAnimationAPI.TryRegisterRuntimePack(pack, out string regReason)
                    && !string.Equals(regReason, "pack_already_registered", StringComparison.OrdinalIgnoreCase))
                {
                    if (!_localOverlayWarned)
                    {
                        _localOverlayWarned = true;
                        Plugin.Log?.LogWarning("[WorklightBeacon] overlay throw pack registration failed: " + regReason);
                    }
                    return false;
                }

                _localOverlayRegistered = true;
                _localOverlayWarned = false;
                Plugin.Log?.LogInfo("[WorklightBeacon] registered PlayableOverlay throw pack (fp="
                    + (fpClip != null) + ", tp=" + (tpClip != null) + ", prop=" + (propPrefab != null) + ").");
                return true;
            }
            catch (Exception ex)
            {
                if (!_localOverlayWarned)
                {
                    _localOverlayWarned = true;
                    Plugin.Log?.LogWarning("[WorklightBeacon] overlay throw pack setup failed: " + ex.Message);
                }
                return false;
            }
        }

        internal static AssetBundle LoadSharedThirdPersonBundle()
        {
            if (_localThirdPersonBundle != null)
                return _localThirdPersonBundle;

            string pluginDirectory = Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? string.Empty;
            string tpPath = Path.Combine(pluginDirectory, ThirdPersonBundleFileName);
            if (File.Exists(tpPath))
                _localThirdPersonBundle = AssetBundle.LoadFromFile(tpPath);
            return _localThirdPersonBundle;
        }

        internal static AnimationClip ResolveBundleClip(AssetBundle bundle, string clipName)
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

        private static bool TryPlayInteractionThrow(PlayerControllerB player, out string reason)
        {
            reason = string.Empty;
            if (player == null)
            {
                reason = "player_missing";
                return false;
            }

            if (!EnsureLocalOverlayRegistered())
            {
                reason = "interaction_pack_unavailable";
                return false;
            }

            var request = new InteractionAnimationRequest
            {
                Player = player,
                PackId = PackId,
                InteractionId = InteractionId,
                Priority = InteractionAnimationPriority.AbilityAction,
                ConflictPolicy = InteractionAnimationConflictPolicy.PreemptByPriority,
            };

            if (LCInteractionAnimationAPI.TryStartInteraction(request, out _throwHandle, out reason))
                return true;

            Plugin.Log?.LogWarning("[WorklightBeacon] overlay throw animation failed: " + reason);
            return false;
        }

        private static void TryPlayThrowState(Animator animator)
        {
            if (animator == null || animator.layerCount <= UPPER_BODY_EMOTES_LAYER)
                return;

            if (animator.HasState(UPPER_BODY_EMOTES_LAYER, ThrowAnimationFullPathHash))
            {
                animator.Play(ThrowAnimationFullPathHash, UPPER_BODY_EMOTES_LAYER, 0f);
                return;
            }

            if (animator.HasState(UPPER_BODY_EMOTES_LAYER, ThrowAnimationHash))
                animator.Play(ThrowAnimationHash, UPPER_BODY_EMOTES_LAYER, 0f);
        }
    }
}
