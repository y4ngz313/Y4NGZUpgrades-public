using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;

namespace Y4NGZUpgrades.Patches
{
    [HarmonyPatch]
    internal static class MergedUpgradePatches
    {
        private const int VanillaMaxHealth = 100;

        private sealed class AppliedBonuses
        {
            internal float MovementSpeed;
            // Snapshot the un-bonused value while no multiplier is applied so our own speed
            // floor cannot become part of the base.
            internal float BaseMovementSpeed;

            // F-GHOST-6 follow-up: the exact value we last assigned to movementSpeed. Anything
            // else the live field holds was written by someone outside this class - LGU's Sick
            // Beats adds and removes a flat boost from an Update postfix - and has to be carried
            // rather than overwritten. See LguEffectComposition.ReconcileBase.
            internal float LastMovementSpeed;

            internal PlayerControllerB Player;
            internal bool SprintInitialized;
            internal float ExternalSprintAdditive;
            internal float LastSprintTime;
        }

        // Keyed by playerClientId (stable across respawns and lobby joins) rather than
        // GetInstanceID, which changes whenever the player object is rebuilt and used to
        // leak an entry per lobby. Cleared wholesale on Disconnect.
        private static readonly Dictionary<ulong, AppliedBonuses> BonusesByPlayer =
            new Dictionary<ulong, AppliedBonuses>();

        // Named external movement bonuses compose without baking a temporary buff into base speed.
        private static readonly Dictionary<string, float> SpeedMultipliersBySource =
            new Dictionary<string, float>();

        /// <summary>
        /// Registers (or refreshes) a multiplicative movement-speed bonus for the local
        /// player under <paramref name="sourceId"/>. A multiplier of 1 or less clears it.
        /// </summary>
        internal static void SetSpeedMultiplier(string sourceId, float multiplier)
        {
            if (string.IsNullOrEmpty(sourceId))
                return;

            if (multiplier <= 1f)
            {
                SpeedMultipliersBySource.Remove(sourceId);
                return;
            }

            SpeedMultipliersBySource[sourceId] = multiplier;
        }

        /// <summary>Removes a previously registered movement-speed multiplier.</summary>
        internal static void ClearSpeedMultiplier(string sourceId)
        {
            if (string.IsNullOrEmpty(sourceId))
                return;

            SpeedMultipliersBySource.Remove(sourceId);
        }

        private static float GetExternalSpeedMultiplier()
        {
            if (SpeedMultipliersBySource.Count == 0)
                return 1f;

            float product = 1f;
            foreach (float multiplier in SpeedMultipliersBySource.Values)
                product *= multiplier;

            return product;
        }

        [HarmonyPatch(typeof(PlayerControllerB), "LateUpdate")]
        [HarmonyPrefix]
        private static void PlayerLateUpdatePrefix(PlayerControllerB __instance)
        {
            if (!LocalPlayerCheck.IsLocal(__instance))
                return;

            AppliedBonuses bonuses = GetBonuses(__instance);
            __instance.sprintTime = BaseSprintStaminaRules.ReconcileSprintTime(
                ref bonuses.SprintInitialized,
                ref bonuses.ExternalSprintAdditive,
                ref bonuses.LastSprintTime,
                __instance.sprintTime,
                Plugin.EffectiveBaseSprintStaminaMultiplier,
                reconcileExternalWrites: true);
        }

        [HarmonyPatch(typeof(PlayerControllerB), "LateUpdate")]
        [HarmonyPostfix]
        private static void PlayerLateUpdatePostfix(PlayerControllerB __instance)
        {
            if (!LocalPlayerCheck.IsLocal(__instance))
                return;

            AppliedBonuses bonuses = GetBonuses(__instance);
            ApplyStatBonuses(__instance, bonuses);
        }

        /// <summary>
        /// Resolves the base of a stat an external provider writes additively while we hold a
        /// bonus. Comparing against our own last write is what tells the two apart; see
        /// <see cref="LguEffectComposition.ReconcileBase"/> for why the snapshot rule alone both
        /// erases the foreign boost and latches it permanently.
        /// </summary>
        private static float ResolveBase(
            ref float storedBase, float lastWritten, float currentValue, float appliedBonus)
        {
            storedBase = LguEffectComposition.ReconcileBase(
                storedBase, lastWritten, currentValue, appliedBonus,
                reconcileExternalWrites: LguEffectCompatibility.Present);
            return storedBase;
        }

        private static void ApplyStatBonuses(PlayerControllerB player, AppliedBonuses bonuses)
        {
            float baseMovementSpeed = ResolveBase(
                ref bonuses.BaseMovementSpeed, bonuses.LastMovementSpeed, player.movementSpeed, bonuses.MovementSpeed);
            float nextMovementSpeedBonus =
                Mathf.Max(0f, baseMovementSpeed) * (GetExternalSpeedMultiplier() - 1f);

            float movementSpeed = Mathf.Max(0.1f, baseMovementSpeed + nextMovementSpeedBonus);
            player.movementSpeed = movementSpeed;
            bonuses.LastMovementSpeed = movementSpeed;
            bonuses.MovementSpeed = nextMovementSpeedBonus;
        }

        internal static int GetMaxHealth()
        {
            return VanillaMaxHealth;
        }

        /// <summary>
        /// Vanilla's health ceiling, raised by LGU Stimpack when its live rank is synchronized.
        /// Shield capacity and the ability inspector read this without owning the health cap.
        /// </summary>
        internal static int GetEffectiveMaxHealth()
        {
            int nativeMax = GetMaxHealth();
            return LguEffectCompatibility.TryComposeMaxHealth(nativeMax, out int composed)
                ? composed
                : nativeMax;
        }

        private static AppliedBonuses GetBonuses(PlayerControllerB player)
        {
            ulong key = player.playerClientId;
            if (!BonusesByPlayer.TryGetValue(key, out AppliedBonuses bonuses))
            {
                bonuses = new AppliedBonuses();
                BonusesByPlayer[key] = bonuses;
            }

            bonuses.Player = player;
            return bonuses;
        }

        /// <summary>
        /// Per-player bonus snapshots describe one lobby's player objects only, and any
        /// external speed multiplier belongs to a run that just ended. Drop both so a
        /// re-join starts from vanilla stats.
        /// </summary>
        internal static void OnRunReset()
        {
            foreach (AppliedBonuses bonuses in BonusesByPlayer.Values)
            {
                if (bonuses.Player != null)
                {
                    BaseSprintStaminaRules.Reset(
                        ref bonuses.SprintInitialized,
                        ref bonuses.ExternalSprintAdditive,
                        ref bonuses.LastSprintTime,
                        ref bonuses.Player.sprintTime);
                }
                else
                {
                    BaseSprintStaminaRules.Reset(
                        ref bonuses.SprintInitialized,
                        ref bonuses.ExternalSprintAdditive,
                        ref bonuses.LastSprintTime);
                }
            }
        }

        internal static void OnDisconnected()
        {
            foreach (AppliedBonuses bonuses in BonusesByPlayer.Values)
            {
                if (bonuses.Player != null && bonuses.SprintInitialized)
                {
                    bonuses.Player.sprintTime = Mathf.Max(
                        BaseSprintStaminaRules.MinSprintSeconds,
                        BaseSprintStaminaRules.VanillaBaseSprintSeconds + bonuses.ExternalSprintAdditive);
                }
            }

            BonusesByPlayer.Clear();
            SpeedMultipliersBySource.Clear();
        }
    }
}
