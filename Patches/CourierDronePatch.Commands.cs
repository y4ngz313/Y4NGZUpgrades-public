using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Y4NGZUpgrades.Effects;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    internal static partial class CourierDronePatch
    {
        private static GrabbableObject[] ScanGrabbableObjectsForCommandOrSweep()
        {
            GrabbableObject[] items = UnityEngine.Object.FindObjectsByType<GrabbableObject>(FindObjectsSortMode.None);
            CacheKnownGrabbableItems(items);
            return items;
        }

        private static void CacheKnownGrabbableItems(GrabbableObject[] items)
        {
            if (items == null)
                return;

            for (int i = 0; i < items.Length; i++)
            {
                GrabbableObject item = items[i];
                if (item != null)
                    KnownGrabbableItems[item.NetworkObjectId] = item;
            }
        }

        /// <summary>
        /// _applyingCommand is set for the command's run and restored after it (try/finally), so a
        /// follow frame the command runs at once (SendFollowLeaveState) never sends State before the caller's
        /// BroadcastCommand.
        /// </summary>
        private static void ApplyCommand(CourierCommand command)
        {
            bool wasApplyingCommand = _applyingCommand;
            _applyingCommand = true;
            try
            {
                ApplyCommandOrder(command);
            }
            finally
            {
                _applyingCommand = wasApplyingCommand;
            }
        }

        private static void ApplyCommandOrder(CourierCommand command)
        {
            if (command == null || _droneDestroyedThisRound)
                return;
            // #806 S8: only the Command channel's own orders run the prelude below; None, a pointer
            // order (its own channel) or an unknown value leaves owner, anchor and drone alone.
            if (!DroneRules.IsCommandChannelType((int)command.Type))
                return;
            // #701 S9: the host stamped PlayerId and CourierTier; an ownerless command (-1) releases.
            // Every tablet order is about the owner, so a teammate anchor goes.
            SetDroneOwner(command.PlayerId, command.CourierTier);
            SetGuardAnchor(-1);
            ClearPointerTargetState();

            switch (command.Type)
            {
                case CourierCommandType.Spawn:
                    SpawnDroneAt(command);
                    break;
                case CourierCommandType.SendHome:
                    StartSendHome(command);
                    break;
                case CourierCommandType.Pilot:
                    StartPilotControl(command);
                    break;
                case CourierCommandType.Recall:
                    StartRecall(command);
                    break;
            }
        }

        private static float GetCommandCooldownSeconds(CourierCommandType commandType)
        {
            return commandType == CourierCommandType.Pilot || commandType == CourierCommandType.Recall
                ? 1f
                : CourierDroneUpgrade.COMMAND_COOLDOWN_SECONDS;
        }

        private static void StartPilotControl(CourierCommand command)
        {
            if (command == null || _droneVisual == null || _droneDestroyedThisRound)
                return;

            if (_mode != DroneMode.ManualControl)
                _manualPreviousMode = _mode;

            _mode = DroneMode.ManualControl;
            _isFollowingPlayer = false;
            _followSettled = false;
            ClearFollowPathCache();
            ResetFollowMovementState();
            _commandCooldownEnd = Time.time + GetCommandCooldownSeconds(command.Type);
            ++_routeVersion;
            // F-DRONE-6: seeds the host-side pose watchdog so the link is not dropped before the
            // pilot's first pose arrives.
            _lastManualPoseAt = Time.time;

            PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController
                ?? StartOfRound.Instance?.localPlayerController;
            if (local != null && (int)local.playerClientId == command.PlayerId)
                TryStartManualControl(local);

            if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer)
                BroadcastDroneState();
        }

        private static void SpawnDroneAt(CourierCommand command)
        {
            if (_droneDestroyedThisRound)
                return;

            _routeVersion++;
            CarriedItems.Clear();
            _droneIsInside = command.PlayerWasInside;
            _droneGroundPosition = command.DroneStartPosition;
            if (_droneHealth <= 0)
                _droneHealth = DRONE_MAX_HEALTH;
            _mode = DroneMode.IdleAtPlayer;
            _nextDroneAttackWarningAt = 0f;

            EnsureDroneVisualAt(command.DroneStartPosition);
            CourierDroneRuntimeAssets.PlayMaterializeIn(_droneVisual);
            CourierDroneRuntimeAssets.PlayLiftOff(_droneVisual);
            _combatLandedUntil = 0f;
            CourierDroneRuntimeAssets.PlayWakeupSound(_droneVisual);
            _commandCooldownEnd = Time.time + GetCommandCooldownSeconds(command.Type);
            DisplayOwnerTip(command.PlayerId, "Drone deployed. It will stay with you.", isWarning: false);
            int version = _routeVersion;
            // #806 S8 F6: the flight to the owner is a SUMMON's; its rotor is heard until it settles.
            _summonFlightRouteVersion = version;
            StartIdleFollow(version);
        }

        /// <summary>
        /// The pointer GUARD &lt;NAME&gt; follow-and-defend loop around the teammate guard anchor.
        /// #806 S8: guarding never picks up scrap; the drone fetches only what the owner points at.
        /// </summary>
        private static void BeginGuardFollow()
        {
            _routeVersion++;
            _mode = DroneMode.GuardingPlayer;
            _combatLandedUntil = 0f;
            _followSettled = false;
            ClearFollowPathCache();
            ResetFollowMovementState();
            StartCoroutineOnAvailableHost(GuardFollowRoutine(_routeVersion));
        }

        /// <summary>
        /// SEND HOME: every peer flies the ship route from the host's start position (SendHomeRoutine),
        /// banks the cargo at the ship drop and parks there. #701 S9: the host's owner-release return
        /// uses the same order with no owner. An existing visual is not set onto the start
        /// position; a gap past the visible step is flown straight or relocated hidden before the route.
        /// </summary>
        private static void StartSendHome(CourierCommand command)
        {
            // #701 S9: the host's owner-release return can arrive mid PILOT LINK; the link ends here.
            StopManualControl(resumeDrone: false, notifyOwner: false);
            DroneMovementRules.CorrectionAction startAction = DroneMovementRules.CorrectionAction.Ignore;
            bool startInside = _droneIsInside;
            if (_droneVisual == null)
                EnsureDroneVisualAt(command.DroneStartPosition);
            else if (command.DroneStartPosition != Vector3.zero)
                startAction = PrepareExistingVisualStart(command, out startInside);
            else
            {
                // With no start position the route starts where the drone is.
                RefreshExistingDroneVisual();
            }
            CourierDroneRuntimeAssets.PlayRecallSound(_droneVisual);
            _combatLandedUntil = 0f;
            _followSettled = false;
            ClearFollowPathCache();
            ResetFollowMovementState();
            _commandCooldownEnd = Time.time + GetCommandCooldownSeconds(command.Type);
            DisplayOwnerTip(
                command.PlayerId,
                CarriedItems.Count > 0
                    ? $"Returning cargo {FormatCargoWeight(GetCarriedCargoWeightPounds())} ({CarriedItems.Count} items)."
                    : "Returning to ship.",
                isWarning: false);

            int version = ++_routeVersion;
            _ownFlightRouteVersion = version;
            StartCoroutineOnAvailableHost(SendHomeRoutine(command, version, startAction, startInside));
        }

        /// <summary>
        /// #806 S8: SUMMON on a drone heading home, parked at the ship or guarding a teammate, and the
        /// host's own order when the guarded teammate is lost. Every peer takes the host's start
        /// position and side and follows the owner again. The new route version ends a SEND HOME
        /// flight before it banks or parks, so cargo still carried stays carried and comes back.
        /// An existing visual reaches the start position by a flown follow correction or a
        /// hidden relocation, installed after the follow's reset and before its first step.
        /// </summary>
        private static void StartRecall(CourierCommand command)
        {
            StopManualControl(resumeDrone: false, notifyOwner: false);
            DroneMovementRules.CorrectionAction startAction = DroneMovementRules.CorrectionAction.Ignore;
            bool startInside = _droneIsInside;
            if (command.DroneStartPosition != Vector3.zero)
            {
                if (_droneVisual != null)
                    startAction = PrepareExistingVisualStart(command, out startInside);
                else
                    EnsureDroneVisualAt(command.DroneStartPosition);
            }
            if (_droneVisual == null)
                return;

            // #806 S8: a recall inside SEND HOME's landing (PlayLand set the lockout and nothing has
            // lifted the drone since) lifts it off again before it follows.
            bool landed = _combatLandedUntil > 0f;
            CourierDroneRuntimeAssets.PlayRecallSound(_droneVisual);
            if (landed)
                CourierDroneRuntimeAssets.PlayLiftOff(_droneVisual);
            _mode = DroneMode.IdleAtPlayer;
            _isFollowingPlayer = false;
            _lastRouteMoveBlocked = false;
            _combatLandedUntil = 0f;
            _ownFlightRouteVersion = -1;
            _commandCooldownEnd = Time.time + GetCommandCooldownSeconds(command.Type);
            DisplayOwnerTip(command.PlayerId, "Drone returning to you.", isWarning: false);
            // A landing the recall cut short turned the light off; the next check re-applies it.
            ForceAutoFlashlightRefresh();
            int version = ++_routeVersion;
            // #806 S8 F6: the flight to the owner is a SUMMON's; its rotor is heard until it settles. Set
            // before the follow starts, whose first follow step runs at once and may already settle.
            _summonFlightRouteVersion = version;
            // The follow's reset would clear the start correction or hidden relocation, and its
            // first step (run at once) must already see them: a hidden relocation holds the follow, so it
            // requests no entrance crossing in this version. So: reset, install, then start the follow.
            ResetForIdleFollow();
            if (startAction == DroneMovementRules.CorrectionAction.Fly)
                SetFollowCorrection(_droneGroundPosition, command.DroneStartPosition, startInside);
            else if (startAction == DroneMovementRules.CorrectionAction.HiddenRelocate)
                RequestHiddenRelocation(command.DroneStartPosition, startInside, "recall start", null);
            RunIdleFollow(version);
        }

        /// <summary>
        /// The start of an order that flies from the host's drone position (SEND HOME, Recall) for
        /// a visual this peer already shows, classified by ClassifyStartPlacement against the side the drone was
        /// on (OnReceiveCommand already gave a received order the host's side). Ignore places it there as
        /// before; Fly and HiddenRelocate leave it shown on its own ground and side, for the caller to fly it
        /// there or relocate it hidden. startInside is the side the order starts on.
        /// </summary>
        private static DroneMovementRules.CorrectionAction PrepareExistingVisualStart(CourierCommand command, out bool startInside)
        {
            startInside = _droneIsInside;
            bool localInside = command.LocalSideKnown ? command.LocalDroneWasInside : _droneIsInside;
            DroneMovementRules.CorrectionAction action = ClassifyStartPlacement(command.DroneStartPosition, startInside != localInside);
            if (action == DroneMovementRules.CorrectionAction.Ignore)
            {
                EnsureDroneVisualAt(command.DroneStartPosition);
                return action;
            }

            _droneIsInside = localInside;
            RefreshExistingDroneVisual();
            return action;
        }

        /// <summary>
        /// F-DRONE-3: a route the drone physically cannot finish used to leave it wedged in its BUSY
        /// mode for the rest of the round with the cargo undelivered - no coroutine was left running,
        /// so nothing ever moved _mode again and every tablet command answered "BUSY". Each route now
        /// gets one retry on a freshly built path (the route is rebuilt from where the drone actually
        /// stopped) and then falls back to owner-follow, which is a mode every command accepts again.
        /// </summary>
        private static bool IsRouteRetryNeeded(int version)
        {
            return version == _routeVersion && _lastRouteMoveBlocked;
        }

        /// <summary>
        /// #701 S9: this peer is still flying the SEND HOME it started itself. Each peer flies the
        /// route on its own NavMesh and lands at its own time; a late joiner's held drone (created
        /// from State, no flight running) never counts. A Recall moves the route version on, so the
        /// flight it cut short never counts either.
        /// </summary>
        private static bool IsOwnFlightRunning()
        {
            return _droneVisual != null
                && _ownFlightRouteVersion == _routeVersion
                && _mode == DroneMode.ReturningToShip;
        }

        /// <summary>
        /// #806 S8: the SEND HOME flight of <paramref name="version"/> is over (parked, recovered or cut
        /// short), so a host State applies here again. A newer flight this peer already started keeps
        /// its own mark.
        /// </summary>
        private static void EndOwnFlight(int version)
        {
            if (_ownFlightRouteVersion == version)
                _ownFlightRouteVersion = -1;
        }

        private static void PrepareRouteRetry()
        {
            _lastRouteMoveBlocked = false;
            ClearFollowPathCache();
            ResetFollowMovementState();
        }

        private static void RecoverFromBlockedRoute(int playerId, int version)
        {
            EndOwnFlight(version);
            if (version != _routeVersion)
                return;

            _lastRouteMoveBlocked = false;
            _mode = DroneMode.IdleAtPlayer;
            _isFollowingPlayer = false;
            _followSettled = false;
            ClearPointerTargetState();
            StartIdleFollow(++_routeVersion);
            DisplayOwnerTip(playerId, "Route blocked — drone returning to you.", isWarning: true);
            if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer)
                BroadcastDroneState();
        }

        /// <summary>
        /// #782: [Y4NGZ.Drone] the start of a SEND HOME route attempt (the proof channel for a route
        /// that stops without landing or recovering). Debug, once per attempt.
        /// </summary>
        private static void LogRouteStart(string routeName, int version, int routePoints, CourierCommand command)
        {
            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] route start route={0} mode={1} version={2} current={3} points={4} drop={5} dropInShip={6} dropInside={7} droneInside={8}",
                routeName,
                _mode,
                version,
                _routeVersion,
                routePoints,
                FormatNavVector(command.DropPosition),
                command.DropIsInShip,
                command.DropIsInFactory,
                _droneIsInside));
        }

        private static void LogRouteStage(string stage, string routeName, int version)
        {
            LogRouteStage(stage, routeName, version, null, 0f);
        }

        /// <summary>
        /// #782: [Y4NGZ.Drone] one line per SEND HOME stage (route done, retry, recover, land, bank,
        /// and every early stop on a version change), with the route's version against the current
        /// one. Debug, not rate-limited; each stage fires once per route.
        /// </summary>
        private static void LogRouteStage(string stage, string routeName, int version, string valueName, float value)
        {
            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                valueName == null
                    ? "[Y4NGZ.Drone] {0} route={1} version={2} current={3} blocked={4} mode={5} droneInside={6}"
                    : "[Y4NGZ.Drone] {0} route={1} version={2} current={3} blocked={4} mode={5} droneInside={6} {7}={8:0.##}",
                stage,
                routeName,
                version,
                _routeVersion,
                _lastRouteMoveBlocked,
                _mode,
                _droneIsInside,
                valueName,
                value));
        }

        /// <summary>
        /// #782: [Y4NGZ.Drone] a SEND HOME whose retry was still blocked, or #782 A2 whose first
        /// attempt was blocked farther than ROUTE_RETRY_MAX_REMAINING from the drop, teleports to the
        /// ship drop instead of recovering to its owner. Debug, once per route.
        /// </summary>
        private static void LogRouteRescue(string routeName, int version, Vector3 fromGround, Vector3 toGround, bool toInside)
        {
            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] route rescue route={0} from={1} to={2} version={3} current={4} inside {5}->{6}",
                routeName,
                FormatNavVector(fromGround),
                FormatNavVector(toGround),
                version,
                _routeVersion,
                _droneIsInside,
                toInside));
        }

        /// <summary>
        /// #701 S9: the end of a drone this peer shows while the host's State says none is out: drops
        /// threats and combat state and destroys the visual. Cargo is the caller's.
        /// </summary>
        private static void TearDownUndeployedDrone()
        {
            DroneThreats.Clear();
            DroneAttackThreats.Clear();
            DroneSightThreats.Clear();
            ReleaseAllPulledEnemies();
            PullUnreachableAtByEnemy.Clear();
            NextDroneHitByEnemy.Clear();
            NextDogEnrageAtByEnemy.Clear();
            DogDroneEnrageTargetByEnemy.Clear();
            ResetDroneCombatState();
            GameObject visual = _droneVisual;
            _droneVisual = null;
            ClearDroneRendererCache();
            _mode = DroneMode.NotSpawned;
            _droneGroundPosition = Vector3.zero;
            _droneIsInside = false;
            _isFollowingPlayer = false;
            _followSettled = false;
            ClearFollowPathCache();
            ResetFollowMovementState();
            if (visual != null)
                UnityEngine.Object.Destroy(visual);
            _ownFlightRouteVersion = -1;
        }

        private static IEnumerator SendHomeRoutine(CourierCommand command, int version, DroneMovementRules.CorrectionAction startAction, bool startInside)
        {
            _mode = DroneMode.ReturningToShip;
            // An existing visual reaches the host's start position first, by a short straight
            // flight or hidden (StartSendHome); the route starts from where that leaves it.
            if (startAction != DroneMovementRules.CorrectionAction.Ignore)
            {
                if (startAction == DroneMovementRules.CorrectionAction.Fly)
                    yield return FlyStraightToGround(command.DroneStartPosition, startInside, "send home start", version);
                else
                    yield return BeginHiddenRelocation(command.DroneStartPosition, startInside, "send home start", null);
                if (version != _routeVersion || _droneVisual == null)
                {
                    LogRouteStage("route abandoned at start", "return", version);
                    EndOwnFlight(version);
                    yield break;
                }
            }

            List<Vector3> route = BuildRouteToDrop(command);
            LogRouteStart("return", version, route.Count, command);
            // #782 A2: a crossing out of the facility whose leg to the ship is partial or long
            // delivers the drone through the door to the ship drop (MoveAlongRoute).
            yield return MoveAlongRoute(command, route, version);
            LogRouteStage("route done", "return", version, "attempt", 1f);
            bool rescue = false;
            if (IsRouteRetryNeeded(version))
            {
                float remaining = HorizontalDistance(_droneGroundPosition, command.DropPosition);
                // #782 A2: far is across the ground or across the facility's door.
                if (command.DropPosition != Vector3.zero && (remaining > ROUTE_RETRY_MAX_REMAINING || _droneIsInside != command.DropIsInFactory))
                {
                    // #782 A2: a second attempt from a block this far from the ship is as slow as
                    // the first and ended in the rescue anyway, so the rescue runs now.
                    LogRouteStage("route retry skipped", "return", version, "remaining", remaining);
                    rescue = true;
                }
                else
                {
                    // F-DRONE-3: without this the tablet read RETURNING TO SHIP forever and the
                    // carried scrap was never banked.
                    LogRouteStage("route retry", "return", version);
                    PrepareRouteRetry();
                    List<Vector3> retryRoute = BuildRouteToDrop(command);
                    LogRouteStart("return", version, retryRoute.Count, command);
                    yield return MoveAlongRoute(command, retryRoute, version);
                    LogRouteStage("route done", "return", version, "attempt", 2f);
                    rescue = IsRouteRetryNeeded(version);
                }
            }

            if (rescue)
            {
                // #782: a drone that cannot fly the rest of the way (the facility's NavMesh is not
                // joined to the ship's, a partial path into terrain) still banks its cargo: the
                // follow rescue's dematerialize, move and materialize puts it at the ship drop, then
                // it lands and banks as after a finished route. Each peer rescues its own flight, so
                // every peer ends at the ship.
                if (command.DropPosition == Vector3.zero || _droneVisual == null)
                {
                    LogRouteStage("route recover", "return", version);
                    RecoverFromBlockedRoute(command.PlayerId, version);
                    yield break;
                }

                LogRouteRescue("return", version, _droneGroundPosition, command.DropPosition, command.DropIsInFactory);
                yield return StuckRescueRelocateRoutine(command.DropPosition, version, command.DropIsInFactory, "return route blocked");
                if (version != _routeVersion || _droneVisual == null)
                {
                    LogRouteStage("route abandoned after rescue", "return", version);
                    EndOwnFlight(version);
                    yield break;
                }

                _lastRouteMoveBlocked = false;
                UpdateCarriedItemTransforms();
                // The landing waits for the materialize-in, as a follow crossing does.
                while (Time.time < _followRescueMaterializeUntil)
                {
                    yield return null;
                    if (version != _routeVersion || _droneVisual == null)
                    {
                        LogRouteStage("route abandoned after rescue", "return", version);
                        EndOwnFlight(version);
                        yield break;
                    }

                    UpdateCarriedItemTransforms();
                }
            }

            if (version != _routeVersion || _lastRouteMoveBlocked)
            {
                LogRouteStage("route abandoned after route", "return", version);
                EndOwnFlight(version);
                yield break;
            }

            LogRouteStage("return land", "return", version);
            CourierDroneRuntimeAssets.PlayLand(_droneVisual);
            _combatLandedUntil = Time.time + 0.35f;
            yield return new WaitForSeconds(0.35f);
            if (version != _routeVersion)
            {
                LogRouteStage("route abandoned after land", "return", version);
                EndOwnFlight(version);
                // #701 S9: PlayLand turned the light off and the order that cut the landing short
                // never lifts off, so the next check re-applies the auto light.
                ForceAutoFlashlightRefresh();
                yield break;
            }

            int recovered = DropCarriedScrap(command);
            LogRouteStage("return bank", "return", version, "recovered", recovered);
            // #806 S8: the drone parks at the ship drop and holds there (no follow loop) until SUMMON,
            // PILOT or a pointer order moves it; the owner is kept (-1 after an owner release).
            _mode = DroneMode.ParkedAtShip;
            _droneGroundPosition = command.DropPosition;
            _droneIsInside = command.DropIsInFactory;
            _isFollowingPlayer = false;
            // #806 S8 F3: a parked drone is neither seen nor heard, and enemies it pulled go back to their
            // own AI now (host only; a client has none).
            DroneSightThreats.Clear();
            ReleaseAllPulledEnemies();
            DisplayOwnerTip(command.PlayerId, recovered > 0 ? $"Delivered {recovered} scrap." : "Returned empty.", isWarning: recovered <= 0);
            CourierDroneRuntimeAssets.PlayLiftOff(_droneVisual);
            ForceAutoFlashlightRefresh();
            _combatLandedUntil = 0f;
            // #806 S8: parked, the flight is over; the host's later States apply here again.
            EndOwnFlight(version);
            // #701 S9: a peer that joined during the flight holds the drone where it joined; the
            // landed state reaches every peer from the host.
            if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer)
                BroadcastDroneState();
        }
    }
}
