using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    [HarmonyPatch]
    internal static class ForemanSupportPatch
    {
        // F-FOREMAN-A-6: the name is bumped alongside the payload shrink (the dead Rally Call
        // tier/expiry fields are gone). An old build cannot mis-parse the shorter record
        // because it never registers a handler for this name.
        private const string MSG_SUPPORT_STATE = "ForemanSupport_State2";
        private const float STATE_BROADCAST_INTERVAL = 0.75f;
        private const float STATE_EXPIRY_SECONDS = 2.5f;
        private const float SUPPLIED_SCAN_INTERVAL = 0.25f;

        private sealed class SupportState
        {
            internal int BuddyTier;
            internal float ExpiresAt;
            internal Vector3 Position;
        }

        // Review pass: the aura is registered with the single owner of movementSpeed rather than
        // written into the field here (see ApplySpeedBuff). The id only has to be stable.
        private const string SPEED_MULTIPLIER_SOURCE = "y4ngz.foreman.buddy-aura";

        private static readonly Dictionary<int, SupportState> SupportStates = new Dictionary<int, SupportState>();

        // F-FOREMAN-A-11: leftover sub-1HP mitigation, per player id, carried into the next hit.
        private static readonly Dictionary<int, float> MitigationCarry = new Dictionary<int, float>();

        private static float _nextStateBroadcastTime;
        private static float _nextSuppliedScanTime;
        private static bool _isReceivingBuddyAura;

        public static bool IsBuddyAuraActiveForLocal => IsRoundLive() && _isReceivingBuddyAura && HasLivingLocalPlayer();
        public static bool IsBuddyAuraSuppliedByLocal => IsRoundLive() && SuppliedTeammateCount > 0 && HasLivingLocalPlayer();
        internal static int SuppliedTeammateCount { get; private set; }

        internal static void OnDisconnected()
        {
            SupportStates.Clear();
            UnwindAppliedSpeedBonuses();
            MitigationCarry.Clear();
            ResetBuddyAuraStatus();
        }

        // Per-round reset, dispatched by RoundLifecycle.RoundStarted. It used to postfix
        // StartOfRound.StartGame, which never runs on a client (#214).
        internal static void OnRoundStarted()
        {
            SupportStates.Clear();
            UnwindAppliedSpeedBonuses();
            MitigationCarry.Clear();
            _nextStateBroadcastTime = 0f;
            ResetBuddyAuraStatus();
        }

        internal static void OnEndOfGame()
        {
            SupportStates.Clear();
            UnwindAppliedSpeedBonuses();
            MitigationCarry.Clear();
            ResetBuddyAuraStatus();
        }

        /// <summary>
        /// F-FOREMAN-A-1: the aura must not survive the lifecycle boundary the crew crosses while
        /// standing together in the ship, or it compounds into the next landing. Deregistering the
        /// multiplier is the whole unwind now that <see cref="MergedUpgradePatches"/> owns the
        /// field (see <see cref="ApplySpeedBuff"/>); it recomputes from its own snapshot base on
        /// the next LateUpdate, so nothing stays baked into movementSpeed.
        /// </summary>
        private static void UnwindAppliedSpeedBonuses()
        {
            MergedUpgradePatches.ClearSpeedMultiplier(SPEED_MULTIPLIER_SOURCE);
        }

        private static void ResetBuddyAuraStatus()
        {
            _isReceivingBuddyAura = false;
            SuppliedTeammateCount = 0;
            _nextSuppliedScanTime = 0f;
        }

        internal static void TickLocalPlayer(PlayerControllerB player)
        {
            if (!LocalPlayerCheck.IsLocal(player))
                return;

            BroadcastLocalStateIfNeeded(player, force: false);
            UpdateSuppliedTeammateCount(player);
        }


        [HarmonyPatch(typeof(PlayerControllerB), "LateUpdate")]
        [HarmonyPostfix]
        private static void PostPlayerLateUpdate(PlayerControllerB __instance)
        {
            if (!LocalPlayerCheck.IsLocal(__instance))
                return;

            ApplySpeedBuff(__instance);
        }

        [HarmonyPatch(typeof(PlayerControllerB), "DamagePlayer")]
        [HarmonyPrefix]
        private static void DamagePlayerPrefix(PlayerControllerB __instance, ref int damageNumber)
        {
            if (!LocalPlayerCheck.IsLocal(__instance) || damageNumber <= 0)
                return;

            // The reductions deliberately do NOT stack - the largest of Buddy aura, both Ping
            // reductions and Lone Wolf rank 2 applies (F-FOREMAN-A-15).
            // This prefix runs before NineLivesPatch's Priority.Last prefix, so the shield absorbs the reduced hit.
            float reduction = SurvivalAbilityRules.LargestDamageReduction(
                GetSupportDamageReduction(__instance),
                ForemanPingPatch.GetMarkedTeammateDamageReduction(__instance),
                ForemanPingPatch.GetRecentMarkedEnemyDamageReduction(),
                SurvivalAbilityRules.IsolatedDamageReduction(LoneWolfUpgrade.ActiveLevel, LoneWolfUpgrade.LoneWolfActive));

            if (reduction <= 0f)
                return;

            // F-FOREMAN-A-11: RoundToInt erased the whole tier-1 3% cut (20 -> 19.4 -> 19 was the
            // only vanilla hit size that moved at all). Mitigate in fractions of a point and carry
            // the remainder to the next hit, so a small percentage pays out exactly over time.
            int playerId = (int)__instance.playerClientId;
            MitigationCarry.TryGetValue(playerId, out float carry);
            damageNumber = SurvivalAbilityRules.ApplyDamageReduction(damageNumber, reduction, ref carry);
            MitigationCarry[playerId] = carry;
        }

        private static void BroadcastLocalStateIfNeeded(PlayerControllerB player, bool force)
        {
            if (player == null)
                return;

            UpdateLocalSupportState(player);
            if (!force && Time.time < _nextStateBroadcastTime)
                return;

            int buddyTier = GetLocalBuddyTier(player);
            if (buddyTier <= 0)
                return;

            _nextStateBroadcastTime = Time.time + STATE_BROADCAST_INTERVAL;
            BroadcastSupportState((int)player.playerClientId, buddyTier, player.transform.position);
        }

        private static void UpdateLocalSupportState(PlayerControllerB player)
        {
            if (player == null)
                return;

            int playerId = (int)player.playerClientId;
            SupportState state = GetState(playerId);
            state.BuddyTier = GetLocalBuddyTier(player);
            state.ExpiresAt = Time.time + STATE_EXPIRY_SECONDS;
            state.Position = player.transform.position;
        }

        private static int GetLocalBuddyTier(PlayerControllerB player)
        {
            return CanSupplyBuddyAura(player) ? BuddySystemUpgrade.GetTier() : 0;
        }

        private static bool CanSupplyBuddyAura(PlayerControllerB player)
        {
            return player != null && player.isPlayerControlled && !player.isPlayerDead;
        }

        private static void UpdateSuppliedTeammateCount(PlayerControllerB localPlayer)
        {
            int tier = GetLocalBuddyTier(localPlayer);
            if (!IsRoundLive() || tier <= 0)
            {
                SuppliedTeammateCount = 0;
                _nextSuppliedScanTime = 0f;
                return;
            }

            if (Time.time < _nextSuppliedScanTime)
                return;

            _nextSuppliedScanTime = Time.time + SUPPLIED_SCAN_INTERVAL;
            int count = 0;
            StartOfRound round = StartOfRound.Instance;
            PlayerControllerB[] players = round != null ? round.allPlayerScripts : null;
            if (players != null)
            {
                float range = BuddySystemUpgrade.GetRange(tier);
                Vector3 position = localPlayer.transform.position;
                for (int i = 0; i < players.Length; i++)
                {
                    PlayerControllerB teammate = players[i];
                    if (teammate == localPlayer || !CanSupplyBuddyAura(teammate))
                        continue;

                    if (Vector3.Distance(position, teammate.transform.position) <= range)
                        count++;
                }
            }

            SuppliedTeammateCount = count;
        }

        private static float GetSupportSpeedBonus(PlayerControllerB localPlayer)
        {
            if (!IsRoundLive())
                return 0f;

            float bestBuddy = 0f;
            int localId = (int)localPlayer.playerClientId;

            foreach (KeyValuePair<int, SupportState> pair in SupportStates)
            {
                SupportState state = pair.Value;
                if (!IsStateFresh(state))
                    continue;

                if (pair.Key == localId || state.BuddyTier <= 0 || !CanUseProviderStateForBuddy(pair.Key))
                    continue;

                Vector3 providerPosition = ResolveProviderPosition(pair.Key, state);
                if (Vector3.Distance(localPlayer.transform.position, providerPosition) <= BuddySystemUpgrade.GetRange(state.BuddyTier))
                    bestBuddy = Mathf.Max(bestBuddy, BuddySystemUpgrade.GetBuff(state.BuddyTier));
            }

            return bestBuddy;
        }

        private static float GetSupportDamageReduction(PlayerControllerB localPlayer)
        {
            return Mathf.Clamp01(GetSupportSpeedBonus(localPlayer));
        }

        /// <summary>Registers the aura with the sole owner of movementSpeed.</summary>
        private static void ApplySpeedBuff(PlayerControllerB player)
        {
            float bonus = CanSupplyBuddyAura(player) ? GetSupportSpeedBonus(player) : 0f;
            _isReceivingBuddyAura = bonus > 0f;

            // SetSpeedMultiplier drops the source when the value is <= 1, so a lapsed aura needs no
            // separate clear here.
            MergedUpgradePatches.SetSpeedMultiplier(SPEED_MULTIPLIER_SOURCE, 1f + bonus);
        }

        private static SupportState GetState(int playerId)
        {
            if (!SupportStates.TryGetValue(playerId, out SupportState state))
            {
                state = new SupportState();
                SupportStates[playerId] = state;
            }

            return state;
        }

        private static bool IsStateFresh(SupportState state)
        {
            return state != null && Time.time < state.ExpiresAt;
        }

        private static bool CanUseProviderStateForBuddy(int playerId)
        {
            PlayerControllerB player;
            if (!TryResolveProviderPlayer(playerId, out player))
                return true;

            return player.isPlayerControlled && !player.isPlayerDead;
        }

        private static Vector3 ResolveProviderPosition(int playerId, SupportState state)
        {
            PlayerControllerB player;
            if (TryResolveProviderPlayer(playerId, out player))
                return player.transform.position;

            return state.Position;
        }

        private static bool TryResolveProviderPlayer(int playerId, out PlayerControllerB player)
        {
            player = null;
            if (StartOfRound.Instance == null
                || StartOfRound.Instance.allPlayerScripts == null
                || playerId < 0
                || playerId >= StartOfRound.Instance.allPlayerScripts.Length)
            {
                return false;
            }

            player = StartOfRound.Instance.allPlayerScripts[playerId];
            return player != null;
        }

        private static bool IsRoundLive()
        {
            StartOfRound round = StartOfRound.Instance;
            return round != null && !round.inShipPhase;
        }

        private static bool HasLivingLocalPlayer()
        {
            GameNetworkManager network = GameNetworkManager.Instance;
            return network != null && CanSupplyBuddyAura(network.localPlayerController);
        }

        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            network.CustomMessagingManager.RegisterNamedMessageHandler(MSG_SUPPORT_STATE, OnReceiveSupportState);
        }

#pragma warning disable Harmony003
        private const int SUPPORT_STATE_BYTES = sizeof(int) * 2 + sizeof(float) * 3;

        private static void WriteSupportState(FastBufferWriter writer, int playerId, int buddyTier, Vector3 position)
        {
            writer.WriteValueSafe(playerId);
            writer.WriteValueSafe(buddyTier);
            writer.WriteValueSafe(position.x);
            writer.WriteValueSafe(position.y);
            writer.WriteValueSafe(position.z);
        }

        /// <summary>
        /// Netcode has no client-to-all primitive: SendNamedMessageToAll reads ConnectedClientsIds,
        /// whose getter throws off-host. The host broadcasts; a client sends to the host, which
        /// relays. This runs every 0.75s from a PlayerControllerB.Update postfix, so an escaping
        /// exception would break the whole patch chain - hence the catch.
        /// </summary>
        private static void BroadcastSupportState(int playerId, int buddyTier, Vector3 position)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsClient) return;
            CustomMessagingManager messaging = network.CustomMessagingManager;
            if (messaging == null) return;

            FastBufferWriter writer = new FastBufferWriter(SUPPORT_STATE_BYTES, Allocator.Temp);
            try
            {
                WriteSupportState(writer, playerId, buddyTier, position);
                if (network.IsServer)
                    messaging.SendNamedMessageToAll(MSG_SUPPORT_STATE, writer);
                else
                    messaging.SendNamedMessage(MSG_SUPPORT_STATE, NetworkManager.ServerClientId, writer);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"ForemanSupportPatch: support state send failed: {ex.Message}");
            }
            finally
            {
                writer.Dispose();
            }
        }

        /// <summary>Host-only re-broadcast of one client's state to every other client.</summary>
        private static void RelaySupportState(ulong excludeClientId, int playerId, int buddyTier, Vector3 position)
        {
            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messaging = network?.CustomMessagingManager;
            if (network == null || messaging == null || !network.IsServer) return;

            foreach (ulong clientId in network.ConnectedClientsIds)
            {
                if (clientId == excludeClientId || clientId == network.LocalClientId)
                    continue;

                FastBufferWriter writer = new FastBufferWriter(SUPPORT_STATE_BYTES, Allocator.Temp);
                try
                {
                    WriteSupportState(writer, playerId, buddyTier, position);
                    messaging.SendNamedMessage(MSG_SUPPORT_STATE, clientId, writer);
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogWarning($"ForemanSupportPatch: support state relay to {clientId} failed: {ex.Message}");
                }
                finally
                {
                    writer.Dispose();
                }
            }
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

        private static void OnReceiveSupportState(ulong senderClientId, FastBufferReader reader)
        {
            try
            {
                int playerId;
                int buddyTier;
                float x, y, z;
                reader.ReadValueSafe(out playerId);
                reader.ReadValueSafe(out buddyTier);
                reader.ReadValueSafe(out x);
                reader.ReadValueSafe(out y);
                reader.ReadValueSafe(out z);

                NetworkManager network = NetworkManager.Singleton;
                bool relaying = network != null && network.IsServer && senderClientId != network.LocalClientId;
                if (relaying)
                {
                    // The payload's player id is attacker-controlled, so the host ignores it and
                    // uses the connection the message actually arrived on. A client can therefore
                    // only ever publish an aura for itself.
                    PlayerControllerB sender = ResolvePlayerByActualClientId(senderClientId);
                    if (sender == null)
                        return;

                    playerId = (int)sender.playerClientId;
                }

                SupportState state = GetState(playerId);
                state.BuddyTier = buddyTier;
                state.ExpiresAt = Time.time + STATE_EXPIRY_SECONDS;
                state.Position = new Vector3(x, y, z);

                if (relaying)
                    RelaySupportState(senderClientId, playerId, buddyTier, new Vector3(x, y, z));
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"ForemanSupportPatch: malformed support sync: {ex.Message}");
            }
        }
#pragma warning restore Harmony003
    }
}
