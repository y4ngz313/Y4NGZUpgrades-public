using System;
using GameNetcodeStuff;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;
using static Y4NGZUpgrades.Patches.TerminalUiKit;

namespace Y4NGZUpgrades.Patches
{
    internal static partial class FieldTabletScreenRuntime
    {
        // #806 S6a aim to act. One scanner and one FieldTabletAimMachine serve every tab: the
        // scanner resolves the crosshair every frame while channelling, otherwise every
        // TargetScanInterval. Each frame reads the component's live state, then steps the machine;
        // the target screen, legend and world prompt all come from FieldTabletTargetPlan. The tab underneath
        // keeps its mode and selection, so hand-back returns to it untouched. A device request in
        // flight belongs to FieldTabletDeviceNet; the machine only waits for its result.
        private static readonly FieldTabletAimMachine AimMachine = new FieldTabletAimMachine();
        private static FieldTabletTargetKind _aimKind;
        private static Component _aimComponent;
        private static FieldTabletTargetScreen _targetScreen;
        private static int _aimResultSerial;

        // Not during boot, not while piloting the drone, not dead.
        private static bool CanAim(PlayerControllerB player)
            => _mode != TabletScreenMode.Boot
               && player != null
               && !player.isPlayerDead
               && !CourierDronePatch.IsLocalPilotModeActive;

        private static void RefreshAimScan(PlayerControllerB player)
        {
            if (!CanAim(player))
            {
                _aimKind = FieldTabletTargetKind.None;
                _aimComponent = null;
                return;
            }

            float time = Time.unscaledTime;
            if (!AimMachine.ShouldScan(time, _nextTargetScanAt))
                return;

            _nextTargetScanAt = time + TargetScanInterval;
            TryFindAimTarget(player, out FieldTabletTargetKind kind, out Component component);
            _aimKind = kind;
            _aimComponent = component;
        }

        // The scanned component's live state this frame. A destroyed component or a spent landmine
        // is no target, which the machine reads as the aim leaving.
        private static FieldTabletTargetObservation ObserveAim(PlayerControllerB player)
        {
            Component component = _aimComponent;
            if (_aimKind == FieldTabletTargetKind.None || component == null)
                return default;

            FieldTabletTargetObservation aim = new FieldTabletTargetObservation
            {
                Kind = _aimKind,
                Id = component.GetInstanceID()
            };
            Camera camera = player != null ? player.gameplayCamera : null;
            if (camera != null)
                aim.Distance = Vector3.Distance(camera.transform.position, component.transform.position);
            switch (_aimKind)
            {
                case FieldTabletTargetKind.Turret:
                    Turret turret = (Turret)component;
                    aim.Armed = turret.turretActive;
                    aim.OfflineSecondsLeft = FieldTabletDeviceNet.OfflineSecondsLeft(turret);
                    break;
                case FieldTabletTargetKind.Landmine:
                    Landmine mine = (Landmine)component;
                    if (mine.hasExploded)
                        return default;
                    aim.Armed = mine.mineActivated;
                    aim.OfflineSecondsLeft = FieldTabletDeviceNet.OfflineSecondsLeft(mine);
                    break;
                case FieldTabletTargetKind.SpikeTrap:
                    SpikeRoofTrap spikes = (SpikeRoofTrap)component;
                    aim.Armed = spikes.trapActive;
                    aim.OfflineSecondsLeft = FieldTabletDeviceNet.OfflineSecondsLeft(spikes);
                    break;
                case FieldTabletTargetKind.BigDoor:
                    TerminalAccessibleObject door = (TerminalAccessibleObject)component;
                    aim.DoorOpen = door.isDoorOpen;
                    aim.DoorPowered = door.isPoweredOn;
                    break;
            }
            return aim;
        }

        // Once per frame while the tablet is up and past boot. readInputs is false while chat or a
        // menu has focus: the machine still steps (a hold then cancels, a splice keeps running).
        private static void StepAim(PlayerControllerB player, bool readInputs, Action fireTabletActionGesture)
        {
            int serial = FieldTabletDeviceNet.ResultSerial;
            if (serial != _aimResultSerial)
            {
                _aimResultSerial = serial;
                AimMachine.OnHostResult();
            }

            Gui.IngameKeybinds keybinds = Gui.Plugin.Keybinds;
            float cooldown = FieldTabletDeviceNet.CooldownSecondsLeft;
            FieldTabletAimInput input = new FieldTabletAimInput
            {
                Now = Time.unscaledTime,
                Aim = ObserveAim(player),
                CooldownSecondsLeft = cooldown
            };
            if (readInputs)
            {
                input.PrimaryPressed = Gui.UpgradeInput.WasPressed(keybinds?.TabletPrimaryAction);
                input.PrimaryHeld = Gui.UpgradeInput.IsPressed(keybinds?.TabletPrimaryAction);
                input.BackPressed = Gui.UpgradeInput.WasPressed(keybinds?.TabletBack);
            }

            bool showed = AimMachine.ShowsTarget;
            FieldTabletAimEvent aimEvent = AimMachine.Step(input);
            if (aimEvent != FieldTabletAimEvent.None)
                HandleAimEvent(aimEvent, fireTabletActionGesture);

            _targetScreen = AimMachine.ShowsTarget ? FieldTabletTargetPlan.Build(AimMachine, cooldown) : default;
            // The header and the tab underneath redraw on the frame the target screen comes or goes.
            if (showed != AimMachine.ShowsTarget)
                _nextDynamicTextRefreshAt = 0f;
        }

        // Events that need the component only fire while the aim is on the machine's target, so
        // the scanned component is that target's.
        private static void HandleAimEvent(FieldTabletAimEvent aimEvent, Action fireTabletActionGesture)
        {
            FieldTabletTargetKind kind = AimMachine.Target.Kind;
            Component component = _aimComponent;
            switch (aimEvent)
            {
                case FieldTabletAimEvent.RequestDisable:
                    if (!FieldTabletDeviceNet.RequestDisable(DeviceKindFor(kind), component as NetworkBehaviour))
                        Plugin.Log?.LogDebug("[Field Tablet] disable request not sent (no network or device not spawned)");
                    FieldTabletAudio.PlaySelect();
                    fireTabletActionGesture?.Invoke();
                    break;
                case FieldTabletAimEvent.RequestDoorToggle:
                    if (!FieldTabletDeviceNet.RequestDoorToggle(component as TerminalAccessibleObject))
                        Plugin.Log?.LogDebug("[Field Tablet] door request not sent (no network or door not spawned)");
                    FieldTabletAudio.PlaySelect();
                    fireTabletActionGesture?.Invoke();
                    break;
                case FieldTabletAimEvent.SpliceStarted:
                    FieldTabletAudio.PlayHack();
                    fireTabletActionGesture?.Invoke();
                    break;
                case FieldTabletAimEvent.SpliceComplete:
                    CompleteSplice(kind, component);
                    break;
                case FieldTabletAimEvent.SpliceAborted:
                case FieldTabletAimEvent.HoldCancelled:
                    FieldTabletAudio.PlayBack();
                    break;
            }
        }

        private static void CompleteSplice(FieldTabletTargetKind kind, Component component)
        {
            if (component == null || !TryApplySplice(kind, component))
            {
                // Nothing was sent: the result linger reads ACCESS FAILED instead of a success.
                AimMachine.OnSpliceFailed();
                Plugin.Log?.LogDebug("[Field Tablet] splice found no handler on " + FieldTabletTargetPlan.KindName(kind));
            }
        }

        private static FieldTabletDeviceKind DeviceKindFor(FieldTabletTargetKind kind)
        {
            switch (kind)
            {
                case FieldTabletTargetKind.Turret: return FieldTabletDeviceKind.Turret;
                case FieldTabletTargetKind.Landmine: return FieldTabletDeviceKind.Landmine;
                case FieldTabletTargetKind.SpikeTrap: return FieldTabletDeviceKind.SpikeTrap;
                default: return FieldTabletDeviceKind.None;
            }
        }

        // Tablet open, stow/Destroy, death, pilot start, EndOfGame and disconnect. The world
        // reticle's tablet request is derived from the machine, so it drops with it.
        private static void ResetAim()
        {
            AimMachine.Reset();
            _aimKind = FieldTabletTargetKind.None;
            _aimComponent = null;
            _targetScreen = default;
            _aimResultSerial = FieldTabletDeviceNet.ResultSerial;
            _nextTargetScanAt = 0f;
        }

        // Screen/Target over the tab it was raised from: name, state, bar, note.
        private static void RenderTabletTargetView()
        {
            ShowBody(ScreenBody.Target);
            Gui.TargetView view = _view.Target;
            FieldTabletTargetScreen screen = _targetScreen;
            SetTextIfChanged(view.Name, screen.Name);
            SetTextIfChanged(view.State, screen.State);
            SetColorIfChanged(view.State, ResolveColor(screen.StateRole));

            SetActiveIfChanged(view.Bar.Bar, screen.ShowBar);
            if (screen.ShowBar)
            {
                Image fill = view.Bar.Fill;
                if (fill.fillAmount != screen.BarFill)
                    fill.fillAmount = screen.BarFill;
                SetColorIfChanged(fill, ResolveColor(screen.BarRole));
            }

            bool note = !string.IsNullOrEmpty(screen.Note);
            SetActiveIfChanged(view.Note.gameObject, note);
            if (!note)
                return;
            SetTextIfChanged(view.Note, screen.Note);
            SetColorIfChanged(view.Note, ResolveColor(screen.NoteRole));
        }
    }
}
