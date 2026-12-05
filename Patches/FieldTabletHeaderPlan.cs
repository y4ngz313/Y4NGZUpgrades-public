using System;
using System.Collections.Generic;
using System.Globalization;

namespace Y4NGZUpgrades.Patches
{
    // One header line in render order: Label, ValueGap, Value; the Counter is its own node. The
    // gap is plain spacing; the runtime only maps each role to a colour and writes the parts.
    internal struct FieldTabletInfoLine
    {
        public string Label;
        public FieldTabletColorRole LabelRole;
        public string ValueGap;
        public string Value;
        public FieldTabletColorRole ValueRole;
        public string Counter;
        public FieldTabletColorRole CounterRole;
    }

    internal static class FieldTabletHeaderPlan
    {
        private static readonly Dictionary<int, string> Clocks = new Dictionary<int, string>();
        private static readonly Dictionary<int, string> Zooms = new Dictionary<int, string>();
        private static readonly Dictionary<int, string> Distances = new Dictionary<int, string>();
        private static readonly Dictionary<string, string> DroneStatuses = new Dictionary<string, string>(StringComparer.Ordinal);

        internal static string Clock(bool dayClockRunning, float normalizedTimeOfDay, int numberOfHours)
        {
            if (!dayClockRunning)
                return string.Empty;
            int minutes = (int)(normalizedTimeOfDay * (60f * numberOfHours)) + 360;
            int hour = minutes / 60;
            if (hour >= 24)
                return "12:00 AM";
            if (!Clocks.TryGetValue(minutes, out string clock))
            {
                string suffix = hour < 12 ? " AM" : " PM";
                if (hour > 12)
                    hour %= 12;
                clock = (hour.ToString("00", CultureInfo.InvariantCulture) + ":" + (minutes % 60).ToString("00", CultureInfo.InvariantCulture)).TrimStart('0') + suffix;
                Clocks.Add(minutes, clock);
            }
            return clock;
        }

        internal static FieldTabletInfoLine Map(float zoom)
        {
            // Cache the displayed tenth, not the raw float, so sub-tenth changes do no formatting.
            int tenth = (int)Math.Round(zoom * 10f, MidpointRounding.AwayFromZero);
            if (!Zooms.TryGetValue(tenth, out string value))
            {
                value = (tenth / 10f).ToString("0.0", CultureInfo.InvariantCulture) + "X";
                Zooms.Add(tenth, value);
            }
            return Line("ZOOM", value, FieldTabletColorRole.Green);
        }

        internal static FieldTabletInfoLine Ops(int selected, int count, int visibleRows)
            => WithCounter(Line(string.Empty, string.Empty, FieldTabletColorRole.Green), selected, count, visibleRows);

        internal static FieldTabletInfoLine Crew(int selected, int count, int visibleRows)
            => WithCounter(Line("OPS / ", "CREW", FieldTabletColorRole.Amber), selected, count, visibleRows);

        internal static FieldTabletInfoLine Facility(FieldTabletUplinkPhase phase, int selected, int count, int visibleRows)
            => WithCounter(Line("UPLINK", phase == FieldTabletUplinkPhase.Linked ? "OK" : phase == FieldTabletUplinkPhase.Linking ? "LINKING" : "NONE",
                phase == FieldTabletUplinkPhase.Linked ? FieldTabletColorRole.Green : phase == FieldTabletUplinkPhase.Linking ? FieldTabletColorRole.Amber : FieldTabletColorRole.Dim),
                selected, count, visibleRows);

        internal static FieldTabletInfoLine Drone(string status)
        {
            status = status ?? string.Empty;
            if (!DroneStatuses.TryGetValue(status, out string value))
            {
                value = FieldTabletLayout.FitChars(status.ToUpperInvariant(), 32);
                DroneStatuses.Add(status, value);
            }
            return Line(string.Empty, value, FieldTabletColorRole.Green);
        }

        internal static FieldTabletInfoLine Target(float distanceMeters)
        {
            int meters = (int)Math.Round(distanceMeters, MidpointRounding.AwayFromZero);
            if (!Distances.TryGetValue(meters, out string value))
            {
                value = meters.ToString(CultureInfo.InvariantCulture) + "M";
                Distances.Add(meters, value);
            }
            return Line("TARGET", value, FieldTabletColorRole.Green);
        }

        // The counter shows only while the list scrolls.
        private static FieldTabletInfoLine WithCounter(FieldTabletInfoLine line, int selected, int count, int visibleRows)
        {
            line.Counter = FieldTabletListWindow.Counter(selected, count, visibleRows);
            return line;
        }

        // One space separates label and value unless the label already ends in one or either is empty.
        private static FieldTabletInfoLine Line(string label, string value, FieldTabletColorRole role)
            => new FieldTabletInfoLine
            {
                Label = label, LabelRole = FieldTabletColorRole.Dim,
                ValueGap = label.Length > 0 && value.Length > 0 && label[label.Length - 1] != ' ' ? " " : string.Empty,
                Value = value, ValueRole = role,
                Counter = string.Empty, CounterRole = FieldTabletColorRole.Green
            };
    }
}
