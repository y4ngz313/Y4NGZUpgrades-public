using System;
using System.Collections.Generic;
using HarmonyLib;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using Y4NGZUpgrades.Config;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// Carries the host's [XP Sources] values to each client that asks, so XP in a lobby is priced by
    /// the host's table. XP is still paid and saved on each player's PC, and [Progression] stays each
    /// player's own. The values reach memory only through <see cref="HostXpTable"/>; nothing here
    /// touches a ConfigEntry. The client's wait and its timing are decided by
    /// <see cref="HostRulesClient{TSnapshot}"/>, the host's send limit by <see cref="HostRulesAnswers"/>;
    /// this class owns the messages, the sends and the receipts.
    ///
    /// <b>Client.</b> Asks at once and every 1.5 s until a table arrives, pricing XP with its own values
    /// meanwhile. No answer within 12 s, or a table that cannot be read, leaves it on its own values; a
    /// later table still wins. A client with progression off never asks.
    ///
    /// <b>Host.</b> Answers each request with its table, encoded once per change of its own values, and
    /// resends the newest table to every client that asked when those values change; at most one send
    /// per client per second. It never waits.
    ///
    /// Netcode drops a named message that has no handler, so an older peer ignores both messages.
    /// Wire: <c>int length</c>, then the bytes of <see cref="HostXpTable.Encode"/>, sent to one client.
    /// </summary>
    internal static class HostXpTableNetwork
    {
        private const string RequestMessage = "Y4NGZUpgrades.XpTable.Request.v1";
        private const string SnapshotMessage = "Y4NGZUpgrades.XpTable.Snapshot.v1";

        private static readonly HostRulesClient<HostXpValues> Client = new HostRulesClient<HostXpValues>(
            Plugin.ProgressionConfig.HostXp, () => Time.unscaledTime, SendRequest,
            "the host sent no XP settings within 12 s (it is probably running an older build).");

        private static readonly HostRulesAnswers Answers = new HostRulesAnswers(() => Time.unscaledTime);

        // Reused by every resend batch.
        private static readonly List<ulong> Due = new List<ulong>();

        // The host's encoded table and the own-value revision it was encoded at; null until a client asks.
        private static byte[] _encoded;
        private static int _encodedRevision;
        private static bool _overCapWarned;

        /// <summary>
        /// Starts the lobby clean, so a missed Disconnect carries no host values, wait, asker or cached
        /// table into it, then registers this peer's handler on the lobby's messaging manager. A client
        /// with progression on waits for the host's table and asks at once, a few instructions before its
        /// handler exists; the answer cannot arrive earlier. If registering throws, the client falls back
        /// to its own values after 12 s.
        /// </summary>
        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            bool server = network.IsServer;
            Answers.Clear();
            _encoded = null;
            _encodedRevision = 0;
            _overCapWarned = false;
            bool waits = HostXpTable.WaitsForHost(server, Plugin.ProgressionConfig.Enabled.Value);
            if (server)
                Plugin.Log?.LogInfo("[Y4NGZUpgrades.XpTable] Hosting: this lobby's XP is priced by this player's [XP Sources] settings.");
            else if (waits)
                Plugin.Log?.LogInfo("[Y4NGZUpgrades.XpTable] Joined a lobby: waiting for the host's XP settings; XP is priced by this player's own [XP Sources] settings until they arrive.");
            Client.StartLobby(!waits);

            if (server)
                network.CustomMessagingManager.RegisterNamedMessageHandler(RequestMessage, OnRequest);
            else
                network.CustomMessagingManager.RegisterNamedMessageHandler(SnapshotMessage, OnSnapshot);
        }

        /// <summary>
        /// Per frame: a waiting client resends its request and ends a wait the host never answered; a
        /// host re-encodes its table once after its own values changed and resends it to the clients that
        /// are owed it. Idle once nothing waits and no client asked.
        /// </summary>
        internal static void Tick()
        {
            try
            {
                if (Client.Waiting)
                    Client.Tick();
                if (_encoded == null)
                    return;
                if (Plugin.ProgressionConfig.HostXp.OwnRevision != _encodedRevision)
                    CurrentTable();
                if (Answers.AnyOwed)
                    ResendOwed();
            }
            catch (Exception e)
            {
                WarnThrew("The XP settings tick", "the host's XP settings may not reach a client or a client may keep waiting this round", e);
            }
        }

        /// <summary>The lobby was left: no wait, this player's own values, no askers and no cached table. Never throws.</summary>
        internal static void OnDisconnected()
        {
            try
            {
                Answers.Clear();
                _encoded = null;
                Client.Leave();
                if (Plugin.LguIntegrationActive && LguUpgradeBridge.IsInstalled)
                    Y4NGZUpgradeCatalog.RegisterDefaults();
            }
            catch (Exception e)
            {
                WarnThrew("Returning to this player's XP settings on leaving", "XP may stay priced by the last host's settings until the next lobby starts", e);
            }
        }

        // HostRulesClient decides when; this only checks the network and sends.
        private static void SendRequest()
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || network.IsServer || !network.IsConnectedClient || network.ShutdownInProgress)
                return;

            CustomMessagingManager messages = network.CustomMessagingManager;
            if (messages == null)
                return;

            try
            {
                using var writer = new FastBufferWriter(0, Allocator.Temp);
                messages.SendNamedMessage(
                    RequestMessage, NetworkManager.ServerClientId, writer, NetworkDelivery.ReliableFragmentedSequenced);
            }
            catch (Exception e)
            {
                WarnThrew("Asking the host for its XP settings", "this player prices XP with its own settings if no answer arrives", e);
            }
        }

        private static void OnRequest(ulong senderId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer || network.ShutdownInProgress)
                return;

            try
            {
                byte[] bytes = CurrentTable();
                if (Answers.TryAnswer(senderId) && bytes != null && network.CustomMessagingManager != null)
                    SendTable(network.CustomMessagingManager, senderId, bytes);
            }
            catch (Exception e)
            {
                WarnThrew("Answering client " + senderId + "'s XP settings request", "that client prices XP with its own settings", e);
            }
        }

        /// <summary>
        /// The newest encoding of this host's table, encoded again only after its own values changed; a
        /// change of the bytes owes every client that asked the new table. Null over the size limit.
        /// </summary>
        private static byte[] CurrentTable()
        {
            HostXpTable table = Plugin.ProgressionConfig.HostXp;
            if (_encoded == null || table.OwnRevision != _encodedRevision)
            {
                byte[] encoded = table.Encode();
                _encodedRevision = table.OwnRevision;
                if (_encoded != null && !encoded.AsSpan().SequenceEqual(_encoded))
                    Answers.OweAll();
                _encoded = encoded;
            }

            if (_encoded.Length <= HostXpTable.MaxBytes)
                return _encoded;

            if (!_overCapWarned)
            {
                _overCapWarned = true;
                Plugin.Log?.LogWarning(
                    "[Y4NGZUpgrades.XpTable] This host's XP settings encode to " + _encoded.Length + " bytes, over the "
                    + HostXpTable.MaxBytes + "-byte limit; clients price XP with their own settings; check the [XP Sources] section for oversized keys.");
            }
            return null;
        }

        private static void ResendOwed()
        {
            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messages = network != null ? network.CustomMessagingManager : null;
            if (messages == null || !network.IsServer || network.ShutdownInProgress)
                return;

            byte[] bytes = CurrentTable();
            if (bytes == null)
                return;

            Due.Clear();
            Answers.TakeDue(Due);
            int sent = 0;
            foreach (ulong clientId in Due)
            {
                if (!network.ConnectedClients.ContainsKey(clientId))
                {
                    Answers.Forget(clientId);
                    continue;
                }

                SendTable(messages, clientId, bytes);
                sent++;
            }

            Due.Clear();
            if (sent > 0)
                ProgressionManager.LogDebug("[Y4NGZUpgrades.XpTable] Sent this host's changed XP settings to " + sent + " client(s).");
        }

        private static void SendTable(CustomMessagingManager messages, ulong clientId, byte[] bytes)
        {
            try
            {
                using var writer = new FastBufferWriter(sizeof(int) + bytes.Length, Allocator.Temp);
                writer.WriteValueSafe(bytes.Length);
                writer.WriteBytesSafe(bytes, bytes.Length);
                messages.SendNamedMessage(SnapshotMessage, clientId, writer, NetworkDelivery.ReliableFragmentedSequenced);
            }
            catch (Exception e)
            {
                WarnThrew("Sending this host's XP settings to client " + clientId, "that client prices XP with its own settings", e);
            }
        }

        private static void OnSnapshot(ulong senderId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || network.IsServer || network.ShutdownInProgress
                || senderId != NetworkManager.ServerClientId)
            {
                return;
            }

            try
            {
                if (!TryReadFrame(reader, out byte[] data, out string problem)
                    || !HostXpValues.TryDecode(data, out HostXpValues values, out problem))
                {
                    Client.SnapshotUnreadable("the host's XP settings could not be read (" + problem + ").");
                    return;
                }

                // The table logs what it applied; the same table again changes and logs nothing.
                if (Client.SnapshotArrived(values) && Plugin.LguIntegrationActive && LguUpgradeBridge.IsInstalled)
                    Y4NGZUpgradeCatalog.RegisterDefaults();
            }
            catch (Exception e)
            {
                WarnThrew("Applying the host's XP settings", "this player keeps the XP settings it had", e);
            }
        }

        private static bool TryReadFrame(FastBufferReader reader, out byte[] data, out string problem)
        {
            data = null;
            problem = null;
            try
            {
                reader.ReadValueSafe(out int length);
                if (length <= 0 || length > HostXpTable.MaxBytes || length > reader.Length - reader.Position)
                {
                    problem = "the message declares " + length + " bytes";
                    return false;
                }

                data = new byte[length];
                reader.ReadBytesSafe(ref data, length);
                return true;
            }
            catch (Exception e)
            {
                problem = e.Message;
                return false;
            }
        }

        private static void WarnThrew(string stage, string effect, Exception e)
        {
            if (LogGate.Once("Y4NGZUpgrades.XpTable:" + stage))
            {
                Plugin.Log?.LogWarning(
                    "[Y4NGZUpgrades.XpTable] " + stage + " threw " + e.GetType().Name + ": " + e.Message + "; " + effect
                    + "; turn on Progression Debug Logging for the exception.");
            }

            if (Plugin.ProgressionConfig?.DebugLogging?.Value == true)
                ProgressionManager.LogDebug("XP settings exception: " + e);
        }
    }

    [HarmonyPatch]
    internal static class HostXpTableNetworkPatch
    {
        /// <summary>Runs whether the local player is alive, dead, spectating or not yet spawned.</summary>
        [HarmonyPatch(typeof(StartOfRound), "Update")]
        [HarmonyPostfix]
        private static void AfterStartOfRoundUpdate()
        {
            HostXpTableNetwork.Tick();
        }
    }
}
