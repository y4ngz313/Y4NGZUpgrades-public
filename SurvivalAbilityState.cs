using System;

namespace Y4NGZUpgrades
{
    // Unity-free rules shared by runtime and behavioral checks.
    internal sealed class NineLivesState
    {
        internal const float RechargeSeconds = 15f;
        internal const float ProtectionSeconds = 4f;
        internal int Shield { get; private set; }
        internal bool SaveUsed { get; private set; }
        internal float RechargeAt { get; private set; }
        internal float ProtectedUntil { get; private set; }
        internal bool IsProtected(float now) => now < ProtectedUntil;

        internal void Reset(float now)
        {
            Shield = 0;
            SaveUsed = false;
            ProtectedUntil = 0f;
            RechargeAt = now + RechargeSeconds;
        }

        internal void ClearLife(float now)
        {
            Shield = 0;
            ProtectedUntil = 0f;
            RechargeAt = now + RechargeSeconds;
        }

        internal bool Tick(float now, int capacity)
        {
            capacity = Math.Max(0, capacity);
            Shield = Math.Min(Shield, capacity);
            if (now < RechargeAt || Shield >= capacity) return false;
            Shield = capacity;
            return capacity > 0;
        }

        internal int Absorb(int damage, float now)
        {
            if (damage <= 0) return damage;
            if (IsProtected(now)) return 0;
            RechargeAt = now + RechargeSeconds;
            int absorbed = Math.Min(Shield, damage);
            Shield -= absorbed;
            return damage - absorbed;
        }

        internal bool PreventDeath(float now, bool hasSave, bool eligible)
        {
            if (!eligible) return false;
            if (IsProtected(now)) return true;
            if (!hasSave || SaveUsed) return false;
            SaveUsed = true;
            Shield = 0;
            ProtectedUntil = now + ProtectionSeconds;
            RechargeAt = now + RechargeSeconds;
            return true;
        }
    }

    internal sealed class IsolationState
    {
        internal const float TeammateRadius = 10f;
        internal const float HomewardConeDegrees = 60f;
        internal const float HomewardSpeedBonus = 0.10f;
        private const double MinHomewardSpeed = 0.1;
        private const double MinHomeDistance = 0.5;
        // Float velocities make an exact 60-degree heading land a hair either side of cos(60).
        private const double ConeTolerance = 1e-6;
        private static readonly double HomewardConeCos = Math.Cos(HomewardConeDegrees * Math.PI / 180.0);
        internal bool Active { get; private set; }

        internal void Reset()
        {
            Active = false;
        }

        // A living same-side teammate at or within TeammateRadius ends isolation; no arming delay.
        internal void Tick(bool eligible, float nearestLivingTeammate)
        {
            Active = eligible && nearestLivingTeammate > TeammateRadius;
        }

        // roundInactive is true while in orbit or the ship is leaving.
        internal static bool IsEligible(int tier, bool controlled, bool dead, bool inHangarShipRoom, bool roundInactive) =>
            tier > 0 && controlled && !dead && !inHangarShipRoom && !roundInactive;

        // A teammate on the other side of the facility doors never counts as nearby.
        internal static float SameSideDistance(float distance, bool selfInside, bool teammateInside) =>
            selfInside == teammateInside ? distance : float.PositiveInfinity;

        internal static bool IsHeadingHome(float velocityX, float velocityZ, float toHomeX, float toHomeZ)
        {
            double speed = Math.Sqrt((double)velocityX * velocityX + (double)velocityZ * velocityZ);
            double distance = Math.Sqrt((double)toHomeX * toHomeX + (double)toHomeZ * toHomeZ);
            if (speed < MinHomewardSpeed || distance < MinHomeDistance)
                return false;
            double cos = ((double)velocityX * toHomeX + (double)velocityZ * toHomeZ) / (speed * distance);
            return cos >= HomewardConeCos - ConeTolerance;
        }
    }

    internal static class BuddySystemRules
    {
        internal const int OutlineTier = 2;

        internal static bool ShouldOutlineTeammate(int buddyTier, float distance, float range, bool inLineOfSight) =>
            buddyTier >= OutlineTier && distance <= range && !inLineOfSight;
    }

    internal static class SurvivalAbilityRules
    {
        internal static float StaminaRecoveryBonus(int tier) => tier <= 0 ? 0f : tier >= 3 ? 0.5f : 0.25f;
        internal static float IsolatedDamageReduction(int tier, bool active) => active && tier >= 2 ? 0.15f : 0f;

        // Damage reductions never stack: the largest source applies.
        internal static float LargestDamageReduction(float a, float b, float c, float d) =>
            Math.Max(0f, Math.Min(1f, Math.Max(Math.Max(a, b), Math.Max(c, d))));

        // Mitigates in fractions of a point and carries the remainder into the next hit, so a
        // small percentage pays out exactly over time instead of rounding to nothing.
        internal static int ApplyDamageReduction(int damage, float reduction, ref float carry)
        {
            if (damage <= 0 || reduction <= 0f)
                return damage;
            float mitigation = damage * reduction + carry;
            int whole = (int)Math.Floor(mitigation);
            if (whole > damage)
                whole = damage;
            carry = Math.Max(0f, Math.Min(1f, mitigation - whole));
            return Math.Max(0, damage - whole);
        }
    }
}
