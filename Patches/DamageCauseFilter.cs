using GameNetcodeStuff;
using HarmonyLib;
using Y4NGZUpgrades.Upgrades;
using UnityEngine;
using UnityEngine.UI;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// Shared classification of CauseOfDeath values, so every consumer layers on one
    /// hand-maintained list instead of carrying its own.
    /// </summary>
    internal static class DamageCauseFilter
    {
        /// <summary>
        /// The narrow "a creature just hit me in melee" set: anything wider risks treating a
        /// hit no enemy dealt as a creature's.
        /// </summary>
        internal static bool IsEnemyMeleeCause(CauseOfDeath cause)
        {
            switch (cause)
            {
                case CauseOfDeath.Mauling:
                case CauseOfDeath.Bludgeoning:
                case CauseOfDeath.Strangulation:
                case CauseOfDeath.Stabbing:
                case CauseOfDeath.Crushing:
                case CauseOfDeath.Suffocation:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Which vanilla entry point is about to kill the player.</summary>
        internal enum LethalHitPath
        {
            /// <summary>Fatal numeric damage through <c>PlayerControllerB.DamagePlayer</c>.</summary>
            NumericDamage,
            /// <summary>A direct <c>PlayerControllerB.KillPlayer</c> call.</summary>
            InstantKill,
        }

        /// <summary>
        /// Nine Lives' death-save eligibility, the single rule for both lethal paths:
        /// <list type="bullet">
        /// <item>Abandoned and Drowning: never saved.</item>
        /// <item>Gravity and Inertia: saved only on <see cref="LethalHitPath.NumericDamage"/> (lethal
        /// fall, jetpack impact or cruiser crash damage); a direct KillPlayer with either cause is a
        /// pit, out-of-world or cruiser kill and stays fatal.</item>
        /// <item>The melee set (<see cref="IsEnemyMeleeCause"/>) plus Gunshots, Electrocution,
        /// Kicking, Burning, Blast, Fan, Snipping, Unknown and Scratching: saved on both paths.</item>
        /// <item>Any other value (only out-of-range or modded enum values remain): saved only when
        /// <paramref name="deathAnimation"/> is 1, the scripted grab kills.</item>
        /// </list>
        /// Every excluded cause returns before the fallback, so the fallback never accepts one.
        /// </summary>
        internal static bool IsDeathSaveCause(CauseOfDeath cause, int deathAnimation, LethalHitPath path)
        {
            switch (cause)
            {
                case CauseOfDeath.Abandoned:
                case CauseOfDeath.Drowning:
                    return false;
                case CauseOfDeath.Gravity:
                case CauseOfDeath.Inertia:
                    return path == LethalHitPath.NumericDamage;
                case CauseOfDeath.Gunshots:
                case CauseOfDeath.Electrocution:
                case CauseOfDeath.Kicking:
                case CauseOfDeath.Burning:
                case CauseOfDeath.Blast:
                case CauseOfDeath.Fan:        // industrial fan trap
                case CauseOfDeath.Snipping:   // shears / barber
                case CauseOfDeath.Unknown:    // Ghost Girl and most modded instant kills
                case CauseOfDeath.Scratching: // Puma
                    return true;
            }

            if (IsEnemyMeleeCause(cause))
                return true;

            return deathAnimation == 1;
        }
    }

}
