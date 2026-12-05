using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Y4NGZUpgrades.TokenCoins
{
    /// <summary>
    /// The picker's pop-up for a fresh coin grant: vanilla's scrap drop-off box, which each HUD reuses.
    /// Vanilla's box reads <c>Gained 3 Tokens</c> over an empty value line and the coin's hologram, and
    /// plays vanilla's small collect chime; Y4NGZUI's Immersive theme mirrors that header, and its
    /// Hairline theme posts an [ACQUIRED] row named after the display item (<c>3 Tokens</c>) and
    /// numbered by the stand-in's scrap value (<c>#0003</c>).
    ///
    /// <para>Each grant queues one stand-in: a PhysicsProp added to a GameObject that is already
    /// inactive and stays inactive, so none of its Unity callbacks ever runs. It is never spawned,
    /// never a NetworkObject, never in a ship list and never saved. Its Item is one of the display
    /// Items built once from the registered coins and never registered or destroyed, so a queued
    /// stand-in can never point at a destroyed Item.</para>
    ///
    /// <para>A grant queues the pop-up whether the picker is alive or dead, on the ship or in the
    /// facility: vanilla shows its box before its dead-player branch, Hairline takes a later row, and
    /// Immersive draws nothing for a dead player. A full queue (17) drops this pop-up only. The shared
    /// queue is never cleared or reordered, and a stand-in is destroyed only once it is out of it.</para>
    /// </summary>
    [HarmonyPatch]
    internal static class TokenCoinDropOff
    {
        private static readonly Item[] DisplayItems = new Item[TokenCoinRules.Denominations.Length];
        private static readonly string[] Headers = new string[TokenCoinRules.Denominations.Length];
        private static readonly List<GrabbableObject> Owned = new List<GrabbableObject>();
        private static readonly List<GrabbableObject> Released = new List<GrabbableObject>();
        private static readonly Predicate<GrabbableObject> IsOwned = IsOwnedStandIn;

        // The coin's face normal is its local +Y; -70 degrees about X turns it to world -Z (toward a UI camera looking along +Z), tilted 20 degrees up.
        private static readonly Vector3 DisplayRestingRotation = new Vector3(-70f, 0f, 0f);

        private static HUDManager _queueHud;
        private static GameObject _holder;

        // The queue's first entry and the box index as one display call starts; set only while a stand-in is queued.
        private static GrabbableObject _callHead;
        private static int _callBoxIndex;

        /// <summary>Builds the display Item of a registered coin: the coin's prefab and a resting rotation
        /// that turns its face to the pop-up's camera for the hologram, the pop-up's name, not scrap, one-handed.</summary>
        internal static void AddDisplayItem(int tokens, Item coinItem)
        {
            int index = IndexOf(tokens);
            Item display = ScriptableObject.CreateInstance<Item>();
            display.name = coinItem.name + "_DropOff";
            display.itemName = TokenCoinRules.DropOffItemName(tokens);
            display.spawnPrefab = coinItem.spawnPrefab;
            display.restingRotation = DisplayRestingRotation;
            display.twoHanded = false;
            display.isScrap = false;
            display.hideFlags = HideFlags.HideAndDontSave;
            DisplayItems[index] = display;
            Headers[index] = TokenCoinRules.DropOffHeader(tokens);
        }

        /// <summary>The picker's feedback for a fresh coin grant: the pop-up, then the coin's pick-up
        /// sound, which plays also when the pop-up cannot be queued.</summary>
        internal static void Show(int tokens)
        {
            try
            {
                QueuePopUp(tokens);
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.TokenCoins.popup-queue", LogScope.Round))
                {
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades.TokenCoins] Coin pop-up not queued: {e.Message}; the tokens are paid without it; " +
                        "check other mods that change the scrap pop-up.");
                }
            }

            TokenCoinSound.PlayForPicker(tokens);
        }

        /// <summary>Round end, disconnect, another HUD: takes the stand-ins out of the queue they are in,
        /// every other entry keeping its place, and destroys them.</summary>
        internal static void Clear()
        {
            HUDManager hud = _queueHud;
            _queueHud = null;
            if (Owned.Count == 0)
                return;

            if (hud != null && hud.itemsToBeDisplayed != null)
                TokenCoinDropOffQueue.RemoveOwned(hud.itemsToBeDisplayed, IsOwned);
            Released.AddRange(Owned);
            Owned.Clear();
            DestroyReleased();
        }

        private static void QueuePopUp(int tokens)
        {
            HUDManager hud = HUDManager.Instance;
            if (hud == null || hud.itemsToBeDisplayed == null)
                return;

            int index = IndexOf(tokens);
            Item display = index >= 0 ? DisplayItems[index] : null;
            if (display == null)
            {
                if (LogGate.Once("Y4NGZUpgrades.TokenCoins.popup-item", LogScope.Round))
                {
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades.TokenCoins] No pop-up for a {tokens}-token coin; its display item was not built; " +
                        "check the coin registration lines at startup.");
                }
                return;
            }

            if (!ReferenceEquals(hud, _queueHud))
            {
                Clear();
                _queueHud = hud;
            }

            GrabbableObject standIn = CreateStandIn(display, tokens);
            int countBefore = hud.itemsToBeDisplayed.Count;
            hud.AddNewScrapFoundToDisplay(standIn);
            if (TokenCoinDropOffQueue.Admitted(hud.itemsToBeDisplayed, countBefore, standIn))
            {
                Owned.Add(standIn);
                return;
            }

            UnityEngine.Object.Destroy(standIn.gameObject);
            Plugin.Log?.LogInfo(
                $"[Y4NGZUpgrades.TokenCoins] Scrap pop-up queue full; this {tokens}-token coin shows no pop-up; its tokens are paid.");
        }

        private static GrabbableObject CreateStandIn(Item display, int tokens)
        {
            var standIn = new GameObject("Y4NGZ_TokenCoinDropOff") { hideFlags = HideFlags.HideAndDontSave };
            standIn.SetActive(false);
            standIn.transform.SetParent(Holder(), false);
            PhysicsProp prop = standIn.AddComponent<PhysicsProp>();
            prop.hideFlags = HideFlags.HideAndDontSave;
            prop.itemProperties = display;
            prop.scrapValue = TokenCoinRules.DropOffNumber(tokens);
            return prop;
        }

        /// <summary>Inactive and kept across scene loads, so a moon unloading never destroys a queued stand-in.</summary>
        private static Transform Holder()
        {
            if (_holder == null)
            {
                _holder = new GameObject("Y4NGZ_TokenCoinDropOffHolder") { hideFlags = HideFlags.HideAndDontSave };
                _holder.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(_holder);
            }
            return _holder.transform;
        }

        /// <summary>Vanilla takes the queue's first entry and advances the box index inside the call, so
        /// both are read first; only while a stand-in is queued.</summary>
        [HarmonyPatch(typeof(HUDManager), nameof(HUDManager.DisplayNewScrapFound))]
        [HarmonyPrefix]
        private static void DisplayNewScrapFound_Prefix(HUDManager __instance, int ___nextBoxIndex)
        {
            List<GrabbableObject> queue = __instance.itemsToBeDisplayed;
            _callHead = Owned.Count > 0 && queue != null && queue.Count > 0 ? queue[0] : null;
            _callBoxIndex = ___nextBoxIndex;
        }

        /// <summary>
        /// Rewrites the box vanilla just wrote for a stand-in, and never a real item's box, then destroys
        /// every stand-in no longer queued: the one just shown, or all of them when vanilla cleared the
        /// queue. Default priority, so Y4NGZUI's Priority.Last postfix reads the rewritten header; the
        /// destroy waits for the end of the frame, so that postfix can still read the stand-in.
        /// </summary>
        [HarmonyPatch(typeof(HUDManager), nameof(HUDManager.DisplayNewScrapFound))]
        [HarmonyPostfix]
        private static void DisplayNewScrapFound_Postfix(HUDManager __instance, int ___nextBoxIndex)
        {
            GrabbableObject head = _callHead;
            _callHead = null;
            List<GrabbableObject> queue = __instance.itemsToBeDisplayed;
            if (Owned.Count == 0 || queue == null)
                return;

            try
            {
                if (TokenCoinDropOffQueue.ServicedOwnedHead(queue, head, IsOwned, _callBoxIndex, ___nextBoxIndex))
                    RewriteBox(__instance.ScrapItemBoxes, _callBoxIndex, head.itemProperties);

                TokenCoinDropOffQueue.TakeUnqueued(Owned, queue, Released);
                DestroyReleased();
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.TokenCoins.popup-show", LogScope.Round))
                {
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades.TokenCoins] Coin pop-up box not rewritten: {e.Message}; it may read vanilla's " +
                        "'collected!' text; check other mods that change the scrap pop-up.");
                }
            }
        }

        private static void RewriteBox(ScrapItemHUDDisplay[] boxes, int boxIndex, Item display)
        {
            int index = Array.IndexOf(DisplayItems, display);
            if (index < 0 || boxes == null || boxIndex < 0 || boxIndex >= boxes.Length || boxes[boxIndex] == null)
                return;

            ScrapItemHUDDisplay box = boxes[boxIndex];
            if (box.headerText != null)
                box.headerText.text = Headers[index];
            if (box.valueText != null)
                box.valueText.text = string.Empty;
        }

        private static void DestroyReleased()
        {
            for (int i = 0; i < Released.Count; i++)
            {
                if (Released[i] != null)
                    UnityEngine.Object.Destroy(Released[i].gameObject);
            }
            Released.Clear();
        }

        private static bool IsOwnedStandIn(GrabbableObject item)
        {
            for (int i = 0; i < Owned.Count; i++)
            {
                if (ReferenceEquals(Owned[i], item))
                    return true;
            }
            return false;
        }

        private static int IndexOf(int tokens)
        {
            for (int i = 0; i < TokenCoinRules.Denominations.Length; i++)
            {
                if (TokenCoinRules.Denominations[i].Tokens == tokens)
                    return i;
            }
            return -1;
        }
    }
}
