using System;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine.InputSystem;

#pragma warning disable Harmony003

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// Cancels a running Foreman <c>PlayableOverlay</c> gesture when the player performs an explicit
    /// item action or vanilla emote, broadcasting <c>ForemanPing_GestureCancel</c> to peers via
    /// <see cref="ForemanPingPatch.CancelGestureForOtherAnimation"/>.
    /// <para>
    /// Because Foreman gestures run on <c>PlayableOverlay</c> at
    /// <c>InteractionAnimationPriority.AmbientGesture</c>, crouch/jump/walk never require cancel
    /// rollback hooks, vanilla ladders/special animations are handled natively by
    /// <c>Y4NGZInteractions</c>, higher-priority interactions preempt natively via
    /// <c>PreemptByPriority</c>, and vanilla's <c>EmotesNoArms</c> layer weight no longer conflicts
    /// with the gesture.
    /// </para>
    /// </summary>
    [HarmonyPatch]
    internal static class ForemanGestureCancelPatch
    {
        // Held items: a switch, grab, drop, despawn or loss of the held item.
        [HarmonyPatch(typeof(PlayerControllerB), "SwitchToItemSlot")]
        [HarmonyPrefix]
        private static void PreSwitchToItemSlot(PlayerControllerB __instance)
        {
            try
            {
                if (ForemanPingPatch.HasGestureToCancel(__instance))
                    ForemanPingPatch.CancelGestureForOtherAnimation(__instance);
            }
            catch (Exception e)
            {
                LogHookFailureOnce("SwitchToItemSlot", e);
            }
        }

        [HarmonyPatch(typeof(PlayerControllerB), "BeginGrabObject")]
        [HarmonyPrefix]
        private static void PreBeginGrabObject(PlayerControllerB __instance)
        {
            try
            {
                if (ForemanPingPatch.HasGestureToCancel(__instance))
                    ForemanPingPatch.CancelGestureForOtherAnimation(__instance);
            }
            catch (Exception e)
            {
                LogHookFailureOnce("BeginGrabObject", e);
            }
        }

        [HarmonyPatch(typeof(PlayerControllerB), "DiscardHeldObject")]
        [HarmonyPrefix]
        private static void PreDiscardHeldObject(PlayerControllerB __instance)
        {
            try
            {
                if (ForemanPingPatch.HasGestureToCancel(__instance))
                    ForemanPingPatch.CancelGestureForOtherAnimation(__instance);
            }
            catch (Exception e)
            {
                LogHookFailureOnce("DiscardHeldObject", e);
            }
        }

        [HarmonyPatch(typeof(PlayerControllerB), "DespawnHeldObject")]
        [HarmonyPrefix]
        private static void PreDespawnHeldObject(PlayerControllerB __instance)
        {
            try
            {
                if (ForemanPingPatch.HasGestureToCancel(__instance))
                    ForemanPingPatch.CancelGestureForOtherAnimation(__instance);
            }
            catch (Exception e)
            {
                LogHookFailureOnce("DespawnHeldObject", e);
            }
        }

        [HarmonyPatch(typeof(PlayerControllerB), "DestroyItemInSlot")]
        [HarmonyPrefix]
        private static void PreDestroyItemInSlot(PlayerControllerB __instance)
        {
            try
            {
                if (ForemanPingPatch.HasGestureToCancel(__instance))
                    ForemanPingPatch.CancelGestureForOtherAnimation(__instance);
            }
            catch (Exception e)
            {
                LogHookFailureOnce("DestroyItemInSlot", e);
            }
        }

        [HarmonyPatch(typeof(PlayerControllerB), "DropAllHeldItems")]
        [HarmonyPrefix]
        private static void PreDropAllHeldItems(PlayerControllerB __instance)
        {
            try
            {
                if (ForemanPingPatch.HasGestureToCancel(__instance))
                    ForemanPingPatch.CancelGestureForOtherAnimation(__instance);
            }
            catch (Exception e)
            {
                LogHookFailureOnce("DropAllHeldItems", e);
            }
        }

        // Vanilla emote, owner.
        [HarmonyPatch(typeof(PlayerControllerB), "PerformEmote")]
        [HarmonyPrefix]
        private static void PrePerformEmote(PlayerControllerB __instance, InputAction.CallbackContext context)
        {
            try
            {
                if (!ForemanPingPatch.HasGestureToCancel(__instance)
                    || CourierDronePatch.IsLocalInputCapturedFor(__instance))
                    return;

                bool ownerControlled = (__instance.IsOwner && __instance.isPlayerControlled
                        && (!__instance.IsServer || __instance.isHostPlayerObject))
                    || __instance.isTestingPlayer;
                if (ForemanGestureCancelRules.CancelsForVanillaEmote(
                        context.performed, ownerControlled, __instance.CheckConditionsForEmote(),
                        __instance.timeSinceStartingEmote))
                    ForemanPingPatch.CancelGestureForOtherAnimation(__instance);
            }
            catch (Exception e)
            {
                LogHookFailureOnce("PerformEmote", e);
            }
        }

        // Vanilla emote, remote peers.
        [HarmonyPatch(typeof(PlayerControllerB), "StartPerformingEmoteClientRpc")]
        [HarmonyPrefix]
        private static void PreStartPerformingEmoteClientRpc(PlayerControllerB __instance)
        {
            try
            {
                if (!__instance.IsOwner && ForemanPingPatch.HasGestureToCancel(__instance))
                    ForemanPingPatch.CancelGestureForOtherAnimation(__instance);
            }
            catch (Exception e)
            {
                LogHookFailureOnce("StartPerformingEmoteClientRpc", e);
            }
        }

        // Item use, owner and remote peers.
        [HarmonyPatch(typeof(GrabbableObject), "UseItemOnClient")]
        [HarmonyPrefix]
        private static void PreUseItemOnClient(GrabbableObject __instance)
        {
            try
            {
                PlayerControllerB holder = __instance.playerHeldBy;
                if (holder != null && __instance.IsOwner && ForemanPingPatch.HasGestureToCancel(holder))
                    ForemanPingPatch.CancelGestureForOtherAnimation(holder);
            }
            catch (Exception e)
            {
                LogHookFailureOnce("UseItemOnClient", e);
            }
        }

        [HarmonyPatch(typeof(GrabbableObject), "ItemInteractLeftRightOnClient")]
        [HarmonyPrefix]
        private static void PreItemInteractLeftRightOnClient(GrabbableObject __instance)
        {
            try
            {
                PlayerControllerB holder = __instance.playerHeldBy;
                if (holder != null && __instance.IsOwner && ForemanPingPatch.HasGestureToCancel(holder))
                    ForemanPingPatch.CancelGestureForOtherAnimation(holder);
            }
            catch (Exception e)
            {
                LogHookFailureOnce("ItemInteractLeftRightOnClient", e);
            }
        }

        [HarmonyPatch(typeof(GrabbableObject), "ActivateItemRpc")]
        [HarmonyPrefix]
        private static void PreActivateItemRpc(GrabbableObject __instance)
        {
            try
            {
                PlayerControllerB holder = __instance.playerHeldBy;
                if (holder != null && !__instance.IsOwner && ForemanPingPatch.HasGestureToCancel(holder))
                    ForemanPingPatch.CancelGestureForOtherAnimation(holder);
            }
            catch (Exception e)
            {
                LogHookFailureOnce("ActivateItemRpc", e);
            }
        }

        [HarmonyPatch(typeof(GrabbableObject), "InteractLeftRightClientRpc")]
        [HarmonyPrefix]
        private static void PreInteractLeftRightClientRpc(GrabbableObject __instance)
        {
            try
            {
                PlayerControllerB holder = __instance.playerHeldBy;
                if (holder != null && !__instance.IsOwner && ForemanPingPatch.HasGestureToCancel(holder))
                    ForemanPingPatch.CancelGestureForOtherAnimation(holder);
            }
            catch (Exception e)
            {
                LogHookFailureOnce("InteractLeftRightClientRpc", e);
            }
        }

        // Throw, place and despawn of the held item on remote copies.
        [HarmonyPatch(typeof(PlayerControllerB), "ThrowObjectClientRpc")]
        [HarmonyPrefix]
        private static void PreThrowObjectClientRpc(PlayerControllerB __instance)
        {
            try
            {
                if (!__instance.IsOwner && ForemanPingPatch.HasGestureToCancel(__instance))
                    ForemanPingPatch.CancelGestureForOtherAnimation(__instance);
            }
            catch (Exception e)
            {
                LogHookFailureOnce("ThrowObjectClientRpc", e);
            }
        }

        [HarmonyPatch(typeof(PlayerControllerB), "PlaceObjectClientRpc")]
        [HarmonyPrefix]
        private static void PrePlaceObjectClientRpc(PlayerControllerB __instance)
        {
            try
            {
                if (!__instance.IsOwner && ForemanPingPatch.HasGestureToCancel(__instance))
                    ForemanPingPatch.CancelGestureForOtherAnimation(__instance);
            }
            catch (Exception e)
            {
                LogHookFailureOnce("PlaceObjectClientRpc", e);
            }
        }

        [HarmonyPatch(typeof(PlayerControllerB), "DespawnHeldObjectClientRpc")]
        [HarmonyPrefix]
        private static void PreDespawnHeldObjectClientRpc(PlayerControllerB __instance)
        {
            try
            {
                if (!__instance.IsOwner && ForemanPingPatch.HasGestureToCancel(__instance))
                    ForemanPingPatch.CancelGestureForOtherAnimation(__instance);
            }
            catch (Exception e)
            {
                LogHookFailureOnce("DespawnHeldObjectClientRpc", e);
            }
        }

        internal static void LogHookFailureOnce(string hook, Exception e)
        {
            if (LogGate.Once("Y4NGZUpgrades.ForemanGesture.hook:" + hook, LogScope.Session))
                Plugin.Log?.LogWarning($"[ForemanGesture] {hook} hook failed; vanilla continues: {e}");
        }
    }
}

#pragma warning restore Harmony003
