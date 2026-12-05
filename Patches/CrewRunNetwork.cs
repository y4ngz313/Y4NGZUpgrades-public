using System;
using System.IO;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// Carries the host's crew run to joined clients, so a client resets its progress for a host save
    /// whose crew was fired, whether it was connected at the firing or joins later. Rules and storage:
    /// <see cref="FiredCrewResetPolicy"/>.
    ///
    /// <b>Host.</b> Raises the counter in its save file at its own reset and sends it to every
    /// connected client, and sends it just ahead of every identity reply, on the same delivery, so it
    /// arrives first. The run is read once per save identity and kept for the lobby; a counter it
    /// cannot read sends nothing.
    ///
    /// <b>Client.</b> A snapshot for the host save already applied is checked at once and resets the
    /// live stores; any other is stashed and checked when that save's identity reply applies, before
    /// the stores point at it. A reset client shows one line once the HUD is up and the firing
    /// cutscene is over.
    ///
    /// Netcode drops a named message that has no handler, so an older client ignores the snapshot.
    /// Wire: <c>FixedString64Bytes identity</c>, then <c>int run</c>, sent to one client.
    /// </summary>
    internal static class CrewRunNetwork
    {
        private const string SnapshotMessage = "Y4NGZUpgrades.CrewRun.Snapshot.v1";
        private const string Notice = "Your crew was fired: progress reset";

        private static readonly CrewRunLobby Lobby = new CrewRunLobby();

        private static string LedgerPath => Path.Combine(
            Application.persistentDataPath, "Y4NGZUpgrades", FiredCrewResetPolicy.LedgerFileName);

        private static bool DebugLogging => Plugin.ProgressionConfig?.DebugLogging?.Value == true;

        /// <summary>Starts the lobby with no stash, notice or cached host run; a client registers the snapshot handler.</summary>
        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            Lobby.Reset();
            if (!network.IsServer)
                network.CustomMessagingManager.RegisterNamedMessageHandler(SnapshotMessage, OnSnapshot);
        }

        /// <summary>The lobby was left: no stash, notice or cached host run carries into the next one.</summary>
        internal static void OnDisconnected()
        {
            Lobby.Reset();
        }

        /// <summary>
        /// Host: sends this save's crew run to one client, ahead of its identity reply. It catches its
        /// own failures, so the caller's reply always goes.
        /// </summary>
        internal static void SendSnapshotTo(ulong clientId, string identity)
        {
            try
            {
                NetworkManager network = NetworkManager.Singleton;
                CustomMessagingManager messages = network != null ? network.CustomMessagingManager : null;
                if (messages == null || !network.IsServer)
                    return;

                if (!Lobby.HostCache.TryGet(identity, SaveKey.TryReadSaveInt, out int run))
                {
                    if (LogGate.Once("Y4NGZUpgrades.CrewRun.hostRead", LogScope.Session))
                    {
                        Plugin.Log?.LogWarning(
                            $"[Y4NGZUpgrades.CrewRun] Could not read the crew run from this host's save file; client {clientId} " +
                            "gets its identity reply without it, so the next firing does not reset that client; " +
                            "check that the save file is readable and not open in another program.");
                    }

                    return;
                }

                Send(messages, clientId, identity, run);
            }
            catch (Exception e)
            {
                WarnSend(clientId, e);
            }
        }

        /// <summary>
        /// Host, after its own reset for a firing: raises the counter in its save file and sends the
        /// new run to every connected client. A counter it cannot read or write sends nothing.
        /// </summary>
        internal static void OnHostFiredCrew()
        {
            if (!FiredCrewResetPolicy.TryRaiseRun(
                    SaveKey.TryReadSaveInt, SaveKey.TryWriteSaveInt, out int run, out string failedStep))
            {
                if (LogGate.Once("Y4NGZUpgrades.CrewRun.raise:" + failedStep, LogScope.Session))
                {
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades.CrewRun] Could not {failedStep} the crew run in this host's save file; " +
                        "clients are not told about this firing and keep their progress for this save; " +
                        "check that the save file exists and is not open in another program.");
                }

                return;
            }

            // A firing whose identity cannot be read leaves no cached run, so the next request reads
            // the raised counter from the save file.
            if (!HostSaveIdentity.TryGetLocalHostIdentity(out string identity))
            {
                Lobby.HostCache.Clear();
                return;
            }

            Lobby.HostCache.Set(identity, run);
            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messages = network != null ? network.CustomMessagingManager : null;
            if (messages == null || !network.IsServer)
                return;

            foreach (ulong clientId in network.ConnectedClientsIds)
            {
                if (clientId != NetworkManager.ServerClientId)
                    Send(messages, clientId, identity, run);
            }
        }

        /// <summary>
        /// Client, from the identity reply before the stores point at that host save: checks the run
        /// stashed for the same identity and drops one stashed for another. The caller re-points the
        /// stores right after.
        /// </summary>
        internal static void CheckBeforeApply(string identity)
        {
            // The stash only ever holds a snapshot the host sent.
            if (Lobby.Stash.TryTake(identity, out int run, out string otherIdentity))
            {
                Check(fromHost: true, SaveIdentityNames.HostKeyPrefix + identity, identity, run, live: false);
                return;
            }

            if (otherIdentity != null)
            {
                if (DebugLogging && LogGate.Once("Y4NGZUpgrades.CrewRun.otherStash:" + identity, LogScope.Round))
                {
                    Plugin.Log?.LogDebug(
                        $"[Y4NGZUpgrades.CrewRun] The crew run stashed for {SaveIdentityNames.HostKeyPrefix}{otherIdentity} is not for host save {SaveIdentityNames.HostKeyPrefix}{identity}; " +
                        "it is dropped and this join is not checked.");
                }

                return;
            }

            if (LogGate.Once("Y4NGZUpgrades.CrewRun.unchecked:" + identity, LogScope.Round))
            {
                Plugin.Log?.LogInfo(
                    $"[Y4NGZUpgrades.CrewRun] Host save {SaveIdentityNames.HostKeyPrefix}{identity} applied without a crew run " +
                    "(the host runs an older build or only Better Armory, or could not read its counter); a firing on this host is not checked at this join.");
            }
        }

        /// <summary>Per frame: shows the notice once the HUD and the local player exist and the firing cutscene is over.</summary>
        internal static void Tick()
        {
            if (!Lobby.Notice.IsPending)
                return;

            GameNetworkManager game = GameNetworkManager.Instance;
            StartOfRound round = StartOfRound.Instance;
            if (!Lobby.Notice.TryTake(HUDManager.Instance != null && game != null && game.localPlayerController != null
                                       && round != null && !round.firingPlayersCutsceneRunning))
            {
                return;
            }

            try
            {
                HUDManager.Instance.DisplayGlobalNotification(Notice);
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.CrewRun.notice", LogScope.Session))
                {
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades.CrewRun] Showing the fired-crew notice threw {e.GetType().Name}: {e.Message}; " +
                        "this player's progress was reset all the same; check the log for a HUD mod error.");
                }
            }
        }

        private static void Send(CustomMessagingManager messages, ulong clientId, string identity, int run)
        {
            try
            {
                using var writer = new FastBufferWriter(128, Allocator.Temp);
                writer.WriteValueSafe(new FixedString64Bytes(identity));
                writer.WriteValueSafe(run);
                messages.SendNamedMessage(SnapshotMessage, clientId, writer, HostSaveIdentity.IdentityDelivery);
            }
            catch (Exception e)
            {
                WarnSend(clientId, e);
            }
        }

        private static void WarnSend(ulong clientId, Exception e)
        {
            if (LogGate.Once("Y4NGZUpgrades.CrewRun.send", LogScope.Session))
            {
                Plugin.Log?.LogWarning(
                    $"[Y4NGZUpgrades.CrewRun] Sending the crew run to client {clientId} threw {e.GetType().Name}: {e.Message}; " +
                    "that client keeps its progress for this save until it next receives the run; check the log for a network error.");
            }
        }

        private static void OnSnapshot(ulong senderId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            bool fromHost = network != null && !network.IsServer && senderId == NetworkManager.ServerClientId;
            if (!fromHost)
                return;

            string identity;
            int run;
            try
            {
                reader.ReadValueSafe(out FixedString64Bytes payload);
                reader.ReadValueSafe(out run);
                identity = payload.ToString()?.Trim();
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.CrewRun.unreadable", LogScope.Session))
                {
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades.CrewRun] Unreadable crew-run snapshot from the host ({e.GetType().Name}: {e.Message}); " +
                        "this player's progress is not checked against a firing on this host; check that host and client run the same Y4NGZUpgrades version.");
                }

                return;
            }

            if (string.IsNullOrEmpty(identity))
            {
                if (DebugLogging)
                    Plugin.Log?.LogDebug("[Y4NGZUpgrades.CrewRun] The host sent a crew run without a save identity; nothing to check.");
                return;
            }

            if (run < 0)
            {
                if (LogGate.Once("Y4NGZUpgrades.CrewRun.negative", LogScope.Session))
                {
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades.CrewRun] The host sent crew run {run} for save {SaveIdentityNames.HostKeyPrefix}{identity}; " +
                        $"it is ignored and this player's progress is not reset; check the host's save file for an edited {FiredCrewResetPolicy.Es3RunKey} value.");
                }

                return;
            }

            string hostKey = HostSaveIdentity.CurrentHostSaveKey;
            if (FiredCrewResetPolicy.IsForAppliedSave(hostKey, identity))
                Check(fromHost, hostKey, identity, run, live: true);
            else
                Lobby.Stash.Stash(identity, run);
        }

        /// <summary>
        /// Compares the host's run with the ledger. A higher run is stored first; only when that write
        /// succeeded is the host save's progress reset, and a live reset re-points the stores.
        /// </summary>
        private static void Check(bool fromHost, string hostKey, string identity, int run, bool live)
        {
            try
            {
                string path = LedgerPath;
                if (!CrewRunLedger.TryRead(path, hostKey, out bool hasLastSeen, out int lastSeen))
                {
                    if (LogGate.Once("Y4NGZUpgrades.CrewRun.ledgerRead", LogScope.Session))
                    {
                        Plugin.Log?.LogWarning(
                            $"[Y4NGZUpgrades.CrewRun] Could not read {path} to check crew run {run} for host save {hostKey}; " +
                            "this check is skipped and nothing is reset until the host sends its run again; check that the file is not locked or read-only.");
                    }

                    return;
                }

                CrewRunDecision decision = FiredCrewResetPolicy.Decide(fromHost, hostKey, identity, run, hasLastSeen, lastSeen);
                if (decision == CrewRunDecision.Ignore)
                {
                    if (DebugLogging)
                    {
                        Plugin.Log?.LogDebug(
                            $"[Y4NGZUpgrades.CrewRun] Crew run {run} for {SaveIdentityNames.HostKeyPrefix}{identity} does not match the applied host save {hostKey}; ignored.");
                    }

                    return;
                }

                if (decision == CrewRunDecision.Adopt)
                {
                    if (hasLastSeen && lastSeen == run)
                        return;

                    if (CrewRunLedger.TryWriteRun(path, hostKey, run))
                    {
                        if (DebugLogging)
                        {
                            Plugin.Log?.LogDebug(
                                $"[Y4NGZUpgrades.CrewRun] Stored crew run {run} for host save {hostKey} (last seen {(hasLastSeen ? lastSeen.ToString() : "none")}); nothing reset.");
                        }
                    }
                    else
                    {
                        WarnLedgerWrite(path, hostKey, run);
                    }

                    return;
                }

                if (!CrewRunLedger.TryWriteRun(path, hostKey, run))
                {
                    WarnLedgerWrite(path, hostKey, run);
                    return;
                }

                if (!SaveDataLifecycle.ResetFiredCrewJoinedSave(hostKey))
                    return;

                if (live)
                    HostSaveIdentity.ReloadLiveStores();

                if (LogGate.Once("Y4NGZUpgrades.CrewRun.reset:" + hostKey + ":" + run, LogScope.Session))
                {
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades.CrewRun] Crew was fired on host save {hostKey} (run {run}, last seen {lastSeen}); " +
                        "this player's Upgrades progress for that save was reset; check the host's save if this player was not fired.");
                }

                Lobby.Notice.Raise();
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.CrewRun.check", LogScope.Session))
                {
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades.CrewRun] Checking crew run {run} for host save {hostKey} threw {e.GetType().Name}: {e.Message}; " +
                        "this player's progress for that save may not be reset; check the log for the store that failed.");
                }
            }
        }

        private static void WarnLedgerWrite(string path, string hostKey, int run)
        {
            if (LogGate.Once("Y4NGZUpgrades.CrewRun.ledger", LogScope.Session))
            {
                Plugin.Log?.LogWarning(
                    $"[Y4NGZUpgrades.CrewRun] Could not write the crew-run ledger '{path}' for host save {hostKey} (run {run}); " +
                    "a firing on that host is not applied to this player until the ledger can be written; check that the file is writable and not open in another program.");
            }
        }
    }
}
