using System;
using System.Collections.Generic;
using System.Reflection;
using GameNetcodeStuff;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    internal static partial class FieldTabletScreenRuntime
    {
        // Every discrete tablet command is an InputUtils action. Mouse-wheel scrolling remains an
        // analog convenience (it zooms the MAP tab and moves the DRONE selection), and input is
        // read only while the tablet is deployed.
        private static void HandleTabletInputs(PlayerControllerB player, Action fireTabletActionGesture)
        {
            // UpgradeInput.WasPressed is a raw WasPressedThisFrame with no focus guard, and the
            // tablet's bindings collide with chat and the ESC menu head-on (Enter, Backspace, the
            // arrows, LMB, and a raw Mouse.current.scroll read). Without this, submitting a chat
            // message on the OPS tab also fired the selected row - a lockdown, say. The stow
            // toggle lives in FieldOperationsTabletPatch.TickLocalPlayer and deliberately stays
            // live, so the tablet can always be put away.
            if (player != null
                && (player.isTypingChat
                    || player.inTerminalMenu
                    || (player.quickMenuManager != null && player.quickMenuManager.isMenuOpen)))
            {
                // The machine and the uplink still tick so a hold cancels, a splice keeps running
                // or aborts on target loss, and the uplink drops on leaving the facility while the
                // menu is up; only the reads are suppressed.
                StepAim(player, readInputs: false, fireTabletActionGesture);
                UpdateUplinkChannel(player);
                return;
            }

            Mouse mouse = Mouse.current;
            Gui.IngameKeybinds keybinds = Gui.Plugin.Keybinds;

            // #782: while the tablet is out this is the only read of the pilot Exit (the drone's
            // TickManualControl reads it only with the tablet stowed), so one press closes the
            // link once, with the back sound and gesture. Tablet Back shares the Backspace default;
            // this branch returns before the per-screen reads, so Back is not read in that frame.
            if (CourierDronePatch.IsLocalPilotModeActive)
            {
                // Piloting starts with no aim: the scanner is off and the machine resets.
                if (AimMachine.ShowsTarget)
                    ResetAim();
                // The pilot view takes the hands; the first frame after piloting puts the hold back.
                FieldOperationsTabletPatch.TrySetListActionReadyHold(false);
                _pilotReleasedListHold = true;
                if (_mode != TabletScreenMode.Drone)
                    _nextDynamicTextRefreshAt = 0f;
                _mode = TabletScreenMode.Drone;
                _currentTab = FieldTabletTab.Drone;
                if (Gui.UpgradeInput.WasPressed(keybinds?.DronePilotExit))
                {
                    FieldTabletAudio.PlayBack();
                    fireTabletActionGesture?.Invoke();
                    CourierDronePatch.StopLocalPilotMode(notifyOwner: false);
                    _nextDynamicTextRefreshAt = 0f;
                }
                return;
            }

            if (_pilotReleasedListHold)
            {
                _pilotReleasedListHold = false;
                FieldOperationsTabletPatch.TrySetListActionReadyHold(ActsOnRows(_mode));
            }

            if (_mode == TabletScreenMode.Boot)
                return;

            // Rule 8: while the target screen shows, only the primary action, Back (splice abort)
            // and the stow key act; tab, list, zoom and Enter reads are ignored.
            StepAim(player, readInputs: true, fireTabletActionGesture);
            if (AimMachine.ShowsTarget)
            {
                UpdateUplinkChannel(player);
                return;
            }

            bool up = Gui.UpgradeInput.WasPressed(keybinds?.TabletUp);
            bool down = Gui.UpgradeInput.WasPressed(keybinds?.TabletDown);
            bool activate = Gui.UpgradeInput.WasPressed(keybinds?.TabletActivate);
            bool back = Gui.UpgradeInput.WasPressed(keybinds?.TabletBack);
            bool previousTab = Gui.UpgradeInput.WasPressed(keybinds?.TabletPreviousTab);
            bool nextTab = Gui.UpgradeInput.WasPressed(keybinds?.TabletNextTab);

            if (previousTab || nextTab)
            {
                SwitchTab(nextTab ? 1 : -1);
                FieldTabletAudio.PlayMovement();
                fireTabletActionGesture?.Invoke();
                return;
            }

            switch (_mode)
            {
                case TabletScreenMode.Radar:
                    HandleMapInputs(mouse);
                    break;
                case TabletScreenMode.Drone:
                    HandleDroneInputs(player, mouse, up, down, activate, fireTabletActionGesture);
                    break;
                case TabletScreenMode.Ops:
                case TabletScreenMode.Crew:
                case TabletScreenMode.Facility:
                    HandleMainframeInputs(player, up, down, activate, back, fireTabletActionGesture);
                    break;
            }

            UpdateUplinkChannel(player);
        }

        private static int TabIndexForMode(TabletScreenMode mode)
            => FieldTabletLayout.TabIndexFor(ViewForMode(mode), Tabs);

        private static FieldTabletView ViewForMode(TabletScreenMode mode)
        {
            switch (mode)
            {
                case TabletScreenMode.Radar: return FieldTabletView.Map;
                case TabletScreenMode.Drone: return FieldTabletView.Drone;
                case TabletScreenMode.Ops: return FieldTabletView.Ops;
                case TabletScreenMode.Crew: return FieldTabletView.Crew;
                case TabletScreenMode.Facility:
                    return _uplinkEstablished ? FieldTabletView.Facility
                        : _uplinkChannelActive ? FieldTabletView.FacilityLinking : FieldTabletView.FacilityLink;
                default: return FieldTabletView.Boot;
            }
        }

        private static TabletScreenMode ModeForTab(FieldTabletTab tab)
        {
            switch (tab)
            {
                case FieldTabletTab.Ops: return TabletScreenMode.Ops;
                case FieldTabletTab.Facility: return TabletScreenMode.Facility;
                case FieldTabletTab.Drone: return TabletScreenMode.Drone;
                default: return LandingMode;
            }
        }

        private static void RefreshAvailableTabs()
        {
            bool facility = IsCompanyPresent();
            bool drone = CourierDroneUpgrade.IsUnlocked();
            if (_tabs != null && facility == _facilityTabPresent && drone == _droneTabPresent)
                return;
            _facilityTabPresent = facility;
            _droneTabPresent = drone;
            _tabs = FieldTabletLayout.TabsFor(facility, drone);
            FieldTabletTab resolved = FieldTabletLayout.ResolveTab(_currentTab, _tabs);
            if (resolved != _currentTab)
                EnterTab(resolved);
        }

        private static void SwitchTab(int delta)
        {
            int current = TabIndexForMode(_mode);
            int tab = FieldTabletListWindow.Wrap(current < 0 ? 0 : current, delta, Tabs.Length);
            EnterTab(Tabs[tab]);
        }

        private static void EnterTab(FieldTabletTab tab)
        {
            tab = FieldTabletLayout.ResolveTab(tab, Tabs);
            if (_mode != TabletScreenMode.Boot && tab == _currentTab)
                return;
            AbortUplink();
            _currentTab = tab;
            _mode = ModeForTab(tab);
            _mainframeView = MainframeView.Root;
            ResetListSelection();
            _commandSelection = 0;
            _commandWindowStart = 0;
            if (tab == FieldTabletTab.Ops)
                RefreshScrapCheck();
            FieldOperationsTabletPatch.TrySetListActionReadyHold(ActsOnRows(_mode));
        }

        // The tabs whose rows the player selects and runs keep the tablet raised in the action-ready
        // pose (CREW is reached from OPS).
        private static bool ActsOnRows(TabletScreenMode mode)
            => mode == TabletScreenMode.Ops || mode == TabletScreenMode.Crew
                || mode == TabletScreenMode.Facility || mode == TabletScreenMode.Drone;

        // MAP: the zoom keys or the mouse wheel; the arrow keys select nothing and zoom nothing here.
        private static void HandleMapInputs(Mouse mouse)
        {
            Gui.IngameKeybinds keybinds = Gui.Plugin.Keybinds;
            float step = FieldTabletMapZoom.MapZoomStep(
                Gui.UpgradeInput.WasPressed(keybinds?.TabletZoomIn),
                Gui.UpgradeInput.WasPressed(keybinds?.TabletZoomOut),
                mouse != null ? mouse.scroll.ReadValue().y : 0f);
            if (step == 0f)
                return;
            AdjustRadarZoom(step);
            FieldTabletAudio.PlayMovement();
        }

        private static void AdjustRadarZoom(float delta)
        {
            _radarZoom = Mathf.Clamp(_radarZoom + delta, 0.65f, 2.35f);
            _nextDynamicTextRefreshAt = 0f;
            _nextRadarRenderAt = 0f;
        }

        // DRONE: the provider's command rows, selected and run on the tab itself.
        private static void HandleDroneInputs(PlayerControllerB player, Mouse mouse, bool up, bool down, bool activate, Action fireTabletActionGesture)
        {
            if (up)
            {
                MoveCommandSelection(-1);
                FieldTabletAudio.PlayMovement();
            }
            if (down)
            {
                MoveCommandSelection(1);
                FieldTabletAudio.PlayMovement();
            }

            if (mouse != null)
            {
                float scroll = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(scroll) > 0.01f)
                {
                    MoveCommandSelection(scroll < 0f ? 1 : -1);
                    FieldTabletAudio.PlayMovement();
                }
            }

            if (!activate)
                return;

            ExecuteSelectedCommand(player, fireTabletActionGesture);
        }

        private static void ExecuteSelectedCommand(PlayerControllerB player, Action fireTabletActionGesture)
        {
            if (RefreshCommandRows() <= 0)
            {
                FieldTabletAudio.PlaySelect();
                return;
            }

            CourierDroneCommandRow entry = CommandEntries[_commandSelection];
            fireTabletActionGesture?.Invoke();
            if (!entry.Available)
            {
                FieldTabletAudio.PlaySelect();
                return;
            }

            if (CourierDroneApi.Execute(entry.Command))
            {
                if (entry.Command == CourierDroneCommand.Summon)
                    FieldTabletAudio.PlayDroneSummon();
                else
                    FieldTabletAudio.PlayDroneCommand();
                _nextDynamicTextRefreshAt = 0f;
            }
            else
            {
                FieldTabletAudio.PlaySelect();
            }
        }

        private static void MoveCommandSelection(int delta)
        {
            int count = RefreshCommandRows();
            if (count <= 0)
                return;

            _commandSelection = FieldTabletListWindow.Wrap(_commandSelection, delta, count);
            _nextDynamicTextRefreshAt = 0f;
        }

        // The DRONE rows: the provider's commands mapped through FieldTabletDronePlan into the reused
        // CommandRows, on the text tick and on every press. Returns the row count.
        private static int RefreshCommandRows()
        {
            int count = CourierDroneApi.GetCommandRows(CommandEntries);
            CommandRows.Clear();
            for (int i = 0; i < count; i++)
            {
                CourierDroneCommandRow entry = CommandEntries[i];
                CommandRows.Add(FieldTabletDronePlan.Row(entry.Label, entry.Available, entry.Locked, entry.Reason));
            }
            _commandSelection = count > 0 ? Mathf.Clamp(_commandSelection, 0, count - 1) : 0;
            _commandWindowStart = FieldTabletListWindow.Resolve(_commandWindowStart, _commandSelection, count, FieldTabletLayout.VisibleRows);
            return count;
        }

        // Enter-started uplink channel (FieldTabletFacilityPlan.UplinkSeconds); aborts on BACKSPACE, tab switch,
        // leaving the facility, or death.
        private static void UpdateUplinkChannel(PlayerControllerB player)
        {
            if (!_uplinkChannelActive)
                return;

            if (_mode != TabletScreenMode.Facility || player == null || player.isPlayerDead || !player.isInsideFactory)
            {
                AbortUplink();
                return;
            }

            _uplinkProgress += Time.deltaTime / FieldTabletFacilityPlan.UplinkSeconds;
            if (_uplinkProgress < 1f)
                return;

            _uplinkChannelActive = false;
            _uplinkProgress = 0f;
            _uplinkEstablished = true;
            ResetListSelection();
        }
    }
}
