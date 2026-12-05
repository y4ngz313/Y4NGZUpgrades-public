using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Collections;
using Unity.Netcode;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// Broadcasts a small set of upgrade tiers to every peer so that server-side effects
    /// (such as Chameleon camera detection) can resolve the tier of an arbitrary player.
    /// Upgrade state is otherwise client-local.
    /// Modeled on <see cref="ExtraSlotManager"/>.
    /// </summary>
    internal static class UpgradeTierSync
    {
        private const string MSG_SET_SERVER = "Y4NGZUpgradeTier.SetServerRpc";
        private const string MSG_SET_CLIENT = "Y4NGZUpgradeTier.SetClientRpc";
        private const string MSG_REQUEST_ALL_SERVER = "Y4NGZUpgradeTier.RequestAllServerRpc";
        private const string MSG_SYNC_ALL_CLIENT = "Y4NGZUpgradeTier.SyncAllClientRpc";
        // Raised from 3 when Sprinter sold five levels. Keep the validation bound for older peers.
        // Index 10 carries the Field Mechanic capability level 0-2 inside it; retired slots are
        // rejected independently and surviving indices retain their wire format.
        private const byte MaxSyncedTier = 5;

        // Wire format uses the array index instead of the id string; append only. Never reorder,
        // remove or reuse a retired slot, even when its native perk no longer exists.
        private static readonly string[] SyncedUpgradeIds =
        {
            ChameleonUpgrade.UPGRADE_ID,
            ScavengerUpgrade.UPGRADE_ID,
            "quota_guard", // Retired index 2 (#701).
            TurretHackerUpgrade.UPGRADE_ID,
            FieldOperationsUpgrade.UPGRADE_ID,
            NativeFistsUpgrade.UPGRADE_ID,
            // Appended: every one of these is consumed by a host-resolved effect, so the host has
            // to know a client's tier (F-INFRA-4, F-GHOST-1).
            LightFeetUpgrade.UPGRADE_ID,
            "physical_conditioning", // Retired index 7 (#435).
            DeathboundUpgrade.UPGRADE_ID,
            InspireUpgrade.UPGRADE_ID,
            // #435: a CAPABILITY, not a rank: the Field Mechanic capability level 0-2
            // (TurretHackerUpgrade.GetCapabilityLevel: 1 doors, 2 ship battery). Ship Systems
            // authorises a battery repair from it, never from the host's own state. Index 9 and
            // below keep their existing meanings. A peer older than #435 never sends this one and
            // reads as 0. A peer older than #806 publishes 0-3, where 2 was the turret; 2 or more
            // reads as the battery here, which its save also owns once updated (#806 loads full
            // rank 2 and unique rank 1 as rank 2).
            TurretHackerUpgrade.TURRET_HACK_CAPABILITY_ID,
            "sprinter_quiet_footsteps", // Retired index 11 (#701).
            CourierDroneUpgrade.UPGRADE_ID,
            // The host checks the Supervisor walkie sender's tier.
            CommandNetUpgrade.UPGRADE_ID,
        };

        // Retired slots are never published, accepted from peers or read as owned ranks.
        private const int RetiredQuotaGuardIndex = 2;
        private const int RetiredSprinterRankIndex = 7;
        private const int RetiredQuietFootstepsIndex = 11;

        // (clientId, syncedIndex) -> tier
        private static readonly Dictionary<(ulong, int), byte> tiersByClient = new Dictionary<(ulong, int), byte>();
        private static bool upgradesChangedHooked;
        private static bool _messagesRegistered;

        // - Public API -

        public static int GetTier(ulong clientId, string upgradeId)
        {
            int index = IndexOf(upgradeId);
            if (index < 0 || IsRetiredIndex(index))
                return 0;

            // The local player's own tiers never need the network round-trip.
            PlayerControllerB local = StartOfRound.Instance?.localPlayerController;
            if (local != null && local.actualClientId == clientId)
                return GetLocalTier(index);

            return tiersByClient.TryGetValue((clientId, index), out byte tier) ? tier : 0;
        }

        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            CustomMessagingManager mgr = network.CustomMessagingManager;
            try
            {
                if (network.IsServer)
                {
                    mgr.RegisterNamedMessageHandler(MSG_SET_SERVER, OnSetTierServerRpc);
                    mgr.RegisterNamedMessageHandler(MSG_REQUEST_ALL_SERVER, OnRequestAllServerRpc);
                }

                mgr.RegisterNamedMessageHandler(MSG_SET_CLIENT, OnSetTierClientRpc);
                mgr.RegisterNamedMessageHandler(MSG_SYNC_ALL_CLIENT, OnSyncAllClientRpc);

                Plugin.Log?.LogInfo("UpgradeTierSync: network handlers registered.");
            }
            finally
            {
                if (!upgradesChangedHooked)
                {
                    Y4NGZUpgradeManager.UpgradesChanged += BroadcastLocalTiers;
                    upgradesChangedHooked = true;
                }
            }

            _messagesRegistered = true;
        }

        public static void BroadcastLocalTiers()
        {
            try
            {
                if (!_messagesRegistered)
                    return;

                PlayerControllerB local = StartOfRound.Instance?.localPlayerController;
                NetworkManager networkManager = NetworkManager.Singleton;
                if (local == null || networkManager == null || networkManager.CustomMessagingManager == null)
                    return;

                for (int i = 0; i < SyncedUpgradeIds.Length; i++)
                {
                    if (!IsRetiredIndex(i))
                        SendTier(local.actualClientId, i, (byte)GetLocalTier(i));
                }
            }
            catch (Exception e)
            {
                Plugin.Log?.LogError($"UpgradeTierSync: BroadcastLocalTiers failed: {e}");
            }
        }

        public static void RequestAllFromServer()
        {
            NetworkManager networkManager = NetworkManager.Singleton;
            if (networkManager == null || networkManager.CustomMessagingManager == null || networkManager.IsServer)
                return;

            using var writer = new FastBufferWriter(1, Allocator.Temp);
            networkManager.CustomMessagingManager.SendNamedMessage(
                MSG_REQUEST_ALL_SERVER, 0uL, writer, NetworkDelivery.ReliableFragmentedSequenced);
        }

        public static void Clear()
        {
            tiersByClient.Clear();
            _messagesRegistered = false;
        }

        /// <summary>
        /// Ship reset (crew wipe) drops the cached table but keeps the handlers registered. Every
        /// peer runs this on ship reset, so each one re-publishes its own tiers and the table
        /// repopulates within a round-trip.
        /// </summary>
        public static void ResetForNewCycle()
        {
            tiersByClient.Clear();
            BroadcastLocalTiers();
            RequestAllFromServer();
        }

        // - Private -

        private static int IndexOf(string upgradeId)
        {
            for (int i = 0; i < SyncedUpgradeIds.Length; i++)
            {
                if (string.Equals(SyncedUpgradeIds[i], upgradeId, StringComparison.OrdinalIgnoreCase))
                    return i;
            }

            return -1;
        }

        private static bool IsRetiredIndex(int index)
        {
            return index == RetiredQuotaGuardIndex || index == RetiredSprinterRankIndex
                || index == RetiredQuietFootstepsIndex;
        }

        private static int GetLocalTier(int index)
        {
            switch (SyncedUpgradeIds[index])
            {
                case ChameleonUpgrade.UPGRADE_ID: return ChameleonUpgrade.GetTier();
                case ScavengerUpgrade.UPGRADE_ID: return ScavengerUpgrade.GetTier();
                case TurretHackerUpgrade.UPGRADE_ID: return TurretHackerUpgrade.GetTier();
                case FieldOperationsUpgrade.UPGRADE_ID: return FieldOperationsUpgrade.GetTier();
                case NativeFistsUpgrade.UPGRADE_ID: return NativeFistsUpgrade.GetTier();
                case LightFeetUpgrade.UPGRADE_ID: return LightFeetUpgrade.GetTier();
                case TurretHackerUpgrade.TURRET_HACK_CAPABILITY_ID:
                    return TurretHackerUpgrade.GetCapabilityLevel();
                case DeathboundUpgrade.UPGRADE_ID: return DeathboundUpgrade.GetTier();
                case InspireUpgrade.UPGRADE_ID: return InspireUpgrade.GetTier();
                case CourierDroneUpgrade.UPGRADE_ID: return CourierDroneUpgrade.GetTier();
                case CommandNetUpgrade.UPGRADE_ID: return CommandNetUpgrade.GetTier();
                default: return 0;
            }
        }

        private static void SendTier(ulong clientId, int index, byte tier)
        {
            NetworkManager networkManager = NetworkManager.Singleton;
            if (networkManager.IsServer)
            {
                tiersByClient[(clientId, index)] = tier;
                SendSetToAllClients(clientId, index, tier);
            }
            else
            {
                // clientId(8) + index(1) + tier(1)
                using var writer = new FastBufferWriter(10, Allocator.Temp);
                writer.WriteValueSafe(clientId);
                writer.WriteValueSafe((byte)index);
                writer.WriteValueSafe(tier);
                networkManager.CustomMessagingManager.SendNamedMessage(
                    MSG_SET_SERVER, 0uL, writer, NetworkDelivery.ReliableFragmentedSequenced);
            }
        }

        private static void SendSetToAllClients(ulong clientId, int index, byte tier)
        {
            using var writer = new FastBufferWriter(10, Allocator.Temp);
            writer.WriteValueSafe(clientId);
            writer.WriteValueSafe((byte)index);
            writer.WriteValueSafe(tier);
            NetworkManager.Singleton.CustomMessagingManager.SendNamedMessageToAll(
                MSG_SET_CLIENT, writer, NetworkDelivery.ReliableFragmentedSequenced);
        }

        private static void OnSetTierServerRpc(ulong senderId, FastBufferReader reader)
        {
            if (!NetworkManager.Singleton.IsServer)
                return;

            try
            {
                reader.ReadValueSafe(out ulong clientId);
                reader.ReadValueSafe(out byte index);
                reader.ReadValueSafe(out byte tier);
                if (clientId != senderId)
                {
                    DropTierMessage("OnSetTierServerRpc", "client id differs from sender", senderId, clientId, index, tier);
                    return;
                }

                string rejection = TierRejection(index, tier);
                if (rejection != null)
                {
                    DropTierMessage("OnSetTierServerRpc", rejection, senderId, clientId, index, tier);
                    return;
                }

                tiersByClient[(clientId, index)] = tier;
                SendSetToAllClients(clientId, index, tier);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogError($"UpgradeTierSync: OnSetTierServerRpc failed: {e}");
            }
        }

        private static void OnSetTierClientRpc(ulong senderId, FastBufferReader reader)
        {
            if (NetworkManager.Singleton == null || NetworkManager.Singleton.IsServer)
                return;
            if (senderId != NetworkManager.ServerClientId)
            {
                DropTierMessage("OnSetTierClientRpc", "sender is not the server", senderId, senderId, -1, -1);
                return;
            }

            try
            {
                reader.ReadValueSafe(out ulong clientId);
                reader.ReadValueSafe(out byte index);
                reader.ReadValueSafe(out byte tier);
                string rejection = TierRejection(index, tier);
                if (rejection != null)
                {
                    DropTierMessage("OnSetTierClientRpc", rejection, senderId, clientId, index, tier);
                    return;
                }

                tiersByClient[(clientId, index)] = tier;
            }
            catch (Exception e)
            {
                Plugin.Log?.LogError($"UpgradeTierSync: OnSetTierClientRpc failed: {e}");
            }
        }

        private static void OnRequestAllServerRpc(ulong senderId, FastBufferReader reader)
        {
            if (!NetworkManager.Singleton.IsServer)
                return;

            try
            {
                int count = tiersByClient.Count;
                // count(2) + per entry: clientId(8) + index(1) + tier(1)
                using var writer = new FastBufferWriter(2 + count * 10, Allocator.Temp);
                writer.WriteValueSafe((short)count);
                foreach (KeyValuePair<(ulong, int), byte> kvp in tiersByClient)
                {
                    writer.WriteValueSafe(kvp.Key.Item1);
                    writer.WriteValueSafe((byte)kvp.Key.Item2);
                    writer.WriteValueSafe(kvp.Value);
                }

                NetworkManager.Singleton.CustomMessagingManager.SendNamedMessage(
                    MSG_SYNC_ALL_CLIENT, senderId, writer, NetworkDelivery.ReliableFragmentedSequenced);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogError($"UpgradeTierSync: OnRequestAllServerRpc failed: {e}");
            }
        }

        private static void OnSyncAllClientRpc(ulong senderId, FastBufferReader reader)
        {
            if (NetworkManager.Singleton == null || NetworkManager.Singleton.IsServer)
                return;
            if (senderId != NetworkManager.ServerClientId)
            {
                DropTierMessage("OnSyncAllClientRpc", "sender is not the server", senderId, senderId, -1, -1);
                return;
            }

            try
            {
                reader.ReadValueSafe(out short count);
                int skipped = 0;
                for (int i = 0; i < count; i++)
                {
                    reader.ReadValueSafe(out ulong clientId);
                    reader.ReadValueSafe(out byte index);
                    reader.ReadValueSafe(out byte tier);
                    string rejection = TierRejection(index, tier);
                    if (rejection == null)
                    {
                        tiersByClient[(clientId, index)] = tier;
                        continue;
                    }

                    skipped++;
                    Plugin.Log?.LogDebug($"[Y4NGZUpgrades.TierSync] OnSyncAllClientRpc skipped entry: {rejection}; client {clientId}, index {index}, tier {tier}.");
                }

                if (skipped > 0 && LogGate.Once("Y4NGZUpgrades.TierSync.OnSyncAllClientRpc.entries:" + senderId))
                {
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades.TierSync] OnSyncAllClientRpc skipped {skipped} of {count} entries from client {senderId} " +
                        "(index out of range, retired index or tier above the maximum); those peers' upgrade tiers stay at 0 for host-resolved effects; " +
                        "check every peer runs the same Y4NGZUpgrades version.");
                }
            }
            catch (Exception e)
            {
                Plugin.Log?.LogError($"UpgradeTierSync: OnSyncAllClientRpc failed: {e}");
            }
        }

        private static string TierRejection(int index, int tier)
        {
            if (index >= SyncedUpgradeIds.Length)
                return "index out of range";
            if (IsRetiredIndex(index))
                return "retired index";
            return tier > MaxSyncedTier ? "tier above the maximum" : null;
        }

        private static void DropTierMessage(string handler, string check, ulong senderId, ulong clientId, int index, int tier)
        {
            if (!LogGate.Once("Y4NGZUpgrades.TierSync." + handler + "." + check + ":" + senderId + ":" + index))
                return;

            string upgrade = index >= 0 && index < SyncedUpgradeIds.Length ? " (" + SyncedUpgradeIds[index] + ")" : string.Empty;
            Plugin.Log?.LogWarning(
                $"[Y4NGZUpgrades.TierSync] {handler} dropped a tier message: {check}; sender client {senderId}, subject client {clientId}, " +
                $"index {index}{upgrade}, tier {tier}; that peer's upgrade tier is not applied for host-resolved effects this round; " +
                "check every peer runs the same Y4NGZUpgrades version.");
        }
    }

    [HarmonyPatch]
    internal static class UpgradeTierSyncPatch
    {
        [HarmonyPatch(typeof(PlayerControllerB), "ConnectClientToPlayerObject")]
        [HarmonyPostfix]
        private static void AfterConnectClientToPlayerObject()
        {
            try
            {
                UpgradeTierSync.BroadcastLocalTiers();
                UpgradeTierSync.RequestAllFromServer();
            }
            catch (Exception e)
            {
                Plugin.Log?.LogError($"UpgradeTierSyncPatch.AfterConnectClientToPlayerObject: {e}");
            }
        }

        internal static void OnRunReset()
        {
            try
            {
                UpgradeTierSync.ResetForNewCycle();
            }
            catch (Exception e)
            {
                Plugin.Log?.LogError($"UpgradeTierSyncPatch.AfterResetShip: {e}");
            }
        }

        internal static void OnDisconnected()
        {
            try
            {
                UpgradeTierSync.Clear();
            }
            catch (Exception e)
            {
                Plugin.Log?.LogError($"UpgradeTierSyncPatch.AfterDisconnect: {e}");
            }
        }
    }
}
