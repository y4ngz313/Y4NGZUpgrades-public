using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;
using Y4NGZUpgrades.Patches;

namespace Y4NGZUpgrades.Upgrades
{
    [HarmonyPatch]
    internal static class LoneWolfUpgrade
    {
        public const string UPGRADE_ID = "lone_wolf";
        private const string HomewardSpeedSource = "y4ngz.lone-wolf.homeward";
        private const float EvaluationInterval = 0.25f;
        private static readonly IsolationState Isolation = new IsolationState();
        private static float _nextEvaluation;
        // F-GHOST-14: edge flag for the ineligible branch below.
        private static bool _wasEligible;
        internal static bool LoneWolfActive => Isolation.Active;
        internal static int ActiveLevel { get; private set; }
        /// <summary>Cached result of the last eligibility check (owned, alive, controlled, outside the ship room, not in orbit or departing).</summary>
        internal static bool Eligible { get; private set; }
        /// <summary>True while the rank-3 homeward movement-speed multiplier is registered.</summary>
        internal static bool HomewardBoostActive { get; private set; }

        internal static void Evaluate(PlayerControllerB player)
        {
            int tier = Y4NGZUpgradeState.GetTier(UPGRADE_ID);
            StartOfRound round = StartOfRound.Instance;
            Eligible = player != null && IsolationState.IsEligible(tier, player.isPlayerControlled,
                player.isPlayerDead, player.isInHangarShipRoom, round == null || round.inShipPhase || round.shipIsLeaving);
            if (!Eligible)
            {
                // F-GHOST-14: Evaluate runs from an unthrottled PlayerControllerB.Update postfix.
                // Teardown is a transition, so do it once.
                if (!_wasEligible) return;
                _wasEligible = false;
                Isolation.Reset();
                ActiveLevel = 0;
                SetHomewardBoost(false);
                return;
            }
            _wasEligible = true;
            if (Time.time >= _nextEvaluation)
            {
                _nextEvaluation = Time.time + EvaluationInterval;
                float nearest = float.PositiveInfinity;
                var players = round.allPlayerScripts;
                if (players != null)
                    foreach (var other in players)
                    {
                        if (other == null || other == player || other.isPlayerDead || !other.isPlayerControlled) continue;
                        nearest = Mathf.Min(nearest, IsolationState.SameSideDistance(
                            Vector3.Distance(player.transform.position, other.transform.position),
                            player.isInsideFactory, other.isInsideFactory));
                    }
                Isolation.Tick(true, nearest);
                ActiveLevel = Isolation.Active ? tier : 0;
            }
            SetHomewardBoost(Isolation.Active && ActiveLevel >= 3 && IsHeadingHome(player));
        }

        private static bool IsHeadingHome(PlayerControllerB player)
        {
            CharacterController controller = player.thisController;
            if (controller == null || !TryGetHomePosition(player, out Vector3 home)) return false;
            Vector3 velocity = controller.velocity;
            Vector3 position = player.transform.position;
            return IsolationState.IsHeadingHome(velocity.x, velocity.z, home.x - position.x, home.z - position.z);
        }

        // Home is the main entrance's interior door inside the facility, and the ship outside.
        private static bool TryGetHomePosition(PlayerControllerB player, out Vector3 home)
        {
            Transform target = player.isInsideFactory
                ? ResolveMainEntranceInside()
                : StartOfRound.Instance != null ? StartOfRound.Instance.elevatorTransform : null;
            if (target == null)
            {
                home = default;
                return false;
            }
            home = target.position;
            return true;
        }

        // The main entrance's interior door, the rank-3 homeward target inside the facility.
        private static Transform ResolveMainEntranceInside()
        {
            EntranceTeleport[] entrances = RoundEntrances.Get();
            for (int i = 0; i < entrances.Length; i++)
            {
                EntranceTeleport entrance = entrances[i];
                if (entrance == null || entrance.entranceId != 0 || entrance.isEntranceToBuilding) continue;
                return entrance.entrancePoint != null ? entrance.entrancePoint : entrance.transform;
            }
            return null;
        }

        // Registers or removes the homeward multiplier on a state change only, never per frame.
        private static void SetHomewardBoost(bool active)
        {
            if (HomewardBoostActive == active) return;
            HomewardBoostActive = active;
            MergedUpgradePatches.SetSpeedMultiplier(HomewardSpeedSource,
                active ? 1f + IsolationState.HomewardSpeedBonus : 1f);
        }

        // Measure actual vanilla recovery rather than granting stamina during sprinting,
        // hindrance or exhaustion drains. Priority.Last, so the measured gain is everything
        // vanilla and earlier LateUpdate postfixes recovered this frame.
        [HarmonyPatch(typeof(PlayerControllerB), "LateUpdate")]
        [HarmonyPrefix]
        private static void BeforeLateUpdate(PlayerControllerB __instance, out float __state)
        {
            __state = __instance.sprintMeter;
        }

        [HarmonyPatch(typeof(PlayerControllerB), "LateUpdate")]
        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        private static void AfterLateUpdate(PlayerControllerB __instance, float __state)
        {
            if (__instance != GameNetworkManager.Instance?.localPlayerController || !__instance.IsOwner
                || !LoneWolfActive || __instance.isPlayerDead || !__instance.isPlayerControlled
                || __instance.isInHangarShipRoom || __instance.isSprinting || __instance.isMovementHindered > 0) return;
            float recovered = Mathf.Max(0f, __instance.sprintMeter - __state);
            __instance.sprintMeter = Mathf.Clamp01(__instance.sprintMeter
                + recovered * SurvivalAbilityRules.StaminaRecoveryBonus(ActiveLevel));
            if (__instance.isExhausted && __instance.sprintMeter > 0.2f) __instance.isExhausted = false;
            if (__instance.sprintMeterUI != null) __instance.sprintMeterUI.fillAmount = __instance.sprintMeter;
        }

        internal static void Cleanup()
        {
            Isolation.Reset();
            ActiveLevel = 0;
            Eligible = false;
            _nextEvaluation = 0f;
            // Cleanup has already torn everything down, so the next ineligible frame has nothing
            // left to do (F-GHOST-14).
            _wasEligible = false;
            HomewardBoostActive = false;
            MergedUpgradePatches.SetSpeedMultiplier(HomewardSpeedSource, 1f);
        }
    }
}
