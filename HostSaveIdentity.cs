using System;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using Y4NGZUpgrades.Gui;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Scopes every Y4NGZUpgrades persistent store to the HOST's save identity while joined to a
    /// remote lobby.
    ///
    /// <b>Why.</b> Every store (progression, upgrade tiers, PLAYER LEVEL unlocks, EmployeeFile
    /// statistics, ammo reserve) resolves its key through <see cref="SaveKey"/>, which reads the
    /// LOCAL machine's <c>currentSaveFileName</c> and its identity GUID. Without a host scope a
    /// joining client would load its own last-used save whatever host save is running, so a host
    /// starting a fresh file would see clients arrive with their own ranks and upgrade trees.
    ///
    /// <b>Mechanism.</b> The host transmits its save identity GUID over a named-message channel
    /// modeled on <see cref="Patches.UpgradeTierSync"/>. Clients then persist under
    /// <c>HOST#&lt;hostGuid&gt;</c> instead of their own <c>LCSaveFileN#&lt;ownGuid&gt;</c>. A fresh
    /// host save produces a new GUID, so clients find no stored state and start fresh; rejoining an
    /// old host save restores that host's state. Hosting and solo play are untouched.
    ///
    /// <b>The client's own identity-keyed state is never read, written, or deleted while joined.</b>
    /// </summary>
    internal static class HostSaveIdentity
    {
        /// <summary>
        /// The identity reply's delivery. The crew-run snapshot shares it, so a snapshot sent just
        /// before a reply arrives first.
        /// </summary>
        internal const NetworkDelivery IdentityDelivery = NetworkDelivery.ReliableFragmentedSequenced;

        private static readonly HostSaveHandshakeState Handshake = new HostSaveHandshakeState();

        private static string hostIdentity;
        private static string hostSaveKey;
        private static bool resolving;
        private static bool mutatingStores;

        // - Public API -

        internal static string CurrentHostSaveKey => hostSaveKey;

        /// <summary>
        /// Decides which save scope the local machine should persist under right now.
        /// Called from <see cref="SaveKey"/> on every key resolution, so it must stay cheap.
        /// </summary>
        internal static HostSaveScope Resolve(out string key)
        {
            key = null;

            // Re-entrancy. Two paths come back through SaveKey while we are mid-decision:
            //  - TryGetLocalHostIdentity asks SaveKey for the host's own key.
            //  - Flushing/re-pointing the stores makes each of them ask for a key.
            // Both must observe the fields exactly as they stand right now and must not re-run any
            // request, fallback, or clear logic - otherwise ClearIdentity recurses into itself.
            if (resolving || mutatingStores)
            {
                if (hostSaveKey == null)
                    return HostSaveScope.UseLocalSave;

                key = hostSaveKey;
                return HostSaveScope.UseHostKey;
            }

            if (!IsJoinedRemoteClient())
            {
                // A missed Disconnect: the save switches back here while the skill-tree settings
                // may still be the host's until the next lobby resets them.
                // LguPerkGrantRules.SettingsMatchSave refuses a perk grant on that pair.
                if (hostSaveKey != null || hostIdentity != null)
                    ClearIdentity("no longer joined to a remote host");
                else if (Handshake.GraceExpiresAt > 0f || Handshake.RequestAttempts > 0)
                    Handshake.Reset();
                return HostSaveScope.UseLocalSave;
            }

            if (hostSaveKey != null)
            {
                if (Handshake.ReverifyRequested
                    && Handshake.ConsumeReverifyIfReady(IsClientReadyToExchange(out NetworkManager reverifyNetwork)))
                {
                    SendIdentityRequest(reverifyNetwork);
                }

                key = hostSaveKey;
                return HostSaveScope.UseHostKey;
            }

            bool readyToExchange = IsClientReadyToExchange(out NetworkManager networkManager);
            HostSaveScope scope = Handshake.EvaluatePending(
                Time.unscaledTime,
                readyToExchange,
                out bool shouldSendRequest,
                out bool shouldTriggerFallback);

            if (shouldSendRequest)
                SendIdentityRequest(networkManager);

            // A host that has answered at least once is running this channel: keep waiting for a
            // real identity rather than writing host-session progress into the client's own save.
            if (shouldTriggerFallback)
            {
                Plugin.Log?.LogWarning(
                    "[HostSaveIdentity] Host never sent a save identity; falling back to this " +
                    "client's own save scope (host is probably running an older build).");

                // The fallback is a store-scope change like any other. Without this
                // the stores stay pointed at nothing - StartOfRound.Start already tried and
                // failed - and every upgrade reads level 0 for the whole lobby. The latch makes
                // the re-entrant SaveKey calls the re-point makes observe the decision above.
                mutatingStores = true;
                try
                {
                    RepointLiveStores();
                }
                finally
                {
                    mutatingStores = false;
                }
            }

            return scope;
        }

        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            // A fresh CustomMessagingManager means a new lobby session; drop any stale wait or
            // left-over host key from a missed Disconnect before arming this lobby's handlers.
            if (hostSaveKey != null || hostIdentity != null)
                ClearIdentity("new lobby messaging manager");
            else
                Handshake.Reset();

            CustomMessagingManager mgr = network.CustomMessagingManager;
            if (network.IsServer)
                mgr.RegisterNamedMessageHandler(SaveIdentityNames.HostSaveRequestMessage, OnRequestIdentityServerRpc);
            else
                mgr.RegisterNamedMessageHandler(SaveIdentityNames.HostSaveIdentityMessage, OnIdentityClientRpc);

            Plugin.Log?.LogInfo("[HostSaveIdentity] network handlers registered.");
        }

        internal static void RequestIdentityFromHost()
        {
            if (!IsJoinedRemoteClient())
                return;

            if (hostSaveKey != null)
                Handshake.RequestReverify();
            else
                Handshake.ForceNextRequestDue();

            Resolve(out _);
        }

        internal static void BroadcastIdentityToClients()
        {
            NetworkManager networkManager = NetworkManager.Singleton;
            if (networkManager == null
                || !networkManager.IsServer
                || !networkManager.IsListening
                || networkManager.ShutdownInProgress)
            {
                return;
            }

            NamedMessageSetup.EnsureRegistered();
            foreach (ulong clientId in networkManager.ConnectedClientsIds)
            {
                if (clientId != NetworkManager.ServerClientId)
                    SendIdentityToClient(networkManager, clientId);
            }
        }

        internal static void PushIdentityToJoiningClient(ulong clientId)
        {
            NetworkManager networkManager = NetworkManager.Singleton;
            if (networkManager == null
                || !networkManager.IsServer
                || !networkManager.IsListening
                || networkManager.ShutdownInProgress
                || clientId == NetworkManager.ServerClientId)
            {
                return;
            }

            NamedMessageSetup.EnsureRegistered();
            SendIdentityToClient(networkManager, clientId);
        }

        internal static void Clear()
        {
            ClearIdentity("disconnected");
        }

        /// <summary>
        /// Drives the request retry while nothing else is asking <see cref="SaveKey"/> for a key.
        /// </summary>
        internal static void Tick()
        {
            Resolve(out _);
        }

        /// <summary>
        /// Re-points every live store at the current save after its data was reset in place, with the
        /// same re-entrancy latch as an identity change.
        /// </summary>
        internal static void ReloadLiveStores()
        {
            mutatingStores = true;
            try
            {
                RepointLiveStores();
            }
            finally
            {
                mutatingStores = false;
            }
        }

        // - Private -

        private static bool IsJoinedRemoteClient()
        {
            NetworkManager networkManager = NetworkManager.Singleton;
            return networkManager != null
                   && HostSaveHandshakeState.IsJoinedRemoteClient(
                       hasNetwork: true,
                       isListening: networkManager.IsListening,
                       shutdownInProgress: networkManager.ShutdownInProgress,
                       isClient: networkManager.IsClient,
                       isServer: networkManager.IsServer);
        }

        private static bool IsClientReadyToExchange(out NetworkManager networkManager)
        {
            networkManager = NetworkManager.Singleton;
            if (networkManager == null
                || !networkManager.IsListening
                || networkManager.ShutdownInProgress
                || networkManager.IsServer
                || !networkManager.IsConnectedClient
                || networkManager.CustomMessagingManager == null)
            {
                return false;
            }

            // Never transmit a request before this client's reply and crew-run handlers exist on
            // the live CustomMessagingManager; otherwise Netcode drops the host's immediate reply.
            return NamedMessageSetup.EnsureRegistered();
        }

        private static void SendIdentityRequest(NetworkManager networkManager)
        {
            CustomMessagingManager mgr = networkManager?.CustomMessagingManager;
            if (mgr == null || networkManager.IsServer || !networkManager.IsConnectedClient || networkManager.ShutdownInProgress)
                return;

            try
            {
                using var writer = new FastBufferWriter(1, Allocator.Temp);
                mgr.SendNamedMessage(
                    SaveIdentityNames.HostSaveRequestMessage, NetworkManager.ServerClientId, writer,
                    NetworkDelivery.ReliableFragmentedSequenced);
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.HostSaveIdentity.request", LogScope.Round))
                    Plugin.Log?.LogWarning($"[HostSaveIdentity] identity request failed: {e.Message}");
            }
        }

        private static void OnRequestIdentityServerRpc(ulong senderId, FastBufferReader reader)
        {
            NetworkManager networkManager = NetworkManager.Singleton;
            if (networkManager == null || !networkManager.IsServer || networkManager.ShutdownInProgress)
                return;

            SendIdentityToClient(networkManager, senderId);
        }

        private static void SendIdentityToClient(NetworkManager networkManager, ulong targetClientId)
        {
            CustomMessagingManager messages = networkManager?.CustomMessagingManager;
            if (messages == null || !networkManager.IsServer || networkManager.ShutdownInProgress)
                return;

            try
            {
                // Always answer, even with an empty identity: the reply itself tells the client that
                // this host speaks the channel, which keeps it from falling back to its own save
                // while a brand-new host file has yet to be written to disk.
                string identity = TryGetLocalHostIdentity(out string resolved) ? resolved : string.Empty;

                // The crew run goes first, on the same delivery, so the client holds it before this
                // reply applies the identity. It catches its own failures, so this reply always goes.
                if (identity.Length > 0)
                    Patches.CrewRunNetwork.SendSnapshotTo(targetClientId, identity);

                using var writer = new FastBufferWriter(128, Allocator.Temp);
                writer.WriteValueSafe(new FixedString64Bytes(identity));
                messages.SendNamedMessage(
                    SaveIdentityNames.HostSaveIdentityMessage, targetClientId, writer,
                    IdentityDelivery);
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.HostSaveIdentity.reply:" + targetClientId, LogScope.Round))
                    Plugin.Log?.LogWarning($"[HostSaveIdentity] SendIdentityToClient failed: {e}");
            }
        }

        private static void OnIdentityClientRpc(ulong senderId, FastBufferReader reader)
        {
            NetworkManager networkManager = NetworkManager.Singleton;
            if (networkManager == null
                || networkManager.IsServer
                || networkManager.ShutdownInProgress
                || senderId != NetworkManager.ServerClientId)
            {
                return;
            }

            try
            {
                reader.ReadValueSafe(out FixedString64Bytes payload);
                Handshake.MarkHostSpokeProtocol();

                string identity = payload.ToString()?.Trim();
                if (string.IsNullOrEmpty(identity))
                {
                    // Host has no save identity yet (fresh file not written). Keep retrying; one
                    // Warning per round once the host has had NoReplyGraceSeconds to produce one.
                    if (Handshake.GraceExpiresAt > 0f
                        && Time.unscaledTime >= Handshake.GraceExpiresAt
                        && LogGate.Once("Y4NGZUpgrades.HostSaveIdentity.empty:" + senderId, LogScope.Round))
                    {
                        Plugin.Log?.LogWarning(
                            $"[Y4NGZUpgrades.HostSaveIdentity] Host (client {senderId}) still answers with an empty save identity after {HostSaveHandshakeState.NoReplyGraceSeconds}s; " +
                            "this client keeps asking and keeps its stores unpointed rather than falling back to its own save, " +
                            "so per-save progression and upgrades stay unloaded; check that the host has a save loaded and runs a current build.");
                    }
                    else
                    {
                        Plugin.Log?.LogDebug($"[Y4NGZUpgrades.HostSaveIdentity] Host (client {senderId}) has no save identity yet; asking again.");
                    }

                    return;
                }

                if (!Guid.TryParseExact(identity, "N", out _))
                {
                    if (LogGate.Once("Y4NGZUpgrades.HostSaveIdentity.malformed:" + senderId, LogScope.Round))
                    {
                        Plugin.Log?.LogWarning(
                            $"[HostSaveIdentity] Ignoring malformed host identity '{identity}'.");
                    }

                    return;
                }

                ApplyIdentity(identity);
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.HostSaveIdentity.clientRpc:" + senderId, LogScope.Round))
                    Plugin.Log?.LogWarning($"[HostSaveIdentity] OnIdentityClientRpc failed: {e}");
            }
        }

        private static void ApplyIdentity(string identity)
        {
            if (string.Equals(hostIdentity, identity, StringComparison.OrdinalIgnoreCase))
                return;

            // The crew run stashed for this host save is checked before the latch, so any store that
            // asks for a key during a reset sees no key yet (or the previous host's, never this one),
            // and before the re-point, so no store has loaded this host save.
            Patches.CrewRunNetwork.CheckBeforeApply(identity);

            mutatingStores = true;
            try
            {
                if (hostIdentity != null)
                {
                    // The host's identity changed mid-lobby (a modded host that recreates its save).
                    // Flush what is still live under the OLD host key before re-pointing; nothing is
                    // deleted, so the old rows survive a later rejoin of that same host save.
                    FlushLiveStores();
                    Plugin.Log?.LogInfo(
                        $"[HostSaveIdentity] joined-host identity changed {hostIdentity} -> {identity}; " +
                        "swapping store scope (previous host state retained on disk).");
                }

                hostIdentity = identity;
                hostSaveKey = SaveIdentityNames.HostKeyPrefix + identity;
                Handshake.MarkIdentityApplied();

                Plugin.Log?.LogInfo(
                    $"[HostSaveIdentity] joined-host identity={identity}, store={hostSaveKey}");

                // Re-point every cached store immediately so the first read after the handoff already
                // sees host-scoped state instead of an empty Pending snapshot.
                RepointLiveStores();
            }
            finally
            {
                mutatingStores = false;
            }
        }

        private static void ClearIdentity(string reason)
        {
            mutatingStores = true;
            try
            {
                if (hostIdentity != null)
                {
                    // Runs while hostSaveKey is still set, so this writes host-session state back
                    // under the HOST key rather than leaking it into the local save.
                    FlushLiveStores();
                    Plugin.Log?.LogInfo(
                        $"[HostSaveIdentity] releasing joined-host scope {hostSaveKey} ({reason}).");
                }

                hostIdentity = null;
                hostSaveKey = null;
                Handshake.Reset();

                // Drop the host-scoped snapshots so the next read re-loads the local save.
                RepointLiveStores();
            }
            finally
            {
                mutatingStores = false;
            }
        }

        private static void FlushLiveStores()
        {
            TryRun(ProgressionManager.Save, "progression flush");
            TryRun(Y4NGZUpgradeManager.Save, "upgrade flush");
            TryRun(PlayerLevelStore.Save, "player-level flush");
        }

        private static void RepointLiveStores()
        {
            TryRun(() => ProgressionManager.SwitchToCurrentSave(), "progression re-point");
            TryRun(() => Y4NGZUpgradeManager.SwitchToCurrentSave(), "upgrade re-point");
            TryRun(PlayerLevelStore.Reload, "player-level re-point");
            TryRun(EmployeeStatistics.SwitchToCurrentSave, "employee-file re-point");
            // Whatever tiers the host has cached for this client were published from the
            // ConnectClientToPlayerObject postfix, while the store was still unpointed - i.e. six
            // zeros. SwitchToCurrentSave raises UpgradesChanged on a real scope change, but a
            // re-point that lands on the same key must re-publish too, so say it explicitly here.
            TryRun(Patches.UpgradeTierSync.BroadcastLocalTiers, "upgrade tier re-broadcast");
            TryRun(ProgressionRankSync.PublishLocalRank, "progression rank re-broadcast");
            TryRun(ProgressionSuitSync.OnStoresRepointed, "suit sync re-point");
            // BetterArmory's ammo reserve re-points off this event.
            TryRun(SaveIdentityApi.RaiseStoresRepointed, "cross-plugin store re-point");
        }

        private static void TryRun(Action action, string label)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.HostSaveIdentity.tryrun:" + label, LogScope.Round))
                    Plugin.Log?.LogWarning($"[HostSaveIdentity] {label} failed: {e.Message}");
            }
        }

        internal static bool TryGetLocalHostIdentity(out string identity)
        {
            identity = null;
            resolving = true;
            try
            {
                if (!SaveKey.TryGetCurrentOrSlot(out string key) || string.IsNullOrWhiteSpace(key))
                    return false;

                int separator = key.LastIndexOf('#');
                if (separator <= 0 || separator + 1 >= key.Length)
                    return false;

                string candidate = key.Substring(separator + 1);
                if (!Guid.TryParseExact(candidate, "N", out _))
                    return false;

                identity = candidate;
                return true;
            }
            finally
            {
                resolving = false;
            }
        }
    }

    [HarmonyPatch]
    internal static class HostSaveIdentityPatch
    {
        /// <summary>
        /// Runs on every peer. Clients fire their first identity request from the same hook
        /// UpgradeTierSync uses; the handlers are registered earlier on this hook.
        /// </summary>
        [HarmonyPatch(typeof(PlayerControllerB), "ConnectClientToPlayerObject")]
        [HarmonyPostfix]
        private static void AfterConnectClientToPlayerObject()
        {
            try
            {
                HostSaveIdentity.RequestIdentityFromHost();
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.HostSaveIdentity.connect", LogScope.Round))
                    Plugin.Log?.LogWarning($"[HostSaveIdentity] AfterConnectClientToPlayerObject: {e}");
            }
        }

        /// <summary>
        /// Vanilla keeps the host's save identity through a firing; a modded host that recreates its
        /// save mints a new one. Re-ask so clients follow a host whose identity changes onto the new
        /// save instead of writing into the old one.
        /// </summary>
        internal static void OnRunReset()
        {
            try
            {
                HostSaveIdentity.BroadcastIdentityToClients();
                HostSaveIdentity.RequestIdentityFromHost();
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.HostSaveIdentity.runReset", LogScope.Round))
                    Plugin.Log?.LogWarning($"[HostSaveIdentity] AfterResetShip: {e}");
            }
        }

        [HarmonyPatch(typeof(StartOfRound), "OnClientConnect")]
        [HarmonyPostfix]
        private static void AfterOnClientConnect(ulong clientId)
        {
            try
            {
                HostSaveIdentity.PushIdentityToJoiningClient(clientId);
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.HostSaveIdentity.clientConnect", LogScope.Round))
                    Plugin.Log?.LogWarning($"[HostSaveIdentity] AfterOnClientConnect: {e}");
            }
        }

        [HarmonyPatch(typeof(StartOfRound), "Update")]
        [HarmonyPostfix]
        private static void AfterStartOfRoundUpdate()
        {
            HostSaveIdentity.Tick();
            Patches.CrewRunNetwork.Tick();
        }

        /// <summary>
        /// Leaving a lobby, in this order. First the skill-tree settings go back to this
        /// player's own while the lobby save is still live; then the save scope switches back to
        /// this player's own save. Either step can raise UpgradesChanged, so an LGU perk grant pass
        /// can see (own settings, lobby save) and then (own settings, own save), never the host's
        /// settings on the player's own save. <see cref="LguPerkGrantRules.SettingsMatchSave"/>
        /// refuses the first pair, so nothing is granted until the save has switched. One reaction
        /// runs both steps, so their order never depends on the order of two subscribers.
        /// </summary>
        internal static void OnDisconnected()
        {
            try
            {
                UpgradeTreeSettingsSync.Reset();
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.HostSaveIdentity.disconnect.treeSync", LogScope.Session))
                    Plugin.Log?.LogError($"[UpgradeTreeSync] AfterDisconnect: {e}");
            }

            try
            {
                HostSaveIdentity.Clear();
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.HostSaveIdentity.disconnect.clear", LogScope.Session))
                    Plugin.Log?.LogError($"[HostSaveIdentity] AfterDisconnect: {e}");
            }
            finally
            {
                // Vanilla Disconnect has already run SaveGame(), so the ES3 file a
                // pending identity was reserved for now exists on disk. Resolve once more - that is
                // what promotes the reserved GUID into the file - before the reservation is
                // dropped. Otherwise the next boot mints a fresh GUID, the old row becomes an
                // orphan and SaveDataLifecycle.ReconcileOrphans deletes the session's progress.
                try
                {
                    SaveKey.TryGetCurrent(out _);
                }
                catch (Exception e)
                {
                    if (LogGate.Once("Y4NGZUpgrades.HostSaveIdentity.promote", LogScope.Round))
                    {
                        Plugin.Log?.LogWarning(
                            $"[HostSaveIdentity] pending save identity could not be promoted: {e.Message}");
                    }
                }

                SaveKey.ClearPendingIdentities();
            }
        }
    }
}
