using System;
using System.Collections;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;
using Y4NGZUpgrades.Effects;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    [HarmonyPatch]
    internal static class NineLivesPatch
    {
        internal static readonly NineLivesState State = new NineLivesState();

        private static bool _initialized;
        private static bool IsLocal(PlayerControllerB player) => player != null && player.IsOwner
            && player == GameNetworkManager.Instance?.localPlayerController;

        private static void Initialize()
        {
            if (_initialized) return;
            State.Reset(Time.time);
            _initialized = true;
        }

        // Run after Foreman and terrain reductions. Absorption changes the argument to zero
        // before skipping vanilla, so other postfixes see an absorbed hit.
        // Vanilla DamagePlayer(0) is NOT harmless: it clamps health to 100 and plays hurt effects.
        [HarmonyPatch(typeof(PlayerControllerB), "DamagePlayer")]
        [HarmonyPrefix, HarmonyPriority(Priority.Last)]
        private static bool BeforeDamage(PlayerControllerB __instance, ref int damageNumber,
            CauseOfDeath causeOfDeath, int deathAnimation)
        {
            if (!IsLocal(__instance) || __instance.isPlayerDead || !__instance.AllowPlayerDeath()) return true;
            if (!NineLivesUpgrade.IsUnlocked() || damageNumber <= 0) return true;
            Initialize();
            int before = State.Shield;
            damageNumber = State.Absorb(damageNumber, Time.time);
            if (before > 0 && State.Shield == 0) NineLivesPresentation.OnShieldBroken();
            if (damageNumber <= 0) return false;

            // Handle actual fatal damage before vanilla's undocumented survive-at-5-HP rule.
            // Numeric fall damage is a hit; bottomless pits and other direct environmental kills
            // arrive through KillPlayer, where the same rule keeps them fatal.
            if (damageNumber >= __instance.health && TrySave(__instance,
                DamageCauseFilter.IsDeathSaveCause(causeOfDeath, deathAnimation,
                    DamageCauseFilter.LethalHitPath.NumericDamage)))
            {
                damageNumber = 0;
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(PlayerControllerB), "KillPlayer")]
        [HarmonyPrefix, HarmonyPriority(Priority.First)]
        private static bool BeforeKill(PlayerControllerB __instance, CauseOfDeath causeOfDeath, int deathAnimation)
        {
            if (!IsLocal(__instance) || __instance.isPlayerDead || !__instance.AllowPlayerDeath()
                || !NineLivesUpgrade.IsUnlocked()) return true;
            // Existing lightning immunity wins without spending the once-per-round save.
            if (StormyWeatherPatch.IsLightningStrike && LightFeetUpgrade.HasTier(LightFeetUpgrade.TIER_GROUNDED)) return true;
            // An LGU explosion mitigation is free and runs from its own KillPlayer prefix behind
            // ours, so spending the round's single save here would waste it. The reduced damage it
            // deals still arrives at BeforeDamage, where the save is available if it is fatal.
            if (causeOfDeath == CauseOfDeath.Blast && LguEffectCompatibility.WillMitigateExplosionDeath())
                return true;
            bool eligible = DamageCauseFilter.IsDeathSaveCause(causeOfDeath, deathAnimation,
                DamageCauseFilter.LethalHitPath.InstantKill);
            return !TrySave(__instance, eligible);
        }

        private static bool TrySave(PlayerControllerB player, bool eligible)
        {
            Initialize();
            bool wasProtected = State.IsProtected(Time.time);
            if (!State.PreventDeath(Time.time, NineLivesUpgrade.HasInsurance(), eligible)) return false;
            if (wasProtected) return true; // Repeated execution attempts never extend the window.
            player.health = 1;
            // The caller may still dereference its grabbed player after KillPlayer returns.
            // Finish that call before cancelling its coroutine and releasing the grab.
            if (player.inAnimationWithEnemy != null)
                Y4NGZPersistentRunner.Run(ReleaseSavedPlayer(player, player.inAnimationWithEnemy));
            player.MakeCriticallyInjured(true);
            HUDManager.Instance?.UpdateHealthUI(1, hurtPlayer: false);
            // Vanilla owns health synchronization; the shield itself stays owner-local.
            if (player.IsServer) player.DamagePlayerClientRpc(0, 1);
            else player.DamagePlayerServerRpc(0, 1);
            NineLivesPresentation.OnLocalSave(player);
            return true;
        }

        private static IEnumerator ReleaseSavedPlayer(PlayerControllerB player, EnemyAI enemy)
        {
            yield return null;
            if (player == null || player.isPlayerDead || enemy == null) yield break;
            if (enemy.inSpecialAnimationWithPlayer != null && enemy.inSpecialAnimationWithPlayer != player) yield break;
            // If the player has entered another interaction, do not tear that one down.
            if (player.inAnimationWithEnemy != null && player.inAnimationWithEnemy != enemy) yield break;
            try
            {
                if (enemy is FlowermanAI bracken) bracken.FinishKillAnimation(carryingBody: false);
                else if (enemy is ForestGiantAI giant) giant.StopKillAnimation();
                else enemy.CancelSpecialAnimationWithPlayer();
                if (player.inAnimationWithEnemy == enemy)
                {
                    player.inAnimationWithEnemy = null;
                    player.inSpecialInteractAnimation = false;
                    player.snapToServerPosition = false;
                }
            }
            catch (Exception error) { Plugin.Log?.LogWarning("Nine Lives grab cancellation: " + error.Message); }
        }

        [HarmonyPatch(typeof(PlayerControllerB), "LateUpdate")]
        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        private static void Tick(PlayerControllerB __instance)
        {
            if (!IsLocal(__instance)) return;
            Initialize();
            bool owned = NineLivesUpgrade.IsUnlocked();
            bool alive = !__instance.isPlayerDead && __instance.isPlayerControlled;
            if (!owned || !alive)
            {
                State.ClearLife(Time.time); // Revival does not replenish the round's spent save.
                return;
            }
            int capacity = MergedUpgradePatches.GetEffectiveMaxHealth();
            if (State.Tick(Time.time, capacity)) NineLivesPresentation.OnShieldReady();
        }

        internal static void OnRoundStarted()
        {
            State.Reset(Time.time);
            _initialized = true;
        }

        [HarmonyPatch(typeof(PlayerControllerB), "KillPlayer")]
        [HarmonyPostfix]
        private static void AfterKill(PlayerControllerB __instance)
        {
            if (!IsLocal(__instance) || !__instance.isPlayerDead) return;
            State.ClearLife(Time.time);
        }

        internal static void OnEndOfGame() { State.ClearLife(Time.time); }

        internal static void OnDisconnected()
        {
            State.Reset(Time.time);
            _initialized = false;
        }

        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            network.CustomMessagingManager.RegisterNamedMessageHandler(
                NineLivesPresentation.MessageName, NineLivesPresentation.OnReceiveSave);
        }
    }
}
