using System;
using System.Collections.Generic;
using System.Reflection;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;
using Y4NGZUpgrades.Patches;
using Y4NGZUpgrades.Gui;

namespace Y4NGZUpgrades
{
    internal static class ProgressionPatches
    {
        private static readonly Dictionary<string, Type> ContractTypeCache = new Dictionary<string, Type>(StringComparer.Ordinal);

        private static Type ContractType(string typeName)
        {
            if (ContractTypeCache.TryGetValue(typeName, out Type cached))
                return cached;

            Type resolved = Type.GetType("Y4NGZCompany.Contracts._Shared." + typeName + ", Y4NGZCompany", throwOnError: false)
                ?? Type.GetType("Y4NGZCompany.Contracts.ShadowRaid." + typeName + ", Y4NGZCompany", throwOnError: false)
                ?? FindCompanyTypeByName(typeName);

            ContractTypeCache[typeName] = resolved;
            return resolved;
        }

        private static Type FindCompanyTypeByName(string typeName)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly == null || assembly.GetName().Name != "Y4NGZCompany")
                    continue;

                Type found = FindTypeByName(assembly, typeName);
                if (found != null)
                    return found;
            }

            return null;
        }

        private static Type FindTypeByName(Assembly assembly, string typeName)
        {
            try
            {
                Type[] types = assembly.GetTypes();
                for (int i = 0; i < types.Length; i++)
                {
                    Type type = types[i];
                    if (type != null && string.Equals(type.Name, typeName, StringComparison.Ordinal))
                        return type;
                }
            }
            catch (ReflectionTypeLoadException ex)
            {
                Type[] types = ex.Types;
                for (int i = 0; i < types.Length; i++)
                {
                    Type type = types[i];
                    if (type != null && string.Equals(type.Name, typeName, StringComparison.Ordinal))
                        return type;
                }
            }
            catch
            {
                // A scan that throws finds nothing; the caller names the missing type.
            }

            return null;
        }

        [HarmonyPatch(typeof(StartOfRound), "Start")]
        internal static class StartOfRoundStartPatch
        {
            [HarmonyPostfix]
            private static void Postfix()
            {
                ProgressionManager.SwitchToCurrentSave();
                EmployeeStatistics.SwitchToCurrentSave();
            }
        }

        // Round start and end arrive through RoundLifecycle, which subscribes
        // ProgressionManager.BeginRound, EmployeeStatistics.BeginRound and
        // ProgressionXpBarUi.ResetForRound. A peer that joins after landing never sees
        // RoundStarted; each ledger opens its own round from a local-player tick instead
        // (EmployeeStatistics from UpdateRuntime, progression from TickLateJoinRound).

        internal static void TickLocalPlayer(PlayerControllerB player)
        {
            if (IsLocalPlayer(player))
                EmployeeStatistics.UpdateRuntime(player, Time.deltaTime);
        }

        internal static void TickLateJoinRound(PlayerControllerB player)
        {
            if (IsLocalPlayer(player))
                ProgressionManager.TryBeginLateJoinRound(player);
        }

        internal static void TickSaveRetry(PlayerControllerB player)
        {
            if (IsLocalPlayer(player))
                ProgressionManager.TickSaveRetry();
        }

        private static bool IsLocalPlayer(PlayerControllerB player)
        {
            GameNetworkManager game = GameNetworkManager.Instance;
            PlayerControllerB local = game != null ? game.localPlayerController : null;
            if (local == null)
            {
                StartOfRound round = StartOfRound.Instance;
                local = round != null ? round.localPlayerController : null;
            }

            return player == local;
        }

        [HarmonyPatch(typeof(EntranceTeleport), nameof(EntranceTeleport.TeleportPlayerClientRpc))]
        internal static class FacilityEntryPatch
        {
            [HarmonyPostfix]
            private static void Postfix(EntranceTeleport __instance, int playerObj)
            {
                if (__instance != null && __instance.isEntranceToBuilding)
                    ProgressionManager.RecordFacilityEntry(playerObj);
            }
        }

        [HarmonyPatch(typeof(GameNetworkManager), nameof(GameNetworkManager.ResetSavedGameValues))]
        internal static class ResetSavePatch
        {
            [HarmonyPrefix]
            private static void Prefix(GameNetworkManager __instance, out string __state)
            {
                __state = null;
                if (__instance != null && __instance.isHostingGame)
                    SaveKey.TryGetCurrentExistingOrSlot(out __state);
            }

            /// <summary>
            /// <paramref name="__runOriginal"/> is false when another mod's prefix skipped the reset:
            /// the crew keeps its progress and no client is told.
            /// </summary>
            [HarmonyPostfix]
            private static void Postfix(GameNetworkManager __instance, string __state, bool __runOriginal)
            {
                bool hosting = __instance != null && __instance.isHostingGame;
                if (!FiredCrewResetPolicy.TryGetHostResetKey(hosting, __runOriginal, __state, out string key))
                    return;

                SaveDataLifecycle.ResetFiredCrewHostSave(key);
                CrewRunNetwork.OnHostFiredCrew();
                HostSaveIdentity.BroadcastIdentityToClients();
            }
        }

        // DISCOVERY bucket only. GrabItem runs only on the grabbing player's own machine, so
        // it can establish "this peer lifted it first", never a crew-wide fact. Delivery
        // attribution is therefore not built on this hook; it lives on the boundary-crossing
        // hooks below.
        [HarmonyPatch(typeof(GrabbableObject), "GrabItem")]
        internal static class ScrapPickupPatch
        {
            [HarmonyPostfix]
            private static void Postfix(GrabbableObject __instance)
            {
                ProgressionManager.RecordScrapPickup(__instance);
                EmployeeStatistics.RecordItemGrabbed(__instance);
            }
        }

        // DELIVERY attribution. The ledger's truth is the ITEM's own isInShipRoom/isInElevator
        // delta, sampled around every vanilla site that writes those flags; the site only
        // supplies the candidate responsible player. Coverage of the write sites in the
        // shipped decompile:
        //
        //   PATCHED
        //   - PlayerControllerB.SetItemInElevator (PlayerControllerB.cs:3096) -- the canonical
        //     crossing, reached on every peer from GrabObjectClientRpc, SetObjectAsNoLongerHeld
        //     (discard/throw), DropHeldItem/DropAllHeldItems, PlaceGrabbableObject and the ship
        //     reverb triggers.
        //   - PlayerControllerB.SetHeldObjectInShip (PlayerControllerB.cs:4388) -- REQUIRED.
        //     For a remote player's held item this runs from the position RPCs and writes
        //     gObject.isInElevator DIRECTLY, forwarding to SetItemInElevator only when
        //     isInShipRoom changes. Without it an elevator-only (ship deck) crossing is seen
        //     on the carrier's own machine but nowhere else, and the machines disagree about
        //     who last brought the object in -- which paid two players for one object.
        //   - EnemyAI.SetItemInElevatorNonPlayer (EnemyAI.cs:621) -- a baboon or kiwi hauling
        //     scrap across. There is no responsible player, so it records as unattributed.
        //
        //   REPORTED DIRECTLY (this mod's own write site, no patch needed)
        //   - CourierDronePatch.MoveScrapToPlayer -- the drone writes both flags itself after
        //     nulling playerHeldBy, reaching none of the hooks above. It calls
        //     ProgressionManager.RecordAttributedBoundaryCrossing with the courier player id
        //     from the replicated command, covering both the delivery and the drop back out.
        //
        //   DOCUMENTED NON-DIVERGENT (no patch)
        //   - BaboonBirdAI.cs:863, GiantKiwiAI.cs:884 force isInShipRoom/isInElevator false as
        //     an enemy grabs an item. That can only move an object OUT; the payout independently
        //     requires the object to be inside at round end, so a stolen object cannot pay.
        //   - StartOfRound.cs:1360 sets the flags on scrap it spawns into the ship during the
        //     ship phase (scrapPersistedThroughRounds). Those objects are in the pre-existing
        //     snapshot taken at round start and can never pay.
        //   - StartOfRound.GetValueOfAllScrap (StartOfRound.cs:5183) and RoundManager.cs:1362
        //     (belt bag contents) reconcile flags without any carrier. They add no handler
        //     record, so an object that reaches the ship only through them pays nobody, and an
        //     object that already has a record keeps the one every machine agrees on.
        //
        // Both hooks need the prefix: vanilla mutates the flags and then early-returns on the
        // no-op case, so by postfix time a real crossing is indistinguishable from a call that
        // changed nothing.
        [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.SetItemInElevator))]
        internal static class ItemBoundaryCrossingPatch
        {
            [HarmonyPrefix]
            private static void Prefix(GrabbableObject gObject, out bool __state)
            {
                __state = ProgressionManager.IsInsideShip(gObject);
            }

            [HarmonyPostfix]
            private static void Postfix(PlayerControllerB __instance, GrabbableObject gObject, bool __state)
            {
                ProgressionManager.RecordItemBoundaryCrossing(__instance, gObject, __state);
            }
        }

        // Nested inside the patch above whenever isInShipRoom changes, so the inner hook may
        // report the same transition first. That is harmless: the record is (key, handler,
        // side), the handler is the same player on both, and re-recording an already-recorded
        // transition is idempotent.
        // nameof, not a bare string: the publicized game reference exposes this private method
        // at compile time, so a vanilla rename becomes a build error here instead of a
        // HarmonyException that aborts PatchAll and takes the rest of the plugin down with it.
        [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.SetHeldObjectInShip))]
        internal static class HeldObjectBoundaryCrossingPatch
        {
            [HarmonyPrefix]
            private static void Prefix(GrabbableObject gObject, out bool __state)
            {
                __state = ProgressionManager.IsInsideShip(gObject);
            }

            [HarmonyPostfix]
            private static void Postfix(PlayerControllerB __instance, GrabbableObject gObject, bool __state)
            {
                ProgressionManager.RecordItemBoundaryCrossing(__instance, gObject, __state);
            }
        }

        // Enemy carriers move scrap across the boundary with no responsible player at all.
        // Recording the crossing as unattributed is what stops the player who originally
        // delivered the object from keeping credit after a baboon hauls it back in.
        [HarmonyPatch(typeof(EnemyAI), nameof(EnemyAI.SetItemInElevatorNonPlayer))]
        internal static class EnemyItemBoundaryCrossingPatch
        {
            [HarmonyPrefix]
            private static void Prefix(GrabbableObject gObject, out bool __state)
            {
                __state = ProgressionManager.IsInsideShip(gObject);
            }

            [HarmonyPostfix]
            private static void Postfix(GrabbableObject gObject, bool __state)
            {
                ProgressionManager.RecordItemBoundaryCrossing(null, gObject, __state);
            }
        }

        [HarmonyPatch(typeof(EnemyAI), nameof(EnemyAI.HitEnemy))]
        internal static class EnemyHitPatch
        {
            [HarmonyPostfix]
            private static void Postfix(EnemyAI __instance, PlayerControllerB playerWhoHit)
            {
                ProgressionManager.RecordEnemyHit(__instance, playerWhoHit);
                EmployeeStatistics.RecordEnemyHit(__instance, playerWhoHit);
                ProgressionHostCreditNetwork.CreditEnemyHit(__instance, playerWhoHit);
            }
        }

        [HarmonyPatch(typeof(EnemyAI), nameof(EnemyAI.KillEnemy))]
        internal static class EnemyKillPatch
        {
            [HarmonyPrefix]
            private static void Prefix(EnemyAI __instance, out bool __state)
            {
                __state = __instance != null && !__instance.isEnemyDead;
            }

            [HarmonyPostfix]
            private static void Postfix(EnemyAI __instance, bool __state)
            {
                if (__state)
                {
                    ProgressionManager.RecordEnemyKilled(__instance);
                    EmployeeStatistics.RecordEnemyKilled(__instance);
                }
            }
        }

        [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.KillPlayer))]
        internal static class PlayerDeathPatch
        {
            [HarmonyPrefix]
            private static void Prefix(PlayerControllerB __instance)
            {
                PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController
                    ?? StartOfRound.Instance?.localPlayerController;
                if (__instance != null && local != null && __instance == local && !__instance.isPlayerDead)
                {
                    ProgressionManager.MarkLocalPlayerDeath();
                    EmployeeStatistics.RecordDeath();
                }
            }
        }

        // Presentation priming only. Both of these run from inside the game's
        // `if (currentLevel.planetHasTime)` branch in EndOfGameClientRpc, so on a no-clock
        // moon they never fire at all; RoundLifecycle.RoundEnded owns finalization.
        // The FinalizeRound calls below are idempotent and this path carries the authoritative
        // scrapCollected value: whichever trigger runs first pays out, and the other returns
        // that same breakdown.
        [HarmonyPatch(typeof(HUDManager), nameof(HUDManager.FillEndGameStats))]
        internal static class FillEndGameStatsPatch
        {
            [HarmonyPrefix]
            private static void Prefix(int scrapCollected)
            {
                ProgressionManager.FinalizeRound(scrapCollected);
                EmployeeStatistics.FinalizeRound(scrapCollected);
            }

            [HarmonyFinalizer]
            [HarmonyPriority(Priority.Last)]
            [HarmonyAfter(
                OptionalPluginCapabilities.CoronerGuid,
                OptionalPluginCapabilities.BetterExpGuid)]
            private static Exception Finalizer(HUDManager __instance, Exception __exception)
            {
                if (__exception == null)
                    ProgressionPerformanceReportUi.Apply(__instance);
                return __exception;
            }
        }

        [HarmonyPatch(typeof(HUDManager), nameof(HUDManager.SetPlayerLevel))]
        internal static class SetPlayerLevelPatch
        {
            [HarmonyPrefix]
            private static bool Prefix(HUDManager __instance)
            {
                RoundXpBreakdown log = ProgressionManager.LastRoundBreakdown
                    ?? ProgressionManager.FinalizeRound(StartOfRound.Instance != null ? StartOfRound.Instance.scrapCollectedLastRound : 0);
                // Runs before ShowRoundXp so the level box never fades in showing stale
                // vanilla values while the Company report holds the actual replay.
                ProgressionXpBarUi.PrimeStartingValues(__instance, log);
                ProgressionXpBarUi.ShowRoundXp(__instance, log);
                return false;
            }
        }

        /// <summary>
        /// Contract objectives and outcomes arrive as Contracted's attributed, idempotent progression
        /// events, mirrored to every peer and raised on each through its public static
        /// <c>ContractProgressionEvents.Published</c> event. <see cref="Subscribe"/> hands
        /// <see cref="Handle"/> to that event once per session.
        /// </summary>
        internal static class ContractProgressionEventXp
        {
            private static readonly ContractProgressionEventLink Link = new ContractProgressionEventLink(
                Handle,
                () => OptionalPluginCapabilities.PluginLabel(OptionalPluginCapabilities.ContractedGuid, "Contracted"),
                message => Plugin.Log?.LogWarning(message),
                message => Plugin.Log?.LogDebug(message));

            internal static void Subscribe()
            {
                Link.Subscribe(OptionalPluginCapabilities.Contracted, () => ContractType("ContractProgressionEvents"));
            }

            internal static void Unsubscribe()
            {
                Link.Unsubscribe();
            }

            private static void Handle(object progressionEvent)
            {
                if (progressionEvent == null)
                {
                    if (Plugin.ProgressionConfig?.DebugLogging?.Value == true)
                        Plugin.Log?.LogDebug("[Y4NGZUpgrades.Progression] Contracted published a null progression event; ignored.");
                    return;
                }

                bool hasSchema = TryGetProperty(progressionEvent, "SchemaVersion", out int schemaVersion);
                if (!hasSchema || schemaVersion != 1)
                {
                    WarnEventIgnored(
                        progressionEvent,
                        "schema:" + (hasSchema ? schemaVersion.ToString() : "missing"),
                        hasSchema ? "SchemaVersion " + schemaVersion + " is not the expected 1" : "SchemaVersion is missing or not an int");
                    return;
                }
                if (!TryGetProperty(progressionEvent, "PlayerClientId", out ulong playerClientId))
                {
                    WarnEventIgnored(progressionEvent, "playerClientId", "PlayerClientId is missing or not a ulong");
                    return;
                }
                if (!TryGetProperty(progressionEvent, "EventId", out string eventId) || string.IsNullOrWhiteSpace(eventId))
                {
                    WarnEventIgnored(progressionEvent, "eventId", "EventId is missing or blank");
                    return;
                }

                string kind = GetPropertyValue(progressionEvent, "Kind")?.ToString();
                if (kind == "PestControlCompleted" || kind == "PestControlCapture")
                {
                    bool hasCapturedTotal = TryGetProperty(progressionEvent, "Count", out int capturedTotal);
                    EmployeeStatistics.ObservePestsTrapped(
                        eventId,
                        playerClientId,
                        hasCapturedTotal ? capturedTotal : 0);
                }

                // Side objectives decide their own recipient before the local-player filter,
                // because a completion pays every player whichever player its copy names.
                if (SideObjectiveXpPolicy.IsSideObjectiveKind(kind))
                {
                    AwardSideObjective(progressionEvent, kind, eventId, playerClientId);
                    return;
                }

                // Contract reward XP pays every player too: each peer pays its own player once per
                // award, whichever player's copy arrives. A copy naming the unknown-player sentinel
                // pays nobody. The latch order this relies on is set out at the AddContractXp call.
                if (ContractRewardXpPolicy.IsKind(kind))
                {
                    if (playerClientId != SideObjectiveXpPolicy.UnknownPlayerClientId
                        && TryGetProperty(progressionEvent, "Count", out int rewardXp))
                    {
                        ProgressionManager.AddContractRewardXp(
                            ContractRewardXpPolicy.AwardKey(eventId),
                            ContractRewardXpPolicy.Amount(rewardXp));
                    }
                    return;
                }

                if (!IsLocalPlayer(playerClientId))
                    return;

                // ContractType/SourceLabel are additive properties. An older Y4NGZCompany simply
                // does not declare them, so both read back as null and every label falls through
                // to its unqualified form.
                if (!TryGetProperty(progressionEvent, "ContractType", out string contractType) || string.IsNullOrWhiteSpace(contractType))
                    TryGetProperty(progressionEvent, "ContractId", out contractType);
                if (!TryGetProperty(progressionEvent, "SourceLabel", out string sourceLabel))
                    sourceLabel = null;

                Config.ProgressionSettings config = Plugin.ProgressionConfig;
                int amount;
                string label;
                // Set by the count-capped kinds only; null means "the uncapped tail".
                string capBucket = null;
                int capMaxPerRound = 0;
                switch (kind)
                {
                    case "PayloadPilotSeconds":
                        if (!TryGetProperty(progressionEvent, "ContractSucceeded", out bool succeeded) || !succeeded
                            || !TryGetProperty(progressionEvent, "Seconds", out float seconds) || seconds <= 0f)
                        {
                            return;
                        }
                        amount = ProgressionEconomyMath.ComputePayloadPilotXp(
                            seconds,
                            Plugin.ProgressionConfig.PayloadPilotXpPerSecond.Value,
                            ProgressionManager.GetPayloadPilotMaxXp());
                        label = $"Piloted the cart {seconds:0.#}s";
                        break;
                    case "WhistleblowerSighted":
                        amount = config.WhistleblowerDiscoveryXp.Value;
                        label = TryGetProperty(progressionEvent, "Count", out int sighting) && sighting > 0
                            ? $"Spotted the Whistleblower ({sighting})"
                            : "Spotted the Whistleblower";
                        break;
                    case "WhistleblowerNeutralized":
                        amount = config.WhistleblowerKillXp.Value;
                        label = "Killed the Whistleblower";
                        break;
                    case "SurveyDronePlaced":
                        amount = config.SurveyDronePlacedXp.Value;
                        label = string.IsNullOrWhiteSpace(sourceLabel)
                            ? "Planted a survey beacon"
                            : $"Planted a survey beacon ({sourceLabel})";
                        // XP may be paid on a crew-wide fan-out; a PERSONAL LIFETIME counter may
                        // not. "You planted 40 beacons" has to mean this player planted them, so
                        // the statistic is gated on the event being individually attributed while
                        // the XP above is not.
                        if (ContractEventAttribution.IsIndividuallyAttributed(eventId, playerClientId))
                            EmployeeStatistics.RecordSurveyBeaconPlaced(eventId);
                        break;
                    // One credit per restored breaker zone, to the player who flipped it. Each
                    // zone has its own event id, so the once-per-round dedupe pays every zone and
                    // a partial restore on a failed round pays too.
                    case "BlackoutBreakerRestored":
                        amount = config.BlackoutBreakerZoneRestoredXp.Value;
                        label = string.IsNullOrWhiteSpace(sourceLabel)
                            ? "Restored the breaker box"
                            : $"Restored the breaker box ({sourceLabel})";
                        break;
                    case "BlackoutAuditRestored":
                        amount = config.BlackoutBreakerRestoredXp.Value;
                        // Company words the lever path as its own act and merges every other
                        // source into the breaker line.
                        label = sourceLabel != null && sourceLabel.IndexOf("lever", StringComparison.OrdinalIgnoreCase) >= 0
                            ? "Pulled the audit lever"
                            : string.IsNullOrWhiteSpace(sourceLabel)
                                ? "Restored the breaker box"
                                : $"Restored the breaker box ({sourceLabel})";
                        // Multi-zone restorations are counted at Contracted's per-breaker seam.
                        // This event is the only seam used by the single-breaker fallback path.
                        if (string.Equals(sourceLabel, "single breaker box", StringComparison.OrdinalIgnoreCase))
                            EmployeeStatistics.RecordSingleBreakerRestored(eventId);
                        break;
                    case "ShadowRaidDrillAttached":
                        amount = config.BlacksiteDrillPlacedXp.Value;
                        label = "Mounted the breach drill";
                        // An unattributed drill fans out as '.crew.{player}' copies, one per
                        // participant, each reaching its own machine. XP may ride that payout; the
                        // personal lifetime counter may not.
                        if (!ContractEventAttribution.IsCrewFanOut(eventId))
                            EmployeeStatistics.RecordDrillPlaced(eventId);
                        break;
                    case "ShadowRaidDrillCompleted":
                        amount = config.ShadowRaidDrillCompletedXp.Value;
                        label = "Cracked the container";
                        break;
                    case "PestControlCompleted":
                        amount = config.PestControlCompletedXp.Value;
                        bool hasCompletedCount = TryGetProperty(progressionEvent, "Count", out int specimens);
                        label = hasCompletedCount && specimens > 1
                            ? $"Trapped {specimens} specimens"
                            : "Trapped a specimen";
                        break;
                    case "WasteDisposalCompleted":
                        amount = config.WasteDisposalCompletedXp.Value;
                        label = TryGetProperty(progressionEvent, "Count", out int burned) && burned > 1
                            ? $"Fired the incinerator ({burned})"
                            : "Fired the incinerator";
                        break;
                    // ---- wave and hard-drive kinds ----
                    // Per LIVING participant, once per wave: the publisher credits only players
                    // who were alive when that wave closed, and gives each its own event id.
                    case "ContainmentBreachWaveSurvived":
                        amount = config.ContainmentWaveSurvivedXp.Value;
                        label = string.IsNullOrWhiteSpace(sourceLabel)
                            ? "Survived the wave"
                            : $"Survived {sourceLabel}";
                        EmployeeStatistics.RecordContainmentWaveSurvived(eventId);
                        break;
                    case "ShadowRaidHardDriveRecovered":
                        amount = config.ShadowRaidHardDriveXp.Value;
                        label = "Recovered the hard drive";
                        break;
                    // The two count-capped kinds. Both objectives re-arm on a timer, so the event
                    // id dedupe alone leaves them unbounded: the malfunction can be repaired
                    // dozens of times in one round, out-earning the contract completion several
                    // times over, and the Pest Control trap can be re-dropped indefinitely.
                    case "WasteDisposalRepaired":
                        amount = config.WasteDisposalRepairedXp.Value;
                        label = TryGetProperty(progressionEvent, "Count", out int repairIndex) && repairIndex > 1
                            ? $"Fixed the incinerator ({repairIndex})"
                            : "Fixed the incinerator";
                        capBucket = "wastedisposal.repair";
                        capMaxPerRound = config.WasteDisposalRepairMaxPerRound.Value;
                        break;
                    case "PestControlCapture":
                        amount = config.PestControlCaptureXp.Value;
                        // Count is the running captured TOTAL, not the cage ordinal: one cage
                        // drop can take several specimens at once.
                        bool hasCaptureCount = TryGetProperty(progressionEvent, "Count", out int captureNumber);
                        label = hasCaptureCount && captureNumber > 1
                            ? $"Trapped {captureNumber} specimens"
                            : "Trapped a specimen";
                        capBucket = "pestcontrol.capture";
                        capMaxPerRound = config.PestControlCaptureMaxPerRound.Value;
                        break;
                    case "ContractCompleted":
                        amount = ProgressionManager.GetContractCompletionXp(contractType);
                        label = string.IsNullOrWhiteSpace(contractType)
                            ? "Contract completed"
                            : $"{contractType} contract completed";
                        break;
                    case "ContractFailed":
                        amount = config.ContractFailedXp.Value;
                        label = string.IsNullOrWhiteSpace(contractType)
                            ? "Contract failed"
                            : $"{contractType} contract failed";
                        break;
                    default:
                        if (!LguContractXpCatalog.TryGet(kind, out LguContractXpCatalog.Award lguAward)
                            || !config.LguObjectiveXp.TryGetValue(kind, out var configuredXp))
                            return;
                        amount = configuredXp.Value;
                        label = lguAward.Label;
                        break;
                }

                // The acts the rebalance scales are re-priced against the actor's own rank
                // band here, once, after the switch has resolved the flat award. Every other kind
                // - the count-capped credits, the contract outcomes, anything a newer Company
                // publishes - passes through unchanged.
                amount = ProgressionManager.GetContractActXp(kind, amount);

                // AddContractXp and AddContractRewardXp need the round latch still Active, so the
                // end-of-round order is load-bearing. Each peer finalizes in its own
                // EndOfGameClientRpc Execute pass: the FillEndGameStats prefix, or RoundLifecycle's
                // postfix on the EndOfGame iterator, which runs at StartCoroutine time in the same
                // RPC body. Company publishes ContractCompleted/ContractFailed from its
                // StartOfRound.ShipLeave postfix, seconds before the host sends EndOfGameClientRpc;
                // its prefix on that RPC captures the outcome only when ShipLeave did not. Contract
                // reward XP is published from that EndOfGameClientRpc prefix on the host, before the
                // RPC is queued: the host's own copy is handled synchronously inside the prefix, and
                // each client's copy is queued ahead of the RPC on the same reliable, ordered
                // per-client stream. So on every peer both land while the latch is still Active,
                // and finalize closes it afterwards.
                // The kind rides along so the award can be reported against the note line
                // Company writes for that objective. It never affects the payout. CrewWide is an
                // optional property; when Company declares none it reads false and the award is
                // reported as the player's own.
                bool crewWide = TryGetProperty(progressionEvent, "CrewWide", out bool crewWideFlag) && crewWideFlag;
                if (capBucket != null)
                    ProgressionManager.AddCappedContractXp(eventId, label, amount, capBucket, capMaxPerRound, kind, crewWide);
                else
                    ProgressionManager.AddContractXp(eventId, label, amount, oncePerRound: true, kind, crewWide);
            }

            /// <summary>
            /// Contracted's side objectives. A step or a reward claim pays the player its copy
            /// names, like any act; a completion pays every peer's own player once per objective,
            /// under a key without the copy's player segment. They are not contract acts: no
            /// rank-band pricing and no personal statistic.
            /// </summary>
            private static void AwardSideObjective(object progressionEvent, string kind, string eventId, ulong playerClientId)
            {
                if (!TryGetLocalClientId(out ulong localClientId)
                    || !SideObjectiveXpPolicy.ShouldPayLocal(kind, playerClientId, localClientId))
                    return;

                Config.ProgressionSettings config = Plugin.ProgressionConfig;
                int amount;
                string label;
                switch (kind)
                {
                    case SideObjectiveXpPolicy.SideObjectiveStepCompleted:
                        amount = config.SideObjectiveStepXp.Value;
                        label = SideObjectiveXpPolicy.StepLabel;
                        break;
                    case SideObjectiveXpPolicy.SideObjectiveCompleted:
                        amount = config.SideObjectiveCompletedXp.Value;
                        label = SideObjectiveXpPolicy.CompletedLabel;
                        break;
                    case SideObjectiveXpPolicy.SideObjectiveRewardClaimed:
                        amount = config.SideObjectiveRewardClaimedXp.Value;
                        label = SideObjectiveXpPolicy.RewardClaimedLabel;
                        break;
                    default:
                        return;
                }

                bool crewWide = TryGetProperty(progressionEvent, "CrewWide", out bool crewWideFlag) && crewWideFlag;
                ProgressionManager.AddContractXp(
                    SideObjectiveXpPolicy.AwardKey(kind, eventId),
                    label,
                    amount,
                    oncePerRound: true,
                    kind,
                    SideObjectiveXpPolicy.ReportsAsCrew(crewWide, playerClientId, localClientId));
            }

            private static void WarnEventIgnored(object progressionEvent, string reasonKey, string reason)
            {
                string kind = GetPropertyValue(progressionEvent, "Kind")?.ToString() ?? "unknown";
                if (Plugin.ProgressionConfig?.DebugLogging?.Value == true)
                {
                    Plugin.Log?.LogDebug(
                        $"[Y4NGZUpgrades.Progression] Ignored Contracted event {GetPropertyValue(progressionEvent, "EventId") ?? "unknown"} (kind {kind}): {reason}.");
                }

                if (!LogGate.Once("Y4NGZUpgrades.Progression.event:" + reasonKey, LogScope.Session))
                    return;

                Plugin.Log?.LogWarning(
                    $"[Y4NGZUpgrades.Progression] Ignored a Contracted progression event of kind {kind}: {reason}; " +
                    "Contracted objective XP from such events is ignored; check that " +
                    $"{OptionalPluginCapabilities.PluginLabel(OptionalPluginCapabilities.ContractedGuid, "Contracted")} matches this Y4NGZUpgrades (progression event schema 1).");
            }

            private static bool IsLocalPlayer(ulong playerClientId)
            {
                return TryGetLocalClientId(out ulong localClientId) && localClientId == playerClientId;
            }

            private static bool TryGetLocalClientId(out ulong localClientId)
            {
                PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController
                                          ?? StartOfRound.Instance?.localPlayerController;
                localClientId = local != null ? local.actualClientId : 0UL;
                return local != null;
            }

            private static bool TryGetProperty<T>(object source, string name, out T value)
            {
                object raw = GetPropertyValue(source, name);
                if (raw is T typed)
                {
                    value = typed;
                    return true;
                }

                value = default;
                return false;
            }

            private static object GetPropertyValue(object source, string name)
            {
                try
                {
                    return source.GetType()
                        .GetProperty(name, BindingFlags.Instance | BindingFlags.Public)
                        ?.GetValue(source);
                }
                catch (Exception ex)
                {
                    WarnOptionalThrew("Progression", "Reading Contracted progression event property " + name, ex, OptionalPluginCapabilities.ContractedGuid, "Contracted", "that property reads as missing and the event may be ignored");
                    return null;
                }
            }
        }

        // The reflective cross-plugin Harmony patches below guard on the METHOD, not just the type:
        // a TargetMethod() that returns null makes Harmony throw, and a sibling plugin's rename must
        // leave one hook inactive instead. Each Prepare returns false before any AccessTools lookup
        // when the other mod is not loaded: HarmonyX prints nothing for a patch class whose Prepare
        // returns false, but AccessTools.Method on a null type prints an anonymous "type is null"
        // warning. When the other mod IS loaded and a target is missing, Prepare writes one named
        // warning per patch (WarnOptionalMissing); AccessTools also prints its own "Could not find
        // method" warning when the type exists and the method does not.

        private static bool ContractedTargetFound(string patch, string typeName, string member, string effect, Func<MethodBase> lookup)
        {
            if (!OptionalPluginCapabilities.Contracted)
                return false;

            if (ContractType(typeName) != null && lookup() != null)
                return true;

            WarnOptionalMissing("Progression", $"{typeName}.{member} (patch {patch})", OptionalPluginCapabilities.ContractedGuid, "Contracted", effect);
            return false;
        }

        /// <summary>
        /// One Warning per session per <paramref name="member"/> when an installed optional mod
        /// lacks something this plugin reads; silent while that mod is not loaded.
        /// </summary>
        internal static void WarnOptionalMissing(string area, string member, string pluginGuid, string pluginName, string effect)
        {
            if (!OptionalPluginCapabilities.IsLoaded(pluginGuid)
                || !LogGate.Once("Y4NGZUpgrades." + area + ".missing:" + member, LogScope.Session))
                return;

            Plugin.Log?.LogWarning(
                $"[Y4NGZUpgrades.{area}] {OptionalPluginCapabilities.PluginLabel(pluginGuid, pluginName)} is loaded but {member} was not found; " +
                $"{effect} this session; check that {pluginName} version matches this Y4NGZUpgrades.");
        }

        /// <summary>
        /// One Warning per session per <paramref name="what"/> when a call into an optional mod
        /// throws; the full exception goes to Debug.
        /// </summary>
        internal static void WarnOptionalThrew(string area, string what, Exception ex, string pluginGuid, string pluginName, string effect)
        {
            if (!LogGate.Once("Y4NGZUpgrades." + area + ".threw:" + what, LogScope.Session))
                return;

            Exception cause = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
            Plugin.Log?.LogWarning(
                $"[Y4NGZUpgrades.{area}] {what} threw {cause.GetType().Name}: {cause.Message}; {effect} while it keeps failing; " +
                $"check that {OptionalPluginCapabilities.PluginLabel(pluginGuid, pluginName)} matches this Y4NGZUpgrades.");
            Plugin.Log?.LogDebug($"[Y4NGZUpgrades.{area}] {what} exception: {ex}");
        }

        [HarmonyPatch]
        internal static class BlackoutBreakerRestoredPatch
        {
            private static MethodBase TargetMethod()
            {
                return AccessTools.Method(
                    ContractType("MoonContractRoundStats"),
                    "RecordBlackoutBreakerRestored",
                    new[] { typeof(int), typeof(int) });
            }

            private static MethodInfo ActorResolver()
            {
                return AccessTools.Method(
                    ContractType("BlackoutBreakerActorLatch"),
                    "ResolveActorClientId");
            }

            private static bool Prepare()
            {
                const string effect = "the Breaker Restored statistic is off";
                return ContractedTargetFound(nameof(BlackoutBreakerRestoredPatch), "MoonContractRoundStats", "RecordBlackoutBreakerRestored", effect, TargetMethod)
                       && ContractedTargetFound(nameof(BlackoutBreakerRestoredPatch), "BlackoutBreakerActorLatch", "ResolveActorClientId", effect, ActorResolver);
            }

            [HarmonyPostfix]
            private static void Postfix(int __0)
            {
                try
                {
                    object actor = ActorResolver()?.Invoke(null, null);
                    if (actor is ulong actorClientId)
                        EmployeeStatistics.RecordBreakerRestored(__0, actorClientId);
                }
                catch (Exception ex)
                {
                    WarnOptionalThrew("Progression", "BlackoutBreakerRestoredPatch postfix", ex, OptionalPluginCapabilities.ContractedGuid, "Contracted", "the Breaker Restored statistic stops counting");
                }
            }
        }

        [HarmonyPatch]
        internal static class WasteDisposalItemPlacementPatch
        {
            private static MethodBase TargetMethod()
            {
                return AccessTools.Method(
                    ContractType("WasteDisposalIncineratorController"),
                    "ConfirmPlaceHeldItemClientRpc",
                    new[] { typeof(int), typeof(ulong), typeof(Vector3), typeof(int) });
            }

            private static bool Prepare()
            {
                return ContractedTargetFound(nameof(WasteDisposalItemPlacementPatch), "WasteDisposalIncineratorController", "ConfirmPlaceHeldItemClientRpc", "the Items Incinerated statistic is off", TargetMethod);
            }

            [HarmonyPostfix]
            private static void Postfix(int __0, ulong __1)
            {
                EmployeeStatistics.RecordItemIncinerated(__0, __1);
            }
        }

        [HarmonyPatch]
        internal static class WhistleblowerDamagePatch
        {
            private static MethodBase TargetMethod()
            {
                return AccessTools.Method(
                    ContractType("WhistleblowerEnemyAI"),
                    "HitEnemy",
                    new[] { typeof(int), typeof(PlayerControllerB), typeof(bool), typeof(int) });
            }

            private static bool Prepare()
            {
                return ContractedTargetFound(nameof(WhistleblowerDamagePatch), "WhistleblowerEnemyAI", "HitEnemy", "the Whistleblower damage statistic is off", TargetMethod);
            }

            [HarmonyPrefix]
            private static void Prefix(EnemyAI __instance, out int __state)
            {
                __state = __instance != null ? Mathf.Max(0, __instance.enemyHP) : 0;
            }

            [HarmonyPostfix]
            private static void Postfix(
                EnemyAI __instance,
                PlayerControllerB __1,
                int __state)
            {
                int remaining = __instance != null ? Mathf.Max(0, __instance.enemyHP) : __state;
                int damage = Mathf.Max(0, __state - remaining);
                EmployeeStatistics.RecordWhistleblowerDamage(__instance, __1, damage);
            }
        }

        private static bool IsServer()
        {
            return NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer;
        }

        /// <summary>
        /// LethalCCTV's mainframe members, resolved once per session for the mainframe patches and
        /// the host credit handler. <see cref="Route"/> is the one decision of how mainframe-hack XP
        /// is paid on the installed LethalCCTV; both XP patches' <c>Prepare</c> read it.
        /// </summary>
        internal static class LethalCctvMainframe
        {
            private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

            private static bool _resolved;
            private static ProgressionHostCreditRules.MainframeRoute _route;
            private static PropertyInfo _isHackedProperty;

            internal static Type SupportType { get; private set; }
            internal static FieldInfo OverlayMainframeField { get; private set; }
            internal static MethodBase OverlaySuccessMethod { get; private set; }
            internal static MethodBase CompleteActionMethod { get; private set; }
            internal static bool HasIsHacked => _isHackedProperty != null;

            internal static ProgressionHostCreditRules.MainframeRoute Route
            {
                get
                {
                    Resolve();
                    return _route;
                }
            }

            /// <summary>Resolves every member once; quiet and Off while LethalCCTV is not loaded.</summary>
            internal static void Resolve()
            {
                if (_resolved)
                    return;
                _resolved = true;
                if (!OptionalPluginCapabilities.LethalCctv)
                    return;

                SupportType = Type.GetType("Y4NGZCompany.Facility.Mainframe.MainframeSupport, LethalCCTV", throwOnError: false);
                _isHackedProperty = SupportType?.GetProperty("IsHacked", BindingFlags.Instance | BindingFlags.Public);
                Type overlayType = Type.GetType("Y4NGZCompany.ShipSystems.Surveillance.HackingOverlay, LethalCCTV", throwOnError: false);
                OverlayMainframeField = overlayType?.GetField("_mainframeComponent", Private);
                OverlaySuccessMethod = overlayType?.GetMethod("TryMarkMainframeHacked", Private);
                Type actionType = Type.GetType("Y4NGZCompany.Facility.Mainframe.MainframeAction, LethalCCTV", throwOnError: false);
                CompleteActionMethod = actionType == null
                    ? null
                    : SupportType?.GetMethod("CompleteActionServer", Private, null, new[] { actionType, typeof(uint), typeof(ulong) }, null);

                string overlayMissing = overlayType == null ? "HackingOverlay"
                    : OverlayMainframeField == null ? "HackingOverlay._mainframeComponent"
                    : OverlaySuccessMethod == null ? "HackingOverlay.TryMarkMainframeHacked"
                    : null;
                string completionMissing = SupportType == null ? "MainframeSupport"
                    : CompleteActionMethod == null ? "MainframeSupport.CompleteActionServer"
                    : _isHackedProperty == null ? "MainframeSupport.IsHacked"
                    : null;
                _route = ProgressionHostCreditRules.PickMainframeRoute(true, overlayMissing == null, completionMissing == null);
                switch (_route)
                {
                    case ProgressionHostCreditRules.MainframeRoute.Overlay:
                        if (completionMissing != null)
                            ProgressionManager.LogDebug($"LethalCCTV has no {completionMissing}; mainframe-hack XP is paid through its hacking overlay.");
                        break;
                    case ProgressionHostCreditRules.MainframeRoute.HostCompletion:
                        ProgressionManager.LogDebug($"LethalCCTV has no {overlayMissing}; mainframe-hack XP is paid by the host from MainframeSupport.CompleteActionServer.");
                        break;
                    default:
                        WarnOptionalMissing("Progression", $"{overlayMissing} or {completionMissing}", OptionalPluginCapabilities.LethalCctvGuid, "LethalCCTV", "mainframe-hack XP is off");
                        break;
                }
            }

            internal static bool IsHacked(object mainframe, string reader, string effect)
            {
                try
                {
                    return _isHackedProperty != null
                           && _isHackedProperty.GetValue(mainframe) is bool hacked
                           && hacked;
                }
                catch (Exception ex)
                {
                    WarnOptionalThrew("Progression", reader + " IsHacked read", ex, OptionalPluginCapabilities.LethalCctvGuid, "LethalCCTV", effect);
                    return false;
                }
            }
        }

        /// <summary>LethalCCTV 1.3.2: the local hacker's overlay success callback pays the local player.</summary>
        [HarmonyPatch]
        internal static class LethalCctvMainframeHackPatch
        {
            private static bool Prepare()
            {
                return LethalCctvMainframe.Route == ProgressionHostCreditRules.MainframeRoute.Overlay;
            }

            private static MethodBase TargetMethod()
            {
                return LethalCctvMainframe.OverlaySuccessMethod;
            }

            [HarmonyPostfix]
            private static void Postfix(object __instance)
            {
                try
                {
                    UnityEngine.Object target = LethalCctvMainframe.OverlayMainframeField?.GetValue(__instance) as UnityEngine.Object;
                    if (target is Component component)
                    {
                        ProgressionManager.RecordMainframeHacked(component);
                    }
                }
                catch (Exception ex)
                {
                    WarnOptionalThrew("Progression", "LethalCctvMainframeHackPatch postfix", ex, OptionalPluginCapabilities.LethalCctvGuid, "LethalCCTV", "mainframe-hack XP stops being awarded");
                }
            }
        }

        /// <summary>
        /// LethalCCTV without the hacking overlay completes a hack on the host: the terminal Login
        /// and the tablet's legacy hack at the mainframe both end in <c>CompleteActionServer</c>,
        /// whose third argument is the hacker. Only Login turns <c>IsHacked</c> from false to true,
        /// so that change is the one paid hack; the host pays itself in place and credits a client.
        /// </summary>
        [HarmonyPatch]
        internal static class LethalCctvHostMainframeHackPatch
        {
            private const string Effect = "mainframe-hack XP stops being awarded";

            private static bool Prepare()
            {
                return LethalCctvMainframe.Route == ProgressionHostCreditRules.MainframeRoute.HostCompletion;
            }

            private static MethodBase TargetMethod()
            {
                return LethalCctvMainframe.CompleteActionMethod;
            }

            [HarmonyPrefix]
            private static void Prefix(object __instance, out bool __state)
            {
                __state = IsServer() && LethalCctvMainframe.IsHacked(__instance, nameof(LethalCctvHostMainframeHackPatch), Effect);
            }

            [HarmonyPostfix]
            private static void Postfix(object __instance, ulong __2, bool __state)
            {
                if (__state
                    || !IsServer()
                    || !LethalCctvMainframe.IsHacked(__instance, nameof(LethalCctvHostMainframeHackPatch), Effect))
                {
                    return;
                }

                if (__instance is Component mainframe)
                    ProgressionHostCreditNetwork.CreditMainframeHack(mainframe, __2);
            }
        }

        // The Employee File's host-confirmed mainframe-hack statistic. MarkHackedServerRpc is
        // RequireOwnership=false; the statistic counts only the call that turned the mainframe
        // hacked, for the RPC's sender.
        [HarmonyPatch]
        internal static class LethalCctvConfirmedMainframeHackPatch
        {
            private const string Effect = "the host-confirmed mainframe-hack statistic stops counting";

            private static MethodBase _target;

            private static bool Prepare()
            {
                if (!OptionalPluginCapabilities.LethalCctv)
                    return false;

                LethalCctvMainframe.Resolve();
                Type mainframeType = LethalCctvMainframe.SupportType;
                _target = mainframeType?.GetMethod(
                    "MarkHackedServerRpc",
                    BindingFlags.Instance | BindingFlags.Public);
                if (_target != null && LethalCctvMainframe.HasIsHacked)
                    return true;

                string missing = mainframeType == null ? "MainframeSupport"
                    : _target == null ? "MainframeSupport.MarkHackedServerRpc"
                    : "MainframeSupport.IsHacked";
                WarnOptionalMissing("Progression", $"{missing} (patch {nameof(LethalCctvConfirmedMainframeHackPatch)})", OptionalPluginCapabilities.LethalCctvGuid, "LethalCCTV", "the host-confirmed mainframe-hack statistic is off");
                return false;
            }

            private static MethodBase TargetMethod()
            {
                return _target;
            }

            [HarmonyPrefix]
            private static void Prefix(object __instance, out bool __state)
            {
                __state = IsServer() && LethalCctvMainframe.IsHacked(__instance, nameof(LethalCctvConfirmedMainframeHackPatch), Effect);
            }

            [HarmonyPostfix]
            private static void Postfix(object __instance, ServerRpcParams __0, bool __state)
            {
                if (__state
                    || !IsServer()
                    || !LethalCctvMainframe.IsHacked(__instance, nameof(LethalCctvConfirmedMainframeHackPatch), Effect))
                {
                    return;
                }

                Component mainframe = __instance as Component;
                if (mainframe == null)
                    return;

                CctvEmployeeStatisticsNetwork.RecordHostConfirmedDeviceHack(
                    __0.Receive.SenderClientId,
                    "mainframe." + NetworkObjectKey.For(mainframe));
            }
        }
    }
}
