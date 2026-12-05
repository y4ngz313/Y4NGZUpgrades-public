using System;
using System.Globalization;

namespace Y4NGZUpgrades.Patches
{
    internal static partial class CourierDronePatch
    {
        /// <summary>
        /// Correction, follow, stall and travel-pitch rules plus per-round movement counters.
        /// Distances are metres and times are seconds; no Unity calls or CourierDronePatch static reads.
        /// </summary>
        internal static class DroneMovementRules
        {
            /// <summary>Largest visible root correction in one frame, in metres.</summary>
            internal const float VisibleStepMaxMeters = 0.5f;

            /// <summary>Ignore a same-side, same-level State gap of at most this many horizontal metres.</summary>
            internal const float StateIgnoreMeters = 0.5f;

            /// <summary>Real-ground distance in metres from the retained correction destination that counts as arrived before the deadline.</summary>
            internal const float CorrectionArrivedMeters = 0.05f;

            /// <summary>Fly clear-line State corrections up to this many horizontal metres; hide larger ones.</summary>
            internal const float FlyMaxMeters = 12f;

            /// <summary>A vertical gap over this many metres is another level and relocates hidden.</summary>
            internal const float LevelHeightMeters = 1.5f;

            /// <summary>
            /// Correction speed in metres per second straight to the retained host point;
            /// ordinary follow does not steer while the correction runs.
            /// </summary>
            internal const float CorrectionSpeed = 4f;

            /// <summary>Extra seconds allowed beyond a correction's travel time before deadline completion.</summary>
            internal const float CorrectionSlackSeconds = 1f;

            /// <summary>Seconds a relocation keeps the drone hidden, matching an entrance crossing.</summary>
            internal const float HiddenRelocateSeconds = 0.16f;

            /// <summary>State correction decisions from gaps measured in metres.</summary>
            internal enum CorrectionAction
            {
                /// <summary>Retain the current position for an invalid or sufficiently small gap.</summary>
                Ignore = 0,
                /// <summary>Fly a clear, same-side, same-level correction within FlyMaxMeters.</summary>
                Fly = 1,
                /// <summary>Hide while relocating across a blocked line, large gap, side or level.</summary>
                HiddenRelocate = 2
            }

            /// <summary>
            /// Non-finite metre gaps are ignored; side changes or vertical gaps over LevelHeightMeters
            /// relocate hidden. Ignore horizontal gaps through StateIgnoreMeters, fly clear lines through
            /// FlyMaxMeters, and relocate hidden otherwise.
            /// </summary>
            internal static CorrectionAction ClassifyCorrection(float horizontalGap, float verticalGap, bool sideChanged, bool lineClear)
            {
                if (!IsFinite(horizontalGap) || !IsFinite(verticalGap))
                    return CorrectionAction.Ignore;
                if (sideChanged || Math.Abs(verticalGap) > LevelHeightMeters)
                    return CorrectionAction.HiddenRelocate;
                if (horizontalGap <= StateIgnoreMeters)
                    return CorrectionAction.Ignore;

                return horizontalGap <= FlyMaxMeters && lineClear ? CorrectionAction.Fly : CorrectionAction.HiddenRelocate;
            }

            /// <summary>
            /// Allowed seconds are the gap in metres clamped to [0, FlyMaxMeters], divided by
            /// CorrectionSpeed, plus CorrectionSlackSeconds. Non-finite gaps receive only the slack.
            /// </summary>
            internal static float CorrectionDeadlineSeconds(float gap)
            {
                if (!IsFinite(gap))
                    return CorrectionSlackSeconds;

                return Math.Min(Math.Max(gap, 0f), FlyMaxMeters) / CorrectionSpeed + CorrectionSlackSeconds;
            }

            /// <summary>
            /// Correction metres this frame are capped by the remaining metres, CorrectionSpeed times
            /// deltaTime in seconds, and VisibleStepMaxMeters. Non-positive or non-finite inputs return zero.
            /// </summary>
            internal static float CorrectionStepMeters(float remaining, float deltaTime)
            {
                if (!(remaining > 0f) || !IsFinite(remaining) || !(deltaTime > 0f) || !IsFinite(deltaTime))
                    return 0f;

                return Math.Min(remaining, Math.Min(CorrectionSpeed * deltaTime, VisibleStepMaxMeters));
            }

            /// <summary>Per-frame correction decisions from the real remaining distance in metres.</summary>
            internal enum CorrectionFrameAction
            {
                /// <summary>Move toward the retained destination by the returned step in metres.</summary>
                Step = 0,
                /// <summary>Make a clear final move within CorrectionArrivedMeters, or at most VisibleStepMaxMeters at the deadline.</summary>
                Arrived = 1,
                /// <summary>Finish by hidden relocation after an invalid gap or time, or an expired correction.</summary>
                FinishHidden = 2
            }

            /// <summary>
            /// remainingMeters is measured from the real ground to the retained host destination,
            /// never from a drained offset. now, deadline and deltaTime are seconds. Non-finite remaining
            /// distance or absolute times finish hidden. Arrival requires finalMoveClear: before the deadline,
            /// arrive within CorrectionArrivedMeters or hold with a zero-metre Step when blocked; at or after
            /// it, arrive with a clear final write of at most VisibleStepMaxMeters or finish hidden.
            /// Only Step returns correction metres, with invalid deltaTime producing a zero-metre Step.
            /// </summary>
            internal static CorrectionFrameAction NextCorrectionFrame(float remainingMeters, float now, float deadline, float deltaTime, bool finalMoveClear, out float stepMeters)
            {
                stepMeters = 0f;
                if (!IsFinite(remainingMeters) || !IsFinite(now) || !IsFinite(deadline))
                    return CorrectionFrameAction.FinishHidden;
                if (remainingMeters <= CorrectionArrivedMeters)
                {
                    if (finalMoveClear)
                        return CorrectionFrameAction.Arrived;
                    return now >= deadline ? CorrectionFrameAction.FinishHidden : CorrectionFrameAction.Step;
                }
                if (now >= deadline)
                    return remainingMeters <= VisibleStepMaxMeters && finalMoveClear ? CorrectionFrameAction.Arrived : CorrectionFrameAction.FinishHidden;

                stepMeters = CorrectionStepMeters(remainingMeters, deltaTime);
                return CorrectionFrameAction.Step;
            }

            /// <summary>Unitless hidden-relocation request outcomes based on visual and placement ownership.</summary>
            internal enum RelocationRequestOutcome
            {
                /// <summary>Start hidden placement because no relocation or rescue currently owns it.</summary>
                Start = 0,
                /// <summary>Update the destination of the relocation or rescue that already owns placement.</summary>
                Retarget = 1,
                /// <summary>Refuse placement because no drone visual exists.</summary>
                Refused = 2
            }

            /// <summary>
            /// visualExists requires a drone visual. placementRunning means a hidden relocation or
            /// entrance crossing owns placement; rescueRunning means a stuck rescue owns it. With these
            /// unitless flags, a missing visual refuses; an existing placement owner retargets; otherwise start.
            /// </summary>
            internal static RelocationRequestOutcome ClassifyRelocationRequest(bool visualExists, bool placementRunning, bool rescueRunning)
            {
                if (!visualExists)
                    return RelocationRequestOutcome.Refused;

                return placementRunning || rescueRunning ? RelocationRequestOutcome.Retarget : RelocationRequestOutcome.Start;
            }

            /// <summary>Route-segment timer-end decisions from remaining flight and horizontal distances in metres.</summary>
            internal enum SegmentEndAction
            {
                /// <summary>Place the root on the destination within VisibleStepMaxMeters.</summary>
                Place = 0,
                /// <summary>Accept horizontal arrival within the end tolerance in metres, leaving raised hover unchanged.</summary>
                Arrived = 1,
                /// <summary>Report an unfinished or non-finite metre gap as blocked so the caller retries or rescues.</summary>
                Blocked = 2
            }

            /// <summary>
            /// finalMoveMeters is the 3D root-to-destination flight gap; horizontalGapMeters is the
            /// XZ gap, and endToleranceMeters is the route's horizontal arrival tolerance, all in metres.
            /// Non-finite inputs block. Place within VisibleStepMaxMeters; otherwise accept horizontal
            /// arrival within the end tolerance without moving the root, or report the segment blocked.
            /// </summary>
            internal static SegmentEndAction ClassifySegmentEnd(float finalMoveMeters, float horizontalGapMeters, float endToleranceMeters)
            {
                if (!IsFinite(finalMoveMeters) || !IsFinite(horizontalGapMeters) || !IsFinite(endToleranceMeters))
                    return SegmentEndAction.Blocked;
                if (finalMoveMeters <= VisibleStepMaxMeters)
                    return SegmentEndAction.Place;

                return horizontalGapMeters <= endToleranceMeters ? SegmentEndAction.Arrived : SegmentEndAction.Blocked;
            }

            /// <summary>3D target distance in metres above which far follow warps or holds the host's State.</summary>
            internal const float FollowWarpDistanceMeters = 28f;

            /// <summary>3D distance in metres from the last sent ground above which the host resends State in follow.</summary>
            internal const float HostStateResendMeters = FollowWarpDistanceMeters;

            /// <summary>Follow decisions when comparing target and warp distances in metres.</summary>
            internal enum FarFollowAction
            {
                /// <summary>Follow normally within the warp distance or with non-finite distance inputs.</summary>
                Follow = 0,
                /// <summary>Relocate hidden to the far target on the host or a client not held by State.</summary>
                Warp = 1,
                /// <summary>Hold the host's State position when a held client's own target is too far away.</summary>
                HoldAtHostState = 2
            }

            /// <summary>
            /// Follow within warpDistance metres or for non-finite distances. Beyond it, a host or an
            /// unheld client warps; a client held by the host's State stays at that State instead of chasing.
            /// </summary>
            internal static FarFollowAction ClassifyFarFollow(float distanceToTarget, float warpDistance, bool isHost, bool heldByHostState)
            {
                if (!IsFinite(distanceToTarget) || !IsFinite(warpDistance) || distanceToTarget <= warpDistance)
                    return FarFollowAction.Follow;

                return isHost || !heldByHostState ? FarFollowAction.Warp : FarFollowAction.HoldAtHostState;
            }

            /// <summary>
            /// Metres the follow target must move, as this peer sees it, after the hold begins
            /// before the hold releases as evidence that this peer's target view is live.
            /// </summary>
            internal const float HoldReleaseTargetMovedMeters = 2f;

            /// <summary>
            /// A held follow State stays active while targetMovedSinceHoldMeters is finite and below
            /// HoldReleaseTargetMovedMeters, only for a remote target outside an entrance approach.
            /// Movement is measured in metres from the hold's target anchor; elapsed time never releases it.
            /// </summary>
            internal static bool IsHostStateHoldActive(bool held, float targetMovedSinceHoldMeters, bool targetIsLocal, bool entranceApproach)
            {
                return held && !targetIsLocal && !entranceApproach && IsFinite(targetMovedSinceHoldMeters)
                    && targetMovedSinceHoldMeters < HoldReleaseTargetMovedMeters;
            }

            /// <summary>
            /// metersFromLastSentGround is the 3D distance in metres from the host drone's current
            /// ground to the ground in its last sent State. Resend only for a finite distance strictly above
            /// HostStateResendMeters after a previous send; normal sends cover the first State.
            /// </summary>
            internal static bool ShouldHostResendState(bool hasSentState, float metersFromLastSentGround)
            {
                return hasSentState && IsFinite(metersFromLastSentGround) && metersFromLastSentGround > HostStateResendMeters;
            }

            /// <summary>
            /// Send State only on the host in idle or guard follow, outside ApplyCommand and with
            /// no hidden relocation, entrance crossing or stuck rescue owning placement. The finite 3D
            /// distance in metres from the last sent ground must exceed HostStateResendMeters.
            /// </summary>
            internal static bool ShouldSendFollowLeaveState(bool isHost, bool followMode, bool placementBusy, bool applyingCommand, bool hasSentState, float metersFromLastSentGround)
            {
                return isHost && followMode && !placementBusy && !applyingCommand
                    && ShouldHostResendState(hasSentState, metersFromLastSentGround);
            }

            /// <summary>
            /// Requested pose-follow metres per frame are Min(remaining, gapAtReceipt * deltaTime / poseInterval),
            /// using metre gaps and second times. The runtime caps root steps at VisibleStepMaxMeters (0.5 m);
            /// a gap requiring more than that per frame takes longer than one pose interval.
            /// Non-positive or non-finite gaps or deltaTime return zero; a non-positive or non-finite interval
            /// returns all remaining metres.
            /// </summary>
            internal static float PoseFollowStepMeters(float remaining, float gapAtReceipt, float deltaTime, float poseInterval)
            {
                if (!(remaining > 0f) || !IsFinite(remaining) || !(gapAtReceipt > 0f) || !IsFinite(gapAtReceipt)
                    || !(deltaTime > 0f) || !IsFinite(deltaTime))
                    return 0f;
                if (!(poseInterval > 0f) || !IsFinite(poseInterval))
                    return remaining;

                return Math.Min(remaining, gapAtReceipt * deltaTime / poseInterval);
            }

            /// <summary>A stall window either credits metre progress or escalates rescue.</summary>
            internal enum StuckWindowVerdict
            {
                /// <summary>The window met its required progress in metres.</summary>
                Credit = 0,
                /// <summary>The window did not meet its required progress in metres.</summary>
                Escalate = 1
            }

            /// <summary>
            /// Credit straight-line progress of at least minProgress metres, or path progress of that
            /// amount only when no sidestep ran in the window. NaN progress counts as zero metres.
            /// </summary>
            internal static StuckWindowVerdict JudgeStuckWindow(float straightProgress, float pathProgress, bool sidestepInWindow, float minProgress)
            {
                if (float.IsNaN(straightProgress))
                    straightProgress = 0f;
                if (float.IsNaN(pathProgress))
                    pathProgress = 0f;

                return straightProgress >= minProgress || (!sidestepInWindow && pathProgress >= minProgress)
                    ? StuckWindowVerdict.Credit : StuckWindowVerdict.Escalate;
            }

            /// <summary>Minimum failure-streak seconds before the failure-count branch can start a rescue.</summary>
            internal const float PathFailureMinStreakSeconds = 1f;

            /// <summary>
            /// Rescue only with a positive failure count and no level change underway, once the streak
            /// reaches rescueSeconds or reaches PathFailureMinStreakSeconds with at least rescueCount failures.
            /// </summary>
            internal static bool ShouldStartPathFailureRescue(int failureCount, float streakSeconds, bool levelChangeUnderway, int rescueCount, float rescueSeconds)
            {
                return failureCount > 0 && !levelChangeUnderway
                    && (streakSeconds >= rescueSeconds || (failureCount >= rescueCount && streakSeconds >= PathFailureMinStreakSeconds));
            }

            /// <summary>Spacing in metres between level-transfer back-off spots in each direction.</summary>
            internal const float LevelBackoffStepMeters = 0.6f;

            /// <summary>Maximum level-transfer back-off distance in metres from the blocked climb.</summary>
            internal const float LevelBackoffMaxMeters = 3.6f;

            /// <summary>Maximum direction count: away from the waypoint, then away from the climb hit.</summary>
            internal const int LevelBackoffDirections = 2;

            /// <summary>Maximum cast count per back-off search, including the transfer's blocked climb.</summary>
            internal const int LevelBackoffMaxCasts = 15;

            /// <summary>Maximum seconds spent steering toward the chosen level-transfer back-off spot.</summary>
            internal const float LevelBackoffSteerSeconds = 1.5f;

            /// <summary>
            /// Back-off spot count per direction is Floor(maxMeters / stepMeters + 1e-4), with distances
            /// in metres; non-positive inputs give zero spots.
            /// </summary>
            internal static int BackoffSpotsPerDirection(float stepMeters, float maxMeters)
            {
                if (!(stepMeters > 0f) || !(maxMeters > 0f))
                    return 0;

                return (int)Math.Floor(maxMeters / stepMeters + 1e-4);
            }

            /// <summary>Cast count is one blocked climb plus one sideways sweep and all spots per direction.</summary>
            internal static int BackoffCastBudget(int directions, int spotsPerDirection)
            {
                return 1 + directions * (1 + spotsPerDirection);
            }

            /// <summary>Maximum travel nose pitch magnitude in degrees.</summary>
            internal const float MaxTravelPitchDegrees = 25f;

            /// <summary>Climb angles smaller than this many degrees keep level travel pitch.</summary>
            internal const float TravelPitchDeadZoneDegrees = 3f;

            /// <summary>Step components at or below this many metres count as no travel.</summary>
            private const float TravelStepEpsilonMeters = 1e-5f;

            /// <summary>
            /// Unity Euler-X degrees are minus Atan2(vertical, horizontal) for metre step components,
            /// with horizontal the non-negative XZ length. Apply the pitch dead zone and clamp to the maximum;
            /// zero or non-finite steps return zero. Climbing is negative pitch (nose up).
            /// </summary>
            internal static float TravelPitchDegrees(float horizontal, float vertical)
            {
                if (!IsFinite(horizontal) || !IsFinite(vertical)
                    || (horizontal <= TravelStepEpsilonMeters && Math.Abs(vertical) <= TravelStepEpsilonMeters))
                    return 0f;

                float pitch = (float)(-Math.Atan2(vertical, horizontal) * (180.0 / Math.PI));
                if (Math.Abs(pitch) < TravelPitchDeadZoneDegrees)
                    return 0f;

                return Math.Max(-MaxTravelPitchDegrees, Math.Min(MaxTravelPitchDegrees, pitch));
            }

            /// <summary>Mutable per-round metre and event counters; assigning default resets every field.</summary>
            internal struct MovementCounters
            {
                /// <summary>Largest recorded finite, non-negative visible correction, in metres.</summary>
                public float LargestVisibleCorrectionMeters;
                /// <summary>Number of hidden relocations placed this round.</summary>
                public int HiddenRelocations;
                /// <summary>Number of stuck rescues placed this round.</summary>
                public int StuckRescues;
                /// <summary>Number of valid States accepted by this client this round, counted once per received State.</summary>
                public int StatesReceived;
                /// <summary>Number of State corrections classified as flown this round.</summary>
                public int StatesFlown;
                /// <summary>Number of State corrections classified as ignored this round.</summary>
                public int StatesIgnored;
                /// <summary>Number of State corrections classified as hidden this round.</summary>
                public int StatesHidden;

                /// <summary>Retain the largest correction in metres; ignore negative or non-finite values.</summary>
                public void RecordVisibleCorrection(float meters)
                {
                    if (IsFinite(meters) && meters >= 0f && meters > LargestVisibleCorrectionMeters)
                        LargestVisibleCorrectionMeters = meters;
                }

                /// <summary>Count one hidden relocation without changing other round counters.</summary>
                public void RecordHiddenRelocation()
                {
                    HiddenRelocations++;
                }

                /// <summary>Count one stuck rescue without changing other round counters.</summary>
                public void RecordStuckRescue()
                {
                    StuckRescues++;
                }

                /// <summary>Count one valid received State without changing correction-kind counters.</summary>
                public void RecordStateReceived()
                {
                    StatesReceived++;
                }

                /// <summary>Count one correction of the given kind without incrementing StatesReceived.</summary>
                public void RecordStateCorrection(CorrectionAction a)
                {
                    switch (a)
                    {
                        case CorrectionAction.Fly:
                            StatesFlown++;
                            break;
                        case CorrectionAction.Ignore:
                            StatesIgnored++;
                            break;
                        case CorrectionAction.HiddenRelocate:
                            StatesHidden++;
                            break;
                    }
                }

                /// <summary>True only when the metre maximum and all event counts are zero.</summary>
                public bool IsEmpty => LargestVisibleCorrectionMeters == 0f && HiddenRelocations == 0 && StuckRescues == 0
                    && StatesReceived == 0 && StatesFlown == 0 && StatesIgnored == 0 && StatesHidden == 0;

                /// <summary>The per-round diagnostic line, with a two-decimal metre maximum and invariant counts.</summary>
                public string FormatLine()
                {
                    return string.Format(CultureInfo.InvariantCulture,
                        "[Y4NGZ.Drone] round movement: largest visible correction {0:F2} m, hidden relocations {1}, stuck rescues {2}, State received {3}, corrections flown {4}, ignored {5}, hidden {6}",
                        LargestVisibleCorrectionMeters, HiddenRelocations, StuckRescues, StatesReceived, StatesFlown, StatesIgnored, StatesHidden);
                }
            }

            /// <summary>True for a finite numeric input, regardless of whether its units are metres or seconds.</summary>
            private static bool IsFinite(float value)
            {
                return !float.IsNaN(value) && !float.IsInfinity(value);
            }
        }
    }
}
