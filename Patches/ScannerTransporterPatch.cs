using System;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    [HarmonyPatch]
    internal static class ScannerTransporterPatch
    {
        internal sealed class SlotSwitchScope : IDisposable
        {
            private PlayerControllerB _player;

            internal SlotSwitchScope(PlayerControllerB player)
            {
                _player = player;
                _player.twoHanded = false;
            }

            public void Dispose()
            {
                PlayerControllerB player = _player;
                _player = null;
                if (player != null)
                    SyncTwoHandedFlagsToHeldItem(player);
            }
        }

        [HarmonyPatch(typeof(PlayerControllerB), "FirstEmptyItemSlot")]
        [HarmonyPostfix]
        private static void LimitTwoHandedInventory(
            PlayerControllerB __instance,
            GrabbableObject attemptingGrab,
            ref int __result)
        {
            // F-ENF-10: NativeInventoryAvailable only means "HotbarPlus is absent". The slots (and
            // therefore the two-handed limit that goes with them) only actually exist when the v81
            // scroll-RPC IL contract validated, which is what NativeSlotsEnabled reports.
            if (!ExtraSlotManager.NativeSlotsEnabled) return;
            if (__result == -1) return;
            if (!LocalPlayerCheck.IsLocal(__instance)) return;
            if (attemptingGrab == null || attemptingGrab.itemProperties == null) return;
            if (!attemptingGrab.itemProperties.twoHanded) return;

            // #435: the allowance, not the rank. The unique-only variant sells the same three
            // hotbar ranks but never the second two-handed item, which is LGU Deeper Pockets'.
            int allowed = NativeInventoryModel.GetTwoHandedLimit(ExtraSlotUpgrade.CanCarryTwoTwoHandedItems());
            if (CountTwoHandedItems(__instance) >= allowed)
                __result = -1;
        }

        [HarmonyPatch(typeof(PlayerControllerB), "BeginGrabObject")]
        [HarmonyPrefix]
        private static void AllowSecondTwoHandedGrabPrefix(
            PlayerControllerB __instance,
            out SlotSwitchScope __state)
        {
            __state = null;
            // F-ENF-10: only a second TWO-HANDED item earns the Tool Belt relaxation.
            // #701: Pallbearer (holding a body) instead relaxes for a ONE-handed item; the
            // LimitTwoHandedInventory cap still prevents any third hand.
            bool deeperPockets = CanRelaxTwoHandedHandsFull(__instance) && CountTwoHandedItems(__instance) < 2;
            bool pallbearer = PallbearerPatch.CanCarryBodyOneHanded(__instance);
            if (!deeperPockets && !pallbearer) return;

            GrabbableObject target = GetGrabTarget(__instance);
            if (target == null || target.itemProperties == null) return;

            bool targetTwoHanded = target.itemProperties.twoHanded;
            if (!((deeperPockets && targetTwoHanded)
                || PallbearerPatch.AllowsGrabWhileCarryingBody(pallbearer, targetTwoHanded)))
                return;

            __state = new SlotSwitchScope(__instance);
        }

        // #701 / PlayerControllerB.cs:2438: the GrabObject coroutine runs `twoHanded = false` when the
        // server rejects the grab, after the finalizer below already restored the flags. The player
        // is remembered here and re-synced once the grab animation ends (also closes the same
        // latent gap on the Tool Belt L3 path).
        private static PlayerControllerB _pendingRelaxedGrab;

        [HarmonyPatch(typeof(PlayerControllerB), "BeginGrabObject")]
        [HarmonyFinalizer]
        private static Exception AllowSecondTwoHandedGrabFinalizer(
            Exception __exception,
            PlayerControllerB __instance,
            SlotSwitchScope __state)
        {
            __state?.Dispose();
            // Vanilla sets isGrabbingObjectAnimation only when the grab actually starts.
            if (__state != null && __instance != null && __instance.isGrabbingObjectAnimation)
                _pendingRelaxedGrab = __instance;
            return __exception;
        }

        [HarmonyPatch(typeof(PlayerControllerB), "LateUpdate")]
        [HarmonyPostfix]
        private static void ResyncTwoHandedAfterRelaxedGrab(PlayerControllerB __instance)
        {
            if (ReferenceEquals(_pendingRelaxedGrab, null)
                || !ReferenceEquals(__instance, _pendingRelaxedGrab)
                || __instance.isGrabbingObjectAnimation)
                return;

            _pendingRelaxedGrab = null;
            SyncTwoHandedFlagsToHeldItem(__instance);
        }

        [HarmonyPatch(typeof(PlayerControllerB), "ScrollMouse_performed")]
        [HarmonyPrefix]
        private static void AllowTwoHandedSlotSwitchPrefix(
            PlayerControllerB __instance,
            out SlotSwitchScope __state)
        {
            __state = BeginSlotSwitchScope(__instance);
        }

        [HarmonyPatch(typeof(PlayerControllerB), "ScrollMouse_performed")]
        [HarmonyFinalizer]
        private static Exception AllowTwoHandedSlotSwitchFinalizer(
            Exception __exception,
            SlotSwitchScope __state)
        {
            __state?.Dispose();
            return __exception;
        }

        [HarmonyPatch(typeof(PlayerControllerB), "UseUtilitySlot_performed")]
        [HarmonyPrefix]
        private static void AllowTwoHandedUtilitySwitchPrefix(
            PlayerControllerB __instance,
            out SlotSwitchScope __state)
        {
            __state = BeginSlotSwitchScope(__instance);
        }

        [HarmonyPatch(typeof(PlayerControllerB), "UseUtilitySlot_performed")]
        [HarmonyFinalizer]
        private static Exception AllowTwoHandedUtilitySwitchFinalizer(
            Exception __exception,
            SlotSwitchScope __state)
        {
            __state?.Dispose();
            return __exception;
        }

        internal static SlotSwitchScope BeginSlotSwitchScope(PlayerControllerB player)
        {
            return CanRelaxTwoHandedHandsFull(player) || PallbearerPatch.CanCarryBodyOneHanded(player)
                ? new SlotSwitchScope(player)
                : null;
        }

        /// <summary>Slot switching stays allowed while two-handed: Tool Belt L3, or #701 Pallbearer holding a body.</summary>
        internal static bool CanSwitchWhileTwoHanded(PlayerControllerB player)
            => ExtraSlotUpgrade.CanCarryTwoTwoHandedItems() || PallbearerPatch.CanCarryBodyOneHanded(player);

        private static bool CanRelaxTwoHandedHandsFull(PlayerControllerB player)
        {
            return LocalPlayerCheck.IsLocal(player)
                // F-ENF-10: same gate correction as LimitTwoHandedInventory. Under the failed-IL
                // path the inventory stays at four slots, so the relaxation must stay off too.
                && ExtraSlotManager.NativeSlotsEnabled
                && ExtraSlotUpgrade.CanCarryTwoTwoHandedItems()
                && player.twoHanded;
        }

        /// <summary>
        /// F-ENF-10: Tool Belt L3 promises "you can carry two two-handed items at once", not
        /// "you can grab anything while your hands are full". Vanilla's BeginGrabObject bails on
        /// `twoHanded` before it ever resolves the grabbed object, so clearing the flag in the
        /// prefix also let a shotgun-carrying player scoop up one-handed scrap. The raycast below
        /// mirrors vanilla's own so the relaxation only opens for a genuinely two-handed target;
        /// it runs once per interact press, not per frame. #701 Pallbearer is the opposite case:
        /// while carrying a body it relaxes only for a ONE-handed target.
        /// </summary>
        private static GrabbableObject GetGrabTarget(PlayerControllerB player)
        {
            if (player == null || player.gameplayCamera == null) return null;

            Transform camera = player.gameplayCamera.transform;
            RaycastHit hit;
            if (!Physics.Raycast(new Ray(camera.position, camera.forward), out hit, player.grabDistance, GetInteractableObjectsMask()))
                return null;

            Collider collider = hit.collider;
            if (collider == null || collider.gameObject.layer == 8 || !collider.CompareTag("PhysicsProp"))
                return null;

            return collider.transform.gameObject.GetComponent<GrabbableObject>();
        }

        // Read once, on first use, from the local player; if there is none yet or it reads 0, the
        // v81 literal is cached instead.
        private const int VanillaInteractableObjectsMask = 1073742656;
        private static int _interactableObjectsMask;

        private static int GetInteractableObjectsMask()
        {
            if (_interactableObjectsMask != 0) return _interactableObjectsMask;

            _interactableObjectsMask = VanillaInteractableObjectsMask;
            PlayerControllerB local = GameNetworkManager.Instance?.localPlayerController;
            if (local != null && local.interactableObjectsMask != 0)
                _interactableObjectsMask = local.interactableObjectsMask;

            return _interactableObjectsMask;
        }

        private static int CountTwoHandedItems(PlayerControllerB player)
        {
            int count = 0;
            if (player == null) return count;

            if (player.ItemSlots != null)
            {
                for (int i = 0; i < player.ItemSlots.Length; i++)
                {
                    GrabbableObject item = player.ItemSlots[i];
                    if (item != null && item.itemProperties != null && item.itemProperties.twoHanded)
                        count++;
                }
            }

            if (player.ItemOnlySlot != null
                && player.ItemOnlySlot.itemProperties != null
                && player.ItemOnlySlot.itemProperties.twoHanded)
            {
                count++;
            }

            return count;
        }

        private static void SyncTwoHandedFlagsToHeldItem(PlayerControllerB player)
        {
            if (player == null) return;

            GrabbableObject held = player.currentlyHeldObjectServer;
            if (held == null || held.itemProperties == null)
            {
                player.twoHanded = false;
                player.twoHandedAnimation = false;
                return;
            }

            player.twoHanded = held.itemProperties.twoHanded;
            player.twoHandedAnimation = held.itemProperties.twoHandedAnimation;
        }
    }
}
