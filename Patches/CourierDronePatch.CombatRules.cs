using System;

namespace Y4NGZUpgrades.Patches
{
    internal static partial class CourierDronePatch
    {
        // #701: vanilla enemies that can attack the drone; DroneCombatRules.GetProfile holds their numbers.
        internal enum DroneAttacker
        {
            None,
            SandSpider,
            Crawler,
            HoarderBug,
            Baboon,
            Nutcracker,
            Flowerman,
            MouthDog,
            Jester,
            ForestGiant,
            SpringMan,
            Butler,
            Masked
        }

        internal readonly struct DroneAttackProfile
        {
            internal readonly float Reach;
            internal readonly float Cooldown;
            internal readonly int Damage;
            // Seconds after the swing starts before its damage can land, then how long it can land.
            internal readonly float HitDelay;
            internal readonly float HitWindow;

            internal DroneAttackProfile(float reach, float cooldown, int damage, float hitDelay, float hitWindow)
            {
                Reach = reach;
                Cooldown = cooldown;
                Damage = damage;
                HitDelay = hitDelay;
                HitWindow = hitWindow;
            }
        }

        // #806 S8 A4: what the host's sight check does with an enemy's sight mark on the drone.
        internal enum DroneSightDecision
        {
            Keep,
            Mark,
            Clear
        }

        // #806 S8 F2: why an enemy is pulled toward the drone. Sight: its own sight mark (the eyeless dog's
        // hearing mark included). Attack: the drone attacked it or a pointer order named it (DroneAttackThreats).
        internal enum DronePullSource
        {
            None,
            Sight,
            Attack
        }

        /// <summary>
        /// #806 S8 F1/F2: vanilla AI fields the pull and the hand-back read, one bit per field; each bit
        /// is set only for the types named. The vanilla lines are cited on DroneCombatRules.IsVanillaRetreatOrHold
        /// and DroneCombatRules.ResumesChaseOnHandBack.
        /// </summary>
        [Flags]
        internal enum DroneEnemyFlags
        {
            None = 0,
            // SandSpiderAI.watchFromDistance.
            WatchingFromDistance = 1 << 0,
            // BaboonBirdAI.aggressiveMode == 2.
            Charging = 1 << 1,
            // MouthDogAI.coweringOnFloor.
            Cowering = 1 << 2,
            // SpringManAI.stoppingMovement.
            FrozenBySight = 1 << 3,
            // SpringManAI.onCooldownPhase > 0.
            OnCooldown = 1 << 4,
            // ButlerEnemyAI.killedLastTarget.
            LeavingCrimeScene = 1 << 5,
            // lostPlayerInChase of CrawlerAI, HoarderBugAI, ForestGiantAI, ButlerEnemyAI and MaskedPlayerEnemy.
            LostChaseTarget = 1 << 6
        }

        /// <summary>
        /// #701: the drone's combat numbers and pure rules. No Unity calls and no reads of
        /// CourierDronePatch statics, so a plain .NET process can load and exercise it.
        /// </summary>
        internal static class DroneCombatRules
        {
            internal const float BurstReach = 3.5f;
            internal const float BurstHalfAngleDegrees = 40f;
            // One damage-triggered burst per 2 s of incoming damage.
            internal const float BurstCooldownSeconds = 2f;
            internal const float BurstBurnDuration = 3f;
            // 0: the burn sets the enemy alight (visual and panic) and the flame ticks deal the damage.
            internal const int BurstBurnDamagePerTick = 0;
            internal const float BurstBurnTickInterval = 1f;
            internal const float GunMinRange = 8f;
            internal const float GunMaxRange = 18f;
            internal const float GunIntervalSeconds = 1.5f;
            internal const int GunDamage = 1;
            internal const float GunStandoffRange = 12f;
            // #806: the drawn flame's pitch limit; the damage cone keeps the true aim.
            internal const float MaxBurstPresentationPitchDegrees = 45f;
            // #806: an aim whose horizontal part is shorter than this counts as straight up or down.
            internal const float BurstPresentationMinHorizontal = 0.05f;
            // #806 S8 A4: an enemy sees the drone within this range, through EnemyAI.CheckLineOfSightForPosition's
            // view cone and proximity sense; a mark lasts SightThreatSeconds and each enemy is checked once
            // every SightSlots host scans.
            internal const float SightRange = 20f;
            internal const float SightViewWidthDegrees = 60f;
            internal const float SightProximity = 4f;
            internal const float SightThreatSeconds = 6f;
            internal const int SightSlots = 4;
            // #806 S8 A5: the rotor and gun noises the host plays through RoundManager.PlayAudibleNoise. The
            // rotor's same-spot count resets once the drone moved RotorRepeatResetMeters since its last noise.
            internal const float RotorNoiseIntervalSeconds = 1f;
            internal const float RotorNoiseRange = 12f;
            internal const float RotorNoiseLoudness = 0.45f;
            internal const int RotorNoiseId = 8061;
            internal const float RotorRepeatResetMeters = 2f;
            internal const int RotorRepeatCap = 30;
            internal const float GunNoiseMinGapSeconds = 0.5f;
            internal const float GunNoiseRange = 22f;
            internal const float GunNoiseLoudness = 0.75f;
            internal const int GunNoiseId = 8062;
            // #806 S8 A4: the blind eyeless dog notices the drone by its rotor instead of by sight, by vanilla
            // MouthDogAI.DetectNoise's rules for that noise (MouthDogAI.cs:428-470): a noise played more than
            // DogIgnoresRepeatsOver times in one spot is ignored (431); a Room-layer wall between dog and noise
            // halves the loudness (439-443), and the rotor's 0.45 halved is 0.225, under the 0.25 the dog
            // ignores (444-447), so the rotor is never heard through a wall; a calm dog fully enrages at a
            // noise closer than 18 m * loudness (448-451), DogHearRange. Farther, inside the noise's 12 m,
            // vanilla only raises its suspicion; the mark is not set there. Inside the closed ship
            // RoundManager.PlayAudibleNoise sends the noise only half as far (RoundManager.cs:3943-3946),
            // RotorClosedShipNoiseRange, so a dog beyond that never hears it.
            internal const float DogHearRange = 18f * RotorNoiseLoudness;
            internal const int DogIgnoresRepeatsOver = 15;
            internal const float RotorClosedShipNoiseRange = RotorNoiseRange * 0.5f;
            // #806 S8 A7: the drone keeps facing its last shot or burst this long; longer than GunIntervalSeconds.
            internal const float CombatFaceHoldSeconds = 2f;
            // #806 S8 F4: a pulled enemy's path to the drone's ground point is tested when the pull starts and
            // then every PullPathRecheckSeconds, from its AI interval, so never more than once per interval. An
            // enemy with no complete path is released, and for PullUnreachableCooldownSeconds nothing pulls
            // it and sight or hearing does not mark it again.
            internal const float PullPathRecheckSeconds = 2f;
            internal const float PullUnreachableCooldownSeconds = 10f;

            /// <summary>The first call passes; the next passes once <c>now &gt;= last + interval</c>.</summary>
            internal sealed class CooldownGate
            {
                private bool _consumed;
                private float _lastAt;

                internal bool TryConsume(float now, float interval)
                {
                    if (_consumed && now < _lastAt + interval)
                        return false;

                    _consumed = true;
                    _lastAt = now;
                    return true;
                }

                internal void Reset()
                {
                    _consumed = false;
                    _lastAt = 0f;
                }
            }

            internal static bool IsInGunRange(float distance)
            {
                return distance >= GunMinRange && distance <= GunMaxRange;
            }

            /// <summary>
            /// #806 S8 A4: an enemy's sight of the drone. Clear when the enemy cannot target the drone by
            /// sight (unsupported or blind), the drone is not targetable, (F3) is parked at the ship or is on
            /// the other side, or a player on the enemy's side is at most as far as the drone
            /// (<paramref name="closestPlayerDistance"/> is PositiveInfinity with none). Keep when the drone is
            /// beyond SightRange or the line is blocked; else Mark. <paramref name="lineClear"/> is read last,
            /// so a caller may pass true to learn whether the line test is needed.
            /// </summary>
            internal static DroneSightDecision EvaluateSight(
                bool sightedSupported, bool droneTargetable, bool droneParked, bool sameSide, float droneDistance, float closestPlayerDistance,
                bool lineClear)
            {
                if (!sightedSupported || !droneTargetable || droneParked || !sameSide)
                    return DroneSightDecision.Clear;
                if (closestPlayerDistance <= droneDistance)
                    return DroneSightDecision.Clear;
                if (!(droneDistance <= SightRange))
                    return DroneSightDecision.Keep;
                if (!lineClear)
                    return DroneSightDecision.Keep;
                return DroneSightDecision.Mark;
            }

            /// <summary>
            /// #806 S8 A4: the eyeless dog's EvaluateSight, by hearing the rotor. Clear when the drone is not
            /// targetable, (F3) is parked at the ship or is on the other side, or a player on the dog's side
            /// is at most as far as the drone (PositiveInfinity with none). Keep when (F6) the rotor is silent
            /// (RotorAudible), so only a rotor the noise system plays can mark a dog and an older mark lapses
            /// on its own; when the drone is not closer than DogHearRange (vanilla's strict compare), farther
            /// than RotorClosedShipNoiseRange with <paramref name="noiseInClosedShip"/>, the rotor's
            /// <paramref name="rotorRepeatCount"/> is past DogIgnoresRepeatsOver, or
            /// <paramref name="wallBetween"/>; else Mark. <paramref name="wallBetween"/> is read last, so a
            /// caller may pass false to learn whether the wall test is needed.
            /// </summary>
            internal static DroneSightDecision EvaluateDogHearing(
                bool droneTargetable, bool droneParked, bool rotorAudible, bool sameSide, float droneDistance, float closestPlayerDistance,
                int rotorRepeatCount, bool noiseInClosedShip, bool wallBetween)
            {
                if (!droneTargetable || droneParked || !sameSide)
                    return DroneSightDecision.Clear;
                if (closestPlayerDistance <= droneDistance)
                    return DroneSightDecision.Clear;
                if (!rotorAudible)
                    return DroneSightDecision.Keep;
                if (!(droneDistance < DogHearRange))
                    return DroneSightDecision.Keep;
                if (noiseInClosedShip && !(droneDistance <= RotorClosedShipNoiseRange))
                    return DroneSightDecision.Keep;
                if (rotorRepeatCount > DogIgnoresRepeatsOver)
                    return DroneSightDecision.Keep;
                if (wallBetween)
                    return DroneSightDecision.Keep;
                return DroneSightDecision.Mark;
            }

            /// <summary>
            /// #806 S8 F6 (Lawson's option B): whether the game's noise system hears the rotor now. Only
            /// while the drone flies an order: SEND HOME (ReturningToShip), a pointer attack or fetch, a
            /// piloted drone (the pilot gives it orders), the SUMMON flight back to its owner
            /// (<paramref name="summonFlight"/>: after a Spawn or Recall, until it first settles by the
            /// owner). Silent: following its owner, guarding a teammate, (F3) parked at the ship, not spawned.
            /// The low-health retreat does not move the drone, so a following drone stays silent during it.
            /// Gunshots are separate noises.
            /// </summary>
            internal static bool RotorAudible(DroneMode mode, bool summonFlight)
            {
                switch (mode)
                {
                    case DroneMode.ReturningToShip:
                    case DroneMode.PointerAttack:
                    case DroneMode.PointerFetch:
                    case DroneMode.ManualControl:
                        return true;
                    case DroneMode.IdleAtPlayer:
                        return summonFlight;
                    default:
                        return false;
                }
            }

            /// <summary>
            /// #806 S8: whether an enemy's AI interval pulls it toward the drone. Never without a mark
            /// (<paramref name="source"/> None) or a supported attacker, (F3) never toward a parked drone,
            /// and (F4) never during <paramref name="unreachableCooldown"/>. An Attack mark (the drone's own
            /// attack or a pointer order) pulls whatever the enemy's state; (F2) a Sight mark (sight or the
            /// dog's hearing) never overrides a retreat or hold vanilla imposes (IsVanillaRetreatOrHold).
            /// </summary>
            internal static bool AllowsPull(
                DronePullSource source, bool droneParked, bool unreachableCooldown, DroneAttacker attacker, int stateIndex, DroneEnemyFlags flags)
            {
                if (source == DronePullSource.None || attacker == DroneAttacker.None)
                    return false;
                if (droneParked || unreachableCooldown)
                    return false;
                if (source == DronePullSource.Attack)
                    return true;
                return !IsVanillaRetreatOrHold(attacker, stateIndex, flags);
            }

            /// <summary>
            /// #806 S8 F2: <paramref name="attacker"/> in vanilla state <paramref name="stateIndex"/> with
            /// <paramref name="flags"/> is retreating or holding still on its own AI's terms:
            /// SandSpider state 1, back to its home node and waiting on its wall (SandSpiderAI.cs:194-267,
            /// 646-665), or state 2 watching from a distance at speed 0 (687-713); HoarderBug state 1,
            /// back to and guarding its nest (HoarderBugAI.cs:283-322); Baboon state 1, back to and resting at
            /// camp (BaboonBirdAI.cs:998-1058), or state 2 not charging, keeping its distance from the threat
            /// (1149-1239; charging is aggressiveMode 2, 1118-1148); Nutcracker state 1, the inspection at
            /// speed 0 (NutcrackerEnemyAI.cs:297-306, 683-690); Flowerman state 1, evading (FlowermanAI.cs:
            /// 118-140, 165-192, 373-447); MouthDog cowering at speed 0 (MouthDogAI.cs:244-247, 273-276,
            /// 319-322); Jester state 1, cranking at speed 0 (JesterAI.cs:100-102); ForestGiant state 2,
            /// burning and running to its farthest node (ForestGiantAI.cs:195-205, 284-294); SpringMan frozen
            /// while seen (SpringManAI.cs:409-439) or on its cooldown (139-145); Butler state 0 leaving the
            /// crime scene (ButlerEnemyAI.cs:275-291, 404-416); Masked state 2, hiding in the ship
            /// (MaskedPlayerEnemy.cs:691-750). The Crawler never retreats or holds (CrawlerAI.cs:87-124).
            /// </summary>
            internal static bool IsVanillaRetreatOrHold(DroneAttacker attacker, int stateIndex, DroneEnemyFlags flags)
            {
                switch (attacker)
                {
                    case DroneAttacker.SandSpider:
                        return stateIndex == 1 || (stateIndex == 2 && (flags & DroneEnemyFlags.WatchingFromDistance) != 0);
                    case DroneAttacker.HoarderBug:
                        return stateIndex == 1;
                    case DroneAttacker.Baboon:
                        return stateIndex == 1 || (stateIndex == 2 && (flags & DroneEnemyFlags.Charging) == 0);
                    case DroneAttacker.Nutcracker:
                        return stateIndex == 1;
                    case DroneAttacker.Flowerman:
                        return stateIndex == 1;
                    case DroneAttacker.MouthDog:
                        return (flags & DroneEnemyFlags.Cowering) != 0;
                    case DroneAttacker.Jester:
                        return stateIndex == 1;
                    case DroneAttacker.ForestGiant:
                        return stateIndex == 2;
                    case DroneAttacker.SpringMan:
                        return (flags & (DroneEnemyFlags.FrozenBySight | DroneEnemyFlags.OnCooldown)) != 0;
                    case DroneAttacker.Butler:
                        return stateIndex == 0 && (flags & DroneEnemyFlags.LeavingCrimeScene) != 0;
                    case DroneAttacker.Masked:
                        return stateIndex == 2;
                    default:
                        return false;
                }
            }

            /// <summary>
            /// #806 S8 F1: a pulled enemy whose chase target is still a live, controlled player goes back to
            /// moving toward it (EnemyAI.SetMovingTowardsTargetPlayer, EnemyAI.cs:505-513) when vanilla keeps
            /// movingTowardsTargetPlayer set in this state, because the pull's SetDestinationToPosition
            /// cleared it (EnemyAI.cs:535): SandSpider state 2 unless watching (SandSpiderAI.cs:729);
            /// Crawler state 1 unless lost (CrawlerAI.cs:101-122, 471; it sets it again only on a re-find,
            /// so it would stand); HoarderBug state 2 unless lost (HoarderBugAI.cs:329-352); Flowerman state 2
            /// (FlowermanAI.cs:108-116); Jester states 0 and 2 (JesterAI.cs:82-93, 121-132); ForestGiant
            /// state 1 unless lost, toward chasingPlayer (ForestGiantAI.cs:264-282); SpringMan state 1 unless
            /// frozen (SpringManAI.cs:433-437, 471-475); Butler state 2 unless lost (ButlerEnemyAI.cs:329-386);
            /// Masked state 1 unless lost (MaskedPlayerEnemy.cs:753-772). Baboon, Nutcracker and MouthDog
            /// never chase through it.
            /// </summary>
            internal static bool ResumesChaseOnHandBack(DroneAttacker attacker, int stateIndex, DroneEnemyFlags flags)
            {
                bool lost = (flags & DroneEnemyFlags.LostChaseTarget) != 0;
                switch (attacker)
                {
                    case DroneAttacker.SandSpider:
                        return stateIndex == 2 && (flags & DroneEnemyFlags.WatchingFromDistance) == 0;
                    case DroneAttacker.Crawler:
                        return stateIndex == 1 && !lost;
                    case DroneAttacker.HoarderBug:
                        return stateIndex == 2 && !lost;
                    case DroneAttacker.Flowerman:
                        return stateIndex == 2;
                    case DroneAttacker.Jester:
                        return stateIndex == 0 || stateIndex == 2;
                    case DroneAttacker.ForestGiant:
                        return stateIndex == 1 && !lost;
                    case DroneAttacker.SpringMan:
                        return stateIndex == 1 && (flags & DroneEnemyFlags.FrozenBySight) == 0;
                    case DroneAttacker.Butler:
                        return stateIndex == 2 && !lost;
                    case DroneAttacker.Masked:
                        return stateIndex == 1 && !lost;
                    default:
                        return false;
                }
            }

            /// <summary>
            /// #806 S8 F4: the pull tests the enemy's path to the drone when it starts
            /// (<paramref name="pullStarting"/>) and again once PullPathRecheckSeconds passed since
            /// <paramref name="lastCheckAt"/>; a NaN time is due.
            /// </summary>
            internal static bool IsPullPathCheckDue(bool pullStarting, float lastCheckAt, float now)
            {
                return pullStarting || !(now - lastCheckAt < PullPathRecheckSeconds);
            }

            /// <summary>
            /// #806 S8 F4: an enemy found with no complete path to the drone at <paramref name="foundAt"/> is
            /// neither pulled nor marked by sight or hearing for PullUnreachableCooldownSeconds after it.
            /// NegativeInfinity (never found) and NaN are not cooling down.
            /// </summary>
            internal static bool IsPullUnreachableCooldownActive(float foundAt, float now)
            {
                float elapsed = now - foundAt;
                return elapsed >= 0f && elapsed < PullUnreachableCooldownSeconds;
            }

            /// <summary>
            /// #806 S8 A5: the rotor noise's timesPlayedInSameSpot. Under RotorRepeatResetMeters of movement
            /// since the last rotor noise it counts up to RotorRepeatCap (vanilla hoarders ignore a noise
            /// past 10, dogs past 15); otherwise, NaN included, it starts again at 0.
            /// </summary>
            internal static int NextRotorRepeatCount(int previous, float movedSinceLast)
            {
                if (!(movedSinceLast < RotorRepeatResetMeters))
                    return 0;

                return Math.Min(RotorRepeatCap, Math.Max(0, previous) + 1);
            }

            /// <summary>
            /// <paramref name="toX"/>.. is the vector from the burst origin to the target. A zero-length
            /// vector counts as inside; a zero-length aim covers the whole reach sphere.
            /// </summary>
            internal static bool IsInBurstCone(
                float toX, float toY, float toZ, float aimX, float aimY, float aimZ, float reach, float halfAngleDegrees)
            {
                double toSqr = (double)toX * toX + (double)toY * toY + (double)toZ * toZ;
                if (toSqr > (double)reach * reach)
                    return false;
                if (toSqr <= 1e-12)
                    return true;

                double aimSqr = (double)aimX * aimX + (double)aimY * aimY + (double)aimZ * aimZ;
                if (aimSqr <= 1e-12)
                    return true;

                double dot = (double)toX * aimX + (double)toY * aimY + (double)toZ * aimZ;
                double cos = Math.Max(-1.0, Math.Min(1.0, dot / Math.Sqrt(toSqr * aimSqr)));
                double angleDegrees = Math.Acos(cos) * (180.0 / Math.PI);
                return angleDegrees <= halfAngleDegrees + 1e-4;
            }

            /// <summary>
            /// #806: the direction a flame burst is drawn along. <paramref name="aimX"/>.. is the aim (any
            /// length), <paramref name="fallbackForwardX"/>/<paramref name="fallbackForwardZ"/> the drone's
            /// forward. Heading: the aim's (x, z) when longer than BurstPresentationMinHorizontal, else the
            /// fallback flattened, else +Z. Pitch: atan2(y, horizontal length) clamped to
            /// +-MaxBurstPresentationPitchDegrees. The output is a unit vector; a zero aim gives the flat heading.
            /// </summary>
            internal static void ClampBurstPresentationAim(
                float aimX, float aimY, float aimZ, float fallbackForwardX, float fallbackForwardZ,
                out float drawnX, out float drawnY, out float drawnZ)
            {
                double aimHorizontal = Math.Sqrt((double)aimX * aimX + (double)aimZ * aimZ);
                double headingX = aimX;
                double headingZ = aimZ;
                double headingLength = aimHorizontal;
                if (!(headingLength > BurstPresentationMinHorizontal) || double.IsInfinity(headingLength))
                {
                    headingX = fallbackForwardX;
                    headingZ = fallbackForwardZ;
                    headingLength = Math.Sqrt(headingX * headingX + headingZ * headingZ);
                    if (!(headingLength > 1e-6) || double.IsInfinity(headingLength))
                    {
                        headingX = 0.0;
                        headingZ = 1.0;
                        headingLength = 1.0;
                    }
                }

                double maxPitch = MaxBurstPresentationPitchDegrees * (Math.PI / 180.0);
                double pitch = Math.Atan2(aimY, aimHorizontal);
                if (double.IsNaN(pitch))
                    pitch = 0.0;
                pitch = Math.Max(-maxPitch, Math.Min(maxPitch, pitch));

                double cos = Math.Cos(pitch);
                drawnX = (float)(headingX / headingLength * cos);
                drawnY = (float)Math.Sin(pitch);
                drawnZ = (float)(headingZ / headingLength * cos);
            }

            internal static bool IsSwingHitDue(float swingStart, float hitDelay, float hitWindow, float now)
            {
                float opensAt = swingStart + hitDelay;
                return now >= opensAt && now <= opensAt + hitWindow;
            }

            internal static bool IsSwingExpired(float swingStart, float hitDelay, float hitWindow, float now)
            {
                return now > swingStart + hitDelay + hitWindow;
            }

            /// <summary>
            /// Reach (m, enemy feet to the drone's ground point), cooldown (s, consumed when the swing
            /// starts), drone damage (of 30 health), hit delay and hit window (s after the swing starts).
            /// Every cooldown is longer than delay + window, so an enemy has at most one swing pending.
            /// </summary>
            internal static DroneAttackProfile GetProfile(DroneAttacker attacker)
            {
                switch (attacker)
                {
                    // Bite at the end of the 'attack' strike (SandSpiderAI.cs:1405-1408).
                    case DroneAttacker.SandSpider: return new DroneAttackProfile(2.4f, 1.2f, 6, 0.25f, 0.35f);
                    // 'HitPlayer' lunge-bite (CrawlerAI.cs:583-587).
                    case DroneAttacker.Crawler: return new DroneAttackProfile(2.6f, 1.0f, 5, 0.2f, 0.3f);
                    // Quick 'HitPlayer' nip (HoarderBugAI.cs:999-1004).
                    case DroneAttacker.HoarderBug: return new DroneAttackProfile(1.8f, 0.8f, 3, 0.15f, 0.3f);
                    // 'Hit' peck (BaboonBirdAI.cs:375-379).
                    case DroneAttacker.Baboon: return new DroneAttackProfile(2.0f, 0.9f, 3, 0.2f, 0.3f);
                    // 'Kick' wind-up, then the boot (NutcrackerEnemyAI.cs:1207-1210).
                    case DroneAttacker.Nutcracker: return new DroneAttackProfile(2.0f, 1.5f, 8, 0.3f, 0.3f);
                    // Neck snap inside the 0.65 s 'killing' hold (FlowermanAI.cs:738-761).
                    case DroneAttacker.Flowerman: return new DroneAttackProfile(2.0f, 3.0f, 10, 0.3f, 0.3f);
                    // Real lunge at 13 m/s from up to 4 m (MouthDogAI.cs:508-521); lands as it closes.
                    case DroneAttacker.MouthDog: return new DroneAttackProfile(4.5f, 2.0f, 10, 0.15f, 0.6f);
                    // Popped jester's 'KillPlayer' chomp, ~2.2 s long (JesterAI.cs:404-429).
                    case DroneAttacker.Jester: return new DroneAttackProfile(2.5f, 2.5f, 15, 0.3f, 0.4f);
                    // Giant's 'EatPlayer' grab after its 0.1 s turn-in (ForestGiantAI.cs:883-903); long cooldown for the 4.6 s eat.
                    case DroneAttacker.ForestGiant: return new DroneAttackProfile(3.5f, 5.0f, 15, 0.5f, 0.5f);
                    // Contact hit while moving, no swing animation (SpringManAI.cs:595-606).
                    case DroneAttacker.SpringMan: return new DroneAttackProfile(1.8f, 1.0f, 8, 0.05f, 0.25f);
                    // Murder-state 'Stab', vanilla re-stabs every 0.25 s (ButlerEnemyAI.cs:1519-1591).
                    case DroneAttacker.Butler: return new DroneAttackProfile(2.0f, 0.75f, 4, 0.2f, 0.3f);
                    // Masked grab: 'killing' with the grab sound (MaskedPlayerEnemy.cs:1651-1669).
                    case DroneAttacker.Masked: return new DroneAttackProfile(2.0f, 3.0f, 10, 0.4f, 0.4f);
                    default: return default;
                }
            }
        }
    }
}
