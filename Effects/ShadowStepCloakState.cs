using System;

namespace Y4NGZUpgrades.Effects
{
    // Unity-free Shadow Step rules shared by the runtime patch and verification/SurvivalChecks:
    // one rank, one six-second cloak per round, no cooldown. Sprinting never ends the cloak; only
    // expiry, an attack (Break) or a new round (ResetRound) does.
    internal sealed class ShadowStepCloakState
    {
        internal const float CloakSeconds = 6f;

        // The wire still carries a tier byte; peers from the three-rank build may send 2-3, which
        // apply as rank 1 instead of being dropped.
        internal const byte MaxSyncedTier = 1;

        internal static byte ClampSyncedTier(int tier) => tier <= 0 ? (byte)0 : MaxSyncedTier;

        internal bool IsCloaked { get; private set; }
        internal bool UsedThisRound { get; private set; }
        internal float EndTime { get; private set; }

        internal float Remaining(float now) => IsCloaked ? Math.Max(0f, EndTime - now) : 0f;

        internal bool TryActivate(int tier, float now)
        {
            if (tier < 1 || IsCloaked || UsedThisRound)
                return false;

            IsCloaked = true;
            UsedThisRound = true;
            EndTime = now + CloakSeconds;
            return true;
        }

        /// <summary>True exactly once, on the frame the cloak runs out.</summary>
        internal bool Tick(float now)
        {
            if (!IsCloaked || now < EndTime)
                return false;

            IsCloaked = false;
            return true;
        }

        /// <summary>Ends an active cloak early. The round's single use stays spent.</summary>
        internal bool Break()
        {
            if (!IsCloaked)
                return false;

            IsCloaked = false;
            return true;
        }

        internal void ResetRound()
        {
            UsedThisRound = false;
            IsCloaked = false;
            EndTime = 0f;
        }
    }
}
