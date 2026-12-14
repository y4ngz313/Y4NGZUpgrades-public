using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using Unity.Collections;
using Unity.Netcode;

namespace Y4NGZUpgrades
{
    internal static class ProgressionRankSync
    {
        private const string MsgSetServer = "Y4NGZProgression.SetRankServerRpc";
        private const string MsgSetClient = "Y4NGZProgression.SetRankClientRpc";
        private const string MsgRequestAllServer = "Y4NGZProgression.RequestAllRanksServerRpc";
        private const string MsgSyncAllClient = "Y4NGZProgression.SyncAllRanksClientRpc";

        // Keyed by player slot (playerClientId), NOT actualClientId (which vanilla leaves at 0
        // for earlier players on a late joiner: Upgrades#626).
        private static readonly Dictionary<ulong, int> RankXpByPlayerSlot =
            new Dictionary<ulong, int>();

        // Stale-key buffer for the host-side snapshot prune; reused so the request path does not allocate.
        private static readonly List<ulong> StalePlayerSlots = new List<ulong>();

        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            RankXpByPlayerSlot.Clear();
            CustomMessagingManager messages = network.CustomMessagingManager;
            if (network.IsServer)
            {
                messages.RegisterNamedMessageHandler(MsgSetServer, OnSetRankServerRpc);
                messages.RegisterNamedMessageHandler(MsgRequestAllServer, OnRequestAllRanksServerRpc);
            }

            messages.RegisterNamedMessageHandler(MsgSetClient, OnSetRankClientRpc);
            messages.RegisterNamedMessageHandler(MsgSyncAllClient, OnSyncAllRanksClientRpc);
        }

        internal static void Clear()
        {
            RankXpByPlayerSlot.Clear();
        }

        internal static void RemovePlayerSlot(ulong playerSlot)
        {
            RankXpByPlayerSlot.Remove(playerSlot);
        }

        internal static void PublishLocalRank()
        {
            PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController
                ?? StartOfRound.Instance?.localPlayerController;
            if (local == null)
                return;

            PublishRank(local.playerClientId, ProgressionManager.CurrentRankXp);
        }

        internal static void RequestAllRanksFromServer()
        {
            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messages = network?.CustomMessagingManager;
            if (network == null || messages == null || !network.IsClient || network.ShutdownInProgress)
                return;

            if (network.IsServer)
                return;

            using (FastBufferWriter writer = new FastBufferWriter(0, Allocator.Temp))
            {
                messages.SendNamedMessage(
                    MsgRequestAllServer,
                    NetworkManager.ServerClientId,
                    writer,
                    NetworkDelivery.ReliableFragmentedSequenced);
            }
        }

        internal static int GetRankXpForPlayer(PlayerControllerB player)
        {
            if (player == null)
                return 0;

            PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController
                ?? StartOfRound.Instance?.localPlayerController;
            if (local != null && player == local)
                return ProgressionManager.CurrentRankXp;

            return RankXpByPlayerSlot.TryGetValue(player.playerClientId, out int xp)
                ? RankCatalog.ClampXp(xp)
                : 0;
        }

        private static void PublishRank(ulong playerSlot, int rankXp)
        {
            rankXp = RankCatalog.ClampXp(rankXp);
            RankXpByPlayerSlot[playerSlot] = rankXp;

            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messages = network?.CustomMessagingManager;
            if (network == null || messages == null || !network.IsClient || network.ShutdownInProgress)
                return;

            if (network.IsServer)
            {
                SendSetRankToAllClients(playerSlot, rankXp);
                return;
            }

            if (!network.IsConnectedClient)
                return;

            using (FastBufferWriter writer = new FastBufferWriter(sizeof(ulong) + sizeof(int), Allocator.Temp))
            {
                writer.WriteValueSafe(playerSlot);
                writer.WriteValueSafe(rankXp);
                messages.SendNamedMessage(
                    MsgSetServer,
                    NetworkManager.ServerClientId,
                    writer,
                    NetworkDelivery.ReliableFragmentedSequenced);
            }
        }

        private static void SendSetRankToAllClients(ulong playerSlot, int rankXp)
        {
            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messages = network?.CustomMessagingManager;
            if (network == null || messages == null || network.ShutdownInProgress)
                return;

            using (FastBufferWriter writer = new FastBufferWriter(sizeof(ulong) + sizeof(int), Allocator.Temp))
            {
                writer.WriteValueSafe(playerSlot);
                writer.WriteValueSafe(RankCatalog.ClampXp(rankXp));
                messages.SendNamedMessageToAll(
                    MsgSetClient,
                    writer,
                    NetworkDelivery.ReliableFragmentedSequenced);
            }
        }

        private static void OnSetRankServerRpc(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer || network.ShutdownInProgress)
                return;

            try
            {
                reader.ReadValueSafe(out ulong payloadSlot);
                reader.ReadValueSafe(out int rankXp);

                if (!ProgressionRankSlotRules.TryResolveSenderSlot(
                        StartOfRound.Instance?.ClientPlayerList,
                        senderClientId,
                        payloadSlot,
                        out ulong authoritativeSlot))
                {
                    return;
                }

                rankXp = RankCatalog.ClampXp(rankXp);
                RankXpByPlayerSlot[authoritativeSlot] = rankXp;
                SendSetRankToAllClients(authoritativeSlot, rankXp);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[ProgressionRankSync] malformed rank set from {senderClientId}: {ex.Message}");
            }
        }

        private static void OnSetRankClientRpc(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null
                || network.IsServer
                || network.ShutdownInProgress
                || senderClientId != NetworkManager.ServerClientId)
            {
                return;
            }

            try
            {
                reader.ReadValueSafe(out ulong playerSlot);
                reader.ReadValueSafe(out int rankXp);
                RankXpByPlayerSlot[playerSlot] = RankCatalog.ClampXp(rankXp);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[ProgressionRankSync] malformed rank sync from {senderClientId}: {ex.Message}");
            }
        }

        private static void OnRequestAllRanksServerRpc(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messages = network?.CustomMessagingManager;
            if (network == null || messages == null || !network.IsServer || network.ShutdownInProgress)
                return;

            try
            {
                Dictionary<ulong, int> clientPlayers = StartOfRound.Instance?.ClientPlayerList;
                if (clientPlayers != null)
                {
                    foreach (ulong playerSlot in RankXpByPlayerSlot.Keys)
                    {
                        if (!ProgressionRankSlotRules.IsOccupiedPlayerSlot(clientPlayers, playerSlot))
                            StalePlayerSlots.Add(playerSlot);
                    }

                    for (int i = 0; i < StalePlayerSlots.Count; i++)
                        RankXpByPlayerSlot.Remove(StalePlayerSlots[i]);
                    StalePlayerSlots.Clear();
                }

                int count = RankXpByPlayerSlot.Count;
                using (FastBufferWriter writer = new FastBufferWriter(sizeof(short) + count * (sizeof(ulong) + sizeof(int)), Allocator.Temp))
                {
                    writer.WriteValueSafe((short)count);
                    foreach (KeyValuePair<ulong, int> pair in RankXpByPlayerSlot)
                    {
                        writer.WriteValueSafe(pair.Key);
                        writer.WriteValueSafe(RankCatalog.ClampXp(pair.Value));
                    }

                    messages.SendNamedMessage(
                        MsgSyncAllClient,
                        senderClientId,
                        writer,
                        NetworkDelivery.ReliableFragmentedSequenced);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[ProgressionRankSync] failed to send rank snapshot: {ex.Message}");
            }
        }

        private static void OnSyncAllRanksClientRpc(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null
                || network.IsServer
                || network.ShutdownInProgress
                || senderClientId != NetworkManager.ServerClientId)
            {
                return;
            }

            try
            {
                reader.ReadValueSafe(out short count);
                if (count < 0 || count > 256)
                    return;

                for (int i = 0; i < count; i++)
                {
                    reader.ReadValueSafe(out ulong playerSlot);
                    reader.ReadValueSafe(out int rankXp);
                    RankXpByPlayerSlot[playerSlot] = RankCatalog.ClampXp(rankXp);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[ProgressionRankSync] malformed rank snapshot from {senderClientId}: {ex.Message}");
            }
        }
    }
}
