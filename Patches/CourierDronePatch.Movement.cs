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
        // #782 W0: [Y4NGZ.Drone] nav instrument log state. Only the nav log helpers at the end of
        // this file read or write these; movement never does.
        private static string _navFollowBailReason;
        private static float _navFollowBailSince;
        private static bool _navFollowBailEpisodeLogged;
        private static string _navFollowBailLoggedReason;
        private static float _navFollowBailLoggedAt = float.NegativeInfinity;
        private static int _navFollowBailSkipped;
        private static string _navPathLogKind;
        private static int _navPathLogDetail;
        private static float _navPathLoggedAt = float.NegativeInfinity;
        private static int _navBlockedColliderId;
        private static float _navBlockedLoggedAt = float.NegativeInfinity;
        private static float _navDeflectLoggedAt = float.NegativeInfinity;
        private static float _navClimbBlockedLoggedAt = float.NegativeInfinity;
        private static float _navResampleMissLoggedAt = float.NegativeInfinity;
        private static float _navLevelTransferLoggedAt = float.NegativeInfinity;
        private static float _navLevelTransferBlockedLoggedAt = float.NegativeInfinity;
        private static float _navGroundResyncLoggedAt = float.NegativeInfinity;
        private static float _navSidestepLoggedAt = float.NegativeInfinity;
        private static float _navSidestepFailLoggedAt = float.NegativeInfinity;
        private static float _navLevelBackoffLoggedAt = float.NegativeInfinity;
        private static float _navLevelBackoffFailLoggedAt = float.NegativeInfinity;
        private static float _navPathSampleLevelLoggedAt = float.NegativeInfinity;
        private static float _navFetchMagnetSkipLoggedAt = float.NegativeInfinity;
        // #782: the entrance pair follow crosses through while its target is on the other side of the
        // factory (TryGetFollowEntrance), the drone side it was resolved for and its next re-resolve.
        private static bool _followEntranceResolved;
        private static int _followEntranceId;
        private static bool _followEntranceForInside;
        private static Vector3 _followEntranceNear;
        private static Vector3 _followEntranceNearGround;
        private static Vector3 _followEntranceFar;
        private static float _nextFollowEntranceResolveAt;
        private static int _followEntranceLoggedId = -1;
        // #782: set by UpdateOwnerFollow when the drone reached the near door; the follow routine that
        // called it runs the crossing before anything else moves the drone.
        private static bool _followEntranceTransitionRequested;
        // #782: when the current side change with no entrance pair began; 0 = none.
        private static float _followNoEntranceSince;
        // #782: follow repaths in a row with no complete path and no clear direct line.
        private static int _followPathFailureCount;
        private static float _followPathFailureSince;
        private static NavMeshPathStatus _followPathFailureStatus;
        // #782: one NavMeshPath and corner buffer for every follow repath, so a repath allocates nothing.
        private static NavMeshPath _followNavMeshPath;
        private static readonly Vector3[] FollowNavMeshCorners = new Vector3[FOLLOW_NAVMESH_CORNER_BUFFER];
        // #782: the reverse query (target to drone) of a follow repath whose forward path is not
        // complete; its corners reuse FollowNavMeshCorners.
        private static NavMeshPath _followReverseNavMeshPath;
        // #782: the no-progress stuck window measures toward its start target and along the follow
        // path; an episode is the run of windows without progress, and each stage (repath, nudge,
        // teleport) fires once per episode.
        private static Vector3 _stuckWindowStartTarget;
        private static float _stuckWindowStartPathRemaining = -1f;
        private static float _stuckEpisodeStartAt;
        private static bool _stuckNudgeIssued;
        // #782: the rescue each StuckRescueRelocateRoutine runs; a stale routine never clears a newer flag.
        private static int _followRescueSerial;
        // #782: when this peer's own follow last changed side (a crossing or a side-changing rescue);
        // a host State keeps the local side only FOLLOW_LOCAL_SIDE_KEEP_SECONDS after it.
        private static float _followLocalSideChangedAt = float.NegativeInfinity;
        // #782: when the rescue's materialize-in ends; a follow crossing (which hides the visual) waits for it.
        private static float _followRescueMaterializeUntil;
        // A flown correction of the follow toward a host State (or a Recall's start): the ground
        // it flies to (retained until the drone arrives, never drained), that ground's side, when it gives up
        // and relocates hidden there (0 = none) and the route version it belongs to.
        private static Vector3 _stateCorrectionTarget;
        private static bool _stateCorrectionInside;
        private static float _stateCorrectionDeadline;
        private static int _stateCorrectionVersion = -1;
        // Set by a follow State this non-host peer applied; while set, a follow target past
        // FOLLOW_WARP_DISTANCE holds the drone where the host's State put it instead of warping it.
        private static bool _followHeldByHostState;
        // Where the follow target stood, as this peer sees it, when the last follow State set
        // that hold (anchored: recorded; a State with no target resolved anchors at the next follow frame). The
        // hold releases once the target has moved DroneMovementRules.HoldReleaseTargetMovedMeters from there.
        private static Vector3 _followHeldTargetAnchor;
        private static bool _followHeldTargetAnchored;
        // A follow sidestep was running or started in the current stuck window.
        private static bool _stuckWindowSawSidestep;
        // The newest hidden placement (an entrance crossing, a hidden relocation, a route's ship-drop
        // relocation, a stuck rescue). Each start takes the next serial, so an older one still waiting exits
        // without writing the root or showing the drone (newest placement wins); hiding: that newest one still
        // keeps the drone hidden, in route version _placementVersion (IsHiddenPlacementRunning).
        private static int _placementSerial;
        private static bool _placementHiding;
        private static int _placementVersion;
        // The hidden relocation in progress (HiddenRelocationRoutine): whether it runs (a newer
        // hidden placement ends it), the route version it belongs to and where it puts the drone (a pilot copy
        // goes to the latest pose); a request in the same version while it runs only moves its destination.
        // Settle, when set, is the follow's settle at the placement.
        private static bool _hiddenRelocateActive;
        private static int _hiddenRelocateVersion;
        private static Vector3 _hiddenRelocateGround;
        private static bool _hiddenRelocateInside;
        private static bool _hiddenRelocateToPilotPose;
        private static bool? _hiddenRelocateSettle;
        private static string _hiddenRelocateReason;
        // The stuck rescue that owns placement (StuckRescueRelocateRoutine, dissolving or
        // hidden, not yet placed): its placement serial (-1 = none; IsStuckRescueRunning), and the newest
        // relocation request taken while it runs (a newer host State): the rescue places that ground, side and
        // settle instead of its own point.
        private static int _rescuePlacement = -1;
        private static bool _rescueRetargeted;
        private static Vector3 _rescueRetargetGround;
        private static bool _rescueRetargetInside;
        private static bool? _rescueRetargetSettle;
        private static string _rescueRetargetReason;
        // The follow entrance crossing that owns placement (FollowThroughEntrance, hidden, not
        // yet placed): its placement serial (-1 = none; IsFollowCrossingRunning), the side it crosses to and the
        // ground it places, read at placement time (the far door, or the newest follow State on that side).
        private static int _crossingPlacement = -1;
        private static bool _crossingInside;
        private static Vector3 _crossingGround;
        // Counts the follow States this peer took as corrections (ApplyFollowStateCorrection, a
        // crossing retarget); a follow crossing that took one keeps that State's correction and hold.
        private static int _followStateSerial;
        // Until when a rescue's dissolve-out runs (plus FOLLOW_RESCUE_DISSOLVE_MARGIN_SECONDS); a
        // hidden relocation waits it out, as it waits out the materialize-in.
        private static float _followRescueDissolveUntil;
        // The root the last bobbed or swayed flight write set and the offset it added there, so a
        // travel delta from that root leaves the bob out.
        private static Vector3 _lastFlightRoot;
        private static Vector3 _lastFlightRootOffset;
        // #782 A2: while a level transfer runs (until this time) the follow step holds its XZ and
        // climbs or descends to the new level's hover; 0 = none.
        private static float _followLevelTransferUntil;
        // #782 A2: the waypoint the last follow step steered at, for the stuck stage line.
        private static Vector3 _followLastWaypoint;
        // #782 A2: the last head-on block of a follow step (its hit, its move direction and when), and
        // the sidestep around it: the side point, then the pass point beside the obstacle, steered at
        // until the hold ends (0 = none); one attempt per FOLLOW_SIDESTEP_INTERVAL.
        private static RaycastHit _followHeadOnHit;
        private static Vector3 _followHeadOnDirection;
        private static float _followHeadOnAt = float.NegativeInfinity;
        private static Vector3 _followSidestepSide;
        private static Vector3 _followSidestepPass;
        private static float _followSidestepUntil;
        private static float _nextFollowSidestepAt;
        // #782 A2: the back-off of a blocked up transfer: its spot on the drone's level, the waypoint
        // the transfer there climbs to, until when the drone steers at the spot (0 = none) and the next
        // attempt; and the level hold after an up transfer, at its waypoint's height while the drone
        // flies on to it, until this time (0 = none).
        private static Vector3 _followLevelBackoffGround;
        private static Vector3 _followLevelBackoffWaypoint;
        private static float _followLevelBackoffUntil;
        private static float _nextFollowLevelBackoffAt;
        private static Vector3 _followLevelHoldWaypoint;
        private static float _followLevelHoldUntil;
        // #782 A2: back-offs started since the last stuck reset (at most
        // FOLLOW_LEVEL_BACKOFF_MAX_PER_EPISODE), and whether one restarted the stuck window since the
        // last credited progress (a back-off restarts it at most once, so a back-off loop escalates).
        private static int _followLevelBackoffCount;
        private static bool _followLevelBackoffWindowRestarted;
        // #782 A2: the validated ship dock and the owner pose it was resolved for.
        private static Vector3 _shipDockCached;
        private static Vector3 _shipDockCacheOwner;
        private static float _shipDockCacheYaw;
        private static float _shipDockCachedAt = float.NegativeInfinity;
        // #782 A2: the dock spots tried around an owner in the ship, in the owner's frame (x right,
        // y forward): right-back (the old fixed dock) first, then left-back, back, right, left,
        // right-forward, left-forward.
        private static readonly Vector2[] ShipDockOffsets =
        {
            new Vector2(1.05f, -0.55f),
            new Vector2(-1.05f, -0.55f),
            new Vector2(0f, -1.15f),
            new Vector2(1.15f, 0f),
            new Vector2(-1.15f, 0f),
            new Vector2(1.05f, 0.55f),
            new Vector2(-1.05f, 0.55f),
        };

        private static void StartIdleFollow(int version)
        {
            ResetForIdleFollow();
            RunIdleFollow(version);
        }

        /// <summary>
        /// StartIdleFollow's reset, apart so an order (Recall) installs its start correction or
        /// hidden relocation after it and before RunIdleFollow, whose first follow step runs at once.
        /// </summary>
        private static void ResetForIdleFollow()
        {
            _followSettled = false;
            ClearFollowPathCache();
            ResetFollowMovementState();
        }

        /// <summary>Starts the follow routine of version; its first follow step runs at once.</summary>
        private static void RunIdleFollow(int version)
        {
            StartCoroutineOnAvailableHost(IdleFollowRoutine(version));
        }

        private static IEnumerator IdleFollowRoutine(int version)
        {
            while (version == _routeVersion && _mode == DroneMode.IdleAtPlayer)
            {
                RunFollowFrame();
                if (_followEntranceTransitionRequested)
                {
                    yield return FollowThroughEntrance(version);
                    continue;
                }

                yield return null;
            }

            _isFollowingPlayer = false;
        }

        private static IEnumerator GuardFollowRoutine(int version)
        {
            while (version == _routeVersion && _mode == DroneMode.GuardingPlayer)
            {
                RunFollowFrame();
                if (_followEntranceTransitionRequested)
                {
                    yield return FollowThroughEntrance(version);
                    continue;
                }

                yield return null;
            }

            _isFollowingPlayer = false;
        }

        /// <summary>
        /// One follow frame of IdleFollowRoutine or GuardFollowRoutine: the follow step
        /// (UpdateOwnerFollow), then, after the frame's movement, moving or settled, the host's follow-leave State
        /// (SendFollowLeaveState, its one call site).
        /// </summary>
        private static void RunFollowFrame()
        {
            UpdateOwnerFollow();
            SendFollowLeaveState();
        }

        private static void UpdateOwnerFollow()
        {
            _followEntranceTransitionRequested = false;
            if (_droneVisual == null)
                return;

            if (_mode != DroneMode.IdleAtPlayer && _mode != DroneMode.GuardingPlayer)
            {
                _isFollowingPlayer = false;
                _followSettled = false;
                ClearFollowPathCache();
                ResetFollowStuckState();
                ClearFollowEntrance();
                ClearFollowBailLog();
                // A mode change out of follow and guard ends a flown State correction and the
                // host-State hold.
                ClearStateCorrection();
                ClearFollowHostStateHold();
                UpdateCarriedItemTransforms();
                return;
            }
            // #701 S9: the guard anchor while it is alive and controlled, else the owner.
            PlayerControllerB owner = ResolveFollowTarget();
            if (owner == null || owner.isPlayerDead || owner.transform == null)
            {
                LogFollowBail(DescribeFollowOwnerBail(owner), owner, _droneGroundPosition, Vector3.zero);
                _isFollowingPlayer = false;
                _followSettled = false;
                ClearFollowPathCache();
                ResetFollowStuckState();
                ClearFollowEntrance();
                UpdateCarriedItemTransforms();
                return;
            }

            // #782: a teleport rescue is about to relocate the drone; it holds still until it lands.
            // A hidden relocation holds the same gate until it places the drone.
            if (_stuckRescueActive)
            {
                _isFollowingPlayer = false;
                UpdateCarriedItemTransforms();
                return;
            }

            Vector3 currentGround = CurrentDroneGroundPositionOr(_droneGroundPosition);
            if (currentGround == Vector3.zero)
            {
                // #782: a drone with no ground position (a spawn that found no NavMesh) cannot path
                // anywhere; it appears at the follow point on the target's side instead of waiting.
                PlaceDroneAtFollowPoint(owner);
                return;
            }

            // A visual off its ground's flight point by more than the visible step (an external
            // ground write: a host State that changed the mode into follow, a pickup) reaches it as a flown
            // correction or a hidden relocation, never a jump. It runs before this frame's correction step, so
            // steady follow (visual XZ within IDLE_SWAY_DRIFT_AMPLITUDE of the ground) never trips it.
            if (ResyncFollowVisual(ref currentGround))
            {
                _isFollowingPlayer = false;
                UpdateCarriedItemTransforms();
                return;
            }

            // A pending flown State correction flies the drone toward the host's destination
            // this frame in place of the follow's own steering; past its deadline it relocates the drone hidden.
            if (StepFollowStateCorrection(currentGround))
            {
                _isFollowingPlayer = false;
                UpdateCarriedItemTransforms();
                return;
            }

            // #782: a target on the other side of the factory is followed through an entrance: the
            // drone flies to the near door of the chosen pair and the follow routine crosses there.
            bool entranceApproach = owner.isInsideFactory != _droneIsInside;
            Vector3 targetGround;
            if (entranceApproach)
            {
                if (!TryGetFollowEntrance(owner, currentGround, out Vector3 nearGround))
                {
                    LogFollowBail("side change without entrance", owner, currentGround, Vector3.zero);
                    _isFollowingPlayer = false;
                    _followSettled = false;
                    ClearFollowPathCache();
                    ResetFollowStuckState();
                    // A rescue started here may already have moved the visual; no sway pulls it back.
                    if (!UpdateNoEntranceRescue(owner))
                        ApplyIdleSway(currentGround, owner);
                    UpdateCarriedItemTransforms();
                    return;
                }

                if (IsAtFollowEntrance(currentGround, nearGround))
                {
                    LogFollowResumed();
                    _isFollowingPlayer = false;
                    _followEntranceTransitionRequested = true;
                    UpdateCarriedItemTransforms();
                    return;
                }

                targetGround = nearGround;
            }
            else
            {
                ClearFollowEntrance();
                targetGround = FindDroneFollowPosition(owner);
                if (targetGround == Vector3.zero)
                {
                    LogFollowBail("zero target", owner, currentGround, targetGround);
                    _isFollowingPlayer = false;
                    ResetFollowStuckState();
                    ApplyIdleSway(currentGround, owner);
                    UpdateCarriedItemTransforms();
                    return;
                }
            }

            float distanceToTarget = Vector3.Distance(currentGround, targetGround);
            // A target past FOLLOW_WARP_DISTANCE warps the drone there hidden; a non-host
            // peer whose last follow State put the drone where it is holds it there instead (its own view of the
            // target is what is far) until that view shows the target live: moved
            // DroneMovementRules.HoldReleaseTargetMovedMeters (horizontal metres) from where it stood when that
            // State came, or back within FOLLOW_WARP_DISTANCE; or until the host's next State re-arms it at the
            // new point. No time ends it. It never holds for the local player (this peer sees it exactly) nor in
            // an entrance approach (the crossing it waits for sends no State); a released hold is dropped.
            if (_followHeldByHostState && !_followHeldTargetAnchored)
            {
                _followHeldTargetAnchor = owner.transform.position;
                _followHeldTargetAnchored = true;
            }
            float targetMovedSinceHold = _followHeldByHostState ? HorizontalDistance(owner.transform.position, _followHeldTargetAnchor) : 0f;
            bool hostStateHold = DroneMovementRules.IsHostStateHoldActive(_followHeldByHostState, targetMovedSinceHold, owner == ResolveLocalPlayer(), entranceApproach);
            if (_followHeldByHostState && !hostStateHold)
                ClearFollowHostStateHold();
            DroneMovementRules.FarFollowAction farAction = DroneMovementRules.ClassifyFarFollow(distanceToTarget, FOLLOW_WARP_DISTANCE, IsServerAuthority(), hostStateHold);
            if (farAction == DroneMovementRules.FarFollowAction.Warp)
            {
                LogFollowResumed();
                _isFollowingPlayer = false;
                ClearFollowPathCache();
                // An entrance approach never settles; the next frame crosses at the near door. A
                // SUMMON flight ends where the drone settles by its owner. Both apply when the hidden
                // relocation places the drone.
                RequestHiddenRelocation(targetGround, _droneIsInside, "follow warp", !entranceApproach);
                UpdateCarriedItemTransforms();
                return;
            }

            if (farAction == DroneMovementRules.FarFollowAction.HoldAtHostState)
            {
                LogFollowBail("far target held at host state", owner, currentGround, targetGround);
                _isFollowingPlayer = false;
                ResetFollowStuckState();
                ApplyIdleSway(currentGround, owner);
                UpdateCarriedItemTransforms();
                return;
            }

            if (distanceToTarget <= FOLLOW_WARP_DISTANCE)
                ClearFollowHostStateHold();

            if (entranceApproach)
            {
                _followSettled = false;
            }
            else
            {
                if (_followSettled)
                {
                    if (distanceToTarget <= FOLLOW_RECHASE_DISTANCE)
                    {
                        LogFollowResumed();
                        _isFollowingPlayer = false;
                        ResetFollowStuckState();
                        ApplyIdleSway(currentGround, owner);
                        UpdateCarriedItemTransforms();
                        return;
                    }

                    _followSettled = false;
                }

                if (distanceToTarget <= FOLLOW_SETTLE_DISTANCE)
                {
                    LogFollowResumed();
                    _isFollowingPlayer = false;
                    _followSettled = true;
                    // #806 S8 F6: a SUMMON flight ends where the drone settles by its owner.
                    _summonFlightRouteVersion = -1;
                    ClearFollowPathCache();
                    ResetFollowStuckState();
                    ApplyIdleSway(currentGround, owner);
                    UpdateCarriedItemTransforms();
                    return;
                }
            }

            _isFollowingPlayer = true;
            bool shipDock = !entranceApproach && IsPlayerInShip(owner);
            List<Vector3> path = GetFollowPath(currentGround, targetGround, shipDock);
            if (TryStartPathFailureRescue(owner))
            {
                UpdateCarriedItemTransforms();
                return;
            }

            Vector3 nextTarget = SelectFollowWaypoint(path, currentGround, targetGround);
            // A sidestep running into this frame marks the stuck window, even one that ends here.
            if (_followSidestepUntil > 0f)
                _stuckWindowSawSidestep = true;
            // #782 A2: a sidestep in flight steers around its head-on block before the path resumes.
            if (TryAdvanceSidestep(currentGround, ref _followSidestepSide, ref _followSidestepPass, ref _followSidestepUntil, out Vector3 sidestepTarget))
                nextTarget = sidestepTarget;
            // #782 A2: a blocked up transfer's back-off steers at its spot on the drone's level; the
            // transfer starts there.
            bool backoffReached = AdvanceLevelBackoff(currentGround, ref nextTarget);
            _followLastWaypoint = nextTarget;
            LogFollowResumed();
            float speed = distanceToTarget > FOLLOW_CATCHUP_DISTANCE ? FOLLOW_SPEED * 1.55f : FOLLOW_SPEED;
            Vector3 previousPosition = _droneVisual.transform.position;
            // The step runs in base space (the root without the bob or sway the last frame added):
            // it is smoothed and its collision sweeps start from there, so a blocked sweep returns a base and
            // neither the motion nor the facing delta carries the bob.
            Vector3 previousBase = WithoutLastFlightOffset(previousPosition);
            Vector3 nextGround = currentGround;
            bool levelTransfer = Time.time < _followLevelTransferUntil;
            // #782 A2: a ground written from outside the transfer (a rescue, a host State) moved the
            // drone's XZ off its flight column; the transfer ends and the normal swept step takes over.
            if (levelTransfer && HorizontalDistance(previousPosition, nextGround) > FOLLOW_LEVEL_TRANSFER_XZ_JUMP)
            {
                _followLevelTransferUntil = 0f;
                _followLevelHoldUntil = 0f;
                levelTransfer = false;
            }

            bool levelHold = false;
            if (!levelTransfer)
            {
                // #782 A2: a steep waypoint (a corner on the level just above or below) is approached
                // across the drone's own level, so its height does not starve the horizontal step;
                // within reach the drone transfers to that level.
                bool steepWaypoint = IsSteepFollowWaypoint(currentGround, nextTarget);
                Vector3 stepTarget = steepWaypoint ? new Vector3(nextTarget.x, currentGround.y, nextTarget.z) : nextTarget;
                nextGround = Vector3.SmoothDamp(
                    currentGround,
                    stepTarget,
                    ref _followSmoothVelocity,
                    FOLLOW_MOVE_SMOOTH_TIME,
                    speed,
                    Time.deltaTime);
                // #782 A2: after an up transfer the ground keeps the new level while the drone flies on
                // to the waypoint, so the re-snap never drops it back under a cliff lip.
                levelHold = IsFollowLevelHeld(currentGround, nextTarget);
                nextGround = HoldFollowLevel(ResampleMoveGroundPoint(nextGround, currentGround), levelHold);
                Vector3 transferWaypoint = backoffReached ? _followLevelBackoffWaypoint : nextTarget;
                if (backoffReached || steepWaypoint)
                {
                    if (TryStartFollowLevelTransfer(previousBase, currentGround, transferWaypoint, backoffReached))
                    {
                        levelTransfer = true;
                        nextGround = new Vector3(currentGround.x, transferWaypoint.y, currentGround.z);
                        // The climb or descent gains nothing horizontally, so its window restarts; the
                        // stuck episode stays, so repeated transfers still escalate to the rescue.
                        StartStuckWindow(nextGround, targetGround, Time.time);
                    }
                    else if (_followLevelBackoffUntil > 0f && !_followLevelBackoffWindowRestarted)
                    {
                        // #782 A2: the blocked climb started a back-off, which gains nothing toward the
                        // target either; only the first back-off since credited progress restarts the
                        // window, so repeated back-offs still escalate to the rescue.
                        _followLevelBackoffWindowRestarted = true;
                        StartStuckWindow(currentGround, targetGround, Time.time);
                    }
                }
            }

            Vector3 nextBasePosition;
            if (levelTransfer)
            {
                // #782 A2: a level transfer moves straight up or down the column it swept clear, with
                // no sideways step, and ends within the settle height of its new hover or where that
                // column stops it.
                nextBasePosition = ToSmoothedFlightPosition(nextGround, previousBase.y);
                nextBasePosition.y = ClampVerticalFlightMove(previousBase, nextBasePosition.y, out bool verticalBlocked);
                if (verticalBlocked)
                {
                    _followLevelTransferUntil = 0f;
                    _followLevelHoldUntil = 0f;
                }
                else if (Mathf.Abs(ToHoverFlightPosition(nextGround).y - nextBasePosition.y) <= FOLLOW_LEVEL_TRANSFER_SETTLE_HEIGHT)
                {
                    _followLevelTransferUntil = 0f;
                    // #782 A2: the level hold after an up transfer runs from the transfer's end.
                    if (_followLevelHoldUntil > 0f)
                        _followLevelHoldUntil = Time.time + FOLLOW_LEVEL_HOLD_SECONDS;
                }
            }
            else
            {
                Vector3 hoverGround = ResolveHoverGround(nextGround, nextTarget);
                nextBasePosition = ToSmoothedFlightPosition(hoverGround, previousBase.y);
                // #782 A2: the step's vertical part is swept before the clutter cast moves it sideways.
                nextBasePosition.y = ClampVerticalFlightMove(previousBase, nextBasePosition.y, out _);
                if (TryResolveClutterMove(previousBase, nextBasePosition, hoverGround, out Vector3 adjustedPosition, out bool clutterBlocked, out RaycastHit blockHit))
                {
                    Vector3 sweptPosition = nextBasePosition;
                    nextBasePosition = ClampClutterVerticalMove(previousBase, nextBasePosition.y, adjustedPosition);
                    // A clutter climb ramps at most VisibleStepMaxMeters a frame from the base the step
                    // started from, rising at that XZ until it is at the height its advance was swept at.
                    nextBasePosition = CapClutterHeightStep(nextBasePosition, sweptPosition.y, previousBase);
                    nextGround = HoldFollowLevel(ResampleMoveGroundPoint(new Vector3(nextBasePosition.x, nextGround.y, nextBasePosition.z), currentGround), levelHold);
                    MatchHorizontalVelocityToTravel(ref _followSmoothVelocity, currentGround, nextGround);
                    if (clutterBlocked)
                        OnFollowStepBlocked(previousBase, sweptPosition, currentGround, nextTarget, blockHit);
                }
            }

            nextGround = ResyncGroundUnderFlight(nextBasePosition, nextGround);
            // The facing delta runs base to base; the bob or sway the last frame added stays out.
            Vector3 nextPosition = ApplyFlightBob(nextBasePosition);
            _droneVisual.transform.position = nextPosition;
            Vector3 delta = nextBasePosition - previousBase;
            FaceTravelDirection(_droneVisual.transform, delta.x, delta.y, delta.z);
            _droneGroundPosition = nextGround;
            UpdateFollowStuckRescue(owner, _droneGroundPosition, targetGround, distanceToTarget, entranceApproach);
            UpdateCarriedItemTransforms();
        }

        /// <summary>
        /// #782: the crossing UpdateOwnerFollow requested at the near door of the chosen entrance
        /// pair. Runs the same transition a route uses, to the far door on the target's side, then
        /// starts the follow there fresh.
        /// </summary>
        private static IEnumerator FollowThroughEntrance(int version)
        {
            _followEntranceTransitionRequested = false;
            _isFollowingPlayer = false;
            if (Time.time < _followRescueMaterializeUntil)
            {
                // #782: hiding the visual stops a running dissolve part-way, so the rescue's
                // materialize-in plays out first; the crossing must then still be wanted.
                while (Time.time < _followRescueMaterializeUntil)
                {
                    yield return null;
                    if (version != _routeVersion || _droneVisual == null)
                        yield break;
                }

                PlayerControllerB target = ResolveFollowTarget();
                if ((_mode != DroneMode.IdleAtPlayer && _mode != DroneMode.GuardingPlayer)
                    || target == null
                    || target.isInsideFactory == _droneIsInside
                    || !_followEntranceResolved
                    || _followEntranceForInside != _droneIsInside)
                    yield break;
            }

            Vector3 far = _followEntranceFar;
            bool toInside = !_droneIsInside;
            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] follow entrance id={0} near={1} far={2} toInside={3}",
                _followEntranceId,
                FormatNavVector(_followEntranceNear),
                FormatNavVector(far),
                toInside));
            // The crossing is the newest hidden placement until a newer one supersedes it.
            int placement = StartHiddenPlacement();
            // Until it places the drone, a follow State on its side retargets it
            // (ApplyCrossingState); a State taken from here on keeps its correction and hold past the crossing.
            _crossingPlacement = placement;
            _crossingGround = far;
            _crossingInside = toInside;
            int stateSerial = _followStateSerial;
            yield return TransitionThroughEntrance(far, toInside, version, placement);
            if (version != _routeVersion)
            {
                // An order that cut the crossing short while the drone was hidden: only a route
                // (SEND HOME) hides it again itself, so every other mode shows it. Never while
                // a newer hidden placement keeps it hidden (ShowDroneAfterCutHide).
                ShowDroneAfterCutHide();
                yield break;
            }

            // A newer hidden placement (a hidden relocation a State started, even in the crossing's
            // visible end) owns the drone, the follow gate it set and the follow reset at its placement; the
            // crossing ends without touching them.
            if (!IsCurrentPlacement(placement))
                yield break;

            _followSettled = false;
            ClearFollowPathCache();
            ResetFollowMovementState(keepHostState: _followStateSerial != stateSerial);
            // #782: a host State from before the host's own crossing must not undo this one.
            _followLocalSideChangedAt = Time.time;
        }

        /// <summary>
        /// The entrance transition of a route or a follow crossing: hide, move to the door on the
        /// other side, take that side, show again. A version change while hidden ends it there;
        /// so does a newer hidden placement (placement, from StartHiddenPlacement, no longer current). Either
        /// way the drone is neither moved nor shown here.
        /// </summary>
        private static IEnumerator TransitionThroughEntrance(Vector3 toGround, bool toInside, int version, int placement)
        {
            if (_droneVisual == null)
            {
                EndHiddenPlacement(placement);
                yield break;
            }

            _droneVisual.SetActive(false);
            yield return new WaitForSeconds(DroneMovementRules.HiddenRelocateSeconds);
            if (version != _routeVersion || _droneVisual == null || !IsCurrentPlacement(placement))
            {
                EndHiddenPlacement(placement);
                yield break;
            }

            // A follow crossing reads its destination now; a follow State on its side may have
            // retargeted it while the drone was hidden (ApplyCrossingState). A local copy: the Harmony analyzer
            // flags writes to this class's parameters (Harmony003).
            Vector3 placeGround = toGround;
            if (placement == _crossingPlacement)
            {
                placeGround = _crossingGround;
                _crossingPlacement = -1;
            }

            _droneVisual.transform.position = ToFlightPosition(placeGround);
            _droneGroundPosition = placeGround;
            _droneIsInside = toInside;
            UpdateCarriedItemTransforms();
            EndHiddenPlacement(placement);
            _droneVisual.SetActive(true);
            yield return new WaitForSeconds(0.08f);
        }

        /// <summary>A hidden relocation of the current route version is running (not yet placed, ended or superseded).</summary>
        private static bool IsHiddenRelocationRunning()
        {
            return _hiddenRelocateActive && _hiddenRelocateVersion == _routeVersion && _droneVisual != null;
        }

        /// <summary>
        /// A follow entrance crossing of the current route version owns placement: hidden, not
        /// yet placed, and no newer hidden placement started since.
        /// </summary>
        private static bool IsFollowCrossingRunning()
        {
            return _crossingPlacement >= 0
                && _crossingPlacement == _placementSerial
                && _placementVersion == _routeVersion
                && _droneVisual != null;
        }

        /// <summary>
        /// A stuck rescue of the current route version owns placement: dissolving or hidden,
        /// not yet placed, and no newer hidden placement started since.
        /// </summary>
        private static bool IsStuckRescueRunning()
        {
            return _rescuePlacement >= 0
                && _rescuePlacement == _placementSerial
                && _placementVersion == _routeVersion
                && _droneVisual != null;
        }

        /// <summary>The running stuck rescue places this ground, side and settle instead of its own point.</summary>
        private static void RetargetStuckRescue(Vector3 ground, bool toInside, string reason, bool? settleFollow)
        {
            _rescueRetargetSettle = settleFollow ?? (_rescueRetargeted ? _rescueRetargetSettle : null);
            _rescueRetargeted = true;
            _rescueRetargetGround = ground;
            _rescueRetargetInside = toInside;
            _rescueRetargetReason = reason;
        }

        /// <summary>
        /// Starts a hidden placement (an entrance crossing, a hidden relocation, a route's ship-drop
        /// relocation, a stuck rescue) in the current route version and returns its serial. It is the newest:
        /// every older one, a running hidden relocation included, exits without writing the root or showing
        /// the drone; one this start belongs to marks itself running again.
        /// </summary>
        private static int StartHiddenPlacement()
        {
            _placementHiding = true;
            _placementVersion = _routeVersion;
            _hiddenRelocateActive = false;
            return ++_placementSerial;
        }

        /// <summary>No newer hidden placement has started since placement; it may still write the root.</summary>
        private static bool IsCurrentPlacement(int placement)
        {
            return placement == _placementSerial;
        }

        /// <summary>Placement no longer keeps the drone hidden (shown again, or ended); a superseded one changes nothing.</summary>
        private static void EndHiddenPlacement(int placement)
        {
            if (placement == _placementSerial)
                _placementHiding = false;
        }

        /// <summary>The newest hidden placement of the current route version keeps the drone hidden; nothing else shows it.</summary>
        private static bool IsHiddenPlacementRunning()
        {
            return _placementHiding && _placementVersion == _routeVersion && _droneVisual != null;
        }

        /// <summary>The drone is reset: every hidden placement and the hidden relocation end without a move.</summary>
        private static void CancelHiddenPlacements()
        {
            _placementSerial++;
            _placementHiding = false;
            _hiddenRelocateActive = false;
        }

        /// <summary>
        /// Moves the drone a distance it must not cover visibly in one frame (a far host State, a
        /// follow warp, a visual resync, a no-ground placement, a correction past its deadline, a far pilot pose,
        /// an order's far start) the way an entrance crossing does: hidden for
        /// DroneMovementRules.HiddenRelocateSeconds (HiddenRelocationRoutine). settleFollow, when set, is the
        /// follow's settle at the placement; toPilotPose places a pilot copy at the latest pose.
        /// DroneMovementRules.ClassifyRelocationRequest decides. Start begins one. Retarget hands the destination
        /// to the hidden placement of this route version: a hidden relocation moves its destination, a stuck
        /// rescue places it instead of its own point (RetargetStuckRescue), and any other (an entrance crossing)
        /// is superseded by a hidden relocation started here, which sets the side from its own destination.
        /// Refused (no visual, or no destination) logs a Debug line. True when accepted (Start or Retarget); a
        /// caller counts a State correction only then.
        /// </summary>
        private static bool RequestHiddenRelocation(Vector3 ground, bool toInside, string reason, bool? settleFollow, bool toPilotPose = false)
        {
            bool relocationRunning = IsHiddenRelocationRunning();
            bool rescueRunning = IsStuckRescueRunning();
            DroneMovementRules.RelocationRequestOutcome outcome = DroneMovementRules.ClassifyRelocationRequest(
                _droneVisual != null,
                relocationRunning || IsHiddenPlacementRunning(),
                rescueRunning);
            if (outcome == DroneMovementRules.RelocationRequestOutcome.Refused || (!toPilotPose && ground == Vector3.zero))
            {
                if (IsDroneDebugLogEnabled())
                {
                    Plugin.Log?.LogDebug(string.Format(
                        CultureInfo.InvariantCulture,
                        "[Y4NGZ.Drone] hidden relocate refused {0} visual={1} to {2}",
                        reason ?? "-",
                        _droneVisual != null,
                        FormatNavVector(ground)));
                }
                return false;
            }

            if (outcome == DroneMovementRules.RelocationRequestOutcome.Retarget)
            {
                if (relocationRunning)
                {
                    SetHiddenRelocationDestination(ground, toInside, reason, settleFollow ?? _hiddenRelocateSettle, toPilotPose);
                    return true;
                }

                if (rescueRunning)
                {
                    RetargetStuckRescue(ground, toInside, reason, settleFollow);
                    return true;
                }
            }

            StartCoroutineOnAvailableHost(BeginHiddenRelocation(ground, toInside, reason, settleFollow, toPilotPose));
            return true;
        }

        /// <summary>
        /// Starts a hidden relocation in the current route version and returns its routine (a SEND
        /// HOME start yields it). It is the newest hidden placement (StartHiddenPlacement): a running entrance
        /// crossing or older relocation is superseded, and the relocation sets the side from its own
        /// destination. Follow holds from here, on the stuck rescue's serial-guarded gate, until it ends.
        /// </summary>
        private static IEnumerator BeginHiddenRelocation(Vector3 ground, bool toInside, string reason, bool? settleFollow, bool toPilotPose = false)
        {
            SetHiddenRelocationDestination(ground, toInside, reason, settleFollow, toPilotPose);
            int placement = StartHiddenPlacement();
            _hiddenRelocateActive = true;
            _hiddenRelocateVersion = _routeVersion;
            int rescueSerial = ++_followRescueSerial;
            _stuckRescueActive = true;
            return HiddenRelocationRoutine(placement, rescueSerial, _routeVersion);
        }

        private static void SetHiddenRelocationDestination(Vector3 ground, bool toInside, string reason, bool? settleFollow, bool toPilotPose)
        {
            _hiddenRelocateGround = ground;
            _hiddenRelocateInside = toInside;
            _hiddenRelocateReason = reason;
            _hiddenRelocateSettle = settleFollow;
            _hiddenRelocateToPilotPose = toPilotPose;
        }

        /// <summary>
        /// The hidden relocation, modelled on TransitionThroughEntrance: hide, wait
        /// DroneMovementRules.HiddenRelocateSeconds, place (PlaceHiddenRelocation), show. A rescue's dissolve
        /// plays out first, since a hide would stop it part-way. An order that changed the route version or a
        /// visual gone ends it without a move, the drone shown again where it was unless the new order owns its
        /// visibility (ShowDroneAfterCutHide); a newer hidden placement ends it without a move or a show.
        /// </summary>
        private static IEnumerator HiddenRelocationRoutine(int placement, int rescueSerial, int version)
        {
            while (_droneVisual != null
                && version == _routeVersion
                && IsCurrentPlacement(placement)
                && (Time.time < _followRescueMaterializeUntil || Time.time < _followRescueDissolveUntil))
                yield return null;

            // Hidden for HiddenRelocateSeconds and through the frame before the placement: a
            // stale routine that shows the visual meanwhile is hidden again the next frame, and the placement
            // waits for a frame that starts with it hidden, so the move is never seen.
            float placeAt = Time.time + DroneMovementRules.HiddenRelocateSeconds;
            while (_droneVisual != null && version == _routeVersion && IsCurrentPlacement(placement))
            {
                bool shown = _droneVisual.activeSelf;
                if (shown)
                    _droneVisual.SetActive(false);
                else if (Time.time >= placeAt)
                    break;

                yield return null;
            }

            bool current = IsCurrentPlacement(placement);
            if (current)
            {
                _hiddenRelocateActive = false;
                EndHiddenPlacement(placement);
            }
            if (!current || _droneVisual == null || version != _routeVersion)
            {
                EndFollowRescue(rescueSerial);
                if (current)
                    ShowDroneAfterCutHide();
                yield break;
            }

            PlaceHiddenRelocation();
            EndFollowRescue(rescueSerial);
        }

        /// <summary>
        /// The placement of a hidden relocation, with StuckRescueRelocateRoutine's state updates
        /// (ground, side, flight position, follow caches, stuck state) and the flown correction ended.
        /// </summary>
        private static void PlaceHiddenRelocation()
        {
            Vector3 previousRoot = _droneVisual.transform.position;
            bool previousInside = _droneIsInside;
            Vector3 ground;
            Vector3 root;
            bool inside;
            if (_hiddenRelocateToPilotPose)
            {
                // A pilot copy goes to the latest pose, which may have arrived while it was hidden.
                ground = _pilotPoseGround;
                root = _pilotPoseTarget;
                inside = _pilotPoseInside;
            }
            else
            {
                ground = ResampleGroundPoint(_hiddenRelocateGround, _hiddenRelocateGround);
                root = ToFlightPosition(ground);
                inside = _hiddenRelocateInside;
            }

            _droneGroundPosition = ground;
            _droneIsInside = inside;
            // #782: a host State from before this peer's side change must not undo it.
            if (inside != previousInside)
                _followLocalSideChangedAt = Time.time;
            _droneVisual.transform.position = root;
            _followSmoothVelocity = Vector3.zero;
            _followLevelTransferUntil = 0f;
            _followLevelHoldUntil = 0f;
            _dynamicHoverHeight = VISUAL_FLIGHT_HEIGHT;
            ClearFollowPathCache();
            ClearFollowEntrance();
            ResetFollowStuckState();
            ClearStateCorrection();
            _pilotPoseFollowing = false;
            if (_hiddenRelocateSettle.HasValue)
            {
                _followSettled = _hiddenRelocateSettle.Value;
                // #806 S8 F6: a SUMMON flight ends where the drone settles by its owner.
                if (_followSettled)
                    _summonFlightRouteVersion = -1;
            }

            _droneVisual.SetActive(true);
            UpdateCarriedItemTransforms();
            _movementCounters.RecordHiddenRelocation();
            if (IsDroneDebugLogEnabled())
            {
                Plugin.Log?.LogDebug(string.Format(
                    CultureInfo.InvariantCulture,
                    "[Y4NGZ.Drone] hidden relocate {0} {1:F1} m inside {2}->{3}",
                    _hiddenRelocateReason ?? "-",
                    Vector3.Distance(previousRoot, root),
                    previousInside,
                    inside));
            }
        }

        /// <summary>
        /// A hide an order cut short (a crossing, a hidden relocation, a stuck rescue with no
        /// dissolve) shows the drone again where it is, as FollowThroughEntrance does: only a route (SEND HOME)
        /// hides and shows it itself, and a newer hidden placement keeps it hidden until it places it.
        /// </summary>
        private static void ShowDroneAfterCutHide()
        {
            if (_droneVisual != null
                && !_droneVisual.activeSelf
                && !IsHiddenPlacementRunning()
                && _mode != DroneMode.NotSpawned
                && _mode != DroneMode.ReturningToShip)
                _droneVisual.SetActive(true);
        }

        /// <summary>
        /// How an existing visual reaches targetGround for an order's start (SEND HOME, Recall) or a
        /// parked State: DroneMovementRules.ClassifyCorrection of the ground gap from the drone's own ground
        /// (none: HiddenRelocate), lineClear an IsFlightLineClear sweep from the visual, run only for a gap the
        /// drone could fly. An Ignore whose root would still move more than VisibleStepMaxMeters (a hover height
        /// off the target's flight point) is flown, or relocated hidden without a clear line.
        /// </summary>
        private static DroneMovementRules.CorrectionAction ClassifyStartPlacement(Vector3 targetGround, bool sideChanged)
        {
            Vector3 localGround = _droneGroundPosition;
            if (_droneVisual == null || localGround == Vector3.zero)
                return DroneMovementRules.CorrectionAction.HiddenRelocate;

            float horizontal = HorizontalDistance(localGround, targetGround);
            // A local copy: the Harmony analyzer flags member reads of this class's parameters (Harmony003).
            Vector3 target = targetGround;
            float vertical = target.y - localGround.y;
            Vector3 root = _droneVisual.transform.position;
            Vector3 targetFlight = ToFlightPosition(targetGround);
            float maxStep = DroneMovementRules.VisibleStepMaxMeters;
            bool rootFar = (targetFlight - root).sqrMagnitude > maxStep * maxStep;
            bool lineClear = !sideChanged
                && Mathf.Abs(vertical) <= DroneMovementRules.LevelHeightMeters
                && horizontal <= DroneMovementRules.FlyMaxMeters
                && (horizontal > DroneMovementRules.StateIgnoreMeters || rootFar)
                && IsFlightLineClear(root, targetFlight);
            DroneMovementRules.CorrectionAction action = DroneMovementRules.ClassifyCorrection(horizontal, vertical, sideChanged, lineClear);
            if (action == DroneMovementRules.CorrectionAction.Ignore && rootFar)
                action = lineClear ? DroneMovementRules.CorrectionAction.Fly : DroneMovementRules.CorrectionAction.HiddenRelocate;
            return action;
        }

        /// <summary>
        /// The planning sphere (ResolvePlanningCastRadius: FOLLOW_PLANNING_RADIUS, the mover's radius
        /// plus its skin, or the mover's radius when the start already lies that close to geometry) sweeps from
        /// one flight point to the other with the follow sweeps' mask, as every follow planning check does.
        /// </summary>
        private static bool IsFlightLineClear(Vector3 fromFlight, Vector3 toFlight)
        {
            Vector3 delta = toFlight - fromFlight;
            float distance = delta.magnitude;
            if (distance <= CORRECTION_DONE_METERS)
                return true;

            return !Physics.SphereCast(fromFlight, ResolvePlanningCastRadius(fromFlight), delta / distance, out _, distance, GetDroneCollisionMask(), QueryTriggerInteraction.Ignore);
        }

        /// <summary>
        /// One correction step (a flown State correction, a straight start flight) from fromFlight to
        /// toFlight is clear when the planning sphere (ResolvePlanningCastRadius) sweeps the step plus the follow
        /// sweep's FOLLOW_WALL_STOP_SHORT skin, never past the destination remainingMeters away, without a hit: a
        /// hit there is one the follow sweep would stop short of.
        /// </summary>
        private static bool IsCorrectionStepClear(Vector3 fromFlight, Vector3 toFlight, float remainingMeters)
        {
            Vector3 delta = toFlight - fromFlight;
            float step = delta.magnitude;
            if (step <= CORRECTION_DONE_METERS)
                return true;

            return !Physics.SphereCast(fromFlight, ResolvePlanningCastRadius(fromFlight), delta / step, out _, Mathf.Min(step + FOLLOW_WALL_STOP_SHORT, remainingMeters), GetDroneCollisionMask(), QueryTriggerInteraction.Ignore);
        }

        /// <summary>
        /// EnsureDroneVisualAt's upkeep of an existing visual (shown, audio, hitbox, API hitbox
        /// cache) without its placement, for a start the caller flies or relocates hidden.
        /// </summary>
        private static void RefreshExistingDroneVisual()
        {
            _droneVisual.SetActive(true);
            CourierDroneRuntimeAssets.EnsureDroneAudio(_droneVisual);
            CourierDroneRuntimeAssets.EnsureDroneHitbox(_droneVisual);
            ResetApiHitboxCache();
        }

        /// <summary>
        /// A short straight flight of an existing visual to targetGround's flight point (a SEND HOME
        /// start, a parked State), the ground carried along. Each frame
        /// DroneMovementRules.NextCorrectionFrame decides from the root's distance to that point and the
        /// correction deadline. Step moves the root by its step (CorrectionSpeed, at most VisibleStepMaxMeters)
        /// after an IsCorrectionStepClear sweep; a blocked step ends it in a hidden relocation there. Arrived
        /// (within CorrectionArrivedMeters, or within StateIgnoreMeters at the deadline) ends it with one final
        /// write of at most that, only when an IsCorrectionStepClear sweep of that write is clear; an
        /// obstructed one is never written (the drone holds, or a blocked step or the deadline relocates it
        /// hidden). FinishHidden (the deadline passed with more left) relocates it hidden there. So
        /// it always ends; a version change ends it where it is.
        /// </summary>
        private static IEnumerator FlyStraightToGround(Vector3 targetGround, bool toInside, string reason, int version)
        {
            if (_droneVisual == null || version != _routeVersion)
                yield break;

            // A hidden placement of this version owns the visual; the flight leaves it to it.
            if (IsHiddenPlacementRunning())
                yield break;
            if (!_droneVisual.activeSelf)
                _droneVisual.SetActive(true);
            Vector3 targetFlight = ToFlightPosition(targetGround);
            Vector3 startGround = _droneGroundPosition != Vector3.zero ? _droneGroundPosition : targetGround;
            float total = Vector3.Distance(_droneVisual.transform.position, targetFlight);
            float deadline = Time.time + DroneMovementRules.CorrectionDeadlineSeconds(total);
            while (true)
            {
                if (version != _routeVersion || _droneVisual == null || IsHiddenPlacementRunning())
                    yield break;

                Transform root = _droneVisual.transform;
                Vector3 position = root.position;
                float remaining = Vector3.Distance(position, targetFlight);
                float now = Time.time;
                // An Arrived frame writes targetFlight at once, so that final move is swept first; only
                // near the end (within VisibleStepMaxMeters) or at the deadline, the frames where Arrived can follow.
                bool finalMoveClear = (remaining > DroneMovementRules.VisibleStepMaxMeters && now < deadline)
                    || IsCorrectionStepClear(position, targetFlight, remaining);
                DroneMovementRules.CorrectionFrameAction frame = DroneMovementRules.NextCorrectionFrame(remaining, now, deadline, Time.deltaTime, finalMoveClear, out float step);
                if (frame == DroneMovementRules.CorrectionFrameAction.Arrived)
                    break;

                Vector3 next = Vector3.MoveTowards(position, targetFlight, step);
                if (frame == DroneMovementRules.CorrectionFrameAction.FinishHidden
                    || (step > 0f && !IsCorrectionStepClear(position, next, remaining)))
                {
                    yield return BeginHiddenRelocation(targetGround, toInside, reason, null);
                    yield break;
                }

                if (step > 0f)
                {
                    root.position = next;
                    _droneGroundPosition = total > CORRECTION_DONE_METERS
                        ? Vector3.Lerp(startGround, targetGround, 1f - (remaining - step) / total)
                        : targetGround;
                    FaceTravelDirection(root, next.x - position.x, next.y - position.y, next.z - position.z);
                    _movementCounters.RecordVisibleCorrection(step);
                    UpdateCarriedItemTransforms();
                }

                yield return null;
            }

            // Arrived: the final write is within the arrival distance NextCorrectionFrame allowed and swept clear.
            Vector3 arrivedFrom = _droneVisual.transform.position;
            _droneVisual.transform.position = targetFlight;
            _movementCounters.RecordVisibleCorrection(Vector3.Distance(arrivedFrom, targetFlight));
            _droneGroundPosition = targetGround;
            _droneIsInside = toInside;
            UpdateCarriedItemTransforms();
        }

        /// <summary>
        /// #782 A2: SEND HOME's delivery through the door, in place of the crossing to the
        /// outside door (doorGround). It hides the drone as that crossing does, puts it at the ship
        /// drop with StuckRescueRelocateRoutine's state updates (ground, side, flight position,
        /// follow caches), shows it with the rescue's materialize-in and waits that out, so the route
        /// lands and banks next. Not a stuck rescue: no dematerialize, no rescue flag. A version
        /// change while hidden ends it there, as in TransitionThroughEntrance; so does a newer
        /// hidden placement.
        /// </summary>
        private static IEnumerator RelocateRouteToShipDrop(Vector3 dropGround, Vector3 doorGround, bool toInside, string reason, float legLength, int version)
        {
            if (_droneVisual == null)
                yield break;

            int placement = StartHiddenPlacement();
            _droneVisual.SetActive(false);
            yield return new WaitForSeconds(DroneMovementRules.HiddenRelocateSeconds);
            if (version != _routeVersion || _droneVisual == null || !IsCurrentPlacement(placement))
            {
                EndHiddenPlacement(placement);
                yield break;
            }

            Vector3 resolvedDropGround = ResampleGroundPoint(dropGround, dropGround);
            bool previousInside = _droneIsInside;
            _droneGroundPosition = resolvedDropGround;
            _droneIsInside = toInside;
            // #782: a host State from before this peer's side change must not undo it.
            if (toInside != previousInside)
                _followLocalSideChangedAt = Time.time;
            _droneVisual.transform.position = ToFlightPosition(resolvedDropGround);
            _followSmoothVelocity = Vector3.zero;
            _followLevelTransferUntil = 0f;
            _dynamicHoverHeight = VISUAL_FLIGHT_HEIGHT;
            ClearFollowPathCache();
            ClearFollowEntrance();
            ResetFollowStuckState();
            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] route relocate route=return reason={0} length={1:F1} from={2} to={3}",
                reason,
                legLength,
                FormatNavVector(doorGround),
                FormatNavVector(resolvedDropGround)));
            UpdateCarriedItemTransforms();
            EndHiddenPlacement(placement);
            _droneVisual.SetActive(true);
            // The dissolve runs on the drone's controller, so the visual is shown first.
            CourierDroneRuntimeAssets.PlayMaterializeIn(_droneVisual);
            _followRescueMaterializeUntil = Time.time + FOLLOW_RESCUE_MATERIALIZE_SECONDS;
            while (Time.time < _followRescueMaterializeUntil)
            {
                yield return null;
                if (version != _routeVersion || _droneVisual == null)
                    yield break;

                UpdateCarriedItemTransforms();
            }
        }

        /// <summary>
        /// #782: the near-door ground point of the entrance pair follow crosses through while its
        /// target is on the other side. The pair is re-resolved at most every
        /// FOLLOW_ENTRANCE_RESOLVE_INTERVAL (and at once when the drone's side changed); false while
        /// the round has no complete pair.
        /// </summary>
        private static bool TryGetFollowEntrance(PlayerControllerB target, Vector3 droneGround, out Vector3 nearGround)
        {
            nearGround = Vector3.zero;
            float now = Time.time;
            // ClearFollowEntrance zeroes the next resolve time, so a new side change resolves at once;
            // a failed resolve waits the interval like a successful one.
            bool resolvedForOtherSide = _followEntranceResolved && _followEntranceForInside != _droneIsInside;
            if (resolvedForOtherSide || now >= _nextFollowEntranceResolveAt)
            {
                _nextFollowEntranceResolveAt = now + FOLLOW_ENTRANCE_RESOLVE_INTERVAL;
                _followEntranceResolved = TryResolveFollowEntrance(target, droneGround, out int entranceId, out Vector3 near, out Vector3 far, out float cost);
                if (_followEntranceResolved)
                {
                    _followEntranceId = entranceId;
                    _followEntranceForInside = _droneIsInside;
                    _followEntranceNear = near;
                    _followEntranceFar = far;
                    Vector3 projected = ProjectToNavMesh(near, 2f);
                    _followEntranceNearGround = projected != Vector3.zero ? projected : near;
                    _followNoEntranceSince = 0f;
                    if (entranceId != _followEntranceLoggedId)
                    {
                        _followEntranceLoggedId = entranceId;
                        Plugin.Log?.LogDebug(string.Format(
                            CultureInfo.InvariantCulture,
                            "[Y4NGZ.Drone] follow entrance pair id={0} near={1} far={2} cost={3:F1} droneInside={4}",
                            entranceId,
                            FormatNavVector(near),
                            FormatNavVector(far),
                            cost,
                            _droneIsInside));
                    }
                }
            }

            if (!_followEntranceResolved)
                return false;

            nearGround = _followEntranceNearGround;
            return true;
        }

        /// <summary>
        /// The entrance pair (outside door isEntranceToBuilding, inside door not, same
        /// entranceId) with the lowest drone-to-near-door plus far-door-to-target distance. Near is
        /// the door on the drone's side. Incomplete pairs are skipped.
        /// </summary>
        private static bool TryResolveFollowEntrance(PlayerControllerB target, Vector3 droneGround, out int entranceId, out Vector3 near, out Vector3 far, out float cost)
        {
            entranceId = -1;
            near = Vector3.zero;
            far = Vector3.zero;
            cost = float.MaxValue;
            if (target == null || target.transform == null)
                return false;

            EntranceTeleport[] entrances = GetRoundEntrances();
            Vector3 targetPosition = target.transform.position;
            bool found = false;
            for (int i = 0; i < entrances.Length; i++)
            {
                EntranceTeleport outsideDoor = entrances[i];
                if (outsideDoor == null || !outsideDoor.isEntranceToBuilding)
                    continue;

                Vector3 outsidePosition = ResolveEntrancePosition(outsideDoor);
                Vector3 insidePosition = FindInsideEntrancePosition(entrances, outsideDoor.entranceId);
                if (outsidePosition == Vector3.zero || insidePosition == Vector3.zero)
                    continue;

                Vector3 nearCandidate = _droneIsInside ? insidePosition : outsidePosition;
                Vector3 farCandidate = _droneIsInside ? outsidePosition : insidePosition;
                float candidateCost = Vector3.Distance(droneGround, nearCandidate) + Vector3.Distance(farCandidate, targetPosition);
                if (found && candidateCost >= cost)
                    continue;

                found = true;
                cost = candidateCost;
                entranceId = outsideDoor.entranceId;
                near = nearCandidate;
                far = farCandidate;
            }

            // #782: a cache filled before the interior generated has no complete pair; dropping it
            // makes the next resolve, FOLLOW_ENTRANCE_RESOLVE_INTERVAL later, scan the round again.
            if (!found)
                _cachedMainEntrances = null;
            return found;
        }

        private static Vector3 FindInsideEntrancePosition(EntranceTeleport[] entrances, int entranceId)
        {
            for (int i = 0; i < entrances.Length; i++)
            {
                EntranceTeleport entrance = entrances[i];
                if (entrance == null || entrance.isEntranceToBuilding || entrance.entranceId != entranceId)
                    continue;

                Vector3 position = ResolveEntrancePosition(entrance);
                if (position != Vector3.zero)
                    return position;
            }

            return Vector3.zero;
        }

        private static void ClearFollowEntrance()
        {
            _followEntranceResolved = false;
            _nextFollowEntranceResolveAt = 0f;
            _followEntranceLoggedId = -1;
            _followNoEntranceSince = 0f;
        }

        /// <summary>
        /// #782: a side change the round has no entrance pair for ends, after
        /// FOLLOW_PATH_FAILURE_RESCUE_SECONDS, in a teleport rescue to the target's side. True when
        /// it started that rescue.
        /// </summary>
        private static bool UpdateNoEntranceRescue(PlayerControllerB target)
        {
            float now = Time.time;
            if (_followNoEntranceSince <= 0f)
            {
                _followNoEntranceSince = now;
                return false;
            }

            float waited = now - _followNoEntranceSince;
            if (waited < FOLLOW_PATH_FAILURE_RESCUE_SECONDS)
                return false;

            if (!TryStartFollowRescue(target, string.Format(CultureInfo.InvariantCulture, "side change without entrance for {0:F1}s", waited)))
                return false;

            _followNoEntranceSince = 0f;
            return true;
        }

        /// <summary>
        /// #782: a follow repath that found no usable path (complete, flown reversed, or partial and
        /// gaining on its target) and no clear direct line counts one failure;
        /// FOLLOW_PATH_FAILURE_RESCUE_COUNT of them, or a streak of FOLLOW_PATH_FAILURE_RESCUE_SECONDS,
        /// fires the teleport rescue at any owner distance. The count needs a streak of
        /// DroneMovementRules.PathFailureMinStreakSeconds too (DroneMovementRules.ShouldStartPathFailureRescue),
        /// so three quick rebuilds under a cliff lip no longer cut the up-transfer back-off short.
        /// </summary>
        private static bool TryStartPathFailureRescue(PlayerControllerB target)
        {
            if (_followPathFailureCount <= 0)
                return false;

            // #782 A2: a level change under way (a transfer back-off, a transfer or the level hold after
            // it, each time-capped) is the drone's own way to its target's level; the rescue waits for it.
            float streak = Time.time - _followPathFailureSince;
            if (!DroneMovementRules.ShouldStartPathFailureRescue(_followPathFailureCount, streak, IsFollowLevelChangeUnderway(), FOLLOW_PATH_FAILURE_RESCUE_COUNT, FOLLOW_PATH_FAILURE_RESCUE_SECONDS))
                return false;

            string reason = string.Format(
                CultureInfo.InvariantCulture,
                "path failed x{0} status={1} for {2:F1}s",
                _followPathFailureCount,
                _followPathFailureStatus,
                streak);
            ResetFollowPathFailures();
            return TryStartFollowRescue(target, reason);
        }

        private static void RecordFollowPathResult(NavMeshPathStatus status, bool pathUsable)
        {
            if (pathUsable)
            {
                ResetFollowPathFailures();
                return;
            }

            if (_followPathFailureCount == 0)
                _followPathFailureSince = Time.time;
            _followPathFailureCount++;
            _followPathFailureStatus = status;
        }

        private static void ResetFollowPathFailures()
        {
            _followPathFailureCount = 0;
            _followPathFailureSince = 0f;
        }

        /// <summary>
        /// #782: the teleport rescue every follow failure ends in: the drone dematerializes and
        /// reappears at FindDroneFollowPosition(target) on the target's side.
        /// </summary>
        private static bool TryStartFollowRescue(PlayerControllerB target, string reason)
        {
            if (_stuckRescueActive || _droneVisual == null || target == null || target.transform == null)
                return false;

            Vector3 rescueGround = FindDroneFollowPosition(target);
            if (rescueGround == Vector3.zero)
                return false;

            ResetFollowStuckState();
            StartCoroutineOnAvailableHost(StuckRescueRelocateRoutine(rescueGround, _routeVersion, target.isInsideFactory, reason, keepRequestedLevel: true));
            return true;
        }

        /// <summary>
        /// #782: a drone with no ground position appears at the follow point on the target's side.
        /// It appears through the hidden relocation, which settles the follow (and ends a SUMMON flight) when it
        /// places the drone.
        /// </summary>
        private static void PlaceDroneAtFollowPoint(PlayerControllerB target)
        {
            // FindDroneFollowPosition ignores the drone's ground here: it has none.
            Vector3 followGround = FindDroneFollowPosition(target);
            if (followGround == Vector3.zero)
                return;

            _isFollowingPlayer = false;
            ClearFollowPathCache();
            ResetFollowStuckState();
            ClearFollowEntrance();
            if (RequestHiddenRelocation(followGround, target.isInsideFactory, "no ground", true, false))
                Plugin.Log?.LogInfo("[Y4NGZ.Drone] follow placed a drone with no ground position at " + FormatNavVector(followGround));
            UpdateCarriedItemTransforms();
        }

        /// <summary>
        /// #782: a visual horizontally far from its ground's flight point means something outside follow
        /// moved the ground. A height gap alone (Pilot mode ended high up, a fast stair descent) glides at
        /// the vertical smoothing speed; only one past FOLLOW_VISUAL_RESYNC_HEIGHT (the other side of the
        /// factory) moves it. The net for every such write (a host State that changed the mode
        /// into follow, a pickup): past DroneMovementRules.VisibleStepMaxMeters across, the gap is
        /// classified by DroneMovementRules.ClassifyCorrection (the level gap is the floor under the visual
        /// against the ground; the line an IsFlightLineClear sweep, run only for a gap the drone could fly).
        /// Fly puts the ground (currentGround too) under the visual at the ground's height and sets a flown
        /// correction to the destination; the frame continues. HiddenRelocate, and a height-only gap past
        /// FOLLOW_VISUAL_RESYNC_HEIGHT (a smaller one glides with the follow step), relocate the drone hidden to
        /// the destination; true when one was accepted (the frame ends there). The
        /// destination is a pending flown correction's retained one, else the ground this resync measured.
        /// </summary>
        private static bool ResyncFollowVisual(ref Vector3 currentGround)
        {
            Vector3 expected = ToFlightPosition(currentGround);
            Vector3 visual = _droneVisual.transform.position;
            float distance = HorizontalDistance(visual, expected);
            float height = visual.y - expected.y;
            bool heightFar = Mathf.Abs(height) > FOLLOW_VISUAL_RESYNC_HEIGHT;
            if (distance <= DroneMovementRules.VisibleStepMaxMeters && !heightFar)
                return false;

            // A pending flown correction keeps its retained destination and side.
            bool correctionPending = IsStateCorrectionPending();
            Vector3 destination = correctionPending ? _stateCorrectionTarget : currentGround;
            bool destinationInside = correctionPending ? _stateCorrectionInside : _droneIsInside;
            float levelGap = 0f;
            DroneMovementRules.CorrectionAction action;
            if (heightFar)
            {
                action = DroneMovementRules.CorrectionAction.HiddenRelocate;
            }
            else
            {
                Vector3 floorUnderVisual = ResampleMoveGroundPoint(new Vector3(visual.x, currentGround.y, visual.z), currentGround, false);
                levelGap = currentGround.y - floorUnderVisual.y;
                bool lineClear = distance <= DroneMovementRules.FlyMaxMeters
                    && Mathf.Abs(levelGap) <= DroneMovementRules.LevelHeightMeters
                    && IsFlightLineClear(visual, expected);
                action = DroneMovementRules.ClassifyCorrection(distance, levelGap, false, lineClear);
            }

            if (IsDroneDebugLogEnabled())
            {
                Plugin.Log?.LogDebug(string.Format(
                    CultureInfo.InvariantCulture,
                    "[Y4NGZ.Drone] visual resync {0} {1:F1} m dy={2:F1} level dy={3:F1}",
                    action,
                    distance,
                    height,
                    levelGap));
            }
            if (action == DroneMovementRules.CorrectionAction.Fly)
            {
                Vector3 underVisual = new Vector3(visual.x, currentGround.y, visual.z);
                ClearFollowPathCache();
                SetFollowCorrection(underVisual, destination, destinationInside);
                currentGround = underVisual;
                _droneGroundPosition = underVisual;
                return false;
            }

            if (action != DroneMovementRules.CorrectionAction.HiddenRelocate)
                return false;

            _followSmoothVelocity = Vector3.zero;
            ClearFollowPathCache();
            return RequestHiddenRelocation(destination, destinationInside, "visual resync", null);
        }

        /// <summary>
        /// #782: a host State taken while both this peer and the host follow (IDLE or GUARD) that
        /// would put the drone back on the side this peer's follow just left for its target keeps
        /// the local side and ground, but only within FOLLOW_LOCAL_SIDE_KEEP_SECONDS of this peer's
        /// own side change (a State from before the host's crossing); a later State is the host's
        /// real side and applies. Called by OnReceiveState before it writes them.
        /// </summary>
        private static bool ShouldKeepLocalFollowSide(bool snapshotInside, DroneMode snapshotMode)
        {
            if (_droneVisual == null || (_mode != DroneMode.IdleAtPlayer && _mode != DroneMode.GuardingPlayer))
                return false;
            if (snapshotMode != _mode || snapshotInside == _droneIsInside)
                return false;
            if (Time.time - _followLocalSideChangedAt > FOLLOW_LOCAL_SIDE_KEEP_SECONDS)
                return false;

            PlayerControllerB target = ResolveFollowTarget();
            if (target == null || target.isInsideFactory != _droneIsInside)
                return false;

            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] host state side kept local={0} host={1}",
                _droneIsInside,
                snapshotInside));
            return true;
        }

        /// <summary>
        /// A follow or guard State reaching this peer while its own follow of that mode runs (the
        /// visual shown, or hidden by a hidden relocation of this follow) corrects that follow
        /// (ApplyFollowStateCorrection) instead of writing its side and ground. So does one
        /// while a stuck rescue of this follow owns placement (dissolving or hidden).
        /// </summary>
        private static bool IsFollowStateCorrectionTarget(DroneMode snapshotMode, DroneMode localMode)
        {
            return (snapshotMode == DroneMode.IdleAtPlayer || snapshotMode == DroneMode.GuardingPlayer)
                && snapshotMode == localMode
                && _droneVisual != null
                && (_droneVisual.activeSelf || IsHiddenRelocationRunning() || IsStuckRescueRunning());
        }

        /// <summary>
        /// A follow or guard State reaching this peer while its follow entrance crossing owns
        /// placement (IsFollowCrossingRunning) goes to that crossing (ApplyCrossingState), never to the ground
        /// and side the crossing owns.
        /// </summary>
        private static bool IsFollowCrossingStateTarget(DroneMode snapshotMode, DroneMode localMode)
        {
            return (snapshotMode == DroneMode.IdleAtPlayer || snapshotMode == DroneMode.GuardingPlayer)
                && (localMode == DroneMode.IdleAtPlayer || localMode == DroneMode.GuardingPlayer)
                && IsFollowCrossingRunning();
        }

        /// <summary>
        /// A follow State taken by the running follow entrance crossing. One on the side the
        /// crossing goes to retargets it: the crossing places the State's ground instead of its door (counted as
        /// a hidden State correction; a non-host peer's hold arms there). One on the other side, or with no
        /// ground, leaves the crossing alone as the local-side keep does: nothing written, no correction counted.
        /// </summary>
        private static void ApplyCrossingState(Vector3 groundPosition, bool snapshotInside)
        {
            if (snapshotInside != _crossingInside || groundPosition == Vector3.zero)
            {
                if (IsDroneDebugLogEnabled())
                {
                    Plugin.Log?.LogDebug(string.Format(
                        CultureInfo.InvariantCulture,
                        "[Y4NGZ.Drone] state kept crossing host inside={0} crossing to inside={1}",
                        snapshotInside,
                        _crossingInside));
                }
                return;
            }

            // A local copy: the Harmony analyzer flags member reads of this class's parameters (Harmony003).
            Vector3 stateGround = groundPosition;
            float horizontal = HorizontalDistance(_crossingGround, stateGround);
            float vertical = stateGround.y - _crossingGround.y;
            _crossingGround = groundPosition;
            // The newest State is the reference: a flown correction toward an older one ends.
            ClearStateCorrection();
            _movementCounters.RecordStateCorrection(DroneMovementRules.CorrectionAction.HiddenRelocate);
            ArmFollowHostStateHold();
            _followStateSerial++;
            LogStateApplied(DroneMovementRules.CorrectionAction.HiddenRelocate, horizontal, vertical, _droneIsInside, snapshotInside);
        }

        /// <summary>
        /// A host follow State taken as a correction of this peer's own follow. The
        /// ground gap is classified (DroneMovementRules.ClassifyCorrection; the line test, an IsFlightLineClear
        /// sweep from the visual to the State's flight point, runs only for a same-side, same-level gap the
        /// drone could fly): Ignore writes no position (and ends an older flown correction), Fly sets the flown
        /// correction UpdateOwnerFollow steps, HiddenRelocate relocates the drone hidden. On a non-host peer
        /// every such State marks the follow as held by the host's State (ClassifyFarFollow).
        /// The flown correction keeps the State's ground as its destination; a hidden relocation or stuck rescue
        /// in progress takes the State as its destination; a relocation request refused (no visual) writes the
        /// State's ground and side as they are and counts no correction; the hold is anchored where this peer sees the
        /// follow target now.
        /// </summary>
        private static void ApplyFollowStateCorrection(Vector3 groundPosition, bool snapshotInside)
        {
            Vector3 localGround = _droneGroundPosition;
            bool localInside = _droneIsInside;
            bool sideChanged = snapshotInside != localInside;
            float horizontal = 0f;
            float vertical = 0f;
            DroneMovementRules.CorrectionAction action;
            if (localGround == Vector3.zero)
            {
                // A drone with no ground of its own has nothing to fly from.
                action = DroneMovementRules.CorrectionAction.HiddenRelocate;
            }
            else
            {
                // A local copy: the Harmony analyzer flags member reads of this class's parameters (Harmony003).
                Vector3 stateGround = groundPosition;
                horizontal = HorizontalDistance(localGround, stateGround);
                vertical = stateGround.y - localGround.y;
                bool lineClear = !sideChanged
                    && Mathf.Abs(vertical) <= DroneMovementRules.LevelHeightMeters
                    && horizontal > DroneMovementRules.StateIgnoreMeters
                    && horizontal <= DroneMovementRules.FlyMaxMeters
                    && IsFlightLineClear(_droneVisual.transform.position, ToFlightPosition(groundPosition));
                action = DroneMovementRules.ClassifyCorrection(horizontal, vertical, sideChanged, lineClear);
            }

            // A hidden relocation or stuck rescue in progress takes the State as its destination: the drone is
            // not yet where the gap was measured from.
            if (action != DroneMovementRules.CorrectionAction.HiddenRelocate && (IsHiddenRelocationRunning() || IsStuckRescueRunning()))
                action = DroneMovementRules.CorrectionAction.HiddenRelocate;

            bool accepted = true;
            if (action == DroneMovementRules.CorrectionAction.Fly)
            {
                SetFollowCorrection(localGround, groundPosition, snapshotInside);
            }
            else
            {
                // The newest State is the reference: a flown correction toward an older one ends.
                ClearStateCorrection();
                if (action == DroneMovementRules.CorrectionAction.HiddenRelocate)
                    accepted = RequestHiddenRelocation(groundPosition, snapshotInside, "state", null);
            }

            if (accepted)
                _movementCounters.RecordStateCorrection(action);
            else
            {
                // With nothing to hide, the State's ground and side are written as they are, never dropped.
                _droneGroundPosition = groundPosition;
                _droneIsInside = snapshotInside;
            }

            // This peer's follow now stands where the host's State put it; a far follow target holds there.
            ArmFollowHostStateHold();
            _followStateSerial++;
            if (accepted)
                LogStateApplied(action, horizontal, vertical, localInside, snapshotInside);
        }

        /// <summary>
        /// One Debug line per follow State applied: the action, the ground gap, the sides and the
        /// follow target (ResolveFollowTarget) this peer resolved, or none.
        /// </summary>
        private static void LogStateApplied(DroneMovementRules.CorrectionAction action, float horizontal, float vertical, bool localInside, bool hostInside)
        {
            if (!IsDroneDebugLogEnabled())
                return;

            PlayerControllerB target = ResolveFollowTarget();
            bool targetValid = target != null && target.transform != null;
            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] state applied {0} gap={1:F1} m dy={2:F1} inside {3}->{4} target={5} at {6}",
                action,
                horizontal,
                vertical,
                localInside,
                hostInside,
                targetValid ? target.playerClientId.ToString(CultureInfo.InvariantCulture) : "none",
                targetValid ? FormatNavVector(target.transform.position) : "none"));
        }

        /// <summary>
        /// A flown correction for this route version from fromGround to destination (a ground
        /// point, with its side), retained until the drone arrives there; its deadline runs from the gap between
        /// the two (DroneMovementRules.CorrectionDeadlineSeconds).
        /// </summary>
        private static void SetFollowCorrection(Vector3 fromGround, Vector3 destination, bool destinationInside)
        {
            _stateCorrectionTarget = destination;
            _stateCorrectionInside = destinationInside;
            _stateCorrectionDeadline = Time.time + DroneMovementRules.CorrectionDeadlineSeconds(Vector3.Distance(fromGround, destination));
            _stateCorrectionVersion = _routeVersion;
        }

        private static void ClearStateCorrection()
        {
            _stateCorrectionTarget = Vector3.zero;
            _stateCorrectionInside = false;
            _stateCorrectionDeadline = 0f;
            _stateCorrectionVersion = -1;
        }

        /// <summary>Ends the hold of a far follow target at the host's State.</summary>
        private static void ClearFollowHostStateHold()
        {
            _followHeldByHostState = false;
            _followHeldTargetAnchor = Vector3.zero;
            _followHeldTargetAnchored = false;
        }

        /// <summary>
        /// On a non-host peer a follow State it applied marks the follow as held by the
        /// host's State, anchored where this peer sees the follow target now (without one, at the next follow
        /// frame).
        /// </summary>
        private static void ArmFollowHostStateHold()
        {
            if (IsServerAuthority())
                return;

            PlayerControllerB holdTarget = ResolveFollowTarget();
            _followHeldByHostState = true;
            _followHeldTargetAnchored = holdTarget != null && holdTarget.transform != null;
            _followHeldTargetAnchor = _followHeldTargetAnchored ? holdTarget.transform.position : Vector3.zero;
        }

        private static bool IsStateCorrectionPending()
        {
            return _stateCorrectionDeadline > 0f && _stateCorrectionVersion == _routeVersion;
        }

        /// <summary>
        /// One frame of the flown State correction, run by UpdateOwnerFollow before the follow
        /// steers: while one is pending the drone flies straight to the retained destination
        /// (_stateCorrectionTarget) and the follow does not steer toward its own target. The remaining distance
        /// runs from the drone's real ground to the destination, both as flight points, and
        /// DroneMovementRules.NextCorrectionFrame decides. Step moves the root straight toward the destination's
        /// flight point by its step after an IsCorrectionStepClear sweep (blocked, the drone holds this frame;
        /// the deadline still runs) and the ground toward the destination by as much. Arrived (within
        /// CorrectionArrivedMeters, or within StateIgnoreMeters at the deadline) writes the destination, the root
        /// moving at most VisibleStepMaxMeters toward its flight point (the visual resync takes any rest), and
        /// ends the correction; only when an IsCorrectionStepClear sweep of that final move is clear,
        /// else the drone holds and the deadline relocates it hidden. FinishHidden relocates the drone hidden to
        /// the destination. The
        /// stuck window and path failures restart every such frame, so the correction's travel never escalates.
        /// True when a correction ran this frame (the frame ends there).
        /// </summary>
        private static bool StepFollowStateCorrection(Vector3 currentGround)
        {
            if (_stateCorrectionDeadline <= 0f)
                return false;
            if (_stateCorrectionVersion != _routeVersion)
            {
                ClearStateCorrection();
                return false;
            }

            ResetFollowStuckState();
            ResetFollowPathFailures();
            _followSmoothVelocity = Vector3.zero;
            Vector3 destination = _stateCorrectionTarget;
            Vector3 destinationFlight = ToFlightPosition(destination);
            float remaining = Vector3.Distance(ToFlightPosition(currentGround), destinationFlight);
            Transform root = _droneVisual.transform;
            Vector3 position = root.position;
            float rootRemaining = Vector3.Distance(position, destinationFlight);
            // A final write of at most VisibleStepMaxMeters; a root further off (a hover height apart) closes that
            // much and the visual resync takes the rest.
            Vector3 arrivedRoot = Vector3.MoveTowards(position, destinationFlight, DroneMovementRules.VisibleStepMaxMeters);
            float now = Time.time;
            // An Arrived frame writes arrivedRoot at once, so that final move is swept first; only near
            // the end (within VisibleStepMaxMeters) or at the deadline, the frames where Arrived can follow.
            bool finalMoveClear = (remaining > DroneMovementRules.VisibleStepMaxMeters && now < _stateCorrectionDeadline)
                || IsCorrectionStepClear(position, arrivedRoot, rootRemaining);
            DroneMovementRules.CorrectionFrameAction frame = DroneMovementRules.NextCorrectionFrame(remaining, now, _stateCorrectionDeadline, Time.deltaTime, finalMoveClear, out float step);
            if (frame == DroneMovementRules.CorrectionFrameAction.FinishHidden)
            {
                bool destinationInside = _stateCorrectionInside;
                ClearStateCorrection();
                RequestHiddenRelocation(destination, destinationInside, "state correction deadline", null);
                return true;
            }

            if (frame == DroneMovementRules.CorrectionFrameAction.Arrived)
            {
                root.position = arrivedRoot;
                _movementCounters.RecordVisibleCorrection(Vector3.Distance(position, arrivedRoot));
                _droneGroundPosition = destination;
                _droneIsInside = _stateCorrectionInside;
                ClearStateCorrection();
                return true;
            }

            if (step <= 0f)
                return true;

            Vector3 next = Vector3.MoveTowards(position, destinationFlight, step);
            if (!IsCorrectionStepClear(position, next, rootRemaining))
                return true;

            root.position = next;
            FaceTravelDirection(root, next.x - position.x, next.y - position.y, next.z - position.z);
            _droneGroundPosition = Vector3.MoveTowards(currentGround, destination, step);
            _movementCounters.RecordVisibleCorrection(Vector3.Distance(position, next));
            return true;
        }

        /// <summary>
        /// A parked State moves an existing visual to the parked spot by the start classifier
        /// (ClassifyStartPlacement) from the ground and side the drone had before the State: Ignore places it
        /// there as before, Fly flies it there straight (FlyStraightToGround), HiddenRelocate relocates it hidden.
        /// The drone keeps its own ground and side until it is there.
        /// </summary>
        private static void PlaceParkedDroneByState(Vector3 groundPosition, bool parkedInside, Vector3 previousGround, bool previousInside)
        {
            _droneGroundPosition = previousGround;
            _droneIsInside = previousInside;
            DroneMovementRules.CorrectionAction action = ClassifyStartPlacement(groundPosition, parkedInside != previousInside);
            if (action == DroneMovementRules.CorrectionAction.Ignore)
            {
                _movementCounters.RecordStateCorrection(action);
                _droneIsInside = parkedInside;
                EnsureDroneVisualAt(groundPosition);
                return;
            }

            RefreshExistingDroneVisual();
            if (action == DroneMovementRules.CorrectionAction.Fly)
            {
                _movementCounters.RecordStateCorrection(action);
                StartCoroutineOnAvailableHost(FlyStraightToGround(groundPosition, parkedInside, "parked state", _routeVersion));
            }
            // An accepted relocation counts; a refused one (no visual) writes the parked ground
            // and side as they are and counts nothing.
            else if (RequestHiddenRelocation(groundPosition, parkedInside, "parked state", null))
            {
                _movementCounters.RecordStateCorrection(action);
            }
            else
            {
                _droneGroundPosition = groundPosition;
                _droneIsInside = parkedInside;
            }
        }

        /// <summary>
        /// #782: no-progress stuck rescue. While follow chases a target it has not reached, each
        /// STUCK_RESCUE_WINDOW_SECONDS window measures the horizontal progress toward the target it
        /// started with, or along the follow path with the target's own travel credited (a detour
        /// around a wall or the ship gains on the path, not on the straight line, and a drone keeping
        /// up with a moving target gains too); a window under STUCK_RESCUE_MIN_PROGRESS escalates one
        /// stage: repath, nudge up, teleport rescue. A hard stall ends in up to four windows (the window in
        /// progress, then the three stages). A window in which a follow sidestep ran is judged by its straight-line progress only
        /// (DroneMovementRules.JudgeStuckWindow); a sidestep's sideways travel no longer credits a stall.
        /// </summary>
        private static void UpdateFollowStuckRescue(PlayerControllerB owner, Vector3 currentGround, Vector3 targetGround, float distanceToTarget, bool entranceApproach)
        {
            if (_stuckRescueActive)
                return;
            if (owner == null
                || owner.transform == null
                || currentGround == Vector3.zero
                || targetGround == Vector3.zero
                || _followSettled
                || (!entranceApproach && distanceToTarget <= FOLLOW_SETTLE_DISTANCE))
            {
                ResetFollowStuckState();
                return;
            }

            float now = Time.time;
            if (_stuckWindowStartGround == Vector3.zero || _stuckWindowStartAt <= 0f)
            {
                StartStuckWindow(currentGround, targetGround, now);
                return;
            }

            // A window that started on a cleared path cache samples the path once it is rebuilt.
            if (_stuckWindowStartPathRemaining < 0f)
                _stuckWindowStartPathRemaining = RemainingFollowPathLength(currentGround);
            // A sidestep running at any time in the window marks it.
            if (_followSidestepUntil > 0f)
                _stuckWindowSawSidestep = true;

            if (now - _stuckWindowStartAt < STUCK_RESCUE_WINDOW_SECONDS)
                return;

            float straightProgress = HorizontalDistance(_stuckWindowStartGround, _stuckWindowStartTarget)
                - HorizontalDistance(currentGround, _stuckWindowStartTarget);
            float pathCredit = 0f;
            float pathRemaining = RemainingFollowPathLength(currentGround);
            if (_stuckWindowStartPathRemaining >= 0f && pathRemaining >= 0f)
            {
                // A target that moved lengthens the path by at most its own travel, which is credited
                // back. The credit never exceeds the drone's own travel, so a drone held against a
                // wall gains nothing while its target walks about.
                float pathProgress = _stuckWindowStartPathRemaining - pathRemaining + HorizontalDistance(_stuckWindowStartTarget, targetGround);
                pathCredit = Mathf.Min(pathProgress, HorizontalDistance(_stuckWindowStartGround, currentGround));
            }
            // The progress the stage lines report: the one the verdict below judged by.
            float progress = _stuckWindowSawSidestep ? straightProgress : Mathf.Max(straightProgress, pathCredit);
            if (DroneMovementRules.JudgeStuckWindow(straightProgress, pathCredit, _stuckWindowSawSidestep, STUCK_RESCUE_MIN_PROGRESS) == DroneMovementRules.StuckWindowVerdict.Credit)
            {
                CreditFollowStuckProgress(currentGround, targetGround, now);
                return;
            }

            if (_stuckEpisodeStartAt <= 0f)
                _stuckEpisodeStartAt = _stuckWindowStartAt;
            float stalled = now - _stuckEpisodeStartAt;
            float distance = HorizontalDistance(currentGround, targetGround);
            if (!_stuckRepathIssued)
            {
                _stuckRepathIssued = true;
                LogStuckStage("repath", stalled, progress, distance);
                ClearFollowPathCache();
                StartStuckWindow(currentGround, targetGround, now);
                return;
            }

            if (!_stuckNudgeIssued)
            {
                _stuckNudgeIssued = true;
                // #782 A2: a drone held head-on against a column (a block within the last window)
                // sidesteps before the vertical nudge, which a tall column defeats.
                if (_followSidestepUntil <= 0f
                    && now - _followHeadOnAt <= STUCK_RESCUE_WINDOW_SECONDS
                    && _droneVisual != null
                    && TryStartFollowSidestep(_droneVisual.transform.position, currentGround, _followLastWaypoint))
                {
                    LogStuckStage("nudge sidestep", stalled, progress, distance);
                    StartStuckWindow(currentGround, targetGround, now);
                    return;
                }

                float raisedHover = Mathf.Min(_dynamicHoverHeight + STUCK_NUDGE_UP_HEIGHT, HOVER_MAX_CLEARANCE_HEIGHT);
                if (raisedHover > _dynamicHoverHeight + 0.01f && IsHoverBandClear(currentGround, raisedHover))
                {
                    _dynamicHoverHeight = raisedHover;
                    // Hold the raised hover for one window; the next unblocked probe would drop it.
                    _nextHoverProbeAt = now + STUCK_RESCUE_WINDOW_SECONDS;
                }

                _followSmoothVelocity = Vector3.zero;
                LogStuckStage("nudge", stalled, progress, distance);
                StartStuckWindow(currentGround, targetGround, now);
                return;
            }

            LogStuckStage("teleport", stalled, progress, distance);
            string reason = string.Format(CultureInfo.InvariantCulture, "stuck: no progress {0:F1}s toward target dist={1:F1}", stalled, distance);
            if (!TryStartFollowRescue(owner, reason))
                StartStuckWindow(currentGround, targetGround, now);
        }

        private static void StartStuckWindow(Vector3 currentGround, Vector3 targetGround, float now)
        {
            _stuckWindowStartGround = currentGround;
            _stuckWindowStartTarget = targetGround;
            _stuckWindowStartPathRemaining = RemainingFollowPathLength(currentGround);
            _stuckWindowStartAt = now;
            // A sidestep already running counts for the new window.
            _stuckWindowSawSidestep = _followSidestepUntil > 0f;
        }

        /// <summary>
        /// #782: a window with progress ends the stuck episode and starts a fresh window.
        /// </summary>
        private static void CreditFollowStuckProgress(Vector3 currentGround, Vector3 targetGround, float now)
        {
            _stuckEpisodeStartAt = 0f;
            _stuckRepathIssued = false;
            _stuckNudgeIssued = false;
            _followLevelBackoffWindowRestarted = false;
            StartStuckWindow(currentGround, targetGround, now);
        }

        /// <summary>#782: the horizontal length of the follow path still ahead of the drone, or -1 with no path.</summary>
        private static float RemainingFollowPathLength(Vector3 currentGround)
        {
            int count = CachedFollowPath.Count;
            if (count < 2)
                return -1f;

            float length = HorizontalDistance(currentGround, CachedFollowPath[1]);
            for (int i = 2; i < count; i++)
                length += HorizontalDistance(CachedFollowPath[i - 1], CachedFollowPath[i]);
            return length;
        }

        private static IEnumerator StuckRescueRelocateRoutine(Vector3 rescueGround, int version, bool toInside, string reason, bool keepRequestedLevel = false)
        {
            if (_droneVisual == null || rescueGround == Vector3.zero)
                yield break;

            int serial = ++_followRescueSerial;
            _stuckRescueActive = true;
            // The rescue writes the root while hidden or dissolved, so it is the newest hidden
            // placement; a newer one or a version change ends it without a move.
            int placement = StartHiddenPlacement();
            // Until it places the drone, a relocation request (a newer host State) retargets it.
            _rescuePlacement = placement;
            _rescueRetargeted = false;
            float dematerializeSeconds = CourierDroneRuntimeAssets.PlayDematerializeOut(_droneVisual);
            // With no dissolve (no material to run it on) the drone hides for
            // DroneMovementRules.HiddenRelocateSeconds instead, so the rescue is never a visible jump.
            bool hidden = dematerializeSeconds <= 0.001f;
            if (hidden)
            {
                _droneVisual.SetActive(false);
                yield return new WaitForSeconds(DroneMovementRules.HiddenRelocateSeconds);
            }
            else
            {
                // A hidden relocation waits the dissolve out (HiddenRelocationRoutine).
                _followRescueDissolveUntil = Time.time + dematerializeSeconds + FOLLOW_RESCUE_DISSOLVE_MARGIN_SECONDS;
                yield return new WaitForSeconds(dematerializeSeconds);
            }

            if (_droneVisual == null || version != _routeVersion || !IsCurrentPlacement(placement))
            {
                EndHiddenPlacement(placement);
                // #782: an order given during the dematerialize must not leave the drone dissolved. A
                // route crossing that has the visual hidden cannot run the dissolve; it stays as is.
                if (_droneVisual != null && _droneVisual.activeInHierarchy)
                    PlayFollowRescueMaterializeIn(dematerializeSeconds);
                // Nor hidden, unless a newer hidden placement keeps it so.
                if (hidden)
                    ShowDroneAfterCutHide();
                EndFollowRescue(serial);
                yield break;
            }

            // The current placement, with no yield left; it shows the drone itself below.
            EndHiddenPlacement(placement);
            // A relocation request taken while the rescue ran (a newer host State) is placed
            // instead of the rescue's own point: the newest destination and side win.
            bool retargeted = _rescueRetargeted;
            _rescuePlacement = -1;
            _rescueRetargeted = false;
            Vector3 placeGround = retargeted ? _rescueRetargetGround : rescueGround;
            bool placeInside = retargeted ? _rescueRetargetInside : toInside;
            Vector3 resolvedRescueGround = ResampleGroundPoint(placeGround, placeGround);
            // #782 A2: a follow rescue's point is already on the target's floor (the validated ship
            // dock, a ring point on the target's side); a re-snap that leaves the ship room or drops
            // more than a floor below it is ignored. A route rescue's drop node sits over the floor
            // and keeps its re-snap.
            if (keepRequestedLevel && !retargeted)
                resolvedRescueGround = KeepFollowRescueLevel(rescueGround, resolvedRescueGround);
            if (resolvedRescueGround != Vector3.zero)
            {
                Vector3 previousGround = _droneGroundPosition;
                bool previousInside = _droneIsInside;
                _droneGroundPosition = resolvedRescueGround;
                _droneIsInside = placeInside;
                // #782: a host State from before this peer's side change must not undo it.
                if (placeInside != previousInside)
                    _followLocalSideChangedAt = Time.time;
                _droneVisual.transform.position = ToFlightPosition(resolvedRescueGround);
                _followSmoothVelocity = Vector3.zero;
                _followLevelTransferUntil = 0f;
                _followLevelHoldUntil = 0f;
                _dynamicHoverHeight = VISUAL_FLIGHT_HEIGHT;
                ClearFollowPathCache();
                ClearFollowEntrance();
                // A rescue ends a flown State correction and the host-State hold.
                ClearStateCorrection();
                // A State a retargeted rescue placed armed that hold at this point and keeps
                // it, and its request's settle applies.
                if (!retargeted)
                {
                    ClearFollowHostStateHold();
                }
                else if (_rescueRetargetSettle.HasValue)
                {
                    _followSettled = _rescueRetargetSettle.Value;
                    // #806 S8 F6: a SUMMON flight ends where the drone settles by its owner.
                    if (_followSettled)
                        _summonFlightRouteVersion = -1;
                }
                if (hidden)
                    _droneVisual.SetActive(true);
                _movementCounters.RecordStuckRescue();
                Plugin.Log?.LogInfo(string.Format(
                    CultureInfo.InvariantCulture,
                    "[Y4NGZ.Drone] stuck-rescue teleport to {0} from {1} inside {2}->{3} ({4}{5})",
                    FormatNavVector(resolvedRescueGround),
                    FormatNavVector(previousGround),
                    previousInside,
                    _droneIsInside,
                    reason ?? "stuck",
                    retargeted ? "; placed for " + (_rescueRetargetReason ?? "-") : string.Empty));
                PlayFollowRescueMaterializeIn(dematerializeSeconds);
            }

            // A hidden rescue that placed nothing shows the drone where it was.
            if (hidden && _droneVisual != null && !_droneVisual.activeSelf)
                _droneVisual.SetActive(true);

            ResetFollowStuckState();
            EndFollowRescue(serial);
        }

        private static void EndFollowRescue(int serial)
        {
            if (serial == _followRescueSerial)
                _stuckRescueActive = false;
        }

        /// <summary>
        /// #782: the materialize-in that ends a rescue. A follow crossing hides the visual, which
        /// would stop the dissolve part-way, so FollowThroughEntrance waits until it has played. A
        /// zero dematerialize means no dissolve ran, so there is nothing to wait for.
        /// </summary>
        private static void PlayFollowRescueMaterializeIn(float dematerializeSeconds)
        {
            CourierDroneRuntimeAssets.PlayMaterializeIn(_droneVisual);
            if (dematerializeSeconds > 0.001f)
                _followRescueMaterializeUntil = Time.time + FOLLOW_RESCUE_MATERIALIZE_SECONDS;
        }

        /// <summary>
        /// Flies SEND HOME's route leg by leg: an entrance crossing runs TransitionThroughEntrance,
        /// every other leg its BuildNavMeshPath segments. #782 A2: a crossing out of the facility
        /// whose next leg (outside door to ship approach) has no complete NavMesh path, or one longer
        /// than ROUTE_SHIP_RELOCATE_PATH_LENGTH, delivers the drone through the door to the ship drop
        /// (RelocateRouteToShipDrop) and skips the remaining legs. That leg is built once at the
        /// crossing and flown from there when it is kept.
        /// </summary>
        private static IEnumerator MoveAlongRoute(CourierCommand command, List<Vector3> route, int version)
        {
            if (_droneVisual == null || route.Count == 0)
                yield break;

            _lastRouteMoveBlocked = false;
            _droneGroundPosition = route[0];
            Vector3 previousPosition = _droneVisual.transform.position;
            List<Vector3> builtLegPath = null;
            int builtLegIndex = -1;
            for (int i = 1; i < route.Count; i++)
            {
                // F-DRONE-10: the visual can be nulled from outside the coroutine (DestroyDroneLocal /
                // ResetDroneState) between yields, so every dereference below is guarded.
                if (version != _routeVersion || _lastRouteMoveBlocked || _droneVisual == null)
                    yield break;

                Vector3 from = route[i - 1];
                Vector3 to = route[i];
                if (IsEntranceTransition(command, from, to))
                {
                    bool toInside = IsSameRoutePoint(to, command.InsideEntrancePosition);
                    if (!toInside && i + 1 < route.Count && command.DropPosition != Vector3.zero)
                    {
                        builtLegPath = BuildNavMeshPath(to, route[i + 1], IsLandAtReachableEndLeg(command, route, i + 1), out bool legComplete, out float legLength);
                        builtLegIndex = i + 1;
                        if (!legComplete || legLength > ROUTE_SHIP_RELOCATE_PATH_LENGTH)
                        {
                            yield return RelocateRouteToShipDrop(command.DropPosition, to, toInside, legComplete ? "long" : "partial", legLength, version);
                            yield break;
                        }
                    }

                    int placement = StartHiddenPlacement();
                    yield return TransitionThroughEntrance(to, toInside, version, placement);
                    if (version != _routeVersion || _droneVisual == null)
                        yield break;

                    // Where the crossing left the drone (its door, unless a newer hidden placement
                    // superseded it).
                    previousPosition = _droneVisual.transform.position;
                }
                else
                {
                    List<Vector3> path = builtLegIndex == i ? builtLegPath : BuildNavMeshPath(from, to, IsLandAtReachableEndLeg(command, route, i));
                    for (int p = 1; p < path.Count; p++)
                    {
                        if (version != _routeVersion || _droneVisual == null)
                            yield break;

                        yield return MoveDroneSegment(path[p - 1], path[p], previousPosition.x, previousPosition.y, previousPosition.z, version);
                        if (_lastRouteMoveBlocked || version != _routeVersion || _droneVisual == null)
                            yield break;

                        previousPosition = _droneVisual.transform.position;
                    }

                    if (version != _routeVersion || _droneVisual == null)
                        yield break;

                    previousPosition = _droneVisual.transform.position;
                    if ((_droneGroundPosition - to).sqrMagnitude <= 0.25f)
                        _droneGroundPosition = ResampleMoveGroundPoint(to, _droneGroundPosition);
                }
            }
        }

        /// <summary>
        /// #782: the final leg of a drop beside a player lands at the NavMesh end when its drop point
        /// is behind a wall from there, instead of pushing into the wall. A ship drop banks the cargo
        /// in the ship, so it must reach the ship itself.
        /// </summary>
        private static bool IsLandAtReachableEndLeg(CourierCommand command, List<Vector3> route, int leg)
        {
            return leg == route.Count - 1 && command != null && !command.DropIsInShip;
        }

        private static IEnumerator MoveDroneSegment(Vector3 fromGround, Vector3 toGround, float previousX, float previousY, float previousZ, int version)
        {
            Vector3 previousPosition = new Vector3(previousX, previousY, previousZ);
            Vector3 startGround = ResampleMoveGroundPoint(fromGround, fromGround);
            Vector3 endGround = ResampleMoveGroundPoint(toGround, toGround);
            Vector3 start = ToFlightPosition(startGround);
            Vector3 end = ToFlightPosition(endGround);
            float distance = Vector3.Distance(start, end);
            float duration = Mathf.Max(distance / VISUAL_SPEED, 0.2f);
            float maxDuration = Mathf.Max(duration * 2.25f, duration + 1.2f);
            float elapsed = 0f;
            // The base the first step is smoothed from and its facing delta measured from: the
            // passed root without the bob the last flight write added; then each step's base.
            Vector3 previousBasePosition = WithoutLastFlightOffset(previousPosition);
            Vector3 routeSmoothVelocity = Vector3.zero;
            Vector3 currentGround = _droneGroundPosition != Vector3.zero ? _droneGroundPosition : startGround;
            _lastRouteMoveBlocked = false;
            float stallWindowAt = 0f;
            float stallWindowRemaining = Vector3.Distance(previousBasePosition, end);
            float stallWindowRemainingXZ = HorizontalDistance(previousBasePosition, end);
            bool stalled = false;
            // #782 A2: a sidestep around a head-on block (the side point, then the pass point) and
            // when the next one may be tried.
            Vector3 sidestepSide = Vector3.zero;
            Vector3 sidestepPass = Vector3.zero;
            float sidestepUntil = 0f;
            float nextSidestepAt = 0f;
            int sidestepRestarts = 0;

            while (elapsed < maxDuration)
            {
                if (version != _routeVersion || _droneVisual == null)
                    yield break;

                if ((currentGround - endGround).sqrMagnitude <= 0.04f)
                    break;

                // #782: a segment that gains less than ROUTE_STALL_MIN_PROGRESS on its end in
                // ROUTE_STALL_SECONDS while it is still more than ROUTE_SEGMENT_END_TOLERANCE from it
                // across the ground reports blocked now, so the route's retry and recover run instead
                // of pushing into the obstacle until the timer runs out and then jumping the rest. The
                // gain counts across the ground or in flight, whichever is larger, so a climb onto a
                // ledge or the ship's floor counts; the exit reads only the ground gap, because the
                // end's flight point sits at the fixed hover and the drone at its dynamic one.
                if (elapsed - stallWindowAt >= ROUTE_STALL_SECONDS)
                {
                    float remaining = Vector3.Distance(previousBasePosition, end);
                    float remainingXZ = HorizontalDistance(previousBasePosition, end);
                    float progress = Mathf.Max(stallWindowRemainingXZ - remainingXZ, stallWindowRemaining - remaining);
                    if (remainingXZ > ROUTE_SEGMENT_END_TOLERANCE && progress < ROUTE_STALL_MIN_PROGRESS)
                    {
                        stalled = true;
                        break;
                    }

                    stallWindowAt = elapsed;
                    stallWindowRemaining = remaining;
                    stallWindowRemainingXZ = remainingXZ;
                }

                // #782 A2: a sidestep in flight steers around its head-on block before the segment's end.
                Vector3 steerGround = TryAdvanceSidestep(currentGround, ref sidestepSide, ref sidestepPass, ref sidestepUntil, out Vector3 sidestepTarget)
                    ? sidestepTarget
                    : endGround;
                Vector3 nextGround = Vector3.SmoothDamp(
                    currentGround,
                    steerGround,
                    ref routeSmoothVelocity,
                    FOLLOW_MOVE_SMOOTH_TIME,
                    VISUAL_SPEED,
                    Time.deltaTime);
                nextGround = ResampleMoveGroundPoint(nextGround, currentGround);
                Vector3 hoverGround = ResolveHoverGround(nextGround, steerGround);
                Vector3 nextBasePosition = ToSmoothedFlightPosition(hoverGround, previousBasePosition.y);
                // #782 A2: the step's vertical part is swept before the clutter cast moves it sideways.
                nextBasePosition.y = ClampVerticalFlightMove(previousBasePosition, nextBasePosition.y, out _);
                if (TryResolveClutterMove(previousBasePosition, nextBasePosition, hoverGround, out Vector3 adjustedPosition, out bool clutterBlocked, out RaycastHit blockHit))
                {
                    Vector3 sweptPosition = nextBasePosition;
                    nextBasePosition = ClampClutterVerticalMove(previousBasePosition, nextBasePosition.y, adjustedPosition);
                    // A clutter climb ramps at most VisibleStepMaxMeters a frame from the base the step
                    // started from, rising at that XZ until it is at the height its advance was swept at.
                    nextBasePosition = CapClutterHeightStep(nextBasePosition, sweptPosition.y, previousBasePosition);
                    nextGround = ResampleMoveGroundPoint(new Vector3(nextBasePosition.x, nextGround.y, nextBasePosition.z), currentGround);
                    MatchHorizontalVelocityToTravel(ref routeSmoothVelocity, currentGround, nextGround);
                    if (clutterBlocked)
                    {
                        // #782 A2: a block during a sidestep ends it; a head-on block starts one.
                        if (sidestepUntil > 0f)
                        {
                            sidestepUntil = 0f;
                        }
                        else if (Time.time >= nextSidestepAt && IsHeadOnBlock(previousBasePosition, sweptPosition, blockHit, out Vector3 moveDirection))
                        {
                            nextSidestepAt = Time.time + FOLLOW_SIDESTEP_INTERVAL;
                            if (TryFindSidestep(previousBasePosition, currentGround.y, moveDirection, blockHit, endGround, Vector3.zero, out sidestepSide, out sidestepPass))
                            {
                                sidestepUntil = Time.time + FOLLOW_SIDESTEP_HOLD_SECONDS;
                                routeSmoothVelocity = Vector3.zero;
                                // A sidestep is progress, not a stall: its window starts over, for the first
                                // ROUTE_STALL_SIDESTEP_RESTARTS of a segment. Sidesteps that keep getting found without
                                // the drone gaining (a door jamb) must not keep the stall rule from ending the segment.
                                if (sidestepRestarts < ROUTE_STALL_SIDESTEP_RESTARTS)
                                {
                                    sidestepRestarts++;
                                    stallWindowAt = elapsed;
                                    stallWindowRemaining = Vector3.Distance(previousBasePosition, end);
                                    stallWindowRemainingXZ = HorizontalDistance(previousBasePosition, end);
                                }
                            }
                        }
                    }
                }

                // #782 A2: a flight far over its ground takes the floor under it as the ground.
                nextGround = ResyncGroundUnderFlight(nextBasePosition, nextGround);

                Vector3 nextPosition = ApplyFlightBob(nextBasePosition);
                _droneVisual.transform.position = nextPosition;
                Vector3 travelDelta = nextBasePosition - previousBasePosition;
                FaceTravelDirection(_droneVisual.transform, travelDelta.x, travelDelta.y, travelDelta.z);
                _droneGroundPosition = nextGround;
                UpdateCarriedItemTransforms();
                previousPosition = nextPosition;
                previousBasePosition = nextBasePosition;
                currentGround = nextGround;

                elapsed += Time.deltaTime;
                yield return null;
            }

            // F-DRONE-10: the loop exits on its own timer too, so the fall-through needs the same
            // null/version guard the loop body has.
            if (_droneVisual == null || version != _routeVersion)
                yield break;

            if (stalled)
            {
                _lastRouteMoveBlocked = true;
                LogRouteSegmentStalled(elapsed, HorizontalDistance(previousBasePosition, end));
                yield break;
            }

            Vector3 finalPosition = end;
            if (TryResolveClutterMove(previousBasePosition, finalPosition, endGround, out Vector3 finalAdjustedPosition, out bool finalBlocked))
            {
                finalPosition = finalAdjustedPosition;
                endGround = ResampleMoveGroundPoint(new Vector3(finalPosition.x, endGround.y, finalPosition.z), _droneGroundPosition != Vector3.zero ? _droneGroundPosition : endGround);
                _lastRouteMoveBlocked = finalBlocked || (endGround - toGround).sqrMagnitude > ROUTE_SEGMENT_END_TOLERANCE * ROUTE_SEGMENT_END_TOLERANCE;
            }

            // The closing placement (DroneMovementRules.ClassifySegmentEnd). Place moves the root to
            // the end, a move within VisibleStepMaxMeters. Otherwise the root stays and its ground is the floor
            // under it: Arrived (a raised hover over the end, within ROUTE_SEGMENT_END_TOLERANCE across) ends the
            // segment there; Blocked (a segment that ran out of time short of its end) reports it blocked, so
            // the route's retry or rescue runs and SEND HOME never lands or banks from it.
            Vector3 root = _droneVisual.transform.position;
            float finalMove = Vector3.Distance(root, finalPosition);
            float finalGap = HorizontalDistance(root, finalPosition);
            DroneMovementRules.SegmentEndAction endAction = DroneMovementRules.ClassifySegmentEnd(finalMove, finalGap, ROUTE_SEGMENT_END_TOLERANCE);
            if (endAction == DroneMovementRules.SegmentEndAction.Place)
            {
                _droneVisual.transform.position = finalPosition;
                _droneGroundPosition = endGround;
                _movementCounters.RecordVisibleCorrection(finalMove);
            }
            else
            {
                Vector3 underGround = _droneGroundPosition != Vector3.zero ? _droneGroundPosition : endGround;
                _droneGroundPosition = ResampleMoveGroundPoint(new Vector3(root.x, underGround.y, root.z), underGround);
                if (endAction == DroneMovementRules.SegmentEndAction.Blocked)
                {
                    _lastRouteMoveBlocked = true;
                    LogRouteSegmentStalled(elapsed, finalGap);
                }
            }

            UpdateCarriedItemTransforms();
            yield return new WaitForSeconds(0.05f);
        }

        /// <summary>SEND HOME's route: drone, the entrance pair when it must change sides, the ship approach, the drop.</summary>
        private static List<Vector3> BuildRouteToDrop(CourierCommand command)
        {
            List<Vector3> route = new List<Vector3>();
            AddRoutePoint(route, CurrentDroneGroundPositionOr(command.DroneStartPosition));

            if (_droneIsInside != command.DropIsInFactory)
            {
                if (_droneIsInside)
                {
                    AddRoutePoint(route, command.InsideEntrancePosition);
                    AddRoutePoint(route, command.OutsideEntrancePosition);
                }
                else
                {
                    AddRoutePoint(route, command.OutsideEntrancePosition);
                    AddRoutePoint(route, command.InsideEntrancePosition);
                }
            }

            AddRoutePoint(route, FindShipApproachPosition(command.DropPosition));
            AddRoutePoint(route, command.DropPosition);
            return route;
        }

        /// <summary>
        /// A route leg: the drone's point, the NavMesh corners to the leg's end, the end. #782: with
        /// landAtReachableEnd (the final drop) an end the hover sphere cannot reach from the last
        /// corner (it snapped behind a wall) is left off, so the drone lands at that corner.
        /// </summary>
        private static List<Vector3> BuildNavMeshPath(Vector3 from, Vector3 to, bool landAtReachableEnd = false)
        {
            return BuildNavMeshPath(from, to, landAtReachableEnd, out _, out _);
        }

        /// <summary>
        /// #782 A2: BuildNavMeshPath that also says whether the leg's corners come from a complete
        /// NavMesh path and how long the leg is along the raw NavMesh corners (and its end), before
        /// the clearance offsets and detours shape the points it returns.
        /// </summary>
        private static List<Vector3> BuildNavMeshPath(Vector3 from, Vector3 to, bool landAtReachableEnd, out bool complete, out float length)
        {
            List<Vector3> points = new List<Vector3>();
            AddRoutePoint(points, from);

            bool cornersFound = TryCalculateNavMeshPath(from, to, out Vector3[] corners, out complete);
            if (cornersFound)
            {
                for (int i = 0; i < corners.Length; i++)
                    AddRoutePoint(points, corners[i]);
            }

            if (!landAtReachableEnd || !cornersFound || points.Count == 0 || IsRouteEndReachable(points[points.Count - 1], to))
                AddRoutePoint(points, to);
            // #782 A2: the leg's length is the raw NavMesh path's, before the clearance offsets and
            // detours shape it, so the relocate decision does not move with them.
            length = 0f;
            for (int i = 1; i < points.Count; i++)
                length += Vector3.Distance(points[i - 1], points[i]);
            // #782: route corners keep the drone's clearance off door jambs too; from and to stay.
            OffsetPathCornersForClearance(points);
            InsertPathDetours(points, ROUTE_DETOURS_PER_LEG);
            return points;
        }

        private static bool IsRouteEndReachable(Vector3 last, Vector3 end)
        {
            return HorizontalDistance(last, end) <= 0.5f || CanReachWaypointAtHoverHeight(last, end);
        }

        private static List<Vector3> GetFollowPath(Vector3 from, Vector3 to, bool shipDock)
        {
            bool targetMoved = _cachedFollowPathTarget == Vector3.zero
                || (_cachedFollowPathTarget - to).sqrMagnitude > NAVMESH_REPATH_TARGET_MOVE_DISTANCE * NAVMESH_REPATH_TARGET_MOVE_DISTANCE;
            bool expired = Time.time >= _nextFollowRepathAt;
            if (CachedFollowPath.Count == 0 || targetMoved || expired)
            {
                BuildFollowPath(from, to, shipDock);
                _cachedFollowPathTarget = to;
                _nextFollowRepathAt = Time.time + NAVMESH_REPATH_INTERVAL;
            }

            TrimFollowPath(from);
            return CachedFollowPath;
        }

        /// <summary>
        /// #782: rebuilds CachedFollowPath from the drone to the follow target: the NavMesh path when
        /// it is complete, the target's complete path to the drone flown reversed (the drone climbs
        /// what a walker can only drop down), or a partial path (it ends at the closest reachable
        /// point), else straight at the target, which the collision code slides along. The target
        /// follows the last corner when a hover-height cast from that corner reaches it, or #782 A2
        /// always when an accepted partial path ends within FOLLOW_PARTIAL_GAP_FLY_DISTANCE of it (the
        /// drone flies the gap). A target in the ship is reached through the ship door approach and
        /// then its dock; #782 A2: once the drone is in the ship room, straight at the dock when the
        /// planning sweep reaches it, else along the ship floor's NavMesh path to it. Corners then
        /// move off walls, blocked segments get detours, and the repath counts toward the
        /// path-failure rescue unless it found a usable path or a clear direct line.
        /// </summary>
        private static void BuildFollowPath(Vector3 from, Vector3 to, bool shipDock)
        {
            List<Vector3> path = CachedFollowPath;
            path.Clear();
            AddRoutePoint(path, from);
            if (shipDock && IsGroundInShipRoom(from))
            {
                if (CanReachWaypointAtHoverHeight(from, to))
                {
                    AddRoutePoint(path, to);
                    RecordFollowPathResult(NavMeshPathStatus.PathComplete, pathUsable: true);
                    return;
                }

                // #782 A2: the straight line runs into the storage closet, a bunk or a wall: the ship
                // floor's NavMesh leads to the dock, its corners off walls and up to a route leg's
                // detours. A blocked line with no usable path counts as a path failure.
                NavMeshPathStatus shipStatus = CalculateFollowNavMeshPath(from, to, path, out bool shipPartialAccepted);
                AddRoutePoint(path, to);
                OffsetPathCornersForClearance(path);
                InsertPathDetours(path, ROUTE_DETOURS_PER_LEG);
                RecordFollowPathResult(shipStatus, shipStatus == NavMeshPathStatus.PathComplete || shipPartialAccepted);
                return;
            }

            Vector3 pathTarget = shipDock ? FindShipApproachPosition(to) : to;
            NavMeshPathStatus status = CalculateFollowNavMeshPath(from, pathTarget, path, out bool partialAccepted);
            bool directClear = status != NavMeshPathStatus.PathComplete && !partialAccepted && CanMoveDirectToFollowTarget(from, pathTarget);
            if (status == NavMeshPathStatus.PathInvalid)
                AddRoutePoint(path, pathTarget);
            else if (partialAccepted && HorizontalDistance(path[path.Count - 1], pathTarget) < FOLLOW_PARTIAL_GAP_FLY_DISTANCE)
                AddRoutePoint(path, pathTarget);
            else
                AppendFollowTargetIfReachable(path, pathTarget);

            // The dock is off the NavMesh; it follows the ship door approach once the path reaches
            // the approach, never straight from a partial end short of the door (under the hull).
            if (shipDock && IsFollowPathEndAt(path, pathTarget))
                AddRoutePoint(path, to);

            OffsetPathCornersForClearance(path);
            InsertPathDetours(path, FOLLOW_DETOURS_PER_PATH);
            RecordFollowPathResult(status, status == NavMeshPathStatus.PathComplete || partialAccepted || directClear);
        }

        private static bool IsFollowPathEndAt(List<Vector3> path, Vector3 point)
        {
            if (path.Count == 0)
                return false;

            Vector3 offset = path[path.Count - 1] - point;
            return offset.x * offset.x + offset.z * offset.z <= FOLLOW_WAYPOINT_REACH_DISTANCE * FOLLOW_WAYPOINT_REACH_DISTANCE
                && Mathf.Abs(offset.y) <= FOLLOW_WAYPOINT_REACH_HEIGHT;
        }

        private static Vector3 SelectFollowWaypoint(List<Vector3> path, Vector3 currentGround, Vector3 fallbackTarget)
        {
            // #782: never zero for a valid target. With no usable waypoint the drone steers at the
            // target, and the collision code slides it along whatever is in the way.
            if (path == null || path.Count <= 1)
                return fallbackTarget;

            TrimFollowPath(currentGround);
            // #782: every candidate is swept from the same point, so its planning radius is resolved once.
            float castRadius = ResolvePlanningCastRadius(ToHoverFlightPosition(currentGround));
            int lastCandidate = path.Count - 1;
            for (int i = lastCandidate; i >= 1; i--)
            {
                Vector3 candidate = path[i];
                if (candidate == Vector3.zero)
                    continue;
                if ((candidate - currentGround).sqrMagnitude > FOLLOW_LOOKAHEAD_DISTANCE * FOLLOW_LOOKAHEAD_DISTANCE)
                    continue;
                if (CanReachWaypointAtHoverHeight(currentGround, candidate, castRadius))
                    return candidate;
            }

            return path.Count > 1 ? path[1] : fallbackTarget;
        }

        private static void ClearFollowPathCache()
        {
            CachedFollowPath.Clear();
            _cachedFollowPathTarget = Vector3.zero;
            _nextFollowRepathAt = 0f;
        }

        private static void ResetFollowMovementState(bool keepHostState = false)
        {
            _followSmoothVelocity = Vector3.zero;
            _nextHoverProbeAt = 0f;
            _dynamicHoverHeight = VISUAL_FLIGHT_HEIGHT;
            _followLevelTransferUntil = 0f;
            _followLastWaypoint = Vector3.zero;
            _shipDockCachedAt = float.NegativeInfinity;
            _nextCollisionRepathAt = 0f;
            // F-DRONE-9: force a fresh cargo floor sample after a teleport/route change rather than
            // carrying the throttled one across.
            _nextCarriedGroundProbeAt = 0f;
            _carriedGroundValid = false;
            ResetFollowStuckState();
            ClearFollowEntrance();
            _followEntranceTransitionRequested = false;
            // #782: a rescue still pending here belongs to a follow that ended (its version is stale
            // or the drone is gone); its flag must not hold the next follow, which waits while it is set.
            _followRescueSerial++;
            _stuckRescueActive = false;
            _followLocalSideChangedAt = float.NegativeInfinity;
            // A new follow or order starts with no flown correction, no host-State hold and no
            // pilot pose follow. A follow crossing that took a follow State keeps that State's
            // correction and hold (keepHostState).
            if (!keepHostState)
            {
                ClearStateCorrection();
                ClearFollowHostStateHold();
            }
            _pilotPoseFollowing = false;
            ClearFollowBailLog();
        }

        private static void ResetFollowStuckState()
        {
            _stuckWindowStartGround = Vector3.zero;
            _stuckWindowStartTarget = Vector3.zero;
            _stuckWindowStartPathRemaining = -1f;
            _stuckWindowStartAt = 0f;
            _stuckEpisodeStartAt = 0f;
            _stuckRepathIssued = false;
            _stuckNudgeIssued = false;
            _followSidestepUntil = 0f;
            _nextFollowSidestepAt = 0f;
            _followHeadOnAt = float.NegativeInfinity;
            _followLevelBackoffUntil = 0f;
            _nextFollowLevelBackoffAt = 0f;
            _followLevelHoldUntil = 0f;
            _followLevelBackoffCount = 0;
            _followLevelBackoffWindowRestarted = false;
            _stuckWindowSawSidestep = false;
            ResetFollowPathFailures();
        }

        /// <summary>
        /// The NavMesh corners of a route leg (BuildNavMeshPath). #782: a leg with no complete path
        /// flies the end's complete path back to the start reversed when there is one (the drone
        /// climbs a ledge or the ship's boarding steps that a walker can only drop down); #782 A2:
        /// else the complete path between the raw endpoints, forward or reversed (TryCalculateRawRoutePath);
        /// else a partial path whose last corner is horizontally closer to the leg's end than its
        /// start is (by at least FOLLOW_WAYPOINT_REACH_DISTANCE); the route then flies on from that
        /// corner to the end, as it does past a complete path. A rejected partial leaves the leg to
        /// fly straight at its end, which BuildNavMeshPath appends. complete is true when the corners
        /// come from a complete path.
        /// </summary>
        private static bool TryCalculateNavMeshPath(Vector3 from, Vector3 to, out Vector3[] corners, out bool complete)
        {
            corners = null;
            complete = false;
            if (!NavMesh.SamplePosition(from, out NavMeshHit startHit, NAVMESH_SAMPLE_RADIUS, NavMesh.AllAreas))
            {
                LogNavPathOffMesh("start off-mesh", from, to);
                return false;
            }
            if (!NavMesh.SamplePosition(to, out NavMeshHit endHit, NAVMESH_SAMPLE_RADIUS, NavMesh.AllAreas))
            {
                LogNavPathOffMesh("end off-mesh", from, to);
                return false;
            }

            NavMeshPath path = new NavMeshPath();
            bool calculated = NavMesh.CalculatePath(startHit.position, endHit.position, NavMesh.AllAreas, path);
            NavMeshPathStatus status = path.status;
            Vector3[] pathCorners = calculated && status != NavMeshPathStatus.PathInvalid ? path.corners : null;
            if (status == NavMeshPathStatus.PathComplete && pathCorners != null && pathCorners.Length >= 2)
            {
                corners = pathCorners;
                complete = true;
                LogNavPathEndSnap(from, to, endHit.position);
                return true;
            }

            NavMeshPath scratch = new NavMeshPath();
            if (status != NavMeshPathStatus.PathComplete)
            {
                if (NavMesh.CalculatePath(endHit.position, startHit.position, NavMesh.AllAreas, scratch)
                    && scratch.status == NavMeshPathStatus.PathComplete)
                {
                    Vector3[] reverseCorners = scratch.corners;
                    if (reverseCorners.Length >= 2)
                    {
                        Array.Reverse(reverseCorners);
                        corners = reverseCorners;
                        complete = true;
                        LogNavPathAccepted("reversed", from, to, reverseCorners[reverseCorners.Length - 1], reverseCorners.Length);
                        return true;
                    }
                }
            }

            if (TryCalculateRawRoutePath(from, to, scratch, out Vector3[] rawCorners))
            {
                corners = rawCorners;
                complete = true;
                return true;
            }

            if (status != NavMeshPathStatus.PathPartial
                || pathCorners == null
                || pathCorners.Length < 2
                || !IsPartialPathProgress(from, to, pathCorners[pathCorners.Length - 1]))
            {
                LogNavPathStatusFailure(from, to, path, calculated);
                return false;
            }

            corners = pathCorners;
            LogNavPathAccepted("partial", from, to, pathCorners[pathCorners.Length - 1], pathCorners.Length);
            return true;
        }

        /// <summary>
        /// #782 A2: a route leg's sampled ends can land on a small NavMesh island (the 8 m sample of
        /// a door's point picks the nearest polygon) whose paths go nowhere, while CalculatePath maps
        /// the raw endpoints onto the mesh the leg really runs on. The raw endpoints' complete path,
        /// or the end's complete path to the start reversed, is accepted as "raw" or "raw reversed".
        /// The follow path query keeps its sampled ends.
        /// </summary>
        private static bool TryCalculateRawRoutePath(Vector3 from, Vector3 to, NavMeshPath scratch, out Vector3[] corners)
        {
            corners = null;
            if (NavMesh.CalculatePath(from, to, NavMesh.AllAreas, scratch) && scratch.status == NavMeshPathStatus.PathComplete)
            {
                Vector3[] forwardCorners = scratch.corners;
                if (forwardCorners.Length >= 2)
                {
                    corners = forwardCorners;
                    LogNavPathAccepted("raw", from, to, forwardCorners[forwardCorners.Length - 1], forwardCorners.Length);
                    return true;
                }
            }

            if (NavMesh.CalculatePath(to, from, NavMesh.AllAreas, scratch) && scratch.status == NavMeshPathStatus.PathComplete)
            {
                Vector3[] reverseCorners = scratch.corners;
                if (reverseCorners.Length >= 2)
                {
                    Array.Reverse(reverseCorners);
                    corners = reverseCorners;
                    LogNavPathAccepted("raw reversed", from, to, reverseCorners[reverseCorners.Length - 1], reverseCorners.Length);
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// #782: the follow variant of TryCalculateNavMeshPath, which routes keep. Appends the
        /// corners of a complete path, of the target's complete path to the drone reversed, or of a
        /// partial path (it ends at the closest reachable point) to output and returns the status
        /// (PathComplete for a reversed path); PathInvalid when an end is off the NavMesh or no
        /// usable path came back. partialAccepted is true for a partial path that gains on the
        /// target. One NavMeshPath per direction and one corner buffer serve every follow repath.
        /// #782 A2: each end is sampled on its own level (SampleFollowPathEnd).
        /// </summary>
        private static NavMeshPathStatus CalculateFollowNavMeshPath(Vector3 from, Vector3 to, List<Vector3> output, out bool partialAccepted)
        {
            partialAccepted = false;
            if (!SampleFollowPathEnd(from, out NavMeshHit startHit))
            {
                LogNavPathOffMesh("start off-mesh", from, to);
                return NavMeshPathStatus.PathInvalid;
            }
            if (!SampleFollowPathEnd(to, out NavMeshHit endHit))
            {
                LogNavPathOffMesh("end off-mesh", from, to);
                return NavMeshPathStatus.PathInvalid;
            }

            NavMeshPath path = _followNavMeshPath ?? (_followNavMeshPath = new NavMeshPath());
            path.ClearCorners();
            bool calculated = NavMesh.CalculatePath(startHit.position, endHit.position, NavMesh.AllAreas, path);
            NavMeshPathStatus status = calculated ? path.status : NavMeshPathStatus.PathInvalid;
            if (status != NavMeshPathStatus.PathComplete && TryAppendReversedFollowPath(startHit.position, endHit.position, output, from, to))
                return NavMeshPathStatus.PathComplete;

            int count = status != NavMeshPathStatus.PathInvalid ? path.GetCornersNonAlloc(FollowNavMeshCorners) : 0;
            if (count < 2)
            {
                LogNavPathStatusFailure(from, to, path, calculated);
                return NavMeshPathStatus.PathInvalid;
            }

            if (status == NavMeshPathStatus.PathComplete)
            {
                LogNavPathEndSnap(from, to, endHit.position);
            }
            else
            {
                partialAccepted = status == NavMeshPathStatus.PathPartial && IsPartialPathProgress(from, to, FollowNavMeshCorners[count - 1]);
                if (partialAccepted)
                    LogNavPathAccepted("partial", from, to, FollowNavMeshCorners[count - 1], count);
                else
                    LogNavPathStatusFailure(from, to, path, calculated);
            }

            for (int i = 0; i < count; i++)
                AddRoutePoint(output, FollowNavMeshCorners[i]);
            return status;
        }

        /// <summary>
        /// #782: a flying drone climbs what a walker can only drop down: when the target has a
        /// complete path to the drone (a ledge, the ship's boarding steps), its corners are appended
        /// reversed, from the drone to the target.
        /// </summary>
        private static bool TryAppendReversedFollowPath(Vector3 startOnMesh, Vector3 endOnMesh, List<Vector3> output, Vector3 from, Vector3 to)
        {
            NavMeshPath reverse = _followReverseNavMeshPath ?? (_followReverseNavMeshPath = new NavMeshPath());
            reverse.ClearCorners();
            if (!NavMesh.CalculatePath(endOnMesh, startOnMesh, NavMesh.AllAreas, reverse) || reverse.status != NavMeshPathStatus.PathComplete)
                return false;

            int count = reverse.GetCornersNonAlloc(FollowNavMeshCorners);
            if (count < 2)
                return false;

            for (int i = count - 1; i >= 0; i--)
                AddRoutePoint(output, FollowNavMeshCorners[i]);
            LogNavPathAccepted("reversed", from, to, FollowNavMeshCorners[0], count);
            return true;
        }

        /// <summary>
        /// #782: a partial path is usable when its last corner is horizontally closer to the target
        /// than its start is; #782 A2: by at least FOLLOW_WAYPOINT_REACH_DISTANCE, so a path that
        /// ends about where it starts (a 2 cm gain short of a 6 m gap) is no progress.
        /// </summary>
        private static bool IsPartialPathProgress(Vector3 from, Vector3 to, Vector3 last)
        {
            return HorizontalDistance(from, to) - HorizontalDistance(last, to) >= FOLLOW_WAYPOINT_REACH_DISTANCE;
        }

        private static MainEntranceRoute FindMainEntranceRoute()
        {
            EntranceTeleport[] entrances = GetRoundEntrances();

            MainEntranceRoute route = new MainEntranceRoute();

            for (int i = 0; i < entrances.Length; i++)
            {
                EntranceTeleport entrance = entrances[i];
                if (entrance == null || entrance.entranceId != 0)
                    continue;

                Vector3 position = ResolveEntrancePosition(entrance);
                if (position == Vector3.zero)
                    continue;

                if (entrance.isEntranceToBuilding)
                    route.OutsidePosition = FirstNonZero(route.OutsidePosition, position);
                else
                    route.InsidePosition = FirstNonZero(route.InsidePosition, position);
            }

            return route;
        }

        /// <summary>
        /// The round's EntranceTeleports, never null. #500 perf: BuildCommandContext reads them on
        /// every command, and #782 follow on a side change. Entrances spawn with the
        /// level and do not move, so the array is cached per round, as in
        /// FieldTabletScreenRuntime.ResolveRoundEntrances: keyed on StartOfRound, refetched when an
        /// entry is destroyed, an empty result never kept, and dropped in ResetDroneState.
        /// </summary>
        private static EntranceTeleport[] GetRoundEntrances()
        {
            StartOfRound round = StartOfRound.Instance;
            EntranceTeleport[] entrances = _cachedMainEntrances;
            bool cacheIntact = entrances != null && entrances.Length > 0 && _cachedMainEntranceRound == round;
            for (int i = 0; cacheIntact && i < entrances.Length; i++)
            {
                if (entrances[i] == null)
                    cacheIntact = false;
            }

            if (!cacheIntact)
            {
                entrances = UnityEngine.Object.FindObjectsByType<EntranceTeleport>(FindObjectsSortMode.None);
                _cachedMainEntrances = entrances.Length > 0 ? entrances : null;
                _cachedMainEntranceRound = round;
            }

            return entrances;
        }

        private static Vector3 ResolveEntrancePosition(EntranceTeleport entrance)
        {
            return entrance.entrancePoint != null ? entrance.entrancePoint.position : entrance.transform.position;
        }

        private static Vector3 FirstNonZero(Vector3 preferred, Vector3 fallback)
        {
            return preferred != Vector3.zero ? preferred : fallback;
        }

        private static Vector3 FindDroneStartPosition(PlayerControllerB player)
        {
            if (player == null)
                return Vector3.zero;

            if (IsPlayerInShip(player))
                return FindShipDroneDockPosition(player);

            Vector3 desired = player.transform.position
                + player.transform.right * 1.15f
                + player.transform.forward * 0.35f
                + Vector3.up * 0.15f;
            return ProjectToNavMesh(desired, 3.5f);
        }

        /// <summary>
        /// The ground point follow chases. #782: never zero for a target with a transform: the ring
        /// point on the NavMesh, else the target itself on the NavMesh, else the floor under the
        /// ring point, else the target's feet. A target in the ship keeps its dock. #782 A2: the
        /// drone's own spot and a ring point count only on the target's side
        /// (IsFollowPointOnTargetSide: its level, in sight of its chest); a ring point that is not
        /// tries the opposite and both perpendicular directions, then the target's own NavMesh point,
        /// then the first ring point as before.
        /// </summary>
        private static Vector3 FindDroneFollowPosition(PlayerControllerB player)
        {
            if (player == null || player.transform == null)
                return Vector3.zero;

            if (IsPlayerInShip(player))
                return FindShipDroneDockPosition(player);

            Vector3 playerPosition = player.transform.position;
            // #782: a drone on the other side of the factory says nothing about where to wait.
            Vector3 currentGround = player.isInsideFactory == _droneIsInside ? CurrentDroneGroundPositionOr(Vector3.zero) : Vector3.zero;
            if (currentGround != Vector3.zero)
            {
                Vector3 currentOffset = currentGround - playerPosition;
                currentOffset.y = 0f;
                // #782 A2: only on the target's side: a drone on the fire-exit scaffold over the
                // target, or behind the hull from it, chases a ring point instead of settling there.
                if (currentOffset.magnitude <= FOLLOW_RECHASE_DISTANCE && IsFollowPointOnTargetSide(playerPosition, currentGround))
                    return currentGround;
            }

            Vector3 ringDirection = currentGround != Vector3.zero
                ? currentGround - playerPosition
                : Vector3.right;
            ringDirection.y = 0f;
            if (ringDirection.sqrMagnitude <= 0.001f)
                ringDirection = Vector3.right;
            ringDirection.Normalize();

            Vector3 desired = playerPosition + ringDirection * FOLLOW_RING_RADIUS;
            Vector3 ringPoint = ProjectToNavMesh(desired, 3.5f);
            if (IsFollowPointOnTargetSide(playerPosition, ringPoint))
                return ringPoint;

            // #782 A2: the opposite side, then both sides across.
            for (int i = 0; i < 3; i++)
            {
                Vector3 direction = i == 0
                    ? -ringDirection
                    : i == 1 ? new Vector3(-ringDirection.z, 0f, ringDirection.x) : new Vector3(ringDirection.z, 0f, -ringDirection.x);
                Vector3 sidePoint = ProjectToNavMesh(playerPosition + direction * FOLLOW_RING_RADIUS, 3.5f);
                if (IsFollowPointOnTargetSide(playerPosition, sidePoint))
                    return sidePoint;
            }

            Vector3 projected = ProjectToNavMesh(playerPosition, 2f);
            if (projected != Vector3.zero)
                return projected;

            if (ringPoint != Vector3.zero)
                return ringPoint;

            if (Physics.Raycast(desired + Vector3.up * 1.5f, Vector3.down, out RaycastHit floorHit, 4f, GetDroneCollisionMask(), QueryTriggerInteraction.Ignore))
                return floorHit.point;

            return playerPosition;
        }

        private static bool IsPlayerInShip(PlayerControllerB player)
        {
            if (player == null || player.transform == null)
                return false;

            if (player.isInHangarShipRoom)
                return true;

            StartOfRound round = StartOfRound.Instance;
            return round != null
                && round.shipInnerRoomBounds != null
                && round.shipInnerRoomBounds.bounds.Contains(player.transform.position);
        }

        /// <summary>
        /// The drone's dock beside a player in the ship. #782 A2: ResolveShipDroneDock picks a spot
        /// that is clear, on the floor and in the player's sight; it is kept SHIP_DOCK_CACHE_SECONDS
        /// while the player stays within SHIP_DOCK_CACHE_MOVE_DISTANCE and
        /// SHIP_DOCK_CACHE_TURN_DEGREES, so the per-frame follow does not repeat its physics queries.
        /// </summary>
        private static Vector3 FindShipDroneDockPosition(PlayerControllerB player)
        {
            if (player == null || player.transform == null)
                return Vector3.zero;

            Transform playerTransform = player.transform;
            Vector3 ownerPosition = playerTransform.position;
            float ownerYaw = playerTransform.eulerAngles.y;
            float now = Time.time;
            float age = now - _shipDockCachedAt;
            // #782 A2: never more often than SHIP_DOCK_MIN_RESOLVE_SECONDS, owner pose aside.
            if (age <= SHIP_DOCK_MIN_RESOLVE_SECONDS)
                return _shipDockCached;

            Vector3 moved = ownerPosition - _shipDockCacheOwner;
            if (age <= SHIP_DOCK_CACHE_SECONDS
                && moved.sqrMagnitude <= SHIP_DOCK_CACHE_MOVE_DISTANCE * SHIP_DOCK_CACHE_MOVE_DISTANCE
                && Mathf.Abs(Mathf.DeltaAngle(ownerYaw, _shipDockCacheYaw)) <= SHIP_DOCK_CACHE_TURN_DEGREES)
                return _shipDockCached;

            _shipDockCached = ResolveShipDroneDock(ownerPosition, playerTransform.right, playerTransform.forward);
            _shipDockCacheOwner = ownerPosition;
            _shipDockCacheYaw = ownerYaw;
            _shipDockCachedAt = now;
            return _shipDockCached;
        }

        private static Vector3 ProjectToNavMesh(Vector3 point, float radius)
        {
            if (NavMesh.SamplePosition(point, out NavMeshHit hit, radius, NavMesh.AllAreas))
                return hit.position;

            return Vector3.zero;
        }

        private static int GetDroneCollisionMask()
        {
            return StartOfRound.Instance != null ? StartOfRound.Instance.collidersAndRoomMask : ~0;
        }

        private static Vector3 ResampleGroundPoint(Vector3 candidate, Vector3 fallback)
        {
            if (candidate == Vector3.zero)
                return fallback;

            if (NavMesh.SamplePosition(candidate, out NavMeshHit hit, 2f, NavMesh.AllAreas))
                return hit.position;

            if (Physics.Raycast(candidate + Vector3.up * 2f, Vector3.down, out RaycastHit rayHit, 6f, GetDroneCollisionMask(), QueryTriggerInteraction.Ignore))
                return rayHit.point;

            return fallback != Vector3.zero ? fallback : candidate;
        }

#pragma warning disable Harmony003
        /// <summary>
        /// #782: the ground under a movement step or a route endpoint (follow steps, MoveAlongRoute,
        /// MoveDroneSegment); placements and every other caller keep ResampleGroundPoint. It never
        /// moves the point sideways (a sideways snap pulled a drone that slid along a wall back into
        /// it, and the ship dock out of the ship): a NavMesh hit within GROUND_RESAMPLE_XZ_TOLERANCE
        /// lends its height, else the floor straight below, unless that floor lies more than
        /// GROUND_RESAMPLE_GAP_HEIGHT under a farther NavMesh hit (a corner cut over a pit or
        /// stairwell flies level), else a farther NavMesh hit lends its height; #782 A2: else the
        /// step itself, its XZ and height as given, so a step past a cliff edge or over a stairwell
        /// flies on toward its waypoint instead of falling back to the old ground (which cancelled the
        /// whole step with no log). A miss logs when logMiss is set and the fallback is another point.
        /// </summary>
        private static Vector3 ResampleMoveGroundPoint(Vector3 candidate, Vector3 fallback, bool logMiss = true)
        {
            if (candidate == Vector3.zero)
                return fallback;

            bool navHit = NavMesh.SamplePosition(candidate, out NavMeshHit hit, 2f, NavMesh.AllAreas);
            Vector3 navPosition = hit.position;
            if (navHit)
            {
                float dx = navPosition.x - candidate.x;
                float dz = navPosition.z - candidate.z;
                if (dx * dx + dz * dz <= GROUND_RESAMPLE_XZ_TOLERANCE * GROUND_RESAMPLE_XZ_TOLERANCE)
                    return new Vector3(candidate.x, navPosition.y, candidate.z);
            }

            if (Physics.Raycast(candidate + Vector3.up * 2f, Vector3.down, out RaycastHit rayHit, 6f, GetDroneCollisionMask(), QueryTriggerInteraction.Ignore)
                && (!navHit || rayHit.point.y >= navPosition.y - GROUND_RESAMPLE_GAP_HEIGHT))
                return rayHit.point;

            if (navHit)
                return new Vector3(candidate.x, navPosition.y, candidate.z);

            if (logMiss && fallback != Vector3.zero && fallback != candidate)
                LogGroundResampleMiss(candidate, fallback);
            return candidate;
        }

        /// <summary>
        /// #782 A2: a follow point is on the target's side when it lies within
        /// FOLLOW_TARGET_LEVEL_HEIGHT of the target's feet and a line from the target's chest
        /// (FOLLOW_TARGET_SIGHT_HEIGHT over its feet) to the point's flight position is clear: not on
        /// the scaffold over the target, nor behind the hull or a wall from it.
        /// </summary>
        private static bool IsFollowPointOnTargetSide(Vector3 targetFeet, Vector3 point)
        {
            if (point == Vector3.zero || Mathf.Abs(point.y - targetFeet.y) > FOLLOW_TARGET_LEVEL_HEIGHT)
                return false;

            return !Physics.Linecast(
                targetFeet + Vector3.up * FOLLOW_TARGET_SIGHT_HEIGHT,
                ToFlightPosition(point),
                GetDroneCollisionMask(),
                QueryTriggerInteraction.Ignore);
        }

        /// <summary>
        /// #782 A2: the ship dock beside an owner in the ship: the first ShipDockOffsets spot (in the
        /// owner's frame), clamped into the ship room, set on the floor a short ray finds under it
        /// near the owner's height (else the ship's floor height rule), never below the room or more
        /// than SHIP_DOCK_FLOOR_BELOW under the owner, whose FOLLOW_PLANNING_RADIUS flight sphere is
        /// clear and in sight of the owner's chest (not inside or behind the storage closet, a bunk or
        /// a wall); else the old fixed spot.
        /// </summary>
        private static Vector3 ResolveShipDroneDock(Vector3 ownerPosition, Vector3 right, Vector3 forward)
        {
            StartOfRound round = StartOfRound.Instance;
            int mask = GetDroneCollisionMask();
            Vector3 ownerChest = ownerPosition + Vector3.up * FOLLOW_TARGET_SIGHT_HEIGHT;
            float minY = ownerPosition.y - SHIP_DOCK_FLOOR_BELOW;
            if (round != null && round.shipInnerRoomBounds != null)
                minY = Mathf.Max(minY, round.shipInnerRoomBounds.bounds.min.y + 0.05f);

            for (int i = 0; i < ShipDockOffsets.Length; i++)
            {
                Vector2 offset = ShipDockOffsets[i];
                Vector3 candidate = ApplyShipDockRule(ownerPosition + right * offset.x + forward * offset.y, round);
                Vector3 probeStart = new Vector3(candidate.x, ownerPosition.y + SHIP_DOCK_FLOOR_PROBE_HEIGHT, candidate.z);
                if (Physics.Raycast(probeStart, Vector3.down, out RaycastHit floorHit, SHIP_DOCK_FLOOR_PROBE_LENGTH, mask, QueryTriggerInteraction.Ignore)
                    && floorHit.point.y >= ownerPosition.y - SHIP_DOCK_FLOOR_BELOW
                    && floorHit.point.y <= ownerPosition.y + SHIP_DOCK_FLOOR_ABOVE)
                    candidate.y = floorHit.point.y;
                candidate.y = Mathf.Max(candidate.y, minY);

                Vector3 flight = ToFlightPosition(candidate);
                if (Physics.CheckSphere(flight, FOLLOW_PLANNING_RADIUS, mask, QueryTriggerInteraction.Ignore))
                    continue;
                if (Physics.Linecast(ownerChest, flight, mask, QueryTriggerInteraction.Ignore))
                    continue;

                return candidate;
            }

            Vector2 fixedOffset = ShipDockOffsets[0];
            return ApplyShipDockRule(ownerPosition + right * fixedOffset.x + forward * fixedOffset.y, round);
        }

        /// <summary>
        /// The ship dock's height and room clamp: the ship's floor height (the first inside ship
        /// position, else the elevator, else the ship's middle node), clamped SHIP_DRONE_EDGE_MARGIN
        /// inside the ship room's walls with its flight under the room's top.
        /// </summary>
        private static Vector3 ApplyShipDockRule(Vector3 desired, StartOfRound round)
        {
            if (round == null)
                return desired;

            if (round.insideShipPositions != null && round.insideShipPositions.Length > 0 && round.insideShipPositions[0] != null)
                desired.y = round.insideShipPositions[0].position.y + 0.05f;
            else if (round.elevatorTransform != null)
                desired.y = round.elevatorTransform.position.y + 0.05f;
            else if (round.middleOfShipNode != null)
                desired.y = round.middleOfShipNode.position.y + 0.05f;

            if (round.shipInnerRoomBounds != null)
            {
                Bounds bounds = round.shipInnerRoomBounds.bounds;
                desired.x = ClampInsideBounds(desired.x, bounds.min.x, bounds.max.x, SHIP_DRONE_EDGE_MARGIN);
                desired.z = ClampInsideBounds(desired.z, bounds.min.z, bounds.max.z, SHIP_DRONE_EDGE_MARGIN);

                float maxGroundY = bounds.max.y - VISUAL_FLIGHT_HEIGHT - 0.25f;
                if (maxGroundY > bounds.min.y)
                    desired.y = Mathf.Min(desired.y, maxGroundY);
                desired.y = Mathf.Max(desired.y, bounds.min.y + 0.05f);
            }

            return desired;
        }

        /// <summary>
        /// #782 A2: a follow rescue lands on the point it asked for when the re-snap would leave the
        /// ship room it asked for (the NavMesh under the hull) or drop more than
        /// FOLLOW_WAYPOINT_REACH_HEIGHT below it.
        /// </summary>
        private static Vector3 KeepFollowRescueLevel(Vector3 requested, Vector3 resolved)
        {
            if (resolved == Vector3.zero)
                return resolved;

            bool leftShipRoom = IsGroundInShipRoom(requested) && !IsGroundInShipRoom(resolved);
            return leftShipRoom || resolved.y < requested.y - FOLLOW_WAYPOINT_REACH_HEIGHT ? requested : resolved;
        }

        private static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>
        /// The near door counts as reached within FOLLOW_ENTRANCE_REACH_DISTANCE and, by ground or
        /// #782 by flight height, FOLLOW_ENTRANCE_REACH_HEIGHT: a door on a platform over the ground
        /// the drone hovers above (its ground cannot snap up to a level not joined to its own) is
        /// reached once the drone has climbed to it, rather than stalling under it.
        /// </summary>
        private static bool IsAtFollowEntrance(Vector3 droneGround, Vector3 nearGround)
        {
            if (HorizontalDistance(droneGround, nearGround) > FOLLOW_ENTRANCE_REACH_DISTANCE)
                return false;
            if (Mathf.Abs(droneGround.y - nearGround.y) < FOLLOW_ENTRANCE_REACH_HEIGHT)
                return true;

            return _droneVisual != null
                && Mathf.Abs(_droneVisual.transform.position.y - ToFlightPosition(nearGround).y) < FOLLOW_ENTRANCE_REACH_HEIGHT;
        }

        private static bool IsGroundInShipRoom(Vector3 ground)
        {
            StartOfRound round = StartOfRound.Instance;
            if (round == null || round.shipInnerRoomBounds == null)
                return false;

            Bounds bounds = round.shipInnerRoomBounds.bounds;
            return bounds.Contains(ground) || bounds.Contains(ToFlightPosition(ground));
        }

        /// <summary>#782: the target follows the last path point when it is more than half a metre off it and a hover-height cast reaches it.</summary>
        private static void AppendFollowTargetIfReachable(List<Vector3> path, Vector3 target)
        {
            if (path.Count > 0)
            {
                Vector3 last = path[path.Count - 1];
                if (HorizontalDistance(last, target) <= 0.5f || !CanReachWaypointAtHoverHeight(last, target))
                    return;
            }

            AddRoutePoint(path, target);
        }

        /// <summary>
        /// #782: drops reached corners. path[1] counts as reached within
        /// FOLLOW_WAYPOINT_REACH_DISTANCE, or once the drone is past it and within
        /// FOLLOW_WAYPOINT_SEGMENT_REACH of the segment after it; both on the same floor
        /// (FOLLOW_WAYPOINT_REACH_HEIGHT), so a stair corner overhead never counts. #782 A2: the
        /// distance reach also needs a clear line at hover height, so a corner past a door jamb is
        /// never reached through the jamb.
        /// </summary>
        private static void TrimFollowPath(Vector3 currentGround)
        {
            float reachSqr = FOLLOW_WAYPOINT_REACH_DISTANCE * FOLLOW_WAYPOINT_REACH_DISTANCE;
            float segmentReachSqr = FOLLOW_WAYPOINT_SEGMENT_REACH * FOLLOW_WAYPOINT_SEGMENT_REACH;
            while (CachedFollowPath.Count > 2)
            {
                Vector3 corner = CachedFollowPath[1];
                Vector3 next = CachedFollowPath[2];
                float cx = currentGround.x - corner.x;
                float cz = currentGround.z - corner.z;
                bool reached = cx * cx + cz * cz <= reachSqr
                    && Mathf.Abs(currentGround.y - corner.y) <= FOLLOW_WAYPOINT_REACH_HEIGHT
                    && HasHoverLineOfSight(currentGround, corner);
                if (!reached)
                {
                    float sx = next.x - corner.x;
                    float sz = next.z - corner.z;
                    float lengthSqr = sx * sx + sz * sz;
                    float t = lengthSqr > 0.0001f ? (cx * sx + cz * sz) / lengthSqr : 0f;
                    if (t > 0f)
                    {
                        t = Mathf.Min(t, 1f);
                        float ex = cx - sx * t;
                        float ez = cz - sz * t;
                        float segmentY = corner.y + (next.y - corner.y) * t;
                        reached = ex * ex + ez * ez <= segmentReachSqr
                            && Mathf.Abs(currentGround.y - segmentY) <= FOLLOW_WAYPOINT_REACH_HEIGHT;
                    }
                }

                if (!reached)
                    break;

                CachedFollowPath.RemoveAt(0);
            }
        }

        /// <summary>#782 A2: a clear line between two ground points lifted to the current hover band.</summary>
        private static bool HasHoverLineOfSight(Vector3 fromGround, Vector3 toGround)
        {
            return !Physics.Linecast(ToHoverFlightPosition(fromGround), ToHoverFlightPosition(toGround), GetDroneCollisionMask(), QueryTriggerInteraction.Ignore);
        }

        /// <summary>
        /// #782: NavMesh corners hug walls and door jambs, but the drone flies a
        /// FOLLOW_COLLISION_RADIUS sphere at its hover height. Each interior corner whose
        /// FOLLOW_PLANNING_RADIUS sphere (the mover's radius plus its stop-short) touches geometry,
        /// or #782 A2 whose approach or exit segment the planning sweep cannot fly (it passes the jamb
        /// closer than the corner itself does), moves away from the inside of its turn, in
        /// FOLLOW_CORNER_OFFSET_STEP steps up to FOLLOW_CORNER_MAX_OFFSET, to the first clear spot a
        /// straight line from the corner reaches and from which both segments sweep clear; a
        /// touching corner with no such spot takes the first clear spot. The first and last points
        /// never move.
        /// </summary>
        private static void OffsetPathCornersForClearance(List<Vector3> path)
        {
            if (path == null || path.Count < 3)
                return;

            int mask = GetDroneCollisionMask();
            float radius = FOLLOW_PLANNING_RADIUS;
            for (int i = 1; i < path.Count - 1; i++)
            {
                Vector3 corner = path[i];
                Vector3 previous = path[i - 1];
                Vector3 next = path[i + 1];
                Vector3 cornerFlight = ToHoverFlightPosition(corner);
                bool touching = Physics.CheckSphere(cornerFlight, radius, mask, QueryTriggerInteraction.Ignore);
                if (!touching && CanReachWaypointAtHoverHeight(previous, corner) && CanReachWaypointAtHoverHeight(corner, next))
                    continue;

                Vector3 directionIn = new Vector3(corner.x - previous.x, 0f, corner.z - previous.z);
                Vector3 directionOut = new Vector3(next.x - corner.x, 0f, next.z - corner.z);
                if (directionIn.sqrMagnitude <= 0.0001f || directionOut.sqrMagnitude <= 0.0001f)
                    continue;

                // In minus out points away from the inside of the turn; a straight line has no turn.
                Vector3 push = directionIn.normalized - directionOut.normalized;
                if (push.sqrMagnitude <= 0.0025f)
                    continue;

                push.Normalize();
                Vector3 firstClear = Vector3.zero;
                bool moved = false;
                for (float offset = FOLLOW_CORNER_OFFSET_STEP; offset <= FOLLOW_CORNER_MAX_OFFSET + 0.001f; offset += FOLLOW_CORNER_OFFSET_STEP)
                {
                    Vector3 candidateFlight = cornerFlight + push * offset;
                    if (Physics.CheckSphere(candidateFlight, radius, mask, QueryTriggerInteraction.Ignore))
                        continue;
                    if (Physics.Linecast(cornerFlight, candidateFlight, mask, QueryTriggerInteraction.Ignore))
                        continue;

                    Vector3 candidate = corner + push * offset;
                    if (CanReachWaypointAtHoverHeight(previous, candidate) && CanReachWaypointAtHoverHeight(candidate, next))
                    {
                        path[i] = candidate;
                        moved = true;
                        break;
                    }

                    if (firstClear == Vector3.zero)
                        firstClear = candidate;
                }

                if (!moved && touching && firstClear != Vector3.zero)
                    path[i] = firstClear;
            }
        }

        /// <summary>
        /// #782: a path segment the FOLLOW_PLANNING_RADIUS sphere cannot sweep at hover height
        /// (furniture, a wall-mounted machine, a hull the NavMesh was baked without) gets a detour
        /// point beside the obstacle: where the sweep met it, FOLLOW_DETOUR_OFFSET_STEP steps to
        /// either side up to FOLLOW_DETOUR_MAX_OFFSET, the first whose sphere is clear and that both
        /// halves of the segment sweep clear. Blocked segments are tried front to back, at most
        /// maxBlockedSegments of them; the first and last points never move. #782 A2: the point
        /// after a blocked segment picks the side tried first (TryFindDetourPoint).
        /// </summary>
        private static void InsertPathDetours(List<Vector3> path, int maxBlockedSegments)
        {
            if (path == null || path.Count < 2 || maxBlockedSegments <= 0)
                return;

            int blockedSegments = 0;
            for (int i = 0; i < path.Count - 1 && blockedSegments < maxBlockedSegments; i++)
            {
                Vector3 from = path[i];
                Vector3 to = path[i + 1];
                float radius = ResolvePlanningCastRadius(ToHoverFlightPosition(from));
                if (!TryFindPlanningObstacle(from, to, radius, out float hitFraction))
                    continue;

                blockedSegments++;
                Vector3 after = i + 2 < path.Count ? path[i + 2] : Vector3.zero;
                if (TryFindDetourPoint(from, to, after, hitFraction, radius, out Vector3 detour))
                {
                    path.Insert(i + 1, detour);
                    // The detour's second half was swept clear by the search.
                    i++;
                }
            }
        }

        /// <summary>#782: where along the segment (0..1) a radius sphere at hover height first meets geometry; false when it sweeps clear.</summary>
        private static bool TryFindPlanningObstacle(Vector3 fromGround, Vector3 toGround, float radius, out float hitFraction)
        {
            hitFraction = 0f;
            Vector3 fromFlight = ToHoverFlightPosition(fromGround);
            Vector3 delta = ToHoverFlightPosition(toGround) - fromFlight;
            float distance = delta.magnitude;
            if (distance <= 0.001f)
                return false;

            if (!Physics.SphereCast(fromFlight, radius, delta / distance, out RaycastHit hit, distance, GetDroneCollisionMask(), QueryTriggerInteraction.Ignore))
                return false;

            hitFraction = hit.distance / distance;
            return true;
        }

        /// <summary>
        /// #782: the detour beside a blocked segment's contact (InsertPathDetours). #782 A2: at each
        /// offset the side on the outside of the path's turn at the segment's end (away from the point
        /// after it) is tried first, so a detour at a doorway swings wide of the jamb on the inside
        /// of the turn; with no point after it, the left side first.
        /// </summary>
        private static bool TryFindDetourPoint(Vector3 fromGround, Vector3 toGround, Vector3 afterGround, float hitFraction, float radius, out Vector3 detour)
        {
            detour = Vector3.zero;
            Vector3 segment = toGround - fromGround;
            Vector3 side = new Vector3(-segment.z, 0f, segment.x);
            float length = side.magnitude;
            if (length <= 0.01f)
                return false;

            side /= length;
            // side points left of travel; a path that turns left after the segment detours right first.
            int firstSign = 1;
            if (afterGround != Vector3.zero
                && (afterGround.x - toGround.x) * side.x + (afterGround.z - toGround.z) * side.z > 0f)
                firstSign = -1;

            Vector3 contactGround = fromGround + segment * hitFraction;
            int mask = GetDroneCollisionMask();
            for (float offset = FOLLOW_DETOUR_OFFSET_STEP; offset <= FOLLOW_DETOUR_MAX_OFFSET + 0.001f; offset += FOLLOW_DETOUR_OFFSET_STEP)
            {
                for (int k = 0; k < 2; k++)
                {
                    int sign = k == 0 ? firstSign : -firstSign;
                    Vector3 offsetGround = contactGround + side * (offset * sign);
                    Vector3 candidate = ResampleMoveGroundPoint(offsetGround, offsetGround);
                    if (Physics.CheckSphere(ToHoverFlightPosition(candidate), radius, mask, QueryTriggerInteraction.Ignore))
                        continue;
                    if (!CanReachWaypointAtHoverHeight(fromGround, candidate, radius) || !CanReachWaypointAtHoverHeight(candidate, toGround, radius))
                        continue;

                    detour = candidate;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// #782: the ground a movement step hovers over: the higher of the ground under the step and
        /// the ground FOLLOW_GROUND_LOOKAHEAD_DISTANCE ahead toward its waypoint (the waypoint itself
        /// when nearer), so the drone climbs before a stair riser, ramp, ledge or the ship's floor
        /// edge instead of meeting it at hover height. Its XZ stays the step's, and the drone's own
        /// ground never takes it. #782 A2: lifted at most FOLLOW_HOVER_STEP_UP_MAX; another level is
        /// a level transfer's (an uncapped lift raised the drone through the ship's ceiling).
        /// </summary>
        private static Vector3 ResolveHoverGround(Vector3 stepGround, Vector3 waypoint)
        {
            if (stepGround == Vector3.zero || waypoint == Vector3.zero)
                return stepGround;

            Vector3 toWaypoint = waypoint - stepGround;
            float flatDistance = Mathf.Sqrt(toWaypoint.x * toWaypoint.x + toWaypoint.z * toWaypoint.z);
            float aheadY;
            if (flatDistance <= FOLLOW_GROUND_LOOKAHEAD_DISTANCE)
            {
                aheadY = waypoint.y;
            }
            else
            {
                Vector3 ahead = stepGround + toWaypoint * (FOLLOW_GROUND_LOOKAHEAD_DISTANCE / flatDistance);
                aheadY = ResampleMoveGroundPoint(ahead, stepGround, logMiss: false).y;
            }

            float lift = Mathf.Min(aheadY - stepGround.y, FOLLOW_HOVER_STEP_UP_MAX);
            return lift > 0f ? new Vector3(stepGround.x, stepGround.y + lift, stepGround.z) : stepGround;
        }

        /// <summary>
        /// #782: after a clutter adjustment the smoothing velocity takes the step's real horizontal
        /// travel, so a drone a wall holds stops building speed into it and one deflected along a
        /// wall keeps that direction. Its vertical part stays.
        /// </summary>
        private static void MatchHorizontalVelocityToTravel(ref Vector3 velocity, Vector3 fromGround, Vector3 toGround)
        {
            float deltaTime = Time.deltaTime;
            if (deltaTime <= 0.0001f)
                return;

            Vector3 travel = toGround - fromGround;
            velocity.x = travel.x / deltaTime;
            velocity.z = travel.z / deltaTime;
        }

        /// <summary>
        /// The flight point over a step's hover ground. #782: the drone rises toward it at
        /// FOLLOW_CLIMB_SPEED, which keeps up with a stair climb at follow speed, and settles down at
        /// GROUND_VERTICAL_SMOOTH_SPEED; #782 A2: more than FOLLOW_DESCENT_FAST_GAP over it (a stair or
        /// scaffold descent, a level transfer down) it descends at FOLLOW_DESCENT_SPEED.
        /// </summary>
        private static Vector3 ToSmoothedFlightPosition(Vector3 groundPosition, float currentFlightY)
        {
            float hoverHeight = ResolveDynamicHoverHeight(groundPosition, blockedAtCurrentHeight: false);
            float targetY = groundPosition.y + hoverHeight;
            float verticalSpeed = targetY > currentFlightY
                ? FOLLOW_CLIMB_SPEED
                : currentFlightY - targetY > FOLLOW_DESCENT_FAST_GAP ? FOLLOW_DESCENT_SPEED : GROUND_VERTICAL_SMOOTH_SPEED;
            return new Vector3(
                groundPosition.x,
                Mathf.MoveTowards(currentFlightY, targetY, verticalSpeed * Time.deltaTime),
                groundPosition.z);
        }

        /// <summary>
        /// #782 A2: a vertical move never passes through geometry: a FOLLOW_COLLISION_RADIUS sphere
        /// sweeps straight up or down from the previous flight point by the move, and a hit stops it
        /// FOLLOW_WALL_STOP_SHORT short (blocked). One cast, only for a move over a millimetre.
        /// </summary>
        private static float ClampVerticalFlightMove(Vector3 previousFlight, float targetY, out bool blocked)
        {
            return ClampVerticalFlightMove(previousFlight, targetY, out blocked, out _);
        }

        /// <summary>#782 A2: ClampVerticalFlightMove that also returns the hit that stopped the move (default when it swept clear).</summary>
        private static float ClampVerticalFlightMove(Vector3 previousFlight, float targetY, out bool blocked, out RaycastHit hit)
        {
            blocked = false;
            hit = default;
            float rise = targetY - previousFlight.y;
            float distance = Mathf.Abs(rise);
            if (distance <= 0.001f)
                return targetY;

            Vector3 direction = rise > 0f ? Vector3.up : Vector3.down;
            if (!Physics.SphereCast(previousFlight, FOLLOW_COLLISION_RADIUS, direction, out hit, distance, GetDroneCollisionMask(), QueryTriggerInteraction.Ignore))
                return targetY;

            blocked = true;
            float travel = Mathf.Max(0f, hit.distance - FOLLOW_WALL_STOP_SHORT);
            return previousFlight.y + (rise > 0f ? travel : -travel);
        }

        /// <summary>
        /// A clutter step that changed the swept height sweptY (TryResolveClutterMove's raised hover,
        /// its horizontal advance swept at that raised height, and the rise swept by ClampClutterVerticalMove in
        /// the column at from's XZ) never moves the root more than DroneMovementRules.VisibleStepMaxMeters in a
        /// frame. When the height change alone is past that, or it takes a step whose horizontal advance is
        /// within that past it, the frame keeps from's XZ and moves the height toward next's by at most
        /// VisibleStepMaxMeters, inside the column already swept clear there; the advance runs on a later frame,
        /// once the drone is at the height it was swept at. Otherwise next stands (an advance alone past the step
        /// is the step's own, not the climb's). No cast, no allocation.
        /// </summary>
        private static Vector3 CapClutterHeightStep(Vector3 next, float sweptY, Vector3 from)
        {
            if (Mathf.Abs(next.y - sweptY) <= 0.001f)
                return next;

            float maxStep = DroneMovementRules.VisibleStepMaxMeters;
            float maxStepSq = maxStep * maxStep;
            float rise = next.y - from.y;
            float advanceX = next.x - from.x;
            float advanceZ = next.z - from.z;
            float advanceSq = advanceX * advanceX + advanceZ * advanceZ;
            bool riseTooFar = Mathf.Abs(rise) > maxStep;
            bool stepTooFar = advanceSq <= maxStepSq && advanceSq + rise * rise > maxStepSq;
            if (!riseTooFar && !stepTooFar)
                return next;

            return new Vector3(from.x, from.y + Mathf.Clamp(rise, -maxStep, maxStep), from.z);
        }

        /// <summary>
        /// #782 A2: a clutter adjustment that changed the swept height (its climb lifts to the hover
        /// ground plus a raised hover in one step) sweeps that move too. A rise the sweep finds
        /// blocked (a door header, a lintel) stops at the reachable height y but keeps the horizontal
        /// move there instead of freezing XZ, so a drone under a header still passes through the
        /// opening: a FOLLOW_COLLISION_RADIUS sweep from the previous XZ at y toward the adjusted XZ
        /// that is clear returns that point; a blocked one takes the larger of the slide along the
        /// hit (one deflection off a second plane when the slide gets nowhere) and the move up to the
        /// hit stopped short by FOLLOW_WALL_STOP_SHORT; only when all of them gain nothing does it
        /// return the previous XZ at y. At most three extra casts (sweep, slide, one deflection), and
        /// none unless the rise is blocked.
        /// </summary>
        private static Vector3 ClampClutterVerticalMove(Vector3 previousFlight, float sweptY, Vector3 adjustedFlight)
        {
            if (Mathf.Abs(adjustedFlight.y - sweptY) <= 0.001f)
                return adjustedFlight;

            float y = ClampVerticalFlightMove(previousFlight, adjustedFlight.y, out bool blocked, out RaycastHit riseHit);
            if (!blocked)
                return adjustedFlight;

            Vector3 from = new Vector3(previousFlight.x, y, previousFlight.z);
            Vector3 horizontalDelta = new Vector3(adjustedFlight.x - previousFlight.x, 0f, adjustedFlight.z - previousFlight.z);
            Vector3 kept = from;
            if (horizontalDelta.sqrMagnitude > 0.0001f)
            {
                if (TryMoveWithSphereCast(from, horizontalDelta, out Vector3 sweepCandidate, out float sweepTravel, out RaycastHit sweepHit))
                {
                    kept = sweepCandidate;
                }
                else
                {
                    float bestTravel = sweepTravel;
                    kept = sweepCandidate;
                    TrySlideMove(from, horizontalDelta, sweepHit.normal, out Vector3 slideCandidate, out float slideTravel, out RaycastHit slideHit);
                    if (slideHit.collider != null
                        && slideTravel <= 0.01f
                        && TryDeflectMove(from, horizontalDelta, sweepHit, slideHit, out Vector3 deflectCandidate, out float deflectTravel, allowCrease: false)
                        && deflectTravel > slideTravel)
                    {
                        slideCandidate = deflectCandidate;
                        slideTravel = deflectTravel;
                    }

                    if (slideTravel > 0.01f && slideTravel > bestTravel)
                    {
                        bestTravel = slideTravel;
                        kept = slideCandidate;
                    }

                    if (bestTravel <= 0.01f)
                        kept = from;
                }
            }

            LogClutterClimbBlocked(riseHit, HorizontalDistance(previousFlight, kept), y);
            return kept;
        }

        /// <summary>
        /// #782 A2: a flight more than FOLLOW_GROUND_DESYNC_HEIGHT over its step's ground (a ground
        /// left on the NavMesh under the ship's deck while the drone flies on the deck) re-reads the
        /// floor straight under the flight, HOVER_MAX_CLEARANCE_HEIGHT plus 0.6 m down; a floor more
        /// than GROUND_RESAMPLE_GAP_HEIGHT over the ground becomes the ground's height, its XZ kept.
        /// </summary>
        private static Vector3 ResyncGroundUnderFlight(Vector3 flight, Vector3 ground)
        {
            if (ground == Vector3.zero || flight.y - ground.y <= FOLLOW_GROUND_DESYNC_HEIGHT)
                return ground;
            if (!Physics.Raycast(flight, Vector3.down, out RaycastHit floorHit, HOVER_MAX_CLEARANCE_HEIGHT + 0.6f, GetDroneCollisionMask(), QueryTriggerInteraction.Ignore)
                || floorHit.point.y <= ground.y + GROUND_RESAMPLE_GAP_HEIGHT)
                return ground;

            LogGroundResync(floorHit.point.y, ground.y);
            return new Vector3(ground.x, floorHit.point.y, ground.z);
        }

        /// <summary>
        /// #782 A2: a waypoint on another level (a NavMesh corner at the top or foot of a cliff strip,
        /// a stair flight or the ship's deck): more than FOLLOW_WAYPOINT_REACH_HEIGHT above or below
        /// the drone's ground, and more above or below it than it is away across.
        /// </summary>
        private static bool IsSteepFollowWaypoint(Vector3 ground, Vector3 waypoint)
        {
            if (ground == Vector3.zero || waypoint == Vector3.zero)
                return false;

            float rise = Mathf.Abs(waypoint.y - ground.y);
            return rise > FOLLOW_WAYPOINT_REACH_HEIGHT && rise > HorizontalDistance(ground, waypoint);
        }

        /// <summary>
        /// #782 A2: within FOLLOW_WAYPOINT_REACH_DISTANCE across of a steep waypoint (at any distance
        /// fromBackoff, at a back-off's spot) the drone transfers to its level when a
        /// FOLLOW_COLLISION_RADIUS sphere sweeps clear straight up or down from its flight point to the
        /// waypoint's height plus its hover: its ground takes the waypoint's height and the follow step
        /// climbs or descends there before it flies on (the corner then trims by ground height); after
        /// a climb the ground holds that level until the drone is within reach of the waypoint
        /// (IsFollowLevelHeld). A descent still over the drone's own floor (short of the edge) keeps
        /// approaching; a blocked climb backs off to a spot with a clear climb
        /// (TryStartLevelTransferBackoff); any other blocked sweep (a ceiling or a floor between the
        /// levels) drops the waypoint from the path, or repaths when it is the path's last point.
        /// </summary>
        private static bool TryStartFollowLevelTransfer(Vector3 previousFlight, Vector3 currentGround, Vector3 waypoint, bool fromBackoff)
        {
            float across = HorizontalDistance(currentGround, waypoint);
            if (!fromBackoff && across > FOLLOW_WAYPOINT_REACH_DISTANCE)
                return false;

            float hover = Mathf.Clamp(_dynamicHoverHeight, HOVER_MIN_CLEARANCE_HEIGHT, HOVER_MAX_CLEARANCE_HEIGHT);
            float rise = waypoint.y + hover - previousFlight.y;
            float distance = Mathf.Abs(rise);
            if (distance > 0.001f
                && Physics.SphereCast(previousFlight, FOLLOW_COLLISION_RADIUS, rise > 0f ? Vector3.up : Vector3.down, out RaycastHit hit, distance, GetDroneCollisionMask(), QueryTriggerInteraction.Ignore))
            {
                if (rise < 0f && across > FOLLOW_COLLISION_RADIUS && hit.point.y >= currentGround.y - GROUND_RESAMPLE_GAP_HEIGHT)
                    return false;

                LogLevelTransferBlocked(waypoint, currentGround, hit);
                if (rise > 0f && TryStartLevelTransferBackoff(previousFlight, currentGround, waypoint, hit))
                    return false;

                DropFollowPathPoint(waypoint);
                return false;
            }

            _followLevelTransferUntil = Time.time
                + distance / (rise > 0f ? FOLLOW_CLIMB_SPEED : FOLLOW_DESCENT_SPEED)
                + FOLLOW_LEVEL_TRANSFER_SLACK_SECONDS;
            _followSmoothVelocity = Vector3.zero;
            _followLevelHoldWaypoint = waypoint;
            _followLevelHoldUntil = rise > 0f ? _followLevelTransferUntil + FOLLOW_LEVEL_HOLD_SECONDS : 0f;
            LogLevelTransfer(waypoint.y - currentGround.y, waypoint);
            return true;
        }

        /// <summary>#782 A2: drops a waypoint from the follow path; its last point (or one not on it) repaths instead, throttled.</summary>
        private static void DropFollowPathPoint(Vector3 point)
        {
            int last = CachedFollowPath.Count - 1;
            for (int i = 1; i < last; i++)
            {
                if (CachedFollowPath[i] == point)
                {
                    CachedFollowPath.RemoveAt(i);
                    return;
                }
            }

            TryCollisionRepathThrottled();
        }

        private static bool CanMoveDirectToFollowTarget(Vector3 currentGround, Vector3 targetGround)
        {
            if (currentGround == Vector3.zero || targetGround == Vector3.zero)
                return false;
            if ((targetGround - currentGround).sqrMagnitude > FOLLOW_DIRECT_MAX_DISTANCE * FOLLOW_DIRECT_MAX_DISTANCE)
                return false;

            // #782: the same planning sweep as a follow waypoint, so a direct line it passes is one the mover flies.
            return CanReachWaypointAtHoverHeight(currentGround, targetGround);
        }

        private static bool CanReachWaypointAtHoverHeight(Vector3 currentGround, Vector3 candidateGround)
        {
            if (currentGround == Vector3.zero || candidateGround == Vector3.zero)
                return false;

            return CanReachWaypointAtHoverHeight(currentGround, candidateGround, ResolvePlanningCastRadius(ToHoverFlightPosition(currentGround)));
        }

        /// <summary>#782: a castRadius sphere (ResolvePlanningCastRadius) sweeps from one ground point to the other at the current hover height.</summary>
        private static bool CanReachWaypointAtHoverHeight(Vector3 currentGround, Vector3 candidateGround, float castRadius)
        {
            if (currentGround == Vector3.zero || candidateGround == Vector3.zero)
                return false;

            Vector3 fromFlight = ToHoverFlightPosition(currentGround);
            Vector3 delta = ToHoverFlightPosition(candidateGround) - fromFlight;
            float distance = delta.magnitude;
            if (distance <= 0.001f)
                return true;

            return !Physics.SphereCast(
                fromFlight,
                castRadius,
                delta / distance,
                out _,
                distance,
                GetDroneCollisionMask(),
                QueryTriggerInteraction.Ignore);
        }

        /// <summary>
        /// #782: the sphere a planning sweep from fromFlight uses: FOLLOW_PLANNING_RADIUS, or the
        /// mover's own FOLLOW_COLLISION_RADIUS when the start already lies within the planning radius
        /// of geometry (the mover stopped short at a slant), because a sweep ignores every collider
        /// its start sphere overlaps.
        /// </summary>
        private static float ResolvePlanningCastRadius(Vector3 fromFlight)
        {
            return Physics.CheckSphere(fromFlight, FOLLOW_PLANNING_RADIUS, GetDroneCollisionMask(), QueryTriggerInteraction.Ignore)
                ? FOLLOW_COLLISION_RADIUS
                : FOLLOW_PLANNING_RADIUS;
        }

        /// <summary>#782: a ground point lifted to the drone's current hover band, where every planning sweep runs.</summary>
        private static Vector3 ToHoverFlightPosition(Vector3 groundPosition)
        {
            return groundPosition + Vector3.up * Mathf.Clamp(_dynamicHoverHeight, HOVER_MIN_CLEARANCE_HEIGHT, HOVER_MAX_CLEARANCE_HEIGHT);
        }

        private static bool TryResolveClutterMove(Vector3 fromFlight, Vector3 toFlight, Vector3 nextGround, out Vector3 adjustedFlight, out bool blocked)
        {
            return TryResolveClutterMove(fromFlight, toFlight, nextGround, out adjustedFlight, out blocked, out _);
        }

        /// <summary>
        /// The clutter move of a step: a FOLLOW_COLLISION_RADIUS sweep, then slide, deflect, edge
        /// escape and climb. #782 A2: blockHit is the step's first hit (default when it swept clear),
        /// which the follow step and MoveDroneSegment read for a head-on sidestep when it is blocked.
        /// </summary>
        private static bool TryResolveClutterMove(Vector3 fromFlight, Vector3 toFlight, Vector3 nextGround, out Vector3 adjustedFlight, out bool blocked, out RaycastHit blockHit)
        {
            adjustedFlight = toFlight;
            blocked = false;
            blockHit = default;

            Vector3 horizontalDelta = new Vector3(toFlight.x - fromFlight.x, 0f, toFlight.z - fromFlight.z);
            float distance = horizontalDelta.magnitude;
            if (distance <= 0.001f)
            {
                float requestedHover = Mathf.Clamp(toFlight.y - nextGround.y, HOVER_MIN_CLEARANCE_HEIGHT, HOVER_MAX_CLEARANCE_HEIGHT);
                if (!IsHoverBandClear(nextGround, requestedHover))
                {
                    float raisedVerticalHover = ResolveDynamicHoverHeight(nextGround, blockedAtCurrentHeight: true);
                    adjustedFlight = new Vector3(toFlight.x, nextGround.y + raisedVerticalHover, toFlight.z);
                    return true;
                }

                return false;
            }

            Vector3 castStart = new Vector3(fromFlight.x, toFlight.y, fromFlight.z);
            if (TryMoveWithSphereCast(castStart, horizontalDelta, out Vector3 originalCandidate, out float originalTravel, out RaycastHit originalHit))
                return false;

            blockHit = originalHit;
            LogDroneBlocked(originalHit, originalTravel, toFlight.y - nextGround.y);
            TryCollisionRepathThrottled();

            TrySlideMove(castStart, horizontalDelta, originalHit.normal, out Vector3 slideCandidate, out float slideTravel, out RaycastHit slideHit);
            // #782: a slide a second plane stops (an inside corner, a door jamb) deflects once more
            // before the step counts as blocked.
            if (slideHit.collider != null
                && TryDeflectMove(castStart, horizontalDelta, originalHit, slideHit, out Vector3 deflectCandidate, out float deflectTravel)
                && deflectTravel > slideTravel)
            {
                slideCandidate = deflectCandidate;
                slideTravel = deflectTravel;
                LogDroneDeflected(originalHit, slideHit, deflectTravel);
            }

            if (slideTravel > originalTravel)
            {
                adjustedFlight = new Vector3(slideCandidate.x, toFlight.y, slideCandidate.z);
                blocked = slideTravel <= 0.01f;
            }
            else
            {
                adjustedFlight = new Vector3(originalCandidate.x, toFlight.y, originalCandidate.z);
                blocked = originalTravel <= 0.01f;
            }

            if (!blocked)
            {
                // #782: an edge met well above or below the centre is flown under or over; the hover
                // band moves there over the next frames while this step still slides.
                TryStartEdgeEscape(castStart, originalHit, nextGround);
                return true;
            }

            // #782: a duck under an edge owns the hover band; the climb below would undo it.
            float contact = originalHit.point.y - castStart.y;
            if (contact > 0f && TryStartEdgeEscape(castStart, originalHit, nextGround))
                return true;

            // Any other blocked step climbs, an edge below the centre included, so a climb past the
            // edge never reports blocked (the magnet pickup and a segment's final step stop on it).
            float raisedHover = ResolveDynamicHoverHeight(nextGround, blockedAtCurrentHeight: true);
            Vector3 climbTarget = new Vector3(toFlight.x, nextGround.y + raisedHover, toFlight.z);
            Vector3 climbDelta = new Vector3(climbTarget.x - fromFlight.x, 0f, climbTarget.z - fromFlight.z);
            Vector3 climbStart = new Vector3(fromFlight.x, climbTarget.y, fromFlight.z);
            if (climbDelta.sqrMagnitude > 0.0001f && TryMoveWithSphereCast(climbStart, climbDelta, out Vector3 climbCandidate, out float climbTravel, out _))
            {
                adjustedFlight = new Vector3(climbCandidate.x, climbTarget.y, climbCandidate.z);
                blocked = false;
            }
            else if (IsHoverBandClear(nextGround, raisedHover))
            {
                adjustedFlight = new Vector3(fromFlight.x, climbTarget.y, fromFlight.z);
            }
            else if (contact < 0f)
            {
                // #782: no climb band is clear here; the rise to just over the edge may still be.
                TryStartEdgeEscape(castStart, originalHit, nextGround);
            }

            return true;
        }

        /// <summary>
        /// #782: a blocking contact more than HOVER_CONTACT_EDGE_OFFSET above the sphere's centre (a
        /// wall-mounted machine, a low beam) is an edge the drone ducks under; one as far below it (a
        /// stair riser, a ledge, a hull rim) an edge it rises over. The hover that clears the edge by
        /// the planning radius is taken and held HOVER_ESCAPE_HOLD_SECONDS when it lies inside the
        /// hover limits and its band is clear here; the vertical move runs at the smoothing speeds.
        /// </summary>
        private static bool TryStartEdgeEscape(Vector3 castStart, RaycastHit hit, Vector3 nextGround)
        {
            float contact = hit.point.y - castStart.y;
            if (Mathf.Abs(contact) <= HOVER_CONTACT_EDGE_OFFSET)
                return false;

            float hover = castStart.y - nextGround.y;
            float escapeHover = contact > 0f
                ? hover - (FOLLOW_PLANNING_RADIUS - contact)
                : hover + (FOLLOW_PLANNING_RADIUS + contact);
            if (escapeHover < HOVER_MIN_CLEARANCE_HEIGHT || escapeHover > HOVER_MAX_CLEARANCE_HEIGHT)
                return false;
            if (!IsHoverBandClear(nextGround, escapeHover))
                return false;

            _dynamicHoverHeight = escapeHover;
            _nextHoverProbeAt = Time.time + HOVER_ESCAPE_HOLD_SECONDS;
            return true;
        }

        private static bool TrySlideMove(Vector3 castStart, Vector3 horizontalDelta, Vector3 hitNormal, out Vector3 slideCandidate, out float slideTravel, out RaycastHit slideHit)
        {
            slideCandidate = castStart;
            slideTravel = 0f;
            slideHit = default;
            Vector3 slideDelta = Vector3.ProjectOnPlane(horizontalDelta, hitNormal);
            slideDelta.y = 0f;
            if (slideDelta.sqrMagnitude <= 0.0001f)
                return false;

            slideDelta = slideDelta.normalized * horizontalDelta.magnitude;
            return TryMoveWithSphereCast(castStart, slideDelta, out slideCandidate, out slideTravel, out slideHit);
        }

        /// <summary>
        /// #782: the second deflection of a slide a second plane stopped: along that plane, carrying
        /// on the first slide, else along the crease the two planes meet in (a wall against a sloped
        /// stair or ramp face). A direction counts only when it still gains along the step and runs
        /// into neither plane, so a true inside corner stays blocked for the path planner. #782 A2:
        /// allowCrease false stops after the along-plane cast (one cast at most), for a caller on a
        /// cast budget.
        /// </summary>
        private static bool TryDeflectMove(Vector3 castStart, Vector3 horizontalDelta, RaycastHit firstHit, RaycastHit secondHit, out Vector3 candidate, out float travel, bool allowCrease = true)
        {
            candidate = castStart;
            travel = 0f;
            float stepLength = horizontalDelta.magnitude;
            Vector3 firstNormal = firstHit.normal;
            Vector3 secondNormal = secondHit.normal;
            Vector3 firstFlat = new Vector3(firstNormal.x, 0f, firstNormal.z);
            Vector3 secondFlat = new Vector3(secondNormal.x, 0f, secondNormal.z);
            if (stepLength <= 0.001f || firstFlat.sqrMagnitude <= 0.0001f || secondFlat.sqrMagnitude <= 0.0001f)
                return false;

            firstFlat.Normalize();
            secondFlat.Normalize();
            Vector3 stepDirection = horizontalDelta / stepLength;
            Vector3 along = Vector3.ProjectOnPlane(Vector3.ProjectOnPlane(horizontalDelta, firstFlat), secondFlat);
            along.y = 0f;
            if (TryDeflectDirection(castStart, along, stepDirection, firstFlat, secondFlat, stepLength, out candidate, out travel))
                return true;

            if (!allowCrease)
                return false;

            Vector3 crease = Vector3.Cross(firstNormal, secondNormal);
            crease.y = 0f;
            if (Vector3.Dot(crease, stepDirection) < 0f)
                crease = -crease;
            return TryDeflectDirection(castStart, crease, stepDirection, firstFlat, secondFlat, stepLength, out candidate, out travel);
        }

        private static bool TryDeflectDirection(Vector3 castStart, Vector3 direction, Vector3 stepDirection, Vector3 firstFlat, Vector3 secondFlat, float stepLength, out Vector3 candidate, out float travel)
        {
            candidate = castStart;
            travel = 0f;
            float lengthSqr = direction.sqrMagnitude;
            if (lengthSqr <= 0.0001f)
                return false;

            direction /= Mathf.Sqrt(lengthSqr);
            if (Vector3.Dot(direction, stepDirection) <= 0.05f
                || Vector3.Dot(direction, firstFlat) < -0.01f
                || Vector3.Dot(direction, secondFlat) < -0.01f)
                return false;

            TryMoveWithSphereCast(castStart, direction * stepLength, out candidate, out travel, out _);
            return travel > 0.001f;
        }

        private static bool TryMoveWithSphereCast(Vector3 castStart, Vector3 horizontalDelta, out Vector3 candidate, out float travelled, out RaycastHit hit)
        {
            candidate = castStart;
            travelled = 0f;
            hit = default;

            float distance = horizontalDelta.magnitude;
            if (distance <= 0.001f)
                return true;

            Vector3 direction = horizontalDelta / distance;
            if (!Physics.SphereCast(castStart, FOLLOW_COLLISION_RADIUS, direction, out hit, distance, GetDroneCollisionMask(), QueryTriggerInteraction.Ignore))
            {
                candidate = castStart + horizontalDelta;
                travelled = distance;
                return true;
            }

            travelled = Mathf.Max(0f, hit.distance - FOLLOW_WALL_STOP_SHORT);
            candidate = castStart + direction * travelled;
            return false;
        }

        private static float ResolveDynamicHoverHeight(Vector3 groundPosition, bool blockedAtCurrentHeight)
        {
            if (groundPosition == Vector3.zero)
                return _dynamicHoverHeight;

            if (!blockedAtCurrentHeight && Time.time < _nextHoverProbeAt)
                return Mathf.Clamp(_dynamicHoverHeight, HOVER_MIN_CLEARANCE_HEIGHT, HOVER_MAX_CLEARANCE_HEIGHT);

            _nextHoverProbeAt = Time.time + HOVER_CLEARANCE_PROBE_INTERVAL;
            float targetHover = VISUAL_FLIGHT_HEIGHT;
            Vector3 probeStart = groundPosition + Vector3.up * HOVER_PROBE_TOP_HEIGHT;
            if (Physics.Raycast(probeStart, Vector3.down, out RaycastHit hit, HOVER_PROBE_TOP_HEIGHT + 0.05f, GetDroneCollisionMask(), QueryTriggerInteraction.Ignore))
            {
                float obstacleHeight = Mathf.Max(0f, hit.point.y - groundPosition.y);
                if (blockedAtCurrentHeight && obstacleHeight > HOVER_MIN_CLEARANCE_HEIGHT)
                    targetHover = Mathf.Max(VISUAL_FLIGHT_HEIGHT, obstacleHeight + HOVER_OBSTACLE_CLEARANCE);
            }

            if (blockedAtCurrentHeight)
            {
                for (float candidate = Mathf.Max(targetHover, _dynamicHoverHeight + 0.2f); candidate <= HOVER_MAX_CLEARANCE_HEIGHT + 0.001f; candidate += 0.2f)
                {
                    if (IsHoverBandClear(groundPosition, candidate))
                    {
                        targetHover = candidate;
                        break;
                    }
                }
            }

            _dynamicHoverHeight = Mathf.Clamp(targetHover, HOVER_MIN_CLEARANCE_HEIGHT, HOVER_MAX_CLEARANCE_HEIGHT);
            return _dynamicHoverHeight;
        }

        private static bool IsHoverBandClear(Vector3 groundPosition, float hoverHeight)
        {
            Vector3 center = new Vector3(groundPosition.x, groundPosition.y + hoverHeight, groundPosition.z);
            return !Physics.CheckSphere(center, FOLLOW_COLLISION_RADIUS, GetDroneCollisionMask(), QueryTriggerInteraction.Ignore);
        }

        private static void TryCollisionRepathThrottled()
        {
            if (Time.time < _nextCollisionRepathAt)
                return;

            _nextCollisionRepathAt = Time.time + COLLISION_REPATH_INTERVAL;
            ClearFollowPathCache();
        }

        /// <summary>
        /// #782 A2: a blocked step meets its obstacle head-on when the hit's flat normal points back
        /// along the step's horizontal move by more than FOLLOW_SIDESTEP_HEAD_ON_DOT (a column the path
        /// runs through, which the slide cannot follow since it has nothing to slide along).
        /// moveDirection is the flat unit move.
        /// </summary>
        private static bool IsHeadOnBlock(Vector3 fromFlight, Vector3 toFlight, RaycastHit hit, out Vector3 moveDirection)
        {
            moveDirection = new Vector3(toFlight.x - fromFlight.x, 0f, toFlight.z - fromFlight.z);
            Vector3 normal = new Vector3(hit.normal.x, 0f, hit.normal.z);
            float moveLength = moveDirection.magnitude;
            float normalLength = normal.magnitude;
            if (hit.collider == null || moveLength <= 0.001f || normalLength <= 0.01f)
                return false;

            moveDirection /= moveLength;
            return -(normal.x * moveDirection.x + normal.z * moveDirection.z) / normalLength > FOLLOW_SIDESTEP_HEAD_ON_DOT;
        }

        /// <summary>
        /// #782 A2: a follow step blocked on its way to a transfer back-off's spot ends the back-off;
        /// one blocked during a sidestep ends the sidestep (the planner takes over again); a head-on
        /// block is recorded for the stuck nudge and, once per FOLLOW_SIDESTEP_INTERVAL, starts a
        /// sidestep.
        /// </summary>
        private static void OnFollowStepBlocked(Vector3 fromFlight, Vector3 sweptFlight, Vector3 currentGround, Vector3 waypoint, RaycastHit hit)
        {
            _followLevelBackoffUntil = 0f;
            if (_followSidestepUntil > 0f)
            {
                _followSidestepUntil = 0f;
                return;
            }

            if (!IsHeadOnBlock(fromFlight, sweptFlight, hit, out Vector3 moveDirection))
                return;

            _followHeadOnHit = hit;
            _followHeadOnDirection = moveDirection;
            _followHeadOnAt = Time.time;
            if (Time.time >= _nextFollowSidestepAt)
                TryStartFollowSidestep(fromFlight, currentGround, waypoint);
        }

        /// <summary>
        /// #782 A2: a follow sidestep around the last head-on block (TryFindSidestep) from fromFlight;
        /// on success the follow step steers at its side point, then its pass point, for at most
        /// FOLLOW_SIDESTEP_HOLD_SECONDS. Sets the next attempt FOLLOW_SIDESTEP_INTERVAL out.
        /// </summary>
        private static bool TryStartFollowSidestep(Vector3 fromFlight, Vector3 currentGround, Vector3 waypoint)
        {
            _nextFollowSidestepAt = Time.time + FOLLOW_SIDESTEP_INTERVAL;
            if (!TryFindSidestep(fromFlight, currentGround.y, _followHeadOnDirection, _followHeadOnHit, waypoint, FindFollowPathPointAfter(waypoint), out _followSidestepSide, out _followSidestepPass))
                return false;

            _followSidestepUntil = Time.time + FOLLOW_SIDESTEP_HOLD_SECONDS;
            _followSmoothVelocity = Vector3.zero;
            return true;
        }

        /// <summary>#782 A2: the follow path point after point, or zero when point is not on the path or is its last point.</summary>
        private static Vector3 FindFollowPathPointAfter(Vector3 point)
        {
            int last = CachedFollowPath.Count - 1;
            for (int i = 0; i < last; i++)
            {
                if (CachedFollowPath[i] == point)
                    return CachedFollowPath[i + 1];
            }

            return Vector3.zero;
        }

        /// <summary>
        /// #782 A2: the sidestep around a head-on block. From fromFlight backed off the face by
        /// FOLLOW_WALL_STOP_SHORT, each side (ResolveSidestepFirstSign first) takes one sideways
        /// FOLLOW_COLLISION_RADIUS sweep up to FOLLOW_SIDESTEP_MAX_OFFSET. Then the offsets from
        /// FOLLOW_SIDESTEP_MIN_OFFSET in FOLLOW_SIDESTEP_OFFSET_STEP steps that sweep reaches each probe
        /// FOLLOW_SIDESTEP_FORWARD_PROBE along the move. The first clear probe gives the side point and
        /// the probe's end (the pass point), both at groundY. At most FOLLOW_SIDESTEP_MAX_CASTS casts.
        /// </summary>
        private static bool TryFindSidestep(Vector3 fromFlight, float groundY, Vector3 moveDirection, RaycastHit hit, Vector3 waypoint, Vector3 afterWaypoint, out Vector3 sideGround, out Vector3 passGround)
        {
            sideGround = Vector3.zero;
            passGround = Vector3.zero;
            Vector3 normal = new Vector3(hit.normal.x, 0f, hit.normal.z);
            if (normal.sqrMagnitude <= 0.0001f)
                return false;

            normal.Normalize();
            // The mover stopped against the face; the sideways sweep starts its stop-short off it.
            Vector3 start = fromFlight + normal * FOLLOW_WALL_STOP_SHORT;
            Vector3 left = new Vector3(-moveDirection.z, 0f, moveDirection.x);
            int firstSign = ResolveSidestepFirstSign(fromFlight, left, waypoint, afterWaypoint, hit.collider);
            int mask = GetDroneCollisionMask();
            int casts = 0;
            for (int k = 0; k < 2 && casts < FOLLOW_SIDESTEP_MAX_CASTS; k++)
            {
                int sign = k == 0 ? firstSign : -firstSign;
                Vector3 lateral = left * sign;
                casts++;
                float reach = Physics.SphereCast(start, FOLLOW_COLLISION_RADIUS, lateral, out RaycastHit lateralHit, FOLLOW_SIDESTEP_MAX_OFFSET, mask, QueryTriggerInteraction.Ignore)
                    ? lateralHit.distance - FOLLOW_WALL_STOP_SHORT
                    : FOLLOW_SIDESTEP_MAX_OFFSET;
                for (float offset = FOLLOW_SIDESTEP_MIN_OFFSET; offset <= reach + 0.001f && casts < FOLLOW_SIDESTEP_MAX_CASTS; offset += FOLLOW_SIDESTEP_OFFSET_STEP)
                {
                    casts++;
                    Vector3 sideFlight = start + lateral * offset;
                    if (Physics.SphereCast(sideFlight, FOLLOW_COLLISION_RADIUS, moveDirection, out _, FOLLOW_SIDESTEP_FORWARD_PROBE, mask, QueryTriggerInteraction.Ignore))
                        continue;

                    Vector3 passFlight = sideFlight + moveDirection * FOLLOW_SIDESTEP_FORWARD_PROBE;
                    sideGround = new Vector3(sideFlight.x, groundY, sideFlight.z);
                    passGround = new Vector3(passFlight.x, groundY, passFlight.z);
                    LogSidestep(sign > 0, offset, hit);
                    return true;
                }
            }

            LogSidestepFailed(hit, casts);
            return false;
        }

        /// <summary>
        /// #782 A2: the side a sidestep tries first, +1 for left of the move. It is the outside of the
        /// path's turn after the waypoint, as TryFindDetourPoint picks. With no turn (the path runs on
        /// within about 12 degrees, or there is no point after the waypoint) it is the side away from
        /// the blocking collider's centre, the short way round a column. Else left.
        /// </summary>
        private static int ResolveSidestepFirstSign(Vector3 fromFlight, Vector3 left, Vector3 waypoint, Vector3 afterWaypoint, Collider collider)
        {
            if (waypoint != Vector3.zero && afterWaypoint != Vector3.zero)
            {
                Vector3 onward = new Vector3(afterWaypoint.x - waypoint.x, 0f, afterWaypoint.z - waypoint.z);
                float onwardLength = onward.magnitude;
                if (onwardLength > 0.01f)
                {
                    float turn = (onward.x * left.x + onward.z * left.z) / onwardLength;
                    if (Mathf.Abs(turn) > 0.2f)
                        return turn > 0f ? -1 : 1;
                }
            }

            if (collider != null)
            {
                Vector3 center = collider.bounds.center;
                float lateral = (center.x - fromFlight.x) * left.x + (center.z - fromFlight.z) * left.z;
                if (Mathf.Abs(lateral) > 0.01f)
                    return lateral > 0f ? -1 : 1;
            }

            return 1;
        }

        /// <summary>
        /// #782 A2: the point a sidestep steers at: its side point until within FOLLOW_SIDESTEP_REACH,
        /// then its pass point until within it, while the hold lasts; false (and the hold ended) once
        /// both are reached or the hold ran out.
        /// </summary>
        private static bool TryAdvanceSidestep(Vector3 currentGround, ref Vector3 side, ref Vector3 pass, ref float until, out Vector3 target)
        {
            target = Vector3.zero;
            if (until <= 0f)
                return false;
            if (Time.time >= until)
            {
                until = 0f;
                return false;
            }

            if (side != Vector3.zero)
            {
                if (HorizontalDistance(currentGround, side) > FOLLOW_SIDESTEP_REACH)
                {
                    target = side;
                    return true;
                }

                side = Vector3.zero;
            }

            if (HorizontalDistance(currentGround, pass) > FOLLOW_SIDESTEP_REACH)
            {
                target = pass;
                return true;
            }

            until = 0f;
            return false;
        }

        /// <summary>
        /// #782 A2: a follow path end on the NavMesh, on the end's own level: the nearest hit within
        /// NAVMESH_SAMPLE_RADIUS when it lies within FOLLOW_WAYPOINT_REACH_HEIGHT of the end's height,
        /// else the first such hit within FOLLOW_LEVEL_SAMPLE_NEAR_RADIUS, then
        /// FOLLOW_LEVEL_SAMPLE_FAR_RADIUS (a smaller query box leaves the level below or above out: the
        /// ship's floor for a drone in the gap beside the storage closet, not the ground under the
        /// hull), else the nearest hit. At most three samples per end, on path builds only. False when
        /// the end is off the NavMesh.
        /// </summary>
        private static bool SampleFollowPathEnd(Vector3 end, out NavMeshHit hit)
        {
            if (!NavMesh.SamplePosition(end, out hit, NAVMESH_SAMPLE_RADIUS, NavMesh.AllAreas))
                return false;
            if (Mathf.Abs(hit.position.y - end.y) <= FOLLOW_WAYPOINT_REACH_HEIGHT)
                return true;

            if (TrySampleFollowLevel(end, FOLLOW_LEVEL_SAMPLE_NEAR_RADIUS, out NavMeshHit levelHit)
                || TrySampleFollowLevel(end, FOLLOW_LEVEL_SAMPLE_FAR_RADIUS, out levelHit))
            {
                if (Mathf.Abs(levelHit.position.y - hit.position.y) > FOLLOW_WAYPOINT_REACH_HEIGHT)
                    LogPathSampleKeptLevel(levelHit.position, hit.position);
                hit = levelHit;
            }

            return true;
        }

        /// <summary>#782 A2: a NavMesh hit within radius of point and within FOLLOW_WAYPOINT_REACH_HEIGHT of its height.</summary>
        private static bool TrySampleFollowLevel(Vector3 point, float radius, out NavMeshHit hit)
        {
            return NavMesh.SamplePosition(point, out hit, radius, NavMesh.AllAreas)
                && Mathf.Abs(hit.position.y - point.y) <= FOLLOW_WAYPOINT_REACH_HEIGHT;
        }

        /// <summary>
        /// #782 A2: the back-off of an up transfer whose climb hit a lip over the drone, at most once
        /// per FOLLOW_LEVEL_BACKOFF_INTERVAL and FOLLOW_LEVEL_BACKOFF_MAX_PER_EPISODE times between
        /// stuck resets. Directions: away from the waypoint across, then away from where the climb hit
        /// (the lip's edge) unless that runs the same way. Per direction one FOLLOW_COLLISION_RADIUS
        /// sweep from the flight point gives the reach, out to FOLLOW_LEVEL_BACKOFF_MAX; each
        /// FOLLOW_LEVEL_BACKOFF_STEP spot within it takes one sweep straight up to the waypoint's
        /// height plus the hover. With a second direction the first keeps two casts back for it (its
        /// sweep and one climb). The budget probes every spot out to 3.6 m in both
        /// directions (DroneMovementRules.BackoffCastBudget); it was 0.6-1.2 m, 1.8 m alone. The
        /// first clear climb sets the spot, on the drone's level, which the follow step steers at
        /// (AdvanceLevelBackoff) before it transfers there. At most FOLLOW_LEVEL_BACKOFF_MAX_CASTS
        /// casts, the blocked climb included.
        /// </summary>
        private static bool TryStartLevelTransferBackoff(Vector3 previousFlight, Vector3 currentGround, Vector3 waypoint, RaycastHit climbHit)
        {
            float now = Time.time;
            if (_followLevelBackoffCount >= FOLLOW_LEVEL_BACKOFF_MAX_PER_EPISODE || now < _nextFollowLevelBackoffAt)
                return false;

            _nextFollowLevelBackoffAt = now + FOLLOW_LEVEL_BACKOFF_INTERVAL;
            // A waypoint under 0.1 m across or a hit under 0.05 m off the climb's axis gives no direction.
            Vector3 away = new Vector3(currentGround.x - waypoint.x, 0f, currentGround.z - waypoint.z);
            Vector3 offLip = new Vector3(previousFlight.x - climbHit.point.x, 0f, previousFlight.z - climbHit.point.z);
            bool hasAway = away.sqrMagnitude >= 0.01f;
            bool hasOffLip = offLip.sqrMagnitude >= 0.0025f;
            if (hasAway)
                away.Normalize();
            if (hasOffLip)
                offLip.Normalize();
            if (!hasAway)
            {
                away = offLip;
                hasAway = hasOffLip;
                hasOffLip = false;
            }
            else if (hasOffLip && away.x * offLip.x + away.z * offLip.z > 0.7f)
            {
                hasOffLip = false;
            }

            float hover = Mathf.Clamp(_dynamicHoverHeight, HOVER_MIN_CLEARANCE_HEIGHT, HOVER_MAX_CLEARANCE_HEIGHT);
            float topY = waypoint.y + hover;
            int mask = GetDroneCollisionMask();
            // The transfer's own blocked climb counts toward the budget.
            int casts = 1;
            for (int k = 0; k < DroneMovementRules.LevelBackoffDirections; k++)
            {
                if (k == 0 ? !hasAway : !hasOffLip)
                    continue;
                // A direction needs its sideways sweep and at least one climb; the first keeps those
                // two back for a second direction.
                if (casts + 2 > FOLLOW_LEVEL_BACKOFF_MAX_CASTS)
                    break;
                int castLimit = k == 0 && hasOffLip ? FOLLOW_LEVEL_BACKOFF_MAX_CASTS - 2 : FOLLOW_LEVEL_BACKOFF_MAX_CASTS;

                Vector3 direction = k == 0 ? away : offLip;
                casts++;
                float reach = Physics.SphereCast(previousFlight, FOLLOW_COLLISION_RADIUS, direction, out RaycastHit sideHit, FOLLOW_LEVEL_BACKOFF_MAX, mask, QueryTriggerInteraction.Ignore)
                    ? sideHit.distance - FOLLOW_WALL_STOP_SHORT
                    : FOLLOW_LEVEL_BACKOFF_MAX;
                for (float offset = FOLLOW_LEVEL_BACKOFF_STEP; offset <= reach + 0.001f && casts < castLimit; offset += FOLLOW_LEVEL_BACKOFF_STEP)
                {
                    casts++;
                    Vector3 spot = previousFlight + direction * offset;
                    float climb = topY - spot.y;
                    if (climb > 0.001f && Physics.SphereCast(spot, FOLLOW_COLLISION_RADIUS, Vector3.up, out _, climb, mask, QueryTriggerInteraction.Ignore))
                        continue;

                    _followLevelBackoffGround = new Vector3(spot.x, currentGround.y, spot.z);
                    _followLevelBackoffWaypoint = waypoint;
                    _followLevelBackoffUntil = now + FOLLOW_LEVEL_BACKOFF_STEER_SECONDS;
                    _followLevelBackoffCount++;
                    _followSmoothVelocity = Vector3.zero;
                    LogLevelTransferBackoff(offset, _followLevelBackoffGround);
                    return true;
                }
            }

            LogLevelTransferBackoffFailed(waypoint, casts);
            return false;
        }

        /// <summary>
        /// #782 A2: steers a transfer back-off: target becomes its spot until the drone's ground is
        /// within FOLLOW_LEVEL_BACKOFF_REACH of it; then true, with the back-off ended, and the follow
        /// step transfers there. The steer time running out ends it.
        /// </summary>
        private static bool AdvanceLevelBackoff(Vector3 currentGround, ref Vector3 target)
        {
            if (_followLevelBackoffUntil <= 0f)
                return false;
            if (Time.time >= _followLevelBackoffUntil)
            {
                _followLevelBackoffUntil = 0f;
                return false;
            }

            if (HorizontalDistance(currentGround, _followLevelBackoffGround) > FOLLOW_LEVEL_BACKOFF_REACH)
            {
                target = _followLevelBackoffGround;
                return false;
            }

            _followLevelBackoffUntil = 0f;
            return true;
        }

        /// <summary>
        /// #782 A2: the level hold after an up transfer applies to this step while its time lasts, the
        /// drone is farther than FOLLOW_WAYPOINT_REACH_DISTANCE across from the transfer's waypoint and
        /// the step's waypoint is on that level (within FOLLOW_WAYPOINT_REACH_HEIGHT); else it ends.
        /// </summary>
        private static bool IsFollowLevelHeld(Vector3 currentGround, Vector3 waypoint)
        {
            if (_followLevelHoldUntil <= 0f)
                return false;
            if (Time.time >= _followLevelHoldUntil
                || HorizontalDistance(currentGround, _followLevelHoldWaypoint) <= FOLLOW_WAYPOINT_REACH_DISTANCE
                || Mathf.Abs(waypoint.y - _followLevelHoldWaypoint.y) > FOLLOW_WAYPOINT_REACH_HEIGHT)
            {
                _followLevelHoldUntil = 0f;
                return false;
            }

            return true;
        }

        /// <summary>#782 A2: a held step's ground never drops under the held level; a higher floor (a step up) still counts.</summary>
        private static Vector3 HoldFollowLevel(Vector3 ground, bool hold)
        {
            float level = _followLevelHoldWaypoint.y;
            return hold && ground.y < level ? new Vector3(ground.x, level, ground.z) : ground;
        }

        /// <summary>#782 A2: a transfer back-off, a level transfer or the level hold after one is running.</summary>
        private static bool IsFollowLevelChangeUnderway()
        {
            float now = Time.time;
            return now < _followLevelBackoffUntil || now < _followLevelTransferUntil || now < _followLevelHoldUntil;
        }
#pragma warning restore Harmony003

        private static Vector3 ApplyFlightBob(Vector3 flightPosition)
        {
            float phase = Time.time * IDLE_SWAY_BOB_FREQUENCY * Mathf.PI * 2f;
            Vector3 bob = Vector3.up * (Mathf.Sin(phase) * IDLE_SWAY_BOB_AMPLITUDE);
            Vector3 root = flightPosition + bob;
            // The caller writes this root; a travel delta from it leaves the bob out.
            _lastFlightRoot = root;
            _lastFlightRootOffset = bob;
            return root;
        }

        /// <summary>Root without the bob or sway the last flight write added, while root is still that write.</summary>
        private static Vector3 WithoutLastFlightOffset(Vector3 root)
        {
            return root == _lastFlightRoot ? root - _lastFlightRootOffset : root;
        }

        private static void ApplyIdleSway(Vector3 groundPosition, PlayerControllerB owner)
        {
            if (_droneVisual == null || groundPosition == Vector3.zero)
                return;

            float bobPhase = Time.time * IDLE_SWAY_BOB_FREQUENCY * Mathf.PI * 2f;
            float driftPhase = Time.time * IDLE_SWAY_DRIFT_FREQUENCY * Mathf.PI * 2f;
            Vector3 sway = new Vector3(
                Mathf.Sin(driftPhase) * IDLE_SWAY_DRIFT_AMPLITUDE,
                Mathf.Sin(bobPhase) * IDLE_SWAY_BOB_AMPLITUDE,
                Mathf.Sin(driftPhase + Mathf.PI * 0.5f) * IDLE_SWAY_DRIFT_AMPLITUDE);

            // The hover write moves the root at most VisibleStepMaxMeters a frame, so a settle from a
            // raised hover (or from a pilot's height) eases down instead of jumping.
            Transform root = _droneVisual.transform;
            Vector3 current = root.position;
            Vector3 move = ToFlightPosition(groundPosition) + sway - current;
            float maxStep = DroneMovementRules.VisibleStepMaxMeters;
            float moveMeters = move.magnitude;
            bool limited = moveMeters > maxStep;
            Vector3 next = limited ? current + move * (maxStep / moveMeters) : current + move;
            root.position = next;
            _lastFlightRoot = next;
            _lastFlightRootOffset = limited ? Vector3.zero : sway;
            // The root move this write made, after the cap, counts toward the largest visible correction.
            _movementCounters.RecordVisibleCorrection(limited ? maxStep : moveMeters);
            EaseIdleYawTowardOwner(owner);
        }

        private static void EaseIdleYawTowardOwner(PlayerControllerB owner)
        {
            if (_droneVisual == null)
                return;

            Transform root = _droneVisual.transform;
            // #806 S8 A7: a hovering drone that just fired turns to its target at the travel turn speed.
            if (TryApplyCombatFacing(root))
                return;

            PlayerControllerB targetOwner = owner ?? ResolveFollowTarget();
            if (targetOwner == null || targetOwner.transform == null)
                return;

            Vector3 lookDirection = targetOwner.transform.position - root.position;
            lookDirection.y = 0f;
            if (lookDirection.sqrMagnitude <= 0.001f)
                return;

            Quaternion desired = Quaternion.LookRotation(lookDirection.normalized, Vector3.up);
            root.rotation = Quaternion.Slerp(root.rotation, desired, Mathf.Clamp01(Time.deltaTime * IDLE_SWAY_YAW_SPEED));
        }

        private static float ClampInsideBounds(float value, float min, float max, float margin)
        {
            if (max <= min)
                return value;

            float innerMin = min + margin;
            float innerMax = max - margin;
            if (innerMin > innerMax)
                return (min + max) * 0.5f;

            return Mathf.Clamp(value, innerMin, innerMax);
        }

        /// <summary>
        /// The drop point beside a player. #782: it stays on the player's NavMesh side of any wall:
        /// a NavMesh line from the player toward it that meets a wall or ledge ends it there, so a
        /// fetch never lands on the far side of a wall it cannot fly through. A player off
        /// the NavMesh keeps the plain offset.
        /// </summary>
        private static Vector3 FindPlayerDropPosition(PlayerControllerB player)
        {
            if (player == null)
                return Vector3.zero;

            Vector3 playerPosition = player.transform.position;
            Vector3 desired = playerPosition
                + player.transform.right * 1.25f
                + player.transform.forward * 0.65f
                + Vector3.up * 0.1f;
            if (NavMesh.SamplePosition(playerPosition, out NavMeshHit playerHit, DROP_OWNER_NAVMESH_SAMPLE_RADIUS, NavMesh.AllAreas)
                && NavMesh.Raycast(playerHit.position, desired, out NavMeshHit wallHit, NavMesh.AllAreas))
                return wallHit.position + Vector3.up * 0.1f;

            return desired;
        }

        private static Vector3 FindShipDropPosition(PlayerControllerB player)
        {
            StartOfRound round = StartOfRound.Instance;
            if (round != null)
            {
                if (round.middleOfShipNode != null)
                    return round.middleOfShipNode.position + Vector3.up * 0.1f;

                if (round.insideShipPositions != null && round.insideShipPositions.Length > 0 && round.insideShipPositions[0] != null)
                    return round.insideShipPositions[0].position + Vector3.up * 0.1f;

                if (round.shipInnerRoomBounds != null)
                    return round.shipInnerRoomBounds.bounds.center + Vector3.up * 0.1f;

                if (round.elevatorTransform != null)
                    return round.elevatorTransform.position + Vector3.up * 0.1f;
            }

            return FindPlayerDropPosition(player);
        }

        private static Vector3 FindShipApproachPosition(Vector3 fallback)
        {
            StartOfRound round = StartOfRound.Instance;
            if (round != null)
            {
                if (round.outsideDoorPosition != null)
                    return round.outsideDoorPosition.position + Vector3.up * 0.1f;

                if (round.shipDoorNode != null)
                    return round.shipDoorNode.position + Vector3.up * 0.1f;

                if (round.groundOutsideShipSpawnPosition != null)
                    return round.groundOutsideShipSpawnPosition.position + Vector3.up * 0.1f;
            }

            return fallback;
        }

        private static Vector3 CurrentDroneGroundPositionOr(Vector3 fallback)
        {
            return _droneGroundPosition != Vector3.zero ? _droneGroundPosition : fallback;
        }

        private static void AddRoutePoint(List<Vector3> route, Vector3 point)
        {
            if (point == Vector3.zero)
                return;

            if (route.Count > 0 && (route[route.Count - 1] - point).sqrMagnitude < 0.25f)
                return;

            route.Add(point);
        }

        private static Vector3 ToFlightPosition(Vector3 groundPosition)
        {
            return groundPosition + Vector3.up * VISUAL_FLIGHT_HEIGHT;
        }

        private static bool IsEntranceTransition(CourierCommand command, Vector3 from, Vector3 to)
        {
            if (command == null || command.OutsideEntrancePosition == Vector3.zero || command.InsideEntrancePosition == Vector3.zero)
                return false;

            return (IsSameRoutePoint(from, command.OutsideEntrancePosition) && IsSameRoutePoint(to, command.InsideEntrancePosition))
                || (IsSameRoutePoint(from, command.InsideEntrancePosition) && IsSameRoutePoint(to, command.OutsideEntrancePosition));
        }

        private static bool IsSameRoutePoint(Vector3 a, Vector3 b)
        {
            return a != Vector3.zero && b != Vector3.zero && (a - b).sqrMagnitude <= 0.35f;
        }

        // #782 W0: [Y4NGZ.Drone] nav instrument lines, the proof channel for the follow and
        // navigation reproduction. Log-only: nothing below changes movement. A line's string is
        // built only when it is emitted; the DRONE_NAV_LOG_* constants set the rate limits.
        // Harmony003 reads member access on a value-type parameter as a patch-argument write; these
        // helpers only read their parameters.
#pragma warning disable Harmony003
        private static string FormatNavVector(Vector3 v)
        {
            return string.Format(CultureInfo.InvariantCulture, "({0:F2}, {1:F2}, {2:F2})", v.x, v.y, v.z);
        }

        /// <summary>
        /// Names the first failing term of UpdateOwnerFollow's owner guard, in its order. #782: a
        /// side change is no longer a bail; follow routes through an entrance.
        /// </summary>
        private static string DescribeFollowOwnerBail(PlayerControllerB owner)
        {
            if (owner != null && owner.isPlayerDead)
                return "owner dead";
            return "no owner";
        }

        /// <summary>
        /// Logs a follow bail at once when its reason differs from the last logged one, then at most
        /// every DRONE_NAV_LOG_REPEAT_SECONDS while that reason repeats. A bail that ends before it
        /// could log is counted, and the count rides on the next bail line.
        /// </summary>
        private static void LogFollowBail(string reason, PlayerControllerB owner, Vector3 droneGround, Vector3 target)
        {
            // Nothing is formatted while Debug output is off.
            if (!IsDroneDebugLogEnabled())
                return;

            float now = Time.time;
            bool continuing = string.Equals(reason, _navFollowBailReason, StringComparison.Ordinal);
            if (!continuing)
            {
                _navFollowBailReason = reason;
                _navFollowBailSince = now;
                _navFollowBailEpisodeLogged = false;
            }

            bool newReason = !string.Equals(reason, _navFollowBailLoggedReason, StringComparison.Ordinal);
            if (now - _navFollowBailLoggedAt < (newReason ? DRONE_NAV_LOG_MIN_GAP_SECONDS : DRONE_NAV_LOG_REPEAT_SECONDS))
                return;

            _navFollowBailLoggedReason = reason;
            _navFollowBailLoggedAt = now;
            _navFollowBailEpisodeLogged = true;
            bool ownerValid = owner != null && owner.transform != null;
            Vector3 ownerPosition = ownerValid ? owner.transform.position : Vector3.zero;
            float dx = ownerPosition.x - droneGround.x;
            float dz = ownerPosition.z - droneGround.z;
            string line = string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] follow bail: {0}{1} mode={2} droneInside={3} ownerInside={4} droneGround={5} ownerPos={6} target={7} dist={8}{9}",
                reason,
                continuing ? string.Format(CultureInfo.InvariantCulture, " still after {0:F1}s", now - _navFollowBailSince) : string.Empty,
                _mode,
                _droneIsInside,
                owner != null ? owner.isInsideFactory.ToString() : "-",
                FormatNavVector(droneGround),
                ownerValid ? FormatNavVector(ownerPosition) : "-",
                FormatNavVector(target),
                ownerValid ? Mathf.Sqrt(dx * dx + dz * dz).ToString("F1", CultureInfo.InvariantCulture) : "-",
                _navFollowBailSkipped > 0 ? string.Format(CultureInfo.InvariantCulture, " (+{0} short bails)", _navFollowBailSkipped) : string.Empty);
            _navFollowBailSkipped = 0;
            Plugin.Log?.LogDebug(line);
        }

        /// <summary>Ends the tracked follow bail when follow proceeds; logs it when its bail was logged.</summary>
        private static void LogFollowResumed()
        {
            if (_navFollowBailReason == null)
                return;

            if (_navFollowBailEpisodeLogged)
            {
                Plugin.Log?.LogDebug(string.Format(
                    CultureInfo.InvariantCulture,
                    "[Y4NGZ.Drone] follow resumed after {0:F1}s (was {1})",
                    Time.time - _navFollowBailSince,
                    _navFollowBailReason));
            }
            else
            {
                _navFollowBailSkipped++;
            }

            _navFollowBailReason = null;
            _navFollowBailEpisodeLogged = false;
        }

        /// <summary>A new follow session starts with no tracked bail and logs its first bail at once.</summary>
        private static void ClearFollowBailLog()
        {
            _navFollowBailReason = null;
            _navFollowBailEpisodeLogged = false;
            _navFollowBailLoggedReason = null;
            _navFollowBailSkipped = 0;
        }

        /// <summary>
        /// One path line per DRONE_NAV_LOG_PATH_FAIL_SECONDS while the cause (kind plus detail code)
        /// repeats; a different cause may log after DRONE_NAV_LOG_MIN_GAP_SECONDS.
        /// </summary>
        private static bool AllowNavPathLog(string kind, int detail)
        {
            float now = Time.time;
            bool sameCause = detail == _navPathLogDetail && string.Equals(kind, _navPathLogKind, StringComparison.Ordinal);
            if (now - _navPathLoggedAt < (sameCause ? DRONE_NAV_LOG_PATH_FAIL_SECONDS : DRONE_NAV_LOG_MIN_GAP_SECONDS))
                return false;

            _navPathLoggedAt = now;
            _navPathLogKind = kind;
            _navPathLogDetail = detail;
            return true;
        }

        /// <summary>
        /// True when gapSeconds have passed since lastLoggedAt, which it then sets to now. Each
        /// throttled log kind passes its own field, so one kind's line never holds back another's.
        /// </summary>
        private static bool AllowNavLog(ref float lastLoggedAt, float gapSeconds)
        {
            float now = Time.time;
            if (now - lastLoggedAt < gapSeconds)
                return false;

            lastLoggedAt = now;
            return true;
        }

        private static void LogNavPathOffMesh(string cause, Vector3 from, Vector3 to)
        {
            if (!AllowNavPathLog(cause, 0))
                return;

            Plugin.Log?.LogDebug("[Y4NGZ.Drone] path fail: " + cause + " from=" + FormatNavVector(from) + " to=" + FormatNavVector(to));
        }

        private static void LogNavPathStatusFailure(Vector3 from, Vector3 to, NavMeshPath path, bool calculated)
        {
            NavMeshPathStatus status = path.status;
            // The detail code tells each status apart with and without a CalculatePath failure.
            if (!AllowNavPathLog("status", (int)status * 2 + (calculated ? 0 : 1)))
                return;

            Vector3[] pathCorners = path.corners;
            int count = pathCorners != null ? pathCorners.Length : 0;
            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] path fail: status={0} corners={1}{2} calculatePath={3} from={4} to={5}",
                status,
                count,
                count > 0 ? " last=" + FormatNavVector(pathCorners[count - 1]) : string.Empty,
                calculated,
                FormatNavVector(from),
                FormatNavVector(to)));
        }

        /// <summary>A complete path whose end sampled more than DRONE_NAV_LOG_SNAP_METERS from the target (the ship-dock case).</summary>
        private static void LogNavPathEndSnap(Vector3 from, Vector3 to, Vector3 end)
        {
            float dx = end.x - to.x;
            float dz = end.z - to.z;
            float snapSqr = dx * dx + dz * dz;
            if (snapSqr <= DRONE_NAV_LOG_SNAP_METERS * DRONE_NAV_LOG_SNAP_METERS || !AllowNavPathLog("end snapped", 0))
                return;

            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] path end snapped {0:F2} m from target from={1} to={2} end={3}",
                Mathf.Sqrt(snapSqr),
                FormatNavVector(from),
                FormatNavVector(to),
                FormatNavVector(end)));
        }

        /// <summary>
        /// #782: a path used without a complete forward path, under the path fail rate limit:
        /// "reversed" (the target's complete path to the start, flown backward) or "partial" (a
        /// partial path that gains on its target); gap is what the drone then flies direct.
        /// </summary>
        private static void LogNavPathAccepted(string kind, Vector3 from, Vector3 to, Vector3 last, int corners)
        {
            if (!AllowNavPathLog(kind, 0))
                return;

            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] path accepted: {0} corners={1} last={2} gap={3:F2} from={4} to={5}",
                kind,
                corners,
                FormatNavVector(last),
                HorizontalDistance(last, to),
                FormatNavVector(from),
                FormatNavVector(to)));
        }

        /// <summary>
        /// The first spherecast of a clutter move hit something. One line per
        /// DRONE_NAV_LOG_BLOCKED_SECONDS for the same collider; another collider may log after
        /// DRONE_NAV_LOG_MIN_GAP_SECONDS.
        /// </summary>
        private static void LogDroneBlocked(RaycastHit hit, float travel, float hover)
        {
            float now = Time.time;
            float sinceLogged = now - _navBlockedLoggedAt;
            if (sinceLogged < DRONE_NAV_LOG_MIN_GAP_SECONDS)
                return;

            Collider collider = hit.collider;
            int colliderId = collider != null ? collider.GetInstanceID() : 0;
            if (colliderId == _navBlockedColliderId && sinceLogged < DRONE_NAV_LOG_BLOCKED_SECONDS)
                return;

            _navBlockedLoggedAt = now;
            _navBlockedColliderId = colliderId;
            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] blocked by '{0}' layer={1} point={2} travel={3:F2} hover={4:F2} mode={5}",
                collider != null ? collider.name : "<null>",
                collider != null ? LayerMask.LayerToName(collider.gameObject.layer) : "-",
                FormatNavVector(hit.point),
                travel,
                hover,
                _mode));
        }

        /// <summary>
        /// A blocked slide that the second deflection carried on. At most one line per
        /// DRONE_NAV_LOG_BLOCKED_SECONDS.
        /// </summary>
        private static void LogDroneDeflected(RaycastHit firstHit, RaycastHit secondHit, float travel)
        {
            if (!AllowNavLog(ref _navDeflectLoggedAt, DRONE_NAV_LOG_BLOCKED_SECONDS))
                return;

            Collider first = firstHit.collider;
            Collider second = secondHit.collider;
            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] deflected off '{0}' after '{1}' point={2} travel={3:F2} hover={4:F2} mode={5}",
                second != null ? second.name : "<null>",
                first != null ? first.name : "<null>",
                FormatNavVector(secondHit.point),
                travel,
                _dynamicHoverHeight,
                _mode));
        }

        /// <summary>
        /// A clutter climb's rise met a ceiling (a door header, a lintel) and the move kept
        /// its horizontal part at the reachable height. At most one line per DRONE_NAV_LOG_BLOCKED_SECONDS.
        /// </summary>
        private static void LogClutterClimbBlocked(RaycastHit hit, float keptHorizontal, float height)
        {
            if (!AllowNavLog(ref _navClimbBlockedLoggedAt, DRONE_NAV_LOG_BLOCKED_SECONDS))
                return;

            Collider collider = hit.collider;
            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] clutter climb blocked by '{0}' kept horizontal {1:F2} m height={2:F2} mode={3}",
                collider != null ? collider.name : "<null>",
                keptHorizontal,
                height,
                _mode));
        }

        /// <summary>
        /// #782: a route segment (SEND HOME, pointer) that stopped gaining on its end
        /// and reports blocked, so the route's retry or recover runs. Once per stalled segment.
        /// </summary>
        private static void LogRouteSegmentStalled(float elapsed, float remaining)
        {
            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] route segment stalled after {0:F1}s remaining={1:F1} m hover={2:F2} mode={3} droneInside={4}",
                elapsed,
                remaining,
                _dynamicHoverHeight,
                _mode,
                _droneIsInside));
        }

        /// <summary>
        /// #782: one line per stage of a no-progress stuck episode (repath, nudge, teleport); the
        /// stages are at least STUCK_RESCUE_WINDOW_SECONDS apart and each fires once per episode.
        /// #782 A2: it ends with the waypoint the last follow step steered at and the first two
        /// follow path points.
        /// </summary>
        private static void LogStuckStage(string stage, float stalledSeconds, float progress, float distance)
        {
            int pathCount = CachedFollowPath.Count;
            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] stuck stage {0} after {1:F1}s progress={2:F2} m dist={3:F1} hover={4:F2} mode={5} droneInside={6} wp={7} path={8}|{9}",
                stage,
                stalledSeconds,
                progress,
                distance,
                _dynamicHoverHeight,
                _mode,
                _droneIsInside,
                FormatNavVector(_followLastWaypoint),
                pathCount > 0 ? FormatNavVector(CachedFollowPath[0]) : "-",
                pathCount > 1 ? FormatNavVector(CachedFollowPath[1]) : "-"));
        }

        /// <summary>
        /// A movement step found neither a NavMesh nor a floor under it and kept its own XZ
        /// and height instead of the old ground. One line per DRONE_NAV_LOG_BLOCKED_SECONDS.
        /// </summary>
        private static void LogGroundResampleMiss(Vector3 candidate, Vector3 fallback)
        {
            if (!AllowNavLog(ref _navResampleMissLoggedAt, DRONE_NAV_LOG_BLOCKED_SECONDS))
                return;

            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] ground resample miss at {0} kept step xz (was {1}) mode={2}",
                FormatNavVector(candidate),
                FormatNavVector(fallback),
                _mode));
        }

        /// <summary>A follow level transfer to a steep waypoint started. One line per DRONE_NAV_LOG_BLOCKED_SECONDS.</summary>
        private static void LogLevelTransfer(float rise, Vector3 corner)
        {
            if (!AllowNavLog(ref _navLevelTransferLoggedAt, DRONE_NAV_LOG_BLOCKED_SECONDS))
                return;

            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] level transfer {0} {1:F2} m to {2}",
                rise >= 0f ? "up" : "down",
                Mathf.Abs(rise),
                FormatNavVector(corner)));
        }

        /// <summary>
        /// A level transfer's vertical sweep met a ceiling or a floor between the levels; the
        /// waypoint was dropped. One line per DRONE_NAV_LOG_BLOCKED_SECONDS.
        /// </summary>
        private static void LogLevelTransferBlocked(Vector3 corner, Vector3 ground, RaycastHit hit)
        {
            if (!AllowNavLog(ref _navLevelTransferBlockedLoggedAt, DRONE_NAV_LOG_BLOCKED_SECONDS))
                return;

            Collider collider = hit.collider;
            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] level transfer blocked to {0} from {1} hit '{2}'",
                FormatNavVector(corner),
                FormatNavVector(ground),
                collider != null ? collider.name : "<null>"));
        }

        /// <summary>A blocked climb backed off to a spot with a clear climb. One line per DRONE_NAV_LOG_BLOCKED_SECONDS.</summary>
        private static void LogLevelTransferBackoff(float offset, Vector3 spot)
        {
            if (!AllowNavLog(ref _navLevelBackoffLoggedAt, DRONE_NAV_LOG_BLOCKED_SECONDS))
                return;

            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] level transfer backoff {0:F1} m to {1}",
                offset,
                FormatNavVector(spot)));
        }

        /// <summary>A blocked climb found no back-off spot within its cast budget. One line per DRONE_NAV_LOG_BLOCKED_SECONDS.</summary>
        private static void LogLevelTransferBackoffFailed(Vector3 waypoint, int casts)
        {
            if (!AllowNavLog(ref _navLevelBackoffFailLoggedAt, DRONE_NAV_LOG_BLOCKED_SECONDS))
                return;

            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] level transfer backoff failed to {0} casts={1}",
                FormatNavVector(waypoint),
                casts));
        }

        /// <summary>
        /// A follow path end took a NavMesh hit on its own level over a nearest hit more than
        /// FOLLOW_WAYPOINT_REACH_HEIGHT above or below that one. One line per DRONE_NAV_LOG_BLOCKED_SECONDS.
        /// </summary>
        private static void LogPathSampleKeptLevel(Vector3 kept, Vector3 nearest)
        {
            if (!AllowNavLog(ref _navPathSampleLevelLoggedAt, DRONE_NAV_LOG_BLOCKED_SECONDS))
                return;

            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] path sample kept level at {0} (nearest was {1})",
                FormatNavVector(kept),
                FormatNavVector(nearest)));
        }

        /// <summary>A step's ground took the floor under a flight far above it. One line per DRONE_NAV_LOG_BLOCKED_SECONDS.</summary>
        private static void LogGroundResync(float floorY, float groundY)
        {
            if (!AllowNavLog(ref _navGroundResyncLoggedAt, DRONE_NAV_LOG_BLOCKED_SECONDS))
                return;

            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] ground resync to floor {0:F2} under visual (was {1:F2})",
                floorY,
                groundY));
        }

        /// <summary>A head-on block started a sidestep. One line per DRONE_NAV_LOG_BLOCKED_SECONDS.</summary>
        private static void LogSidestep(bool left, float offset, RaycastHit hit)
        {
            if (!AllowNavLog(ref _navSidestepLoggedAt, DRONE_NAV_LOG_BLOCKED_SECONDS))
                return;

            Collider collider = hit.collider;
            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] sidestep {0} {1:F1} m around '{2}' at {3}",
                left ? "left" : "right",
                offset,
                collider != null ? collider.name : "<null>",
                FormatNavVector(hit.point)));
        }

        /// <summary>A head-on block found no sidestep within its cast budget. One line per DRONE_NAV_LOG_BLOCKED_SECONDS.</summary>
        private static void LogSidestepFailed(RaycastHit hit, int casts)
        {
            if (!AllowNavLog(ref _navSidestepFailLoggedAt, DRONE_NAV_LOG_BLOCKED_SECONDS))
                return;

            Collider collider = hit.collider;
            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] sidestep failed around '{0}' at {1} casts={2}",
                collider != null ? collider.name : "<null>",
                FormatNavVector(hit.point),
                casts));
        }

        /// <summary>
        /// A pointer Fetch did not start its magnet because the magnet's straight line hit a
        /// collider; dist is the line's length, hit the sweep's distance to the hit. One line per
        /// DRONE_NAV_LOG_BLOCKED_SECONDS.
        /// </summary>
        private static void LogPointerFetchMagnetSkipped(RaycastHit hit, float distance)
        {
            if (!AllowNavLog(ref _navFetchMagnetSkipLoggedAt, DRONE_NAV_LOG_BLOCKED_SECONDS))
                return;

            Collider collider = hit.collider;
            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] pointer fetch magnet skipped: blocked by '{0}' dist={1:F1} hit={2:F1} point={3}",
                collider != null ? collider.name : "<null>",
                distance,
                hit.distance,
                FormatNavVector(hit.point)));
        }

        /// <summary>
        /// Called by OnReceiveState right before it applies a host State's side and ground (never for
        /// this peer's own flight or a kept follow side): logs a State that moves this peer's drone
        /// more than DRONE_NAV_LOG_SNAP_METERS or flips its inside flag. Not rate-limited; State is
        /// event-driven.
        /// </summary>
        private static void LogHostStateSnap(Vector3 snapshotGround, bool snapshotInside, DroneMode snapshotMode, bool ownFlight)
        {
            if (_droneVisual == null)
                return;

            float snapSqr = snapshotGround != Vector3.zero ? (snapshotGround - _droneGroundPosition).sqrMagnitude : 0f;
            if (snapshotInside == _droneIsInside && snapSqr <= DRONE_NAV_LOG_SNAP_METERS * DRONE_NAV_LOG_SNAP_METERS)
                return;

            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] host state snap {0:F1} m inside {1}->{2} mode {3}->{4} ownFlight={5} visualToGround={6:F1}",
                Mathf.Sqrt(snapSqr),
                _droneIsInside,
                snapshotInside,
                _mode,
                snapshotMode,
                ownFlight,
                Vector3.Distance(_droneVisual.transform.position, ToFlightPosition(snapshotGround))));
        }

        private const float DRONE_DEBUG_LOG_REFRESH_SECONDS = 10f;
        private static bool _droneDebugLogEnabled;
        private static float _nextDroneDebugLogRefreshAt;

        /// <summary>
        /// True when Debug output is on: a BepInEx disk log listener shows Debug. The listener set is
        /// read on the first call and then at most once every DRONE_DEBUG_LOG_REFRESH_SECONDS of real
        /// time. The follow and State diagnostics format nothing while it is off.
        /// </summary>
        private static bool IsDroneDebugLogEnabled()
        {
            float now = Time.realtimeSinceStartup;
            if (now >= _nextDroneDebugLogRefreshAt)
            {
                _droneDebugLogEnabled = IsBepInExDiskDebugLogEnabled();
                _nextDroneDebugLogRefreshAt = now + DRONE_DEBUG_LOG_REFRESH_SECONDS;
            }

            return _droneDebugLogEnabled;
        }

        /// <summary>True when a BepInEx disk log listener shows Debug (BepInEx.cfg [Logging.Disk] LogLevels).</summary>
        private static bool IsBepInExDiskDebugLogEnabled()
        {
            try
            {
                foreach (BepInEx.Logging.ILogListener listener in BepInEx.Logging.Logger.Listeners)
                {
                    if (listener is BepInEx.Logging.DiskLogListener disk
                        && (disk.DisplayedLogLevel & BepInEx.Logging.LogLevel.Debug) != 0)
                        return true;
                }
            }
            catch (Exception)
            {
                // The listener set changed mid-enumeration; the next refresh asks again.
            }

            return false;
        }

        /// <summary>The State send event: who sent it, with the mode, side and ground it carries.</summary>
        private static void LogStateSent(string caller, Vector3 groundPosition)
        {
            if (!IsDroneDebugLogEnabled())
                return;

            Plugin.Log?.LogDebug(string.Format(
                CultureInfo.InvariantCulture,
                "[Y4NGZ.Drone] state sent by {0} mode={1} inside={2} ground={3}",
                caller,
                _mode,
                _droneIsInside,
                FormatNavVector(groundPosition)));
        }

        /// <summary>
        /// The round's movement counters as one Debug line, then a fresh count. The round end writes
        /// it even with nothing counted (a quiet round reads zero); a local disconnect writes it only when
        /// something counted, so a disconnect after the round end adds no second line.
        /// </summary>
        private static void LogAndResetMovementCounters(bool writeWhenEmpty)
        {
            if (writeWhenEmpty || !_movementCounters.IsEmpty)
                Plugin.Log?.LogDebug(_movementCounters.FormatLine());
            _movementCounters = default;
        }
#pragma warning restore Harmony003
    }
}
