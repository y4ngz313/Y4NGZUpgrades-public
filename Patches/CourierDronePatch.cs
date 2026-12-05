using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;
using Y4NGZUpgrades.Effects;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    [HarmonyPatch]
    internal static partial class CourierDronePatch
    {
        private const string MSG_COURIER_REQUEST = "TechnicianCourier_Request";
        private const string MSG_COURIER_COMMAND = "TechnicianCourier_Command";
        private const string MSG_COURIER_STATE = "TechnicianCourier_State";
        private const string MSG_COURIER_DEATH = "TechnicianCourier_Death";
        private const string MSG_COURIER_HIT = "TechnicianCourier_Hit";
        private const string MSG_COURIER_FLAME = "TechnicianCourier_Flame";
        private const string MSG_COURIER_GUN = "TechnicianCourier_Gun";
        private const string MSG_COURIER_MANUAL_POSE = "TechnicianCourier_ManualPose";
        private const string MSG_COURIER_MANUAL_PICKUP = "TechnicianCourier_ManualPickup";
        private const string MSG_COURIER_MANUAL_FIRE = "TechnicianCourier_ManualFire";
        private const string MSG_COURIER_POINTER_COMMAND = "TechnicianCourier_PointerCommand";
        private const string MSG_COURIER_ENEMY_ATTACK = "TechnicianCourier_EnemyAttack";

        private const int DRONE_FLAME_HIT_ID = 74043;
        private const int DRONE_GUN_HIT_ID = 74044;
        private const int DRONE_MAX_HEALTH = 30;
        private const int DRONE_RETREAT_HEALTH = 10;
        private const float DRONE_RETREAT_SECONDS = 6f;
        private const float DRONE_PROXIMITY_AGGRO_RADIUS = 5f;
        private const float DRONE_ENEMY_FACE_RANGE_MULTIPLIER = 1.5f;
        private const float DRONE_ENEMY_FACE_TURN_DEGREES_PER_SECOND = 360f;
        // #500 eyeless dog: a noise guess this close to the drone means the dog is hunting the drone.
        private const float DOG_DRONE_GUESS_RADIUS = 1.5f;
        private const float DOG_DRONE_ENRAGE_INTERVAL = 1f;
        private const float DOG_DRONE_LUNGE_MAX_ANGLE = 60f;
        // #500: vanilla MouthDogAI.OnCollideWithPlayer turns the dog to the player and then calls
        // EnterLunge (MouthDogAI.cs:615-657). A lunge with a live player this close is that one.
        private const float DOG_PLAYER_LUNGE_RADIUS = 3f;
        // #806 S8 A4: the wall test of the eyeless dog's hearing, the Room layer as in vanilla
        // MouthDogAI.DetectNoise (MouthDogAI.cs:439).
        private const int DOG_HEARING_WALL_MASK = 256;
        // #806 S8: a released enemy whose destination is within this of the drone spot it was pulled to is
        // still walking there and is handed back to its own AI.
        private const float PULL_RELEASE_MATCH_RADIUS = 1f;
        // #500, deliberate deviation: vanilla clears 'killing', sets 'carryingBody' and then waits 0.65 s
        // (FlowermanAI.cs:773-775). The drone kill carries no body, so 'killing' is held for those 0.65 s.
        private const float FLOWERMAN_DRONE_KILL_SECONDS = 0.65f;
        // #701: the masked drone grab holds 'killing' as briefly, for the same reason (MaskedPlayerEnemy.cs:1651).
        private const float MASKED_DRONE_KILL_SECONDS = 0.65f;
        private const float DRONE_PROXIMITY_THREAT_SECONDS = 2.5f;
        private const float DRONE_ATTACK_THREAT_SECONDS = 8f;
        private const float DRONE_DEATH_VISUAL_SECONDS = 5f;
        private const float DRONE_HIT_JOLT_DISTANCE = 0.12f;
        private const float DRONE_HIT_JOLT_SECONDS = 0.25f;
        private const float DRONE_ATTACK_WARNING_INTERVAL = 5f;
        private const float ENEMY_SCAN_INTERVAL = 0.25f;
        private const float FLAME_DAMAGE_WINDOW_SECONDS = 1.2f;
        // #701: a captured burst target keeps taking flame ticks while it stays this far past BurstReach.
        private const float FLAME_TICK_REACH_SLACK = 0.5f;
        // #701: a started swing lands only while the enemy is still within its reach plus this.
        private const float SWING_LAND_REACH_SLACK = 0.75f;
        // #701 gun presentation: tracer life, and the vanilla shotgun shot played quieter and higher.
        private const float GUN_TRACER_SECONDS = 0.06f;
        private const float GUN_TRACER_WIDTH = 0.025f;
        private const float GUN_SHOT_VOLUME = 0.35f;
        private const float GUN_SHOT_PITCH = 1.45f;
        private const float GUN_SHOT_MAX_DISTANCE = 35f;
        // #701: the owner's machine credits the gun hit to the enemy nearest the shot's end point.
        private const float GUN_CREDIT_RADIUS = 1.5f;
        private const float MANUAL_DRONE_BOOT_SCREEN_SECONDS = 1.0f;
        private const float MANUAL_MOVE_SPEED = 6.2f;
        private const float MANUAL_VERTICAL_SPEED = 3.8f;
        // PlayerControllerB.PlayerLookInput's scale: raw Look delta * this * the player's Look
        // Sensitivity setting, whose vanilla default is 10.
        private const float VANILLA_LOOK_INPUT_SCALE = 0.008f;
        private const int VANILLA_DEFAULT_LOOK_SENSITIVITY = 10;
        private const float MANUAL_COLLISION_RADIUS = 0.34f;
        private const float MANUAL_CAMERA_CLEARANCE = 0.28f;
        private const float MANUAL_MIN_GROUND_HEIGHT = 0.88f;
        private const float MANUAL_MAX_GROUND_HEIGHT = 5.25f;
        private const float MANUAL_PICKUP_RADIUS = 4.2f;
        private const float MANUAL_POSE_SYNC_INTERVAL = 0.08f;
        private const float MANUAL_POSE_TIMEOUT_SECONDS = 2f;
        private const float MANUAL_PICKUP_LOCK_SECONDS = 1.25f;
        private const float LATE_JOIN_STATE_DELAY_SECONDS = 3f;
        private const float POINTER_COMMAND_RANGE = 45f;
        private const int POINTER_RAYCAST_BUFFER = 16;
        private const float POINTER_LABEL_REFRESH_SECONDS = 1f;
        private const float POINTER_RESOLVE_INTERVAL = 0.05f;
        private const float POINTER_COMMAND_COOLDOWN_SECONDS = 1.5f;
        private const float POINTER_PRIORITY_SECONDS = 20f;
        private const float PRIORITY_TARGET_UNREACHABLE_SECONDS = 8f;
        private const float POINTER_FETCH_TIMEOUT_SECONDS = 25f;
        // #782 A2: a pointer Fetch away from its path end starts its magnet only when the magnet's
        // straight line, swept from the drone up to this short of its lowered point over the item, is
        // clear; the last stretch (the wall the item lies against, a lip at its edge) is the magnet's
        // clutter move's. At the path end the magnet runs without the check (it climbs onto a counter).
        private const float POINTER_FETCH_MAGNET_UNSWEPT_REACH = 1f;
        // #782 A2: a pointer Fetch retries a magnet its clutter move stopped short at most this often.
        private const float POINTER_FETCH_MAGNET_RETRY_SECONDS = 0.5f;
        private const float VISUAL_FLIGHT_HEIGHT = 0.95f;
        private const float VISUAL_SPEED = 10.5f;
        private const float VISUAL_TURN_SPEED = 7.5f;
        private const float VISUAL_MAX_BANK = 13f;
        private const float AUTO_FLASHLIGHT_CHECK_SECONDS = 0.5f;
        private const float OWNER_RELEASE_CHECK_SECONDS = 0.25f;
        private const float MAGNET_PICKUP_LOWER_HEIGHT = 0.78f;
        private const float MAGNET_PICKUP_LIFT_SECONDS = 0.55f;
        private const float NAVMESH_SAMPLE_RADIUS = 8f;
        private const float FOLLOW_SPEED = 6.8f;
        private const float FOLLOW_CATCHUP_DISTANCE = 8.5f;
        private const float FOLLOW_WARP_DISTANCE = DroneMovementRules.FollowWarpDistanceMeters;
        private const float FOLLOW_SETTLE_DISTANCE = 1.35f;
        private const float FOLLOW_RECHASE_DISTANCE = 3.4f;
        private const float FOLLOW_RING_RADIUS = 2.3f;
        // #782 A2: a follow point (the drone's own spot or a ring point) is on the target's side only
        // within this height of the target's feet and with a clear line from the target's chest, this
        // high over its feet, to the point's flight position.
        private const float FOLLOW_TARGET_LEVEL_HEIGHT = 2f;
        private const float FOLLOW_TARGET_SIGHT_HEIGHT = 1f;
        // #782: was 4 m; a clear straight line up to the follow lookahead counts as a direct move.
        private const float FOLLOW_DIRECT_MAX_DISTANCE = 8f;
        private const float FOLLOW_COLLISION_RADIUS = 0.3f;
        // #782: the mover's skin: a blocked sweep stops this short of the hit. Every planning check
        // (path corners, segment detours, waypoint and direct-flight casts) sweeps the planning
        // radius, the mover's radius plus this skin, so a segment it plans is one the mover flies
        // without a hit.
        private const float FOLLOW_WALL_STOP_SHORT = 0.1f;
        private const float FOLLOW_PLANNING_RADIUS = FOLLOW_COLLISION_RADIUS + FOLLOW_WALL_STOP_SHORT;
        private const float FOLLOW_MOVE_SMOOTH_TIME = 0.28f;
        private const float FOLLOW_LOOKAHEAD_DISTANCE = 8f;
        private const float COLLISION_REPATH_INTERVAL = 0.6f;
        private const float HOVER_CLEARANCE_PROBE_INTERVAL = 0.2f;
        private const float HOVER_PROBE_TOP_HEIGHT = 2.2f;
        private const float HOVER_MAX_CLEARANCE_HEIGHT = 1.9f;
        private const float HOVER_MIN_CLEARANCE_HEIGHT = 0.55f;
        private const float HOVER_OBSTACLE_CLEARANCE = 0.22f;
        // #782: a blocking contact this far above or below the drone's centre is an edge (a
        // wall-mounted machine, a stair riser) flown under or over first; nearer, a wall slid along.
        // The ducked or raised hover is held this long.
        private const float HOVER_CONTACT_EDGE_OFFSET = 0.1f;
        private const float HOVER_ESCAPE_HOLD_SECONDS = 0.6f;
        // #782: a movement step hovers over the higher of the ground under it and the ground this far
        // ahead toward its waypoint, so it climbs before a riser or ledge; it rises at the climb
        // speed and settles back down at GROUND_VERTICAL_SMOOTH_SPEED.
        private const float FOLLOW_GROUND_LOOKAHEAD_DISTANCE = 0.9f;
        private const float FOLLOW_CLIMB_SPEED = 6f;
        // #782 A2: the hover ground lifts at most this far over the step's own ground (a stair or a
        // ledge; another level is a level transfer's). A flight more than the fast gap over its target
        // height descends at the descent speed, a smaller settle at GROUND_VERTICAL_SMOOTH_SPEED.
        private const float FOLLOW_HOVER_STEP_UP_MAX = 1.5f;
        private const float FOLLOW_DESCENT_SPEED = 5f;
        private const float FOLLOW_DESCENT_FAST_GAP = 0.5f;
        // #782 A2: a level transfer (a steep waypoint within reach) holds the drone's XZ while it climbs
        // or descends to the new level's hover, at most its climb or descent time plus the slack, and
        // ends within the settle height of that hover.
        private const float FOLLOW_LEVEL_TRANSFER_SLACK_SECONDS = 0.5f;
        private const float FOLLOW_LEVEL_TRANSFER_SETTLE_HEIGHT = 0.25f;
        // #782 A2: a level transfer ends when the ground's XZ is moved this far off the flight column.
        private const float FOLLOW_LEVEL_TRANSFER_XZ_JUMP = 0.05f;
        // #782 A2: an up transfer whose climb is blocked (a cliff lip over the drone) backs off, at most
        // once per interval: spots in steps out to the max away from the waypoint, then away from where
        // the climb hit, each reached by a sideways sweep and with a clear climb to the waypoint's
        // hover, within the cast budget (the transfer's own blocked climb counts). The drone flies there
        // on its level, the spot counting as reached within the reach, for at most the steer time, and
        // transfers there. At most the per-episode count of back-offs run between stuck resets (a
        // settle, a rescue, a new order); a blocked climb past it drops the waypoint as before. Window
        // progress does not reset the count: a back-off's own way back toward the target counts as
        // progress.
        // The spots run from FOLLOW_LEVEL_BACKOFF_STEP (0.6 m) out to FOLLOW_LEVEL_BACKOFF_MAX
        // (3.6 m) in up to two directions, within FOLLOW_LEVEL_BACKOFF_MAX_CASTS (15) casts, and the drone
        // steers to the chosen spot for at most FOLLOW_LEVEL_BACKOFF_STEER_SECONDS (1.5 s).
        private const float FOLLOW_LEVEL_BACKOFF_STEP = DroneMovementRules.LevelBackoffStepMeters;
        private const float FOLLOW_LEVEL_BACKOFF_MAX = DroneMovementRules.LevelBackoffMaxMeters;
        // Equals DroneMovementRules.BackoffCastBudget(2, DroneMovementRules.BackoffSpotsPerDirection(FOLLOW_LEVEL_BACKOFF_STEP, FOLLOW_LEVEL_BACKOFF_MAX)).
        private const int FOLLOW_LEVEL_BACKOFF_MAX_CASTS = DroneMovementRules.LevelBackoffMaxCasts;
        private const float FOLLOW_LEVEL_BACKOFF_INTERVAL = 0.5f;
        private const float FOLLOW_LEVEL_BACKOFF_REACH = 0.2f;
        private const float FOLLOW_LEVEL_BACKOFF_STEER_SECONDS = DroneMovementRules.LevelBackoffSteerSeconds;
        private const int FOLLOW_LEVEL_BACKOFF_MAX_PER_EPISODE = 2;
        // #782 A2: after an up transfer the ground keeps the new level (no re-snap pulls it back down)
        // while the drone flies to the waypoint, until within FOLLOW_WAYPOINT_REACH_DISTANCE of it or
        // this long after the transfer.
        private const float FOLLOW_LEVEL_HOLD_SECONDS = 1.5f;
        // #782: no-progress stuck stages (repath, nudge up, teleport), one per window without
        // STUCK_RESCUE_MIN_PROGRESS toward the target.
        private const float STUCK_RESCUE_WINDOW_SECONDS = 0.8f;
        private const float STUCK_RESCUE_MIN_PROGRESS = 0.3f;
        private const float STUCK_NUDGE_UP_HEIGHT = 0.45f;
        // #782: follow and guard cross the factory through the entrance pair cheapest for the drone
        // and the target; the near door counts as reached within this distance and height.
        private const float FOLLOW_ENTRANCE_REACH_DISTANCE = 1.2f;
        private const float FOLLOW_ENTRANCE_REACH_HEIGHT = 2.5f;
        private const float FOLLOW_ENTRANCE_RESOLVE_INTERVAL = 1f;
        // #782: follow repaths in a row with no complete path and no clear direct line, or a streak
        // this long, end in a teleport rescue. The corner buffer holds one follow NavMesh path.
        private const int FOLLOW_PATH_FAILURE_RESCUE_COUNT = 3;
        private const float FOLLOW_PATH_FAILURE_RESCUE_SECONDS = 2f;
        private const int FOLLOW_NAVMESH_CORNER_BUFFER = 64;
        // #782: a follow corner counts as reached this close, or this close to the segment after it.
        private const float FOLLOW_WAYPOINT_REACH_DISTANCE = 1f;
        private const float FOLLOW_WAYPOINT_SEGMENT_REACH = 0.6f;
        private const float FOLLOW_WAYPOINT_REACH_HEIGHT = 1.5f;
        // #782 A2: a follow path end whose nearest NavMesh hit (within NAVMESH_SAMPLE_RADIUS) lies more
        // than FOLLOW_WAYPOINT_REACH_HEIGHT above or below it (the ground under the ship from the ship's
        // floor) is sampled again within these radii, whose smaller query boxes leave the other level
        // out; the first hit on the end's own level wins, else the nearest stays.
        private const float FOLLOW_LEVEL_SAMPLE_NEAR_RADIUS = 1f;
        private const float FOLLOW_LEVEL_SAMPLE_FAR_RADIUS = 2.5f;
        // #782 A2: an accepted partial follow path whose last corner ends this close to the target
        // flies the gap straight; the collision slide and climb take what is in it.
        private const float FOLLOW_PARTIAL_GAP_FLY_DISTANCE = 3f;
        // #782: a path corner whose flight sphere (radius plus stop-short) touches a wall or door
        // jamb moves away from the inside of its turn, in steps, up to the max offset.
        private const float FOLLOW_CORNER_OFFSET_STEP = 0.2f;
        // #782 A2: was 0.6 m; a corner whose approach or exit segment grazes a jamb moves too.
        private const float FOLLOW_CORNER_MAX_OFFSET = 0.8f;
        // #782: a path segment the flight sphere cannot sweep at hover height (furniture or a
        // machine the NavMesh ignores) gets a detour point beside the obstacle, tried in steps to
        // either side; a follow repath detours its first such segment, a route leg up to four.
        private const float FOLLOW_DETOUR_OFFSET_STEP = 0.5f;
        private const float FOLLOW_DETOUR_MAX_OFFSET = 1.5f;
        private const int FOLLOW_DETOURS_PER_PATH = 1;
        private const int ROUTE_DETOURS_PER_LEG = 4;
        // #782 A2: a blocked step whose hit faces back along its move (the flat normal against the
        // move above the head-on dot: a column the NavMesh path runs through) sidesteps. Offsets run
        // from the min to the max in steps to each side; each must be reached by a sideways sweep and
        // clear a forward probe along the move. An attempt spends at most the cast budget, and only
        // one runs per interval. The drone then flies to the side point and on to the probe's end,
        // each counting as reached within the reach, for at most the hold.
        private const float FOLLOW_SIDESTEP_HEAD_ON_DOT = 0.8f;
        private const float FOLLOW_SIDESTEP_MIN_OFFSET = 0.6f;
        private const float FOLLOW_SIDESTEP_OFFSET_STEP = 0.3f;
        private const float FOLLOW_SIDESTEP_MAX_OFFSET = 1.2f;
        private const float FOLLOW_SIDESTEP_FORWARD_PROBE = 1.5f;
        private const int FOLLOW_SIDESTEP_MAX_CASTS = 6;
        private const float FOLLOW_SIDESTEP_INTERVAL = 0.5f;
        private const float FOLLOW_SIDESTEP_REACH = 0.2f;
        private const float FOLLOW_SIDESTEP_HOLD_SECONDS = 1.5f;
        // #782: a route segment (SEND HOME, pointer) that gains less than this on its
        // end in this long reports blocked, so the route's retry and recover run.
        private const float ROUTE_STALL_SECONDS = 1f;
        private const float ROUTE_STALL_MIN_PROGRESS = 0.3f;
        // #782 A2: a sidestep restarts a segment's stall window only this many times; after that the
        // stall rule runs through further sidesteps.
        private const int ROUTE_STALL_SIDESTEP_RESTARTS = 2;
        // #782: MoveDroneSegment's final step counts its end reached within this of the segment's
        // end; the stall exit never fires inside it.
        private const float ROUTE_SEGMENT_END_TOLERANCE = 0.5f;
        // #782 A2: a SEND HOME that leaves the facility is delivered through the door (its
        // entrance crossing puts the drone at the ship drop) when the leg from the outside door to the
        // ship approach has no complete NavMesh path, or a complete one longer than this.
        private const float ROUTE_SHIP_RELOCATE_PATH_LENGTH = 40f;
        // #782 A2: a SEND HOME blocked farther than this (across the ground) from its drop skips
        // the route retry and goes straight to the ship-drop rescue.
        private const float ROUTE_RETRY_MAX_REMAINING = 20f;
        // #782: a drop point beside the owner stays on the owner's NavMesh side of any wall.
        private const float DROP_OWNER_NAVMESH_SAMPLE_RADIUS = 1.5f;
        // #782: a movement re-snap (ResampleMoveGroundPoint) keeps its XZ; a NavMesh hit farther than
        // the tolerance sideways lends only its height, and wins over a floor more than the gap height below it.
        private const float GROUND_RESAMPLE_XZ_TOLERANCE = 0.75f;
        private const float GROUND_RESAMPLE_GAP_HEIGHT = 1f;
        // #782 A2: a flight this far over its step's ground re-reads the floor straight under it (a
        // ground left on the NavMesh under the ship's deck while the drone flies on the deck).
        private const float FOLLOW_GROUND_DESYNC_HEIGHT = 3f;
        // #782: a follow visual far horizontally from its ground's flight point (an external ground
        // write) is moved there; vertically only past this height (the other side of the factory).
        // Across, the threshold is DroneMovementRules.VisibleStepMaxMeters (ResyncFollowVisual):
        // steady follow keeps the visual within IDLE_SWAY_DRIFT_AMPLITUDE of its ground's XZ.
        private const float FOLLOW_VISUAL_RESYNC_HEIGHT = 20f;
        // #782: a host State keeps this peer's follow side only this long after its own side change.
        private const float FOLLOW_LOCAL_SIDE_KEEP_SECONDS = 4f;
        // #782: the rescue's materialize-in (the drone controller's default); a follow crossing waits it out.
        private const float FOLLOW_RESCUE_MATERIALIZE_SECONDS = 0.9f;
        // A hidden relocation waits this long (seconds) past a rescue's dissolve-out, so the
        // materialize-in the rescue plays next (which a hide would stop part-way) has begun first.
        private const float FOLLOW_RESCUE_DISSOLVE_MARGIN_SECONDS = 0.1f;
        // A straight correction flight or a pilot pose follow this close (metres) to its end has arrived.
        private const float CORRECTION_DONE_METERS = 0.001f;
        // #782 W0: [Y4NGZ.Drone] nav instrument rate limits.
        private const float DRONE_NAV_LOG_REPEAT_SECONDS = 5f;
        private const float DRONE_NAV_LOG_PATH_FAIL_SECONDS = 2f;
        private const float DRONE_NAV_LOG_BLOCKED_SECONDS = 1f;
        private const float DRONE_NAV_LOG_MIN_GAP_SECONDS = 0.25f;
        private const float DRONE_NAV_LOG_SNAP_METERS = 1f;
        private const float NAVMESH_REPATH_INTERVAL = 0.5f;
        private const float NAVMESH_REPATH_TARGET_MOVE_DISTANCE = 2f;
        private const float GROUND_VERTICAL_SMOOTH_SPEED = 3f;
        private const float CARRY_DANGLE_HEIGHT = 0.55f;
        private const float CARRY_FLOOR_CLEARANCE = 0.15f;
        private const float IDLE_SWAY_BOB_AMPLITUDE = 0.05f;
        private const float IDLE_SWAY_BOB_FREQUENCY = 1.2f;
        private const float IDLE_SWAY_DRIFT_AMPLITUDE = 0.08f;
        private const float IDLE_SWAY_DRIFT_FREQUENCY = 0.4f;
        private const float IDLE_SWAY_YAW_SPEED = 1.8f;
        private const float SHIP_DRONE_EDGE_MARGIN = 0.75f;
        // #782 A2: the ship dock tries fixed spots around the owner; a spot's floor comes from a ray
        // this high over the owner's feet and this long, taken only this far below or above the feet.
        // The dock is kept this long while the owner stays within the move and turn limits.
        private const float SHIP_DOCK_FLOOR_PROBE_HEIGHT = 1.2f;
        private const float SHIP_DOCK_FLOOR_PROBE_LENGTH = 2.5f;
        private const float SHIP_DOCK_FLOOR_BELOW = 1f;
        private const float SHIP_DOCK_FLOOR_ABOVE = 0.6f;
        private const float SHIP_DOCK_CACHE_SECONDS = 0.25f;
        // The dock is re-resolved no more often than this, even when the owner has moved or turned
        // past the limits above.
        private const float SHIP_DOCK_MIN_RESOLVE_SECONDS = 0.1f;
        private const float SHIP_DOCK_CACHE_MOVE_DISTANCE = 0.3f;
        private const float SHIP_DOCK_CACHE_TURN_DEGREES = 20f;

        private static readonly Color PointerEnemyColor = new Color(1f, 0.18f, 0.16f, 0.95f);
        private static readonly Color PointerItemColor = new Color(1f, 0.70f, 0.26f, 0.95f);
        private static readonly Color PointerTeammateColor = new Color(0.36f, 1f, 0.52f, 0.95f);
        private static readonly Color PointerRefusedColor = new Color(0.62f, 0.62f, 0.62f, 0.9f);

        private static readonly List<CarriedCourierItem> CarriedItems = new List<CarriedCourierItem>();
        private static readonly Dictionary<ulong, float> DroneThreats = new Dictionary<ulong, float>();
        // F-DRONE-7: only enemies the drone actually attacked (or that a pointer order named) may be
        // pulled off the crew; bare proximity no longer counts.
        private static readonly Dictionary<ulong, float> DroneAttackThreats = new Dictionary<ulong, float>();
        // #806 S8 A4, host only: enemies that noticed the drone without being attacked, by expiry: they saw
        // it (DroneCombatRules.EvaluateSight) or, the eyeless dog, heard its rotor (EvaluateDogHearing).
        // They may be pulled toward it like DroneAttackThreats; CourierDroneApi's attack mark never reads them.
        private static readonly Dictionary<ulong, float> DroneSightThreats = new Dictionary<ulong, float>();
        // #806 S8 A4: enemy types whose first sight mark this round is logged. Cleared in ResetDroneState.
        private static readonly HashSet<Type> DroneSightLoggedEnemyTypes = new HashSet<Type>();
        // #806 S8, host only: enemies the DoAIInterval postfix pulled toward the drone, by GetEnemyKey, with the
        // destination it gave them. Released (handed back) the first interval the pull no longer applies, and
        // all at once on drone death, teardown, parking and every reset (ReleaseAllPulledEnemies).
        private static readonly Dictionary<ulong, PulledEnemy> PulledEnemies = new Dictionary<ulong, PulledEnemy>();
        // #806 S8 F4, host only: the Time.time each enemy, by GetEnemyKey, was found with no complete path to
        // the drone; while DroneCombatRules.IsPullUnreachableCooldownActive it is neither pulled nor marked.
        private static readonly Dictionary<ulong, float> PullUnreachableAtByEnemy = new Dictionary<ulong, float>();
        private static readonly Dictionary<ulong, float> NextDroneHitByEnemy = new Dictionary<ulong, float>();
        // #500 eyeless dog: next time the host may re-aim each dog at the drone.
        private static readonly Dictionary<ulong, float> NextDogEnrageAtByEnemy = new Dictionary<ulong, float>();
        // #500 eyeless dog: the exact drone position the host last enraged each dog toward. While the
        // dog's lastHeardNoisePosition still equals it, the dog's hunt is that enrage.
        private static readonly Dictionary<ulong, Vector3> DogDroneEnrageTargetByEnemy = new Dictionary<ulong, Vector3>();
        // #500: clients already warned about a refused Courier message this session.
        private static readonly HashSet<ulong> RefusedCourierMessageSenders = new HashSet<ulong>();
        // #806 S8: host messages already warned about for an unknown command type or mode this session.
        private static readonly HashSet<string> UnknownCourierValueMessages = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<ulong, GrabbableObject> KnownGrabbableItems = new Dictionary<ulong, GrabbableObject>();
        private static readonly List<Vector3> CachedFollowPath = new List<Vector3>();
        // F-DRONE-9: the pointer raycast runs every frame from PlayerControllerB.Update; a fixed
        // buffer plus RaycastNonAlloc replaces a fresh RaycastHit[] and a Comparison delegate.
        private static readonly RaycastHit[] PointerRaycastHits = new RaycastHit[POINTER_RAYCAST_BUFFER];
        // #500: pointer hits whose name contains "FieldTablet", by Transform instance id, so the
        // per-frame pointer ray stops allocating a name string per hit. Cleared in ResetDroneState.
        private static readonly Dictionary<int, bool> PointerTabletTransformCache = new Dictionary<int, bool>();
        // #500 perf: the pointer ray and its hit processing run at most once per
        // POINTER_RESOLVE_INTERVAL of unscaled time; between runs the reticle shows this target.
        private static PointerTarget _pointerCachedTarget;
        private static float _nextPointerResolveAt;
        // #500 perf: the pointer layer mask, rebuilt only when StartOfRound.Instance changes.
        private static int _pointerRaycastMask;
        private static bool _pointerRaycastMaskValid;
        private static StartOfRound _pointerRaycastMaskRound;
        // #500 perf: the renderer ResolveEnemyCenter reads bounds from, by EnemyAI instance id, so
        // the skinned/mesh renderer walk runs once per enemy. Cleared in ResetDroneState.
        private static readonly Dictionary<int, Renderer> EnemyCenterRenderers = new Dictionary<int, Renderer>();
        // #500 perf: EntranceTeleports for FindMainEntranceRoute, per round. Cleared in ResetDroneState.
        private static EntranceTeleport[] _cachedMainEntrances;
        private static StartOfRound _cachedMainEntranceRound;
        // #500 perf: the carry anchor of the current _droneVisual. Cleared in ClearDroneRendererCache.
        private static GameObject _carryAnchorCacheRoot;
        private static Transform _carryAnchorCache;

        private static float _commandCooldownEnd;
        private static DroneMode _mode = DroneMode.NotSpawned;
        private static GameObject _droneVisual;
        private static Vector3 _droneGroundPosition;
        private static bool _droneIsInside;
        private static bool _isFollowingPlayer;
        private static int _ownerPlayerId = -1;
        // #701 S9: the player GUARD follows and defends; -1 = the owner.
        private static int _guardAnchorPlayerId = -1;
        private static int _guardModeNameAnchorId = -1;
        private static string _guardModeNameSource;
        private static string _guardModeName;
        private static float _nextOwnerReleaseCheckAt;
        // #701 S9: each peer lights its own drone visual in the dark; never synced.
        private static GameObject _autoFlashlightVisual;
        private static bool _autoFlashlightOn;
        private static float _nextAutoFlashlightCheckAt;
        // #701 S9: set once a command leaves this peer with a drone (or is a SUMMON); a peer without
        // one is a late joiner whose first State may create the visual. Cleared in ResetDroneState.
        private static bool _droneCommandSeen;
        // #701 S9: the _routeVersion of the SEND HOME flight this peer runs itself
        // (IsOwnFlightRunning); while it is current a host State leaves its mode, side and position.
        private static int _ownFlightRouteVersion = -1;
        // #806 S8 F6: the _routeVersion of the follow a SUMMON (Spawn or Recall) started, until the drone first
        // settles by its owner (-1); while it is current the drone still flies that order and its rotor is
        // heard (IsSummonFlightActive, DroneCombatRules.RotorAudible).
        private static int _summonFlightRouteVersion = -1;
        // This round's movement counters (largest visible correction, hidden relocations, stuck
        // rescues, States received, State corrections by kind); logged at Debug and reset at round end, reset at round start.
        private static DroneMovementRules.MovementCounters _movementCounters;
        // Host only: the ground in the last State this host sent (BroadcastDroneState), if it
        // sent one since the last reset; the follow frame's SendFollowLeaveState measures from it.
        private static Vector3 _lastSentStateGround;
        private static bool _hasSentState;
        // ApplyCommand is running (set and restored around it); a follow frame it runs at once
        // never sends State before the command's own BroadcastCommand.
        private static bool _applyingCommand;
        // #701 S9: DroneRules.StateSnapshot wire buffers, reused for every State send and receive.
        private static readonly byte[] SnapshotSendBuffer = new byte[DroneRules.SnapshotByteSize];
        private static readonly byte[] SnapshotReceiveBuffer = new byte[DroneRules.SnapshotByteSize];
        private static int _routeVersion;
        private static int _droneHealth = DRONE_MAX_HEALTH;
        private static bool _droneDestroyedThisRound;
        private static int _ownerCourierTier;
        private static float _nextEnemyScanAt;
        private static int _lastEnemyScanFrame = -1;
        // Manual (pilot) flame cooldown; the damage burst has its own gate.
        private static float _nextFlameAt;
        private static float _combatLandedUntil;
        // #701: one damage-triggered flame burst per DroneCombatRules.BurstCooldownSeconds, and the gun's cadence.
        private static readonly DroneCombatRules.CooldownGate _burstGate = new DroneCombatRules.CooldownGate();
        private static readonly DroneCombatRules.CooldownGate _gunGate = new DroneCombatRules.CooldownGate();
        // #806 S8 A4, host only: which of the DroneCombatRules.SightSlots scan phases runs now.
        private static int _sightScanTick;
        // #806 S8 A5, host only: rotor and gun noise gates, the rotor's same-spot count, where it last
        // sounded (zero: not yet this deployment) and whether this deployment's first rotor noise was logged.
        private static readonly DroneCombatRules.CooldownGate _rotorNoiseGate = new DroneCombatRules.CooldownGate();
        private static readonly DroneCombatRules.CooldownGate _gunNoiseGate = new DroneCombatRules.CooldownGate();
        private static int _rotorNoiseRepeat;
        private static Vector3 _rotorNoiseLastPosition;
        private static bool _rotorNoiseLogged;
        // #701, host only: enemy swings at the drone that started and have not landed or expired yet.
        private static readonly List<PendingDroneSwing> PendingDroneSwings = new List<PendingDroneSwing>();
        // #701 gun presentation, every peer: one reused tracer and shot source, and the vanilla shotgun clip.
        // The tracer is warm yellow, never the drone UI's cyan.
        private static readonly Color GunTracerColor = new Color(1f, 0.8f, 0.36f, 1f);
        private static GameObject _gunFxObject;
        private static LineRenderer _gunTracer;
        private static AudioSource _gunShotSource;
        private static Material _gunTracerMaterial;
        private static float _gunTracerHideAt;
        private static AudioClip _gunShotClip;
        private static UnityEngine.Audio.AudioMixerGroup _gunShotMixerGroup;
        private static bool _gunShotClipResolved;
        // #701 perf: the gun muzzle of the current _droneVisual (null when it has none). Cleared in ClearDroneRendererCache.
        private static GameObject _gunMuzzleCacheRoot;
        private static Transform _gunMuzzleCache;
        private static bool _followSettled;
        private static Vector3 _cachedFollowPathTarget;
        private static float _nextFollowRepathAt;
        private static bool _lastRouteMoveBlocked;
        private static float _nextCollisionRepathAt;
        private static Vector3 _followSmoothVelocity;
        private static float _nextHoverProbeAt;
        private static float _dynamicHoverHeight = VISUAL_FLIGHT_HEIGHT;
        private static Vector3 _stuckWindowStartGround;
        private static float _stuckWindowStartAt;
        private static bool _stuckRepathIssued;
        private static bool _stuckRescueActive;
        private static GameObject _manualPlayerRendererCacheRoot;
        private static Renderer[] _manualPlayerRendererCache;
        private static GameObject _droneRendererCacheRoot;
        private static Renderer[] _droneRendererCache;
        private static bool _manualControlActive;
        private static bool _manualControlCameraActivated;
        private static int _manualControlPlayerId = -1;
        private static DroneMode _manualPreviousMode = DroneMode.NotSpawned;
        private static GameObject _manualCameraObject;
        private static Camera _manualCamera;
        private static bool _restoreMoveInput;
        private static bool _restoreLookInput;
        private static bool _restoreInteractInput;
        private static bool _restoreGameplayCameraEnabled;
        private static bool _manualSavedInputState;
        private static bool _manualSavedPresentationState;
        private static readonly List<RendererPresentationState> ManualRendererStates = new List<RendererPresentationState>();
        private static bool _restoreBodyModelEnabled;
        private static bool _restoreBodyModelLod1Enabled;
        private static bool _restoreBodyModelLod2Enabled;
        private static bool _restoreBodyModelArmsEnabled;
        private static UnityEngine.Rendering.ShadowCastingMode _restoreBodyShadowMode;
        private static UnityEngine.Rendering.ShadowCastingMode _restoreBodyLod1ShadowMode;
        private static UnityEngine.Rendering.ShadowCastingMode _restoreBodyLod2ShadowMode;
        private static bool _restoreLocalArmsMatchCamera;
        private static bool _restoreAnimatorGrab;
        private static bool _restoreAnimatorGrabValidated;
        private static bool _manualSavedAnimatorFlags;
        private static float _manualDroneStartupUntil;
        private static float _manualYaw;
        private static float _manualPitch;
        private static float _manualNextPoseSyncAt;
        private static float _manualPickupLockedUntil;
        private static bool _magnetPickupActive;
        private static float _nextPointerCommandAt;
        private static float _nextDroneAttackWarningAt;
        private static ulong _priorityTargetId;
        private static float _priorityTargetExpiresAt;
        private static float _priorityTargetUnreachableSince;
        private static DroneMode _pointerPreviousMode = DroneMode.NotSpawned;
        private static float _retreatUntil;
        private static int _lastManualWatchdogFrame = -1;
        private static float _lastManualPoseAt;
        // The latest pilot pose this peer shows (not its own pilot's), its ground and side; while
        // _pilotPoseFollowing the copy flies toward it each frame (TickPilotPoseFollowOncePerFrame), closing the
        // gap it had when the pose arrived within one pose interval.
        private static Vector3 _pilotPoseTarget;
        private static Vector3 _pilotPoseGround;
        private static bool _pilotPoseInside;
        private static float _pilotPoseGapAtReceipt;
        private static bool _pilotPoseFollowing;
        private static int _lastPilotPoseFollowFrame = -1;
        private static AudioListener _manualAudioListener;
        private static AudioListener _savedAudioListener;
        private static bool _savedAudioListenerEnabled;
        private static float _droneForwardExtent = -1f;
        private static float _nextCarriedGroundProbeAt;
        private static float _carriedGroundY;
        private static bool _carriedGroundValid;
        private static float _nextPointerLabelRefreshAt;
        // #806: the rebind-aware key label and the "[KEY]" line the world reticle shows above the bracket.
        private static string _pointerKeyLabel;
        private static string _pointerKeyLine;
        private static string _pointerKeyLineFromKey;
        // #701 S9: the last pointer decision and the inputs it was classified from, so a steady aim
        // reuses it instead of composing its tip again every resolve.
        private static bool _pointerDecisionValid;
        private static DroneRules.PointerDecision _pointerDecision;
        private static DroneRules.PointerTargetKind _pointerDecisionKind;
        private static string _pointerDecisionName;
        private static bool _pointerDecisionScrapFits;
        private static bool _pointerDecisionBusy;
        private static int _pointerDecisionTier;

        // Per-round reset, dispatched by RoundLifecycle.RoundStarted.
        internal static void OnRoundStarted()
        {
            _commandCooldownEnd = 0f;
            StopManualControl(resumeDrone: false, notifyOwner: false);
            ResetDroneHealthForRound();
            ResetDroneState(destroyVisual: true);
            // A round counts its own movement.
            _movementCounters = default;
        }

        internal static void OnEndOfGame()
        {
            StopManualControl(resumeDrone: false, notifyOwner: false);
            // The round's movement counters, written even when nothing counted, then a fresh count.
            LogAndResetMovementCounters(writeWhenEmpty: true);
            ResetDroneState(destroyVisual: true);
        }

        internal static void OnDisconnected()
        {
            StopManualControl(resumeDrone: false, notifyOwner: false);
            UnsubscribeNetworkLifecycleCallbacks();
            RefusedCourierMessageSenders.Clear();
            UnknownCourierValueMessages.Clear();
            // Drone, owner, tier, anchor, gates, swings, the late-join flag and the pointer
            // prompt belong to the session; none of these touch NetworkManager or StartOfRound.
            ResetDroneHealthForRound();
            // A disconnect writes the counters only when something counted since the round end.
            LogAndResetMovementCounters(writeWhenEmpty: false);
            ResetDroneState(destroyVisual: true);
            FieldTabletScreenRuntime.SetDronePointerReticle(false, Color.clear);
        }

        [HarmonyPatch(typeof(PlayerControllerB), "Update")]
        [HarmonyPostfix]
        private static void PostPlayerUpdate(PlayerControllerB __instance)
        {
            UpdateEnemyDroneAggroScanOncePerFrame();
            TickManualControlWatchdogOncePerFrame();
            TickPilotPoseFollowOncePerFrame();
            TickOwnerReleaseCheck();
            UpdateAutoFlashlight();

            if (!LocalPlayerCheck.IsLocal(__instance))
                return;

            UpdatePointerTargeting(__instance);

            if (_manualControlActive)
                TickManualControl(__instance);
        }


        // #701 S9: CourierDroneApi is the only UI entry point; these three back it.
        internal static CourierDroneStatus GetApiStatus()
        {
            PlayerControllerB local = ResolveLocalPlayer();
            int rank = Mathf.Clamp(CourierDroneUpgrade.GetTier(), 0, 3);
            PlayerControllerB owner = _ownerPlayerId >= 0 ? ResolvePlayer(_ownerPlayerId) : null;
            string ownerName = owner != null && owner.playerUsername != null ? owner.playerUsername : string.Empty;
            float cargoLb = GetCarriedCargoWeightPounds();
            return new CourierDroneStatus(
                unlocked: rank >= 1,
                rank: rank,
                deployed: _droneVisual != null && !_droneDestroyedThisRound,
                destroyed: _droneDestroyedThisRound,
                ownerSlot: _ownerPlayerId,
                ownerName: ownerName,
                busyForLocal: IsDroneBusyForLocal(local),
                modeName: GetDroneModeName(),
                statusText: GetDroneStatusText(),
                health: _droneHealth,
                maxHealth: DRONE_MAX_HEALTH,
                healthNormalized: _droneDestroyedThisRound ? 0f : Mathf.Clamp01(_droneHealth / (float)DRONE_MAX_HEALTH),
                cargoLb: cargoLb,
                cargoCapLb: CourierDroneUpgrade.MAX_CARGO_WEIGHT_LB,
                cargoNormalized: Mathf.Clamp01(cargoLb / CourierDroneUpgrade.MAX_CARGO_WEIGHT_LB),
                cargoCount: CarriedItems.Count,
                inside: _droneIsInside,
                position: _droneVisual != null ? _droneVisual.transform.position : Vector3.zero);
        }

        internal static int GetApiCommandRows(CourierDroneCommandRow[] rows)
        {
            if (rows == null || rows.Length == 0)
                return 0;

            // #806 S8: two rows (DroneRules.FillCommandRows, pinned by CourierDroneChecks): SUMMON
            // whenever it would act, else SEND HOME; PILOT always, PILOT LOCKED below rank 3.
            return DroneRules.FillCommandRows(ReadTabletGate(ResolveLocalPlayer()), rows);
        }

        internal static bool ExecuteApiCommand(CourierDroneCommand command)
        {
            return TryExecuteTabletCommand(ResolveLocalPlayer(), command);
        }

        /// <summary>#806 S8: the local player's tablet gate inputs, read once for DroneRules.</summary>
        private static DroneRules.TabletGate ReadTabletGate(PlayerControllerB player)
        {
            return new DroneRules.TabletGate(
                mode: _droneVisual == null ? DroneMode.NotSpawned : _mode,
                hasTeammateAnchor: _guardAnchorPlayerId >= 0,
                rank: CourierDroneUpgrade.GetTier(),
                unlocked: CourierDroneUpgrade.IsUnlocked(),
                busyForLocal: IsDroneBusyForLocal(player),
                playerUsable: player != null && CanUse(player),
                destroyed: _droneDestroyedThisRound,
                cooldownSeconds: _commandCooldownEnd - Time.time,
                magnetActive: _magnetPickupActive,
                manualPickupLocked: Time.time < _manualPickupLockedUntil);
        }

        private static PlayerControllerB ResolveLocalPlayer()
        {
            return GameNetworkManager.Instance?.localPlayerController
                ?? StartOfRound.Instance?.localPlayerController;
        }

        private static bool IsDroneBusyForLocal(PlayerControllerB local)
        {
            return local != null && DroneRules.IsBusyFor(_ownerPlayerId, (int)local.playerClientId);
        }

        private static string GetDroneModeName()
        {
            if (_droneDestroyedThisRound)
                return "DESTROYED";

            DroneMode effectiveMode = _droneVisual == null ? DroneMode.NotSpawned : _mode;
            switch (effectiveMode)
            {
                case DroneMode.NotSpawned:
                    return "OFFLINE";
                case DroneMode.IdleAtPlayer:
                    return "IDLE";
                case DroneMode.GuardingPlayer:
                    return GetGuardModeName();
                case DroneMode.ReturningToShip:
                    return "RETURNING TO SHIP";
                case DroneMode.ParkedAtShip:
                    return "PARKED";
                case DroneMode.ManualControl:
                    return "PILOT LINK";
                case DroneMode.PointerAttack:
                    return "POINTER ATTACK";
                case DroneMode.PointerFetch:
                    return "POINTER FETCH";
                default:
                    return "READY";
            }
        }

        /// <summary>
        /// "GUARD &lt;NAME&gt;" while guarding a teammate. #806 S8: this build never guards without a
        /// teammate anchor, but a pre-S8 host's GUARD ME State (mode 2, anchor -1) still reaches a
        /// client through OnReceiveState; it reads as IDLE. The name is composed again only when the
        /// anchor or its username changes.
        /// </summary>
        private static string GetGuardModeName()
        {
            if (_guardAnchorPlayerId < 0)
                return "IDLE";

            PlayerControllerB anchor = ResolvePlayer(_guardAnchorPlayerId);
            string name = anchor != null ? anchor.playerUsername : null;
            if (_guardModeName == null
                || _guardModeNameAnchorId != _guardAnchorPlayerId
                || !ReferenceEquals(_guardModeNameSource, name))
            {
                _guardModeNameAnchorId = _guardAnchorPlayerId;
                _guardModeNameSource = name;
                _guardModeName = DroneRules.GuardLabel(name);
            }

            return _guardModeName;
        }

        private static string FormatCargoWeight(float pounds)
        {
            return $"{Mathf.RoundToInt(pounds)}/{Mathf.RoundToInt(CourierDroneUpgrade.MAX_CARGO_WEIGHT_LB)} lb";
        }

        private static float GetItemWeightPounds(GrabbableObject item)
        {
            if (item == null || item.itemProperties == null)
                return 0f;

            return DroneRules.ItemPounds(item.itemProperties.weight);
        }

        private static float GetCarriedCargoWeightPounds()
        {
            float total = 0f;
            for (int i = 0; i < CarriedItems.Count; i++)
                total += GetItemWeightPounds(CarriedItems[i].Item);

            return total;
        }

        private static bool WouldExceedCargoWeight(GrabbableObject item, float existingWeightLb)
        {
            return DroneRules.WouldExceedCargo(existingWeightLb, GetItemWeightPounds(item), CourierDroneUpgrade.MAX_CARGO_WEIGHT_LB);
        }

        private static bool IsCargoWeightFull()
        {
            return GetCarriedCargoWeightPounds() >= CourierDroneUpgrade.MAX_CARGO_WEIGHT_LB - 0.01f;
        }

        private static string GetDroneStatusText()
        {
            if (_droneDestroyedThisRound)
                return "DESTROYED";

            DroneMode effectiveMode = _droneVisual == null ? DroneMode.NotSpawned : _mode;
            switch (effectiveMode)
            {
                case DroneMode.NotSpawned:
                    return "OFFLINE";
                case DroneMode.IdleAtPlayer:
                case DroneMode.GuardingPlayer:
                    // #806 S8: only a teammate guard reads GUARDING; anything else follows the owner.
                    if (effectiveMode == DroneMode.GuardingPlayer && _guardAnchorPlayerId >= 0)
                        return "GUARDING";
                    if (CarriedItems.Count > 0)
                        return "HOLDING";
                    return _isFollowingPlayer ? "FOLLOWING" : "WAITING";
                case DroneMode.ReturningToShip:
                    return "RETURNING TO SHIP";
                case DroneMode.ParkedAtShip:
                    return "PARKED AT SHIP";
                case DroneMode.ManualControl:
                    return _manualControlCameraActivated ? "MANUAL" : "LINKING";
                case DroneMode.PointerAttack:
                    return "ENGAGING";
                case DroneMode.PointerFetch:
                    return "FETCHING";
                default:
                    return "READY";
            }
        }

        internal static bool IsLocalPilotModeActive => _manualControlActive;

        internal static void StopLocalPilotMode(bool notifyOwner)
        {
            StopManualControl(resumeDrone: true, notifyOwner: notifyOwner);
        }

        private static bool TryExecuteTabletCommand(PlayerControllerB player, CourierDroneCommand command)
        {
            string refusal = DroneRules.CommandRefusal(command, ReadTabletGate(player));
            if (refusal != null)
            {
                if (player != null)
                    DisplayOwnerTip((int)player.playerClientId, refusal, isWarning: true);
                return false;
            }

            // The host and an offline game run the order through the host gate with the local tier.
            CourierCommandType commandType = ToCourierCommandType(command);
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsClient || network.IsServer)
                return TryApplyHostCommand(player, CourierDroneUpgrade.GetTier(), commandType);

            SendRequest(commandType);
            return true;
        }

        private static CourierCommandType ToCourierCommandType(CourierDroneCommand command)
        {
            switch (command)
            {
                case CourierDroneCommand.Summon:
                    return CourierCommandType.Spawn;
                case CourierDroneCommand.SendHome:
                    return CourierCommandType.SendHome;
                case CourierDroneCommand.Pilot:
                    return CourierCommandType.Pilot;
                default:
                    return CourierCommandType.None;
            }
        }


        private static void HandleManualDroneActions(PlayerControllerB player)
        {
            Gui.IngameKeybinds keybinds = Gui.Plugin.Keybinds;
            if (Gui.UpgradeInput.WasPressed(keybinds?.DronePilotFlame))
                TryRequestManualFire(player, ManualFireKind.Flame, ResolveManualFlameAim());
            if (Gui.UpgradeInput.WasPressed(keybinds?.DronePilotLift))
                TryManualPickup(player);
        }

        private static void TryRequestManualFire(PlayerControllerB player, ManualFireKind fireKind, Vector3 aim)
        {
            if (player == null || !_manualControlActive)
                return;

            // #782: the host refuses a flame below Courier rank 3; the legend says so, nothing is sent.
            int tier = CourierDroneUpgrade.GetTier();
            if (tier < 3)
                return;

            // The host's own pilot passes the same gate a client's request does, with its local tier.
            int playerId = (int)player.playerClientId;
            if (IsManualFireHandledLocally())
            {
                if (!HandleManualFireRequest(playerId, tier, fireKind, aim))
                    NoteManualFlameRefused(playerId);
                return;
            }

            SendManualFireRequest(fireKind, aim);
            NoteManualFlameRequestSent();
        }

        // #701: the pilot flame fires along the pilot's view.
        private static Vector3 ResolveManualFlameAim()
        {
            Camera camera = _manualCamera != null ? _manualCamera : Camera.main;
            if (camera != null)
                return camera.transform.forward;

            return _droneVisual != null ? _droneVisual.transform.forward : Vector3.zero;
        }

        private static void TryManualPickup(PlayerControllerB player)
        {
            if (_droneVisual == null || Time.time < _manualPickupLockedUntil)
                return;
            if (IsCargoWeightFull())
            {
                DisplayOwnerTip(_manualControlPlayerId, "Cargo weight full.", isWarning: true);
                return;
            }

            GrabbableObject item = FindManualPickupTarget();
            if (item == null)
            {
                DisplayOwnerTip(_manualControlPlayerId, "No scrap close enough to lift.", isWarning: true);
                return;
            }
            if (WouldExceedCargoWeight(item, GetCarriedCargoWeightPounds()))
            {
                DisplayOwnerTip(_manualControlPlayerId, DroneRules.CargoRefusalText(CourierDroneUpgrade.MAX_CARGO_WEIGHT_LB), isWarning: true);
                return;
            }

            CourierItemMove move = new CourierItemMove(
                item.NetworkObjectId,
                item.transform.position,
                FindShipDropPosition(player),
                ItemCountsAsInside(item));
            _manualPickupLockedUntil = Time.time + MANUAL_PICKUP_LOCK_SECONDS;
            StartCoroutineOnAvailableHost(MagnetPickUpScrap(move, move.PickupIsInFactory, item, _routeVersion));
            BroadcastManualPickup(move);
        }

        private static GrabbableObject FindManualPickupTarget()
        {
            if (_droneVisual == null)
                return null;

            Vector3 dronePosition = _droneVisual.transform.position;
            Vector3 cameraPosition = _manualCamera != null ? _manualCamera.transform.position : dronePosition;
            Vector3 cameraForward = _manualCamera != null ? _manualCamera.transform.forward : _droneVisual.transform.forward;
            float radiusSqr = MANUAL_PICKUP_RADIUS * MANUAL_PICKUP_RADIUS;
            GrabbableObject[] items = ScanGrabbableObjectsForCommandOrSweep();
            GrabbableObject best = null;
            float bestScore = float.MaxValue;

            for (int i = 0; i < items.Length; i++)
            {
                GrabbableObject item = items[i];
                if (!IsManualPickupEligible(item, dronePosition, radiusSqr))
                    continue;

                float score = ScoreManualPickupCandidate(item, dronePosition, cameraPosition, cameraForward);
                if (score >= bestScore)
                    continue;

                bestScore = score;
                best = item;
            }

            return best;
        }

        /// <summary>
        /// #782: how good a Lift target an eligible item is (lower is better): its distance from the
        /// drone plus 0.035 per degree off the pilot's view, and 8 more when it is behind the view
        /// (over 82 degrees). One expression for Lift and the HUD's lift cue, so the cue names the
        /// item Lift would take.
        /// </summary>
        private static float ScoreManualPickupCandidate(GrabbableObject item, Vector3 dronePosition, Vector3 cameraPosition, Vector3 cameraForward)
        {
            Vector3 itemCenter = item.transform.position + Vector3.up * 0.2f;
            Vector3 toItem = itemCenter - cameraPosition;
            float angle = Vector3.Angle(cameraForward, toItem);
            float distance = Vector3.Distance(dronePosition, item.transform.position);
            float score = distance + angle * 0.035f;
            if (angle > 82f)
                score += 8f;
            return score;
        }

        private static bool IsManualPickupEligible(GrabbableObject item, Vector3 dronePosition, float radiusSqr)
        {
            return item != null
                && item.itemProperties != null
                && item.itemProperties.isScrap
                && !item.isHeld
                && !item.isPocketed
                && !item.isHeldByEnemy
                && !item.isInShipRoom
                && item.grabbable
                && !TokenCoins.TokenCoin.Is(item)
                && !IsAlreadyCarried(item.NetworkObjectId)
                && (item.transform.position - dronePosition).sqrMagnitude <= radiusSqr
                && ItemCountsAsInside(item) == _droneIsInside;
        }

        private static void StopManualControl(bool resumeDrone, bool notifyOwner)
        {
            bool wasActive = _manualControlActive;
            int playerId = _manualControlPlayerId;
            if (!wasActive && _manualCameraObject == null)
                return;

            // #782: IsLocalInputCaptured reads _manualControlActive, so the link state is cleared
            // in a finally; a throwing restore must not leave every gameplay input captured. The
            // input/camera restore sits in its own finally, ahead of the clear it reads from, so a
            // throwing presentation or audio restore cannot leave move/look/interact locked.
            try
            {
                try
                {
                    FieldOperationsTabletPatch.TrySetPilotActionReadyHold(false);
                    DestroyManualHud();
                    RestoreManualPlayerPresentation();
                    RestoreAudioListener();
                }
                finally
                {
                    RestorePlayerInputAndCamera();
                }
            }
            finally
            {
                if (_manualCameraObject != null)
                {
                    UnityEngine.Object.Destroy(_manualCameraObject);
                    _manualCameraObject = null;
                    _manualCamera = null;
                }

                _manualControlActive = false;
                _manualControlCameraActivated = false;
                _manualControlPlayerId = -1;
                _manualDroneStartupUntil = 0f;
                _manualNextPoseSyncAt = 0f;
                _manualPickupLockedUntil = 0f;
                _manualSavedInputState = false;
                _manualSavedPresentationState = false;
            }

            if (wasActive)
                BroadcastManualPose(active: false);

            if (resumeDrone && _droneVisual != null && !_droneDestroyedThisRound && _mode == DroneMode.ManualControl)
            {
                // #806 S8: PILOT's order cleared any guard anchor, so a link always hands back to IDLE
                // with the owner, a drone that was parked at the ship included.
                _mode = DroneRules.ResumeModeAfter(_manualPreviousMode, _guardAnchorPlayerId >= 0);
                int version = ++_routeVersion;
                if (_mode == DroneMode.GuardingPlayer)
                    StartCoroutineOnAvailableHost(GuardFollowRoutine(version));
                else
                    StartIdleFollow(version);
            }

            if (notifyOwner && wasActive)
                DisplayOwnerTip(playerId, "Tablet control closed.", isWarning: false);
        }

        private static void RestorePlayerInputAndCamera()
        {
            PlayerControllerB player = ResolvePlayer(_manualControlPlayerId)
                ?? GameNetworkManager.Instance?.localPlayerController
                ?? StartOfRound.Instance?.localPlayerController;
            if (player == null)
                return;

            player.disableMoveInput = _restoreMoveInput;
            player.disableLookInput = _restoreLookInput;
            player.disableInteract = _restoreInteractInput;
            // A sprint toggle must not carry out of the link.
            player.inputHoldingSprint = false;
            // A player who died mid-link keeps vanilla's death camera: Update disables the dead
            // player's gameplayCamera once (under isCameraDisabled) and never again, so enabling
            // it here would leave it rendering alongside the spectate camera.
            if (player.gameplayCamera != null && !player.isPlayerDead)
                player.gameplayCamera.enabled = _restoreGameplayCameraEnabled;
        }

        private static CourierCommand BuildCommand(PlayerControllerB player, CourierCommandType commandType, int courierTierOverride = -1)
        {
            if (_droneDestroyedThisRound)
                return null;

            CourierCommand command = BuildCommandContext(player, courierTierOverride);
            if (command == null)
                return null;

            DroneMode effectiveMode = _droneVisual == null ? DroneMode.NotSpawned : _mode;
            switch (commandType)
            {
                case CourierCommandType.Spawn:
                    // #806 S8: SUMMON spawns with no drone out and recalls one heading home, parked at
                    // the ship or guarding a teammate (DroneRules.SummonCommandFor).
                    command.Type = DroneRules.SummonCommandFor(effectiveMode, _guardAnchorPlayerId >= 0);
                    if (command.Type == CourierCommandType.Recall)
                    {
                        command.DroneStartPosition = CurrentDroneGroundPositionOr(FindDroneStartPosition(player));
                        break;
                    }

                    command.DroneStartPosition = FindDroneStartPosition(player);
                    if (command.DroneStartPosition == Vector3.zero)
                        command.Type = CourierCommandType.None;
                    break;

                case CourierCommandType.SendHome:
                    command.Type = DroneRules.SendHomeRefusal(effectiveMode, _magnetPickupActive) == null
                        ? CourierCommandType.SendHome
                        : CourierCommandType.None;
                    command.DroneStartPosition = CurrentDroneGroundPositionOr(command.EntrancePosition);
                    break;

                case CourierCommandType.Pilot:
                    command.Type = command.CourierTier >= 3
                        && DroneRules.PilotRefusal(effectiveMode, _magnetPickupActive || Time.time < _manualPickupLockedUntil) == null
                            ? CourierCommandType.Pilot
                            : CourierCommandType.None;
                    command.DroneStartPosition = CurrentDroneGroundPositionOr(FindDroneStartPosition(player));
                    break;

                default:
                    command.Type = CourierCommandType.None;
                    break;
            }

            return command;
        }

        private static CourierCommand BuildCommandContext(PlayerControllerB player, int courierTierOverride = -1)
        {
            if (player == null)
                return null;

            return BuildCommandContext(
                (int)player.playerClientId,
                courierTierOverride >= 0 ? Mathf.Clamp(courierTierOverride, 0, 3) : CourierDroneUpgrade.GetTier(),
                player.isInsideFactory,
                FindShipDropPosition(player));
        }

        private static CourierCommand BuildCommandContext(int playerId, int courierTier, bool playerWasInside, Vector3 shipDropPosition)
        {
            MainEntranceRoute entrance = FindMainEntranceRoute();
            CourierCommand command = new CourierCommand
            {
                CourierTier = courierTier,
                PlayerId = playerId,
                PlayerWasInside = playerWasInside,
                DropIsInShip = true,
                DropIsInFactory = false,
                DropPosition = shipDropPosition,
                OutsideEntrancePosition = entrance.OutsidePosition,
                InsideEntrancePosition = entrance.InsidePosition
            };
            command.EntrancePosition = command.PlayerWasInside
                ? FirstNonZero(command.InsideEntrancePosition, command.OutsideEntrancePosition)
                : FirstNonZero(command.OutsideEntrancePosition, command.InsideEntrancePosition);
            return command;
        }

        /// <summary>
        /// #701 S9: the host's own SEND HOME for a drone whose owner was released. PlayerId -1
        /// keeps it ownerless on every peer, and it parks ownerless at the ship.
        /// </summary>
        private static CourierCommand BuildReleaseReturnCommand()
        {
            CourierCommand command = BuildCommandContext(DroneRules.NoOwner, 0, _droneIsInside, FindShipDropPosition(null));
            command.Type = CourierCommandType.SendHome;
            command.DroneStartPosition = CurrentDroneGroundPositionOr(command.EntrancePosition);
            return command;
        }

        private static bool HandlePointerCommand(int playerId, int courierTier, CourierCommandType commandType, NetworkObjectReference targetReference)
        {
            if (!IsServerAuthority())
                return false;

            PlayerControllerB player = ResolvePlayer(playerId);
            // #701 S9: a dead or uncontrolled sender (a spectator) never commands the drone.
            if (!IsLiveControlledPlayer(player)
                || !CanServerAcceptPointerCommand(player)
                || !PassesHostCommandGate(playerId, courierTier, commandType))
                return false;

            switch (commandType)
            {
                case CourierCommandType.PointerAttack:
                    if (!TryResolvePointerAttackTarget(targetReference, out EnemyAI enemy))
                        return false;

                    StartPointerAttack(player, enemy, courierTier);
                    return true;

                case CourierCommandType.PointerFetch:
                    if (!TryResolvePointerFetchTarget(targetReference, out GrabbableObject item))
                        return false;

                    StartPointerFetch(player, item, courierTier);
                    return true;

                case CourierCommandType.PointerGuard:
                    // #806 S8: a guard needs a teammate anchor; the sender is never one.
                    if (!TryResolvePointerGuardTarget(targetReference, out PlayerControllerB teammate) || teammate == player)
                        return false;

                    StartPointerGuard(player, teammate, courierTier);
                    return true;
            }

            return false;
        }

        // The requester's tier and ownership are checked by PassesHostCommandGate.
        private static bool CanServerAcceptPointerCommand(PlayerControllerB player)
        {
            return _droneVisual != null
                && !_droneDestroyedThisRound
                && _mode != DroneMode.NotSpawned
                && _mode != DroneMode.ManualControl
                && !_manualControlActive
                && CanUsePointer(player);
        }

        private static bool TryResolvePointerAttackTarget(NetworkObjectReference targetReference, out EnemyAI enemy)
        {
            enemy = null;
            if (!TryResolveNetworkObjectReference(targetReference, out NetworkObject targetObject))
                return false;

            enemy = targetObject.GetComponent<EnemyAI>();
            if (enemy == null)
                enemy = targetObject.GetComponentInChildren<EnemyAI>();
            if (enemy == null)
                enemy = targetObject.GetComponentInParent<EnemyAI>();
            if (enemy == null)
            {
                EnemyAICollisionDetect detect = targetObject.GetComponentInChildren<EnemyAICollisionDetect>();
                if (detect != null)
                    enemy = detect.mainScript;
            }

            return enemy != null && !enemy.isEnemyDead && EnemySharesDroneSpace(enemy);
        }

        private static bool TryResolvePointerFetchTarget(NetworkObjectReference targetReference, out GrabbableObject item)
        {
            item = null;
            if (!TryResolveNetworkObjectReference(targetReference, out NetworkObject targetObject))
                return false;

            item = targetObject.GetComponent<GrabbableObject>();
            if (item == null)
                item = targetObject.GetComponentInChildren<GrabbableObject>();
            if (item == null)
                item = targetObject.GetComponentInParent<GrabbableObject>();

            return IsPointerFetchEligible(item);
        }

        private static bool TryResolveNetworkObjectReference(NetworkObjectReference targetReference, out NetworkObject targetObject)
        {
            targetObject = null;
            NetworkObjectReference reference = targetReference;
            return reference.TryGet(out targetObject, NetworkManager.Singleton) && targetObject != null;
        }

        // #701 S9: GUARD <NAME> targets another live, controlled player.
        private static bool TryResolvePointerGuardTarget(NetworkObjectReference targetReference, out PlayerControllerB teammate)
        {
            teammate = null;
            if (!TryResolveNetworkObjectReference(targetReference, out NetworkObject targetObject))
                return false;

            teammate = targetObject.GetComponent<PlayerControllerB>();
            if (teammate == null)
                teammate = targetObject.GetComponentInParent<PlayerControllerB>();

            return IsLiveControlledPlayer(teammate);
        }

        private static void StartPointerAttack(PlayerControllerB player, EnemyAI enemy, int courierTier)
        {
            if (player == null || enemy == null)
                return;

            PreparePointerCommandMode(player, courierTier, DroneMode.PointerAttack);
            _priorityTargetId = enemy.NetworkObject != null ? enemy.NetworkObjectId : GetEnemyKey(enemy);
            _priorityTargetExpiresAt = Time.time + POINTER_PRIORITY_SECONDS;
            _priorityTargetUnreachableSince = 0f;
            MarkDroneThreat(enemy, POINTER_PRIORITY_SECONDS, attackedByDrone: true);
            CourierDroneRuntimeAssets.PlaySendToEntranceSound(_droneVisual);
            StartCoroutineOnAvailableHost(PointerAttackRoutine(_priorityTargetId, _routeVersion));
            BroadcastDroneState();
        }

        private static void StartPointerFetch(PlayerControllerB player, GrabbableObject item, int courierTier)
        {
            if (player == null || item == null)
                return;

            PreparePointerCommandMode(player, courierTier, DroneMode.PointerFetch);
            CourierDroneRuntimeAssets.PlaySendToEntranceSound(_droneVisual);
            StartCoroutineOnAvailableHost(PointerFetchRoutine(item.NetworkObjectId, (int)player.playerClientId, _routeVersion));
            BroadcastDroneState();
        }

        private static void StartPointerGuard(PlayerControllerB player, PlayerControllerB teammate, int courierTier)
        {
            if (player == null || teammate == null || _droneVisual == null)
                return;

            ClearPointerTargetState();
            SetDroneOwner((int)player.playerClientId, courierTier);
            SetGuardAnchor((int)teammate.playerClientId);
            BeginGuardFollow();
            CourierDroneRuntimeAssets.PlaySendToEntranceSound(_droneVisual);
            BroadcastDroneState();
        }

        private static void PreparePointerCommandMode(PlayerControllerB player, int courierTier, DroneMode mode)
        {
            StopManualControl(resumeDrone: false, notifyOwner: false);
            // ResumePointerPreviousMode maps this back through DroneRules.ResumeModeAfter.
            if (_mode != DroneMode.PointerAttack && _mode != DroneMode.PointerFetch)
                _pointerPreviousMode = _mode;

            SetDroneOwner((int)player.playerClientId, courierTier);
            _mode = mode;
            _isFollowingPlayer = false;
            _followSettled = false;
            _combatLandedUntil = 0f;
            _lastRouteMoveBlocked = false;
            ClearFollowPathCache();
            ResetFollowMovementState();
            ++_routeVersion;
        }

        private static IEnumerator PointerAttackRoutine(ulong enemyKey, int version)
        {
            while (version == _routeVersion && _mode == DroneMode.PointerAttack)
            {
                EnemyAI enemy = ResolveEnemy(enemyKey);
                if (!IsValidPriorityTarget(enemy) || Time.time > _priorityTargetExpiresAt)
                    break;

                MarkDroneThreat(enemy, DRONE_ATTACK_THREAT_SECONDS, attackedByDrone: true);
                // #701: the drone holds while the gun has a clear shot inside its range band. Out of the
                // band it flies to the GunStandoffRange point on its side of the enemy; inside the band
                // with no clear shot it closes in, one path segment at a time.
                Vector3 center = ResolveEnemyCenter(enemy);
                Vector3 muzzle = GetDroneGunOrigin();
                float distance = center != Vector3.zero && muzzle != Vector3.zero ? Vector3.Distance(center, muzzle) : -1f;
                bool inBand = distance >= 0f && DroneCombatRules.IsInGunRange(distance);
                if (inBand && HasGunLineOfFire(muzzle, center))
                {
                    _priorityTargetUnreachableSince = 0f;
                    HoldPointerAttackPosition(enemy);
                    yield return null;
                    continue;
                }

                Vector3 currentGround = CurrentDroneGroundPositionOr(_droneGroundPosition);
                Vector3 desiredGround = inBand
                    ? enemy.transform.position
                    : ResolveGunStandoffGround(enemy.transform.position, currentGround);
                Vector3 targetGround = ResampleGroundPoint(desiredGround, enemy.transform.position);
                if (targetGround == Vector3.zero)
                {
                    if (HasPointerBeenUnreachable(blocked: true))
                        break;
                    yield return null;
                    continue;
                }

                yield return MovePointerTowardGround(targetGround, version);
                if (version != _routeVersion)
                    yield break;
                if (HasPointerBeenUnreachable(_lastRouteMoveBlocked))
                    break;
            }

            ResumePointerPreviousMode(version);
        }

        private static IEnumerator PointerFetchRoutine(ulong itemId, int ownerPlayerId, int version)
        {
            float deadline = Time.time + POINTER_FETCH_TIMEOUT_SECONDS;
            bool pickedUp = IsAlreadyCarried(itemId);
            bool returnedToPlayer = false;
            // #782 A2: a magnet its clutter move stopped short of the item (a door jamb) keeps the
            // order: it is retried at most every POINTER_FETCH_MAGNET_RETRY_SECONDS, path flights run in
            // between, and from then on every pass counts toward the unreachable window, so the
            // retries end with it.
            bool magnetBlocked = false;
            float nextMagnetAt = 0f;
            // #782 A2: set by a pass that found the drone at the path end (nothing left to fly); the
            // next pass runs the magnet without the line check, as before the check existed.
            bool magnetAtPathEnd = false;

            while (!pickedUp && version == _routeVersion && _mode == DroneMode.PointerFetch && Time.time < deadline)
            {
                int passFrame = Time.frameCount;
                GrabbableObject item = ResolveItem(itemId);
                if (!IsPointerFetchEligible(item))
                    break;

                // #782 A2: away from the path end the magnet starts only along a clear straight line;
                // otherwise this pass flies one path segment toward the item and the next pass tests again.
                bool magnetReady = Time.time >= nextMagnetAt
                    && IsDroneCloseEnoughToItem(item)
                    && (magnetAtPathEnd || IsPointerFetchMagnetLineClear(item));
                magnetAtPathEnd = false;
                if (magnetReady)
                {
                    PlayerControllerB owner = ResolvePlayer(ownerPlayerId);
                    Vector3 dropPosition = FindPlayerDropPosition(owner);
                    CourierItemMove move = new CourierItemMove(item.NetworkObjectId, item.transform.position, dropPosition, ItemCountsAsInside(item));
                    yield return MagnetPickUpScrap(move, move.PickupIsInFactory, item, version);
                    pickedUp = IsAlreadyCarried(itemId);
                    if (pickedUp || !_lastRouteMoveBlocked || version != _routeVersion || _mode != DroneMode.PointerFetch)
                        break;

                    magnetBlocked = true;
                    nextMagnetAt = Time.time + POINTER_FETCH_MAGNET_RETRY_SECONDS;
                    if (HasPointerBeenUnreachable(blocked: true))
                        break;
                }
                else
                {
                    Vector3 currentGround = CurrentDroneGroundPositionOr(_droneGroundPosition);
                    Vector3 targetGround = ResampleGroundPoint(item.transform.position, currentGround);
                    if (targetGround == Vector3.zero)
                    {
                        if (HasPointerBeenUnreachable(blocked: true))
                            break;
                    }
                    else if (currentGround != Vector3.zero
                        && HorizontalDistance(currentGround, targetGround) <= ROUTE_SEGMENT_END_TOLERANCE
                        && Mathf.Abs(currentGround.y - targetGround.y) <= FOLLOW_WAYPOINT_REACH_HEIGHT)
                    {
                        // #782 A2: the drone is at the item's ground point (an item on a counter taller
                        // than the hover): no path is built or flown. The pass counts toward the window,
                        // so a magnet that never lands there still ends the order.
                        magnetAtPathEnd = true;
                        if (HasPointerBeenUnreachable(blocked: true))
                            break;
                    }
                    else
                    {
                        yield return MovePointerTowardGround(targetGround, version);
                        if (version != _routeVersion)
                            yield break;
                        if (HasPointerBeenUnreachable(_lastRouteMoveBlocked || magnetBlocked))
                            break;
                    }
                }

                // #782 A2: every pass spans at least a frame (a path flight with no path returns at
                // once), so a refused or waiting magnet never spins the loop within one frame.
                if (Time.frameCount == passFrame)
                    yield return null;
            }

            if (pickedUp && version == _routeVersion && _mode == DroneMode.PointerFetch)
            {
                // #782 A2: the return leg starts its own unreachable window; the passes before the
                // pickup (a blocked magnet, a wait at the path end) may have started the fetch's.
                _priorityTargetUnreachableSince = 0f;
                yield return ReturnPointerFetchCargo(ownerPlayerId, version, deadline);
                returnedToPlayer = IsPointerFetchReturnComplete(ownerPlayerId);
            }

            if ((!pickedUp || !returnedToPlayer) && version == _routeVersion && _mode == DroneMode.PointerFetch)
                CourierDroneRuntimeAssets.PlayRecallSound(_droneVisual);

            ResumePointerPreviousMode(version);
        }

        private static IEnumerator ReturnPointerFetchCargo(int ownerPlayerId, int version, float deadline)
        {
            while (version == _routeVersion && _mode == DroneMode.PointerFetch && Time.time < deadline)
            {
                PlayerControllerB owner = ResolvePlayer(ownerPlayerId);
                if (owner == null || owner.isPlayerDead || owner.transform == null || owner.isInsideFactory != _droneIsInside)
                    yield break;

                Vector3 targetGround = ResampleGroundPoint(FindPlayerDropPosition(owner), CurrentDroneGroundPositionOr(_droneGroundPosition));
                if (targetGround == Vector3.zero)
                    yield break;

                Vector3 currentGround = CurrentDroneGroundPositionOr(_droneGroundPosition);
                if (currentGround != Vector3.zero && (currentGround - targetGround).sqrMagnitude <= FOLLOW_SETTLE_DISTANCE * FOLLOW_SETTLE_DISTANCE)
                    yield break;

                yield return MovePointerTowardGround(targetGround, version);
                if (version != _routeVersion)
                    yield break;
                if (HasPointerBeenUnreachable(_lastRouteMoveBlocked))
                    yield break;
            }
        }


        private static bool IsPointerFetchReturnComplete(int ownerPlayerId)
        {
            PlayerControllerB owner = ResolvePlayer(ownerPlayerId);
            if (owner == null || owner.isPlayerDead || owner.transform == null || owner.isInsideFactory != _droneIsInside)
                return false;

            Vector3 currentGround = CurrentDroneGroundPositionOr(_droneGroundPosition);
            Vector3 targetGround = ResampleGroundPoint(FindPlayerDropPosition(owner), currentGround);
            return currentGround != Vector3.zero
                && targetGround != Vector3.zero
                && (currentGround - targetGround).sqrMagnitude <= FOLLOW_SETTLE_DISTANCE * FOLLOW_SETTLE_DISTANCE;
        }

        private static IEnumerator MovePointerTowardGround(Vector3 targetGround, int version)
        {
            _lastRouteMoveBlocked = false;
            if (_droneVisual == null || targetGround == Vector3.zero)
            {
                _lastRouteMoveBlocked = true;
                yield break;
            }

            Vector3 currentGround = CurrentDroneGroundPositionOr(_droneGroundPosition);
            if (currentGround == Vector3.zero)
                currentGround = ResampleGroundPoint(_droneVisual.transform.position, targetGround);
            if (currentGround == Vector3.zero)
            {
                _lastRouteMoveBlocked = true;
                yield break;
            }

            List<Vector3> path = BuildNavMeshPath(currentGround, targetGround);
            if (path == null || path.Count < 2)
            {
                _lastRouteMoveBlocked = true;
                yield break;
            }

            Vector3 previousPosition = _droneVisual.transform.position;
            yield return MoveDroneSegment(path[0], path[1], previousPosition.x, previousPosition.y, previousPosition.z, version);
        }

        private static void HoldPointerAttackPosition(EnemyAI enemy)
        {
            if (_droneVisual == null || enemy == null)
                return;

            Vector3 center = ResolveEnemyCenter(enemy);
            Vector3 delta = center - _droneVisual.transform.position;
            FaceTravelDirection(_droneVisual.transform, delta.x, delta.y, delta.z);
            UpdateCarriedItemTransforms();
        }

        private static bool HasPointerBeenUnreachable(bool blocked)
        {
            if (!blocked)
            {
                _priorityTargetUnreachableSince = 0f;
                return false;
            }

            if (_priorityTargetUnreachableSince <= 0f)
                _priorityTargetUnreachableSince = Time.time;
            return Time.time - _priorityTargetUnreachableSince >= PRIORITY_TARGET_UNREACHABLE_SECONDS;
        }

        private static bool IsValidPriorityTarget(EnemyAI enemy)
        {
            return enemy != null
                && !enemy.isEnemyDead
                && EnemySharesDroneSpace(enemy)
                && Time.time <= _priorityTargetExpiresAt;
        }

        private static EnemyAI ResolveEnemy(ulong enemyKey)
        {
            if (enemyKey == 0)
                return null;

            if (NetworkManager.Singleton != null)
            {
                NetworkObject networkObject;
                if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(enemyKey, out networkObject) && networkObject != null)
                {
                    EnemyAI enemy = networkObject.GetComponent<EnemyAI>();
                    if (enemy != null)
                        return enemy;
                }
            }

            RoundManager roundManager = RoundManager.Instance;
            if (roundManager == null || roundManager.SpawnedEnemies == null)
                return null;

            for (int i = 0; i < roundManager.SpawnedEnemies.Count; i++)
            {
                EnemyAI enemy = roundManager.SpawnedEnemies[i];
                if (enemy != null && GetEnemyKey(enemy) == enemyKey)
                    return enemy;
            }

            return null;
        }

        private static bool IsDroneCloseEnoughToItem(GrabbableObject item)
        {
            if (item == null || _droneVisual == null)
                return false;

            float radius = CourierDroneUpgrade.PICKUP_RADIUS;
            return (item.transform.position - _droneVisual.transform.position).sqrMagnitude <= radius * radius;
        }

        /// <summary>
        /// #782 A2: a pointer Fetch's magnet flies a straight line from the drone to its lowered point
        /// over the item (MagnetPickUpScrap). That line counts as clear when one mover sweep
        /// (TryMoveWithSphereCast: FOLLOW_COLLISION_RADIUS, the drone mask, triggers ignored) along it
        /// reaches POINTER_FETCH_MAGNET_UNSWEPT_REACH short of that point. A hit nearer the drone (a door
        /// jamb between it and the item) is logged, and the fetch flies its path instead. Once a pass
        /// finds the drone at the path end, the next one runs the magnet without it (PointerFetchRoutine).
        /// </summary>
        private static bool IsPointerFetchMagnetLineClear(GrabbableObject item)
        {
            if (item == null || _droneVisual == null)
                return false;

            Vector3 from = _droneVisual.transform.position;
            Vector3 line = item.transform.position + Vector3.up * MAGNET_PICKUP_LOWER_HEIGHT - from;
            float distance = line.magnitude;
            if (distance <= POINTER_FETCH_MAGNET_UNSWEPT_REACH)
                return true;

            Vector3 swept = line * ((distance - POINTER_FETCH_MAGNET_UNSWEPT_REACH) / distance);
            if (TryMoveWithSphereCast(from, swept, out _, out _, out RaycastHit hit))
                return true;

            LogPointerFetchMagnetSkipped(hit, distance);
            return false;
        }

        private static void ResumePointerPreviousMode(int version)
        {
            if (version != _routeVersion)
                return;

            // #806 S8: a teammate guard with its anchor still set resumes; anything else (a drone
            // parked at the ship included) comes back to its owner.
            DroneMode resumeMode = DroneRules.ResumeModeAfter(_pointerPreviousMode, _guardAnchorPlayerId >= 0);
            ClearPointerTargetState();
            _followSettled = false;
            ClearFollowPathCache();
            ResetFollowMovementState();

            int nextVersion = ++_routeVersion;
            if (resumeMode == DroneMode.GuardingPlayer)
            {
                _mode = DroneMode.GuardingPlayer;
                StartCoroutineOnAvailableHost(GuardFollowRoutine(nextVersion));
            }
            else
            {
                _mode = DroneMode.IdleAtPlayer;
                StartIdleFollow(nextVersion);
            }

            BroadcastDroneState();
        }

        private static void ClearPriorityTargetOnly()
        {
            _priorityTargetId = 0;
            _priorityTargetExpiresAt = 0f;
            _priorityTargetUnreachableSince = 0f;
        }

        private static void ClearPointerTargetState()
        {
            ClearPriorityTargetOnly();
            _pointerPreviousMode = DroneMode.NotSpawned;
        }


        private static void ResetDroneState(bool destroyVisual)
        {
            StopManualControl(resumeDrone: false, notifyOwner: false);
            _routeVersion++;
            CourierDroneRuntimeAssets.StopMagnetSound(_droneVisual);
            // F-DRONE-5: release rather than forget, or the cargo stays frozen in mid-air.
            ReleaseCarriedItems();
            KnownGrabbableItems.Clear();
            DroneThreats.Clear();
            DroneAttackThreats.Clear();
            DroneSightThreats.Clear();
            ReleaseAllPulledEnemies();
            PullUnreachableAtByEnemy.Clear();
            DroneSightLoggedEnemyTypes.Clear();
            NextDroneHitByEnemy.Clear();
            NextDogEnrageAtByEnemy.Clear();
            DogDroneEnrageTargetByEnemy.Clear();
            ClearCombatFacing();
            ResetDroneCombatState();
            PointerTabletTransformCache.Clear();
            EnemyCenterRenderers.Clear();
            _cachedMainEntrances = null;
            _cachedMainEntranceRound = null;
            _nextEnemyScanAt = 0f;
            _lastEnemyScanFrame = -1;
            _nextFlameAt = 0f;
            _combatLandedUntil = 0f;
            _magnetPickupActive = false;
            _retreatUntil = 0f;
            _lastManualPoseAt = 0f;
            ClearPointerTargetState();
            _mode = DroneMode.NotSpawned;
            _droneGroundPosition = Vector3.zero;
            _droneIsInside = false;
            _isFollowingPlayer = false;
            _followSettled = false;
            _summonFlightRouteVersion = -1;
            _lastSentStateGround = Vector3.zero;
            _hasSentState = false;
            ClearFollowPathCache();
            ReleaseDroneOwner();
            _nextOwnerReleaseCheckAt = 0f;
            _autoFlashlightVisual = null;
            _pointerDecisionValid = false;
            _droneCommandSeen = false;
            _ownFlightRouteVersion = -1;
            // A flown correction, the host-State hold, the pilot pose follow and every running hidden
            // placement (a crossing, a hidden relocation, a rescue) end with the drone.
            ClearStateCorrection();
            ClearFollowHostStateHold();
            _pilotPoseFollowing = false;
            CancelHiddenPlacements();

            if (destroyVisual && _droneVisual != null)
            {
                UnityEngine.Object.Destroy(_droneVisual);
                _droneVisual = null;
                ClearDroneRendererCache();
            }
        }


        private static void StartCoroutineOnAvailableHost(IEnumerator routine)
        {
            MonoBehaviour host = HUDManager.Instance != null
                ? (MonoBehaviour)HUDManager.Instance
                : UnityEngine.Object.FindFirstObjectByType<StartOfRound>();
            if (host != null)
                host.StartCoroutine(routine);
        }


        private static void DisplayOwnerTip(int playerId, string message, bool isWarning)
        {
            if (HUDManager.Instance == null)
                return;
            // F-DRONE-15: courier tips are owner-only, and playerId -1 (the reset value of
            // _ownerPlayerId / _manualControlPlayerId) used to fall straight through the filter below
            // and pop up for every crew member instead of nobody.
            if (playerId < 0)
                return;

            PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController;
            if (local != null && (int)local.playerClientId != playerId)
                return;

            HUDManager.Instance.DisplayTip("COURIER DRONE", message, isWarning);
        }

        private static bool CanUse(PlayerControllerB player)
        {
            return player != null
                && !player.isPlayerDead
                && !player.isTypingChat
                && !player.inTerminalMenu
                && !player.inSpecialInteractAnimation
                && (player.quickMenuManager == null || !player.quickMenuManager.isMenuOpen);
        }

        private static bool IsServerAuthority()
        {
            return NetworkManager.Singleton == null || NetworkManager.Singleton.IsServer;
        }

        /// <summary>
        /// Maps a courier player id onto the client id the delivery ledger compares against.
        /// allPlayerScripts is index-stable across the crew, so this resolves identically on
        /// every machine; an id that does not resolve pays nobody rather than paying wrongly.
        /// </summary>
        private static ulong ResolveCourierHandlerClientId(int courierPlayerId)
        {
            PlayerControllerB courier = courierPlayerId >= 0 ? ResolvePlayer(courierPlayerId) : null;
            return courier != null
                ? courier.actualClientId
                : DeliveryAttributionLedger.UnattributedHandler;
        }

        private static PlayerControllerB ResolvePlayer(int playerId)
        {
            PlayerControllerB[] players = StartOfRound.Instance?.allPlayerScripts;
            if (players == null)
                return null;

            if (playerId >= 0 && playerId < players.Length && players[playerId] != null)
                return players[playerId];

            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (player != null && (int)player.playerClientId == playerId)
                    return player;
            }

            return null;
        }

        private static PlayerControllerB ResolvePlayerByActualClientId(ulong clientId)
        {
            PlayerControllerB[] players = StartOfRound.Instance?.allPlayerScripts;
            if (players == null)
                return null;

            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (player != null && player.actualClientId == clientId)
                    return player;
            }

            return null;
        }

        /// <summary>
        /// #500: the Courier tier the host trusts for a client's drone order: the tier that client
        /// published through UpgradeTierSync (the Field Operations tablet's source too), never one
        /// carried in a drone message.
        /// </summary>
        private static int ResolveServerCourierTier(ulong senderClientId)
        {
            return Mathf.Clamp(UpgradeTierSync.GetTier(senderClientId, CourierDroneUpgrade.UPGRADE_ID), 0, 3);
        }

        /// <summary>
        /// #701 S9: the Courier tier the drone fights and flies at, which is its owner's. On the host
        /// it is the owner's synced tier (the host's own player: the local tier); on a client it is
        /// the tier the host last sent (State snapshot or command). 0 while nobody owns the drone.
        /// </summary>
        internal static int ResolveOwnerServerTier()
        {
            if (_ownerPlayerId < 0)
                return 0;
            if (!IsServerAuthority())
                return Mathf.Clamp(_ownerCourierTier, 0, 3);

            PlayerControllerB owner = ResolvePlayer(_ownerPlayerId);
            if (owner == null)
                return 0;
            if (NetworkManager.Singleton == null || LocalPlayerCheck.IsLocal(owner))
                return Mathf.Clamp(CourierDroneUpgrade.GetTier(), 0, 3);

            return ResolveServerCourierTier(owner.actualClientId);
        }

        /// <summary>
        /// #701 S9: the host gate every drone order passes, client or host. The tier is the sender's
        /// synced tier (the local tier for the host's own player), never a payload field. Refusals
        /// are silent apart from a debug line.
        /// </summary>
        private static bool PassesHostCommandGate(int senderPlayerId, int senderTier, CourierCommandType commandType)
        {
            DroneRules.RequestVerdict verdict = DroneRules.EvaluateRequest(
                _ownerPlayerId, senderPlayerId, senderTier, DroneRules.RequiredTier(commandType));
            if (verdict == DroneRules.RequestVerdict.Accept || verdict == DroneRules.RequestVerdict.AcceptAndClaim)
                return true;

            Plugin.Log?.LogDebug($"CourierDronePatch: refused {commandType} from player {senderPlayerId} ({verdict}).");
            return false;
        }

        /// <summary>Host side of a tablet order: gate, build, apply, broadcast.</summary>
        private static bool TryApplyHostCommand(PlayerControllerB player, int courierTier, CourierCommandType commandType)
        {
            // #701 S9: a dead or uncontrolled sender (a spectator) never commands the drone.
            if (!IsLiveControlledPlayer(player) || !PassesHostCommandGate((int)player.playerClientId, courierTier, commandType))
                return false;

            CourierCommand command = BuildCommand(player, commandType, courierTier);
            if (command == null || command.Type == CourierCommandType.None)
                return false;

            ApplyCommand(command);
            BroadcastCommand(command);
            return true;
        }

        /// <summary>
        /// #701 S9: the summoner owns the drone; an accepted order on a free drone claims it. A
        /// negative id releases it.
        /// </summary>
        private static void SetDroneOwner(int playerId, int courierTier)
        {
            if (playerId < 0)
            {
                ReleaseDroneOwner();
                return;
            }

            _ownerPlayerId = playerId;
            if (courierTier > 0)
                _ownerCourierTier = Mathf.Clamp(courierTier, 0, 3);
        }

        private static void ReleaseDroneOwner()
        {
            _ownerPlayerId = DroneRules.NoOwner;
            _ownerCourierTier = 0;
            _guardAnchorPlayerId = -1;
        }

        private static void SetGuardAnchor(int playerId)
        {
            _guardAnchorPlayerId = playerId >= 0 && playerId != _ownerPlayerId ? playerId : -1;
        }

        /// <summary>The player the follow works around: the guard anchor while it is alive and controlled, else the owner.</summary>
        private static PlayerControllerB ResolveFollowTarget()
        {
            if (_guardAnchorPlayerId >= 0)
            {
                PlayerControllerB anchor = ResolvePlayer(_guardAnchorPlayerId);
                if (IsLiveControlledPlayer(anchor))
                    return anchor;
            }

            return ResolvePlayer(_ownerPlayerId);
        }

        private static bool IsLiveControlledPlayer(PlayerControllerB player)
        {
            return player != null && player.isPlayerControlled && !player.isPlayerDead;
        }

        /// <summary>
        /// #701 S9: host only, every OWNER_RELEASE_CHECK_SECONDS. An owner who died, is no longer
        /// controlled or no longer resolves frees the drone (DroneRules.ShouldReleaseOwner).
        /// </summary>
        private static void TickOwnerReleaseCheck()
        {
            if (_ownerPlayerId < 0 || Time.time < _nextOwnerReleaseCheckAt || !IsServerAuthority())
                return;

            _nextOwnerReleaseCheckAt = Time.time + OWNER_RELEASE_CHECK_SECONDS;
            // Mid scene change nothing resolves; that is not the owner leaving.
            if (StartOfRound.Instance == null)
                return;

            PlayerControllerB owner = ResolvePlayer(_ownerPlayerId);
            bool resolved = owner != null;
            if (DroneRules.ShouldReleaseOwner(resolved, resolved && owner.isPlayerDead, resolved && owner.isPlayerControlled))
            {
                ReleaseDroneOwnerOnHost();
                return;
            }

            // #806 S8: owner release first; then a teammate guard whose anchor died, lost control or
            // no longer resolves brings the drone back to its owner.
            if (!IsGuardingTeammate())
                return;

            PlayerControllerB anchor = ResolvePlayer(_guardAnchorPlayerId);
            bool anchorResolved = anchor != null;
            if (DroneRules.ShouldReleaseOwner(anchorResolved, anchorResolved && anchor.isPlayerDead, anchorResolved && anchor.isPlayerControlled))
                RecallGuardToOwnerOnHost(owner);
        }

        private static bool IsGuardingTeammate()
        {
            return _droneVisual != null
                && !_droneDestroyedThisRound
                && _mode == DroneMode.GuardingPlayer
                && _guardAnchorPlayerId >= 0;
        }

        /// <summary>
        /// #806 S8: the host's own SUMMON for the owner when the guarded teammate is lost: the Recall
        /// it builds brings the drone back to the owner on every peer, then the state follows. An
        /// owner who is dead, uncontrolled or gone gets the owner release instead (ownerless SEND HOME),
        /// so the drone never flies toward an owner the next release check would drop.
        /// </summary>
        private static void RecallGuardToOwnerOnHost(PlayerControllerB owner)
        {
            if (!IsLiveControlledPlayer(owner))
            {
                ReleaseDroneOwnerOnHost();
                return;
            }

            CourierCommand command = BuildCommand(owner, CourierCommandType.Spawn, _ownerCourierTier);
            if (command == null || command.Type != CourierCommandType.Recall)
                return;

            Plugin.Log?.LogDebug($"CourierDronePatch: guard anchor {_guardAnchorPlayerId} lost; recalling the drone to owner {_ownerPlayerId}.");
            ApplyCommand(command);
            BroadcastCommand(command);
            BroadcastDroneState();
        }

        /// <summary>
        /// #701 S9: frees the drone on the host: ends the pilot link, sends a deployed, live drone home
        /// with an ownerless SEND HOME (one already under way just finishes; #806 S8: a drone parked at
        /// the ship stays parked), clears the guard anchor and broadcasts the new state.
        /// </summary>
        private static void ReleaseDroneOwnerOnHost()
        {
            Plugin.Log?.LogDebug($"CourierDronePatch: releasing drone owner {_ownerPlayerId}.");
            ReleaseDroneOwner();
            _lastManualPoseAt = 0f;
            StopManualControl(resumeDrone: false, notifyOwner: false);
            if (_droneVisual != null
                && !_droneDestroyedThisRound
                && _mode != DroneMode.NotSpawned
                && _mode != DroneMode.ReturningToShip
                && _mode != DroneMode.ParkedAtShip)
            {
                CourierCommand command = BuildReleaseReturnCommand();
                ApplyCommand(command);
                BroadcastCommand(command);
            }

            BroadcastDroneState();
        }

        /// <summary>#500: one warning per sender per session for a refused Courier message, no stack.</summary>
        private static void WarnRefusedCourierMessage(string messageName, ulong senderClientId)
        {
            if (RefusedCourierMessageSenders.Add(senderClientId))
                Plugin.Log?.LogWarning($"CourierDronePatch: refused {messageName} from client {senderClientId}; later refusals from this client are not logged.");
        }

        /// <summary>
        /// #806 S8: one warning per message per session for a host value this build does not expect on
        /// that message (an older or newer host); the message is ignored.
        /// </summary>
        private static void WarnUnknownCourierValue(string messageName, string field, int value)
        {
            if (UnknownCourierValueMessages.Add(messageName))
                Plugin.Log?.LogWarning($"CourierDronePatch: ignored {messageName} with unexpected {field} {value}; later ones are not logged.");
        }

        /// <summary>
        /// #500: a host-to-all message applies only on a client and only from the server, as
        /// OnReceiveEnemyAttack does. The host applied it before broadcasting, so its own loopback
        /// is dropped quietly; any other sender reaching the host is warned about once.
        /// </summary>
        private static bool IsServerBroadcast(string messageName, ulong senderClientId)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null)
                return false;
            if (network.IsServer)
            {
                if (senderClientId != network.LocalClientId)
                    WarnRefusedCourierMessage(messageName, senderClientId);
                return false;
            }

            return senderClientId == NetworkManager.ServerClientId;
        }

        /// <summary>
        /// #500: the host takes a client's pilot pose or pickup only from the player its own Pilot
        /// gate handed the link to (StartPilotControl: ManualControl with that player as owner), and
        /// an active pose also needs that player's synced Courier tier 3. With no link held the
        /// message is the tail of a release the pilot has not heard of yet (watchdog, SEND HOME, drone
        /// death); the State or Command broadcast that released it already takes the pilot out, so
        /// it is dropped without a warning.
        /// </summary>
        private static bool IsFromHostPilot(string messageName, ulong senderClientId, PlayerControllerB sender, bool requirePilotTier)
        {
            if (_mode != DroneMode.ManualControl)
                return false;

            if (sender == null
                || _manualControlActive
                || _ownerPlayerId != (int)sender.playerClientId
                || (requirePilotTier && ResolveServerCourierTier(senderClientId) < 3))
            {
                WarnRefusedCourierMessage(messageName, senderClientId);
                return false;
            }

            return true;
        }

        private static GrabbableObject ResolveItem(ulong networkId)
        {
            if (NetworkManager.Singleton != null)
            {
                NetworkObject netObject;
                if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(networkId, out netObject) && netObject != null)
                    return netObject.GetComponent<GrabbableObject>();
            }

            GrabbableObject cachedItem;
            if (KnownGrabbableItems.TryGetValue(networkId, out cachedItem))
            {
                if (cachedItem != null)
                    return cachedItem;

                KnownGrabbableItems.Remove(networkId);
            }

            return null;
        }

        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            CustomMessagingManager messages = network.CustomMessagingManager;
            messages.RegisterNamedMessageHandler(MSG_COURIER_REQUEST, OnReceiveRequest);
            messages.RegisterNamedMessageHandler(MSG_COURIER_COMMAND, OnReceiveCommand);
            messages.RegisterNamedMessageHandler(MSG_COURIER_STATE, OnReceiveState);
            messages.RegisterNamedMessageHandler(MSG_COURIER_DEATH, OnReceiveDeath);
            messages.RegisterNamedMessageHandler(MSG_COURIER_HIT, OnReceiveHit);
            messages.RegisterNamedMessageHandler(MSG_COURIER_FLAME, OnReceiveFlame);
            messages.RegisterNamedMessageHandler(MSG_COURIER_GUN, OnReceiveGun);
            messages.RegisterNamedMessageHandler(MSG_COURIER_MANUAL_POSE, OnReceiveManualPose);
            messages.RegisterNamedMessageHandler(MSG_COURIER_MANUAL_PICKUP, OnReceiveManualPickup);
            messages.RegisterNamedMessageHandler(MSG_COURIER_MANUAL_FIRE, OnReceiveManualFire);
            messages.RegisterNamedMessageHandler(MSG_COURIER_POINTER_COMMAND, OnReceivePointerCommand);
            messages.RegisterNamedMessageHandler(MSG_COURIER_ENEMY_ATTACK, OnReceiveEnemyAttack);
            SubscribeNetworkLifecycleCallbacks();
        }

        /// <summary>
        /// Host-side lifecycle hooks. F-DRONE-6 needs to know when the piloting client leaves, and
        /// F-DRONE-18 needs to resync a player who joins after the drone is already deployed.
        /// Subscriptions are removed first so a re-registration cannot double-subscribe.
        /// </summary>
        private static void SubscribeNetworkLifecycleCallbacks()
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer)
                return;

            network.OnClientDisconnectCallback -= OnNetworkClientDisconnected;
            network.OnClientDisconnectCallback += OnNetworkClientDisconnected;
            network.OnClientConnectedCallback -= OnNetworkClientConnected;
            network.OnClientConnectedCallback += OnNetworkClientConnected;
        }

        private static void UnsubscribeNetworkLifecycleCallbacks()
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null)
                return;

            network.OnClientDisconnectCallback -= OnNetworkClientDisconnected;
            network.OnClientConnectedCallback -= OnNetworkClientConnected;
        }

        /// <summary>
        /// OnDisconnected only runs on the machine that disconnected, so the host frees the drone
        /// (and with it any pilot link) as soon as its owner's connection drops, instead of waiting
        /// for the owner-release check to see the player uncontrolled. A guarded teammate who leaves
        /// brings the drone back to its owner the same way.
        /// </summary>
        private static void OnNetworkClientDisconnected(ulong clientId)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer || _ownerPlayerId < 0)
                return;

            PlayerControllerB owner = ResolvePlayer(_ownerPlayerId);
            if (owner == null)
                return;
            if (owner.actualClientId == clientId)
            {
                ReleaseDroneOwnerOnHost();
                return;
            }

            if (!IsGuardingTeammate())
                return;

            PlayerControllerB anchor = ResolvePlayer(_guardAnchorPlayerId);
            if (anchor != null && anchor.actualClientId == clientId)
                RecallGuardToOwnerOnHost(owner);
        }

        /// <summary>
        /// A player who joins after the drone was deployed gets its state from the host. The delay
        /// gives the joiner time to run ConnectClientToPlayerObject, where its named-message
        /// handlers are registered, before the state message arrives.
        /// </summary>
        private static void OnNetworkClientConnected(ulong clientId)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer || clientId == network.LocalClientId)
                return;

            StartCoroutineOnAvailableHost(BroadcastDroneStateForLateJoiner());
        }

        private static IEnumerator BroadcastDroneStateForLateJoiner()
        {
            yield return new WaitForSeconds(LATE_JOIN_STATE_DELAY_SECONDS);
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer)
                yield break;

            BroadcastDroneState();
        }

        /// <summary>
        /// F-DRONE-6: the disconnect callback covers a clean drop, but a hard crash or a stalled
        /// connection can leave the link held with no further poses arriving. Two seconds of pose
        /// silence hands the drone back to autonomous follow. Host-side only, and skipped entirely
        /// when this machine is the one piloting.
        /// </summary>
        private static void TickManualControlWatchdogOncePerFrame()
        {
            if (_lastManualWatchdogFrame == Time.frameCount)
                return;

            _lastManualWatchdogFrame = Time.frameCount;
            if (!IsServerAuthority() || _manualControlActive || _mode != DroneMode.ManualControl)
                return;
            if (_droneVisual == null || _droneDestroyedThisRound)
                return;
            if (_lastManualPoseAt <= 0f || Time.time - _lastManualPoseAt < MANUAL_POSE_TIMEOUT_SECONDS)
                return;

            ReleaseManualControlOnHost("Drone pilot link lost. Drone returning to follow.");
        }

        private static void ReleaseManualControlOnHost(string ownerMessage)
        {
            int pilotPlayerId = _ownerPlayerId;
            _lastManualPoseAt = 0f;
            _mode = DroneMode.IdleAtPlayer;
            _isFollowingPlayer = false;
            _followSettled = false;
            ClearFollowPathCache();
            ResetFollowMovementState();
            StartIdleFollow(++_routeVersion);
            DisplayOwnerTip(pilotPlayerId, ownerMessage, isWarning: true);
            BroadcastDroneState();
        }

#pragma warning disable Harmony003

        private static void SendPointerCommand(int playerId, int courierTier, CourierCommandType commandType, NetworkObjectReference targetReference)
        {
            if (NetworkManager.Singleton == null || NetworkManager.Singleton.CustomMessagingManager == null || !NetworkManager.Singleton.IsClient)
            {
                HandlePointerCommand(playerId, courierTier, commandType, targetReference);
                return;
            }

            if (NetworkManager.Singleton.IsServer)
            {
                if (HandlePointerCommand(playerId, courierTier, commandType, targetReference))
                    BroadcastPointerCommand(playerId, courierTier, commandType, targetReference);
                return;
            }

            // #500 request layout: int commandType, target. The host takes the player and the
            // Courier tier from the connection; playerId and courierTier serve the local paths above.
            FastBufferWriter writer = new FastBufferWriter(sizeof(int) + sizeof(ulong) + 16, Allocator.Temp);
            try
            {
                writer.WriteValueSafe((int)commandType);
                writer.WriteNetworkSerializable(targetReference);
                NetworkManager.Singleton.CustomMessagingManager.SendNamedMessage(
                    MSG_COURIER_POINTER_COMMAND,
                    NetworkManager.ServerClientId,
                    writer);
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void BroadcastPointerCommand(int playerId, int courierTier, CourierCommandType commandType, NetworkObjectReference targetReference)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;
            if (NetworkManager.Singleton.CustomMessagingManager == null) return;

            FastBufferWriter writer = new FastBufferWriter(sizeof(int) * 3 + sizeof(ulong) + 16, Allocator.Temp);
            try
            {
                WritePointerCommandPayload(ref writer, playerId, courierTier, commandType, targetReference);
                NetworkManager.Singleton.CustomMessagingManager.SendNamedMessageToAll(MSG_COURIER_POINTER_COMMAND, writer);
            }
            finally
            {
                writer.Dispose();
            }
        }

        // #500: host-to-all rebroadcast only. A client's request carries just commandType and target.
        private static void WritePointerCommandPayload(ref FastBufferWriter writer, int playerId, int courierTier, CourierCommandType commandType, NetworkObjectReference targetReference)
        {
            writer.WriteValueSafe(playerId);
            writer.WriteValueSafe(courierTier);
            writer.WriteValueSafe((int)commandType);
            writer.WriteNetworkSerializable(targetReference);
        }

        private static void OnReceivePointerCommand(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null)
                return;

            try
            {
                int commandType;
                NetworkObjectReference targetReference;
                if (network.IsServer)
                {
                    // The host's own rebroadcast looping back: it handled the order before sending.
                    if (senderClientId == network.LocalClientId)
                        return;

                    // #500 client request: int commandType, target. The acting player and the
                    // Courier tier come from the connection, never the payload; HandlePointerCommand
                    // runs them through the host gate.
                    reader.ReadValueSafe(out commandType);
                    reader.ReadNetworkSerializable(out targetReference);
                    PlayerControllerB requester = ResolvePlayerByActualClientId(senderClientId);
                    if (requester == null)
                    {
                        WarnRefusedCourierMessage(MSG_COURIER_POINTER_COMMAND, senderClientId);
                        return;
                    }

                    int requesterId = (int)requester.playerClientId;
                    int requesterTier = ResolveServerCourierTier(senderClientId);
                    if (HandlePointerCommand(requesterId, requesterTier, (CourierCommandType)commandType, targetReference))
                        BroadcastPointerCommand(requesterId, requesterTier, (CourierCommandType)commandType, targetReference);
                    return;
                }

                // #500: off-host only the server's rebroadcast, carrying the player and tier the
                // host derived (WritePointerCommandPayload).
                if (senderClientId != NetworkManager.ServerClientId)
                    return;

                int playerId;
                int courierTier;
                reader.ReadValueSafe(out playerId);
                reader.ReadValueSafe(out courierTier);
                reader.ReadValueSafe(out commandType);
                reader.ReadNetworkSerializable(out targetReference);
                ApplyPointerCommandBroadcast(playerId, courierTier, (CourierCommandType)commandType, targetReference);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"CourierDronePatch: malformed pointer command: {ex.Message}");
            }
        }

        private static void ApplyPointerCommandBroadcast(int playerId, int courierTier, CourierCommandType commandType, NetworkObjectReference targetReference)
        {
            PlayerControllerB player = ResolvePlayer(playerId);
            if (player == null || _droneVisual == null || _droneDestroyedThisRound)
                return;

            switch (commandType)
            {
                case CourierCommandType.PointerAttack:
                    if (TryResolvePointerAttackTarget(targetReference, out EnemyAI enemy))
                        StartPointerAttack(player, enemy, courierTier);
                    break;
                case CourierCommandType.PointerFetch:
                    if (TryResolvePointerFetchTarget(targetReference, out GrabbableObject item))
                        StartPointerFetch(player, item, courierTier);
                    break;
                case CourierCommandType.PointerGuard:
                    if (TryResolvePointerGuardTarget(targetReference, out PlayerControllerB teammate))
                        StartPointerGuard(player, teammate, courierTier);
                    break;
            }
        }

        // #500 layout: int commandType. The host takes the player and Courier tier from the connection.
        private static void SendRequest(CourierCommandType commandType)
        {
            if (NetworkManager.Singleton == null || NetworkManager.Singleton.CustomMessagingManager == null)
                return;

            FastBufferWriter writer = new FastBufferWriter(sizeof(int), Allocator.Temp);
            try
            {
                writer.WriteValueSafe((int)commandType);
                NetworkManager.Singleton.CustomMessagingManager.SendNamedMessage(
                    MSG_COURIER_REQUEST,
                    NetworkManager.ServerClientId,
                    writer);
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void OnReceiveRequest(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer)
                return;

            try
            {
                int commandType;
                reader.ReadValueSafe(out commandType);
                // #806 S8: a client asks only for SUMMON, SEND HOME or PILOT; anything else (the
                // retired 2 and 3, Recall, a pointer order, an unknown value) never reaches the gate.
                if (!DroneRules.IsClientRequestType(commandType))
                {
                    WarnRefusedCourierMessage(MSG_COURIER_REQUEST, senderClientId);
                    return;
                }

                // #500 / #701 S9: who asks and at which Courier tier come from the connection, never
                // the payload; TryApplyHostCommand runs the order through the host gate.
                PlayerControllerB player = ResolvePlayerByActualClientId(senderClientId);
                if (player == null)
                {
                    WarnRefusedCourierMessage(MSG_COURIER_REQUEST, senderClientId);
                    return;
                }

                TryApplyHostCommand(player, ResolveServerCourierTier(senderClientId), (CourierCommandType)commandType);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"CourierDronePatch: malformed request: {ex.Message}");
            }
        }

        private static void BroadcastCommand(CourierCommand command)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;
            if (NetworkManager.Singleton.CustomMessagingManager == null) return;
            if (command == null) return;

            FastBufferWriter writer = new FastBufferWriter(sizeof(int) * 5 + sizeof(float) * 12, Allocator.Temp);
            try
            {
                writer.WriteValueSafe((int)command.Type);
                writer.WriteValueSafe(command.PlayerId);
                writer.WriteValueSafe(command.CourierTier);
                writer.WriteValueSafe(BuildCommandFlags(command));
                writer.WriteValueSafe(_droneIsInside ? 1 : 0);
                WriteVector(ref writer, command.DroneStartPosition.x, command.DroneStartPosition.y, command.DroneStartPosition.z);
                WriteVector(ref writer, command.OutsideEntrancePosition.x, command.OutsideEntrancePosition.y, command.OutsideEntrancePosition.z);
                WriteVector(ref writer, command.InsideEntrancePosition.x, command.InsideEntrancePosition.y, command.InsideEntrancePosition.z);
                WriteVector(ref writer, command.DropPosition.x, command.DropPosition.y, command.DropPosition.z);

                NetworkManager.Singleton.CustomMessagingManager.SendNamedMessageToAll(MSG_COURIER_COMMAND, writer);
            }
            finally
            {
                writer.Dispose();
            }
        }

        /// <summary>
        /// #701 S9 layout: int length, then a DroneRules.StateSnapshot block of that many bytes
        /// (owner, owner tier and guard anchor ride along with health, mode and position).
        /// A Debug line names the caller, so each State's send event is in the log. The ground
        /// sent is kept for SendFollowLeaveState.
        /// </summary>
        private static void BroadcastDroneState([CallerMemberName] string caller = "")
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;
            if (NetworkManager.Singleton.CustomMessagingManager == null) return;

            Vector3 groundPosition = CurrentDroneGroundPositionOr(_droneGroundPosition);
            DroneRules.StateSnapshot snapshot = new DroneRules.StateSnapshot
            {
                Health = _droneHealth,
                Destroyed = _droneDestroyedThisRound,
                Inside = _droneIsInside,
                Mode = (int)_mode,
                OwnerPlayerId = _ownerPlayerId,
                OwnerTier = ResolveOwnerServerTier(),
                GuardAnchorPlayerId = _guardAnchorPlayerId,
                X = groundPosition.x,
                Y = groundPosition.y,
                Z = groundPosition.z
            };
            DroneRules.EncodeSnapshot(in snapshot, SnapshotSendBuffer);
            LogStateSent(caller, groundPosition);
            FastBufferWriter writer = new FastBufferWriter(sizeof(int) + DroneRules.SnapshotByteSize, Allocator.Temp);
            try
            {
                writer.WriteValueSafe(DroneRules.SnapshotByteSize);
                writer.WriteBytesSafe(SnapshotSendBuffer, DroneRules.SnapshotByteSize);
                NetworkManager.Singleton.CustomMessagingManager.SendNamedMessageToAll(MSG_COURIER_STATE, writer);
                _lastSentStateGround = groundPosition;
                _hasSentState = true;
            }
            finally
            {
                writer.Dispose();
            }
        }

        /// <summary>
        /// Run by the host's follow frame (UpdateOwnerFollow, idle and guard follow, after the
        /// frame's movement, moving or settled). It sends the existing State again once the drone's ground is
        /// more than DroneMovementRules.HostStateResendMeters (3D metres) from the ground in the last State this
        /// host sent (DroneMovementRules.ShouldSendFollowLeaveState), so a client held at that older point gets
        /// the new one: at most one State per HostStateResendMeters of travel. Never while a hidden relocation,
        /// an entrance crossing or a stuck rescue owns placement (the first follow frame after its placement
        /// sends), outside follow, on a client, or inside ApplyCommand. One distance check, no allocation.
        /// </summary>
        private static void SendFollowLeaveState()
        {
            NetworkManager network = NetworkManager.Singleton;
            bool placementBusy = IsHiddenPlacementRunning()
                || IsHiddenRelocationRunning()
                || IsFollowCrossingRunning()
                || IsStuckRescueRunning();
            float movedMeters = Vector3.Distance(CurrentDroneGroundPositionOr(_droneGroundPosition), _lastSentStateGround);
            if (DroneMovementRules.ShouldSendFollowLeaveState(
                    network != null && network.IsServer,
                    _mode == DroneMode.IdleAtPlayer || _mode == DroneMode.GuardingPlayer,
                    placementBusy,
                    _applyingCommand,
                    _hasSentState,
                    movedMeters))
                BroadcastDroneState();
        }

        private static void BroadcastDroneDeath(Vector3 groundPosition, bool isInside)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;
            if (NetworkManager.Singleton.CustomMessagingManager == null) return;

            FastBufferWriter writer = new FastBufferWriter(sizeof(int) + sizeof(float) * 3, Allocator.Temp);
            try
            {
                writer.WriteValueSafe(isInside ? 1 : 0);
                WriteVector(ref writer, groundPosition.x, groundPosition.y, groundPosition.z);
                NetworkManager.Singleton.CustomMessagingManager.SendNamedMessageToAll(MSG_COURIER_DEATH, writer);
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void BroadcastDroneHit(int damageAmount, bool bigHit, int healthAfter)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;
            if (NetworkManager.Singleton.CustomMessagingManager == null) return;

            FastBufferWriter writer = new FastBufferWriter(sizeof(int) * 2 + sizeof(bool), Allocator.Temp);
            try
            {
                writer.WriteValueSafe(damageAmount);
                writer.WriteValueSafe(bigHit);
                writer.WriteValueSafe(healthAfter);
                NetworkManager.Singleton.CustomMessagingManager.SendNamedMessageToAll(MSG_COURIER_HIT, writer);
            }
            finally
            {
                writer.Dispose();
            }
        }

        // #701: host to all. Payload: Vector3 host combat origin (receivers log it and pass it to flame attribution; since #782 a spawn point only as the fallback on a receiver with no drone position yet), Vector3 aim (3D, pilot pitch included).
        private static void BroadcastDroneFlame(Vector3 origin, Vector3 aim)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;
            if (NetworkManager.Singleton.CustomMessagingManager == null) return;

            FastBufferWriter writer = new FastBufferWriter(sizeof(float) * 6, Allocator.Temp);
            try
            {
                WriteVector(ref writer, origin.x, origin.y, origin.z);
                WriteVector(ref writer, aim.x, aim.y, aim.z);
                NetworkManager.Singleton.CustomMessagingManager.SendNamedMessageToAll(MSG_COURIER_FLAME, writer);
            }
            finally
            {
                writer.Dispose();
            }
        }

        // #701: host to all. Payload: Vector3 muzzle, Vector3 hit point.
        private static void BroadcastDroneGun(Vector3 muzzle, Vector3 hitPoint)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;
            if (NetworkManager.Singleton.CustomMessagingManager == null) return;

            FastBufferWriter writer = new FastBufferWriter(sizeof(float) * 6, Allocator.Temp);
            try
            {
                WriteVector(ref writer, muzzle.x, muzzle.y, muzzle.z);
                WriteVector(ref writer, hitPoint.x, hitPoint.y, hitPoint.z);
                NetworkManager.Singleton.CustomMessagingManager.SendNamedMessageToAll(MSG_COURIER_GUN, writer);
            }
            finally
            {
                writer.Dispose();
            }
        }

        // #500: host to all. Payload: ulong enemy NetworkObjectId, Vector3 drone position.
        private static void BroadcastEnemyDroneAttack(EnemyAI enemy, Vector3 dronePosition)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;
            if (NetworkManager.Singleton.CustomMessagingManager == null) return;
            if (enemy.NetworkObject == null) return;

            FastBufferWriter writer = new FastBufferWriter(sizeof(ulong) + sizeof(float) * 3, Allocator.Temp);
            try
            {
                writer.WriteValueSafe(enemy.NetworkObjectId);
                WriteVector(ref writer, dronePosition.x, dronePosition.y, dronePosition.z);
                NetworkManager.Singleton.CustomMessagingManager.SendNamedMessageToAll(MSG_COURIER_ENEMY_ATTACK, writer);
            }
            finally
            {
                writer.Dispose();
            }
        }

        private const int MANUAL_POSE_BYTES = sizeof(int) * 3 + sizeof(float) * 4;
        private const int MANUAL_PICKUP_BYTES = sizeof(int) * 2 + sizeof(ulong) + sizeof(float) * 6;

        private static void WriteManualPosePayload(
            ref FastBufferWriter writer, int playerId, int activeFlag, int insideFlag, Vector3 position, float yaw)
        {
            writer.WriteValueSafe(playerId);
            writer.WriteValueSafe(activeFlag);
            writer.WriteValueSafe(insideFlag);
            WriteVector(ref writer, position.x, position.y, position.z);
            writer.WriteValueSafe(yaw);
        }

        private static void WriteManualPickupPayload(
            ref FastBufferWriter writer, int playerId, int insideFlag, ulong itemId, Vector3 pickup, Vector3 drop)
        {
            writer.WriteValueSafe(playerId);
            writer.WriteValueSafe(insideFlag);
            writer.WriteValueSafe(itemId);
            WriteVector(ref writer, pickup.x, pickup.y, pickup.z);
            WriteVector(ref writer, drop.x, drop.y, drop.z);
        }

        /// <summary>
        /// Netcode has no client-to-all primitive - SendNamedMessageToAll reads ConnectedClientsIds,
        /// whose getter throws off-host, so a client pilot's pose never left its own machine. The
        /// host broadcasts; a client sends to the host, which relays (see OnReceiveManualPose).
        /// </summary>
        private static void BroadcastManualPose(bool active)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsClient) return;
            CustomMessagingManager messaging = network.CustomMessagingManager;
            if (messaging == null) return;

            Vector3 position = _droneVisual != null ? _droneVisual.transform.position : Vector3.zero;
            FastBufferWriter writer = new FastBufferWriter(MANUAL_POSE_BYTES, Allocator.Temp);
            try
            {
                WriteManualPosePayload(
                    ref writer,
                    _manualControlPlayerId >= 0 ? _manualControlPlayerId : _ownerPlayerId,
                    active ? 1 : 0,
                    _droneIsInside ? 1 : 0,
                    position,
                    _manualYaw);
                if (network.IsServer)
                    messaging.SendNamedMessageToAll(MSG_COURIER_MANUAL_POSE, writer);
                else
                    messaging.SendNamedMessage(MSG_COURIER_MANUAL_POSE, NetworkManager.ServerClientId, writer);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"CourierDronePatch: manual pose send failed: {ex.Message}");
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void RelayManualPose(
            ulong excludeClientId, int playerId, int activeFlag, int insideFlag, Vector3 position, float yaw)
        {
            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messaging = network?.CustomMessagingManager;
            if (network == null || messaging == null || !network.IsServer) return;

            foreach (ulong clientId in network.ConnectedClientsIds)
            {
                if (clientId == excludeClientId || clientId == network.LocalClientId)
                    continue;

                FastBufferWriter writer = new FastBufferWriter(MANUAL_POSE_BYTES, Allocator.Temp);
                try
                {
                    WriteManualPosePayload(ref writer, playerId, activeFlag, insideFlag, position, yaw);
                    messaging.SendNamedMessage(MSG_COURIER_MANUAL_POSE, clientId, writer);
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogWarning($"CourierDronePatch: manual pose relay to {clientId} failed: {ex.Message}");
                }
                finally
                {
                    writer.Dispose();
                }
            }
        }

        private static void BroadcastManualPickup(CourierItemMove move)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsClient) return;
            CustomMessagingManager messaging = network.CustomMessagingManager;
            if (messaging == null) return;

            FastBufferWriter writer = new FastBufferWriter(MANUAL_PICKUP_BYTES, Allocator.Temp);
            try
            {
                WriteManualPickupPayload(
                    ref writer,
                    _manualControlPlayerId >= 0 ? _manualControlPlayerId : _ownerPlayerId,
                    move.PickupIsInFactory ? 1 : 0,
                    move.NetworkObjectId,
                    move.PickupPosition,
                    move.DropPosition);
                if (network.IsServer)
                    messaging.SendNamedMessageToAll(MSG_COURIER_MANUAL_PICKUP, writer);
                else
                    messaging.SendNamedMessage(MSG_COURIER_MANUAL_PICKUP, NetworkManager.ServerClientId, writer);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"CourierDronePatch: manual pickup send failed: {ex.Message}");
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void RelayManualPickup(
            ulong excludeClientId, int playerId, int insideFlag, ulong itemId, Vector3 pickup, Vector3 drop)
        {
            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messaging = network?.CustomMessagingManager;
            if (network == null || messaging == null || !network.IsServer) return;

            foreach (ulong clientId in network.ConnectedClientsIds)
            {
                if (clientId == excludeClientId || clientId == network.LocalClientId)
                    continue;

                FastBufferWriter writer = new FastBufferWriter(MANUAL_PICKUP_BYTES, Allocator.Temp);
                try
                {
                    WriteManualPickupPayload(ref writer, playerId, insideFlag, itemId, pickup, drop);
                    messaging.SendNamedMessage(MSG_COURIER_MANUAL_PICKUP, clientId, writer);
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogWarning($"CourierDronePatch: manual pickup relay to {clientId} failed: {ex.Message}");
                }
                finally
                {
                    writer.Dispose();
                }
            }
        }

        // #701 layout: int fireKind, Vector3 aim direction. The host takes the shooter from the connection.
        private static void SendManualFireRequest(ManualFireKind fireKind, Vector3 aim)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsClient) return;
            if (NetworkManager.Singleton.CustomMessagingManager == null) return;

            FastBufferWriter writer = new FastBufferWriter(sizeof(int) + sizeof(float) * 3, Allocator.Temp);
            try
            {
                writer.WriteValueSafe((int)fireKind);
                WriteVector(ref writer, aim.x, aim.y, aim.z);
                NetworkManager.Singleton.CustomMessagingManager.SendNamedMessage(
                    MSG_COURIER_MANUAL_FIRE,
                    NetworkManager.ServerClientId,
                    writer);
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void OnReceiveCommand(ulong senderClientId, FastBufferReader reader)
        {
            if (!IsServerBroadcast(MSG_COURIER_COMMAND, senderClientId))
                return;

            try
            {
                int commandType;
                int playerId;
                int courierTier;
                int flags;
                int droneSideFlag;
                reader.ReadValueSafe(out commandType);
                // #806 S8: only SUMMON, SEND HOME, PILOT and Recall ride this channel; anything else
                // (a pointer order, the retired 2 and 3, a newer host's value) is dropped before the
                // drone's side, owner or guard anchor is touched.
                if (!DroneRules.IsCommandChannelType(commandType))
                {
                    WarnUnknownCourierValue(MSG_COURIER_COMMAND, "type", commandType);
                    return;
                }

                reader.ReadValueSafe(out playerId);
                reader.ReadValueSafe(out courierTier);
                reader.ReadValueSafe(out flags);
                reader.ReadValueSafe(out droneSideFlag);

                CourierCommand command = new CourierCommand
                {
                    Type = (CourierCommandType)commandType,
                    PlayerId = playerId,
                    CourierTier = courierTier,
                    PlayerWasInside = (flags & 1) != 0,
                    DropIsInShip = (flags & 2) != 0,
                    DropIsInFactory = (flags & 4) != 0,
                    DroneStartPosition = ReadVector(ref reader),
                    OutsideEntrancePosition = ReadVector(ref reader),
                    InsideEntrancePosition = ReadVector(ref reader),
                    DropPosition = ReadVector(ref reader)
                };
                command.EntrancePosition = command.PlayerWasInside
                    ? FirstNonZero(command.InsideEntrancePosition, command.OutsideEntrancePosition)
                    : FirstNonZero(command.OutsideEntrancePosition, command.InsideEntrancePosition);
                // The side this peer's drone was on before a SEND HOME or Recall takes the host's,
                // for the start placement's side check (PrepareExistingVisualStart).
                command.LocalSideKnown = true;
                command.LocalDroneWasInside = _droneIsInside;

                // #782: an order that flies the drone from the host's start position takes the host's
                // side too; #806 S8: a recall starts from there as well.
                if (_droneVisual == null || command.Type == CourierCommandType.SendHome || command.Type == CourierCommandType.Recall)
                    _droneIsInside = droneSideFlag != 0;
                ApplyCommand(command);
                // #701 S9: an order that found no drone here (a joiner inside the late-join delay)
                // must not block the State that creates it.
                if (_droneVisual != null || command.Type == CourierCommandType.Spawn)
                    _droneCommandSeen = true;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"CourierDronePatch: malformed command: {ex.Message}");
            }
        }

        /// <summary>
        /// #701 S9: decodes the DroneRules.StateSnapshot block BroadcastDroneState wrote and applies
        /// owner, owner tier and guard anchor with the rest of the state.
        /// </summary>
        private static void OnReceiveState(ulong senderClientId, FastBufferReader reader)
        {
            if (!IsServerBroadcast(MSG_COURIER_STATE, senderClientId))
                return;

            try
            {
                int length;
                reader.ReadValueSafe(out length);
                if (length < DroneRules.SnapshotByteSize || length > reader.Length - reader.Position)
                {
                    Plugin.Log?.LogWarning($"CourierDronePatch: state sync of {length} bytes, expected {DroneRules.SnapshotByteSize}.");
                    return;
                }

                byte[] buffer = SnapshotReceiveBuffer;
                reader.ReadBytesSafe(ref buffer, DroneRules.SnapshotByteSize);
                if (!DroneRules.TryDecodeSnapshot(buffer, DroneRules.SnapshotByteSize, out DroneRules.StateSnapshot snapshot))
                {
                    Plugin.Log?.LogWarning("CourierDronePatch: state sync with an unknown snapshot version.");
                    return;
                }

                // #806 S8: a mode this build does not know (the retired 4, or a newer host) is ignored
                // whole; nothing of it is applied.
                if (!DroneRules.IsKnownDroneMode(snapshot.Mode))
                {
                    WarnUnknownCourierValue(MSG_COURIER_STATE, "mode", snapshot.Mode);
                    return;
                }

                // Every valid State this peer accepts counts once, before what it does with it.
                _movementCounters.RecordStateReceived();
                Vector3 groundPosition = new Vector3(snapshot.X, snapshot.Y, snapshot.Z);
                bool wasDestroyed = _droneDestroyedThisRound;
                // #701 S9: a SEND HOME flight this peer runs itself sets mode, side and position when
                // it lands; the host's State from its own, slightly earlier landing must not cut that
                // flight short.
                bool ownFlight = IsOwnFlightRunning();
                bool parkedByState = false;
                // The drone's own ground and side before this State, which the parked placement
                // measures from.
                Vector3 previousGround = _droneGroundPosition;
                bool previousInside = _droneIsInside;
                _droneHealth = Mathf.Clamp(snapshot.Health, 0, DRONE_MAX_HEALTH);
                _droneDestroyedThisRound = snapshot.Destroyed;
                if (!ownFlight)
                {
                    DroneMode snapshotMode = (DroneMode)snapshot.Mode;
                    DroneMode previousMode = _mode;
                    // A follow or guard State while this peer's follow entrance crossing owns
                    // placement goes to that crossing (ApplyCrossingState); it never writes the ground or side
                    // the crossing owns.
                    bool crossingState = IsFollowCrossingStateTarget(snapshotMode, previousMode);
                    // #782: a follow that just crossed to its target's side keeps that side and
                    // position against a host State from before the host's own crossing.
                    bool keepLocalSide = !crossingState && ShouldKeepLocalFollowSide(snapshot.Inside, snapshotMode);
                    // A follow or guard State reaching a peer whose own follow of that mode
                    // runs corrects that follow (ApplyFollowStateCorrection); a direct write of its ground was
                    // turned into a visible jump by the next follow frame.
                    bool followCorrection = !crossingState
                        && !keepLocalSide
                        && groundPosition != Vector3.zero
                        && IsFollowStateCorrectionTarget(snapshotMode, previousMode);
                    if (!keepLocalSide && !crossingState)
                    {
                        LogHostStateSnap(groundPosition, snapshot.Inside, snapshotMode, ownFlight);
                        if (!followCorrection)
                            _droneIsInside = snapshot.Inside;
                    }
                    _mode = snapshotMode;
                    if (crossingState)
                    {
                        ApplyCrossingState(groundPosition, snapshot.Inside);
                    }
                    else if (followCorrection)
                    {
                        ApplyFollowStateCorrection(groundPosition, snapshot.Inside);
                    }
                    else if (!keepLocalSide && groundPosition != Vector3.zero)
                    {
                        _droneGroundPosition = groundPosition;
                    }

                    // A State that changes the mode ends the flown correction and the host-State
                    // hold of the follow it left.
                    if (_mode != previousMode)
                    {
                        ClearStateCorrection();
                        ClearFollowHostStateHold();
                    }

                    parkedByState = _mode == DroneMode.ParkedAtShip
                        && previousMode != DroneMode.ParkedAtShip
                        && groundPosition != Vector3.zero;
                }

                _ownerPlayerId = snapshot.OwnerPlayerId >= 0 ? snapshot.OwnerPlayerId : DroneRules.NoOwner;
                _ownerCourierTier = _ownerPlayerId >= 0 ? Mathf.Clamp(snapshot.OwnerTier, 0, 3) : 0;
                _guardAnchorPlayerId = snapshot.GuardAnchorPlayerId >= 0 ? snapshot.GuardAnchorPlayerId : -1;

                if (_droneDestroyedThisRound)
                {
                    DestroyDroneLocal(dropCargo: !wasDestroyed, notifyOwner: false);
                    return;
                }

                if (_mode == DroneMode.NotSpawned)
                {
                    // #701 S9: the host has no drone out. A drone this peer still shows with no
                    // flight of its own to end it, such as a late joiner's held drone, goes too; its
                    // cargo is released where it hangs.
                    if (_droneVisual != null)
                    {
                        StopManualControl(resumeDrone: false, notifyOwner: false);
                        _routeVersion++;
                        ReleaseCarriedItems();
                        ClearPointerTargetState();
                        TearDownUndeployedDrone();
                    }

                    return;
                }

                // #806 S8: a drone this peer holds without flying its own SEND HOME (a late joiner's,
                // or one whose own flight already ended) goes to the host's parked spot and stays.
                if (parkedByState && _droneVisual != null)
                {
                    _routeVersion++;
                    _isFollowingPlayer = false;
                    // An existing visual reaches the parked spot through the State classifier
                    // (PlaceParkedDroneByState), never a far set.
                    PlaceParkedDroneByState(groundPosition, snapshot.Inside, previousGround, previousInside);
                }

                TryCreateLateJoinDroneVisual(groundPosition);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"CourierDronePatch: malformed state sync: {ex.Message}");
            }
        }

        /// <summary>
        /// #701 S9: a peer that joined after the drone was deployed has no drone of its own, so the
        /// first State it receives creates the visual at the snapshot position and resumes the follow
        /// loop for IDLE/GUARD. Any other mode (a drone parked at the ship included) holds there until
        /// the next command or state, and a State with no drone out removes it (OnReceiveState). A
        /// peer a command left with a drone, or that saw a SUMMON, never resurrects one from State.
        /// </summary>
        private static void TryCreateLateJoinDroneVisual(Vector3 groundPosition)
        {
            if (_droneCommandSeen || _droneVisual != null || _mode == DroneMode.NotSpawned || groundPosition == Vector3.zero)
                return;

            _droneCommandSeen = true;
            DroneMode mode = _mode;
            EnsureDroneVisualAt(groundPosition);
            if (mode == DroneMode.IdleAtPlayer)
                StartIdleFollow(++_routeVersion);
            else if (mode == DroneMode.GuardingPlayer)
                BeginGuardFollow();
        }

        private static void OnReceiveDeath(ulong senderClientId, FastBufferReader reader)
        {
            if (!IsServerBroadcast(MSG_COURIER_DEATH, senderClientId))
                return;

            try
            {
                int insideFlag;
                reader.ReadValueSafe(out insideFlag);
                Vector3 groundPosition = ReadVector(ref reader);

                bool wasDestroyed = _droneDestroyedThisRound;
                _droneHealth = 0;
                _droneDestroyedThisRound = true;
                _droneIsInside = insideFlag != 0;
                if (groundPosition != Vector3.zero)
                    _droneGroundPosition = groundPosition;

                DestroyDroneLocal(dropCargo: !wasDestroyed, notifyOwner: false);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"CourierDronePatch: malformed death sync: {ex.Message}");
            }
        }

        private static void OnReceiveHit(ulong senderClientId, FastBufferReader reader)
        {
            if (!IsServerBroadcast(MSG_COURIER_HIT, senderClientId))
                return;

            try
            {
                int damageAmount;
                bool bigHit;
                int healthAfter;
                reader.ReadValueSafe(out damageAmount);
                reader.ReadValueSafe(out bigHit);
                reader.ReadValueSafe(out healthAfter);

                _droneHealth = Mathf.Clamp(healthAfter, 0, DRONE_MAX_HEALTH);
                PlayDroneHitLocal(damageAmount, bigHit, _droneHealth);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"CourierDronePatch: malformed hit sync: {ex.Message}");
            }
        }

        private static void OnReceiveFlame(ulong senderClientId, FastBufferReader reader)
        {
            if (!IsServerBroadcast(MSG_COURIER_FLAME, senderClientId))
                return;

            try
            {
                Vector3 origin = ReadVector(ref reader);
                Vector3 aim = ReadVector(ref reader);
                PlayDroneFlameLocal(aim, relayed: true, relayedHostOrigin: origin);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"CourierDronePatch: malformed flame sync: {ex.Message}");
            }
        }

        private static void OnReceiveGun(ulong senderClientId, FastBufferReader reader)
        {
            if (!IsServerBroadcast(MSG_COURIER_GUN, senderClientId))
                return;

            try
            {
                Vector3 muzzle = ReadVector(ref reader);
                Vector3 hitPoint = ReadVector(ref reader);
                PlayDroneGunLocal(muzzle, hitPoint);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"CourierDronePatch: malformed gun sync: {ex.Message}");
            }
        }

        private static void OnReceiveEnemyAttack(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            // Host-authored only, and the host already played it before broadcasting.
            if (network == null || senderClientId != NetworkManager.ServerClientId || network.IsServer)
                return;

            ulong enemyId;
            Vector3 dronePosition;
            try
            {
                reader.ReadValueSafe(out enemyId);
                dronePosition = ReadVector(ref reader);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"CourierDronePatch: malformed enemy attack sync: {ex.Message}");
                return;
            }

            if (network.SpawnManager == null
                || !network.SpawnManager.SpawnedObjects.TryGetValue(enemyId, out NetworkObject networkObject)
                || networkObject == null)
                return;

            EnemyAI enemy = networkObject.GetComponent<EnemyAI>();
            if (enemy == null || enemy.isEnemyDead)
                return;

            DroneAttacker attacker = ResolveDroneAttacker(enemy);
            if (attacker == DroneAttacker.None || attacker == DroneAttacker.MouthDog)
                return;

            PlayEnemyDroneAttackLocal(enemy, attacker, dronePosition);
        }

        private static void OnReceiveManualPose(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || senderClientId == network.LocalClientId)
                return;
            // #500: off-host a pose is the server's broadcast or relay, never another sender.
            if (!network.IsServer && senderClientId != NetworkManager.ServerClientId)
                return;

            try
            {
                int playerId;
                int activeFlag;
                int insideFlag;
                reader.ReadValueSafe(out playerId);
                reader.ReadValueSafe(out activeFlag);
                reader.ReadValueSafe(out insideFlag);
                Vector3 position = ReadVector(ref reader);
                float yaw;
                reader.ReadValueSafe(out yaw);

                // #500: the host takes a pose only from the player it handed the pilot link to (an
                // active one also needs that player's synced Courier tier 3), then relays it.
                if (network.IsServer)
                {
                    PlayerControllerB sender = ResolvePlayerByActualClientId(senderClientId);
                    if (!IsFromHostPilot(MSG_COURIER_MANUAL_POSE, senderClientId, sender, requirePilotTier: activeFlag != 0))
                        return;

                    playerId = (int)sender.playerClientId;
                    RelayManualPose(senderClientId, playerId, activeFlag, insideFlag, position, yaw);
                    // F-DRONE-6: the watchdog's liveness signal. Stamped on the host only, from the
                    // validated pilot, so a silent pilot times out and the link is released.
                    _lastManualPoseAt = activeFlag != 0 ? Time.time : 0f;
                }

                if (_manualControlActive)
                    return;

                if (activeFlag == 0)
                {
                    if (_mode == DroneMode.ManualControl && _droneVisual != null && !_droneDestroyedThisRound)
                    {
                        _mode = DroneMode.IdleAtPlayer;
                        StartIdleFollow(++_routeVersion);
                    }
                    return;
                }

                if (_droneDestroyedThisRound || position == Vector3.zero)
                    return;

                bool createdVisual = _droneVisual == null;
                if (createdVisual)
                    EnsureDroneVisualAt(ResampleGroundPoint(position, _droneGroundPosition));

                SetDroneOwner(playerId, 3);
                _mode = DroneMode.ManualControl;
                Vector3 previous = _droneVisual.transform.position;
                // The pose is the copy's target; a gap over the visible step is flown each frame
                // (TickPilotPoseFollowOncePerFrame) or relocated hidden, never set in one frame.
                ApplyPilotPose(position, insideFlag != 0, createdVisual);
                Quaternion desired = Quaternion.Euler(0f, yaw, 0f);
                _droneVisual.transform.rotation = Quaternion.Slerp(_droneVisual.transform.rotation, desired, Mathf.Clamp01(Time.deltaTime * VISUAL_TURN_SPEED));
                if ((position - previous).sqrMagnitude > 0.001f)
                    FaceTravelDirection(_droneVisual.transform, position.x - previous.x, position.y - previous.y, position.z - previous.z);
                UpdateCarriedItemTransforms();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"CourierDronePatch: malformed manual pose sync: {ex.Message}");
            }
        }

        /// <summary>
        /// A pilot pose this peer shows (not its own pilot's) is stored as the latest, then the gap
        /// from the copy to it is classified (DroneMovementRules.ClassifyCorrection, the line taken as clear):
        /// within VisibleStepMaxMeters the copy is set there as before; a gap it may fly is closed each frame by
        /// TickPilotPoseFollowOncePerFrame; a farther one (another side or level) is a hidden relocation. A new
        /// copy (its first pose) is set there as before; a copy being relocated takes the latest pose when placed.
        /// </summary>
        private static void ApplyPilotPose(Vector3 position, bool poseInside, bool createdVisual)
        {
            _pilotPoseTarget = position;
            _pilotPoseGround = ResolveManualGroundPosition(position);
            _pilotPoseInside = poseInside;
            if (IsHiddenRelocationRunning())
                return;

            Vector3 current = _droneVisual.transform.position;
            float gap = Vector3.Distance(current, position);
            DroneMovementRules.CorrectionAction action = DroneMovementRules.CorrectionAction.Ignore;
            if (!createdVisual)
            {
                action = DroneMovementRules.ClassifyCorrection(HorizontalDistance(current, position), position.y - current.y, poseInside != _droneIsInside, true);
                // A gap the classifier ignores across but not in height is flown, not set.
                if (action == DroneMovementRules.CorrectionAction.Ignore && gap > DroneMovementRules.VisibleStepMaxMeters)
                    action = DroneMovementRules.CorrectionAction.Fly;
            }

            if (action == DroneMovementRules.CorrectionAction.HiddenRelocate)
            {
                _pilotPoseFollowing = false;
                RequestHiddenRelocation(_pilotPoseGround, poseInside, "pilot pose", null, toPilotPose: true);
                return;
            }

            _droneIsInside = poseInside;
            if (action == DroneMovementRules.CorrectionAction.Fly)
            {
                _pilotPoseGapAtReceipt = gap;
                _pilotPoseFollowing = true;
                return;
            }

            _pilotPoseFollowing = false;
            _droneVisual.transform.position = position;
            _droneGroundPosition = _pilotPoseGround;
            if (!createdVisual)
                _movementCounters.RecordVisibleCorrection(gap);
        }

        /// <summary>
        /// Once per frame on every peer (PostPlayerUpdate): a piloted drone this peer only shows flies
        /// toward the latest pose it got by DroneMovementRules.PoseFollowStepMeters, at most VisibleStepMaxMeters
        /// a frame; its ground is the floor under it until it reaches the pose. It ends when the drone is no
        /// longer piloted from elsewhere. The rotation stays with the pose receipt.
        /// </summary>
        private static void TickPilotPoseFollowOncePerFrame()
        {
            if (_lastPilotPoseFollowFrame == Time.frameCount)
                return;

            _lastPilotPoseFollowFrame = Time.frameCount;
            if (!_pilotPoseFollowing)
                return;
            if (_manualControlActive || _mode != DroneMode.ManualControl || _droneVisual == null || _droneDestroyedThisRound)
            {
                _pilotPoseFollowing = false;
                return;
            }
            if (IsHiddenRelocationRunning())
                return;

            Transform root = _droneVisual.transform;
            Vector3 position = root.position;
            Vector3 toPose = _pilotPoseTarget - position;
            float remaining = toPose.magnitude;
            float step = Mathf.Min(
                DroneMovementRules.PoseFollowStepMeters(remaining, _pilotPoseGapAtReceipt, Time.deltaTime, MANUAL_POSE_SYNC_INTERVAL),
                DroneMovementRules.VisibleStepMaxMeters);
            if (remaining <= CORRECTION_DONE_METERS || step >= remaining)
            {
                root.position = _pilotPoseTarget;
                _droneGroundPosition = _pilotPoseGround;
                _pilotPoseFollowing = false;
                _movementCounters.RecordVisibleCorrection(remaining);
                UpdateCarriedItemTransforms();
                return;
            }

            if (step <= 0f)
                return;

            Vector3 next = position + toPose * (step / remaining);
            root.position = next;
            _droneGroundPosition = ResolveManualGroundPosition(next);
            _movementCounters.RecordVisibleCorrection(step);
            UpdateCarriedItemTransforms();
        }

        private static void OnReceiveManualPickup(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || senderClientId == network.LocalClientId)
                return;
            // #500: off-host a pickup is the server's broadcast or relay, never another sender.
            if (!network.IsServer && senderClientId != NetworkManager.ServerClientId)
                return;

            try
            {
                int playerId;
                int insideFlag;
                ulong itemId;
                reader.ReadValueSafe(out playerId);
                reader.ReadValueSafe(out insideFlag);
                reader.ReadValueSafe(out itemId);
                Vector3 pickup = ReadVector(ref reader);
                Vector3 drop = ReadVector(ref reader);

                // The pilot id in the payload is attacker-controlled; the host substitutes the
                // player behind the connection the message arrived on, accepts it only from the
                // player it handed the pilot link to (#500), then fans it out.
                if (network.IsServer)
                {
                    PlayerControllerB sender = ResolvePlayerByActualClientId(senderClientId);
                    if (!IsFromHostPilot(MSG_COURIER_MANUAL_PICKUP, senderClientId, sender, requirePilotTier: false))
                        return;

                    playerId = (int)sender.playerClientId;
                    RelayManualPickup(senderClientId, playerId, insideFlag, itemId, pickup, drop);
                }

                if (_droneDestroyedThisRound || IsCargoWeightFull() || IsAlreadyCarried(itemId))
                    return;

                GrabbableObject item = ResolveItem(itemId);
                if (item == null || WouldExceedCargoWeight(item, GetCarriedCargoWeightPounds()))
                    return;

                SetDroneOwner(playerId, 0);
                _droneIsInside = insideFlag != 0;
                CourierItemMove move = new CourierItemMove(itemId, pickup, drop, _droneIsInside);
                _manualPickupLockedUntil = Time.time + MANUAL_PICKUP_LOCK_SECONDS;
                StartCoroutineOnAvailableHost(MagnetPickUpScrap(move, move.PickupIsInFactory, item, _routeVersion));
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"CourierDronePatch: malformed manual pickup sync: {ex.Message}");
            }
        }

        private static void OnReceiveManualFire(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer)
                return;

            try
            {
                // #701 layout: int fireKind, Vector3 aim direction. The shooter is the player behind the
                // connection; HandleManualFireRequest requires that player to hold the link at the
                // synced Courier tier 3.
                int fireKind;
                reader.ReadValueSafe(out fireKind);
                Vector3 aim = ReadVector(ref reader);

                PlayerControllerB player = ResolvePlayerByActualClientId(senderClientId);
                if (player == null)
                {
                    WarnRefusedCourierMessage(MSG_COURIER_MANUAL_FIRE, senderClientId);
                    return;
                }

                HandleManualFireRequest(
                    (int)player.playerClientId, ResolveServerCourierTier(senderClientId), (ManualFireKind)fireKind, aim);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"CourierDronePatch: malformed manual fire request: {ex.Message}");
            }
        }
#pragma warning restore Harmony003

        private static int BuildCommandFlags(CourierCommand command)
        {
            int flags = 0;
            if (command.PlayerWasInside) flags |= 1;
            if (command.DropIsInShip) flags |= 2;
            if (command.DropIsInFactory) flags |= 4;
            return flags;
        }

        private static void WriteVector(ref FastBufferWriter writer, float x, float y, float z)
        {
            writer.WriteValueSafe(x);
            writer.WriteValueSafe(y);
            writer.WriteValueSafe(z);
        }

        private static Vector3 ReadVector(ref FastBufferReader reader)
        {
            float x, y, z;
            reader.ReadValueSafe(out x);
            reader.ReadValueSafe(out y);
            reader.ReadValueSafe(out z);
            return new Vector3(x, y, z);
        }

        private enum ManualFireKind
        {
            Flame = 1
        }

        private struct PointerTarget
        {
            internal DroneRules.PointerTargetKind Kind;
            internal NetworkObjectReference TargetReference;
            internal Color ReticleColor;
            internal UnityEngine.Object Source;
            internal bool ScrapFits;
            internal string TeammateName;

            internal bool IsValid => Kind != DroneRules.PointerTargetKind.None;
        }

        private sealed class CourierCommand
        {
            internal CourierCommandType Type;
            internal int CourierTier;
            internal int PlayerId = -1;
            internal bool PlayerWasInside;
            internal bool DropIsInShip;
            internal bool DropIsInFactory;
            internal Vector3 DroneStartPosition;
            internal Vector3 EntrancePosition;
            internal Vector3 OutsideEntrancePosition;
            internal Vector3 InsideEntrancePosition;
            internal Vector3 DropPosition;
            // Local only (never on the wire): the side this peer's drone was on before
            // OnReceiveCommand gave it the host's; the host's own orders leave LocalSideKnown false.
            internal bool LocalSideKnown;
            internal bool LocalDroneWasInside;
        }

        private sealed class MainEntranceRoute
        {
            internal Vector3 OutsidePosition;
            internal Vector3 InsidePosition;
        }

        private struct CourierItemMove
        {
            internal readonly ulong NetworkObjectId;
            internal readonly Vector3 PickupPosition;
            internal readonly Vector3 DropPosition;
            internal readonly bool PickupIsInFactory;

            internal CourierItemMove(ulong networkObjectId, Vector3 pickupPosition, Vector3 dropPosition, bool pickupIsInFactory)
            {
                NetworkObjectId = networkObjectId;
                PickupPosition = pickupPosition;
                DropPosition = dropPosition;
                PickupIsInFactory = pickupIsInFactory;
            }
        }

        private struct RendererPresentationState
        {
            internal readonly Renderer Renderer;
            internal readonly bool Enabled;
            internal readonly UnityEngine.Rendering.ShadowCastingMode ShadowCastingMode;
            internal readonly int Layer;

            internal RendererPresentationState(Renderer renderer, bool enabled, UnityEngine.Rendering.ShadowCastingMode shadowCastingMode, int layer)
            {
                Renderer = renderer;
                Enabled = enabled;
                ShadowCastingMode = shadowCastingMode;
                Layer = layer;
            }
        }

        private struct CarriedCourierItem
        {
            internal readonly CourierItemMove Move;
            internal readonly GrabbableObject Item;
            internal readonly Vector3 WorldScale;
            internal readonly Vector3 CarryOffset;
            internal readonly Quaternion CarryLocalRotation;
            internal readonly bool BodyWasKinematic;
            internal readonly bool BodyUsedGravity;

            internal CarriedCourierItem(CourierItemMove move, GrabbableObject item, Vector3 worldScale, Vector3 carryOffset, Quaternion carryLocalRotation, bool bodyWasKinematic, bool bodyUsedGravity)
            {
                Move = move;
                Item = item;
                WorldScale = worldScale;
                CarryOffset = carryOffset;
                CarryLocalRotation = carryLocalRotation;
                BodyWasKinematic = bodyWasKinematic;
                BodyUsedGravity = bodyUsedGravity;
            }
        }
    }
}
