// The Escape Artist slide and mantle rules that need no engine: the remote slide body's ground pin,
// hip floor, release and tilt; whether a slide or mantle start begins a session; the slide and mantle
// session timing; whether the local slide exit keeps the body in view; the remote mantle's length and
// playback speed; and the stop reason each end path gives the interaction library.
// No Unity or game types; compile-linked into verification/EscapeArtistMovementChecks.
using System;
using System.Numerics;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>Why the plugin ends a slide or mantle session.</summary>
    internal enum MovementEndPath { Finished, Cancelled, SpecialInteract, PlayerDied, RoundReset, Disconnect }

    /// <summary>The interaction library's stop reasons, with the library's member names.</summary>
    internal enum MovementStopReason
    {
        Requested, NaturalEnd, Interrupted, PlayerInvalidated, PlayerDied, RoundUnloaded, PresenterFailure, Shutdown,
    }

    /// <summary>What a slide session does this frame.</summary>
    internal enum SlideSessionStep { Hold, TriggerExit, Stop }

    internal static class EscapeArtistMovementRules
    {
        /// <summary>The fraction of a mantle's session the gameplay owns; the animation tail runs to the end.</summary>
        internal const float MantleGameplayFraction = 0.9f;
        /// <summary>The mantle rises to its lift target over this fraction of the mantle, then moves over the ledge.</summary>
        internal const float MantleLiftSegmentFraction = 0.6f;
        /// <summary>
        /// The lift target rises this far above the ledge top before the forward move, so the torso and
        /// legs clear the ledge lip instead of passing through it.
        /// </summary>
        internal const float MantleLiftClearanceMeters = 0.28f;
        /// <summary>The body sits this far below the path while the mantle plays, easing out over the last fraction of the mantle.</summary>
        internal const float MantleBodyLowerMeters = 0.25f;
        internal const float MantleBodyLowerRampOutFraction = 0.25f;
        internal const float MaxMantleSessionSeconds = 6f;
        internal const float GroundClearanceMeters = 0.02f;
        /// <summary>Above this root height over the ground the player is airborne and the body is not pinned down.</summary>
        internal const float AirborneRootGapMeters = 0.25f;
        /// <summary>Exponential response of the pin offset and the tilt, per second.</summary>
        internal const float SmoothingResponse = 14f;
        /// <summary>Under this horizontal distance between the hips' and feet's ground the chord gives no pitch.</summary>
        internal const float MinChordMeters = 0.2f;
        private const float MinReceivedSeconds = 0.001f;

        /// <summary>
        /// A slide not yet exiting exits once <paramref name="exitTimeoutSeconds"/> have passed since it
        /// started (its stop never came); an exiting slide stops once its exit clip has played.
        /// </summary>
        internal static SlideSessionStep SlideStep(
            bool exiting, float secondsSinceStart, float secondsSinceExit, float exitTimeoutSeconds, float exitAnimationSeconds)
        {
            if (exiting)
                return secondsSinceExit >= exitAnimationSeconds ? SlideSessionStep.Stop : SlideSessionStep.Hold;
            return secondsSinceStart >= exitTimeoutSeconds ? SlideSessionStep.TriggerExit : SlideSessionStep.Hold;
        }

        /// <summary>
        /// Whether the local slide's exit keeps drawing the body around the first-person camera: only a
        /// grounded exit that no jump started. Airborne, the vanilla base layer's jump and landing states
        /// lower the camera into the standing exit pose, so the arms alone show.
        /// </summary>
        internal static bool SlideExitShowsBody(bool jumped, bool grounded) => grounded && !jumped;

        /// <summary>
        /// Whether a slide start begins a session: without a live slide session, or during its exit
        /// (the next slide). A start while the slide runs and has not begun its exit repeats it, so the
        /// running slide keeps going.
        /// </summary>
        internal static bool SlideStartBeginsSession(bool slideSessionLive, bool slideExiting) =>
            !slideSessionLive || slideExiting;

        /// <summary>
        /// Whether a mantle start begins a session: without a live mantle session, or in its clip's
        /// tail after the gameplay part (the next mantle). A start during the gameplay part repeats it,
        /// so the running mantle keeps going.
        /// </summary>
        internal static bool MantleStartBeginsSession(bool mantleSessionLive, float secondsSinceStart, float sessionSeconds) =>
            !mantleSessionLive || !MantleGameplayActive(secondsSinceStart, sessionSeconds);

        /// <summary>A mantle's gameplay (vault, input lock, the slide-or-mantle state) ends at 0.9 of its session.</summary>
        internal static bool MantleGameplayActive(float secondsSinceStart, float sessionSeconds) =>
            secondsSinceStart < MantleGameplayFraction * sessionSeconds;

        /// <summary>A mantle session ends when its clip has played to the end.</summary>
        internal static bool MantleSessionDone(float secondsSinceStart, float sessionSeconds) =>
            secondsSinceStart >= sessionSeconds;

        /// <summary>The mantle's gameplay seconds the owner sends: 0.9 of its session.</summary>
        internal static float MantleGameplaySeconds(float sessionSeconds) => sessionSeconds * MantleGameplayFraction;

        /// <summary>
        /// The mantle path at <paramref name="t"/> (0 to 1 of the mantle). <paramref name="rise"/> is the
        /// share of the way from the start to the lift target (the lift position plus
        /// <see cref="MantleLiftClearanceMeters"/>), done at <see cref="MantleLiftSegmentFraction"/>;
        /// <paramref name="over"/> is the share of the way from the lift target to the end (the forward
        /// progress), done at <see cref="MantleGameplayFraction"/>. <paramref name="heightAboveLanding"/> is
        /// the body's height over the landing: the blend of the two, less the body lowering, and from the
        /// lift segment's end on never under the landing, so the feet stay above the ledge top while the
        /// capsule crosses its lip.
        /// </summary>
        internal static void MantleCurve(
            float t, float startAboveLanding, float liftAboveLanding, out float rise, out float over, out float heightAboveLanding)
        {
            rise = Smoothstep(t / MantleLiftSegmentFraction);
            over = Smoothstep((t - MantleLiftSegmentFraction) / Math.Max(0.0001f, MantleGameplayFraction - MantleLiftSegmentFraction));

            float liftTarget = liftAboveLanding + MantleLiftClearanceMeters;
            float height = (startAboveLanding + (liftTarget - startAboveLanding) * rise) * (1f - over);
            height -= MantleBodyLowerMeters * (1f - Smoothstep((t - (1f - MantleBodyLowerRampOutFraction)) / MantleBodyLowerRampOutFraction));
            heightAboveLanding = t > MantleLiftSegmentFraction ? Math.Max(height, 0f) : height;
        }

        private static float Smoothstep(float x)
        {
            x = Math.Min(1f, Math.Max(0f, x));
            return x * x * (3f - 2f * x);
        }

        /// <summary>
        /// An observer's mantle session from the gameplay seconds the owner sent. A missing, non-finite
        /// or near-zero value (an older sender) gives the clip's own length; otherwise the session is
        /// received / 0.9, at most <see cref="MaxMantleSessionSeconds"/>.
        /// </summary>
        internal static float RemoteMantleSessionSeconds(float receivedSeconds, float clipSeconds)
        {
            if (float.IsNaN(receivedSeconds) || float.IsInfinity(receivedSeconds) || receivedSeconds <= MinReceivedSeconds)
                return clipSeconds;
            return Math.Min(receivedSeconds / MantleGameplayFraction, MaxMantleSessionSeconds);
        }

        /// <summary>The mantle state's playback speed so its clip ends exactly at the session's end.</summary>
        internal static float MantleSpeed(float clipSeconds, float sessionSeconds) =>
            sessionSeconds > MinReceivedSeconds ? clipSeconds / sessionSeconds : 1f;

        /// <summary>
        /// The vertical offset the remote slide body eases toward: onto the ground under it plus the
        /// clearance, or none while the player's root is more than <see cref="AirborneRootGapMeters"/>
        /// above that ground (a jump or a fall) or no ground was found.
        /// </summary>
        internal static float PinTarget(bool groundHit, float rootY, float groundY, float baseY) =>
            !groundHit || rootY - groundY > AirborneRootGapMeters ? 0f : groundY + GroundClearanceMeters - baseY;

        /// <summary>The share of the way to its target an exponentially smoothed value covers this frame.</summary>
        internal static float SmoothingBlend(float deltaTime) =>
            1f - MathF.Exp(-SmoothingResponse * Math.Max(0f, deltaTime));

        /// <summary>
        /// The pin offset this frame: eased toward <paramref name="target"/>, then raised so the hips
        /// (the spine bone, at <paramref name="spineYAtBase"/> with no offset) stay the clearance above
        /// the player's root.
        /// </summary>
        internal static float PinOffset(float previousOffset, float target, float rootY, float spineYAtBase, float deltaTime) =>
            HipFloor(previousOffset + (target - previousOffset) * SmoothingBlend(deltaTime), rootY, spineYAtBase);

        /// <summary>Raises <paramref name="offset"/> so the hips stay the clearance above the player's root.</summary>
        internal static float HipFloor(float offset, float rootY, float spineYAtBase) =>
            Math.Max(offset, rootY + GroundClearanceMeters - spineYAtBase);

        /// <summary>
        /// The share of the pin offset and tilt left <paramref name="elapsedSeconds"/> into a release: 1 at
        /// its start, falling on a smoothstep to exactly 0 at <paramref name="releaseSeconds"/>.
        /// </summary>
        internal static float ReleaseWeight(float elapsedSeconds, float releaseSeconds)
        {
            if (releaseSeconds <= 0f || elapsedSeconds >= releaseSeconds)
                return 0f;
            float t = Math.Max(0f, elapsedSeconds / releaseSeconds);
            return 1f - t * t * (3f - 2f * t);
        }

        /// <summary>
        /// The up direction the remote slide body tilts to. Pitch along the body comes from the chord
        /// between the ground under the hips and the ground under the feet; roll across the body comes
        /// from the hips' ground normal. A missed foot ray, or feet under <see cref="MinChordMeters"/>
        /// away horizontally, leaves the hips' ground normal.
        /// </summary>
        internal static Vector3 TiltUp(Vector3 hipGround, Vector3 hipNormal, bool footHit, Vector3 footGround)
        {
            Vector3 normal = hipNormal.LengthSquared() > 1e-8f ? Vector3.Normalize(hipNormal) : Vector3.UnitY;
            if (!footHit || normal.Y <= 1e-3f)
                return normal;

            Vector3 chord = footGround - hipGround;
            float horizontal = MathF.Sqrt(chord.X * chord.X + chord.Z * chord.Z);
            if (horizontal < MinChordMeters)
                return normal;

            var along = new Vector3(chord.X / horizontal, 0f, chord.Z / horizontal);
            Vector3 across = Vector3.Cross(Vector3.UnitY, along);
            Vector3 alongTangent = along + Vector3.UnitY * (chord.Y / horizontal);
            Vector3 acrossTangent = across - Vector3.UnitY * (Vector3.Dot(normal, across) / normal.Y);
            return Vector3.Normalize(Vector3.Cross(alongTangent, acrossTangent));
        }

        /// <summary>The library stop reason for each way the plugin ends a session.</summary>
        internal static MovementStopReason StopReasonFor(MovementEndPath path)
        {
            switch (path)
            {
                case MovementEndPath.SpecialInteract:
                    return MovementStopReason.Interrupted;
                case MovementEndPath.PlayerDied:
                    return MovementStopReason.PlayerDied;
                case MovementEndPath.RoundReset:
                case MovementEndPath.Disconnect:
                    return MovementStopReason.RoundUnloaded;
                default:
                    return MovementStopReason.Requested;
            }
        }

        /// <summary>
        /// Whether the library blends the body from the session's last pose into the live pose on a stop
        /// with <paramref name="reason"/> (with its Smooth Blending entry on).
        /// </summary>
        internal static bool LibraryBlendsExit(MovementStopReason reason, bool playerControlled)
        {
            switch (reason)
            {
                case MovementStopReason.Requested:
                case MovementStopReason.NaturalEnd:
                case MovementStopReason.PresenterFailure:
                    return true;
                case MovementStopReason.Interrupted:
                    return playerControlled;
                default:
                    return false;
            }
        }
    }
}
