using System;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    [HarmonyPatch]
    internal static class TurretHackerPatch
    {
        private static float _doorHackHold;
        // True while this patch has written vanilla's hold ring for a door, so the ring is
        // cleared once when the door stops being the target instead of every frame.
        private static bool _doorRingShown;
        // The locked door the last hover-tip pass confirmed as vanilla's own interaction hit, and
        // the frame it did so. TickDoorHack acts on this door and nothing else.
        private static DoorLock _confirmedDoor;
        private static int _confirmedDoorFrame = -1;
        // One-entry trigger -> door cache: the hovered trigger only changes when the view does.
        private static InteractTrigger _hoverTrigger;
        private static DoorLock _hoverDoor;

        // Cached prompt string: the door tick runs every frame, so the interpolated label is
        // rebuilt only when the bound Interact key actually changes.
        private static string _promptInteractLabel;
        private static string _doorPromptText;
        private static float _nextPromptRefresh;

        /// <summary>
        /// A door hold in progress when the session ends is dropped with it.
        /// </summary>
        internal static void OnDisconnected()
        {
            ResetDoorHack();
        }

        // Per-round reset, dispatched by RoundLifecycle.RoundStarted. It used to postfix
        // StartOfRound.StartGame, which never runs on a client (#214).
        internal static void OnRoundStarted()
        {
            ResetDoorHack();
        }

        internal static void OnEndOfGame()
        {
            ResetDoorHack();
        }

        internal static void TickLocalPlayer(PlayerControllerB player)
        {
            if (!LocalPlayerCheck.IsLocal(player))
                return;

            TickDoorHack(player);
        }

        /// <summary>
        /// Rebuilds the door hold prompt only when the bound Interact key changes; it is read
        /// from a per-frame postfix.
        /// </summary>
        private static void RefreshPromptStrings()
        {
            // DisplayLabel() itself allocates (InputAction.GetBindingDisplayString), and a
            // rebind cannot happen mid-hold, so polling it twice a second is plenty.
            if (_doorPromptText != null && Time.unscaledTime < _nextPromptRefresh)
                return;

            _nextPromptRefresh = Time.unscaledTime + 0.5f;
            string interact = UpgradeInteractInput.DisplayLabel();
            if (string.Equals(interact, _promptInteractLabel, StringComparison.Ordinal)
                && _doorPromptText != null)
            {
                return;
            }

            _promptInteractLabel = interact;
            _doorPromptText = $"Hold [{interact}] to unlock door";
        }

        private static string ResolveDoorPromptText()
        {
            RefreshPromptStrings();
            return _doorPromptText;
        }

        // -----------------------------------------------------------------------
        // RANK 1 - LOCKED-DOOR UNLOCK (vanilla DoorLock; hold-interact, no key)
        // -----------------------------------------------------------------------

        /// <summary>
        /// The rank 1 prompt is vanilla's own cursor tip. Vanilla has just written the locked
        /// trigger's disabled tip and its key-label replacement, so this runs after both. It also
        /// confirms the door for TickDoorHack: vanilla leaves hoveringOverTrigger stale whenever
        /// its interact ray lands on a PhysicsProp, so the hover alone would let one held interact
        /// both grab the scrap in front of a locked door and unlock the door behind it.
        /// </summary>
        [HarmonyPatch(typeof(PlayerControllerB), "SetHoverTipAndCurrentInteractTrigger")]
        [HarmonyPostfix]
        private static void PostSetHoverTip(PlayerControllerB __instance)
        {
            if (!LocalPlayerCheck.IsLocal(__instance))
                return;

            // This runs in LateUpdate, after the hovered trigger changed for the frame. Dropping
            // the ring here keeps the next ClickHoldInteraction on another trigger from filling
            // on top of the door's leftover hold.
            DoorLock door = ResolveHoveredLockedDoor(__instance);
            // Vanilla writes a trigger's disabled tip only when this frame's interaction hit is
            // that trigger, whichever ray found it (Portal Gun swaps in its own), so the text is
            // the confirmation; a prop hit, a miss or a skipped pass leaves other text behind.
            string disabledTip = door != null ? __instance.hoveringOverTrigger.disabledHoverTip : null;
            if (string.IsNullOrEmpty(disabledTip)
                || __instance.cursorTip == null
                || !string.Equals(__instance.cursorTip.text, disabledTip, StringComparison.Ordinal))
            {
                ResetDoorHack();
                return;
            }

            __instance.cursorTip.text = ResolveDoorPromptText();
            _confirmedDoor = door;
            _confirmedDoorFrame = Time.frameCount;
        }

        private static void TickDoorHack(PlayerControllerB player)
        {
            // Update runs before LateUpdate, so the confirmation to act on is last frame's. An
            // older stamp means vanilla's hover pass did not run or did not end on this door.
            DoorLock door = _confirmedDoor;
            if (door == null
                || _confirmedDoorFrame < Time.frameCount - 1
                || !door.isLocked
                || door.isPickingLock
                || !CanHackDoorsNow(player))
            {
                ResetDoorHack();
                return;
            }

            if (UpgradeInteractInput.IsHeld())
            {
                _doorHackHold += Time.deltaTime;
                if (_doorHackHold >= TurretHackerUpgrade.HACK_HOLD_SECONDS)
                {
                    // Mirrors the vanilla lockpicker finish: unlock locally, then
                    // UnlockDoorServerRpc relays the unlock to everyone else.
                    door.UnlockDoorSyncWithServer();
                    EmployeeStatistics.RecordDeviceHacked(door);
                    ResetDoorHack();
                    return;
                }
            }
            else
            {
                _doorHackHold = Mathf.MoveTowards(_doorHackHold, 0f, Time.deltaTime * 2f);
            }

            ShowDoorHackRing();
        }

        // The door hold reads vanilla Interact, which shares E with the drone pilot's Lift.
        private static bool CanHackDoorsNow(PlayerControllerB player) =>
            CanUse(player) && !player.inTerminalMenu && !CourierDronePatch.IsLocalInputCaptured
            && TurretHackerUpgrade.CanHackDoors();

        /// <summary>
        /// The locked, not-picked door whose own trigger vanilla is hovering. The door is found
        /// the way vanilla's key finds it: a DoorLock on the trigger, else the trigger's
        /// TriggerPointToDoor, because the glass double doors keep their triggers outside the
        /// DoorLock's hierarchy.
        /// </summary>
        private static DoorLock ResolveHoveredLockedDoor(PlayerControllerB player)
        {
            // DoorLock.LockDoor makes the triggers non-interactable, which also keeps vanilla's
            // own hold off them and the lookups below off every ordinary hover.
            InteractTrigger hovered = player.hoveringOverTrigger;
            if (hovered == null || hovered.interactable || !CanHackDoorsNow(player))
                return null;

            if (hovered != _hoverTrigger)
            {
                _hoverTrigger = hovered;
                _hoverDoor = hovered.GetComponent<DoorLock>();
                if (_hoverDoor == null)
                {
                    TriggerPointToDoor pointer = hovered.GetComponent<TriggerPointToDoor>();
                    _hoverDoor = pointer != null ? pointer.pointToDoor : null;
                }
            }

            DoorLock door = _hoverDoor;
            return door != null
                && (door.doorTrigger == hovered || door.doorTriggerB == hovered)
                && door.isLocked
                && !door.isPickingLock
                ? door
                : null;
        }

        /// <summary>
        /// Drives vanilla's hold ring. The locked trigger is not interactable, so vanilla's
        /// ClickHoldInteraction zeroes holdFillAmount earlier in this same Update; writing it
        /// after vanilla is what keeps HUDManager fading the ring in.
        /// </summary>
        private static void ShowDoorHackRing()
        {
            if (_doorHackHold <= 0f)
            {
                ClearDoorHackRing();
                return;
            }

            HUDManager hud = HUDManager.Instance;
            if (hud == null)
                return;

            hud.holdFillAmount = _doorHackHold;
            if (hud.holdInteractionFillAmount != null)
                hud.holdInteractionFillAmount.fillAmount = _doorHackHold / TurretHackerUpgrade.HACK_HOLD_SECONDS;
            _doorRingShown = true;
        }

        private static void ResetDoorHack()
        {
            _doorHackHold = 0f;
            _confirmedDoor = null;
            ClearDoorHackRing();
        }

        private static void ClearDoorHackRing()
        {
            if (!_doorRingShown)
                return;

            _doorRingShown = false;
            HUDManager hud = HUDManager.Instance;
            if (hud == null)
                return;

            hud.holdFillAmount = 0f;
            if (hud.holdInteractionFillAmount != null)
                hud.holdInteractionFillAmount.fillAmount = 0f;
        }

        private static bool CanUse(PlayerControllerB player)
        {
            if (player == null || player.isPlayerDead || player.isTypingChat)
                return false;
            if (player.quickMenuManager != null && player.quickMenuManager.isMenuOpen)
                return false;
            if (player.inSpecialInteractAnimation)
                return false;
            return true;
        }
    }
}
