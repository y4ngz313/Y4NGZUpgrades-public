using System;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>What an observer's body plays for another player's Worklight throw.</summary>
    internal enum ObserverThrow
    {
        /// <summary>Nothing: the body is missing or another owner drives its animator.</summary>
        None,
        /// <summary>The authored third-person pack, with the lamp in the right hand.</summary>
        Authored,
        /// <summary>The vanilla PullGrenadePin throw.</summary>
        Vanilla,
    }

    /// <summary>
    /// Unity-free Worklight rules: the throw cooldown and the host's throw schedule, the pickup refund,
    /// the landed light's fade-in, the release timing, the observer pack's identity and the observer's
    /// choice of throw presentation.
    /// </summary>
    internal static class WorklightBeaconThrowRules
    {
        /// <summary>Seconds between one player's throws.</summary>
        internal const float ThrowCooldownSeconds = 1.0f;

        /// <summary>How far ahead of its schedule the host still accepts a sender's throw, which absorbs network jitter.</summary>
        internal const float HostThrowToleranceSeconds = 0.5f;

        /// <summary>Seconds a landed worklight takes to reach full brightness.</summary>
        internal const float FadeInSeconds = 0.4f;

        /// <summary>Frame rate of the baked throw clips.</summary>
        internal const int ThrowFrameRate = 30;

        /// <summary>The clip frame where the lamp leaves the right hand.</summary>
        internal const int ReleaseFrame = 8;

        /// <summary>Seconds from the throw message to the projectile spawn.</summary>
        internal const float ReleaseDelaySeconds = ReleaseFrame / (float)ThrowFrameRate;

        /// <summary>The observer's third-person pack. It registers apart from the first-person pack.</summary>
        internal const string PackId = "y4ngz.upgrades.worklight_beacon.thirdperson";

        internal const string InteractionId = "y4ngz.worklight_beacon.throw.thirdperson";

        /// <summary>The pack's manifest, beside the plugin DLL.</summary>
        internal const string ManifestFileName = "y4ngz-interactions-worklightbeacon-thirdperson.manifest.json";

        // The lamp's seat in the right hand, from the third-person builder's report (handSeat):
        // metres and degrees in the hand.R rotation frame.
        internal const float HandSeatPositionX = -0.005746f;
        internal const float HandSeatPositionY = 0.071921f;
        internal const float HandSeatPositionZ = 0.060656f;
        internal const float HandSeatEulerX = 0f;
        internal const float HandSeatEulerY = 0f;
        internal const float HandSeatEulerZ = 4.56789f;

        /// <summary>
        /// A body whose animator another owner drives never gets a throw: a vanilla trigger fired
        /// into a foreign controller corrupts it. A missing authored pack falls back to vanilla.
        /// </summary>
        internal static ObserverThrow Select(bool hasBodyAnimator, bool bodyOwnedExternally, bool authoredPackReady)
        {
            if (!hasBodyAnimator || bodyOwnedExternally)
                return ObserverThrow.None;
            return authoredPackReady ? ObserverThrow.Authored : ObserverThrow.Vanilla;
        }

        /// <summary>The authored start was refused: vanilla, unless the refusal left a foreign owner on the body.</summary>
        internal static ObserverThrow AfterAuthoredStartRefused(bool bodyOwnedExternally) =>
            bodyOwnedExternally ? ObserverThrow.None : ObserverThrow.Vanilla;

        /// <summary>The harness has no room for a reclaimed worklight: no charges at all, or every charge already held.</summary>
        internal static bool HarnessFull(int chargesRemaining, int maxCharges) =>
            maxCharges <= 0 || chargesRemaining >= maxCharges;

        /// <summary>
        /// A pickup gives one charge back only on the thrower's machine, only from the call that removed
        /// the live beacon there, and only while the harness has room. A second removal of the same beacon
        /// (the host's own loopback, a redundant relay) removes nothing and refunds nothing.
        /// </summary>
        internal static bool RefundsCharge(bool removedLiveBeacon, bool localIsThrower, int chargesRemaining, int maxCharges) =>
            removedLiveBeacon && localIsThrower && !HarnessFull(chargesRemaining, maxCharges);

        /// <summary>
        /// The host's throw schedule for one sender. <paramref name="dueAt"/> is when the sender's next
        /// throw is due (<see cref="float.NegativeInfinity"/> before its first accepted throw). A throw up
        /// to <see cref="HostThrowToleranceSeconds"/> early is accepted and borrows from the schedule, so
        /// the next one falls due a cooldown after the later of now and the due time; the long-run rate
        /// stays one per <see cref="ThrowCooldownSeconds"/>. A rejected throw leaves the schedule unchanged.
        /// </summary>
        internal static bool HostAcceptsThrow(float now, float dueAt, out float nextDueAt)
        {
            if (now < dueAt - HostThrowToleranceSeconds)
            {
                nextDueAt = dueAt;
                return false;
            }

            nextDueAt = Math.Max(now, dueAt) + ThrowCooldownSeconds;
            return true;
        }

        /// <summary>A throw waits only for a previous throw that exists and is still playing; no previous throw never blocks.</summary>
        internal static bool ThrowWaitsForPreviousThrow(bool hasPreviousThrow, bool previousThrowActive) =>
            hasPreviousThrow && previousThrowActive;
    }

    /// <summary>A landed worklight's ramp from dark to full brightness over <see cref="WorklightBeaconThrowRules.FadeInSeconds"/>.</summary>
    internal struct WorklightFadeIn
    {
        private float _startedAt;
        private bool _started;

        /// <summary>Records the start time; a later call keeps the first one.</summary>
        internal void Start(float now)
        {
            if (_started)
                return;

            _started = true;
            _startedAt = now;
        }

        /// <summary>0 before the start, then smoothstep over the fade, exactly 1 from its end on.</summary>
        internal float Level(float now)
        {
            if (!_started)
                return 0f;
            if (IsFinished(now))
                return 1f;

            float t = (now - _startedAt) / WorklightBeaconThrowRules.FadeInSeconds;
            if (t <= 0f)
                return 0f;
            return t * t * (3f - 2f * t);
        }

        /// <summary>True once the level has reached 1.</summary>
        internal bool IsFinished(float now) =>
            _started && now - _startedAt >= WorklightBeaconThrowRules.FadeInSeconds;
    }
}
