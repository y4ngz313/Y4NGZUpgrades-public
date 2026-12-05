using System;

namespace Y4NGZUpgrades.Effects
{
    /// <summary>The first capability that prevents a burning enemy from fleeing (#608).</summary>
    internal enum BurnPanicEligibility : byte
    {
        Eligible = 0,
        Disabled,
        Dead,
        NotStunnable,
        Stunned,
        IntervalNotPatched,
        NoAgent,
        AgentDisabled,
        OffNavMesh,
        ExternalMotion,
    }

    /// <summary>Host-visible capabilities; only the AI owner can judge its local agent.</summary>
    internal struct BurnPanicCapabilities
    {
        public bool PanicEnabled, IsDead, CanBeStunned, IntervalPatched;
        public float StunTimer;
        public bool CheckAgent;
        public bool HasAgent, AgentEnabled, AgentOnNavMesh, AgentUpdatesPosition;
    }

    /// <summary>The host's response to a new burn or a burn refresh.</summary>
    internal enum BurnPanicDecision : byte
    {
        Started,
        Extended,
        AtCap,
        Cooldown,
    }

    /// <summary>Why a panic stops, without depending on Unity or the network runtime.</summary>
    internal enum BurnPanicStopReason : byte
    {
        None,
        Expired,
        OwnershipLost,
        Dead,
        Stunned,
        AgentLost,
        ExternalMotion,
    }

    /// <summary>Burn panic rules (#608), kept Unity-free so console checks exercise the same decisions.</summary>
    internal static class BurnReactionRules
    {
        public const float DefaultSpeedMultiplier = 1.5f, MinSpeedMultiplier = 1f, MaxSpeedMultiplier = 3f;
        public const float DefaultMaxPanicSeconds = 6f, DefaultCooldownSeconds = 4f;
        public const float MinFleeDistance = 4f, MaxFleeDistance = 8f, MaxFleeYawDegrees = 60f;
        public const float RepickSeconds = 1f, RepickArriveDistance = 1.5f;
        public const float PanicSpeedFloor = 3.5f;
        public const float AnimatorSpeedMultiplier = 1.3f;
        public const float MinScreamInterval = 1.5f, MaxScreamInterval = 2.5f;
        public const float MinScreamPitch = 0.9f, MaxScreamPitch = 1.1f;

        /// <summary>First refusal wins; a host judging a client-owned enemy skips the agent checks.</summary>
        public static BurnPanicEligibility Evaluate(in BurnPanicCapabilities c)
        {
            if (!c.PanicEnabled)
                return BurnPanicEligibility.Disabled;
            if (c.IsDead)
                return BurnPanicEligibility.Dead;
            if (!c.CanBeStunned)
                return BurnPanicEligibility.NotStunnable;
            if (c.StunTimer > 0f)
                return BurnPanicEligibility.Stunned;
            if (!c.IntervalPatched)
                return BurnPanicEligibility.IntervalNotPatched;
            if (c.CheckAgent)
            {
                if (!c.HasAgent)
                    return BurnPanicEligibility.NoAgent;
                if (!c.AgentEnabled)
                    return BurnPanicEligibility.AgentDisabled;
                if (!c.AgentOnNavMesh)
                    return BurnPanicEligibility.OffNavMesh;
                if (!c.AgentUpdatesPosition)
                    return BurnPanicEligibility.ExternalMotion;
            }
            return BurnPanicEligibility.Eligible;
        }

        /// <summary>Short refusal labels for diagnostics, without allocating enum names.</summary>
        public static string Describe(BurnPanicEligibility e)
        {
            switch (e)
            {
                case BurnPanicEligibility.Eligible: return "eligible";
                case BurnPanicEligibility.Disabled: return "disabled";
                case BurnPanicEligibility.Dead: return "dead";
                case BurnPanicEligibility.NotStunnable: return "not stunnable";
                case BurnPanicEligibility.Stunned: return "stunned";
                case BurnPanicEligibility.IntervalNotPatched: return "interval not patched";
                case BurnPanicEligibility.NoAgent: return "no agent";
                case BurnPanicEligibility.AgentDisabled: return "agent disabled";
                case BurnPanicEligibility.OffNavMesh: return "off navmesh";
                case BurnPanicEligibility.ExternalMotion: return "external motion";
                default: return "unknown";
            }
        }

        /// <summary>Non-finite multipliers use the default; finite values stay within [1, 3].</summary>
        public static float ClampSpeedMultiplier(float m)
        {
            if (float.IsNaN(m) || float.IsInfinity(m))
                return DefaultSpeedMultiplier;
            return Math.Max(MinSpeedMultiplier, Math.Min(MaxSpeedMultiplier, m));
        }

        /// <summary>Even stationary enemies flee; invalid captured speeds use the floor.</summary>
        public static float PanicSpeed(float capturedSpeed, float multiplier)
        {
            if (float.IsNaN(capturedSpeed) || float.IsInfinity(capturedSpeed))
                capturedSpeed = PanicSpeedFloor;
            return Math.Max(capturedSpeed, PanicSpeedFloor) * ClampSpeedMultiplier(multiplier);
        }

        /// <summary>Seconds until the next scream, with random input clamped to [0, 1].</summary>
        public static float ScreamInterval(float rand01) =>
            MinScreamInterval + (MaxScreamInterval - MinScreamInterval) * ClampRandom(rand01);

        /// <summary>Voice pitch for one scream, with random input clamped to [0, 1].</summary>
        public static float ScreamPitch(float rand01) =>
            MinScreamPitch + (MaxScreamPitch - MinScreamPitch) * ClampRandom(rand01);

        /// <summary>A point 4-8 m away, within 60 degrees of fleeing the source; no source permits any yaw.</summary>
        public static void PickFleePoint(float enemyX, float enemyZ, bool hasSource, float sourceX, float sourceZ,
            float yawRand01, float distRand01, out float pointX, out float pointZ)
        {
            float yaw = ClampRandom(yawRand01);
            float distance = MinFleeDistance + (MaxFleeDistance - MinFleeDistance) * ClampRandom(distRand01);
            float awayX = enemyX - sourceX;
            float awayZ = enemyZ - sourceZ;
            float lengthSquared = awayX * awayX + awayZ * awayZ;
            const float degreesToRadians = (float)(Math.PI / 180d);
            float directionX, directionZ;
            if (!hasSource || lengthSquared < 0.25f * 0.25f)
            {
                float radians = yaw * 360f * degreesToRadians;
                directionX = MathF.Sin(radians);
                directionZ = MathF.Cos(radians);
            }
            else
            {
                float inverseLength = 1f / MathF.Sqrt(lengthSquared);
                awayX *= inverseLength;
                awayZ *= inverseLength;
                float radians = (-MaxFleeYawDegrees + 2f * MaxFleeYawDegrees * yaw) * degreesToRadians;
                float sin = MathF.Sin(radians);
                float cos = MathF.Cos(radians);
                directionX = awayX * cos + awayZ * sin;
                directionZ = awayZ * cos - awayX * sin;
            }
            pointX = enemyX + directionX * distance;
            pointZ = enemyZ + directionZ * distance;
        }

        /// <summary>Pick immediately without a point, near arrival, or after one second.</summary>
        public static bool ShouldRepick(float now, float lastPickTime, bool hasPoint, float distanceToPoint) =>
            !hasPoint || distanceToPoint < RepickArriveDistance || now - lastPickTime >= RepickSeconds;

        /// <summary>Owner-side abort order: death, ownership, stun, agent, external motion, expiry.</summary>
        public static BurnPanicStopReason DriverStopReason(bool isDead, bool isOwner, ulong localClientId,
            ulong driverClientId, float stunTimer, bool agentUsable, bool updatesPosition, float now, float endTime)
        {
            if (isDead)
                return BurnPanicStopReason.Dead;
            if (!isOwner || localClientId != driverClientId)
                return BurnPanicStopReason.OwnershipLost;
            if (stunTimer > 0f)
                return BurnPanicStopReason.Stunned;
            if (!agentUsable)
                return BurnPanicStopReason.AgentLost;
            if (!updatesPosition)
                return BurnPanicStopReason.ExternalMotion;
            return now >= endTime ? BurnPanicStopReason.Expired : BurnPanicStopReason.None;
        }

        /// <summary>The host cannot judge a client's agent; it stops on death, ownership, stun or expiry.</summary>
        public static BurnPanicStopReason HostStopReason(bool isDead, ulong ownerClientId, ulong driverClientId,
            float stunTimer, float now, float endTime)
        {
            if (isDead)
                return BurnPanicStopReason.Dead;
            if (ownerClientId != driverClientId)
                return BurnPanicStopReason.OwnershipLost;
            if (stunTimer > 0f)
                return BurnPanicStopReason.Stunned;
            return now >= endTime ? BurnPanicStopReason.Expired : BurnPanicStopReason.None;
        }

        /// <summary>Restore our cue only while a species has not replaced its applied value.</summary>
        public static float RestoreIfUnchanged(float current, float applied, float captured) =>
            Math.Abs(current - applied) < 1e-4f ? captured : current;

        private static float ClampRandom(float value)
        {
            if (!(value > 0f))
                return 0f;
            return value < 1f ? value : 1f;
        }
    }

    /// <summary>One enemy's host-owned panic window and the cooldown retained between panics.</summary>
    internal struct BurnPanicTimeline
    {
        public bool Active;
        public uint PanicId;
        public float StartTime, EndTime, CooldownUntil;

        /// <summary>Start or extend without passing the original start's cap; cooldown burns change nothing.</summary>
        public BurnPanicDecision OnBurn(float now, float burnSeconds, float maxPanicSeconds, uint nextPanicId)
        {
            now = FiniteTime(now);
            if (!Active && now < CooldownUntil)
                return BurnPanicDecision.Cooldown;

            burnSeconds = PositiveSeconds(burnSeconds);
            maxPanicSeconds = PositiveSeconds(maxPanicSeconds);
            if (!Active)
            {
                Active = true;
                PanicId = nextPanicId;
                StartTime = now;
                EndTime = now + Math.Min(burnSeconds, maxPanicSeconds);
                return BurnPanicDecision.Started;
            }

            float newEnd = Math.Min(Math.Max(EndTime, now + burnSeconds), StartTime + maxPanicSeconds);
            BurnPanicDecision decision = newEnd > EndTime + 1e-4f
                ? BurnPanicDecision.Extended : BurnPanicDecision.AtCap;
            EndTime = newEnd;
            return decision;
        }

        /// <summary>Expiry starts cooldown at this tick's time, not at the earlier scheduled end.</summary>
        public bool TickExpired(float now, float cooldownSeconds)
        {
            now = FiniteTime(now);
            if (!Active || now < EndTime)
                return false;
            Stop(now, cooldownSeconds);
            return true;
        }

        /// <summary>Expiry or an abort retains the panic id and starts cooldown from now.</summary>
        public void Stop(float now, float cooldownSeconds)
        {
            Active = false;
            CooldownUntil = FiniteTime(now) + Math.Max(0f, FiniteTime(cooldownSeconds));
        }

        /// <summary>Seconds left locally; a stopped panic has no remaining time.</summary>
        public float Remaining(float now) => Active ? Math.Max(0f, EndTime - FiniteTime(now)) : 0f;

        private static float PositiveSeconds(float seconds) =>
            seconds > 0f && !float.IsInfinity(seconds) ? seconds : 0.1f;

        private static float FiniteTime(float time) =>
            float.IsNaN(time) || float.IsInfinity(time) ? 0f : time;
    }

    /// <summary>Driver-owned speed capture, reapplication after species updates, and exact restoration.</summary>
    internal struct BurnPanicSpeedState
    {
        public bool Applied;
        public float CapturedSpeed, PanicSpeed;

        /// <summary>Capture once when driving starts; a NaN capture restores as zero.</summary>
        public float Begin(float currentSpeed, float multiplier)
        {
            CapturedSpeed = float.IsNaN(currentSpeed) ? 0f : currentSpeed;
            PanicSpeed = BurnReactionRules.PanicSpeed(CapturedSpeed, multiplier);
            Applied = true;
            return PanicSpeed;
        }

        /// <summary>Species speed writes cannot override a currently driven panic.</summary>
        public float Enforce(float currentSpeed) => Applied ? PanicSpeed : currentSpeed;

        /// <summary>Return the exact captured speed even on an ownership abort.</summary>
        public float End()
        {
            Applied = false;
            return CapturedSpeed;
        }
    }

    /// <summary>The allocation-free, little-endian tail after the legacy 24-byte BurnStart message.</summary>
    internal struct BurnPanicExtension
    {
        public const byte CurrentVersion = 1;
        public const int V1Size = 34;
        public const byte FlagActive = 1, FlagDrive = 2, FlagHasSource = 4;

        public byte Version, Flags;
        public uint PanicId;
        public float RemainingSeconds;
        public ulong DriverClientId;
        public float SourceX, SourceY, SourceZ, SpeedMultiplier;

        public bool IsActive => (Flags & FlagActive) != 0;
        public bool Drive => (Flags & FlagDrive) != 0;
        public bool HasSource => (Flags & FlagHasSource) != 0;

        /// <summary>Write the V1 prefix regardless of the record's received version.</summary>
        public int WriteTo(byte[] buffer, int offset)
        {
            if (buffer == null)
                throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || offset > buffer.Length - V1Size)
                throw new ArgumentOutOfRangeException(nameof(offset));

            buffer[offset] = CurrentVersion;
            buffer[offset + 1] = Flags;
            WriteUInt32(buffer, offset + 2, PanicId);
            WriteSingle(buffer, offset + 6, RemainingSeconds);
            WriteUInt32(buffer, offset + 10, unchecked((uint)DriverClientId));
            WriteUInt32(buffer, offset + 14, (uint)(DriverClientId >> 32));
            WriteSingle(buffer, offset + 18, SourceX);
            WriteSingle(buffer, offset + 22, SourceY);
            WriteSingle(buffer, offset + 26, SourceZ);
            WriteSingle(buffer, offset + 30, SpeedMultiplier);
            return V1Size;
        }

        /// <summary>Old or truncated messages have no extension; newer versions keep this V1 prefix.</summary>
        public static bool TryRead(byte[] buffer, int offset, int count, out BurnPanicExtension ext)
        {
            ext = default;
            if (buffer == null || offset < 0 || count < V1Size || offset > buffer.Length
                || count > buffer.Length - offset || buffer[offset] == 0)
                return false;

            ext.Version = buffer[offset];
            ext.Flags = buffer[offset + 1];
            ext.PanicId = ReadUInt32(buffer, offset + 2);
            ext.RemainingSeconds = ReadSingle(buffer, offset + 6);
            ext.DriverClientId = ReadUInt32(buffer, offset + 10) | ((ulong)ReadUInt32(buffer, offset + 14) << 32);
            ext.SourceX = ReadSingle(buffer, offset + 18);
            ext.SourceY = ReadSingle(buffer, offset + 22);
            ext.SourceZ = ReadSingle(buffer, offset + 26);
            ext.SpeedMultiplier = ReadSingle(buffer, offset + 30);
            return true;
        }

        private static void WriteSingle(byte[] buffer, int offset, float value) =>
            WriteUInt32(buffer, offset, unchecked((uint)BitConverter.SingleToInt32Bits(value)));

        private static float ReadSingle(byte[] buffer, int offset) =>
            BitConverter.Int32BitsToSingle(unchecked((int)ReadUInt32(buffer, offset)));

        private static void WriteUInt32(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = unchecked((byte)value);
            buffer[offset + 1] = unchecked((byte)(value >> 8));
            buffer[offset + 2] = unchecked((byte)(value >> 16));
            buffer[offset + 3] = (byte)(value >> 24);
        }

        private static uint ReadUInt32(byte[] buffer, int offset) =>
            (uint)buffer[offset] | ((uint)buffer[offset + 1] << 8)
            | ((uint)buffer[offset + 2] << 16) | ((uint)buffer[offset + 3] << 24);
    }
}
