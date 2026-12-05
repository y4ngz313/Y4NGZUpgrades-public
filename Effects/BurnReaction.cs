using System;
using System.Collections;
using System.Collections.Generic;
using GameNetcodeStuff;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;
using Y4NGZUpgrades.Patches;

namespace Y4NGZUpgrades.Effects
{
    /// <summary>
    /// Burn panic runtime (#608). The host decides whether a burning enemy panics and for how long
    /// (<see cref="HostOnBurn"/>); every peer plays the cue the BurnStart extension describes
    /// (<see cref="ApplyLocal"/>); the peer that owns the enemy's AI steers it away from the fire in
    /// place of its species interval (<see cref="TryDriveInterval"/>). Nothing here names a species:
    /// eligibility comes from capabilities only, so modded enemies behave like vanilla ones. Every
    /// entry point catches its own failures, warns once per cause and enemy type, and restores the
    /// enemy; nothing escapes into vanilla Update, DoAIInterval or the named-message handler.
    /// </summary>
    internal static class BurnReaction
    {
        /// <summary>
        /// The scream a panicking enemy plays, or null for none. S8 fills it; no vanilla enemy
        /// exposes a burning scream (the Forest Giant only has its burning loop and its death cry).
        /// </summary>
        public static AudioClip PanicScream { get; set; }

        // Config ranges, shared with the bindings in Plugin.
        internal const float MinMaxPanicSeconds = 1f, MaxMaxPanicSeconds = 30f;
        internal const float MinCooldownSeconds = 0f, MaxCooldownSeconds = 60f;

        // An enemy in a special animation gets no interval; it keeps its own speed until the
        // interval resumes instead of being pushed by a driver that is not steering it.
        private const float SpeedEnforceWindowSeconds = 1f;
        private const float FleeSampleRadius = 3f;
        private const int FleeSampleAttempts = 3;

        /// <summary>Host-only: the authoritative timeline and what the last start decided.</summary>
        private sealed class HostRecord
        {
            internal BurnPanicTimeline Timeline;
            internal ulong DriverClientId;
            internal bool Drive;
            internal bool HasSource;
            internal Vector3 Source;
            internal BurnPanicEligibility LastEligibility;
        }

        /// <summary>
        /// One peer's view of an enemy's panic. A stopped record stays until the enemy is gone so
        /// a later refresh of the same panic id never restarts it.
        /// </summary>
        private sealed class LocalPanic
        {
            internal bool Active;
            internal uint PanicId;
            internal float EndTime;
            internal bool HasSource;
            internal Vector3 Source;
            internal float SpeedMultiplier;
            internal bool Drive;
            internal bool Driving;
            internal ulong DriverClientId;

            internal bool Captured;
            internal BurnPanicSpeedState Speed;
            internal bool CapturedMoveTowardsDestination;
            internal Vector3 CapturedDestination;
            internal bool CapturedMovingTowardsTargetPlayer;
            internal float LastDriveTime;
            internal bool HasFleePoint;
            internal Vector3 FleePoint;
            internal float LastPickTime;

            internal Animator Animator;
            internal float CapturedAnimatorSpeed, AppliedAnimatorSpeed;
            internal AudioSource PitchSource;
            internal float CapturedPitch, AppliedPitch;
            internal float NextScreamTime;

            internal void Begin(in BurnPanicExtension ext, float now)
            {
                Active = true;
                PanicId = ext.PanicId;
                EndTime = now + SafeRemaining(ext.RemainingSeconds);
                HasSource = false;
                Source = default;
                SpeedMultiplier = BurnReactionRules.ClampSpeedMultiplier(ext.SpeedMultiplier);
                Drive = ext.Drive;
                Driving = false;
                DriverClientId = ext.DriverClientId;
                Captured = false;
                Speed = default;
                CapturedMoveTowardsDestination = false;
                CapturedDestination = default;
                CapturedMovingTowardsTargetPlayer = false;
                LastDriveTime = float.NegativeInfinity;
                HasFleePoint = false;
                FleePoint = default;
                LastPickTime = float.NegativeInfinity;
                Animator = null;
                CapturedAnimatorSpeed = AppliedAnimatorSpeed = 0f;
                PitchSource = null;
                CapturedPitch = AppliedPitch = 0f;
                NextScreamTime = float.PositiveInfinity;
            }
        }

        private static readonly Dictionary<EnemyAI, HostRecord> HostRecords = new Dictionary<EnemyAI, HostRecord>();
        private static readonly Dictionary<EnemyAI, LocalPanic> LocalPanics = new Dictionary<EnemyAI, LocalPanic>();
        // Reused every tick: a Dictionary cannot be edited while enumerated.
        private static readonly List<EnemyAI> KeyScratch = new List<EnemyAI>(16);

        private static uint _panicCounter;
        private static int _drivingCount;
        private static MonoBehaviour _tickHost;
        private static Coroutine _tickRoutine;
        private static int _tickGeneration;
        private static int _lastTickFrame = -1;
        // Vanilla DoAIInterval resubmits its destination only when it differs from this private cache.
        // Bind only when restoring motion, never during type initialization or diagnostic patching.
        // Restoration runs on Unity's main thread; cache failure too, across session resets.
        private static HarmonyLib.AccessTools.FieldRef<EnemyAI, Vector3> _prevDestination;
        private static bool _prevDestinationBound;

        private static bool PanicEnabled => Plugin.BurnPanicEnabled == null || Plugin.BurnPanicEnabled.Value;

        private static float SpeedMultiplier => Plugin.BurnPanicSpeedMultiplier != null
            ? BurnReactionRules.ClampSpeedMultiplier(Plugin.BurnPanicSpeedMultiplier.Value)
            : BurnReactionRules.DefaultSpeedMultiplier;

        private static float MaxPanicSeconds => Plugin.BurnPanicMaxSeconds != null
            ? Mathf.Clamp(Plugin.BurnPanicMaxSeconds.Value, MinMaxPanicSeconds, MaxMaxPanicSeconds)
            : BurnReactionRules.DefaultMaxPanicSeconds;

        private static float CooldownSeconds => Plugin.BurnPanicCooldownSeconds != null
            ? Mathf.Clamp(Plugin.BurnPanicCooldownSeconds.Value, MinCooldownSeconds, MaxCooldownSeconds)
            : BurnReactionRules.DefaultCooldownSeconds;

        private static bool DiagnosticsOn => Plugin.BurningDebugLogging != null && Plugin.BurningDebugLogging.Value;

        /// <summary>True while this peer shows a moving panic (the Drive flag) on the enemy; for S6 visuals.</summary>
        public static bool IsPanicking(EnemyAI enemy)
        {
            if (LocalPanics.Count == 0 || ReferenceEquals(enemy, null))
                return false;
            return LocalPanics.TryGetValue(enemy, out LocalPanic panic) && panic.Active && panic.Drive;
        }

        /// <summary>
        /// Host only: start, extend, cap or refuse a panic for one burn and describe the result
        /// for the BurnStart extension. The caller applies the same extension locally.
        /// </summary>
        internal static BurnPanicExtension HostOnBurn(EnemyAI enemy, PlayerControllerB sourcePlayer, float burnSeconds)
        {
            if (enemy == null)
                return default;

            HostRecord record = null;
            float now = Time.time;
            try
            {
                EnsureTicking();
                if (!HostRecords.TryGetValue(enemy, out record))
                {
                    record = new HostRecord();
                    HostRecords.Add(enemy, record);
                }

                if (sourcePlayer != null)
                {
                    record.Source = sourcePlayer.transform.position;
                    record.HasSource = true;
                }

                bool enabled = PanicEnabled;
                if (!enabled || enemy.isEnemyDead)
                {
                    // No new panic; one still running ends now and the extension tells peers so.
                    if (record.Timeline.Active)
                        HostStop(enemy, record, now, enabled ? "dead" : "disabled");
                    return BuildExtension(record, now);
                }

                uint nextPanicId = _panicCounter + 1u;
                if (nextPanicId == 0u)
                    nextPanicId = 1u;
                BurnPanicDecision decision = record.Timeline.OnBurn(now, burnSeconds, MaxPanicSeconds, nextPanicId);
                if (decision == BurnPanicDecision.Started)
                {
                    _panicCounter = nextPanicId;
                    // A client-owned enemy's agent is judged by its owner when the panic arrives.
                    BurnPanicCapabilities capabilities = Capabilities(enemy, enemy.IsOwner, enabled);
                    BurnPanicEligibility eligibility = BurnReactionRules.Evaluate(in capabilities);
                    record.DriverClientId = enemy.OwnerClientId;
                    record.Drive = eligibility == BurnPanicEligibility.Eligible;
                    if (DiagnosticsOn)
                    {
                        Plugin.Log?.LogInfo(
                            $"[BurnPanic] host start {enemy.GetType().Name} panic={record.Timeline.PanicId} "
                            + $"seconds={record.Timeline.Remaining(now):0.00} driver={record.DriverClientId} "
                            + $"drive={(record.Drive ? "yes" : "no")} ({BurnReactionRules.Describe(eligibility)}).");
                        if (!record.Drive && eligibility != record.LastEligibility)
                        {
                            Plugin.Log?.LogInfo(
                                $"[BurnPanic] host refusal {enemy.GetType().Name}: {BurnReactionRules.Describe(eligibility)}; "
                                + "cue only, no flight.");
                        }
                    }

                    record.LastEligibility = eligibility;
                }

                return BuildExtension(record, now);
            }
            catch (Exception exception)
            {
                WarnOnce("host decision", enemy, exception);
                if (record == null)
                    return default;
                // End a panic the failure may have half-started; peers that saw it stop with it.
                if (record.Timeline.Active)
                    record.Timeline.Stop(now, CooldownSeconds);
                return BuildExtension(record, now);
            }
        }

        /// <summary>
        /// Every peer, including the host for its own decision: start, refresh or stop this peer's
        /// cue, and start driving when this peer owns the enemy the host chose as driver.
        /// </summary>
        internal static void ApplyLocal(EnemyAI enemy, in BurnPanicExtension ext)
        {
            if (enemy == null)
                return;

            LocalPanic panic = null;
            try
            {
                LocalPanics.TryGetValue(enemy, out panic);
                float now = Time.time;
                if (!ext.IsActive)
                {
                    if (panic != null && panic.Active && ext.PanicId != 0u && panic.PanicId == ext.PanicId)
                        StopLocal(enemy, panic, "host stopped");
                    return;
                }

                if (ext.PanicId == 0u)
                    return;

                if (panic != null && panic.PanicId == ext.PanicId)
                {
                    // A panic this peer already ended is never restarted, and a peer that was not
                    // driving this panic never starts driving it (ownership may have moved).
                    if (!panic.Active)
                        return;
                    panic.EndTime = now + SafeRemaining(ext.RemainingSeconds);
                    if (ext.HasSource)
                    {
                        panic.Source = new Vector3(ext.SourceX, ext.SourceY, ext.SourceZ);
                        panic.HasSource = true;
                    }

                    panic.SpeedMultiplier = BurnReactionRules.ClampSpeedMultiplier(ext.SpeedMultiplier);
                    if (panic.Speed.Applied)
                        panic.Speed.PanicSpeed = BurnReactionRules.PanicSpeed(panic.Speed.CapturedSpeed, panic.SpeedMultiplier);
                    return;
                }

                if (enemy.isEnemyDead)
                    return;

                if (panic == null)
                {
                    panic = new LocalPanic();
                    LocalPanics.Add(enemy, panic);
                }
                else
                {
                    StopLocal(enemy, panic, "superseded");
                }

                StartLocal(enemy, panic, in ext, now);
                EnsureTicking();
            }
            catch (Exception exception)
            {
                WarnOnce("apply", enemy, exception);
                Abandon(enemy, panic);
            }
        }

        /// <summary>
        /// Called from the DoAIInterval prefix on the AI owner. False (run the species interval)
        /// unless this peer drives a panic on the enemy; then it steers the enemy away from the fire
        /// and returns true so the prefix skips the species interval.
        /// </summary>
        internal static bool TryDriveInterval(EnemyAI enemy)
        {
            if (_drivingCount <= 0 || ReferenceEquals(enemy, null))
                return false;
            if (!LocalPanics.TryGetValue(enemy, out LocalPanic panic) || !panic.Active || !panic.Driving)
                return false;

            try
            {
                float now = Time.time;
                NavMeshAgent agent = enemy.agent;
                BurnPanicStopReason reason = DriverReason(enemy, panic, agent, now);
                if (reason != BurnPanicStopReason.None)
                {
                    StopLocal(enemy, panic, Describe(reason));
                    return false;
                }

                Vector3 position = enemy.transform.position;
                float distance = panic.HasFleePoint ? HorizontalDistance(position, panic.FleePoint) : 0f;
                if (BurnReactionRules.ShouldRepick(now, panic.LastPickTime, panic.HasFleePoint, distance))
                {
                    panic.LastPickTime = now;
                    // A point counts only once the agent accepts it; otherwise the previous path stays.
                    if (TrySampleFleePoint(panic, position, agent.areaMask, out Vector3 point) && agent.SetDestination(point))
                    {
                        panic.FleePoint = point;
                        panic.HasFleePoint = true;
                    }
                }

                if (!panic.Captured)
                {
                    // Fail open: with no flee path submitted yet the species interval runs untouched,
                    // and the next interval tries again until the panic expires.
                    if (!panic.HasFleePoint)
                        return false;

                    panic.Captured = true;
                    panic.CapturedMoveTowardsDestination = enemy.moveTowardsDestination;
                    panic.CapturedDestination = enemy.destination;
                    panic.CapturedMovingTowardsTargetPlayer = enemy.movingTowardsTargetPlayer;
                    panic.Speed.Begin(agent.speed, panic.SpeedMultiplier);
                }

                panic.LastDriveTime = now;
                enemy.movingTowardsTargetPlayer = false;
                enemy.destination = panic.FleePoint;
                enemy.moveTowardsDestination = true;
                agent.speed = panic.Speed.PanicSpeed;
                // The skipped species interval normally ends in base DoAIInterval, which syncs.
                enemy.SyncPositionToClients();
                return true;
            }
            catch (Exception exception)
            {
                WarnOnce("drive", enemy, exception);
                Abandon(enemy, panic);
                return false;
            }
        }

        /// <summary>
        /// Backstop for the DoAIInterval prefix: end this peer's panic on the enemy and restore it.
        /// Never throws.
        /// </summary>
        internal static void Abandon(EnemyAI enemy)
        {
            if (ReferenceEquals(enemy, null))
                return;
            try
            {
                LocalPanics.TryGetValue(enemy, out LocalPanic panic);
                Abandon(enemy, panic);
            }
            catch (Exception)
            {
                // Dictionary lookup on a live key cannot fail; nothing more to restore.
            }
        }

        /// <summary>
        /// Network shutdown or lobby leave: restore every live enemy this peer is panicking, then
        /// forget all host and local state.
        /// </summary>
        internal static void ResetSession()
        {
            try
            {
                CopyKeys(LocalPanics);
                for (int i = 0; i < KeyScratch.Count; i++)
                {
                    EnemyAI enemy = KeyScratch[i];
                    if (enemy == null || !LocalPanics.TryGetValue(enemy, out LocalPanic panic) || !panic.Active)
                        continue;
                    Abandon(enemy, panic, "session reset");
                }
            }
            catch (Exception exception)
            {
                WarnOnce("session reset", null, exception);
            }
            finally
            {
                KeyScratch.Clear();
                LocalPanics.Clear();
                HostRecords.Clear();
                _drivingCount = 0;
            }
        }

        private static void StartLocal(EnemyAI enemy, LocalPanic panic, in BurnPanicExtension ext, float now)
        {
            panic.Begin(in ext, now);
            if (ext.HasSource)
            {
                panic.Source = new Vector3(ext.SourceX, ext.SourceY, ext.SourceZ);
                panic.HasSource = true;
            }

            Scream(enemy, panic);
            if (!panic.Drive)
                return;

            panic.NextScreamTime = now + BurnReactionRules.ScreamInterval(UnityEngine.Random.value);
            Animator animator = enemy.creatureAnimator;
            if (animator != null)
            {
                panic.Animator = animator;
                panic.CapturedAnimatorSpeed = animator.speed;
                panic.AppliedAnimatorSpeed = animator.speed * BurnReactionRules.AnimatorSpeedMultiplier;
                animator.speed = panic.AppliedAnimatorSpeed;
            }

            NetworkManager network = NetworkManager.Singleton;
            if (network == null || ext.DriverClientId != network.LocalClientId || !enemy.IsOwner)
                return;

            // The host already decided this panic; only this peer's own view of the enemy can refuse it.
            BurnPanicCapabilities capabilities = Capabilities(enemy, checkAgent: true, panicEnabled: true);
            BurnPanicEligibility eligibility = BurnReactionRules.Evaluate(in capabilities);
            if (eligibility == BurnPanicEligibility.Eligible)
            {
                panic.Driving = true;
                _drivingCount++;
                return;
            }

            if (DiagnosticsOn)
            {
                Plugin.Log?.LogInfo(
                    $"[BurnPanic] owner refusal {enemy.GetType().Name} panic={panic.PanicId}: "
                    + $"{BurnReactionRules.Describe(eligibility)}; not driving.");
            }
        }

        /// <summary>Bookkeeping first, so a failed restore can never leave a panic counted as driving.</summary>
        private static void StopLocal(EnemyAI enemy, LocalPanic panic, string reason)
        {
            if (panic == null || !panic.Active)
                return;

            panic.Active = false;
            bool wasDriving = panic.Driving;
            if (wasDriving)
            {
                panic.Driving = false;
                _drivingCount = Math.Max(0, _drivingCount - 1);
                if (DiagnosticsOn && enemy != null)
                    Plugin.Log?.LogInfo($"[BurnPanic] driver stop {enemy.GetType().Name} panic={panic.PanicId}: {reason}.");
            }

            try
            {
                if (wasDriving && panic.Captured && enemy != null)
                    RestoreDriving(enemy, panic);
            }
            catch (Exception exception)
            {
                WarnOnce("restore motion", enemy, exception);
            }

            try
            {
                RestoreCues(panic);
            }
            catch (Exception exception)
            {
                WarnOnce("restore cues", enemy, exception);
            }
        }

        private static void RestoreDriving(EnemyAI enemy, LocalPanic panic)
        {
            float capturedSpeed = panic.Speed.End();
            enemy.moveTowardsDestination = panic.CapturedMoveTowardsDestination;
            enemy.destination = panic.CapturedDestination;
            enemy.movingTowardsTargetPlayer = panic.CapturedMovingTowardsTargetPlayer;
            // The cache still holds the destination captured at the start, so without this the next
            // species interval would not resubmit it; vanilla Update clears it the same way.
            if (!_prevDestinationBound)
            {
                _prevDestinationBound = true;
                _prevDestination = BindPrevDestination();
            }
            if (_prevDestination != null)
                _prevDestination(enemy) = Vector3.zero;

            NavMeshAgent agent = enemy.agent;
            if (agent == null)
                return;
            agent.speed = capturedSpeed;
            // Always drop the flee path: an enemy in a special animation runs no interval, and would
            // otherwise keep walking to the panic destination after the panic ended. A former owner's
            // agent is disabled and the new owner steers, so only this peer's own path is ever cleared.
            if (enemy.IsOwner && agent.enabled && agent.isOnNavMesh)
                agent.ResetPath();
        }

        private static HarmonyLib.AccessTools.FieldRef<EnemyAI, Vector3> BindPrevDestination()
        {
            try
            {
                if (HarmonyLib.AccessTools.Field(typeof(EnemyAI), "prevDestination")?.FieldType == typeof(Vector3))
                    return HarmonyLib.AccessTools.FieldRefAccess<EnemyAI, Vector3>("prevDestination");
                Plugin.Log?.LogWarning(
                    "[BurnPanic] EnemyAI.prevDestination was not found; an enemy leaving a panic may wait up to 15 s before resuming its path.");
            }
            catch (Exception exception)
            {
                Plugin.Log?.LogWarning(
                    $"[BurnPanic] EnemyAI.prevDestination is unavailable ({exception.Message}); an enemy leaving a panic may wait up to 15 s before resuming its path.");
            }

            return null;
        }

        private static bool TrySampleFleePoint(LocalPanic panic, Vector3 position, int areaMask, out Vector3 point)
        {
            for (int attempt = 0; attempt < FleeSampleAttempts; attempt++)
            {
                BurnReactionRules.PickFleePoint(
                    position.x, position.z, panic.HasSource, panic.Source.x, panic.Source.z,
                    UnityEngine.Random.value, UnityEngine.Random.value, out float pointX, out float pointZ);
                if (NavMesh.SamplePosition(new Vector3(pointX, position.y, pointZ), out NavMeshHit hit, FleeSampleRadius, areaMask))
                {
                    point = hit.position;
                    return true;
                }
            }

            point = default;
            return false;
        }

        private static void RestoreCues(LocalPanic panic)
        {
            Animator animator = panic.Animator;
            panic.Animator = null;
            if (animator != null)
            {
                animator.speed = BurnReactionRules.RestoreIfUnchanged(
                    animator.speed, panic.AppliedAnimatorSpeed, panic.CapturedAnimatorSpeed);
            }

            AudioSource source = panic.PitchSource;
            panic.PitchSource = null;
            if (source != null)
                source.pitch = BurnReactionRules.RestoreIfUnchanged(source.pitch, panic.AppliedPitch, panic.CapturedPitch);
        }

        /// <summary>Stop and restore without rethrowing; the record stays so the panic id is remembered.</summary>
        private static void Abandon(EnemyAI enemy, LocalPanic panic, string reason = "error")
        {
            if (panic == null)
                return;
            try
            {
                StopLocal(enemy, panic, reason);
            }
            catch (Exception)
            {
                // StopLocal guards each restore step; its bookkeeping ran before anything could throw.
            }
        }

        private static void Scream(EnemyAI enemy, LocalPanic panic)
        {
            AudioClip clip = PanicScream;
            if (clip == null)
                return;
            AudioSource source = enemy.creatureVoice != null ? enemy.creatureVoice : enemy.creatureSFX;
            if (source == null)
                return;

            if (panic.PitchSource != source)
            {
                // First scream on this source (or the old one is gone): keep its own pitch to restore.
                AudioSource previous = panic.PitchSource;
                if (previous != null)
                    previous.pitch = BurnReactionRules.RestoreIfUnchanged(previous.pitch, panic.AppliedPitch, panic.CapturedPitch);
                panic.PitchSource = source;
                panic.CapturedPitch = source.pitch;
            }

            panic.AppliedPitch = BurnReactionRules.ScreamPitch(UnityEngine.Random.value);
            source.pitch = panic.AppliedPitch;
            source.PlayOneShot(clip);
        }

        private static void HostStop(EnemyAI enemy, HostRecord record, float now, string reason)
        {
            uint panicId = record.Timeline.PanicId;
            record.Timeline.Stop(now, CooldownSeconds);
            if (DiagnosticsOn)
                Plugin.Log?.LogInfo($"[BurnPanic] host stop {enemy.GetType().Name} panic={panicId}: {reason}.");

            // The host's own view follows at once; remote peers follow on the next BurnStart.
            if (LocalPanics.TryGetValue(enemy, out LocalPanic panic) && panic.Active && panic.PanicId == panicId)
                StopLocal(enemy, panic, reason);
        }

        private static BurnPanicExtension BuildExtension(HostRecord record, float now)
        {
            var ext = new BurnPanicExtension
            {
                Version = BurnPanicExtension.CurrentVersion,
                PanicId = record.Timeline.PanicId,
                DriverClientId = record.DriverClientId,
                SpeedMultiplier = SpeedMultiplier,
            };
            if (!record.Timeline.Active)
                return ext;

            byte flags = BurnPanicExtension.FlagActive;
            if (record.Drive)
                flags |= BurnPanicExtension.FlagDrive;
            if (record.HasSource)
            {
                flags |= BurnPanicExtension.FlagHasSource;
                ext.SourceX = record.Source.x;
                ext.SourceY = record.Source.y;
                ext.SourceZ = record.Source.z;
            }

            ext.Flags = flags;
            ext.RemainingSeconds = record.Timeline.Remaining(now);
            return ext;
        }

        private static BurnPanicCapabilities Capabilities(EnemyAI enemy, bool checkAgent, bool panicEnabled)
        {
            NavMeshAgent agent = enemy.agent;
            bool hasAgent = agent != null;
            bool agentEnabled = hasAgent && agent.enabled;
            EnemyType enemyType = enemy.enemyType;
            return new BurnPanicCapabilities
            {
                PanicEnabled = panicEnabled,
                IsDead = enemy.isEnemyDead,
                CanBeStunned = enemyType != null && enemyType.canBeStunned,
                IntervalPatched = BurnReactionPatch.IsIntervalPatched(enemy.GetType()),
                StunTimer = enemy.stunNormalizedTimer,
                CheckAgent = checkAgent,
                HasAgent = hasAgent,
                AgentEnabled = agentEnabled,
                AgentOnNavMesh = agentEnabled && agent.isOnNavMesh,
                AgentUpdatesPosition = hasAgent && agent.updatePosition,
            };
        }

        private static BurnPanicStopReason DriverReason(EnemyAI enemy, LocalPanic panic, NavMeshAgent agent, float now)
        {
            NetworkManager network = NetworkManager.Singleton;
            bool hasNetwork = network != null;
            bool agentUsable = agent != null && agent.enabled && agent.isOnNavMesh;
            return BurnReactionRules.DriverStopReason(
                enemy.isEnemyDead,
                hasNetwork && enemy.IsOwner,
                hasNetwork ? network.LocalClientId : ulong.MaxValue,
                panic.DriverClientId,
                enemy.stunNormalizedTimer,
                agentUsable,
                agent != null && agent.updatePosition,
                now,
                panic.EndTime);
        }

        private static void EnsureTicking()
        {
            if (_tickRoutine != null && _tickHost != null && Time.frameCount - _lastTickFrame <= 2)
                return;

            MonoBehaviour host = Y4NGZPersistentRunner.Host;
            if (host == null)
                return;

            // A new generation retires any loop that is somehow still alive, so exactly one ticks.
            int generation = ++_tickGeneration;
            _tickHost = host;
            _lastTickFrame = Time.frameCount;
            _tickRoutine = host.StartCoroutine(TickLoop(generation));
        }

        /// <summary>Resumes after every Update and before the NavMesh agent moves.</summary>
        private static IEnumerator TickLoop(int generation)
        {
            while (true)
            {
                yield return null;
                if (generation != _tickGeneration)
                    yield break;
                _lastTickFrame = Time.frameCount;
                try
                {
                    Tick();
                }
                catch (Exception exception)
                {
                    WarnOnce("tick", null, exception);
                }
            }
        }

        private static void Tick()
        {
            if (HostRecords.Count == 0 && LocalPanics.Count == 0)
                return;

            float now = Time.time;
            if (HostRecords.Count > 0)
                TickHost(now);
            if (LocalPanics.Count > 0)
                TickLocal(now);
        }

        private static void TickHost(float now)
        {
            CopyKeys(HostRecords);
            for (int i = 0; i < KeyScratch.Count; i++)
            {
                EnemyAI enemy = KeyScratch[i];
                if (enemy == null)
                {
                    HostRecords.Remove(enemy);
                    continue;
                }

                if (!HostRecords.TryGetValue(enemy, out HostRecord record) || !record.Timeline.Active)
                    continue;

                try
                {
                    BurnPanicStopReason reason = BurnReactionRules.HostStopReason(
                        enemy.isEnemyDead,
                        enemy.OwnerClientId,
                        record.DriverClientId,
                        enemy.stunNormalizedTimer,
                        now,
                        record.Timeline.EndTime);
                    if (reason != BurnPanicStopReason.None)
                        HostStop(enemy, record, now, Describe(reason));
                }
                catch (Exception exception)
                {
                    WarnOnce("host tick", enemy, exception);
                    record.Timeline.Stop(now, CooldownSeconds);
                    if (LocalPanics.TryGetValue(enemy, out LocalPanic panic))
                        Abandon(enemy, panic);
                }
            }

            KeyScratch.Clear();
        }

        private static void TickLocal(float now)
        {
            CopyKeys(LocalPanics);
            for (int i = 0; i < KeyScratch.Count; i++)
            {
                EnemyAI enemy = KeyScratch[i];
                if (!LocalPanics.TryGetValue(enemy, out LocalPanic panic))
                    continue;

                if (enemy == null)
                {
                    // Destroyed with the round or despawned: nothing left to restore.
                    if (panic.Driving)
                        _drivingCount = Math.Max(0, _drivingCount - 1);
                    LocalPanics.Remove(enemy);
                    continue;
                }

                if (!panic.Active)
                    continue;

                try
                {
                    NavMeshAgent agent = enemy.agent;
                    BurnPanicStopReason reason;
                    if (panic.Driving)
                        reason = DriverReason(enemy, panic, agent, now);
                    else if (enemy.isEnemyDead)
                        reason = BurnPanicStopReason.Dead;
                    else
                        reason = now >= panic.EndTime ? BurnPanicStopReason.Expired : BurnPanicStopReason.None;

                    if (reason != BurnPanicStopReason.None)
                    {
                        StopLocal(enemy, panic, Describe(reason));
                        continue;
                    }

                    // Many species write agent.speed in their own Update; this runs after all of them.
                    if (panic.Driving && panic.Speed.Applied && agent != null
                        && now - panic.LastDriveTime <= SpeedEnforceWindowSeconds)
                    {
                        agent.speed = panic.Speed.Enforce(agent.speed);
                    }

                    if (panic.Drive && now >= panic.NextScreamTime)
                    {
                        panic.NextScreamTime = now + BurnReactionRules.ScreamInterval(UnityEngine.Random.value);
                        Scream(enemy, panic);
                    }
                }
                catch (Exception exception)
                {
                    WarnOnce("local tick", enemy, exception);
                    Abandon(enemy, panic);
                }
            }

            KeyScratch.Clear();
        }

        private static void CopyKeys<TValue>(Dictionary<EnemyAI, TValue> source)
        {
            KeyScratch.Clear();
            foreach (KeyValuePair<EnemyAI, TValue> pair in source)
                KeyScratch.Add(pair.Key);
        }

        private static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            float x = a.x - b.x;
            float z = a.z - b.z;
            return Mathf.Sqrt(x * x + z * z);
        }

        private static float SafeRemaining(float seconds)
        {
            if (!(seconds > 0f))
                return 0f;
            return seconds < MaxMaxPanicSeconds ? seconds : MaxMaxPanicSeconds;
        }

        private static string Describe(BurnPanicStopReason reason)
        {
            switch (reason)
            {
                case BurnPanicStopReason.Expired: return "expired";
                case BurnPanicStopReason.OwnershipLost: return "ownership lost";
                case BurnPanicStopReason.Dead: return "dead";
                case BurnPanicStopReason.Stunned: return "stunned";
                case BurnPanicStopReason.AgentLost: return "agent lost";
                case BurnPanicStopReason.ExternalMotion: return "external motion";
                default: return "none";
            }
        }

        /// <summary>One warning per failing step and enemy type; these paths run every frame or interval.</summary>
        private static void WarnOnce(string cause, EnemyAI enemy, Exception exception)
        {
            string typeName = ReferenceEquals(enemy, null) ? "-" : enemy.GetType().FullName;
            if (!LogGate.Once("Y4NGZUpgrades.BurnPanic." + cause + "|" + typeName, LogScope.Session))
                return;
            Plugin.Log?.LogWarning(
                $"[BurnPanic] {cause} failed for {typeName}; the enemy was restored and left out of the panic: {exception}");
        }
    }
}
