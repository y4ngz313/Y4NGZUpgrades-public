using System;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Pure base-sprint stamina composition rules (<c>D14</c>). Scales the player's un-bonused
    /// base sprint duration (<c>11 s * multiplier</c>, e.g. <c>1.25 -> 13.75 s</c>) without
    /// fighting or double-multiplying Late Game Upgrades <c>Bigger Lungs</c> (which transpiles
    /// <c>PlayerControllerB.LateUpdate</c> reads into <c>sprintTime + additiveSeconds</c>) or
    /// additive external field writes across lands, deaths, revives, and firing resets.
    /// </summary>
    internal static class BaseSprintStaminaRules
    {
        internal const float VanillaBaseSprintSeconds = 11f;
        internal const float VanillaSprintSeconds = VanillaBaseSprintSeconds;
        internal const float DefaultMultiplier = 1.0f;
        internal const float MinMultiplier = 0.5f;
        internal const float MaxMultiplier = 3.0f;
        internal const float MinSprintSeconds = 0.1f;
        private const float Epsilon = 0.0001f;

        internal static float ClampMultiplier(float raw)
        {
            if (float.IsNaN(raw) || float.IsInfinity(raw))
                return DefaultMultiplier;
            if (raw < MinMultiplier)
                return MinMultiplier;
            if (raw > MaxMultiplier)
                return MaxMultiplier;
            return raw;
        }

        internal static double ClampMultiplier(double raw)
        {
            if (double.IsNaN(raw) || double.IsInfinity(raw))
                return DefaultMultiplier;
            if (raw < MinMultiplier)
                return MinMultiplier;
            if (raw > MaxMultiplier)
                return MaxMultiplier;
            return raw;
        }

        internal static float EffectiveBaseSeconds(float multiplier)
        {
            return VanillaBaseSprintSeconds * ClampMultiplier(multiplier);
        }

        internal static float ReconcileSprintTime(
            ref bool initialized,
            ref float externalAdditive,
            ref float lastWritten,
            float currentSprintTime,
            float multiplier,
            bool reconcileExternalWrites = true)
        {
            float clampedMultiplier = ClampMultiplier(multiplier);

            if (!initialized)
            {
                initialized = true;
                if (reconcileExternalWrites
                    && currentSprintTime > 0f
                    && !float.IsNaN(currentSprintTime)
                    && !float.IsInfinity(currentSprintTime)
                    && Math.Abs(currentSprintTime - VanillaBaseSprintSeconds) > Epsilon)
                {
                    externalAdditive = currentSprintTime - VanillaBaseSprintSeconds;
                }
                else
                {
                    externalAdditive = 0f;
                }
            }
            else if (!float.IsNaN(currentSprintTime) && !float.IsInfinity(currentSprintTime))
            {
                float delta = currentSprintTime - lastWritten;
                if (Math.Abs(delta) > Epsilon)
                {
                    // A reset back to the unscaled prefab base (11 s) on respawn/revive/reset is a
                    // baseline restore, not a negative external debuff.
                    if (Math.Abs(currentSprintTime - VanillaBaseSprintSeconds) <= Epsilon)
                        externalAdditive = 0f;
                    else if (reconcileExternalWrites)
                        externalAdditive += delta;
                }
            }

            float composed = (VanillaBaseSprintSeconds * clampedMultiplier) + externalAdditive;
            if (composed < MinSprintSeconds)
                composed = MinSprintSeconds;

            lastWritten = composed;
            return composed;
        }

        internal static void Reset(
            ref bool initialized,
            ref float externalAdditive,
            ref float lastWritten,
            ref float playerSprintTime)
        {
            if (initialized)
                playerSprintTime = VanillaBaseSprintSeconds;

            initialized = false;
            externalAdditive = 0f;
            lastWritten = 0f;
        }

        internal static void Reset(
            ref bool initialized,
            ref float externalAdditive,
            ref float lastWritten)
        {
            initialized = false;
            externalAdditive = 0f;
            lastWritten = 0f;
        }

        /// <summary>
        /// Mirrors LGU <c>BiggerLungs.GetAdditionalStaminaTime(player.sprintTime)</c> to verify
        /// that scaling <c>player.sprintTime</c> composes additively (<c>11 * m + bonus</c>) and
        /// never multiplies <paramref name="biggerLungsAdditiveSeconds"/>.
        /// </summary>
        internal static float ComposeWithBiggerLungs(float playerSprintTime, float biggerLungsAdditiveSeconds)
        {
            float added = playerSprintTime + biggerLungsAdditiveSeconds;
            return added < playerSprintTime ? playerSprintTime : added;
        }
    }
}
