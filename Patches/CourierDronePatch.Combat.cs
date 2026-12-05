using System;
using System.Collections;
using System.Collections.Generic;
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
        [HarmonyPatch(typeof(EnemyAI), nameof(EnemyAI.DoAIInterval))]
        [HarmonyPostfix]
        private static void PostEnemyDoAIInterval(EnemyAI __instance)
        {
            try
            {
                if (!IsServerAuthority() || __instance == null)
                    return;
                // #806 S8: with no drone to pull toward and nobody pulled, nothing to do.
                if (PulledEnemies.Count == 0 && !CanDroneBeDamaged())
                    return;
                // #500: a lunging dog keeps the destination its own EnterLunge set (MouthDogAI.cs:516-520);
                // neither pull nor release touches it until the lunge ends.
                if (__instance is MouthDogAI lungingDog && lungingDog.inLunge)
                    return;

                if (TryPullEnemyTowardDrone(__instance))
                    return;
                // #806 S8: the first interval the pull no longer applies hands the enemy back.
                ReleasePulledEnemy(__instance);
            }
            catch (Exception ex)
            {
                string enemyName = __instance != null ? __instance.GetType().Name : "<null>";
                Plugin.Log?.LogDebug($"Courier Drone enemy DoAIInterval postfix skipped for {enemyName}: {ex.Message}");
            }
        }

        private static bool TryPullEnemyTowardDrone(EnemyAI enemy)
        {
            if (enemy.isEnemyDead || !CanDroneBeDamaged())
                return false;
            // F-DRONE-4 / #806 S8: a retreating drone pulls nobody; the next interval hands pulled enemies back.
            if (IsCombatRetreatActive())
                return false;
            // #500: only enemies with a drone attack are pulled toward it.
            DroneAttacker attacker = ResolveDroneAttacker(enemy);
            if (attacker == DroneAttacker.None)
                return false;
            // F-DRONE-7: bare proximity used to be enough to hijack an enemy, so an enemy walking
            // at the crew was re-targeted between the player and the drone every AI interval.
            // Only an enemy the drone attacked, one a pointer order named, or (#806 S8) one that
            // saw (the eyeless dog: heard) the drone with no player nearer may be pulled.
            if (!EnemySharesDroneSpace(enemy))
                return false;
            DronePullSource source = IsDroneAttackThreat(enemy)
                ? DronePullSource.Attack
                : IsDroneSightThreat(enemy) ? DronePullSource.Sight : DronePullSource.None;
            if (source == DronePullSource.None)
                return false;
            // #806 S8 F2/F3/F4: a sight mark never overrides a vanilla retreat or hold, a parked drone pulls
            // nobody, and an enemy that found no path to the drone is left alone for a while.
            if (!DroneCombatRules.AllowsPull(
                    source,
                    _mode == DroneMode.ParkedAtShip,
                    IsEnemyPullCoolingDown(enemy),
                    attacker,
                    enemy.currentBehaviourStateIndex,
                    ReadDroneEnemyFlags(enemy, attacker)))
                return false;

            Vector3 dronePosition = GetDroneTargetPosition();
            if (dronePosition == Vector3.zero)
                return false;
            if (PlayerHasPriorityOverDrone(enemy, dronePosition))
                return false;

            // targetPlayer is deliberately left alone: several vanilla AIs read it from their own
            // Update between intervals, and nulling it from outside is what produced NREs inside
            // vanilla code. SetDestinationToPosition alone pulls the enemy for this interval.
            if (SteerEnemyTowardDrone(enemy, dronePosition))
                return true;

            // #806 S8 F4: no complete path; the caller hands it back if it was pulled.
            NoteEnemyCannotReachDrone(enemy, attacker);
            return false;
        }

        private static bool PlayerHasPriorityOverDrone(EnemyAI enemy, Vector3 dronePosition)
        {
            if (enemy is MouthDogAI dog)
                return DogHuntsSomethingCloserThanDrone(dog, dronePosition);

            PlayerControllerB target = enemy != null ? enemy.targetPlayer : null;
            if (target == null || target.isPlayerDead || target.transform == null || enemy.transform == null)
                return false;

            float playerDistanceSqr = (target.transform.position - enemy.transform.position).sqrMagnitude;
            float droneDistanceSqr = (dronePosition - enemy.transform.position).sqrMagnitude;
            return playerDistanceSqr < droneDistanceSqr;
        }

        /// <summary>
        /// #500: the eyeless dog's PlayerHasPriorityOverDrone. MouthDogAI never sets targetPlayer; a
        /// hunting dog chases its noisePositionGuess (MouthDogAI.cs:308-316). A state-2 dog whose guess is
        /// away from the drone and nearer to the dog than the drone is hunting something closer. The
        /// guess is local and unsynced, so only the dog's owner can read it; TryEnrageDogTowardDrone
        /// leaves a dog a client hunts with to that client.
        /// </summary>
        private static bool DogHuntsSomethingCloserThanDrone(MouthDogAI dog, Vector3 dronePosition)
        {
            if (!dog.IsOwner || dog.currentBehaviourStateIndex != 2)
                return false;
            // Still the host's own drone enrage: EnrageDogOnLocalClient set lastHeardNoisePosition to the
            // drone spot (MouthDogAI.cs:504), and the dog's search around that old spot after a lunge
            // (355-365) is not a closer target. Any later noise, howl, hit or stun rewrites
            // lastHeardNoisePosition (424, and 504 from 187, 469 and 594), which restores the priority.
            if (DogDroneEnrageTargetByEnemy.TryGetValue(GetEnemyKey(dog), out Vector3 enrageTarget)
                && (dog.lastHeardNoisePosition - enrageTarget).sqrMagnitude < 0.01f)
                return false;

            Vector3 guess = dog.noisePositionGuess;
            Vector3 dogPosition = dog.transform.position;
            return (guess - dronePosition).sqrMagnitude > DOG_DRONE_GUESS_RADIUS * DOG_DRONE_GUESS_RADIUS
                && (guess - dogPosition).sqrMagnitude < (dronePosition - dogPosition).sqrMagnitude;
        }

        // #500: the eyeless dog's attack on the drone is its real lunge. A dog the host enraged toward
        // the drone (TryEnrageDogTowardDrone) lunges from its own state-2 Update (MouthDogAI.cs:308-316);
        // this turns that lunge onto the drone the way vanilla OnCollideWithEnemy turns the dog toward
        // what it hit before EnterLunge (605-608). Host only, and only for a dog the drone attacked, a
        // pointer order named or (#806 S8) that heard the drone's rotor with no player nearer: a client's
        // lunge, or one at a player's noise that merely landed near the drone, keeps its own aim. A
        // retreating drone takes no swing (PostMouthDogEnterLunge), so its lunges are not turned either.
        [HarmonyPatch(typeof(MouthDogAI), nameof(MouthDogAI.EnterLunge))]
        [HarmonyPrefix]
        private static void PreMouthDogEnterLunge(MouthDogAI __instance)
        {
            if (!IsServerAuthority() || __instance == null || !CanDroneBeDamaged() || !EnemySharesDroneSpace(__instance))
                return;
            if (IsCombatRetreatActive())
                return;
            if (!IsDroneAttackThreat(__instance) && !IsDroneSightThreat(__instance))
                return;

            Vector3 dronePosition = GetDroneTargetPosition();
            if (dronePosition == Vector3.zero)
                return;
            if ((__instance.noisePositionGuess - dronePosition).sqrMagnitude > DOG_DRONE_GUESS_RADIUS * DOG_DRONE_GUESS_RADIUS)
                return;
            // A lunge started next to a live player is vanilla's player-collision lunge; leave it aimed.
            if (IsControlledPlayerNear(__instance.transform.position, DOG_PLAYER_LUNGE_RADIUS))
                return;

            SnapEnemyYawToward(__instance, dronePosition);
        }

        private static bool IsControlledPlayerNear(Vector3 position, float radius)
        {
            StartOfRound round = StartOfRound.Instance;
            PlayerControllerB[] players = round != null ? round.allPlayerScripts : null;
            if (players == null)
                return false;

            float radiusSqr = radius * radius;
            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (player == null || !player.isPlayerControlled || player.isPlayerDead)
                    continue;
                if ((player.transform.position - position).sqrMagnitude <= radiusSqr)
                    return true;
            }

            return false;
        }

        // #500, host only: the lunge EnterLunge just started is a swing at the drone when it is aimed at
        // it. #701: it lands through ResolvePendingDroneSwings once the dog has closed in.
        [HarmonyPatch(typeof(MouthDogAI), nameof(MouthDogAI.EnterLunge))]
        [HarmonyPostfix]
        private static void PostMouthDogEnterLunge(MouthDogAI __instance)
        {
            if (!IsServerAuthority() || __instance == null || !CanDroneBeDamaged())
                return;
            if (!EnemySharesDroneSpace(__instance) || IsCombatRetreatActive())
                return;

            Vector3 dronePosition = GetDroneTargetPosition();
            if (dronePosition == Vector3.zero || !CanEnemyEngageDrone(__instance, DroneAttacker.MouthDog, dronePosition))
                return;

            DroneAttackProfile profile = DroneCombatRules.GetProfile(DroneAttacker.MouthDog);
            Vector3 toDrone = dronePosition - __instance.transform.position;
            if (toDrone.sqrMagnitude > profile.Reach * profile.Reach)
                return;

            toDrone.y = 0f;
            Vector3 forward = __instance.transform.forward;
            forward.y = 0f;
            if (toDrone.sqrMagnitude > 0.001f && Vector3.Angle(forward, toDrone) > DOG_DRONE_LUNGE_MAX_ANGLE)
                return;
            if (!TryConsumeDroneAttackCooldown(__instance, profile.Cooldown))
                return;

            StartPendingDroneSwing(__instance, DroneAttacker.MouthDog);
        }

        /// <summary>
        /// #500 null attacker. Drone flame (F-DRONE-1) and gun hits reach SandSpiderAI.HitEnemy with
        /// a null playerWhoHit, and on the spider's owner vanilla then calls TriggerChaseWithPlayer(null)
        /// (SandSpiderAI.cs:1356), which dereferences it (1269). HitEnemy has already applied the damage
        /// (1349), so declining to chase nobody keeps damage parity and removes the exception.
        /// </summary>
        [HarmonyPatch(typeof(SandSpiderAI), nameof(SandSpiderAI.TriggerChaseWithPlayer))]
        [HarmonyPrefix]
        private static bool PreSandSpiderTriggerChaseWithPlayer(PlayerControllerB playerScript)
        {
            return playerScript != null;
        }

        private static void ResetDroneHealthForRound()
        {
            _droneHealth = DRONE_MAX_HEALTH;
            _droneDestroyedThisRound = false;
            _nextEnemyScanAt = 0f;
            _lastEnemyScanFrame = -1;
            _nextFlameAt = 0f;
            _combatLandedUntil = 0f;
            _magnetPickupActive = false;
            _retreatUntil = 0f;
            _lastManualPoseAt = 0f;
            ClearPointerTargetState();
            DroneThreats.Clear();
            DroneAttackThreats.Clear();
            DroneSightThreats.Clear();
            ReleaseAllPulledEnemies();
            PullUnreachableAtByEnemy.Clear();
            NextDroneHitByEnemy.Clear();
            NextDogEnrageAtByEnemy.Clear();
            DogDroneEnrageTargetByEnemy.Clear();
            ResetDroneCombatState();
        }

        private static bool CanDroneBeDamaged()
        {
            return !_droneDestroyedThisRound
                && _droneHealth > 0
                && _droneVisual != null
                && _droneVisual.activeInHierarchy
                && _mode != DroneMode.NotSpawned;
        }

        // #782: CourierDroneApi seams for Y4NGZCompany's Blacksite soldiers. The hitbox is cached per
        // drone visual; a destroyed visual compares unequal (Unity null), so the cache never goes stale.
        // #806 S8 F5: a miss is cached too, so a visual without a hitbox is searched once, not on every
        // call; a new visual, a destroyed cached hitbox or ResetApiHitboxCache searches again.
        private static GameObject _apiHitboxCacheRoot;
        private static Transform _apiHitboxCache;

        internal static bool TryGetApiDrone(out Vector3 position, out bool inside, out int health, out int maxHealth)
        {
            if (_droneVisual == null || _droneDestroyedThisRound || _mode == DroneMode.NotSpawned)
            {
                position = Vector3.zero;
                inside = false;
                health = 0;
                maxHealth = 0;
                return false;
            }

            position = _droneVisual.transform.position;
            inside = _droneIsInside;
            health = _droneHealth;
            maxHealth = DRONE_MAX_HEALTH;
            return true;
        }

        internal static bool IsApiDroneTargetable()
        {
            return CanDroneBeDamaged();
        }

        // Same gate as ApplyDroneDamage, checked first so true means the damage was applied.
        internal static bool TryApplyApiDroneDamage(int damage, EnemyAI source)
        {
            if (damage <= 0 || !CanDroneBeDamaged() || !IsServerAuthority())
                return false;

            ApplyDroneDamage(damage, source);
            return true;
        }

        internal static Transform GetApiDroneHitbox()
        {
            if (!CanDroneBeDamaged())
                return null;

            GameObject visual = _droneVisual;
            bool hitboxDestroyed = !object.ReferenceEquals(_apiHitboxCache, null) && _apiHitboxCache == null;
            if (_apiHitboxCacheRoot != visual || hitboxDestroyed)
            {
                _apiHitboxCacheRoot = visual;
                _apiHitboxCache = CourierDroneRuntimeAssets.FindDroneHitbox(visual);
            }

            return _apiHitboxCache;
        }

        // #806 S8 F5: EnsureDroneHitbox ran on the shown visual (EnsureDroneVisualAt) and may have created or
        // moved its hitbox; the next GetApiDroneHitbox searches again, a cached miss included.
        private static void ResetApiHitboxCache()
        {
            _apiHitboxCacheRoot = null;
            _apiHitboxCache = null;
        }

        // The attack marks are written on the host only; a client answers false.
        internal static bool IsApiDroneAttackThreat(EnemyAI enemy)
        {
            return enemy != null && IsServerAuthority() && IsDroneAttackThreat(enemy);
        }

        internal static void NotifyDroneAttackedEnemy(EnemyAI enemy)
        {
            if (!IsServerAuthority() || enemy == null || enemy.isEnemyDead || !CanDroneBeDamaged())
                return;
            if (!EnemySharesDroneSpace(enemy))
                return;

            MarkDroneThreat(enemy, DRONE_ATTACK_THREAT_SECONDS, attackedByDrone: true);
        }

        private static void UpdateEnemyDroneAggroScanOncePerFrame()
        {
            if (_lastEnemyScanFrame == Time.frameCount)
                return;

            _lastEnemyScanFrame = Time.frameCount;
            // #701: the tracer fades on every peer; started swings land on the host's next frame.
            UpdateGunTracer();
            ResolvePendingDroneSwings();
            if (Time.time < _nextEnemyScanAt)
                return;

            _nextEnemyScanAt = Time.time + ENEMY_SCAN_INTERVAL;
            if (!IsServerAuthority() || !CanDroneBeDamaged())
                return;

            RoundManager roundManager = RoundManager.Instance;
            if (roundManager == null || roundManager.SpawnedEnemies == null)
                return;

            // #806 S8 A4/A5: enemies see and hear the drone's flying body. Each scan sight-checks the
            // enemies of one of DroneCombatRules.SightSlots phases, so each enemy about once a second.
            // F3/F6: a parked drone is neither seen nor heard; the rotor sounds only while it flies an order.
            Vector3 droneBody = GetDroneBodyPosition();
            bool droneParked = _mode == DroneMode.ParkedAtShip;
            bool rotorAudible = DroneCombatRules.RotorAudible(_mode, IsSummonFlightActive());
            UpdateDroneRotorNoise(droneBody, rotorAudible);
            int sightPhase = _sightScanTick;
            _sightScanTick = (_sightScanTick + 1) % DroneCombatRules.SightSlots;
            bool sightScan = droneBody != Vector3.zero && !IsCombatRetreatActive();
            for (int i = 0; i < roundManager.SpawnedEnemies.Count; i++)
            {
                EnemyAI enemy = roundManager.SpawnedEnemies[i];
                if (enemy == null)
                    continue;

                UpdateEnemyDroneAggro(enemy);
                if (sightScan && (i + sightPhase) % DroneCombatRules.SightSlots == 0)
                    UpdateEnemyDroneSight(enemy, droneBody, droneParked, rotorAudible);
                UpdateEnemyDroneAttack(enemy);
            }

            UpdateDroneCombat(roundManager.SpawnedEnemies);
        }

        private static void UpdateEnemyDroneAggro(EnemyAI enemy)
        {
            if (!IsServerAuthority() || enemy == null || enemy.isEnemyDead || !CanDroneBeDamaged())
                return;
            if (!EnemySharesDroneSpace(enemy))
                return;
            // F-DRONE-4: while it is running for the owner ring the drone neither taunts nor trades.
            if (IsCombatRetreatActive())
                return;

            Vector3 dronePosition = GetDroneTargetPosition();
            if (dronePosition == Vector3.zero)
                return;

            float distanceSqr = (enemy.transform.position - dronePosition).sqrMagnitude;
            if (distanceSqr <= DRONE_PROXIMITY_AGGRO_RADIUS * DRONE_PROXIMITY_AGGRO_RADIUS)
                MarkDroneThreat(enemy, DRONE_PROXIMITY_THREAT_SECONDS);
        }

        /// <summary>
        /// #806 S8 A4, host only, from the 0.25 s scan (each enemy once every DroneCombatRules.SightSlots
        /// scans, never while the drone retreats): a supported enemy with eyes, on the drone's side, that
        /// sees the drone's body through vanilla CheckLineOfSightForPosition (EnemyAI.cs:869: view cone,
        /// proximity sense and a two-way linecast) with no live player on its side as near is marked for
        /// SightThreatSeconds; its AI interval then pulls it toward the drone. The blind eyeless dog hears
        /// the rotor instead (DroneCombatRules.EvaluateDogHearing, vanilla MouthDogAI.DetectNoise's rules)
        /// and gets the same mark, only while <paramref name="rotorAudible"/> (F6). A parked drone
        /// (<paramref name="droneParked"/>, F3) clears every mark, and an enemy that found no path to the
        /// drone (F4) is not marked for DroneCombatRules.PullUnreachableCooldownSeconds. The line test, or
        /// the dog's wall test, runs at most once, and only when every other rule says Mark.
        /// </summary>
        private static void UpdateEnemyDroneSight(EnemyAI enemy, Vector3 droneBody, bool droneParked, bool rotorAudible)
        {
            try
            {
                if (IsEnemyPullCoolingDown(enemy))
                {
                    DroneSightThreats.Remove(GetEnemyKey(enemy));
                    return;
                }

                DroneAttacker attacker = enemy.isEnemyDead ? DroneAttacker.None : ResolveDroneAttacker(enemy);
                bool hears = attacker == DroneAttacker.MouthDog;
                bool supported = attacker != DroneAttacker.None;
                bool targetable = CanDroneBeDamaged();
                bool sameSide = EnemySharesDroneSpace(enemy);
                Vector3 enemyPosition = enemy.transform.position;
                float droneDistance = float.PositiveInfinity;
                float closestPlayerDistance = float.PositiveInfinity;
                if (supported && targetable && !droneParked && sameSide)
                {
                    droneDistance = Vector3.Distance(enemyPosition, droneBody);
                    closestPlayerDistance = ClosestControlledPlayerDistance(enemyPosition, insideFactory: !enemy.isOutside);
                }

                DroneSightDecision decision;
                if (hears)
                {
                    // Vanilla PlayAudibleNoise: inside the closed ship the noise reaches half as far
                    // (RoundManager.cs:3943-3946), and only enemies in the ship (3954-3960).
                    bool noiseInClosedShip = IsNoiseInsideClosedShip(droneBody);
                    decision = DroneCombatRules.EvaluateDogHearing(
                        targetable, droneParked, rotorAudible, sameSide, droneDistance, closestPlayerDistance, _rotorNoiseRepeat,
                        noiseInClosedShip, wallBetween: false);
                    if (decision == DroneSightDecision.Mark)
                    {
                        // A dog outside the closed ship counts as walled off; else the dog's own Room-layer
                        // linecast (MouthDogAI.cs:439).
                        bool wallBetween = (noiseInClosedShip && !enemy.isInsidePlayerShip)
                            || Physics.Linecast(enemyPosition, droneBody, DOG_HEARING_WALL_MASK);
                        decision = DroneCombatRules.EvaluateDogHearing(
                            targetable, droneParked, rotorAudible, sameSide, droneDistance, closestPlayerDistance, _rotorNoiseRepeat,
                            noiseInClosedShip, wallBetween);
                    }
                }
                else
                {
                    decision = DroneCombatRules.EvaluateSight(
                        supported, targetable, droneParked, sameSide, droneDistance, closestPlayerDistance, lineClear: true);
                    if (decision == DroneSightDecision.Mark)
                    {
                        bool lineClear = enemy.CheckLineOfSightForPosition(
                            droneBody,
                            DroneCombatRules.SightViewWidthDegrees,
                            (int)DroneCombatRules.SightRange,
                            DroneCombatRules.SightProximity);
                        decision = DroneCombatRules.EvaluateSight(
                            supported, targetable, droneParked, sameSide, droneDistance, closestPlayerDistance, lineClear);
                    }
                }

                if (decision == DroneSightDecision.Clear)
                {
                    DroneSightThreats.Remove(GetEnemyKey(enemy));
                    return;
                }
                if (decision != DroneSightDecision.Mark)
                    return;

                DroneSightThreats[GetEnemyKey(enemy)] = Time.time + DroneCombatRules.SightThreatSeconds;
                Type enemyType = enemy.GetType();
                if (DroneSightLoggedEnemyTypes.Add(enemyType))
                    Plugin.Log?.LogInfo($"[Y4NGZ.Drone] sight mark: {enemyType.Name} {(hears ? "hears" : "sees")} the drone at {droneDistance:0.0} m (first this round)");
            }
            catch (Exception ex)
            {
                WarnOncePerEnemyType(WarnGroupSight, enemy, "sight check", ex);
            }
        }

        // #806 S8 A4: the distance from position to the nearest live, controlled player on that side of
        // the facility door; PositiveInfinity with none.
        private static float ClosestControlledPlayerDistance(Vector3 position, bool insideFactory)
        {
            StartOfRound round = StartOfRound.Instance;
            PlayerControllerB[] players = round != null ? round.allPlayerScripts : null;
            if (players == null)
                return float.PositiveInfinity;

            float bestSqr = float.PositiveInfinity;
            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (player == null || !player.isPlayerControlled || player.isPlayerDead || player.isInsideFactory != insideFactory)
                    continue;

                float distanceSqr = (player.transform.position - position).sqrMagnitude;
                if (distanceSqr < bestSqr)
                    bestSqr = distanceSqr;
            }

            return Mathf.Sqrt(bestSqr);
        }

        // #806 S8: the drone's flying body (its hitbox) for what enemies see and hear; the visual root
        // without one; zero without a visual.
        private static Vector3 GetDroneBodyPosition()
        {
            Transform hitbox = GetApiDroneHitbox();
            if (hitbox != null)
                return hitbox.position;

            return _droneVisual != null ? _droneVisual.transform.position : Vector3.zero;
        }

        /// <summary>
        /// #806 S8 A5, host only, from the 0.25 s scan while the drone can be damaged: the rotor is a
        /// vanilla audible noise at the drone's body once per RotorNoiseIntervalSeconds, F6 only while
        /// <paramref name="rotorAudible"/> (DroneCombatRules.RotorAudible: flying an order). Its same-spot
        /// count climbs while the drone hovers in place (DroneCombatRules.NextRotorRepeatCount), so
        /// hoarding bugs (past 10) and dogs (past 15) tire of it as they do of a boombox.
        /// </summary>
        private static void UpdateDroneRotorNoise(Vector3 droneBody, bool rotorAudible)
        {
            try
            {
                if (!rotorAudible || droneBody == Vector3.zero || !_rotorNoiseGate.TryConsume(Time.time, DroneCombatRules.RotorNoiseIntervalSeconds))
                    return;

                float moved = _rotorNoiseLastPosition == Vector3.zero
                    ? float.PositiveInfinity
                    : Vector3.Distance(droneBody, _rotorNoiseLastPosition);
                _rotorNoiseRepeat = DroneCombatRules.NextRotorRepeatCount(_rotorNoiseRepeat, moved);
                _rotorNoiseLastPosition = droneBody;
                bool closedShip = IsNoiseInsideClosedShip(droneBody);
                if (!PlayDroneAudibleNoise(droneBody, DroneCombatRules.RotorNoiseRange, DroneCombatRules.RotorNoiseLoudness, _rotorNoiseRepeat, closedShip, DroneCombatRules.RotorNoiseId)
                    || _rotorNoiseLogged)
                    return;

                _rotorNoiseLogged = true;
                Plugin.Log?.LogInfo(
                    $"[Y4NGZ.Drone] rotor noise: first of this deployment at {CourierDroneRuntimeAssets.FormatVector(droneBody)} range={DroneCombatRules.RotorNoiseRange:0.##} loudness={DroneCombatRules.RotorNoiseLoudness:0.##} repeat={_rotorNoiseRepeat} closedShip={closedShip} id={DroneCombatRules.RotorNoiseId} every={DroneCombatRules.RotorNoiseIntervalSeconds:0.##}s");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"Courier Drone rotor noise skipped: {ex.Message}");
            }
        }

        // #806 S8 F6: the drone is still on the flight back to its owner a SUMMON (Spawn or Recall) started; a
        // later mode change bumps _routeVersion and ends it, as does the first settle by the owner.
        private static bool IsSummonFlightActive()
        {
            return _summonFlightRouteVersion >= 0
                && _summonFlightRouteVersion == _routeVersion
                && _mode == DroneMode.IdleAtPlayer;
        }

        /// <summary>
        /// #806 S8 A5, host only: one vanilla audible noise (RoundManager.PlayAudibleNoise,
        /// RoundManager.cs:3941). Inside the closed ship it reaches half as far and only enemies in the
        /// ship, as vanilla's closed-ship noises do. False when no RoundManager or a listener threw.
        /// </summary>
        private static bool PlayDroneAudibleNoise(Vector3 position, float range, float loudness, int timesPlayedInSameSpot, bool insideClosedShip, int noiseId)
        {
            RoundManager roundManager = RoundManager.Instance;
            if (roundManager == null)
                return false;

            try
            {
                roundManager.PlayAudibleNoise(position, range, loudness, timesPlayedInSameSpot, insideClosedShip, noiseId);
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"Courier Drone noise {noiseId} skipped: {ex.Message}");
                return false;
            }
        }

        private static bool IsNoiseInsideClosedShip(Vector3 position)
        {
            StartOfRound round = StartOfRound.Instance;
            return round != null
                && round.hangarDoorsClosed
                && round.shipInnerRoomBounds != null
                && round.shipInnerRoomBounds.bounds.Contains(position);
        }

        /// <summary>
        /// #500: the drone takes damage only when a supported vanilla enemy performs its own attack on
        /// it. Host only, once per enemy per 0.25 s scan. A supported enemy in reach turns toward the
        /// drone and starts a swing: its vanilla attack animation and sound play on every peer
        /// (TechnicianCourier_EnemyAttack), and #701 the damage lands later, in that profile's hit
        /// window (ResolvePendingDroneSwings). The eyeless dog is enraged toward the drone and its real
        /// lunge is the swing (MouthDogAI EnterLunge patches). Unsupported enemies never damage the drone,
        /// are never pulled toward it and never get a sight mark; the rotor and gun noises
        /// (RoundManager.PlayAudibleNoise reaches every enemy's DetectNoise) can still turn them.
        /// </summary>
        private static void UpdateEnemyDroneAttack(EnemyAI enemy)
        {
            if (!IsServerAuthority() || enemy == null || enemy.isEnemyDead || !CanDroneBeDamaged())
                return;
            if (!EnemySharesDroneSpace(enemy) || IsCombatRetreatActive())
                return;

            DroneAttacker attacker = ResolveDroneAttacker(enemy);
            if (attacker == DroneAttacker.None)
                return;

            Vector3 dronePosition = GetDroneTargetPosition();
            if (dronePosition == Vector3.zero || !CanEnemyEngageDrone(enemy, attacker, dronePosition))
                return;

            float distanceSqr = (enemy.transform.position - dronePosition).sqrMagnitude;
            if (attacker == DroneAttacker.MouthDog)
            {
                TryEnrageDogTowardDrone((MouthDogAI)enemy, dronePosition, distanceSqr);
                return;
            }

            DroneAttackProfile profile = DroneCombatRules.GetProfile(attacker);
            float faceRange = profile.Reach * DRONE_ENEMY_FACE_RANGE_MULTIPLIER;
            if (distanceSqr <= faceRange * faceRange)
                RotateEnemyTowardDrone(enemy, dronePosition);
            if (distanceSqr <= profile.Reach * profile.Reach)
                TryStartEnemyDroneSwing(enemy, attacker);
        }

        private static DroneAttacker ResolveDroneAttacker(EnemyAI enemy)
        {
            switch (enemy)
            {
                case SandSpiderAI _: return DroneAttacker.SandSpider;
                case CrawlerAI _: return DroneAttacker.Crawler;
                case HoarderBugAI _: return DroneAttacker.HoarderBug;
                case BaboonBirdAI _: return DroneAttacker.Baboon;
                case NutcrackerEnemyAI _: return DroneAttacker.Nutcracker;
                case FlowermanAI _: return DroneAttacker.Flowerman;
                case MouthDogAI _: return DroneAttacker.MouthDog;
                case JesterAI _: return DroneAttacker.Jester;
                case ForestGiantAI _: return DroneAttacker.ForestGiant;
                case SpringManAI _: return DroneAttacker.SpringMan;
                case ButlerEnemyAI _: return DroneAttacker.Butler;
                case MaskedPlayerEnemy _: return DroneAttacker.Masked;
                default: return DroneAttacker.None;
            }
        }

        /// <summary>
        /// Gates every drone attack shares: the vanilla collision gates (MeetsStandardPlayerCollisionConditions,
        /// EnemyAI.cs:343-358), the enemy's own attack gate, the drone-threat mark and player priority.
        /// </summary>
        private static bool CanEnemyEngageDrone(EnemyAI enemy, DroneAttacker attacker, Vector3 dronePosition)
        {
            if (enemy.isEnemyDead || enemy.enemyHP <= 0 || enemy.stunNormalizedTimer > 0f || !enemy.ventAnimationFinished)
                return false;

            // A vanilla hoarding bug bites only while chasing (HoarderBugAI.cs:950), and a vanilla dog
            // turns on an enemy only when that enemy hits it (MouthDogAI.HitEnemy, 592-595), so for
            // these two bare proximity is not enough: the drone must have attacked it, a pointer order
            // must have named it, or (#806 S8) it must have noticed it (the bug by sight, the dog by its rotor).
            bool threat = attacker == DroneAttacker.HoarderBug || attacker == DroneAttacker.MouthDog
                ? IsDroneAttackThreat(enemy) || IsDroneSightThreat(enemy)
                : IsDroneThreat(enemy);
            return threat
                && PassesVanillaAttackGate(enemy, attacker)
                && !PlayerHasPriorityOverDrone(enemy, dronePosition);
        }

        /// <summary>The enemy's own condition for starting its vanilla attack.</summary>
        private static bool PassesVanillaAttackGate(EnemyAI enemy, DroneAttacker attacker)
        {
            switch (attacker)
            {
                case DroneAttacker.SandSpider:
                    // SandSpiderAI.cs:1330-1332: not on a wall, not spooling a body.
                    return enemy is SandSpiderAI spider && !spider.onWall && !spider.spoolingPlayerBody;
                case DroneAttacker.Baboon:
                    // BaboonBirdAI.cs:352: not in its stab-kill animation.
                    return enemy is BaboonBirdAI baboon && !baboon.inSpecialAnimation && !baboon.doingKillAnimation;
                case DroneAttacker.Nutcracker:
                    // NutcrackerEnemyAI.cs:1146: no kick while aiming or reloading the shotgun.
                    return enemy is NutcrackerEnemyAI nutcracker && !nutcracker.aimingGun && !nutcracker.reloadingGun;
                case DroneAttacker.Flowerman:
                    // FlowermanAI.cs:641 and 667: not already killing or carrying a body.
                    return enemy is FlowermanAI flowerman && !flowerman.inKillAnimation && !flowerman.carryingPlayerBody;
                case DroneAttacker.Jester:
                    // JesterAI.cs:302-312: only the popped jester (state 2) kills, and not mid-kill.
                    return enemy is JesterAI jester && jester.currentBehaviourStateIndex == 2 && !jester.inKillAnimation;
                case DroneAttacker.ForestGiant:
                    // ForestGiantAI.cs:779: no grab while eating, holding a player or burning (state 2).
                    return enemy is ForestGiantAI giant
                        && giant.inSpecialAnimationWithPlayer == null
                        && !giant.inEatingPlayerAnimation
                        && giant.currentBehaviourStateIndex != 2;
                case DroneAttacker.SpringMan:
                    // SpringManAI.cs:598: only while chasing (state 1) and moving, never on cooldown.
                    return enemy is SpringManAI spring
                        && spring.currentBehaviourStateIndex == 1
                        && !spring.stoppingMovement
                        && !spring.setOnCooldown;
                case DroneAttacker.Butler:
                    // ButlerEnemyAI.cs:1507: only the murder state (2); its 5% stealth stab is not copied.
                    return enemy is ButlerEnemyAI butler && butler.currentBehaviourStateIndex == 2;
                case DroneAttacker.Masked:
                    // MaskedPlayerEnemy.cs:1540-1542: not just through an entrance, not killing, enabled.
                    return enemy is MaskedPlayerEnemy masked
                        && !masked.inKillAnimation
                        && !masked.startingKillAnimationLocalClient
                        && masked.enemyEnabled
                        && Time.realtimeSinceStartup - masked.timeAtLastUsingEntrance >= 1.75f;
                default:
                    return true;
            }
        }

        private static void RotateEnemyTowardDrone(EnemyAI enemy, Vector3 dronePosition)
        {
            Vector3 toDrone = dronePosition - enemy.transform.position;
            toDrone.y = 0f;
            if (toDrone.sqrMagnitude <= 0.001f)
                return;

            // Called from the 0.25 s scan, so one step covers a whole scan interval.
            Quaternion desired = Quaternion.LookRotation(toDrone.normalized, Vector3.up);
            enemy.transform.rotation = Quaternion.RotateTowards(
                enemy.transform.rotation,
                desired,
                DRONE_ENEMY_FACE_TURN_DEGREES_PER_SECOND * ENEMY_SCAN_INTERVAL);
        }

        // #701: the swing starts now (cooldown consumed, attack played on every peer); its damage
        // lands in the profile's hit window if the enemy is still in reach then.
        private static void TryStartEnemyDroneSwing(EnemyAI enemy, DroneAttacker attacker)
        {
            DroneAttackProfile profile = DroneCombatRules.GetProfile(attacker);
            if (!TryConsumeDroneAttackCooldown(enemy, profile.Cooldown))
                return;

            Vector3 facePosition = GetDroneCombatPosition();
            PlayEnemyDroneAttackLocal(enemy, attacker, facePosition);
            BroadcastEnemyDroneAttack(enemy, facePosition);
            StartPendingDroneSwing(enemy, attacker);
        }

        private static bool TryConsumeDroneAttackCooldown(EnemyAI enemy, float cooldown)
        {
            ulong key = GetEnemyKey(enemy);
            if (NextDroneHitByEnemy.TryGetValue(key, out float nextHitAt) && Time.time < nextHitAt)
                return false;

            NextDroneHitByEnemy[key] = Time.time + cooldown;
            return true;
        }

        /// <summary>
        /// Makes the drone the dog's noise target the way vanilla DetectNoise does
        /// (EnrageDogOnLocalClient, MouthDogAI.cs:472-506; exact position, full chase). Its own state-2
        /// Update then lunges once it is within 4 m (308-316). At most once per
        /// DOG_DRONE_ENRAGE_INTERVAL; never while a client hunts with the dog, and not while the dog is
        /// already hunting the drone's position. A host-owned dog hunting something closer was already
        /// turned away by PlayerHasPriorityOverDrone in CanEnemyEngageDrone.
        /// </summary>
        private static void TryEnrageDogTowardDrone(MouthDogAI dog, Vector3 dronePosition, float distanceSqr)
        {
            if (distanceSqr > DRONE_PROXIMITY_AGGRO_RADIUS * DRONE_PROXIMITY_AGGRO_RADIUS)
                return;
            if (dog.inLunge || dog.inKillAnimation || dog.currentBehaviourStateIndex == 3)
                return;
            // A client whose noise enraged the dog took ownership (MouthDogAI.cs:495-498) and hunts with
            // its own unsynced noisePositionGuess. Enraging here would take the dog back to the host every
            // second and the client's next noise would take it again; let the client keep it.
            if (!dog.IsOwner && dog.currentBehaviourStateIndex >= 2)
                return;
            if (dog.currentBehaviourStateIndex == 2
                && (dog.noisePositionGuess - dronePosition).sqrMagnitude <= DOG_DRONE_GUESS_RADIUS * DOG_DRONE_GUESS_RADIUS)
                return;

            ulong key = GetEnemyKey(dog);
            if (NextDogEnrageAtByEnemy.TryGetValue(key, out float nextEnrageAt) && Time.time < nextEnrageAt)
                return;

            NextDogEnrageAtByEnemy[key] = Time.time + DOG_DRONE_ENRAGE_INTERVAL;
            try
            {
                dog.EnrageDogOnLocalClient(dronePosition, Mathf.Sqrt(distanceSqr), approximatePosition: false, fullyEnrage: true);
                DogDroneEnrageTargetByEnemy[key] = dronePosition;
            }
            catch (Exception ex)
            {
                WarnOncePerEnemyType(WarnGroupAttack, dog, "dog enrage", ex);
            }
        }

        /// <summary>
        /// #701, host only: the autonomous gun. Rank 1 never attacks on its own (its one attack is the
        /// damage burst). From rank 2 the drone shoots a pointer-named target first, else the nearest
        /// enemy with a clear shot inside the gun's range band, at most once per GunIntervalSeconds.
        /// </summary>
        private static void UpdateDroneCombat(List<EnemyAI> enemies)
        {
            if (!CanDroneUseCombat() || enemies == null)
                return;
            if (ResolveCombatTier() < 2)
                return;

            Vector3 muzzle = GetDroneGunOrigin();
            if (muzzle == Vector3.zero)
                return;

            EnemyAI priorityTarget = ResolvePriorityTarget();
            if (priorityTarget != null)
            {
                Vector3 priorityCenter = ResolveEnemyCenter(priorityTarget);
                if (CanGunHit(muzzle, priorityCenter))
                    TryFireDroneGun(priorityTarget, muzzle, priorityCenter);
                return;
            }

            EnemyAI target = null;
            Vector3 targetCenter = Vector3.zero;
            float bestSqr = float.MaxValue;
            for (int i = 0; i < enemies.Count; i++)
            {
                EnemyAI enemy = enemies[i];
                if (!IsCombatEligibleEnemy(enemy))
                    continue;

                Vector3 center = ResolveEnemyCenter(enemy);
                if (center == Vector3.zero)
                    continue;

                float distanceSqr = (center - muzzle).sqrMagnitude;
                if (distanceSqr >= bestSqr || !CanGunHit(muzzle, center))
                    continue;

                bestSqr = distanceSqr;
                target = enemy;
                targetCenter = center;
            }

            if (target != null)
                TryFireDroneGun(target, muzzle, targetCenter);
        }

        private static bool CanGunHit(Vector3 muzzle, Vector3 center)
        {
            return center != Vector3.zero
                && DroneCombatRules.IsInGunRange(Vector3.Distance(muzzle, center))
                && HasGunLineOfFire(muzzle, center);
        }

        /// <summary>
        /// #701, host only. <c>playerWhoHit</c> is null for the reason given on
        /// <see cref="ApplyBurstFlameTick"/> (F-DRONE-1); the owner's credit comes from
        /// <see cref="CreditLocalGunAttribution"/>, which runs on every peer off the shot.
        /// </summary>
        private static void TryFireDroneGun(EnemyAI enemy, Vector3 muzzle, Vector3 center)
        {
            if (!_gunGate.TryConsume(Time.time, DroneCombatRules.GunIntervalSeconds))
                return;

            Vector3 direction = (center - muzzle).normalized;
            try
            {
                enemy.HitEnemyOnLocalClient(DroneCombatRules.GunDamage, direction, null, false, DRONE_GUN_HIT_ID);
                NotifyDroneAttackedEnemy(enemy);
            }
            catch (Exception ex)
            {
                WarnOncePerEnemyType(WarnGroupFlame, enemy, "gun hit", ex);
            }

            PlayDroneGunLocal(muzzle, center);
            BroadcastDroneGun(muzzle, center);
            EmitDroneGunNoise(muzzle);
        }

        // #806 S8 A5, host only: the shot is a loud vanilla noise at the muzzle, at most once per
        // DroneCombatRules.GunNoiseMinGapSeconds.
        private static void EmitDroneGunNoise(Vector3 muzzle)
        {
            if (!IsServerAuthority() || muzzle == Vector3.zero)
                return;
            if (!_gunNoiseGate.TryConsume(Time.time, DroneCombatRules.GunNoiseMinGapSeconds))
                return;

            PlayDroneAudibleNoise(
                muzzle,
                DroneCombatRules.GunNoiseRange,
                DroneCombatRules.GunNoiseLoudness,
                0,
                IsNoiseInsideClosedShip(muzzle),
                DroneCombatRules.GunNoiseId);
        }

        private static EnemyAI ResolvePriorityTarget()
        {
            if (_priorityTargetId == 0)
                return null;
            if (Time.time > _priorityTargetExpiresAt)
            {
                ClearPriorityTargetOnly();
                return null;
            }

            EnemyAI enemy = ResolveEnemy(_priorityTargetId);
            if (!IsCombatEligibleEnemy(enemy))
            {
                ClearPriorityTargetOnly();
                return null;
            }

            return enemy;
        }

        private static bool CanDroneUseCombat()
        {
            return IsServerAuthority()
                && CanDroneBeDamaged()
                && _mode != DroneMode.ManualControl
                && Time.time >= _combatLandedUntil
                // F-DRONE-4: a nearly dead autonomous drone disengages. A piloted drone does not -
                // that is the player's call, so GetManualCombatBlockReason is deliberately unaffected.
                && !IsCombatRetreatActive()
                && _droneVisual != null
                && _droneVisual.activeInHierarchy;
        }

        private static bool IsCombatRetreatActive()
        {
            return _retreatUntil > 0f
                && Time.time < _retreatUntil
                && _mode != DroneMode.ManualControl
                && !_manualControlActive;
        }

        /// <summary>
        /// F-DRONE-4: FOLLOW_RING_RADIUS parks the drone 2.3 m from the owner, inside the reach of
        /// most enemies' drone attacks (DroneCombatRules.GetProfile), and it used to stay there until it
        /// died. At DRONE_RETREAT_HEALTH it breaks off: threats and any pointer target are dropped and
        /// autonomous combat is suppressed for DRONE_RETREAT_SECONDS before it re-engages.
        /// </summary>
        private static void BeginCombatRetreat()
        {
            _retreatUntil = Time.time + DRONE_RETREAT_SECONDS;
            ClearPriorityTargetOnly();
            DroneThreats.Clear();
            DroneAttackThreats.Clear();
            DroneSightThreats.Clear();
        }

        /// <summary>
        /// The first failing condition of manual drone combat, starting with a stable token, or
        /// null when the piloted drone may fight. The mode and landed-lockout reasons allocate a string,
        /// so call it from edge-triggered code (a press or a received request), never per frame.
        /// </summary>
        private static string GetManualCombatBlockReason()
        {
            if (!IsServerAuthority())
                return "no-server-authority";
            if (!CanDroneBeDamaged())
                return "not-damageable";
            if (_mode != DroneMode.ManualControl)
                return $"mode={_mode}";
            if (Time.time < _combatLandedUntil)
                return $"landed-lockout remaining={_combatLandedUntil - Time.time:0.00}s";
            if (_magnetPickupActive)
                return "magnet-pickup";
            if (_droneVisual == null || !_droneVisual.activeInHierarchy)
                return "no-visual";
            return null;
        }

        // #701: the owner's synced Courier tier (host) or the tier the host last sent (client).
        private static int ResolveCombatTier()
        {
            return ResolveOwnerServerTier();
        }

        private static bool IsCombatEligibleEnemy(EnemyAI enemy)
        {
            return enemy != null
                && !enemy.isEnemyDead
                && enemy.transform != null
                && EnemySharesDroneSpace(enemy);
        }

        /// <summary>
        /// #701, host only: one flame burst along <paramref name="aim"/> (zero = the drone's forward).
        /// The targets are fixed now: every live enemy on the drone's side inside the BurstReach /
        /// BurstHalfAngleDegrees cone. Each is set alight once (EnemyStatusEffects.ApplyBurning; the burn
        /// deals no damage) and takes the configured flame ticks over FLAME_DAMAGE_WINDOW_SECONDS. Fired
        /// by incoming damage (ApplyDroneDamage) and by the pilot's flame key (HandleManualFireRequest).
        /// </summary>
        private static void FireFlameBurst(Vector3 aim)
        {
            Vector3 origin = GetDroneCombatPosition();
            if (origin == Vector3.zero)
                return;

            Vector3 burstAim = aim;
            if (!(burstAim.sqrMagnitude > 0.0001f) && _droneVisual != null)
                burstAim = _droneVisual.transform.forward;
            burstAim = burstAim.sqrMagnitude > 0.0001f ? burstAim.normalized : Vector3.forward;

            // One list per burst (at most one damage burst per BurstCooldownSeconds plus pilot shots);
            // the damage routine owns it until the last tick.
            List<EnemyAI> targets = new List<EnemyAI>();
            RoundManager roundManager = RoundManager.Instance;
            if (roundManager != null && roundManager.SpawnedEnemies != null)
            {
                for (int i = 0; i < roundManager.SpawnedEnemies.Count; i++)
                {
                    EnemyAI enemy = roundManager.SpawnedEnemies[i];
                    if (IsCombatEligibleEnemy(enemy) && IsEnemyInFlameBurst(enemy, origin, burstAim, DroneCombatRules.BurstReach))
                        targets.Add(enemy);
                }
            }

            PlayerControllerB owner = _ownerPlayerId >= 0 ? ResolvePlayer(_ownerPlayerId) : null;
            for (int i = 0; i < targets.Count; i++)
            {
                try
                {
                    EnemyStatusEffects.ApplyBurning(
                        targets[i],
                        owner,
                        DroneCombatRules.BurstBurnDuration,
                        DroneCombatRules.BurstBurnDamagePerTick,
                        DroneCombatRules.BurstBurnTickInterval);
                }
                catch (Exception ex)
                {
                    WarnOncePerEnemyType(WarnGroupFlame, targets[i], "flame ignite", ex);
                }
            }

            PlayDroneFlameLocal(burstAim, relayed: false, relayedHostOrigin: Vector3.zero);
            BroadcastDroneFlame(origin, burstAim);
            if (targets.Count > 0)
                StartCoroutineOnAvailableHost(FlameBurstDamageRoutine(targets, origin));
        }

        // #701: the burst runs to its last tick even when the drone dies mid-burst (a killing hit
        // still bursts); each tick re-checks the target itself.
        private static IEnumerator FlameBurstDamageRoutine(List<EnemyAI> targets, Vector3 origin)
        {
            // #500: the host's tick count is read once, so a config change cannot skew a running burst.
            int ticks = Plugin.GetDroneFlameTicksPerBurst();
            WaitForSeconds tickWait = ticks > 1 ? new WaitForSeconds(FLAME_DAMAGE_WINDOW_SECONDS / ticks) : null;
            for (int tick = 0; tick < ticks; tick++)
            {
                if (!IsServerAuthority())
                    yield break;

                ApplyBurstFlameTick(targets, origin);
                if (tick < ticks - 1 && tickWait != null)
                    yield return tickWait;
            }
        }

        /// <summary>
        /// Host-only. <c>playerWhoHit</c> is deliberately null (F-DRONE-1): vanilla
        /// HitEnemyOnLocalClient applies HitEnemy locally whenever playerWhoHit is non-null AND
        /// sends HitEnemyServerRpc, whose ClientRpc then runs HitEnemy on every machine EXCEPT the
        /// one whose local player id equals playerWhoHit. Passing the drone's owner therefore dealt
        /// double damage on the host, none at all on the owner's own client, and silently diverged
        /// enemy HP between machines. With null the host sends playerWhoHit -1 and every machine
        /// applies the configured flame damage exactly once. Owner kill credit is handled separately, through the
        /// mod's own ledger in <see cref="CreditLocalFlameAttribution"/>.
        /// </summary>
        private static void ApplyBurstFlameTick(List<EnemyAI> targets, Vector3 origin)
        {
            int force = Plugin.GetDroneFlameDamagePerTick();
            float reach = DroneCombatRules.BurstReach + FLAME_TICK_REACH_SLACK;
            for (int i = 0; i < targets.Count; i++)
            {
                EnemyAI enemy = targets[i];
                if (enemy == null || enemy.isEnemyDead || enemy.transform == null)
                    continue;

                Vector3 point = ResolveEnemyBurstPoint(enemy, origin);
                Vector3 offset = point - origin;
                if (offset.sqrMagnitude > reach * reach)
                    continue;

                Vector3 direction = offset.sqrMagnitude > 0.001f ? offset.normalized : Vector3.up;
                // Keeps one enemy from aborting the rest of the tick. It guards the local hit call, its
                // Harmony patches and NotifyDroneAttackedEnemy only: with a null attacker HitEnemy itself
                // runs later, in the NGO HitEnemyClientRpc handler (EnemyAI.cs:2363-2373, 2422-2432), so
                // a HitEnemy override's exception never reaches this catch. The spider's NRE is prevented
                // by the TriggerChaseWithPlayer prefix.
                try
                {
                    enemy.HitEnemyOnLocalClient(force, direction, null, false, DRONE_FLAME_HIT_ID);
                    NotifyDroneAttackedEnemy(enemy);
                }
                catch (Exception ex)
                {
                    WarnOncePerEnemyType(WarnGroupFlame, enemy, "flame hit", ex);
                }
            }
        }

        private static bool IsEnemyInFlameBurst(EnemyAI enemy, Vector3 origin, Vector3 aim, float reach)
        {
            Vector3 to = ResolveEnemyBurstPoint(enemy, origin) - origin;
            Vector3 coneAim = aim;
            return DroneCombatRules.IsInBurstCone(
                to.x, to.y, to.z, coneAim.x, coneAim.y, coneAim.z, reach, DroneCombatRules.BurstHalfAngleDegrees);
        }

        // #701: the nearer of the enemy's center and its feet, so a giant's high eye or a low dog's
        // body both count.
        private static Vector3 ResolveEnemyBurstPoint(EnemyAI enemy, Vector3 origin)
        {
            Vector3 feet = enemy.transform.position;
            Vector3 center = ResolveEnemyCenter(enemy);
            if (center == Vector3.zero)
                return feet;

            return (center - origin).sqrMagnitude <= (feet - origin).sqrMagnitude ? center : feet;
        }

        /// <summary>
        /// #701, host only: the pilot's flame. The drone must be piloted by its owner, whose Courier
        /// tier (synced, or local for the host's own player) is 3. It is the damage burst's
        /// FireFlameBurst along the pilot's view, paced by the Flame Cooldown config, not the burst gate.
        /// </summary>
        private static bool HandleManualFireRequest(int playerId, int courierTier, ManualFireKind fireKind, Vector3 aim)
        {
            if (fireKind != ManualFireKind.Flame)
                return RefuseManualFlame(playerId, $"kind {fireKind}");
            if (courierTier < 3)
                return RefuseManualFlame(playerId, $"rank tier={courierTier} need=3");
            string combatBlockReason = GetManualCombatBlockReason();
            if (combatBlockReason != null)
                return RefuseManualFlame(playerId, $"combat-unavailable {combatBlockReason}");
            if (playerId != _ownerPlayerId)
                return RefuseManualFlame(playerId, $"not-owner player={playerId} owner={_ownerPlayerId}");
            if (Time.time < _nextFlameAt)
                return RefuseManualFlame(playerId, $"cooldown remaining={_nextFlameAt - Time.time:0.00}s");

            _nextFlameAt = Time.time + Plugin.GetDroneFlameCooldownSeconds();
            FireFlameBurst(aim);
            return true;
        }

        // A client can send ManualFire at any rate and the host handles each one, so the refusal line
        // is throttled per sender to one per second. Only the log is throttled; every request is refused.
        private static readonly Dictionary<int, float> NextManualFlameRefusalLogAt = new Dictionary<int, float>();

        private static bool RefuseManualFlame(int playerId, string reason)
        {
            if (NextManualFlameRefusalLogAt.TryGetValue(playerId, out float nextLogAt) && Time.time < nextLogAt)
                return false;

            NextManualFlameRefusalLogAt[playerId] = Time.time + 1f;
            Plugin.Log?.LogInfo($"[Y4NGZ.Drone] manual-flame refused: {reason}");
            return false;
        }

        // #701: the bundle's muzzle transform, resolved once per drone visual. #806: resolved again when the
        // cached muzzle was destroyed (Unity-null); a visual with no gun socket stays cached as none.
        private static Transform ResolveGunMuzzle()
        {
            if (_droneVisual == null)
                return null;

            bool muzzleDestroyed = !object.ReferenceEquals(_gunMuzzleCache, null) && _gunMuzzleCache == null;
            if (_gunMuzzleCacheRoot != _droneVisual || muzzleDestroyed)
            {
                _gunMuzzleCacheRoot = _droneVisual;
                _gunMuzzleCache = CourierDroneRuntimeAssets.FindGunMuzzle(_droneVisual);
                _gunMuzzleControllerCache = _droneVisual.GetComponentInChildren<SteampunkDroneController>(includeInactive: true);
            }

            return _gunMuzzleCache;
        }

        // #806: the controller of the visual _gunMuzzleCache belongs to (gun kick); cleared with it.
        private static SteampunkDroneController _gunMuzzleControllerCache;

        // #806: the muzzle's position without the visual gun kick, so the host's shot origin, line of fire
        // and range checks never move with it.
        private static Vector3 GetDroneGunOrigin()
        {
            Transform muzzle = ResolveGunMuzzle();
            if (muzzle == null)
                return GetDroneCombatOrigin();

            SteampunkDroneController controller = _gunMuzzleControllerCache;
            return controller != null ? controller.GetUnkickedPosition(muzzle) : muzzle.position;
        }

        // #782: the flame socket of the current _droneVisual (FindFlameMuzzle), re-resolved when the visual
        // changes or the cached transform was destroyed; ClearDroneRendererCache does not reset it.
        private static GameObject _flameSocketCacheRoot;
        private static Transform _flameSocketCache;
        private static string _flameSocketCacheName = "none";

        private static Transform ResolveFlameSocket(out string socketName)
        {
            if (_droneVisual == null)
            {
                socketName = "none";
                return null;
            }

            if (_flameSocketCacheRoot != _droneVisual || _flameSocketCache == null)
            {
                _flameSocketCacheRoot = _droneVisual;
                _flameSocketCache = CourierDroneRuntimeAssets.FindFlameMuzzle(_droneVisual, out _flameSocketCacheName);
            }

            socketName = _flameSocketCacheName;
            return _flameSocketCache;
        }

        // #701: the ground point GunStandoffRange from the enemy, on the drone's side of it.
        private static Vector3 ResolveGunStandoffGround(Vector3 enemyGround, Vector3 droneGround)
        {
            Vector3 away = droneGround != Vector3.zero ? droneGround - enemyGround : Vector3.zero;
            away.y = 0f;
            if (away.sqrMagnitude <= 0.01f && _droneVisual != null)
            {
                away = -_droneVisual.transform.forward;
                away.y = 0f;
            }

            if (away.sqrMagnitude <= 0.0001f)
                away = Vector3.forward;
            return enemyGround + away.normalized * DroneCombatRules.GunStandoffRange;
        }

        private static Vector3 GetDroneCombatPosition()
        {
            return _droneVisual != null ? _droneVisual.transform.position : ToFlightPosition(_droneGroundPosition);
        }

        private static Vector3 GetDroneCombatOrigin()
        {
            Vector3 position = GetDroneCombatPosition();
            return position != Vector3.zero ? position + Vector3.up * 0.12f : Vector3.zero;
        }

        private static Vector3 ResolveEnemyCenter(EnemyAI enemy)
        {
            if (enemy == null)
                return Vector3.zero;
            if (enemy.eye != null)
                return enemy.eye.position;

            // #500 perf: the first live skinned/mesh renderer is found once per enemy and reused; its
            // bounds are still read on every call. A missing or destroyed renderer is walked again.
            int id = enemy.GetInstanceID();
            EnemyCenterRenderers.TryGetValue(id, out Renderer renderer);
            if (renderer == null)
            {
                if (enemy.skinnedMeshRenderers != null)
                {
                    for (int i = 0; i < enemy.skinnedMeshRenderers.Length; i++)
                    {
                        if (enemy.skinnedMeshRenderers[i] == null)
                            continue;

                        renderer = enemy.skinnedMeshRenderers[i];
                        break;
                    }
                }

                if (renderer == null && enemy.meshRenderers != null)
                {
                    for (int i = 0; i < enemy.meshRenderers.Length; i++)
                    {
                        if (enemy.meshRenderers[i] == null)
                            continue;

                        renderer = enemy.meshRenderers[i];
                        break;
                    }
                }

                if (renderer != null)
                    EnemyCenterRenderers[id] = renderer;
            }

            return renderer != null ? renderer.bounds.center : enemy.transform.position + Vector3.up * 1.2f;
        }

        /// <summary>
        /// #701: the gun shoots only when the first thing its ray meets is the target: no wall in the
        /// way, and no player (the ray's mask includes the players layer).
        /// </summary>
        private static bool HasGunLineOfFire(Vector3 muzzle, Vector3 target)
        {
            if (muzzle == Vector3.zero || target == Vector3.zero)
                return false;

            Vector3 offset = target - muzzle;
            float distance = offset.magnitude;
            if (distance <= 0.001f)
                return false;

            int mask = StartOfRound.Instance != null ? StartOfRound.Instance.collidersRoomMaskDefaultAndPlayers : ~0;
            return !Physics.Raycast(muzzle, offset / distance, distance, mask, QueryTriggerInteraction.Ignore);
        }

        /// <summary>
        /// Every peer (the host directly, clients off MSG_COURIER_FLAME). #782: the burst spawns under
        /// this peer's own drone copy's nose socket (FindFlameMuzzle) and is aimed by the 3D aim (relayed
        /// from the host on clients), so it follows the drone afterwards. #806: it is drawn with the aim's
        /// pitch clamped to +-45 degrees (DroneCombatRules.ClampBurstPresentationAim), on every peer alike;
        /// attribution keeps the received aim. The rebuilt bundle's FireAttackParticles is a forward cone
        /// along its local +Z; the 40-degree cone is the gameplay rule. A receiver spawns at the host's
        /// relayed combat origin only as the fallback when it has no drone position (no drone visual and no
        /// ground position yet, as a late joiner before its first State snapshot); otherwise that origin
        /// feeds attribution and the log only.
        /// </summary>
        private static void PlayDroneFlameLocal(Vector3 aim, bool relayed, Vector3 relayedHostOrigin)
        {
            if (_droneVisual != null)
                CourierDroneRuntimeAssets.PlayFireAttack(_droneVisual);

            // A local copy: the Harmony analyzer flags member reads of this class's parameters (Harmony003).
            Vector3 effectAim = aim;
            Vector3 aimDirection = effectAim.sqrMagnitude > 0.0001f ? effectAim.normalized : Vector3.zero;
            // #806: the aim runs from the host's pivot, ~1 m under the socket in flight; that parallax is not corrected.
            Vector3 fallbackForward = _droneVisual != null ? _droneVisual.transform.forward : Vector3.forward;
            DroneCombatRules.ClampBurstPresentationAim(
                aimDirection.x, aimDirection.y, aimDirection.z, fallbackForward.x, fallbackForward.z,
                out float drawnX, out float drawnY, out float drawnZ);
            Vector3 drawnAim = new Vector3(drawnX, drawnY, drawnZ);
            // #806 S8 A7: the drone turns toward the drawn burst (its heading is never vertical).
            if (_droneVisual != null)
                NoteCombatFacing(_droneVisual.transform.position + drawnAim * DroneCombatRules.BurstReach);
            string socketName = "none";
            Vector3 socketWorld;
            GameObject effect = null;
            bool useRelayedOrigin = false;
            if (_droneVisual != null)
            {
                Transform socket = ResolveFlameSocket(out socketName);
                socketWorld = socket.position;
                effect = SpawnCompanionEffect("FireAttackParticles", socket, 2.2f);
                if (effect != null)
                    effect.transform.rotation = Quaternion.LookRotation(drawnAim, Vector3.up);
            }
            else
            {
                // Rare (a late joiner before its visual, or a destroyed drone): world space at the drone's
                // last flight position, unparented. A relayed burst on a peer that never knew a drone position
                // spawns at the host's origin (the pre-#782 placement); a host with none spawns nothing.
                useRelayedOrigin = relayed && _droneGroundPosition == Vector3.zero;
                socketWorld = useRelayedOrigin ? relayedHostOrigin : GetDroneCombatPosition();
                if (useRelayedOrigin || _droneGroundPosition != Vector3.zero)
                {
                    Quaternion rotation = Quaternion.LookRotation(drawnAim, Vector3.up);
                    effect = SpawnCompanionEffect("FireAttackParticles", socketWorld, rotation, 2.2f);
                }
            }

            Vector3 hostOrigin = relayed ? relayedHostOrigin : GetDroneCombatPosition();
            float pitch = aimDirection != Vector3.zero ? Mathf.Asin(Mathf.Clamp(aimDirection.y, -1f, 1f)) * Mathf.Rad2Deg : 0f;
            float drawnPitch = Mathf.Asin(Mathf.Clamp(drawnY, -1f, 1f)) * Mathf.Rad2Deg;
            LogFlameBurst(relayed, socketName, socketWorld, aim, pitch, drawnAim, drawnPitch, effect, hostOrigin, useRelayedOrigin);
            CreditLocalFlameAttribution(hostOrigin, aim);
        }

        // #782: one line per burst. The relayed host origin is logged against this peer's socket; it is
        // marked applied only when it was the fallback spawn point (no drone position on this peer).
        private static void LogFlameBurst(bool relayed, string socketName, Vector3 socketWorld, Vector3 aim, float pitch, Vector3 drawnAim, float drawnPitch, GameObject effect, Vector3 hostOrigin, bool relayedOriginApplied)
        {
            if (Plugin.Log == null)
                return;

            Transform parent = effect != null ? effect.transform.parent : null;
            string parentName = parent != null ? parent.name : "none";
            string tail = relayed
                ? $" relayedHostOrigin={CourierDroneRuntimeAssets.FormatVector(hostOrigin)} delta={CourierDroneRuntimeAssets.FormatVector(socketWorld - hostOrigin)}{(relayedOriginApplied ? " (applied: fallback)" : " (not applied)")}"
                : $" combatOrigin={CourierDroneRuntimeAssets.FormatVector(hostOrigin)}";
            Plugin.Log.LogInfo(
                $"[Y4NGZ.Drone] flame burst: role={(relayed ? "relay" : "host")} socket={socketName} socketWorld={CourierDroneRuntimeAssets.FormatVector(socketWorld)} aim={CourierDroneRuntimeAssets.FormatVector(aim)} pitch={pitch:0.0} drawnAim={CourierDroneRuntimeAssets.FormatVector(drawnAim)} drawnPitch={drawnPitch:0.0} parent={parentName}{tail}");
        }

        /// <summary>
        /// F-DRONE-1 replacement for owner attribution. The damage itself is applied host-side with
        /// playerWhoHit null, so the vanilla EnemyAI.HitEnemy postfix the progression ledger listens
        /// on can no longer name a payee. This runs on EVERY machine (the host locally, clients off
        /// MSG_COURIER_FLAME), and the ledger calls are themselves local-player-only, so exactly one
        /// machine - the drone owner's - records the hit. EnemyAI.KillEnemy then fires on every
        /// machine and the owner's own ledger pays out inside the attribution window.
        /// Fires once per burst rather than once per tick: the window is seconds wide, the burst is
        /// 1.2 s long, and this is the presentation path, not the damage path.
        /// </summary>
        private static void CreditLocalFlameAttribution(Vector3 origin, Vector3 aim)
        {
            if (origin == Vector3.zero)
                return;

            PlayerControllerB local = ResolveLocalDroneOwner();
            RoundManager roundManager = RoundManager.Instance;
            if (local == null || roundManager == null || roundManager.SpawnedEnemies == null)
                return;

            float reach = DroneCombatRules.BurstReach + FLAME_TICK_REACH_SLACK;
            for (int i = 0; i < roundManager.SpawnedEnemies.Count; i++)
            {
                EnemyAI enemy = roundManager.SpawnedEnemies[i];
                if (enemy == null || enemy.isEnemyDead || enemy.transform == null)
                    continue;
                if (!IsEnemyInFlameBurst(enemy, origin, aim, reach))
                    continue;

                ProgressionManager.RecordEnemyHit(enemy, local);
                EmployeeStatistics.RecordEnemyHit(enemy, local);
            }
        }

        // The local player when it owns the drone, else null.
        private static PlayerControllerB ResolveLocalDroneOwner()
        {
            if (_ownerPlayerId < 0)
                return null;

            PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController
                ?? StartOfRound.Instance?.localPlayerController;
            return local != null && (int)local.playerClientId == _ownerPlayerId ? local : null;
        }

        /// <summary>
        /// #701, every peer (the host directly, clients off MSG_COURIER_GUN): a short warm tracer from
        /// the muzzle to the hit point and the vanilla shotgun shot (ShotgunItem.gunShootSFX[0]), quieter
        /// and higher. #782: the tracer starts at this peer's own muzzle (the relayed one only without a
        /// visual) and the shot plays from a source riding that muzzle. #806: the muzzle flashes and the
        /// drone's body kicks back (visual only). The owner's machine also records the hit for kill credit,
        /// as the flame does.
        /// </summary>
        private static void PlayDroneGunLocal(Vector3 muzzle, Vector3 hitPoint)
        {
            if (muzzle == Vector3.zero || hitPoint == Vector3.zero)
                return;
            // #806 S8 A7: every peer turns its drone toward the shot's end point.
            NoteCombatFacing(hitPoint);

            Vector3 start = _droneVisual != null ? GetDroneGunOrigin() : muzzle;
            EnsureGunFx();
            _gunFxObject.transform.position = start;
            _gunTracer.SetPosition(0, start);
            _gunTracer.SetPosition(1, hitPoint);
            _gunTracer.enabled = true;
            _gunTracerHideAt = Time.time + GUN_TRACER_SECONDS;
            CourierDroneMuzzleFlash.Play(ResolveGunMuzzle(), start, hitPoint - start);
            if (_droneVisual != null)
                CourierDroneRuntimeAssets.PlayGunKick(_droneVisual);

            AudioClip clip = ResolveGunShotClip();
            if (clip != null)
            {
                AudioSource source = EnsureGunAudio(start);
                if (source.outputAudioMixerGroup == null && _gunShotMixerGroup != null)
                    source.outputAudioMixerGroup = _gunShotMixerGroup;
                source.PlayOneShot(clip, GUN_SHOT_VOLUME);
            }

            if (Time.time >= _nextGunShotLogAt)
            {
                _nextGunShotLogAt = Time.time + GUN_SHOT_LOG_INTERVAL_SECONDS;
                Transform audioParent = _gunAudioObject != null ? _gunAudioObject.transform.parent : null;
                Plugin.Log?.LogInfo(
                    $"[Y4NGZ.Drone] gun shot: tracerStart={CourierDroneRuntimeAssets.FormatVector(start)} relayedMuzzle={CourierDroneRuntimeAssets.FormatVector(muzzle)} delta={CourierDroneRuntimeAssets.FormatVector(start - muzzle)} (not applied) audioParent={(audioParent != null ? audioParent.name : "none")}");
            }

            CreditLocalGunAttribution(hitPoint);
        }

        // #701: the owner's machine credits the live enemy nearest the shot's end point (the host aimed
        // at that enemy's center), the gun's half of CreditLocalFlameAttribution.
        private static void CreditLocalGunAttribution(Vector3 hitPoint)
        {
            PlayerControllerB local = ResolveLocalDroneOwner();
            RoundManager roundManager = RoundManager.Instance;
            if (local == null || roundManager == null || roundManager.SpawnedEnemies == null)
                return;

            EnemyAI hitEnemy = null;
            float bestSqr = GUN_CREDIT_RADIUS * GUN_CREDIT_RADIUS;
            for (int i = 0; i < roundManager.SpawnedEnemies.Count; i++)
            {
                EnemyAI enemy = roundManager.SpawnedEnemies[i];
                if (enemy == null || enemy.isEnemyDead || enemy.transform == null)
                    continue;

                float distanceSqr = (ResolveEnemyCenter(enemy) - hitPoint).sqrMagnitude;
                if (distanceSqr > bestSqr)
                    continue;

                bestSqr = distanceSqr;
                hitEnemy = enemy;
            }

            if (hitEnemy == null)
                return;

            ProgressionManager.RecordEnemyHit(hitEnemy, local);
            EmployeeStatistics.RecordEnemyHit(hitEnemy, local);
        }

        // #782: the gun shot diagnostic logs at most once per GUN_SHOT_LOG_INTERVAL_SECONDS.
        private const float GUN_SHOT_LOG_INTERVAL_SECONDS = 5f;
        private static float _nextGunShotLogAt;
        // #782: the object holding _gunShotSource (EnsureGunAudio); the world-space tracer keeps _gunFxObject.
        private static GameObject _gunAudioObject;

        private static void EnsureGunFx()
        {
            if (_gunFxObject != null)
                return;

            _gunFxObject = new GameObject("Y4NGZ_CourierDroneGunFx");
            _gunTracer = _gunFxObject.AddComponent<LineRenderer>();
            _gunTracer.positionCount = 2;
            _gunTracer.useWorldSpace = true;
            _gunTracer.startWidth = GUN_TRACER_WIDTH;
            _gunTracer.endWidth = GUN_TRACER_WIDTH;
            _gunTracer.startColor = GunTracerColor;
            _gunTracer.endColor = GunTracerColor;
            _gunTracer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _gunTracer.receiveShadows = false;
            _gunTracer.sharedMaterial = ResolveGunTracerMaterial();
            _gunTracer.enabled = false;
        }

        /// <summary>
        /// #782: the shot's AudioSource, on its own Y4NGZ_CourierDroneGunAudio object parented to this
        /// peer's gun muzzle (else the drone root) at local zero, so the sound moves with the drone.
        /// Destroying the visual destroys it too: it is recreated when Unity-null and re-parented whenever
        /// the visual changes. Without an active visual it hangs unparented at
        /// <paramref name="fallbackPosition"/>, as the tracer object did.
        /// </summary>
        private static AudioSource EnsureGunAudio(Vector3 fallbackPosition)
        {
            if (_gunAudioObject == null || _gunShotSource == null)
            {
                if (_gunAudioObject != null)
                    UnityEngine.Object.Destroy(_gunAudioObject);

                _gunAudioObject = new GameObject("Y4NGZ_CourierDroneGunAudio");
                _gunShotSource = _gunAudioObject.AddComponent<AudioSource>();
                _gunShotSource.playOnAwake = false;
                _gunShotSource.loop = false;
                _gunShotSource.spatialBlend = 1f;
                _gunShotSource.dopplerLevel = 0f;
                _gunShotSource.rolloffMode = AudioRolloffMode.Logarithmic;
                _gunShotSource.minDistance = 3f;
                _gunShotSource.maxDistance = GUN_SHOT_MAX_DISTANCE;
                _gunShotSource.pitch = GUN_SHOT_PITCH;
            }

            // An inactive visual (the brief hide in a route hop) would silence a child source.
            Transform parent = null;
            if (_droneVisual != null && _droneVisual.activeInHierarchy)
            {
                Transform muzzle = ResolveGunMuzzle();
                parent = muzzle != null ? muzzle : _droneVisual.transform;
            }

            Transform audioTransform = _gunAudioObject.transform;
            if (parent != null)
            {
                if (audioTransform.parent != parent)
                {
                    audioTransform.SetParent(parent, worldPositionStays: false);
                    audioTransform.localPosition = Vector3.zero;
                    audioTransform.localRotation = Quaternion.identity;
                }
            }
            else
            {
                if (audioTransform.parent != null)
                    audioTransform.SetParent(null, worldPositionStays: false);
                audioTransform.position = fallbackPosition;
            }

            return _gunShotSource;
        }

        // One unlit warm-yellow material for the tracer, created on first use and reused for every shot.
        private static Material ResolveGunTracerMaterial()
        {
            if (_gunTracerMaterial != null)
                return _gunTracerMaterial;

            Shader shader = Shader.Find("HDRP/Unlit")
                ?? Shader.Find("Unlit/Color")
                ?? Shader.Find("Sprites/Default")
                ?? Shader.Find("Standard");
            if (shader == null)
                return null;

            _gunTracerMaterial = new Material(shader);
            _gunTracerMaterial.name = "M_Y4NGZCourierDroneGunTracer";
            _gunTracerMaterial.hideFlags = HideFlags.HideAndDontSave;
            _gunTracerMaterial.color = GunTracerColor;
            // HDRP/Unlit reads _UnlitColor; the built-in fallbacks read _Color / _BaseColor.
            if (_gunTracerMaterial.HasProperty("_UnlitColor")) _gunTracerMaterial.SetColor("_UnlitColor", GunTracerColor);
            if (_gunTracerMaterial.HasProperty("_BaseColor")) _gunTracerMaterial.SetColor("_BaseColor", GunTracerColor);
            if (_gunTracerMaterial.HasProperty("_EmissiveColor")) _gunTracerMaterial.SetColor("_EmissiveColor", GunTracerColor * 4f);
            return _gunTracerMaterial;
        }

        /// <summary>
        /// #701: the vanilla shotgun's first shot clip and its mixer group, found once in
        /// StartOfRound.allItemsList. No shotgun there: the gun fires silently (logged once at debug).
        /// </summary>
        private static AudioClip ResolveGunShotClip()
        {
            if (_gunShotClipResolved)
                return _gunShotClip;

            List<Item> items = StartOfRound.Instance != null && StartOfRound.Instance.allItemsList != null
                ? StartOfRound.Instance.allItemsList.itemsList
                : null;
            if (items == null)
                return null;

            _gunShotClipResolved = true;
            for (int i = 0; i < items.Count; i++)
            {
                GameObject prefab = items[i] != null ? items[i].spawnPrefab : null;
                ShotgunItem shotgun = prefab != null ? prefab.GetComponent<ShotgunItem>() : null;
                if (shotgun == null || shotgun.gunShootSFX == null || shotgun.gunShootSFX.Length == 0 || shotgun.gunShootSFX[0] == null)
                    continue;

                _gunShotClip = shotgun.gunShootSFX[0];
                _gunShotMixerGroup = shotgun.gunShootAudio != null ? shotgun.gunShootAudio.outputAudioMixerGroup : null;
                break;
            }

            if (_gunShotClip == null)
                Plugin.Log?.LogDebug("Courier Drone gun: no ShotgunItem shot clip in allItemsList; the gun fires silently.");
            return _gunShotClip;
        }

        private static void UpdateGunTracer()
        {
            if (_gunTracerHideAt > 0f && Time.time >= _gunTracerHideAt)
                HideGunTracer();
        }

        private static void HideGunTracer()
        {
            _gunTracerHideAt = 0f;
            if (_gunTracer != null)
                _gunTracer.enabled = false;
        }

        /// <summary>
        /// #701: drops every started enemy swing, re-arms the burst and gun gates and hides the gun
        /// tracer. #806 S8: re-arms the rotor and gun noise gates and forgets the rotor's same-spot
        /// count, its last spot and its first-noise log. Runs on round reset, a host State with no
        /// drone out, and drone death.
        /// </summary>
        private static void ResetDroneCombatState()
        {
            PendingDroneSwings.Clear();
            _burstGate.Reset();
            _gunGate.Reset();
            _rotorNoiseGate.Reset();
            _gunNoiseGate.Reset();
            _rotorNoiseRepeat = 0;
            _rotorNoiseLastPosition = Vector3.zero;
            _rotorNoiseLogged = false;
            HideGunTracer();
        }

        // #701, host only: an enemy swing at the drone that started and has not landed or expired.
        private readonly struct PendingDroneSwing
        {
            internal readonly EnemyAI Enemy;
            internal readonly DroneAttacker Attacker;
            internal readonly float StartedAt;

            internal PendingDroneSwing(EnemyAI enemy, DroneAttacker attacker, float startedAt)
            {
                Enemy = enemy;
                Attacker = attacker;
                StartedAt = startedAt;
            }
        }

        // #806 S8, host only: an enemy the DoAIInterval postfix steered toward the drone, the
        // destination that left it with (EnemyAI.destination right after SetDestinationToPosition) and
        // (F4) the Time.time its path to the drone was last found complete (NegativeInfinity: not yet).
        private readonly struct PulledEnemy
        {
            internal readonly EnemyAI Enemy;
            internal readonly Vector3 Target;
            internal readonly float PathCheckedAt;

            internal PulledEnemy(EnemyAI enemy, Vector3 target, float pathCheckedAt)
            {
                Enemy = enemy;
                Target = target;
                PathCheckedAt = pathCheckedAt;
            }
        }

        private static void StartPendingDroneSwing(EnemyAI enemy, DroneAttacker attacker)
        {
            PendingDroneSwings.Add(new PendingDroneSwing(enemy, attacker, Time.time));
        }

        /// <summary>
        /// #701, host only, every frame: a started swing lands once, inside its profile's hit window,
        /// if the enemy is still alive, on the drone's side and within its reach plus
        /// SWING_LAND_REACH_SLACK. A swing that never connects in its window is dropped.
        /// </summary>
        private static void ResolvePendingDroneSwings()
        {
            if (PendingDroneSwings.Count == 0)
                return;
            if (!IsServerAuthority() || !CanDroneBeDamaged())
            {
                PendingDroneSwings.Clear();
                return;
            }

            float now = Time.time;
            Vector3 dronePosition = GetDroneTargetPosition();
            for (int i = PendingDroneSwings.Count - 1; i >= 0; i--)
            {
                PendingDroneSwing swing = PendingDroneSwings[i];
                EnemyAI enemy = swing.Enemy;
                DroneAttackProfile profile = DroneCombatRules.GetProfile(swing.Attacker);
                if (enemy == null
                    || enemy.isEnemyDead
                    || !EnemySharesDroneSpace(enemy)
                    || DroneCombatRules.IsSwingExpired(swing.StartedAt, profile.HitDelay, profile.HitWindow, now))
                {
                    PendingDroneSwings.RemoveAt(i);
                    continue;
                }

                if (!DroneCombatRules.IsSwingHitDue(swing.StartedAt, profile.HitDelay, profile.HitWindow, now))
                    continue;

                float reach = profile.Reach + SWING_LAND_REACH_SLACK;
                if (dronePosition == Vector3.zero || (enemy.transform.position - dronePosition).sqrMagnitude > reach * reach)
                    continue;

                PendingDroneSwings.RemoveAt(i);
                ApplyDroneDamage(profile.Damage, enemy);
                // A killing hit already cleared the list (DestroyDroneLocal -> ResetDroneCombatState).
                if (!CanDroneBeDamaged())
                    return;
            }
        }

        private static GameObject SpawnCompanionEffect(string assetName, Vector3 position, Quaternion rotation, float destroyAfter)
        {
            return ActivateCompanionEffect(
                CourierDroneRuntimeAssets.InstantiateCompanionPrefab(assetName, position, rotation), destroyAfter);
        }

        // #782: a child of parent at local zero / identity, so it follows that transform.
        private static GameObject SpawnCompanionEffect(string assetName, Transform parent, float destroyAfter)
        {
            return ActivateCompanionEffect(
                CourierDroneRuntimeAssets.InstantiateCompanionPrefab(assetName, parent), destroyAfter);
        }

        private static GameObject ActivateCompanionEffect(GameObject effect, float destroyAfter)
        {
            if (effect == null)
                return null;

            effect.SetActive(true);
            ParticleSystem[] systems = effect.GetComponentsInChildren<ParticleSystem>(includeInactive: true);
            for (int i = 0; i < systems.Length; i++)
            {
                ParticleSystem system = systems[i];
                if (system == null)
                    continue;

                system.gameObject.SetActive(true);
                system.Play(withChildren: true);
            }

            UnityEngine.Object.Destroy(effect, destroyAfter);
            return effect;
        }

        /// <summary>
        /// <paramref name="attackedByDrone"/> separates the two kinds of threat (F-DRONE-7): an
        /// enemy the drone actually burned/shot, or one a pointer order named, may be steered off
        /// the crew; an enemy that merely walked within DRONE_PROXIMITY_AGGRO_RADIUS may not.
        /// </summary>
        private static void MarkDroneThreat(EnemyAI enemy, float seconds, bool attackedByDrone = false)
        {
            ulong key = GetEnemyKey(enemy);
            float expiresAt = Time.time + Mathf.Max(0.1f, seconds);
            DroneThreats[key] = expiresAt;
            if (attackedByDrone)
                DroneAttackThreats[key] = expiresAt;
        }

        private static bool IsDroneThreat(EnemyAI enemy)
        {
            return IsThreatEntryLive(DroneThreats, GetEnemyKey(enemy));
        }

        private static bool IsDroneAttackThreat(EnemyAI enemy)
        {
            return IsThreatEntryLive(DroneAttackThreats, GetEnemyKey(enemy));
        }

        // #806 S8 A4: a live sight mark (DroneSightThreats, host only).
        private static bool IsDroneSightThreat(EnemyAI enemy)
        {
            return IsThreatEntryLive(DroneSightThreats, GetEnemyKey(enemy));
        }

        private static bool IsThreatEntryLive(Dictionary<ulong, float> threats, ulong key)
        {
            if (!threats.TryGetValue(key, out float expiresAt))
                return false;
            if (Time.time <= expiresAt)
                return true;

            threats.Remove(key);
            return false;
        }

        /// <summary>
        /// Steers <paramref name="enemy"/> toward the drone's ground point for this interval and remembers it
        /// as pulled. #806 S8 F4: when the pull starts and then every DroneCombatRules.PullPathRecheckSeconds,
        /// the destination is set through vanilla's path test (EnemyAI.SetDestinationToPosition with
        /// checkForPath, EnemyAI.cs:515-533: NavMeshAgent.CalculatePath, and the path's last corner must be
        /// within 1.55 m of the target); false means that test ran and found no complete path, and nothing
        /// was steered. An agent off the NavMesh is steered untested and tested on a later interval.
        /// </summary>
        private static bool SteerEnemyTowardDrone(EnemyAI enemy, Vector3 dronePosition)
        {
            try
            {
                ulong key = GetEnemyKey(enemy);
                bool pulling = PulledEnemies.TryGetValue(key, out PulledEnemy previous);
                float pathCheckedAt = pulling ? previous.PathCheckedAt : float.NegativeInfinity;
                float now = Time.time;
                if (DroneCombatRules.IsPullPathCheckDue(!pulling, pathCheckedAt, now)
                    && enemy.agent != null
                    && enemy.agent.enabled
                    && enemy.agent.isOnNavMesh)
                {
                    if (!enemy.SetDestinationToPosition(dronePosition, checkForPath: true))
                        return false;
                    pathCheckedAt = now;
                }
                else
                {
                    // F-DRONE-7: SetDestinationToPosition already drives the agent; the extra direct
                    // agent.SetDestination fought whatever the AI set for itself the same frame.
                    enemy.SetDestinationToPosition(dronePosition);
                }

                // #806 S8: remembered so the interval the pull ends can hand the enemy back.
                PulledEnemies[key] = new PulledEnemy(enemy, enemy.destination, pathCheckedAt);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"Courier Drone enemy aggro steer skipped for {enemy.GetType().Name}: {ex.Message}");
            }

            return true;
        }

        /// <summary>
        /// #806 S8 F4, host only: <paramref name="enemy"/> has no complete path to the drone. Its sight mark
        /// goes, and for DroneCombatRules.PullUnreachableCooldownSeconds nothing pulls or marks it
        /// (IsEnemyPullCoolingDown); the caller hands it back when it was pulled.
        /// </summary>
        private static void NoteEnemyCannotReachDrone(EnemyAI enemy, DroneAttacker attacker)
        {
            ulong key = GetEnemyKey(enemy);
            PullUnreachableAtByEnemy[key] = Time.time;
            DroneSightThreats.Remove(key);
            Plugin.Log?.LogDebug(
                $"[Y4NGZ.Drone] pull released: {attacker} #{key} has no path to the drone; not pulled or marked for {DroneCombatRules.PullUnreachableCooldownSeconds:0.#}s");
        }

        // #806 S8 F4: whether enemy is inside its no-path cooldown; an expired entry is dropped.
        private static bool IsEnemyPullCoolingDown(EnemyAI enemy)
        {
            ulong key = GetEnemyKey(enemy);
            if (!PullUnreachableAtByEnemy.TryGetValue(key, out float foundAt))
                return false;
            if (DroneCombatRules.IsPullUnreachableCooldownActive(foundAt, Time.time))
                return true;

            PullUnreachableAtByEnemy.Remove(key);
            return false;
        }

        /// <summary>
        /// #806 S8 F1/F2: the vanilla fields DroneCombatRules.IsVanillaRetreatOrHold and
        /// DroneCombatRules.ResumesChaseOnHandBack read, for <paramref name="enemy"/> resolved as
        /// <paramref name="attacker"/> (ResolveDroneAttacker, so each cast matches its type).
        /// </summary>
        private static DroneEnemyFlags ReadDroneEnemyFlags(EnemyAI enemy, DroneAttacker attacker)
        {
            switch (attacker)
            {
                case DroneAttacker.SandSpider:
                    return ((SandSpiderAI)enemy).watchFromDistance ? DroneEnemyFlags.WatchingFromDistance : DroneEnemyFlags.None;
                case DroneAttacker.Crawler:
                    return ((CrawlerAI)enemy).lostPlayerInChase ? DroneEnemyFlags.LostChaseTarget : DroneEnemyFlags.None;
                case DroneAttacker.HoarderBug:
                    return ((HoarderBugAI)enemy).lostPlayerInChase ? DroneEnemyFlags.LostChaseTarget : DroneEnemyFlags.None;
                case DroneAttacker.Baboon:
                    return ((BaboonBirdAI)enemy).aggressiveMode == 2 ? DroneEnemyFlags.Charging : DroneEnemyFlags.None;
                case DroneAttacker.MouthDog:
                    return ((MouthDogAI)enemy).coweringOnFloor ? DroneEnemyFlags.Cowering : DroneEnemyFlags.None;
                case DroneAttacker.ForestGiant:
                    return ((ForestGiantAI)enemy).lostPlayerInChase ? DroneEnemyFlags.LostChaseTarget : DroneEnemyFlags.None;
                case DroneAttacker.SpringMan:
                {
                    SpringManAI spring = (SpringManAI)enemy;
                    DroneEnemyFlags flags = DroneEnemyFlags.None;
                    if (spring.stoppingMovement)
                        flags |= DroneEnemyFlags.FrozenBySight;
                    if (spring.onCooldownPhase > 0f)
                        flags |= DroneEnemyFlags.OnCooldown;
                    return flags;
                }
                case DroneAttacker.Butler:
                {
                    ButlerEnemyAI butler = (ButlerEnemyAI)enemy;
                    DroneEnemyFlags flags = DroneEnemyFlags.None;
                    if (butler.killedLastTarget)
                        flags |= DroneEnemyFlags.LeavingCrimeScene;
                    if (butler.lostPlayerInChase)
                        flags |= DroneEnemyFlags.LostChaseTarget;
                    return flags;
                }
                case DroneAttacker.Masked:
                    return ((MaskedPlayerEnemy)enemy).lostPlayerInChase ? DroneEnemyFlags.LostChaseTarget : DroneEnemyFlags.None;
                default:
                    return DroneEnemyFlags.None;
            }
        }

        /// <summary>
        /// #806 S8, host only: <paramref name="enemy"/> was pulled and the pull no longer applies (its mark
        /// lapsed, a player has priority, the drone retreats, the drone is gone or not damageable, it is on
        /// the other side).
        /// Forgets it and hands it back to its own AI (HandBackPulledEnemy).
        /// </summary>
        private static void ReleasePulledEnemy(EnemyAI enemy)
        {
            ulong key = GetEnemyKey(enemy);
            if (!PulledEnemies.TryGetValue(key, out PulledEnemy pulled))
                return;

            PulledEnemies.Remove(key);
            HandBackPulledEnemy(enemy, pulled.Target);
        }

        /// <summary>
        /// #806 S8, host only: a pulled enemy whose destination is still the drone spot it was given would
        /// walk there for up to 16 s more, because a vanilla search waits that long to reach the node it
        /// set before ours (EnemyAI.cs:1117, 1134-1160). Only the enemy's owner hands it back: one whose
        /// ownership moved to a client after the pull (e.g. JesterAI.cs:127-130) is only forgotten, since
        /// writing the host's non-owned copy would leave a stale movingTowardsTargetPlayer there if
        /// ownership returns. An enemy whose AI already chose a new destination, or (F1) already went back
        /// to moving toward its target player, is left alone. Otherwise, in order:
        /// F1, a chase vanilla drives through movingTowardsTargetPlayer, which the pull's
        /// SetDestinationToPosition cleared (EnemyAI.cs:535), resumes toward its live target
        /// (DroneCombatRules.ResumesChaseOnHandBack); an enemy whose AI set its goal only once goes back to
        /// it (TryHandBackToOwnGoal); a searching enemy is put back on the node its search is waiting for;
        /// any other is sent to where it stands, so it arrives at once and its own AI picks what comes next.
        /// </summary>
        private static void HandBackPulledEnemy(EnemyAI enemy, Vector3 target)
        {
            if (enemy == null || enemy.isEnemyDead || RoundManager.Instance == null)
                return;
            if (!enemy.IsOwner)
                return;
            if (enemy.movingTowardsTargetPlayer && enemy.targetPlayer != null)
                return;
            if ((enemy.destination - target).sqrMagnitude > PULL_RELEASE_MATCH_RADIUS * PULL_RELEASE_MATCH_RADIUS)
                return;

            DroneAttacker attacker = ResolveDroneAttacker(enemy);
            // ForestGiantAI chases chasingPlayer (ForestGiantAI.cs:281); every other type targetPlayer.
            PlayerControllerB chaseTarget = enemy is ForestGiantAI giant ? giant.chasingPlayer : enemy.targetPlayer;
            if (chaseTarget != null
                && chaseTarget.isPlayerControlled
                && !chaseTarget.isPlayerDead
                && DroneCombatRules.ResumesChaseOnHandBack(attacker, enemy.currentBehaviourStateIndex, ReadDroneEnemyFlags(enemy, attacker)))
            {
                enemy.SetMovingTowardsTargetPlayer(chaseTarget);
                return;
            }

            if (TryHandBackToOwnGoal(enemy))
                return;

            AISearchRoutine search = enemy.currentSearch;
            if (search != null && search.inProgress && search.currentTargetNode != null)
                enemy.SetDestinationToPosition(search.currentTargetNode.transform.position);
            else
                enemy.SetDestinationToPosition(enemy.transform.position);
        }

        /// <summary>
        /// #806 S8, host only, for an enemy this peer owns (HandBackPulledEnemy is its only caller): states
        /// whose AI set its destination once and then only waits to arrive, so a hand-back to its own
        /// position would leave it standing. A hoarding bug returning to its nest (state 1;
        /// HoarderBugAI.cs:283-289, 391) goes back to the nest; a forest giant investigating (state 0;
        /// ForestGiantAI.cs:233-246) to that spot; an enraged eyeless dog (state 2, not lunging) searches
        /// near the noise it last heard (MouthDogAI.SearchForPreviouslyHeardSound, 354-364), the step it
        /// takes on reaching its destination (323-331).
        /// </summary>
        private static bool TryHandBackToOwnGoal(EnemyAI enemy)
        {
            if (enemy is HoarderBugAI bug && bug.currentBehaviourStateIndex == 1)
            {
                enemy.SetDestinationToPosition(bug.nestPosition);
                return true;
            }
            if (enemy is ForestGiantAI giant && giant.currentBehaviourStateIndex == 0 && giant.investigating)
            {
                enemy.SetDestinationToPosition(giant.investigatePosition);
                return true;
            }
            if (enemy is MouthDogAI dog && dog.currentBehaviourStateIndex == 2 && !dog.inLunge)
            {
                dog.SearchForPreviouslyHeardSound();
                return true;
            }

            return false;
        }

        /// <summary>
        /// #806 S8: hands every pulled enemy back (host only) and forgets them all (every peer). Runs
        /// on drone death, teardown, every reset and (F3) when the drone parks at the ship.
        /// </summary>
        private static void ReleaseAllPulledEnemies()
        {
            if (PulledEnemies.Count == 0)
                return;

            if (IsServerAuthority())
            {
                foreach (KeyValuePair<ulong, PulledEnemy> entry in PulledEnemies)
                {
                    try
                    {
                        HandBackPulledEnemy(entry.Value.Enemy, entry.Value.Target);
                    }
                    catch (Exception ex)
                    {
                        WarnOncePerEnemyType(WarnGroupAttack, entry.Value.Enemy, "pull release", ex);
                    }
                }
            }

            PulledEnemies.Clear();
        }

        private static bool EnemySharesDroneSpace(EnemyAI enemy)
        {
            return enemy != null && enemy.isOutside != _droneIsInside;
        }

        private static Vector3 GetDroneTargetPosition()
        {
            return CurrentDroneGroundPositionOr(_droneGroundPosition);
        }

        private static ulong GetEnemyKey(EnemyAI enemy)
        {
            if (enemy == null)
                return 0;
            if (enemy.NetworkObject != null)
                return enemy.NetworkObjectId;

            return unchecked((ulong)enemy.GetInstanceID());
        }

        private static void ApplyDroneDamage(int damage, EnemyAI sourceEnemy)
        {
            if (damage <= 0 || !CanDroneBeDamaged())
                return;
            if (!IsServerAuthority())
                return;

            _droneHealth = Mathf.Max(0, _droneHealth - damage);
            bool bigHit = damage > 3;
            PlayDroneHitLocal(damage, bigHit, _droneHealth);
            BroadcastDroneHit(damage, bigHit, _droneHealth);
            // #701: incoming damage answers with one flame burst at the attacker, a killing hit too.
            if (_burstGate.TryConsume(Time.time, DroneCombatRules.BurstCooldownSeconds))
                FireFlameBurst(ResolveBurstAim(sourceEnemy));
            if (_droneHealth <= 0)
            {
                DestroyDroneFromDamage(sourceEnemy);
                return;
            }

            // F-DRONE-4: break off once the drone is nearly dead rather than trading to zero.
            if (_droneHealth <= DRONE_RETREAT_HEALTH && !IsCombatRetreatActive())
                BeginCombatRetreat();

            BroadcastDroneState();
        }

        // #701: from the drone toward the attacker; zero (the drone's forward) without one.
        private static Vector3 ResolveBurstAim(EnemyAI sourceEnemy)
        {
            Vector3 origin = GetDroneCombatPosition();
            if (sourceEnemy == null || sourceEnemy.transform == null || origin == Vector3.zero)
                return Vector3.zero;

            return ResolveEnemyBurstPoint(sourceEnemy, origin) - origin;
        }

        private static void PlayDroneHitLocal(int damageAmount, bool bigHit, int healthAfter)
        {
            if (_droneVisual == null)
                return;

            Vector3 joltDirection = UnityEngine.Random.insideUnitSphere;
            joltDirection.y = 0f;
            if (joltDirection.sqrMagnitude <= 0.001f)
                joltDirection = Vector3.right;
            CourierDroneRuntimeAssets.PlayHitReaction(
                _droneVisual,
                bigHit,
                joltDirection.normalized,
                DRONE_HIT_JOLT_DISTANCE,
                DRONE_HIT_JOLT_SECONDS);
            MaybeDisplayOwnerAttackWarning(healthAfter);
        }

        private static void MaybeDisplayOwnerAttackWarning(int healthAfter)
        {
            if (healthAfter <= 0 || Time.time < _nextDroneAttackWarningAt)
                return;

            _nextDroneAttackWarningAt = Time.time + DRONE_ATTACK_WARNING_INTERVAL;
            int healthPercent = Mathf.CeilToInt(Mathf.Clamp01(healthAfter / (float)DRONE_MAX_HEALTH) * 100f);
            DisplayOwnerTip(_ownerPlayerId, $"Under attack — {healthPercent}%", isWarning: true);
        }

        /// <summary>
        /// #500, every peer: turns the enemy toward the drone, then plays exactly the animator and audio
        /// calls of that enemy's vanilla attack - no player id, no player damage, no behaviour-state or
        /// agent change. The host applies the drone damage separately.
        /// </summary>
        private static void PlayEnemyDroneAttackLocal(EnemyAI enemy, DroneAttacker attacker, Vector3 dronePosition)
        {
            // A real Bracken or masked kill on this peer owns the 'killing' bool; neither start nor clear it.
            if (enemy is FlowermanAI busyFlowerman && (busyFlowerman.inKillAnimation || busyFlowerman.carryingPlayerBody))
                return;
            if (enemy is MaskedPlayerEnemy busyMasked && busyMasked.inKillAnimation)
                return;

            try
            {
                SnapEnemyYawToward(enemy, dronePosition);
                Animator animator = enemy.creatureAnimator;
                switch (attacker)
                {
                    case DroneAttacker.SandSpider:
                    {
                        // Body of SandSpiderAI's hit-player ClientRpc, SandSpiderAI.cs:1405-1408.
                        SandSpiderAI spider = (SandSpiderAI)enemy;
                        animator.SetTrigger("attack");
                        spider.overrideAnimation = 0.8f;
                        spider.creatureSFX.PlayOneShot(spider.attackSFX);
                        WalkieTalkie.TransmitOneShotAudio(spider.creatureSFX, spider.attackSFX);
                        break;
                    }
                    case DroneAttacker.Crawler:
                    {
                        // Body of CrawlerAI's hit-player ClientRpc, CrawlerAI.cs:583-587; the agent
                        // recoil at 588 is gameplay, not presentation, and is skipped.
                        CrawlerAI crawler = (CrawlerAI)enemy;
                        if (!crawler.inSpecialAnimation)
                            animator.SetTrigger("HitPlayer");
                        crawler.creatureVoice.PlayOneShot(crawler.bitePlayerSFX);
                        break;
                    }
                    case DroneAttacker.HoarderBug:
                    {
                        // Body of HoarderBugAI's hit-player ClientRpc, HoarderBugAI.cs:999-1004.
                        HoarderBugAI hoarderBug = (HoarderBugAI)enemy;
                        if (!hoarderBug.isEnemyDead)
                        {
                            animator.SetTrigger("HitPlayer");
                            hoarderBug.creatureSFX.PlayOneShot(hoarderBug.hitPlayerSFX);
                            WalkieTalkie.TransmitOneShotAudio(hoarderBug.creatureSFX, hoarderBug.hitPlayerSFX);
                        }
                        break;
                    }
                    case DroneAttacker.Baboon:
                    {
                        // BaboonBirdAI.OnCollideWithEnemy, BaboonBirdAI.cs:375-379, which vanilla also
                        // runs locally on every peer.
                        AudioClip hitClip = enemy.enemyType.audioClips[5];
                        animator.ResetTrigger("Hit");
                        animator.SetTrigger("Hit");
                        enemy.creatureSFX.PlayOneShot(hitClip);
                        WalkieTalkie.TransmitOneShotAudio(enemy.creatureSFX, hitClip);
                        if (RoundManager.Instance != null)
                            RoundManager.Instance.PlayAudibleNoise(enemy.creatureSFX.transform.position, 8f, 0.7f);
                        break;
                    }
                    case DroneAttacker.Nutcracker:
                    {
                        // The presentation half of NutcrackerEnemyAI.LegKickPlayer, NutcrackerEnemyAI.cs:
                        // 1207-1210; the kill, retarget and state switch around it are skipped.
                        NutcrackerEnemyAI nutcracker = (NutcrackerEnemyAI)enemy;
                        animator.SetTrigger("Kick");
                        nutcracker.creatureSFX.Stop();
                        nutcracker.torsoTurnAudio.volume = 0f;
                        nutcracker.creatureSFX.PlayOneShot(nutcracker.kickSFX);
                        break;
                    }
                    case DroneAttacker.Flowerman:
                    {
                        // The animator and audio half of the Bracken kill: KillPlayerAnimationClientRpc
                        // (FlowermanAI.cs:738) and killAnimation (760-761). 'killing' is held 0.65 s, a
                        // deliberate deviation from 773-775 (no body is carried; see
                        // FLOWERMAN_DRONE_KILL_SECONDS); the player, body, agent and state halves are skipped.
                        FlowermanAI flowerman = (FlowermanAI)enemy;
                        animator.SetBool("killing", true);
                        WalkieTalkie.TransmitOneShotAudio(flowerman.crackNeckAudio, flowerman.crackNeckSFX);
                        flowerman.crackNeckAudio.PlayOneShot(flowerman.crackNeckSFX);
                        StartCoroutineOnAvailableHost(ClearFlowermanDroneKillRoutine(flowerman));
                        break;
                    }
                    case DroneAttacker.Jester:
                    {
                        // The animator and audio half of JesterAI.killPlayerAnimation (JesterAI.cs:406
                        // and 410); the kill, body grab and inKillAnimation hold are skipped.
                        JesterAI jester = (JesterAI)enemy;
                        if (jester.inKillAnimation)
                            break;

                        jester.creatureSFX.PlayOneShot(jester.killPlayerSFX);
                        animator.SetTrigger("KillPlayer");
                        break;
                    }
                    case DroneAttacker.Butler:
                    {
                        // StabPlayerClientRpc's animator and audio (ButlerEnemyAI.cs:1589 and 1591); its
                        // stab blood (1590) is skipped, the drone does not bleed.
                        animator.SetTrigger("Stab");
                        enemy.creatureSFX.PlayOneShot(enemy.enemyType.audioClips[0]);
                        break;
                    }
                    case DroneAttacker.Masked:
                    {
                        // The animator and audio half of the masked grab: KillPlayerAnimationClientRpc
                        // (MaskedPlayerEnemy.cs:1651) and killAnimation (1668-1669). 'killing' is held
                        // MASKED_DRONE_KILL_SECONDS; the player, agent and position halves are skipped.
                        MaskedPlayerEnemy masked = (MaskedPlayerEnemy)enemy;
                        AudioClip grabClip = masked.enemyType.audioClips[0];
                        animator.SetBool("killing", true);
                        WalkieTalkie.TransmitOneShotAudio(masked.creatureSFX, grabClip);
                        masked.creatureSFX.PlayOneShot(grabClip);
                        StartCoroutineOnAvailableHost(ClearMaskedDroneKillRoutine(masked));
                        break;
                    }
                    // ForestGiant: its grab is the 'EatPlayer' animation around a held player
                    // (ForestGiantAI.cs:883-903), a 4.6 s eat with nothing in hand here. SpringMan: its
                    // contact hit has no animation of its own (SpringManAI.cs:598-604). Both only turn.
                }
            }
            catch (Exception ex)
            {
                WarnOncePerEnemyType(WarnGroupAttack, enemy, "attack presentation", ex);
            }
        }

        /// <summary>
        /// Turns the enemy's yaw to face <paramref name="targetPosition"/>, keeping its x/z tilt, as
        /// vanilla attacks do as they land (NutcrackerEnemyAI.cs:1201-1203, FlowermanAI.cs:746-749).
        /// </summary>
        private static void SnapEnemyYawToward(EnemyAI enemy, Vector3 targetPosition)
        {
            Transform enemyTransform = enemy.transform;
            Vector3 toTarget = targetPosition - enemyTransform.position;
            toTarget.y = 0f;
            if (toTarget.sqrMagnitude <= 0.001f)
                return;

            Vector3 euler = enemyTransform.eulerAngles;
            euler.y = Mathf.Atan2(toTarget.x, toTarget.z) * Mathf.Rad2Deg;
            enemyTransform.eulerAngles = euler;
        }

        private static IEnumerator ClearFlowermanDroneKillRoutine(FlowermanAI flowerman)
        {
            yield return new WaitForSeconds(FLOWERMAN_DRONE_KILL_SECONDS);
            // The Bracken may have despawned, or a real kill that started meanwhile now owns the bool
            // (FlowermanAI.cs:736-738).
            if (flowerman == null || flowerman.creatureAnimator == null || flowerman.inKillAnimation)
                yield break;

            flowerman.creatureAnimator.SetBool("killing", false);
        }

        private static IEnumerator ClearMaskedDroneKillRoutine(MaskedPlayerEnemy masked)
        {
            yield return new WaitForSeconds(MASKED_DRONE_KILL_SECONDS);
            // The masked may have despawned, or a real grab that started meanwhile now owns the bool
            // (MaskedPlayerEnemy.cs:1649-1651).
            if (masked == null || masked.creatureAnimator == null || masked.inKillAnimation)
                yield break;

            masked.creatureAnimator.SetBool("killing", false);
        }

        private const string WarnGroupSight = "sight";
        private const string WarnGroupAttack = "attack";
        private const string WarnGroupFlame = "flame";

        /// <summary>One warning per enemy type and <paramref name="group"/> per session, message only: these paths run per hit.</summary>
        private static void WarnOncePerEnemyType(string group, EnemyAI enemy, string context, Exception ex)
        {
            string typeName = enemy != null ? enemy.GetType().Name : "<null>";
            if (LogGate.Once("Y4NGZUpgrades.CourierDrone." + group + ":" + typeName, LogScope.Session))
                Plugin.Log?.LogWarning($"Courier Drone {context} failed for {typeName}: {ex.Message}");
        }

        private static void DestroyDroneFromDamage(EnemyAI sourceEnemy)
        {
            if (_droneDestroyedThisRound)
                return;

            _droneHealth = 0;
            _droneDestroyedThisRound = true;
            Vector3 deathPosition = CurrentDroneGroundPositionOr(_droneGroundPosition);
            if (deathPosition != Vector3.zero)
                _droneGroundPosition = deathPosition;

            DestroyDroneLocal(dropCargo: true, notifyOwner: true);
            BroadcastDroneDeath(_droneGroundPosition, _droneIsInside);
            BroadcastDroneState();
        }

        private static void DestroyDroneLocal(bool dropCargo, bool notifyOwner)
        {
            StopManualControl(resumeDrone: false, notifyOwner: false);
            _routeVersion++;
            CourierDroneRuntimeAssets.StopMagnetSound(_droneVisual);
            // F-DRONE-12: the wreck lingers for DRONE_DEATH_VISUAL_SECONDS so the explode animation
            // can play, and the looping propeller source was only ever stopped by OnDisable, which
            // never fires on the orphaned object - so an exploded drone kept humming for five
            // seconds.
            CourierDroneRuntimeAssets.StopPropellerSound(_droneVisual);
            GameObject deathVisual = _droneVisual;
            CourierDroneRuntimeAssets.DisableDroneHitbox(deathVisual);
            Vector3 effectPosition = deathVisual != null
                ? deathVisual.transform.position
                : ToFlightPosition(_droneGroundPosition);
            bool animatedDeath = deathVisual != null && CourierDroneRuntimeAssets.PlayDeath(deathVisual);

            if (dropCargo)
                DropCarriedScrapAtDrone();
            else
                ReleaseCarriedItems();

            DroneThreats.Clear();
            DroneAttackThreats.Clear();
            DroneSightThreats.Clear();
            ReleaseAllPulledEnemies();
            PullUnreachableAtByEnemy.Clear();
            NextDroneHitByEnemy.Clear();
            NextDogEnrageAtByEnemy.Clear();
            DogDroneEnrageTargetByEnemy.Clear();
            ClearCombatFacing();
            ResetDroneCombatState();
            _mode = DroneMode.NotSpawned;
            _ownFlightRouteVersion = -1;
            _isFollowingPlayer = false;
            _followSettled = false;
            ClearFollowPathCache();
            _commandCooldownEnd = 0f;
            _combatLandedUntil = 0f;
            _magnetPickupActive = false;
            _nextDroneAttackWarningAt = 0f;
            _retreatUntil = 0f;
            _lastManualPoseAt = 0f;
            ClearPointerTargetState();

            if (!animatedDeath)
                SpawnDroneDeathEffect(effectPosition, deathVisual != null ? "visual" : "ground");

            if (deathVisual != null)
            {
                UnityEngine.Object.Destroy(deathVisual, animatedDeath ? DRONE_DEATH_VISUAL_SECONDS : 0f);
                if (_droneVisual == deathVisual)
                {
                    _droneVisual = null;
                    ClearDroneRendererCache();
                }
            }

            if (notifyOwner)
                DisplayOwnerTip(_ownerPlayerId, "Drone destroyed. It can be redeployed next round.", isWarning: true);
            // #701: a destroyed drone has no owner.
            ReleaseDroneOwner();
        }

        // The flash sits at this peer's own drone visual (its position before the destroy), or at the last
        // ground flight position when it has none; unparented, since the visual is destroyed right after.
        private static void SpawnDroneDeathEffect(Vector3 position, string source)
        {
            if (position == Vector3.zero)
                return;

            Plugin.Log?.LogInfo($"[Y4NGZ.Drone] death flash at {CourierDroneRuntimeAssets.FormatVector(position)} source={source}");
            GameObject flash = new GameObject("Y4NGZ_CourierDroneDeathFlash");
            flash.transform.position = position;
            Light light = flash.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = new Color(1f, 0.22f, 0.12f);
            light.range = 6f;
            light.intensity = 9f;
            light.shadows = LightShadows.None;
            UnityEngine.Object.Destroy(flash, 0.45f);
        }
    }
}
