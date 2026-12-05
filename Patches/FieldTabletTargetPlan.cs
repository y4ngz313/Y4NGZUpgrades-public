using System;
using System.Collections.Generic;
using System.Globalization;

namespace Y4NGZUpgrades.Patches
{
    internal enum FieldTabletTargetKind : byte { None, Turret, Landmine, SpikeTrap, BigDoor, Mainframe, Camera }

    internal struct FieldTabletTargetObservation
    {
        public FieldTabletTargetKind Kind;
        public long Id;
        public float Distance;
        public bool Armed;
        public float OfflineSecondsLeft;
        public bool DoorOpen;
        public bool DoorPowered;
    }

    internal struct FieldTabletAimInput
    {
        public float Now;
        public FieldTabletTargetObservation Aim;
        public bool PrimaryPressed;
        public bool PrimaryHeld;
        public bool BackPressed;
        public float CooldownSecondsLeft;
    }

    internal enum FieldTabletAimPhase : byte { Idle, Showing, Holding, Pending, Splicing, SpliceDone, HandBack }
    internal enum FieldTabletAimEvent : byte { None, RequestDisable, RequestDoorToggle, SpliceStarted, SpliceComplete, SpliceAborted, HoldCancelled }

    internal sealed class FieldTabletAimMachine
    {
        private float _phaseStart;
        private bool _requestedDoorOpen;
        internal FieldTabletAimPhase Phase { get; private set; }
        internal bool ShowsTarget => Phase != FieldTabletAimPhase.Idle;
        internal bool IsChannelling => Phase == FieldTabletAimPhase.Holding || Phase == FieldTabletAimPhase.Splicing;
        internal FieldTabletTargetObservation Target { get; private set; }
        internal float HoldProgress { get; private set; }
        internal float SpliceProgress { get; private set; }
        internal float SpliceSecondsLeft { get; private set; }
        // A finished splice whose dispatch found nothing to act on; SpliceDone then reads as a failure.
        internal bool SpliceFailed { get; private set; }

        internal bool ShouldScan(float now, float nextScanAt) => IsChannelling || now >= nextScanAt;

        internal FieldTabletAimEvent Step(in FieldTabletAimInput input)
        {
            if (input.Aim.Kind == FieldTabletTargetKind.None)
            {
                if (Phase == FieldTabletAimPhase.Idle)
                    return FieldTabletAimEvent.None;
                if (Phase == FieldTabletAimPhase.HandBack)
                {
                    if (input.Now >= _phaseStart + FieldTabletDeviceRule.HandBackSeconds)
                        Reset();
                    return FieldTabletAimEvent.None;
                }
                FieldTabletAimEvent cancelled = Cancellation();
                Enter(FieldTabletAimPhase.HandBack, input.Now);
                return cancelled;
            }

            if (Phase == FieldTabletAimPhase.Idle || Phase == FieldTabletAimPhase.HandBack || input.Aim.Id != Target.Id)
            {
                FieldTabletAimEvent cancelled = Cancellation();
                Target = input.Aim;
                Enter(FieldTabletAimPhase.Showing, input.Now);
                // Acquiring a target never resumes an old hold or consumes a press on another target.
                return cancelled;
            }

            Target = input.Aim;
            switch (Phase)
            {
                case FieldTabletAimPhase.Showing:
                    if (!input.PrimaryPressed)
                        break;
                    if (FieldTabletTargetPlan.IsSplice(Target.Kind))
                    {
                        Enter(FieldTabletAimPhase.Splicing, input.Now);
                        SpliceSecondsLeft = FieldTabletDeviceRule.SpliceSeconds;
                        return FieldTabletAimEvent.SpliceStarted;
                    }
                    if (Holdable(input.CooldownSecondsLeft))
                        Enter(FieldTabletAimPhase.Holding, input.Now);
                    break;
                case FieldTabletAimPhase.Holding:
                    if (!input.PrimaryHeld || !Holdable(input.CooldownSecondsLeft))
                    {
                        Enter(FieldTabletAimPhase.Showing, input.Now);
                        return FieldTabletAimEvent.HoldCancelled;
                    }
                    HoldProgress = Clamp01((input.Now - _phaseStart) / FieldTabletDeviceRule.HoldSeconds);
                    if (HoldProgress >= 1f)
                    {
                        Enter(FieldTabletAimPhase.Pending, input.Now);
                        HoldProgress = 1f;
                        _requestedDoorOpen = Target.DoorOpen;
                        return Target.Kind == FieldTabletTargetKind.BigDoor
                            ? FieldTabletAimEvent.RequestDoorToggle : FieldTabletAimEvent.RequestDisable;
                    }
                    break;
                case FieldTabletAimPhase.Pending:
                    bool observed = Target.Kind == FieldTabletTargetKind.BigDoor ? Target.DoorOpen != _requestedDoorOpen
                        : Target.OfflineSecondsLeft > 0f || !Target.Armed;
                    if (observed || input.Now >= _phaseStart + FieldTabletDeviceRule.PendingTimeoutSeconds)
                        Enter(FieldTabletAimPhase.Showing, input.Now);
                    break;
                case FieldTabletAimPhase.Splicing:
                    if (input.BackPressed)
                    {
                        Enter(FieldTabletAimPhase.Showing, input.Now);
                        return FieldTabletAimEvent.SpliceAborted;
                    }
                    SpliceProgress = Clamp01((input.Now - _phaseStart) / FieldTabletDeviceRule.SpliceSeconds);
                    SpliceSecondsLeft = Math.Max(0f, _phaseStart + FieldTabletDeviceRule.SpliceSeconds - input.Now);
                    if (SpliceProgress >= 1f)
                    {
                        Enter(FieldTabletAimPhase.SpliceDone, input.Now);
                        SpliceProgress = 1f;
                        return FieldTabletAimEvent.SpliceComplete;
                    }
                    break;
                case FieldTabletAimPhase.SpliceDone:
                    if (input.Now >= _phaseStart + FieldTabletDeviceRule.SpliceDoneSeconds)
                        Enter(FieldTabletAimPhase.Showing, input.Now);
                    break;
            }
            return FieldTabletAimEvent.None;
        }

        internal void OnHostResult()
        {
            if (Phase == FieldTabletAimPhase.Pending)
                Enter(FieldTabletAimPhase.Showing, 0f);
        }

        // The runtime calls this on the SpliceComplete frame when the splice could not be applied.
        internal void OnSpliceFailed()
        {
            if (Phase == FieldTabletAimPhase.SpliceDone)
                SpliceFailed = true;
        }

        internal void Reset()
        {
            Target = default;
            _requestedDoorOpen = false;
            Enter(FieldTabletAimPhase.Idle, 0f);
        }

        private bool Holdable(float cooldown)
            => Target.Kind == FieldTabletTargetKind.BigDoor ? Target.DoorPowered
                : FieldTabletTargetPlan.IsDevice(Target.Kind) && Target.Armed && Target.OfflineSecondsLeft <= 0f && cooldown <= 0f;

        private FieldTabletAimEvent Cancellation()
            => Phase == FieldTabletAimPhase.Holding ? FieldTabletAimEvent.HoldCancelled
                : Phase == FieldTabletAimPhase.Splicing ? FieldTabletAimEvent.SpliceAborted : FieldTabletAimEvent.None;

        private void Enter(FieldTabletAimPhase phase, float now)
        {
            Phase = phase;
            _phaseStart = now;
            HoldProgress = 0f;
            SpliceProgress = 0f;
            SpliceSecondsLeft = 0f;
            SpliceFailed = false;
        }

        private static float Clamp01(float value) => Math.Max(0f, Math.Min(1f, value));
    }

    internal struct FieldTabletTargetScreen
    {
        public string Name;
        public string State;
        public FieldTabletColorRole StateRole;
        public bool ShowBar;
        public float BarFill;
        public FieldTabletColorRole BarRole;
        public string Note;
        public FieldTabletColorRole NoteRole;
        public FieldTabletPromptState Legend;
        public int LegendSeconds;
        public bool WorldShowKey;
        public string WorldWord;
    }

    internal static class FieldTabletTargetPlan
    {
        private static readonly Dictionary<int, string> OfflineNotes = new Dictionary<int, string>();
        private static readonly Dictionary<int, string> CooldownNotes = new Dictionary<int, string>();
        private static readonly Dictionary<int, string> SpliceNotes = new Dictionary<int, string>();

        internal static string KindName(FieldTabletTargetKind kind)
        {
            switch (kind)
            {
                case FieldTabletTargetKind.Turret: return "TURRET";
                case FieldTabletTargetKind.Landmine: return "LANDMINE";
                case FieldTabletTargetKind.SpikeTrap: return "SPIKE TRAP";
                case FieldTabletTargetKind.BigDoor: return "BIG DOOR";
                case FieldTabletTargetKind.Mainframe: return "MAINFRAME";
                case FieldTabletTargetKind.Camera: return "CAMERA";
                default: return string.Empty;
            }
        }

        internal static bool IsDevice(FieldTabletTargetKind kind)
            => kind == FieldTabletTargetKind.Turret || kind == FieldTabletTargetKind.Landmine || kind == FieldTabletTargetKind.SpikeTrap;

        internal static bool IsSplice(FieldTabletTargetKind kind)
            => kind == FieldTabletTargetKind.Mainframe || kind == FieldTabletTargetKind.Camera;

        internal static FieldTabletTargetScreen Build(FieldTabletAimMachine machine, float cooldownSecondsLeft)
        {
            FieldTabletTargetObservation target = machine.Target;
            bool holding = machine.Phase == FieldTabletAimPhase.Holding;
            bool pending = machine.Phase == FieldTabletAimPhase.Pending;
            FieldTabletTargetScreen screen = new FieldTabletTargetScreen
            {
                Name = KindName(target.Kind), State = string.Empty, Note = string.Empty, WorldWord = string.Empty,
                StateRole = FieldTabletColorRole.Green, BarRole = FieldTabletColorRole.Green, NoteRole = FieldTabletColorRole.Dim,
                Legend = FieldTabletPromptState.TargetSpliceDone
            };
            if (IsDevice(target.Kind))
            {
                screen.State = "ARMED";
                screen.StateRole = FieldTabletColorRole.Red;
                screen.Legend = FieldTabletPromptState.TargetDisable;
                screen.WorldShowKey = true;
                screen.WorldWord = "DISABLE";
                if (holding || pending)
                {
                    screen.State = "DISABLING";
                    screen.StateRole = FieldTabletColorRole.Amber;
                    HoldBar(ref screen, machine, holding);
                }
                else if (target.OfflineSecondsLeft > 0f || !target.Armed)
                {
                    screen.State = "OFFLINE";
                    screen.StateRole = FieldTabletColorRole.Green;
                    screen.Legend = FieldTabletPromptState.TargetOffline;
                    screen.WorldShowKey = false;
                    screen.WorldWord = "OFFLINE";
                    if (target.OfflineSecondsLeft > 0f)
                    {
                        Bar(ref screen, target.OfflineSecondsLeft / FieldTabletDeviceRule.OfflineSeconds, FieldTabletColorRole.Green);
                        screen.Note = Seconds(OfflineNotes, target.OfflineSecondsLeft, "BACK ONLINE IN ");
                        screen.NoteRole = FieldTabletColorRole.Green;
                    }
                }
                else if (cooldownSecondsLeft > 0f)
                {
                    Bar(ref screen, cooldownSecondsLeft / FieldTabletDeviceRule.CooldownSeconds, FieldTabletColorRole.Amber);
                    screen.Note = Seconds(CooldownNotes, cooldownSecondsLeft, "COOLDOWN ");
                    screen.NoteRole = FieldTabletColorRole.Amber;
                    screen.Legend = FieldTabletPromptState.TargetCooldown;
                    screen.LegendSeconds = (int)Math.Ceiling(cooldownSecondsLeft);
                    screen.WorldShowKey = false;
                    screen.WorldWord = screen.Note;
                }
            }
            else if (target.Kind == FieldTabletTargetKind.BigDoor)
            {
                bool open = !target.DoorPowered || target.DoorOpen;
                screen.State = open ? "OPEN" : "CLOSED";
                screen.StateRole = open ? FieldTabletColorRole.Green : FieldTabletColorRole.Amber;
                screen.Legend = !target.DoorPowered ? FieldTabletPromptState.TargetDoorUnpowered
                    : open ? FieldTabletPromptState.TargetDoorClose : FieldTabletPromptState.TargetDoorOpen;
                screen.WorldShowKey = target.DoorPowered;
                screen.WorldWord = !target.DoorPowered ? "OPEN" : open ? "CLOSE" : "OPEN";
                if (target.DoorPowered && (holding || pending))
                    HoldBar(ref screen, machine, holding);
            }
            else if (IsSplice(target.Kind))
            {
                screen.State = "READY";
                screen.Legend = FieldTabletPromptState.TargetSplice;
                screen.WorldShowKey = true;
                screen.WorldWord = "SPLICE";
                if (machine.Phase == FieldTabletAimPhase.Splicing)
                {
                    screen.State = "SPLICING";
                    screen.StateRole = FieldTabletColorRole.Amber;
                    Bar(ref screen, machine.SpliceProgress, FieldTabletColorRole.Amber);
                    int tenths = (int)Math.Ceiling(machine.SpliceSecondsLeft * 10f);
                    if (!SpliceNotes.TryGetValue(tenths, out screen.Note))
                    {
                        screen.Note = (tenths / 10f).ToString("0.0", CultureInfo.InvariantCulture) + "S LEFT";
                        SpliceNotes.Add(tenths, screen.Note);
                    }
                    screen.NoteRole = FieldTabletColorRole.Amber;
                    screen.Legend = FieldTabletPromptState.TargetSplicing;
                    screen.WorldShowKey = false;
                    screen.WorldWord = "SPLICING";
                }
                else if (machine.Phase == FieldTabletAimPhase.SpliceDone)
                {
                    screen.State = machine.SpliceFailed ? "ACCESS FAILED"
                        : target.Kind == FieldTabletTargetKind.Camera ? "SHUTDOWN SENT" : "ACCESS GRANTED";
                    screen.StateRole = machine.SpliceFailed ? FieldTabletColorRole.Red : FieldTabletColorRole.Green;
                    Bar(ref screen, 1f, screen.StateRole);
                    screen.Legend = FieldTabletPromptState.TargetSpliceDone;
                    screen.WorldShowKey = false;
                    screen.WorldWord = string.Empty;
                }
            }
            return screen;
        }

        private static void HoldBar(ref FieldTabletTargetScreen screen, FieldTabletAimMachine machine, bool holding)
        {
            Bar(ref screen, holding ? machine.HoldProgress : 1f, FieldTabletColorRole.Amber);
            screen.Note = holding ? "KEEP HOLDING" : string.Empty;
        }

        private static void Bar(ref FieldTabletTargetScreen screen, float fill, FieldTabletColorRole role)
        {
            screen.ShowBar = true;
            screen.BarFill = Math.Max(0f, Math.Min(1f, fill));
            screen.BarRole = role;
        }

        private static string Seconds(Dictionary<int, string> cache, float seconds, string prefix)
        {
            int whole = (int)Math.Ceiling(seconds);
            if (!cache.TryGetValue(whole, out string text))
            {
                text = prefix + whole.ToString(CultureInfo.InvariantCulture) + "S";
                cache.Add(whole, text);
            }
            return text;
        }
    }
}
