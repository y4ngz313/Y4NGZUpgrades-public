using System;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;

namespace Y4NGZUpgrades.TokenCoins
{
    /// <summary>
    /// A coin is never grabbed: E on a coin asks the host to collect it, the hover names the coin
    /// even with a full hotbar, the host refuses every vanilla grab of a coin, and a coin keeps zero
    /// value and its token scan line whatever scrap roll touches it.
    /// </summary>
    [HarmonyPatch]
    internal static class TokenCoinPatches
    {
        private const int UngrabbableLayer = 8;
        private const int RoomMask = 1073741824;
        private const float MaxSinkingValue = 0.73f;
        private const string InventoryFullLine = "Inventory full!";

        private static bool _grabFailureLogged;
        private static bool _hoverFailureLogged;

        /// <summary>
        /// E on a coin collects it through the host and never runs vanilla's grab, so the coin never
        /// takes a slot, with a full hotbar or a two-handed item in hand too. The coin test uses the
        /// same ray as vanilla's grab, so vanilla can never start a grab on a coin this prefix let
        /// through. Priority.Low runs this after the prefixes that take the press for themselves (a
        /// punch, an open tablet); their verdict arrives in <paramref name="__runOriginal"/> and is
        /// kept.
        /// </summary>
        [HarmonyPatch(typeof(PlayerControllerB), "BeginGrabObject")]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Low)]
        private static bool BeginGrabObject_Prefix(PlayerControllerB __instance, bool __runOriginal)
        {
            if (!__runOriginal)
                return false;

            TokenCoin coin;
            bool collectable;
            try
            {
                coin = FindCoinTarget(__instance, out collectable);
            }
            catch (Exception e)
            {
                if (!_grabFailureLogged)
                {
                    _grabFailureLogged = true;
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades.TokenCoins] Coin target lookup failed: {e.Message}; vanilla's grab runs and the host refuses a coin; " +
                        "check mods that patch BeginGrabObject.");
                }
                return true;
            }

            if (coin == null)
                return true;

            if (collectable && LocalPlayerCheck.IsLocal(__instance))
            {
                try
                {
                    TokenCoinNet.RequestCollect(coin);
                }
                catch (Exception e)
                {
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades.TokenCoins] Coin collect request failed: {e.Message}; the coin stays; press E again.");
                }
            }
            return false;
        }

        /// <summary>
        /// Vanilla shows a coin's own line (its custom grab tooltip) while a slot is free, and
        /// "Inventory full!" when none is. A coin never takes a slot, so the full-hotbar line becomes
        /// the coin's line wherever a press would collect it. The text filter keeps the raycast off
        /// every frame that is not a full-hotbar item hover.
        /// </summary>
        [HarmonyPatch(typeof(PlayerControllerB), "SetHoverTipAndCurrentInteractTrigger")]
        [HarmonyPostfix]
        private static void SetHoverTipAndCurrentInteractTrigger_Postfix(PlayerControllerB __instance)
        {
            try
            {
                if (__instance.cursorTip == null
                    || !string.Equals(__instance.cursorTip.text, InventoryFullLine, StringComparison.Ordinal)
                    || !LocalPlayerCheck.IsLocal(__instance))
                {
                    return;
                }

                TokenCoin coin = FindCoinTarget(__instance, out bool collectable);
                if (coin != null && collectable)
                    __instance.cursorTip.text = coin.Grabbable.customGrabTooltip;
            }
            catch (Exception e)
            {
                if (!_hoverFailureLogged)
                {
                    _hoverFailureLogged = true;
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades.TokenCoins] Coin hover line failed: {e.Message}; vanilla's line stays; E still collects.");
                }
            }
        }

        /// <summary>
        /// Host: a vanilla grab request for a coin is refused because the item is a coin, however
        /// it was spawned. The request's reference becomes the empty one, which resolves to nothing
        /// (network ids start at 1), so vanilla's own refusal branch answers
        /// <c>GrabObjectClientRpc(false)</c> and the grabber ends its grab as after any refused grab.
        /// Nothing on the coin changes.
        /// </summary>
        [HarmonyPatch(typeof(PlayerControllerB), "GrabObjectServerRpc")]
        [HarmonyPrefix]
        private static void GrabObjectServerRpc_Prefix(ref NetworkObjectReference grabbedObject)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null
                || !network.IsServer
                || !grabbedObject.TryGet(out NetworkObject networkObject)
                || networkObject == null
                || !networkObject.TryGetComponent(out TokenCoin _))
            {
                return;
            }

            grabbedObject = default;
            if (LogGate.Once("Y4NGZUpgrades.TokenCoins.vanilla-grab", LogScope.Round))
            {
                Plugin.Log?.LogInfo(
                    $"[Y4NGZUpgrades.TokenCoins] Refused a vanilla grab of coin {networkObject.NetworkObjectId}; " +
                    "coins are collected with E, never held; a mod grabbing items directly sent it.");
            }
        }

        /// <summary>
        /// Host: no coin outlives the round. Vanilla's loop despawns the coins it finds outside the
        /// ship and keeps in-ship scrap, which the ship save then writes; a coin can still reach the
        /// ship (a tractor beam, a mod that moves items). This runs after vanilla's loop, so vanilla
        /// never meets a coin despawned here, and despawns every coin still spawned, wherever it is,
        /// also when another mod skipped vanilla's method.
        /// </summary>
        [HarmonyPatch(typeof(RoundManager), nameof(RoundManager.DespawnPropsAtEndOfRound))]
        [HarmonyPostfix]
        private static void DespawnPropsAtEndOfRound_Postfix(RoundManager __instance)
        {
            if (!__instance.IsServer)
                return;

            int despawned = 0;
            try
            {
                TokenCoin[] coins = UnityEngine.Object.FindObjectsByType<TokenCoin>(FindObjectsSortMode.None);
                for (int i = 0; i < coins.Length; i++)
                {
                    TokenCoin coin = coins[i];
                    if (coin == null || !coin.TryGetComponent(out NetworkObject networkObject) || !networkObject.IsSpawned)
                        continue;

                    networkObject.Despawn(true);
                    despawned++;
                }
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning(
                    $"[Y4NGZUpgrades.TokenCoins] Round-end coin sweep failed after {despawned} coins: {e.Message}; " +
                    "a coin left aboard may be saved with the ship; check the lines above.");
                return;
            }

            if (despawned > 0)
                Plugin.Log?.LogInfo($"[Y4NGZUpgrades.TokenCoins] Round end: despawned {despawned} coins vanilla kept; no coin stays aboard or in the save.");
        }

        /// <summary>A scrap roll (the level's value sync, a spawner's own roll) writes a value and
        /// "Value: $N" on every item; a coin stays worth nothing and keeps its token line.</summary>
        [HarmonyPatch(typeof(GrabbableObject), nameof(GrabbableObject.SetScrapValue))]
        [HarmonyPostfix]
        private static void SetScrapValue_Postfix(GrabbableObject __instance)
        {
            if (!__instance.TryGetComponent(out TokenCoin coin)
                || !TokenCoinRules.TryGet(coin.DenominationId, out TokenCoinDenomination denomination))
            {
                return;
            }

            __instance.scrapValue = 0;
            ScanNodeProperties scanNode = __instance.GetComponentInChildren<ScanNodeProperties>();
            if (scanNode != null)
            {
                scanNode.scrapValue = 0;
                scanNode.subText = TokenCoinRules.ScanSubText(denomination);
            }
        }

        /// <summary>
        /// The coin under the crosshair by vanilla BeginGrabObject's own ray and layer and tag gates,
        /// or null. <paramref name="collectable"/> is the rest of vanilla's grab gate with two
        /// deliberate omissions, its <c>twoHanded</c> refusal and its free-slot test, since a coin
        /// never takes a slot.
        /// </summary>
        private static TokenCoin FindCoinTarget(PlayerControllerB player, out bool collectable)
        {
            collectable = false;
            Camera camera = player.gameplayCamera;
            if (camera == null)
                return null;

            Transform eye = camera.transform;
            if (!Physics.Raycast(new Ray(eye.position, eye.forward), out RaycastHit hit, player.grabDistance, player.interactableObjectsMask))
                return null;

            Collider collider = hit.collider;
            if (collider == null || collider.gameObject.layer == UngrabbableLayer || !collider.CompareTag("PhysicsProp"))
                return null;

            if (!collider.transform.gameObject.TryGetComponent(out TokenCoin coin))
                return null;

            GrabbableObject target = coin.Grabbable;
            if (target == null)
                return coin;

            GameNetworkManager network = GameNetworkManager.Instance;
            StartOfRound round = StartOfRound.Instance;
            collectable = player.sinkingValue <= MaxSinkingValue
                && !Physics.Linecast(eye.position, collider.transform.position + player.transform.up * 0.16f,
                    RoomMask, QueryTriggerInteraction.Ignore)
                && ((network != null && network.gameHasStarted)
                    || (target.itemProperties != null && target.itemProperties.canBeGrabbedBeforeGameStart)
                    || (round != null && round.testRoom != null))
                && !player.inSpecialInteractAnimation
                && target.grabbable
                && !target.isHeld
                && !target.isPocketed
                && target.NetworkObject != null
                && target.NetworkObject.IsSpawned;
            return coin;
        }
    }
}
