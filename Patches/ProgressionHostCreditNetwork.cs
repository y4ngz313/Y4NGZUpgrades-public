using System;
using GameNetcodeStuff;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// Tells one client that a hit the host applied, or a mainframe hack the host completed, was
    /// theirs. The client feeds the same ledgers as for its own hit or hack, so kill XP, the
    /// Employee File kill count and mainframe-hack XP are paid on that client's machine. Every
    /// credit carries the shared host-issued round epoch; a credit from another round is dropped.
    /// The decisions live in <see cref="ProgressionHostCreditRules"/>.
    /// </summary>
    internal static class ProgressionHostCreditNetwork
    {
        private const string CreditMessage = "Y4NGZProgression.HostCredit.v1";

        private static readonly ProgressionHostCreditRules.HitDebounce Debounce =
            new ProgressionHostCreditRules.HitDebounce();

        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            network.CustomMessagingManager.RegisterNamedMessageHandler(CreditMessage, OnCredit);
        }

        internal static void OnRoundStarted()
        {
            Debounce.Clear();
        }

        internal static void OnDisconnected()
        {
            Debounce.Clear();
        }

        /// <summary>From every hit postfix: on the host, credits a remote attacker for a hit it applied.</summary>
        internal static void CreditEnemyHit(EnemyAI enemy, PlayerControllerB playerWhoHit)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (enemy == null || network == null)
                return;

            // ConnectedClients is server-only, so a client never reads it.
            bool isServer = network.IsServer;
            bool attackerPresent = playerWhoHit != null;
            ulong attacker = attackerPresent ? playerWhoHit.actualClientId : 0UL;
            if (!ProgressionHostCreditRules.ShouldCreditRemoteAttacker(
                    isServer,
                    attackerPresent,
                    attacker,
                    network.LocalClientId,
                    isServer && attackerPresent && network.ConnectedClients.ContainsKey(attacker))
                || !enemy.IsSpawned
                || !Debounce.TryPass(attacker, enemy.NetworkObjectId, Time.time))
            {
                return;
            }

            Send(network, attacker, ProgressionHostCreditRules.EnemyHitKind, enemy.NetworkObjectId);
        }

        /// <summary>Host only: pays a mainframe hack the host completed for <paramref name="hackerClientId"/>.</summary>
        internal static void CreditMainframeHack(Component mainframe, ulong hackerClientId)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (mainframe == null || network == null || !network.IsServer)
                return;

            switch (ProgressionHostCreditRules.PickMainframeCredit(
                        hackerClientId,
                        network.LocalClientId,
                        network.ConnectedClients.ContainsKey(hackerClientId)))
            {
                case ProgressionHostCreditRules.MainframeCredit.HostInPlace:
                    ProgressionManager.RecordMainframeHacked(mainframe);
                    return;
                case ProgressionHostCreditRules.MainframeCredit.RemoteHacker:
                    if (mainframe is NetworkBehaviour behaviour && behaviour.IsSpawned)
                        Send(network, hackerClientId, ProgressionHostCreditRules.MainframeHackKind, behaviour.NetworkObjectId);
                    return;
                default:
                    ProgressionManager.LogDebug($"Mainframe hack by client {hackerClientId} pays nobody: that client is not connected.");
                    return;
            }
        }

        private static void Send(NetworkManager network, ulong clientId, byte kind, ulong networkObjectId)
        {
            if (!CctvEmployeeStatisticsNetwork.TryGetRoundEpoch(out ulong epoch, out ulong levelToken))
            {
                ProgressionManager.LogDebug($"Host credit kind {kind} for client {clientId} dropped: no round epoch yet.");
                return;
            }

            CustomMessagingManager messaging = network.CustomMessagingManager;
            if (messaging == null)
                return;

            try
            {
                using (var writer = new FastBufferWriter(ProgressionHostCreditRules.PayloadBytes, Allocator.Temp))
                {
                    writer.WriteValueSafe(kind);
                    writer.WriteValueSafe(epoch);
                    writer.WriteValueSafe(levelToken);
                    writer.WriteValueSafe(networkObjectId);
                    messaging.SendNamedMessage(CreditMessage, clientId, writer, NetworkDelivery.ReliableSequenced);
                }
            }
            catch (Exception ex)
            {
                WarnThrew("Sending", ex);
            }
        }

        private static void OnCredit(ulong senderClientId, FastBufferReader reader)
        {
            try
            {
                NetworkManager network = NetworkManager.Singleton;
                bool complete = reader.TryBeginRead(ProgressionHostCreditRules.PayloadBytes);
                byte kind = 0;
                ulong epoch = 0, levelToken = 0, objectId = 0;
                if (complete)
                {
                    reader.ReadValue(out kind);
                    reader.ReadValue(out epoch);
                    reader.ReadValue(out levelToken);
                    reader.ReadValue(out objectId);
                }

                Component target = complete ? ResolveTarget(network, kind, objectId) : null;
                ProgressionHostCreditRules.Receipt receipt = ProgressionHostCreditRules.ClassifyReceipt(
                    senderClientId,
                    NetworkManager.ServerClientId,
                    network == null || network.IsServer,
                    complete,
                    kind,
                    complete && CctvEmployeeStatisticsNetwork.IsCurrentRoundEpoch(epoch, levelToken),
                    target != null);
                if (receipt != ProgressionHostCreditRules.Receipt.Accept)
                {
                    ProgressionManager.LogDebug($"Host credit kind {kind} for object {objectId} from client {senderClientId} dropped: {receipt}.");
                    return;
                }

                if (kind == ProgressionHostCreditRules.MainframeHackKind)
                {
                    ProgressionManager.RecordMainframeHacked(target);
                    return;
                }

                EnemyAI enemy = (EnemyAI)target;
                PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController
                    ?? StartOfRound.Instance?.localPlayerController;
                ProgressionManager.RecordEnemyHit(enemy, local);
                EmployeeStatistics.RecordEnemyHit(enemy, local);
            }
            catch (Exception ex)
            {
                WarnThrew("Applying", ex);
            }
        }

        /// <summary>The spawned object's <c>EnemyAI</c> or <c>MainframeSupport</c>, or null.</summary>
        private static Component ResolveTarget(NetworkManager network, byte kind, ulong objectId)
        {
            if (network == null
                || network.SpawnManager == null
                || !network.SpawnManager.SpawnedObjects.TryGetValue(objectId, out NetworkObject spawned)
                || spawned == null)
            {
                return null;
            }

            if (kind == ProgressionHostCreditRules.EnemyHitKind)
                return spawned.GetComponentInChildren<EnemyAI>();

            Type mainframeType = ProgressionPatches.LethalCctvMainframe.SupportType;
            return kind == ProgressionHostCreditRules.MainframeHackKind && mainframeType != null
                ? spawned.GetComponentInChildren(mainframeType)
                : null;
        }

        private static void WarnThrew(string stage, Exception ex)
        {
            if (LogGate.Once("Y4NGZUpgrades.Progression.hostCredit:" + stage, LogScope.Round))
            {
                Plugin.Log?.LogWarning(
                    $"[Y4NGZUpgrades.Progression] {stage} a host credit threw {ex.GetType().Name}: {ex.Message}; " +
                    "that kill or mainframe hack pays no XP; turn on Progression Debug Logging for the exception.");
            }

            ProgressionManager.LogDebug("Host credit exception: " + ex);
        }
    }
}
