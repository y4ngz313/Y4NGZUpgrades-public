using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Carries the host's skill-tree settings (Tree, Requires, prices, LGU layout) to every client
    /// in a lobby, so every player's catalog runs on the host's rules. Purchases, tokens and
    /// ranks stay local. The settings only reach memory through
    /// <see cref="UpgradeTreeSettingsSource"/>; nothing here touches a ConfigEntry. The client's
    /// wait and its timing are decided by <see cref="HostRulesClient"/>; this class owns the
    /// messages, the handler registration and the logging.
    ///
    /// <b>Client.</b> Registers the snapshot handler, stops purchases (<c>BeginWaitingForHost</c>)
    /// and asks the host, again every 1.5 s until a snapshot arrives. A host that has not answered
    /// after 12 s runs an older build, so the client falls back to its own settings; a snapshot
    /// that arrives later still wins.
    ///
    /// <b>Leaving.</b> <see cref="Reset"/> runs first in <see cref="HostSaveIdentityPatch.OnDisconnected"/>,
    /// the round hub's Disconnected subscriber, before the save identity switches back: the settings
    /// return to this player's own while the lobby save is still live.
    ///
    /// <b>Host.</b> Answers each request with the settings its own last catalog pass ran on and
    /// sends them to everyone when a catalog pass changes them. It never waits.
    ///
    /// Netcode drops a named message that has no handler, so an older peer ignores both messages.
    /// Wire: <c>int length</c>, then the versioned bytes of <see cref="UpgradeTreeSettings.Encode"/>.
    /// </summary>
    internal static class UpgradeTreeSettingsSync
    {
        private const string MsgRequestServer = "Y4NGZUpgrades.TreeSettings.Request.v1";
        private const string MsgSnapshotClient = "Y4NGZUpgrades.TreeSettings.Snapshot.v1";

        /// <summary>The largest encoded snapshot the host sends and a client reads.</summary>
        private const int MaxSnapshotBytes = 65536;

        // Per messaging-manager instance, so a second lobby re-registers: see NamedMessageLatch.
        private static readonly NamedMessageLatch Latch = new NamedMessageLatch();

        private static readonly HostRulesClient<UpgradeTreeSettings> Client = new HostRulesClient<UpgradeTreeSettings>(
            UpgradeTreeSettingsSource.State, () => Time.unscaledTime, SendRequest,
            "the host sent no skill-tree settings within 12 s (it is probably running an older build).");

        private static bool _subscribed;
        private static readonly HashSet<ulong> LoggedSingleTreeClients = new HashSet<ulong>();

        // The host encodes each settings object once, however many clients ask for it.
        private static UpgradeTreeSettings _encodedFor;
        private static byte[] _encoded;

        /// <summary>
        /// Registers this peer's handler once per messaging manager, that is once per lobby. Every
        /// lobby starts on this player's own settings; a client then waits for the host's. Cheap
        /// once registered, because the per-frame tick calls it.
        /// </summary>
        internal static void RegisterNetworkHandlers()
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null)
                return;

            CustomMessagingManager messages = network.CustomMessagingManager;
            if (messages == null || !Latch.TryArm(messages, network.ShutdownInProgress))
                return;

            LoggedSingleTreeClients.Clear();
            bool server = network.IsServer;
            try
            {
                if (server)
                    messages.RegisterNamedMessageHandler(MsgRequestServer, OnRequestServer);
                else
                    messages.RegisterNamedMessageHandler(MsgSnapshotClient, OnSnapshotClient);
            }
            catch (Exception e)
            {
                Latch.Disarm();
                Plugin.Log?.LogWarning($"[UpgradeTreeSync] handler registration failed: {e.Message}");
                return;
            }

            if (!_subscribed)
            {
                UpgradeTreeSettingsSource.ActiveSettingsChanged += OnActiveSettingsChanged;
                _subscribed = true;
            }

            Plugin.Log?.LogInfo(server
                ? "[UpgradeTreeSync] Hosting: this lobby runs on this player's skill-tree settings."
                : "[UpgradeTreeSync] Joined a lobby: waiting for the host's skill-tree settings.");

            try
            {
                // A missed Disconnect must not carry one lobby's host settings or wait into the next.
                Client.StartLobby(server);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning($"[UpgradeTreeSync] starting the lobby's skill-tree settings failed: {e.Message}");
            }
        }

        /// <summary>
        /// Per frame: registers on a new lobby, resends the request while waiting, and ends a wait
        /// the host never answered. Does nothing else once registered and not waiting.
        /// </summary>
        internal static void Tick()
        {
            RegisterNetworkHandlers();
            if (!Client.Waiting)
                return;

            try
            {
                Client.Tick();
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning($"[UpgradeTreeSync] falling back to this player's settings failed: {e.Message}");
            }
        }

        /// <summary>
        /// The lobby is left: forget the registration and the wait, back to own settings. Called
        /// only by the Disconnect postfix, which runs it before the save identity switches back.
        /// </summary>
        internal static void Reset()
        {
            Latch.Disarm();
            LoggedSingleTreeClients.Clear();
            Client.Leave();
        }

        // HostRulesClient decides when; this only checks the network and sends.
        private static void SendRequest()
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || network.IsServer || !network.IsConnectedClient)
                return;

            CustomMessagingManager messages = network.CustomMessagingManager;
            if (messages == null)
                return;

            try
            {
                using var writer = new FastBufferWriter(0, Allocator.Temp);
                messages.SendNamedMessage(
                    MsgRequestServer, NetworkManager.ServerClientId, writer,
                    NetworkDelivery.ReliableFragmentedSequenced);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning($"[UpgradeTreeSync] skill-tree settings request failed: {e.Message}");
            }
        }

        private static void OnRequestServer(ulong senderId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer)
                return;

            if (UpgradeTreeSettingsSource.Active?.Layout == Gui.LguUpgradeLayout.SingleTree
                && LoggedSingleTreeClients.Add(senderId))
                Plugin.Log?.LogInfo($"[UpgradeTreeSync] Sending layout SingleTree and wire v1 settings to client {senderId}; client version is unknown.");
            SendSnapshot(network, senderId, toAll: false);
        }

        // Raised at the end of every catalog pass whose settings changed. On a client that is the
        // host's snapshot landing, so only a listening host sends anything.
        private static void OnActiveSettingsChanged()
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer || !network.IsListening || network.ShutdownInProgress)
                return;

            Plugin.Log?.LogInfo("[UpgradeTreeSync] This host's skill-tree settings changed; sending them to the lobby.");
            SendSnapshot(network, 0uL, toAll: true);
        }

        private static void SendSnapshot(NetworkManager network, ulong clientId, bool toAll)
        {
            CustomMessagingManager messages = network.CustomMessagingManager;
            UpgradeTreeSettings active = UpgradeTreeSettingsSource.Active;
            if (messages == null || active == null)
                return;

            try
            {
                byte[] bytes = EncodedSnapshot(active);
                if (bytes == null)
                    return;

                using var writer = new FastBufferWriter(sizeof(int) + bytes.Length, Allocator.Temp);
                writer.WriteValueSafe(bytes.Length);
                writer.WriteBytesSafe(bytes, bytes.Length);
                if (toAll)
                {
                    messages.SendNamedMessageToAll(
                        MsgSnapshotClient, writer, NetworkDelivery.ReliableFragmentedSequenced);
                }
                else
                {
                    messages.SendNamedMessage(
                        MsgSnapshotClient, clientId, writer, NetworkDelivery.ReliableFragmentedSequenced);
                }
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning($"[UpgradeTreeSync] sending the skill-tree settings failed: {e.Message}");
            }
        }

        /// <summary>The encoded form of <paramref name="active"/>, or null when it is over the size limit.</summary>
        private static byte[] EncodedSnapshot(UpgradeTreeSettings active)
        {
            if (!ReferenceEquals(_encodedFor, active))
            {
                byte[] encoded = active.Encode();
                _encoded = encoded;
                _encodedFor = active;
                if (encoded.Length > MaxSnapshotBytes)
                {
                    Plugin.Log?.LogWarning(
                        $"[UpgradeTreeSync] This host's skill-tree settings encode to {encoded.Length} bytes, over the "
                        + $"{MaxSnapshotBytes}-byte limit; clients will use their own settings.");
                }
            }

            return _encoded.Length > MaxSnapshotBytes ? null : _encoded;
        }

        private static void OnSnapshotClient(ulong senderId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || network.IsServer || senderId != NetworkManager.ServerClientId)
                return;

            if (!TryReadPayload(reader, out byte[] data, out string problem)
                || !UpgradeTreeSettings.TryDecode(data, out UpgradeTreeSettings settings, out problem))
            {
                try
                {
                    Client.SnapshotUnreadable($"the host's skill-tree settings could not be read ({problem}).");
                }
                catch (Exception e)
                {
                    Plugin.Log?.LogWarning($"[UpgradeTreeSync] falling back to this player's settings failed: {e.Message}");
                }
                return;
            }

            try
            {
                // A resent request or a repeated broadcast brings the same settings again; the
                // source ignores those, so only a real change is logged.
                if (Client.SnapshotArrived(settings))
                {
                    Plugin.Log?.LogInfo(
                        $"[UpgradeTreeSync] Using the host's skill-tree settings in this lobby "
                        + $"({settings.Rows.Count} upgrades, LGU layout {settings.Layout}).");
                }
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning($"[UpgradeTreeSync] applying the host's skill-tree settings failed: {e.Message}");
            }
        }

        private static bool TryReadPayload(FastBufferReader reader, out byte[] data, out string problem)
        {
            data = null;
            problem = null;
            try
            {
                reader.ReadValueSafe(out int length);
                if (length <= 0 || length > MaxSnapshotBytes || length > reader.Length - reader.Position)
                {
                    problem = $"the message declares {length} bytes";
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
    }

    [HarmonyPatch]
    internal static class UpgradeTreeSettingsSyncPatch
    {
        /// <summary>
        /// Runs on every peer: the host registers its responder before any client can join, and a
        /// client registers, starts waiting and sends its first request.
        /// </summary>
        [HarmonyPatch(typeof(PlayerControllerB), "ConnectClientToPlayerObject")]
        [HarmonyPostfix]
        private static void AfterConnectClientToPlayerObject()
        {
            try
            {
                UpgradeTreeSettingsSync.RegisterNetworkHandlers();
            }
            catch (Exception e)
            {
                Plugin.Log?.LogError($"[UpgradeTreeSync] AfterConnectClientToPlayerObject: {e}");
            }
        }

        [HarmonyPatch(typeof(StartOfRound), "Update")]
        [HarmonyPostfix]
        private static void AfterStartOfRoundUpdate()
        {
            UpgradeTreeSettingsSync.Tick();
        }
    }
}
