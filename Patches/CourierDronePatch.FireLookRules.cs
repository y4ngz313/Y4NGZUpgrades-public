using System;

namespace Y4NGZUpgrades.Patches
{
    internal static partial class CourierDronePatch
    {
        /// <summary>
        /// #806: the Courier Drone's gun sockets, shot kick and hit jolt. No Unity calls and no reads of
        /// CourierDronePatch statics, so a plain .NET process can link this file alone.
        /// </summary>
        internal static class DroneFireLookRules
        {
            internal const string GunBarrelTipName = "Y4NGZ_GunBarrelTip";
            internal const string GrenadeMuzzleName = "Y4NGZ_GrenadeMuzzle";
            internal const string FlameMuzzleName = "Y4NGZ_FlameMuzzle";
            // The Animator moves BodyContainer (the visible body); GrenadeSpawnPoint rides it on the bore axis.
            internal const string BodyContainerName = "BodyContainer";
            internal const string BarrelParentName = "GrenadeSpawnPoint";

            // Prefab units along GrenadeSpawnPoint local +Z; the barrel mouth's vertex ring is 0.223 in front.
            internal const float GunBarrelTipForward = 0.22f;
            // The bundle builder's authored FlameMuzzleForwardOffset.
            internal const float FlameMuzzleForward = 0.27f;

            internal const float KickDistanceMeters = 0.05f;
            internal const float KickPitchDegrees = 4f;
            internal const float KickRiseSeconds = 0.03f;
            internal const float KickTotalSeconds = 0.2f;

            // #806: a hit shoves BodyContainer along the push direction and tips its top the same way; the
            // controller adds it to the kick in its single LateUpdate writer.
            internal const float HitJoltTiltDegrees = 12f;
            internal const float HitJoltRiseSeconds = 0.04f;

            /// <summary>The gun fires from the first of these the drone has.</summary>
            internal static readonly string[] GunSocketSearchOrder = { GunBarrelTipName, GrenadeMuzzleName };

            /// <summary>The first name in <see cref="GunSocketSearchOrder"/> that <paramref name="exists"/> accepts, else null.</summary>
            internal static string ResolveGunSocketName(Func<string, bool> exists)
            {
                if (exists == null)
                    return null;

                for (int i = 0; i < GunSocketSearchOrder.Length; i++)
                {
                    if (exists(GunSocketSearchOrder[i]))
                        return GunSocketSearchOrder[i];
                }

                return null;
            }

            /// <summary>
            /// Kick weight <paramref name="secondsSinceShot"/> after a shot: smooth 0 to 1 over
            /// KickRiseSeconds, smooth back to 0 at KickTotalSeconds; exactly 0 before the shot, from
            /// KickTotalSeconds on, and for NaN.
            /// </summary>
            internal static float KickEnvelope(float secondsSinceShot)
            {
                if (!(secondsSinceShot >= 0f) || secondsSinceShot >= KickTotalSeconds)
                    return 0f;
                if (secondsSinceShot < KickRiseSeconds)
                    return SmoothStep01(secondsSinceShot / KickRiseSeconds);

                return 1f - SmoothStep01((secondsSinceShot - KickRiseSeconds) / (KickTotalSeconds - KickRiseSeconds));
            }

            /// <summary>
            /// #806: hit jolt weight <paramref name="elapsed"/> seconds after a hit lasting
            /// <paramref name="duration"/>: smooth 0 to 1 over HitJoltRiseSeconds (at most half the
            /// duration), smooth back to 0 at <paramref name="duration"/>; exactly 0 outside [0, duration),
            /// and for NaN, a non-positive or an infinite duration.
            /// </summary>
            internal static float HitJoltEnvelope(float elapsed, float duration)
            {
                if (!(duration > 0f) || float.IsPositiveInfinity(duration) || !(elapsed >= 0f) || elapsed >= duration)
                    return 0f;

                float rise = Math.Min(HitJoltRiseSeconds, 0.5f * duration);
                if (elapsed < rise)
                    return SmoothStep01(elapsed / rise);

                return 1f - SmoothStep01((elapsed - rise) / (duration - rise));
            }

            private static float SmoothStep01(float t)
            {
                if (t <= 0f)
                    return 0f;
                if (t >= 1f)
                    return 1f;

                return t * t * (3f - 2f * t);
            }
        }
    }
}
