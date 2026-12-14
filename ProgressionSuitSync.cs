using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Collections;
using Unity.Netcode;
using Y4NGZUpgrades.Gui;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Live multiplayer suit-equip sync and per-save personal suit auto-restore (<c>D7</c>).
    /// Token-bought suit ownership stays personal in <see cref="PlayerLevelStore"/>; equipping a
    /// suit sends <c>SetSuit</c> to the host, which maps Netcode <c>senderClientId</c> through
    /// <c>StartOfRound.ClientPlayerList</c>, updates <c>allPlayerScripts[slot].currentSuitID</c> on
    /// the host, and broadcasts <c>SetSuitClient</c> so every peer runs
    /// <see cref="UnlockableSuit.SwitchSuitForPlayer"/> live.
    /// </summary>
    internal static class ProgressionSuitSync
    {
        private const string MsgSetServer = "Y4NGZProgression.SetSuitServerRpc";
        private const string MsgSetClient = "Y4NGZProgression.SetSuitClientRpc";
        private const string MsgRequestAllServer = "Y4NGZProgression.RequestAllSuitsServerRpc";
        private const string MsgSyncAllClient = "Y4NGZProgression.SyncAllSuitsClientRpc";

        private static readonly Dictionary<int, int> SuitsByPlayerSlot = new Dictionary<int, int>();
        private static readonly List<int> StaleSlots = new List<int>();

        private static bool _messagesRegistered;
        private static string _restoredSaveKey;
        private static bool _requestedSnapshotForLobby;

        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            SuitsByPlayerSlot.Clear();
            _restoredSaveKey = null;
            _requestedSnapshotForLobby = false;

            CustomMessagingManager messages = network.CustomMessagingManager;
            if (network.IsServer)
            {
                messages.RegisterNamedMessageHandler(MsgSetServer, OnSetSuitServerRpc);
                messages.RegisterNamedMessageHandler(MsgRequestAllServer, OnRequestAllSuitsServerRpc);
            }

            messages.RegisterNamedMessageHandler(MsgSetClient, OnSetSuitClientRpc);
            messages.RegisterNamedMessageHandler(MsgSyncAllClient, OnSyncAllSuitsClientRpc);
            _messagesRegistered = true;
        }

        internal static void OnStoresRepointed()
        {
            // Force auto-restore to re-evaluate against the newly active save scope (for example
            // when HostSaveIdentity settles on a remote client or CrewRun resets a fired save).
            _restoredSaveKey = null;
        }

        internal static void OnRunReset()
        {
            SuitsByPlayerSlot.Clear();
            _restoredSaveKey = null;
        }

        internal static void OnDisconnected()
        {
            SuitsByPlayerSlot.Clear();
            _messagesRegistered = false;
            _restoredSaveKey = null;
            _requestedSnapshotForLobby = false;
        }

        internal static void RemovePlayerSlot(int playerSlot)
        {
            if (playerSlot >= 0)
                SuitsByPlayerSlot.Remove(playerSlot);
        }

        internal static void RecordLocalEquippedSuit(int suitId)
        {
            StartOfRound round = StartOfRound.Instance;
            if (!TryGetValidSuitName(round, suitId, out string suitName))
                return;

            if (!SaveKey.TryGetCurrent(out _))
                return;

            PlayerLevelData data = PlayerLevelStore.Get();
            if (!string.Equals(data.equippedSuitName, suitName, StringComparison.Ordinal))
            {
                data.equippedSuitName = suitName;
                PlayerLevelStore.Save();
            }

            PlayerControllerB local = GetLocalPlayer(round);
            if (local != null)
                SuitsByPlayerSlot[(int)local.playerClientId] = suitId;
        }

        internal static void EquipLocalSuit(int suitId, bool playAudio, bool persistPreference = false)
        {
            StartOfRound round = StartOfRound.Instance;
            PlayerControllerB local = GetLocalPlayer(round);
            if (round == null || local == null || !IsValidSuit(round, suitId))
                return;

            if (persistPreference)
                RecordLocalEquippedSuit(suitId);

            if (local.currentSuitID != suitId || playAudio)
                ApplySuitToPlayer(local, suitId, playAudio);

            PublishLocalSuit(round, local, suitId, playAudio);
        }

        internal static void Tick()
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsListening || network.ShutdownInProgress)
                return;

            if (!network.IsServer && !network.IsConnectedClient)
                return;

            if (!_messagesRegistered && !NamedMessageSetup.EnsureRegistered())
                return;

            StartOfRound round = StartOfRound.Instance;
            PlayerControllerB local = GetLocalPlayer(round);
            var unlockables = round?.unlockablesList?.unlockables;
            if (round == null || local == null || unlockables == null || unlockables.Count == 0)
                return;

            if (!_requestedSnapshotForLobby && !network.IsServer)
            {
                _requestedSnapshotForLobby = true;
                RequestAllSuitsFromServer();
            }

            if (!SaveKey.TryGetCurrent(out string saveKey))
                return;

            if (string.Equals(_restoredSaveKey, saveKey, StringComparison.OrdinalIgnoreCase))
                return;

            _restoredSaveKey = saveKey;
            RestoreAndSyncLocalEquippedSuit(round, local);
        }

        internal static void RequestAllSuitsFromServer()
        {
            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messages = network?.CustomMessagingManager;
            if (network == null || messages == null || !network.IsClient || network.IsServer || network.ShutdownInProgress)
                return;

            try
            {
                using (FastBufferWriter writer = new FastBufferWriter(0, Allocator.Temp))
                {
                    messages.SendNamedMessage(
                        MsgRequestAllServer,
                        NetworkManager.ServerClientId,
                        writer,
                        NetworkDelivery.ReliableFragmentedSequenced);
                }
            }
            catch (Exception ex)
            {
                if (LogGate.Once("Y4NGZUpgrades.SuitSync.requestAll", LogScope.Round))
                    Plugin.Log?.LogWarning($"[ProgressionSuitSync] RequestAllSuits failed: {ex.Message}");
            }
        }

        private static void RestoreAndSyncLocalEquippedSuit(StartOfRound round, PlayerControllerB local)
        {
            SuitCatalogEntry[] catalog = BuildCatalog(round);
            PlayerLevelData data = PlayerLevelStore.Get();
            int targetSuitId = ProgressionSuitRules.ResolveAutoRestoreSuitId(
                catalog,
                data.suits,
                data.equippedSuitName,
                local.currentSuitID);

            if (!ProgressionSuitRules.IsValidSuitId(catalog, targetSuitId))
                return;

            if (local.currentSuitID != targetSuitId)
                ApplySuitToPlayer(local, targetSuitId, playAudio: false);

            PublishLocalSuit(round, local, targetSuitId, playAudio: false);
        }

        private static void PublishLocalSuit(StartOfRound round, PlayerControllerB local, int suitId, bool playAudio)
        {
            int localSlot = (int)local.playerClientId;
            if (localSlot >= 0)
                SuitsByPlayerSlot[localSlot] = suitId;

            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messages = network?.CustomMessagingManager;
            if (network == null || messages == null || !network.IsListening || network.ShutdownInProgress)
                return;

            if (network.IsServer)
            {
                if (round.allPlayerScripts != null && localSlot >= 0 && localSlot < round.allPlayerScripts.Length
                    && round.allPlayerScripts[localSlot] != null)
                {
                    round.allPlayerScripts[localSlot].currentSuitID = suitId;
                }

                SendSetSuitToAllClients(messages, localSlot, suitId, playAudio);
                return;
            }

            if (!network.IsConnectedClient)
                return;

            try
            {
                using (FastBufferWriter writer = new FastBufferWriter(sizeof(int) + sizeof(byte), Allocator.Temp))
                {
                    writer.WriteValueSafe(suitId);
                    writer.WriteValueSafe((byte)(playAudio ? 1 : 0));
                    messages.SendNamedMessage(
                        MsgSetServer,
                        NetworkManager.ServerClientId,
                        writer,
                        NetworkDelivery.ReliableFragmentedSequenced);
                }
            }
            catch (Exception ex)
            {
                if (LogGate.Once("Y4NGZUpgrades.SuitSync.publish", LogScope.Round))
                    Plugin.Log?.LogWarning($"[ProgressionSuitSync] SetSuit send failed: {ex.Message}");
            }
        }

        private static void SendSetSuitToAllClients(
            CustomMessagingManager messages,
            int playerSlot,
            int suitId,
            bool playAudio)
        {
            using (FastBufferWriter writer = new FastBufferWriter(sizeof(int) * 2 + sizeof(byte), Allocator.Temp))
            {
                writer.WriteValueSafe(playerSlot);
                writer.WriteValueSafe(suitId);
                writer.WriteValueSafe((byte)(playAudio ? 1 : 0));
                messages.SendNamedMessageToAll(
                    MsgSetClient,
                    writer,
                    NetworkDelivery.ReliableFragmentedSequenced);
            }
        }

        private static void OnSetSuitServerRpc(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messages = network?.CustomMessagingManager;
            StartOfRound round = StartOfRound.Instance;
            if (network == null || messages == null || !network.IsServer || network.ShutdownInProgress || round?.allPlayerScripts == null)
                return;

            try
            {
                reader.ReadValueSafe(out int suitId);
                reader.ReadValueSafe(out byte playAudioByte);

                if (!ProgressionSuitRules.TryMapSenderToPlayerSlot(
                        round.ClientPlayerList,
                        round.allPlayerScripts.Length,
                        senderClientId,
                        out int playerSlot))
                {
                    return;
                }

                if (!IsValidSuit(round, suitId))
                    return;

                bool playAudio = playAudioByte != 0;
                SuitsByPlayerSlot[playerSlot] = suitId;

                PlayerControllerB targetPlayer = round.allPlayerScripts[playerSlot];
                if (targetPlayer != null)
                {
                    PlayerControllerB local = GetLocalPlayer(round);
                    if (targetPlayer != local || targetPlayer.currentSuitID != suitId)
                        ApplySuitToPlayer(targetPlayer, suitId, playAudio);
                    targetPlayer.currentSuitID = suitId;
                }

                SendSetSuitToAllClients(messages, playerSlot, suitId, playAudio);
            }
            catch (Exception ex)
            {
                if (LogGate.Once("Y4NGZUpgrades.SuitSync.serverSet:" + senderClientId, LogScope.Round))
                    Plugin.Log?.LogWarning($"[ProgressionSuitSync] malformed suit set from {senderClientId}: {ex.Message}");
            }
        }

        private static void OnSetSuitClientRpc(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            StartOfRound round = StartOfRound.Instance;
            if (network == null
                || network.IsServer
                || network.ShutdownInProgress
                || senderClientId != NetworkManager.ServerClientId
                || round?.allPlayerScripts == null)
            {
                return;
            }

            try
            {
                reader.ReadValueSafe(out int playerSlot);
                reader.ReadValueSafe(out int suitId);
                reader.ReadValueSafe(out byte playAudioByte);

                if (playerSlot < 0 || playerSlot >= round.allPlayerScripts.Length || !IsValidSuit(round, suitId))
                    return;

                SuitsByPlayerSlot[playerSlot] = suitId;
                PlayerControllerB targetPlayer = round.allPlayerScripts[playerSlot];
                if (targetPlayer == null)
                    return;

                PlayerControllerB local = GetLocalPlayer(round);
                if (targetPlayer == local && targetPlayer.currentSuitID == suitId)
                    return;

                ApplySuitToPlayer(targetPlayer, suitId, playAudioByte != 0);
            }
            catch (Exception ex)
            {
                if (LogGate.Once("Y4NGZUpgrades.SuitSync.clientSet:" + senderClientId, LogScope.Round))
                    Plugin.Log?.LogWarning($"[ProgressionSuitSync] malformed suit sync from {senderClientId}: {ex.Message}");
            }
        }

        private static void OnRequestAllSuitsServerRpc(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messages = network?.CustomMessagingManager;
            StartOfRound round = StartOfRound.Instance;
            if (network == null || messages == null || !network.IsServer || network.ShutdownInProgress || round?.allPlayerScripts == null)
                return;

            try
            {
                PruneAndHydrateServerSuits(round);

                int count = SuitsByPlayerSlot.Count;
                using (FastBufferWriter writer = new FastBufferWriter(sizeof(short) + count * (sizeof(int) * 2), Allocator.Temp))
                {
                    writer.WriteValueSafe((short)count);
                    foreach (KeyValuePair<int, int> pair in SuitsByPlayerSlot)
                    {
                        writer.WriteValueSafe(pair.Key);
                        writer.WriteValueSafe(pair.Value);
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
                if (LogGate.Once("Y4NGZUpgrades.SuitSync.snapshotSend:" + senderClientId, LogScope.Round))
                    Plugin.Log?.LogWarning($"[ProgressionSuitSync] failed to send suit snapshot: {ex.Message}");
            }
        }

        private static void OnSyncAllSuitsClientRpc(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            StartOfRound round = StartOfRound.Instance;
            if (network == null
                || network.IsServer
                || network.ShutdownInProgress
                || senderClientId != NetworkManager.ServerClientId
                || round?.allPlayerScripts == null)
            {
                return;
            }

            try
            {
                reader.ReadValueSafe(out short count);
                if (count < 0 || count > round.allPlayerScripts.Length * 2)
                    return;

                PlayerControllerB local = GetLocalPlayer(round);
                for (int i = 0; i < count; i++)
                {
                    reader.ReadValueSafe(out int playerSlot);
                    reader.ReadValueSafe(out int suitId);

                    if (playerSlot < 0 || playerSlot >= round.allPlayerScripts.Length || !IsValidSuit(round, suitId))
                        continue;

                    SuitsByPlayerSlot[playerSlot] = suitId;
                    PlayerControllerB targetPlayer = round.allPlayerScripts[playerSlot];
                    if (targetPlayer == null)
                        continue;

                    // Do not clobber the local player's own restored suit from a snapshot built
                    // before our SetSuit reached the server.
                    if (targetPlayer == local && _restoredSaveKey != null)
                        continue;

                    if (targetPlayer.currentSuitID != suitId)
                        ApplySuitToPlayer(targetPlayer, suitId, playAudio: false);
                }
            }
            catch (Exception ex)
            {
                if (LogGate.Once("Y4NGZUpgrades.SuitSync.snapshotRecv:" + senderClientId, LogScope.Round))
                    Plugin.Log?.LogWarning($"[ProgressionSuitSync] malformed suit snapshot from {senderClientId}: {ex.Message}");
            }
        }

        private static void PruneAndHydrateServerSuits(StartOfRound round)
        {
            Dictionary<ulong, int> clientPlayers = round.ClientPlayerList;
            foreach (int slot in SuitsByPlayerSlot.Keys)
            {
                if (!ProgressionSuitRules.IsOccupiedSlot(clientPlayers, slot))
                    StaleSlots.Add(slot);
            }

            for (int i = 0; i < StaleSlots.Count; i++)
                SuitsByPlayerSlot.Remove(StaleSlots[i]);
            StaleSlots.Clear();

            if (clientPlayers == null || round.allPlayerScripts == null)
                return;

            foreach (KeyValuePair<ulong, int> pair in clientPlayers)
            {
                int slot = pair.Value;
                if (slot < 0 || slot >= round.allPlayerScripts.Length)
                    continue;

                PlayerControllerB player = round.allPlayerScripts[slot];
                if (player != null && IsValidSuit(round, player.currentSuitID))
                    SuitsByPlayerSlot[slot] = player.currentSuitID;
            }
        }

        internal static void ApplySuitToPlayer(PlayerControllerB targetPlayer, int suitId, bool playAudio)
        {
            if (targetPlayer == null)
                return;

            StartOfRound round = StartOfRound.Instance;
            if (!IsValidSuit(round, suitId))
                return;

            PlayerControllerB local = GetLocalPlayer(round);
            try
            {
                UnlockableSuit.SwitchSuitForPlayer(targetPlayer, suitId, playAudio);
            }
            catch (Exception ex)
            {
                // Fallback direct material assignment if an external Harmony patch on SwitchSuitForPlayer throws.
                var unlockable = round.unlockablesList.unlockables[suitId];
                if (unlockable?.suitMaterial != null && targetPlayer.thisPlayerModel != null)
                {
                    targetPlayer.thisPlayerModel.material = unlockable.suitMaterial;
                    targetPlayer.currentSuitID = suitId;
                }

                if (LogGate.Once("Y4NGZUpgrades.SuitSync.switch:" + suitId, LogScope.Round))
                    Plugin.Log?.LogWarning($"[ProgressionSuitSync] SwitchSuitForPlayer failed for suit {suitId}: {ex.Message}");
            }

            targetPlayer.currentSuitID = suitId;
            if (targetPlayer == local)
                PurchaseMenu.InvalidateEmployeePreviewModel();
        }

        private static SuitCatalogEntry[] BuildCatalog(StartOfRound round)
        {
            var unlockables = round?.unlockablesList?.unlockables;
            if (unlockables == null || unlockables.Count == 0)
                return Array.Empty<SuitCatalogEntry>();

            var entries = new SuitCatalogEntry[unlockables.Count];
            for (int i = 0; i < unlockables.Count; i++)
            {
                UnlockableItem item = unlockables[i];
                if (item == null)
                {
                    entries[i] = new SuitCatalogEntry(i, null, isSuit: false, hasMaterial: false, alreadyUnlocked: false, hasBeenUnlockedByPlayer: false);
                    continue;
                }

                entries[i] = new SuitCatalogEntry(
                    i,
                    item.unlockableName,
                    isSuit: item.unlockableType == 0,
                    hasMaterial: item.suitMaterial != null,
                    alreadyUnlocked: item.alreadyUnlocked,
                    hasBeenUnlockedByPlayer: item.hasBeenUnlockedByPlayer);
            }

            return entries;
        }

        private static bool IsValidSuit(StartOfRound round, int suitId)
        {
            var unlockables = round?.unlockablesList?.unlockables;
            if (unlockables == null || suitId < 0 || suitId >= unlockables.Count)
                return false;

            UnlockableItem item = unlockables[suitId];
            return item != null && item.unlockableType == 0 && item.suitMaterial != null;
        }

        private static bool TryGetValidSuitName(StartOfRound round, int suitId, out string suitName)
        {
            suitName = null;
            if (!IsValidSuit(round, suitId))
                return false;

            UnlockableItem item = round.unlockablesList.unlockables[suitId];
            suitName = SuitCatalogEntry.FormatSuitName(item.unlockableName, suitId);
            return true;
        }

        private static PlayerControllerB GetLocalPlayer(StartOfRound round)
        {
            return GameNetworkManager.Instance?.localPlayerController ?? round?.localPlayerController;
        }
    }

    [HarmonyPatch]
    internal static class ProgressionSuitSyncPatch
    {
        [HarmonyPatch(typeof(StartOfRound), "Update")]
        [HarmonyPostfix]
        private static void AfterStartOfRoundUpdate()
        {
            ProgressionSuitSync.Tick();
        }

        [HarmonyPatch(typeof(StartOfRound), "OnPlayerDC")]
        [HarmonyPostfix]
        private static void AfterOnPlayerDC(int playerObjectNumber)
        {
            ProgressionSuitSync.RemovePlayerSlot(playerObjectNumber);
        }

        [HarmonyPatch(typeof(UnlockableSuit), "SwitchSuitToThis")]
        [HarmonyPostfix]
        private static void AfterRackSwitchSuitToThis(PlayerControllerB playerWhoTriggered)
        {
            PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController
                ?? StartOfRound.Instance?.localPlayerController;
            PlayerControllerB target = playerWhoTriggered ?? local;
            if (local != null && target == local)
                ProgressionSuitSync.RecordLocalEquippedSuit(local.currentSuitID);
        }
    }
}
