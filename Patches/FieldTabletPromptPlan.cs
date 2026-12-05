using System;

namespace Y4NGZUpgrades.Patches
{
    internal enum FieldTabletPromptState
    {
        Stowed, Boot, Map,
        OpsRun, OpsOpen, OpsInfo,
        Crew, CrewNoLocate,
        FacilityLink, FacilityLinkUnavailable, FacilityLinking, Facility, FacilityLocked,
        FacilityCameras, FacilityCamerasLocked, FacilityStashCodes,
        Drone, DroneLocked, DronePilot,
        TargetDisable, TargetOffline, TargetCooldown, TargetDoorOpen, TargetDoorClose, TargetDoorUnpowered,
        TargetSplice, TargetSplicing, TargetSpliceDone
    }

    internal enum FieldTabletLegendKind : byte { Action, DimAction, Status }

    internal struct FieldTabletLegendEntry
    {
        public string[] Keys;
        public string Word;
        public FieldTabletLegendKind Kind;
        public FieldTabletColorRole WordRole;
    }

    /// <summary>
    /// Display labels for every tablet binding and every drone pilot binding, already resolved
    /// from the live keybinds. Plain strings so the plan stays Unity-free and a console check can
    /// drive it.
    /// </summary>
    internal readonly struct FieldTabletPromptLabels : IEquatable<FieldTabletPromptLabels>
    {
        /// <summary>The fallbacks UpgradeInput.DisplayLabel uses for the default bindings.</summary>
        internal static readonly FieldTabletPromptLabels Defaults = new FieldTabletPromptLabels(
            "Y", "LEFT", "RIGHT", "UP", "DOWN", "ENTER", "LMB", "BKSP", "=", "-",
            "W/A/S/D", "SPACE", "CTRL", "LMB", "E", "BKSP");

        internal readonly string Tablet;
        internal readonly string PreviousTab;
        internal readonly string NextTab;
        internal readonly string Up;
        internal readonly string Down;
        internal readonly string Activate;
        internal readonly string Primary;
        internal readonly string Back;
        internal readonly string ZoomIn;
        internal readonly string ZoomOut;
        // Drone pilot: vanilla's Move composite, then the five pilot actions.
        internal readonly string PilotMove;
        internal readonly string PilotAscend;
        internal readonly string PilotDescend;
        internal readonly string PilotFlame;
        internal readonly string PilotLift;
        internal readonly string PilotExit;

        internal FieldTabletPromptLabels(
            string tablet,
            string previousTab,
            string nextTab,
            string up,
            string down,
            string activate,
            string primary,
            string back,
            string zoomIn,
            string zoomOut,
            string pilotMove,
            string pilotAscend,
            string pilotDescend,
            string pilotFlame,
            string pilotLift,
            string pilotExit)
        {
            Tablet = tablet;
            PreviousTab = previousTab;
            NextTab = nextTab;
            Up = up;
            Down = down;
            Activate = activate;
            Primary = primary;
            Back = back;
            ZoomIn = zoomIn;
            ZoomOut = zoomOut;
            PilotMove = pilotMove;
            PilotAscend = pilotAscend;
            PilotDescend = pilotDescend;
            PilotFlame = pilotFlame;
            PilotLift = pilotLift;
            PilotExit = pilotExit;
        }

        internal static bool IsArrow(string label)
            => label == "LEFT" || label == "RIGHT" || label == "UP" || label == "DOWN";

        public bool Equals(FieldTabletPromptLabels other)
        {
            return string.Equals(Tablet, other.Tablet, StringComparison.Ordinal)
                   && string.Equals(PreviousTab, other.PreviousTab, StringComparison.Ordinal)
                   && string.Equals(NextTab, other.NextTab, StringComparison.Ordinal)
                   && string.Equals(Up, other.Up, StringComparison.Ordinal)
                   && string.Equals(Down, other.Down, StringComparison.Ordinal)
                   && string.Equals(Activate, other.Activate, StringComparison.Ordinal)
                   && string.Equals(Primary, other.Primary, StringComparison.Ordinal)
                   && string.Equals(Back, other.Back, StringComparison.Ordinal)
                   && string.Equals(ZoomIn, other.ZoomIn, StringComparison.Ordinal)
                   && string.Equals(ZoomOut, other.ZoomOut, StringComparison.Ordinal)
                   && string.Equals(PilotMove, other.PilotMove, StringComparison.Ordinal)
                   && string.Equals(PilotAscend, other.PilotAscend, StringComparison.Ordinal)
                   && string.Equals(PilotDescend, other.PilotDescend, StringComparison.Ordinal)
                   && string.Equals(PilotFlame, other.PilotFlame, StringComparison.Ordinal)
                   && string.Equals(PilotLift, other.PilotLift, StringComparison.Ordinal)
                   && string.Equals(PilotExit, other.PilotExit, StringComparison.Ordinal);
        }

        public override bool Equals(object obj)
        {
            return obj is FieldTabletPromptLabels other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 31 + (Tablet?.GetHashCode() ?? 0);
                hash = hash * 31 + (PreviousTab?.GetHashCode() ?? 0);
                hash = hash * 31 + (NextTab?.GetHashCode() ?? 0);
                hash = hash * 31 + (Up?.GetHashCode() ?? 0);
                hash = hash * 31 + (Down?.GetHashCode() ?? 0);
                hash = hash * 31 + (Activate?.GetHashCode() ?? 0);
                hash = hash * 31 + (Primary?.GetHashCode() ?? 0);
                hash = hash * 31 + (Back?.GetHashCode() ?? 0);
                hash = hash * 31 + (ZoomIn?.GetHashCode() ?? 0);
                hash = hash * 31 + (ZoomOut?.GetHashCode() ?? 0);
                hash = hash * 31 + (PilotMove?.GetHashCode() ?? 0);
                hash = hash * 31 + (PilotAscend?.GetHashCode() ?? 0);
                hash = hash * 31 + (PilotDescend?.GetHashCode() ?? 0);
                hash = hash * 31 + (PilotFlame?.GetHashCode() ?? 0);
                hash = hash * 31 + (PilotLift?.GetHashCode() ?? 0);
                hash = hash * 31 + (PilotExit?.GetHashCode() ?? 0);
                return hash;
            }
        }
    }

    /// <summary>One rebind-aware source for the tablet legend, HUD tips and drone pilot HUD.</summary>
    internal sealed class FieldTabletPromptPlan
    {
        internal const string PilotLookKey = "MOUSE";
        internal const string MapZoomWheelKey = "WHEEL";
        private static readonly int StateCount = Enum.GetValues(typeof(FieldTabletPromptState)).Length;
        private static readonly string[] CooldownWords = new string[100];
        private static FieldTabletPromptLabels _pilotLabels;
        private static string[] _pilotLines;
        private readonly FieldTabletLegendEntry[][] _legends = new FieldTabletLegendEntry[StateCount][];
        private readonly string[][] _blocks = new string[StateCount][];
        private readonly FieldTabletLegendEntry[][] _cooldownLegends = new FieldTabletLegendEntry[100][];
        private readonly string[][] _cooldownBlocks = new string[100][];
        private FieldTabletPromptLabels _labels;
        private bool _built;
        private string _stow;
        private string _worldKey;

        internal string WorldKey
        {
            get
            {
                EnsureLabels();
                return _worldKey;
            }
        }

        internal bool SetLabels(in FieldTabletPromptLabels labels)
        {
            if (_built && _labels.Equals(labels))
                return false;
            if (!_built || !string.Equals(_labels.Primary, labels.Primary, StringComparison.Ordinal))
                _worldKey = "[" + labels.Primary + "]";
            _labels = labels;
            _stow = "Tablet: [" + labels.Tablet + "] Stow";
            Array.Clear(_legends, 0, _legends.Length);
            Array.Clear(_blocks, 0, _blocks.Length);
            Array.Clear(_cooldownLegends, 0, _cooldownLegends.Length);
            Array.Clear(_cooldownBlocks, 0, _cooldownBlocks.Length);
            _built = true;
            return true;
        }

        internal FieldTabletLegendEntry[] GetLegend(FieldTabletPromptState state, int seconds = 0)
        {
            EnsureLabels();
            if (state == FieldTabletPromptState.TargetCooldown)
            {
                seconds = Math.Max(0, Math.Min(99, seconds));
                if (_cooldownLegends[seconds] == null)
                {
                    if (CooldownWords[seconds] == null)
                        CooldownWords[seconds] = "COOLDOWN " + seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + "S";
                    _cooldownLegends[seconds] = new[]
                    {
                        Entry(CooldownWords[seconds], FieldTabletLegendKind.Status, FieldTabletColorRole.Amber, _labels.Primary)
                    };
                }
                return _cooldownLegends[seconds];
            }
            return _legends[(int)state] ?? (_legends[(int)state] = ComposeLegend(state, _labels));
        }

        internal string[] GetLines(FieldTabletPromptState state, int seconds = 0)
        {
            EnsureLabels();
            if (state == FieldTabletPromptState.TargetCooldown)
            {
                seconds = Math.Max(0, Math.Min(99, seconds));
                return _cooldownBlocks[seconds] ?? (_cooldownBlocks[seconds] = Render(GetLegend(state, seconds), _stow));
            }
            if (_blocks[(int)state] == null)
                _blocks[(int)state] = state == FieldTabletPromptState.Stowed
                    ? new[] { "Tablet: [" + _labels.Tablet + "]" } : Render(GetLegend(state), _stow);
            return _blocks[(int)state];
        }

        internal static string[] PilotControlLines(in FieldTabletPromptLabels labels)
        {
            if (_pilotLines == null || !_pilotLabels.Equals(labels))
            {
                _pilotLabels = labels;
                _pilotLines = Render(ComposeLegend(FieldTabletPromptState.DronePilot, labels), null);
            }
            return _pilotLines;
        }

        private void EnsureLabels()
        {
            if (!_built)
                SetLabels(FieldTabletPromptLabels.Defaults);
        }

        private static FieldTabletLegendEntry[] ComposeLegend(FieldTabletPromptState state, in FieldTabletPromptLabels labels)
        {
            switch (state)
            {
                case FieldTabletPromptState.Stowed:
                case FieldTabletPromptState.Boot:
                case FieldTabletPromptState.TargetSpliceDone:
                    return Array.Empty<FieldTabletLegendEntry>();
                case FieldTabletPromptState.Map:
                    return new[] { Action("ZOOM", MapZoomWheelKey, labels.ZoomIn, labels.ZoomOut), Tabs(labels) };
                case FieldTabletPromptState.OpsRun:
                case FieldTabletPromptState.OpsOpen:
                case FieldTabletPromptState.OpsInfo:
                    return new[] { Choose(labels), Available(state != FieldTabletPromptState.OpsInfo,
                        state == FieldTabletPromptState.OpsOpen ? "OPEN" : "RUN", labels.Activate), Tabs(labels) };
                case FieldTabletPromptState.Crew:
                case FieldTabletPromptState.CrewNoLocate:
                    return new[] { Choose(labels), Available(state == FieldTabletPromptState.Crew, "LOCATE", labels.Activate),
                        Action("BACK", labels.Back), Tabs(labels) };
                case FieldTabletPromptState.FacilityLink:
                case FieldTabletPromptState.FacilityLinkUnavailable:
                    return new[] { Available(state == FieldTabletPromptState.FacilityLink, "LINK", labels.Activate), Tabs(labels) };
                case FieldTabletPromptState.FacilityLinking:
                    return new[] { Action("CANCEL", labels.Back), Tabs(labels) };
                case FieldTabletPromptState.Facility:
                case FieldTabletPromptState.FacilityLocked:
                    return new[] { Choose(labels), Available(state == FieldTabletPromptState.Facility, "RUN", labels.Activate), Tabs(labels) };
                case FieldTabletPromptState.FacilityCameras:
                case FieldTabletPromptState.FacilityCamerasLocked:
                    return new[] { Choose(labels), Available(state == FieldTabletPromptState.FacilityCameras, "OFF", labels.Activate),
                        Action("BACK", labels.Back), Tabs(labels) };
                case FieldTabletPromptState.FacilityStashCodes:
                    return new[] { Choose(labels), Action("BACK", labels.Back), Tabs(labels) };
                case FieldTabletPromptState.Drone:
                case FieldTabletPromptState.DroneLocked:
                    return new[] { Choose(labels), Available(state == FieldTabletPromptState.Drone, "RUN", labels.Activate), Tabs(labels) };
                case FieldTabletPromptState.DronePilot:
                    return new[]
                    {
                        Action("FLY", labels.PilotMove), Action("LOOK", PilotLookKey),
                        Action("UP/DOWN", labels.PilotAscend, labels.PilotDescend), Action("FLAME", labels.PilotFlame),
                        Action("LIFT", labels.PilotLift), Action("EXIT LINK", labels.PilotExit)
                    };
                case FieldTabletPromptState.TargetDisable:
                    return new[] { Action("HOLD TO DISABLE", labels.Primary) };
                case FieldTabletPromptState.TargetOffline:
                    return new[] { Entry("ALREADY OFFLINE", FieldTabletLegendKind.Status, FieldTabletColorRole.Dim, labels.Primary) };
                case FieldTabletPromptState.TargetDoorOpen:
                    return new[] { Action("HOLD TO OPEN", labels.Primary) };
                case FieldTabletPromptState.TargetDoorClose:
                    return new[] { Action("HOLD TO CLOSE", labels.Primary) };
                case FieldTabletPromptState.TargetDoorUnpowered:
                    return new[] { Available(false, "HOLD TO CLOSE", labels.Primary) };
                case FieldTabletPromptState.TargetSplice:
                    return new[] { Action("SPLICE", labels.Primary) };
                case FieldTabletPromptState.TargetSplicing:
                    return new[] { Action("ABORT", labels.Back) };
                default:
                    throw new ArgumentOutOfRangeException(nameof(state), state, "No tablet legend for this state.");
            }
        }

        private static FieldTabletLegendEntry Choose(in FieldTabletPromptLabels labels) => Action("CHOOSE", labels.Up, labels.Down);
        private static FieldTabletLegendEntry Tabs(in FieldTabletPromptLabels labels) => Action("TABS", labels.PreviousTab, labels.NextTab);
        private static FieldTabletLegendEntry Action(string word, params string[] keys)
            => Entry(word, FieldTabletLegendKind.Action, FieldTabletColorRole.Green, keys);
        private static FieldTabletLegendEntry Available(bool enabled, string word, string key)
            => Entry(word, enabled ? FieldTabletLegendKind.Action : FieldTabletLegendKind.DimAction,
                enabled ? FieldTabletColorRole.Green : FieldTabletColorRole.Dim, key);
        private static FieldTabletLegendEntry Entry(string word, FieldTabletLegendKind kind, FieldTabletColorRole role, params string[] keys)
            => new FieldTabletLegendEntry { Keys = keys, Word = word, Kind = kind, WordRole = role };

        private static string[] Render(FieldTabletLegendEntry[] entries, string first)
        {
            int count = first == null ? 0 : 1;
            for (int i = 0; i < entries.Length; i++)
                if (entries[i].Kind != FieldTabletLegendKind.DimAction)
                    count++;
            string[] lines = new string[count];
            int next = 0;
            if (first != null)
                lines[next++] = first;
            for (int i = 0; i < entries.Length; i++)
            {
                FieldTabletLegendEntry entry = entries[i];
                if (entry.Kind == FieldTabletLegendKind.DimAction)
                    continue;
                string word = entry.Word.Substring(0, 1) + entry.Word.Substring(1).ToLowerInvariant();
                lines[next++] = entry.Kind == FieldTabletLegendKind.Status ? word
                    : "[" + string.Join("/", entry.Keys) + "] " + word;
            }
            return lines;
        }
    }

    internal static class FieldTabletLegendRules
    {
        internal static FieldTabletPromptState Ops(in FieldTabletRowSpec selected)
            => selected.Action == FieldTabletRowAction.ScrapCheck ? FieldTabletPromptState.OpsRun
                : selected.Action == FieldTabletRowAction.OpenCrew ? FieldTabletPromptState.OpsOpen : FieldTabletPromptState.OpsInfo;

        internal static FieldTabletPromptState Crew(in FieldTabletCrewRowSpec selected)
            => selected.CanLocate ? FieldTabletPromptState.Crew : FieldTabletPromptState.CrewNoLocate;

        internal static FieldTabletPromptState Facility(in FieldTabletFacilityInputs inputs, in FieldTabletRowSpec selected)
        {
            if (inputs.Uplink == FieldTabletUplinkPhase.None)
                return selected.Action == FieldTabletRowAction.EstablishUplink && selected.Enabled
                    ? FieldTabletPromptState.FacilityLink : FieldTabletPromptState.FacilityLinkUnavailable;
            if (inputs.Uplink == FieldTabletUplinkPhase.Linking)
                return FieldTabletPromptState.FacilityLinking;
            return selected.Enabled ? FieldTabletPromptState.Facility : FieldTabletPromptState.FacilityLocked;
        }

        internal static FieldTabletPromptState FacilityCameras(in FieldTabletRowSpec selected)
            => selected.Enabled ? FieldTabletPromptState.FacilityCameras : FieldTabletPromptState.FacilityCamerasLocked;

        /// <summary>The DRONE tab legend: RUN is live on an enabled row and dim on a refused or locked one.</summary>
        internal static FieldTabletPromptState Drone(in FieldTabletRowSpec selected)
            => selected.Enabled ? FieldTabletPromptState.Drone : FieldTabletPromptState.DroneLocked;

        /// <summary>The longest key-cap label drawn whole; a longer one shows its first four characters and the ellipsis.</summary>
        internal const int CapLabelMaxChars = 5;

        /// <summary>The label drawn on a key cap: the key itself up to CapLabelMaxChars, else its first four characters plus the ellipsis (BACKSPACE becomes BACK...).</summary>
        internal static string CapLabel(string key) => FieldTabletLayout.FitChars(key ?? string.Empty, CapLabelMaxChars);

        /// <summary>A DimAction or Status cap draws refused (dim); only an Action cap draws live.</summary>
        internal static bool CapRefused(FieldTabletLegendKind kind) => kind != FieldTabletLegendKind.Action;
    }
}
