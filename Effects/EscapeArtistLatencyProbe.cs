using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using BepInEx.Logging;
using GameNetcodeStuff;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;

namespace Y4NGZUpgrades.Effects
{
    internal enum EscapeProbeKind : byte
    {
        Slide,
        Mantle,
        AirJump,
    }

    internal enum EscapeProbeRole : byte
    {
        Owner,
        Host,
        Observer,
    }

    /// <summary>
    /// Measurement-only latency probe for Escape Artist starts (slide, mantle, air jump), #701 S12a.
    /// Writes one <c>[Y4NGZ.S12]</c> line per event and never changes gameplay, animation or
    /// network state. Off, every entry point returns after the <see cref="Enabled"/> check and
    /// allocates nothing; all buffers below are preallocated.
    /// </summary>
    internal static class EscapeArtistLatencyProbe
    {
        private const string Prefix = "[Y4NGZ.S12] ";
        private const int KindCount = 3;
        private const int MaxSlots = 128;
        private const float AirJumpPoseNtEpsilon = 0.0001f;

        [DllImport("kernel32.dll")]
        private static extern bool QueryPerformanceCounter(out long value);

        [DllImport("kernel32.dll")]
        private static extern bool QueryPerformanceFrequency(out long value);

        private static readonly int JumpStateHash = Animator.StringToHash("Jump");
        private static long AirJumpPoseTimeoutTicks => Frequency / 2;
        // Vanilla tells remote peers only that a player jumped, never which jump was the air jump.
        // A second jump receive for the same slot within 1.5 s of the first is taken as the air
        // jump: an air jump later than that is missed, and two quick ground jumps read as one.
        private static long AirJumpPairWindowTicks => Frequency * 3 / 2;

        private static bool s_clockResolved;
        private static bool s_useQpc;
        private static long s_frequency;
        private static string ClockName = "stopwatch";

        // Anchors are indexed slot * KindCount + kind; 0 means no anchor yet.
        private static readonly long[] Anchors = new long[MaxSlots * KindCount];

        private static readonly bool[] PosePending = new bool[MaxSlots];
        private static readonly EscapeProbeRole[] PoseRole = new EscapeProbeRole[MaxSlots];
        private static readonly int[] PoseBaselineHash = new int[MaxSlots];
        private static readonly float[] PoseBaselineNt = new float[MaxSlots];
        private static readonly long[] PoseArmedAt = new long[MaxSlots];
        private static readonly bool[] PoseArmedInJumpTransition = new bool[MaxSlots];
        private static readonly long[] LastJumpRecvAt = new long[MaxSlots];

        private static readonly UnityAction<PlayerControllerB> JumpListener = OnPlayerJump;
        private static StartOfRound s_jumpEventRound;
        private static bool s_headerLogged;

        internal static bool Enabled =>
            Plugin.EscapeArtistLatencyProbe != null && Plugin.EscapeArtistLatencyProbe.Value;

        internal static void LogStartup()
        {
            if (!Enabled)
                return;

            EnsureHeader();
        }

        internal static EscapeProbeRole RoleFor(PlayerControllerB player)
        {
            if (player != null && player == GameNetworkManager.Instance?.localPlayerController)
                return EscapeProbeRole.Owner;

            NetworkManager network = NetworkManager.Singleton;
            return network != null && network.IsServer ? EscapeProbeRole.Host : EscapeProbeRole.Observer;
        }

        internal static void Input(EscapeProbeKind kind, PlayerControllerB player)
        {
            if (!Enabled || player == null)
                return;

            ulong slot = player.playerClientId;
            long now = Now();
            int index = AnchorIndex(slot, kind);
            if (index >= 0)
                Anchors[index] = now;

            Write("input", kind, slot, EscapeProbeRole.Owner, now, index, null);
        }

        /// <summary>
        /// For a non-owner role (host or observer), <c>recv</c> re-anchors that slot/kind at the
        /// receiving instance's own receive time, so every later line on that instance
        /// (<c>remote_begin_done</c>, <c>remote_first_pose</c>, <c>exit_trigger</c>, restores)
        /// reports <c>dUs</c> from its own <c>recv</c>, not from the owner's input. Cross-instance
        /// latency comes from subtracting the raw <c>qpc=</c> stamps, which are machine-wide only
        /// when the header says <c>clock=qpc</c>. An owner-role <c>recv</c> (its own relayed echo)
        /// does not move the anchor.
        /// </summary>
        internal static void Recv(EscapeProbeKind kind, ulong slot, EscapeProbeRole role, string extra = null)
        {
            if (!Enabled)
                return;

            long now = Now();
            int index = AnchorIndex(slot, kind);
            if (index >= 0 && role != EscapeProbeRole.Owner)
                Anchors[index] = now;

            Write("recv", kind, slot, role, now, index, extra);
        }

        internal static void Mark(string ev, EscapeProbeKind kind, ulong slot, EscapeProbeRole role, string extra = null)
        {
            if (!Enabled)
                return;

            MarkAt(Now(), ev, kind, slot, role, extra);
        }

        internal static void Mark(string ev, EscapeProbeKind kind, PlayerControllerB player, string extra = null)
        {
            if (!Enabled || player == null)
                return;

            // A probe failure, including the role lookup, must never reach the gameplay caller.
            try
            {
                ulong slot = player.playerClientId;
                EscapeProbeRole role = RoleFor(player);
                MarkAt(Now(), ev, kind, slot, role, extra);
            }
            catch (Exception)
            {
            }
        }

        internal static void ArmAirJumpPose(PlayerControllerB player, EscapeProbeRole role)
        {
            if (!Enabled || player == null)
                return;

            // A probe failure must never reach gameplay.
            try
            {
                ulong slot = player.playerClientId;
                if (slot >= MaxSlots)
                    return;

                Animator animator = player.playerBodyAnimator;
                if (animator == null || animator.runtimeAnimatorController == null)
                    return;

                int i = (int)slot;
                AnimatorStateInfo current = animator.GetCurrentAnimatorStateInfo(0);
                long now = Now();
                // Exactly one line per arm: a re-arm before the previous one resolved closes it first.
                if (PosePending[i])
                    WriteAirJumpPose(now, slot, i, animator, current.normalizedTime, retrigger: false);

                PoseBaselineHash[i] = current.fullPathHash;
                PoseBaselineNt[i] = current.normalizedTime;
                PoseArmedInJumpTransition[i] = animator.IsInTransition(0)
                    && animator.GetNextAnimatorStateInfo(0).shortNameHash == JumpStateHash;
                PoseRole[i] = role;
                PoseArmedAt[i] = now;
                PosePending[i] = true;
            }
            catch (Exception)
            {
            }
        }

        internal static void LateUpdate(PlayerControllerB player)
        {
            if (!Enabled)
                return;

            // A probe failure must never reach gameplay.
            try
            {
                EnsureJumpListener();
                if (player == null)
                    return;

                ulong slot = player.playerClientId;
                if (slot >= MaxSlots)
                    return;

                int i = (int)slot;
                if (!PosePending[i])
                    return;

                long now = Now();
                bool expired = now - PoseArmedAt[i] >= AirJumpPoseTimeoutTicks;
                Animator animator = player.playerBodyAnimator;
                if (animator == null || animator.runtimeAnimatorController == null)
                {
                    if (expired)
                    {
                        PosePending[i] = false;
                        MarkAt(
                            now,
                            PoseEventName(PoseRole[i]),
                            EscapeProbeKind.AirJump,
                            slot,
                            PoseRole[i],
                            "layer=0 trans=0.000 nt=0.000 retrigger=0");
                    }
                    return;
                }

                AnimatorStateInfo current = animator.GetCurrentAnimatorStateInfo(0);
                bool inTransition = animator.IsInTransition(0);
                // A Jump transition already running at arm time is not the air jump's retrigger;
                // it stops being ignored once that transition has ended.
                if (PoseArmedInJumpTransition[i] && !inTransition)
                    PoseArmedInJumpTransition[i] = false;

                if (inTransition && !PoseArmedInJumpTransition[i])
                {
                    AnimatorStateInfo next = animator.GetNextAnimatorStateInfo(0);
                    if (next.shortNameHash == JumpStateHash)
                    {
                        WriteAirJumpPose(now, slot, i, animator, next.normalizedTime, retrigger: true);
                        return;
                    }
                }

                if (current.shortNameHash == JumpStateHash
                    && (current.fullPathHash != PoseBaselineHash[i]
                        || current.normalizedTime + AirJumpPoseNtEpsilon < PoseBaselineNt[i]))
                {
                    WriteAirJumpPose(now, slot, i, animator, current.normalizedTime, retrigger: true);
                    return;
                }

                if (expired)
                    WriteAirJumpPose(now, slot, i, animator, current.normalizedTime, retrigger: false);
            }
            catch (Exception)
            {
            }
        }

        private static void WriteAirJumpPose(
            long now,
            ulong slot,
            int i,
            Animator animator,
            float nt,
            bool retrigger)
        {
            PosePending[i] = false;
            EscapeProbeRole role = PoseRole[i];
            float transition = animator.GetAnimatorTransitionInfo(0).duration;
            MarkAt(
                now,
                PoseEventName(role),
                EscapeProbeKind.AirJump,
                slot,
                role,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "layer=0 trans={0:F3} nt={1:F3} retrigger={2}",
                    transition,
                    nt,
                    retrigger ? "1" : "0"));
        }

        private static string PoseEventName(EscapeProbeRole role)
        {
            return role == EscapeProbeRole.Owner ? "first_pose" : "remote_first_pose";
        }

        private static void EnsureJumpListener()
        {
            StartOfRound round = StartOfRound.Instance;
            if (ReferenceEquals(round, s_jumpEventRound))
                return;

            if ((object)s_jumpEventRound != null)
            {
                try
                {
                    s_jumpEventRound.PlayerJumpEvent?.RemoveListener(JumpListener);
                }
                catch (Exception)
                {
                    // The old StartOfRound is gone with its event; nothing left to unsubscribe.
                }
            }

            s_jumpEventRound = round;
            if (round != null)
                round.PlayerJumpEvent?.AddListener(JumpListener);
        }

        private static void OnPlayerJump(PlayerControllerB player)
        {
            if (!Enabled || player == null)
                return;

            // A probe failure must never reach gameplay.
            try
            {
                if (player == GameNetworkManager.Instance?.localPlayerController)
                    return;

                ulong slot = player.playerClientId;
                if (slot >= MaxSlots)
                    return;

                int i = (int)slot;
                long now = Now();
                long previous = LastJumpRecvAt[i];
                if (previous != 0 && now - previous <= AirJumpPairWindowTicks)
                {
                    // Reset so a third jump counts as a new ground jump.
                    LastJumpRecvAt[i] = 0;
                    EscapeProbeRole role = RoleFor(player);
                    Recv(EscapeProbeKind.AirJump, slot, role, null);
                    ArmAirJumpPose(player, role);
                    return;
                }

                LastJumpRecvAt[i] = now;
            }
            catch (Exception)
            {
            }
        }

        private static void MarkAt(
            long now,
            string ev,
            EscapeProbeKind kind,
            ulong slot,
            EscapeProbeRole role,
            string extra)
        {
            Write(ev, kind, slot, role, now, AnchorIndex(slot, kind), extra);
        }

        private static int AnchorIndex(ulong slot, EscapeProbeKind kind)
        {
            int kindIndex = (int)kind;
            if (slot >= MaxSlots || kindIndex < 0 || kindIndex >= KindCount)
                return -1;

            return (int)slot * KindCount + kindIndex;
        }

        private static void Write(
            string ev,
            EscapeProbeKind kind,
            ulong slot,
            EscapeProbeRole role,
            long now,
            int anchorIndex,
            string extra)
        {
            ManualLogSource log = Plugin.Log;
            if (log == null)
                return;

            try
            {
                EnsureHeader();
                long anchor = anchorIndex >= 0 ? Anchors[anchorIndex] : 0L;
                long dUs = anchor != 0L ? TicksToMicroseconds(now - anchor) : -1L;
                var line = new StringBuilder(192);
                line.Append(Prefix)
                    .Append("ev=").Append(ev)
                    .Append(" kind=").Append(KindLabel(kind))
                    .Append(" slot=").Append(slot.ToString(CultureInfo.InvariantCulture))
                    .Append(" role=").Append(RoleLabel(role))
                    .Append(" frame=").Append(Time.frameCount.ToString(CultureInfo.InvariantCulture))
                    .Append(" rt=").Append(Time.realtimeSinceStartup.ToString("F4", CultureInfo.InvariantCulture))
                    .Append(" qpc=").Append(now.ToString(CultureInfo.InvariantCulture))
                    .Append(" dUs=").Append(dUs.ToString(CultureInfo.InvariantCulture));
                if (extra != null)
                    line.Append(' ').Append(extra);

                log.LogMessage(line.ToString());
            }
            catch (Exception)
            {
                // Diagnostics only: a failed probe line must never reach the gameplay caller.
            }
        }

        private static void EnsureHeader()
        {
            if (s_headerLogged)
                return;

            ManualLogSource log = Plugin.Log;
            if (log == null)
                return;

            s_headerLogged = true;
            log.LogMessage(
                Prefix + "header freq=" + Frequency.ToString(CultureInfo.InvariantCulture)
                + " clock=" + ClockName + " source=config");
        }

        // (delta / f) * 1e6 + (delta % f) * 1e6 / f equals delta * 1e6 / f without overflowing
        // for anchors left over from a long session.
        private static long TicksToMicroseconds(long deltaTicks)
        {
            long frequency = Frequency;
            return deltaTicks / frequency * 1000000L + deltaTicks % frequency * 1000000L / frequency;
        }

        private static string KindLabel(EscapeProbeKind kind)
        {
            switch (kind)
            {
                case EscapeProbeKind.Slide:
                    return "slide";
                case EscapeProbeKind.Mantle:
                    return "mantle";
                case EscapeProbeKind.AirJump:
                    return "airjump";
                default:
                    return "unknown";
            }
        }

        private static string RoleLabel(EscapeProbeRole role)
        {
            switch (role)
            {
                case EscapeProbeRole.Owner:
                    return "owner";
                case EscapeProbeRole.Host:
                    return "host";
                case EscapeProbeRole.Observer:
                    return "observer";
                default:
                    return "unknown";
            }
        }

        // Unity's Mono Stopwatch counts 100 ns ticks from the first call in each process, so two
        // game instances cannot be compared; raw QueryPerformanceCounter is machine-wide. Resolved
        // once on first use (never while the probe is off); Stopwatch is only the fallback.
        private static void ResolveClock()
        {
            if (s_clockResolved)
                return;

            s_clockResolved = true;
            try
            {
                if (QueryPerformanceFrequency(out long frequency) && frequency > 0
                    && QueryPerformanceCounter(out long _))
                {
                    s_frequency = frequency;
                    s_useQpc = true;
                    ClockName = "qpc";
                    return;
                }
            }
            catch (Exception)
            {
            }

            s_frequency = Stopwatch.Frequency;
            s_useQpc = false;
            ClockName = "stopwatch";
        }

        private static long Frequency
        {
            get
            {
                ResolveClock();
                return s_frequency;
            }
        }

        private static long Now()
        {
            ResolveClock();
            if (s_useQpc)
            {
                return QueryPerformanceCounter(out long value) ? value : Stopwatch.GetTimestamp();
            }

            return Stopwatch.GetTimestamp();
        }
    }
}
