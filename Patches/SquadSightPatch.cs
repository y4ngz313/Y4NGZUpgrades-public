using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;
using Y4NGZUpgrades.Effects;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    [HarmonyPatch]
    internal static class SquadSightPatch
    {
        // Rank 2 outlines teammates within 15 m only when not in the owner's line of sight.
        private const float TargetRefreshInterval = 0.20f;
        // Room + Colliders, the same mask the vanilla scanner uses for line of sight.
        // Internal so ForemanPingPatch's occlusion test uses the identical mask (F-FOREMAN-A-9).
        internal const int ScannerLineOfSightMask = 134217984;
        private const float FogOutlineDistance = 10f;

        private static readonly Dictionary<Component, GameObject> ActiveOutlines =
            new Dictionary<Component, GameObject>();
        private static readonly HashSet<Component> SeenThisRefresh = new HashSet<Component>();

        private static float _nextRefreshTime;

        [HarmonyPatch(typeof(PlayerControllerB), "LateUpdate")]
        [HarmonyPostfix]
        private static void PostLateUpdate(PlayerControllerB __instance)
        {
            if (!LocalPlayerCheck.IsLocal(__instance))
                return;

            int tier = BuddySystemUpgrade.GetTier();
            if (tier < BuddySystemRules.OutlineTier || __instance.isPlayerDead)
            {
                ClearAll();
                return;
            }

            if (Time.time < _nextRefreshTime)
                return;

            _nextRefreshTime = Time.time + TargetRefreshInterval;
            RefreshTargets(__instance, tier);
        }

        private static void RefreshTargets(PlayerControllerB localPlayer, int tier)
        {
            SeenThisRefresh.Clear();

            float range = BuddySystemUpgrade.GetRange();
            if (range <= 0f)
            {
                ClearAll();
                return;
            }

            float rangeSqr = range * range;
            PlayerControllerB[] players = StartOfRound.Instance?.allPlayerScripts;
            if (players != null)
            {
                for (int i = 0; i < players.Length; i++)
                {
                    PlayerControllerB teammate = players[i];
                    if (teammate == null || teammate == localPlayer) continue;
                    if (!teammate.isPlayerControlled || teammate.isPlayerDead) continue;

                    Vector3 center = RenderableTargetGeometry.ResolvePlayerCenter(teammate);
                    if ((center - localPlayer.transform.position).sqrMagnitude > rangeSqr) continue;

                    RefreshOneTarget(localPlayer, teammate, teammate.gameObject, center, tier, range);
                }
            }

            List<Component> stale = null;
            foreach (KeyValuePair<Component, GameObject> pair in ActiveOutlines)
            {
                if (pair.Key != null && SeenThisRefresh.Contains(pair.Key))
                    continue;

                if (stale == null) stale = new List<Component>();
                stale.Add(pair.Key);
            }

            if (stale == null) return;
            for (int i = 0; i < stale.Count; i++)
                RemoveOutline(stale[i]);
        }

        private static void RefreshOneTarget(
            PlayerControllerB localPlayer,
            Component key,
            GameObject targetRoot,
            Vector3 targetCenter,
            int tier,
            float range)
        {
            SeenThisRefresh.Add(key);

            float distance = Vector3.Distance(localPlayer.transform.position, targetCenter);
            bool shouldOutline = BuddySystemRules.ShouldOutlineTeammate(
                tier, distance, range,
                inLineOfSight: HasReliableDirectVisibility(localPlayer, targetRoot, targetCenter, distance));

            if (!shouldOutline)
            {
                RemoveOutline(key);
                return;
            }

            if (OutlineEffectBridge.Show(
                    targetRoot,
                    UpgradeOutlineChannel.Friendly,
                    TargetRefreshInterval * 3f,
                    UpgradeOutlineSource.BuddySystem))
            {
                ActiveOutlines[key] = targetRoot;
            }
        }

        private static bool HasReliableDirectVisibility(
            PlayerControllerB localPlayer,
            GameObject targetRoot,
            Vector3 targetCenter,
            float distance)
        {
            Camera camera = localPlayer.gameplayCamera != null ? localPlayer.gameplayCamera : Camera.main;
            if (camera == null) return false;

            Vector3 viewport = camera.WorldToViewportPoint(targetCenter);
            if (viewport.z <= 0f || viewport.x < 0f || viewport.x > 1f || viewport.y < 0f || viewport.y > 1f)
                return false;

            if (FogLikelyObscures(localPlayer, distance))
                return false;

            RaycastHit hit;
            if (!Physics.Linecast(
                    camera.transform.position,
                    targetCenter,
                    out hit,
                    ScannerLineOfSightMask,
                    QueryTriggerInteraction.Ignore))
            {
                return true;
            }

            return hit.collider != null
                && targetRoot != null
                && hit.collider.transform.IsChildOf(targetRoot.transform);
        }

        private static bool FogLikelyObscures(PlayerControllerB localPlayer, float distance)
        {
            if (localPlayer == null || distance < FogOutlineDistance) return false;

            if (localPlayer.isInsideFactory)
            {
                if (RoundManager.Instance == null || RoundManager.Instance.indoorFog == null) return false;
                return RoundManager.Instance.indoorFog.gameObject.activeSelf;
            }

            // Outdoor fog also breaks rank-2 line of sight at 10 m. The ship interior is
            // excluded because the weather volume does not reach inside it.
            if (localPlayer.isInHangarShipRoom || localPlayer.isInElevator) return false;

            return TimeOfDay.Instance != null
                && TimeOfDay.Instance.currentLevelWeather == LevelWeatherType.Foggy;
        }

        private static void RemoveOutline(Component key)
        {
            GameObject targetRoot;
            if (ActiveOutlines.TryGetValue(key, out targetRoot) && targetRoot != null)
                OutlineEffectBridge.Clear(targetRoot, UpgradeOutlineSource.BuddySystem);

            ActiveOutlines.Remove(key);
        }

        private static void ClearAll()
        {
            foreach (KeyValuePair<Component, GameObject> pair in ActiveOutlines)
            {
                if (pair.Value != null)
                    OutlineEffectBridge.Clear(pair.Value, UpgradeOutlineSource.BuddySystem);
            }

            ActiveOutlines.Clear();
            SeenThisRefresh.Clear();
            _nextRefreshTime = 0f;
        }

        // Per-round reset, dispatched by RoundLifecycle.RoundStarted. It used to postfix
        // StartOfRound.StartGame, which never runs on a client (#214).
        internal static void OnRoundStarted()
        {
            ClearAll();
        }

        internal static void OnEndOfGame()
        {
            ClearAll();
        }

    }
}
