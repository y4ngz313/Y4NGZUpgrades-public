using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Y4NGZUpgrades.TokenCoins
{
    /// <summary>
    /// The coin collect exchange. The picker asks the host for one coin by its network id; the host
    /// judges the press on its own copy of the world, claims and despawns the coin, and answers the
    /// picker alone with the tokens the coin pays and a fresh grant id. The picker pays itself through
    /// its token ledger, and only for the request it still has pending under the save it sent from,
    /// so a replayed, late or cross-save answer pays nothing. Everyone else hears the pickup at the
    /// picker. A collect still in flight is lost when the host leaves; nothing is paid on join.
    /// </summary>
    internal static class TokenCoinNet
    {
        private const string CollectMessage = "Y4NGZ_TokenCoin_Collect_v1";
        private const string CollectedMessage = "Y4NGZ_TokenCoin_Collected_v1";
        private const string SoundMessage = "Y4NGZ_TokenCoin_Sound_v1";

        private static readonly TokenCoinRequestGate Gate = new TokenCoinRequestGate();
        private static readonly List<ulong> SoundTargets = new List<ulong>(4);

        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            CustomMessagingManager messaging = network.CustomMessagingManager;
            messaging.RegisterNamedMessageHandler(CollectMessage, OnCollectMessage);
            messaging.RegisterNamedMessageHandler(CollectedMessage, OnCollectedMessage);
            messaging.RegisterNamedMessageHandler(SoundMessage, OnSoundMessage);
        }

        internal static void OnDisconnected() => Gate.Clear();

        /// <summary>The save changed or the crew was fired: an answer still on its way pays nothing.</summary>
        internal static void ForgetPending() => Gate.Clear();

        /// <summary>The local player pressed E on a collectable coin: asks the host, one request at a time.</summary>
        internal static void RequestCollect(TokenCoin coin)
        {
            NetworkManager network = NetworkManager.Singleton;
            GrabbableObject grabbable = coin.Grabbable;
            if (network == null || !network.IsListening || grabbable == null || !grabbable.IsSpawned)
                return;

            if (!SaveKey.TryGetCurrent(out string saveKey))
            {
                if (LogGate.Once("Y4NGZUpgrades.TokenCoins.no-save", LogScope.Round))
                {
                    Plugin.Log?.LogInfo(
                        "[Y4NGZUpgrades.TokenCoins] Coin press ignored; this save's identity is not known yet; " +
                        "coins collect once the host's save identity arrives.");
                }
                return;
            }

            ulong coinId = grabbable.NetworkObjectId;
            if (Gate.TryBegin(coinId, saveKey, Time.unscaledTime, out uint request) != TokenCoinBegin.Started)
                return;

            if (network.IsServer)
            {
                HostCollect(network, network.LocalClientId, coinId, request);
                return;
            }

            CustomMessagingManager messaging = network.CustomMessagingManager;
            if (messaging == null)
            {
                Gate.Clear();
                return;
            }

            using (var writer = new FastBufferWriter(sizeof(ulong) + sizeof(uint), Allocator.Temp))
            {
                writer.WriteValueSafe(coinId);
                writer.WriteValueSafe(request);
                messaging.SendNamedMessage(CollectMessage, NetworkManager.ServerClientId, writer, NetworkDelivery.Reliable);
            }
        }

        private static void OnCollectMessage(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer)
                return;

            try
            {
                reader.ReadValueSafe(out ulong coinId);
                reader.ReadValueSafe(out uint request);
                HostCollect(network, senderClientId, coinId, request);
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.TokenCoins.collect-read", LogScope.Round))
                {
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades.TokenCoins] Unreadable coin collect from client {senderClientId}: {e.Message}; " +
                        "nothing collected; check that every player runs the same Y4NGZUpgrades.");
                }
            }
        }

        /// <summary>Host: judges one collect on the host's own objects, claims and despawns an
        /// accepted coin, and answers the picker with its request number.</summary>
        private static void HostCollect(NetworkManager network, ulong senderClientId, ulong coinId, uint request)
        {
            NetworkObject networkObject = null;
            TokenCoin coin = null;
            GrabbableObject grabbable = null;
            if (network.SpawnManager != null
                && network.SpawnManager.SpawnedObjects.TryGetValue(coinId, out networkObject)
                && networkObject != null)
            {
                coin = networkObject.GetComponent<TokenCoin>();
                grabbable = coin != null ? coin.Grabbable : null;
            }

            PlayerControllerB picker = FindControlledPlayer(senderClientId);
            var facts = new TokenCoinFacts
            {
                CoinFound = grabbable != null
                    && networkObject.IsSpawned
                    && TokenCoinRules.TryGet(coin.DenominationId, out _),
                SenderFound = picker != null,
                SenderAlive = picker != null && !picker.isPlayerDead,
                SenderControlled = picker != null && picker.isPlayerControlled,
            };
            if (facts.CoinFound)
            {
                facts.Held = grabbable.isHeld || grabbable.isPocketed || grabbable.isHeldByEnemy;
                facts.Claimed = coin.Claimed;
            }
            if (facts.CoinFound && picker != null)
            {
                Transform eye = picker.gameplayCamera != null ? picker.gameplayCamera.transform : picker.transform;
                facts.Distance = Vector3.Distance(eye.position, grabbable.transform.position);
                facts.GrabDistance = picker.grabDistance;
            }

            TokenCoinVerdict verdict = TokenCoinRules.Judge(facts);
            TokenCoinAnswer answer = TokenCoinRules.HostAnswer(
                verdict,
                facts.CoinFound ? coin.DenominationId : null,
                verdict == TokenCoinVerdict.Accepted ? Guid.NewGuid() : Guid.Empty);
            if (answer.Verdict == TokenCoinVerdict.Accepted)
            {
                // Claimed before the despawn, so a second request this frame is refused.
                coin.Claimed = true;
                BroadcastPickupSound(network, senderClientId, picker, coin.DenominationId);
                networkObject.Despawn(true);
                Plugin.Log?.LogInfo(
                    $"[Y4NGZUpgrades.TokenCoins] Host gave coin {coinId} ({answer.Tokens} tokens) to client {senderClientId}; " +
                    "coin despawned.");
            }
            else
            {
                Plugin.Log?.LogInfo(
                    $"[Y4NGZUpgrades.TokenCoins] Host refused coin {coinId} for client {senderClientId}: {answer.Verdict}" +
                    (answer.Verdict == TokenCoinVerdict.OutOfReach ? $" ({facts.Distance:0.0} m)" : string.Empty) +
                    "; nothing paid.");
            }

            SendAnswer(network, senderClientId, coinId, request, answer);
        }

        private static void SendAnswer(NetworkManager network, ulong pickerClientId, ulong coinId, uint request, TokenCoinAnswer answer)
        {
            if (pickerClientId == network.LocalClientId)
            {
                ApplyAnswer(fromServer: true, coinId, request, answer);
                return;
            }

            CustomMessagingManager messaging = network.CustomMessagingManager;
            if (messaging == null)
                return;

            var writer = new FastBufferWriter(
                sizeof(ulong) + sizeof(uint) + sizeof(byte) + sizeof(int) + FastBufferWriter.GetWriteSize(answer.GrantId),
                Allocator.Temp);
            using (writer)
            {
                writer.WriteValueSafe(coinId);
                writer.WriteValueSafe(request);
                writer.WriteValueSafe((byte)answer.Verdict);
                writer.WriteValueSafe(answer.Tokens);
                writer.WriteValueSafe(answer.GrantId);
                messaging.SendNamedMessage(CollectedMessage, pickerClientId, writer, NetworkDelivery.Reliable);
            }
        }

        private static void OnCollectedMessage(ulong senderClientId, FastBufferReader reader)
        {
            try
            {
                reader.ReadValueSafe(out ulong coinId);
                reader.ReadValueSafe(out uint request);
                reader.ReadValueSafe(out byte verdict);
                reader.ReadValueSafe(out int tokens);
                reader.ReadValueSafe(out string grantId);
                ApplyAnswer(
                    senderClientId == NetworkManager.ServerClientId,
                    coinId,
                    request,
                    new TokenCoinAnswer((TokenCoinVerdict)verdict, tokens, grantId));
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.TokenCoins.answer-read", LogScope.Round))
                {
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades.TokenCoins] Unreadable coin answer: {e.Message}; nothing paid; " +
                        "check that every player runs the same Y4NGZUpgrades.");
                }
            }
        }

        /// <summary>
        /// The picker's side of an answer. Only the server's answer to the request still pending,
        /// by coin and request number, under the save it was sent from, pays; a refusal clears the
        /// request with no feedback, so the next press works. Feedback plays only when the ledger
        /// took the grant now.
        /// </summary>
        private static void ApplyAnswer(bool fromServer, ulong coinId, uint request, TokenCoinAnswer answer)
        {
            SaveKey.TryGetCurrent(out string saveKey);
            TokenCoinAnswerMatch match = fromServer ? Gate.Complete(coinId, request, saveKey) : TokenCoinAnswerMatch.NotPending;
            if (!TokenCoinRules.Pays(fromServer, match, answer))
            {
                if (answer.Verdict == TokenCoinVerdict.Accepted)
                {
                    Plugin.Log?.LogInfo(
                        $"[Y4NGZUpgrades.TokenCoins] Coin {coinId} answer to request {request} not paid ({match}); " +
                        "the request was not pending (answered, expired or cleared) or the save changed since it was sent.");
                }
                return;
            }

            if (!ProgressionManager.TryApplyExternalTokenGrant(answer.GrantId, answer.Tokens, out bool alreadyApplied))
            {
                Plugin.Log?.LogWarning(
                    $"[Y4NGZUpgrades.TokenCoins] {answer.Tokens} tokens from coin {coinId} were not applied; no save is open; " +
                    "check that the host's save identity arrived.");
                return;
            }

            if (alreadyApplied)
                return;

            int balance = ProgressionManager.AvailableUpgradeCurrency;
            TokenCoinDropOff.Show(answer.Tokens);
            Plugin.Log?.LogInfo($"[Y4NGZUpgrades.TokenCoins] Collected coin {coinId}: +{answer.Tokens} tokens, {balance} available.");
        }

        private static void BroadcastPickupSound(NetworkManager network, ulong pickerClientId, PlayerControllerB picker, string denominationId)
        {
            if (pickerClientId != network.LocalClientId)
                TokenCoinSound.PlayAt(picker, denominationId);

            CustomMessagingManager messaging = network.CustomMessagingManager;
            if (messaging == null)
                return;

            SoundTargets.Clear();
            IReadOnlyList<ulong> clients = network.ConnectedClientsIds;
            for (int i = 0; i < clients.Count; i++)
            {
                ulong clientId = clients[i];
                if (clientId != network.LocalClientId && clientId != pickerClientId)
                    SoundTargets.Add(clientId);
            }
            if (SoundTargets.Count == 0)
                return;

            using (var writer = new FastBufferWriter(sizeof(ulong), Allocator.Temp))
            {
                writer.WriteValueSafe(picker.playerClientId);
                messaging.SendNamedMessage(SoundMessage, SoundTargets, writer, NetworkDelivery.Reliable);
            }
        }

        private static void OnSoundMessage(ulong senderClientId, FastBufferReader reader)
        {
            if (senderClientId != NetworkManager.ServerClientId)
                return;

            try
            {
                reader.ReadValueSafe(out ulong pickerSlot);
                PlayerControllerB[] players = StartOfRound.Instance != null ? StartOfRound.Instance.allPlayerScripts : null;
                PlayerControllerB picker = players != null && pickerSlot < (ulong)players.Length ? players[pickerSlot] : null;
                if (picker != null)
                {
                    // The message names only the picker; the coin's metal, for its pitch, is the coin at the picker's aim.
                    TokenCoin coin = TokenCoin.FindAimedAt(picker);
                    TokenCoinSound.PlayAt(picker, coin != null ? coin.DenominationId : null);
                }
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.TokenCoins.sound-read", LogScope.Round))
                    Plugin.Log?.LogWarning($"[Y4NGZUpgrades.TokenCoins] Unreadable coin sound message: {e.Message}; no sound; no other effect.");
            }
        }

        /// <summary>
        /// Netcode's sender id is the player's <c>actualClientId</c>; <c>playerClientId</c> is the
        /// slot index and drifts from it after a rejoin. Only a controlled slot counts, so a stale
        /// slot with the same id is never the sender.
        /// </summary>
        private static PlayerControllerB FindControlledPlayer(ulong clientId)
        {
            PlayerControllerB[] players = StartOfRound.Instance != null ? StartOfRound.Instance.allPlayerScripts : null;
            if (players == null)
                return null;

            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (player != null && player.isPlayerControlled && player.actualClientId == clientId)
                    return player;
            }
            return null;
        }
    }
}
