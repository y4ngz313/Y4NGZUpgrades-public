using System;

namespace Y4NGZUpgrades.Patches
{
    internal enum FieldTabletTextAlign
    {
        Left,
        Center,
        Right
    }

    /// <summary>
    /// The tablet screens. FieldTabletScreenRuntime maps its mode onto one of them to find the lit tab.
    /// </summary>
    internal enum FieldTabletView
    {
        Boot,
        Map,
        Ops,
        Crew,
        Facility,
        FacilityLink,
        FacilityLinking,
        Drone,
        Target
    }

    /// <summary>Optional tabs follow MAP and OPS without moving an existing tab.</summary>
    internal enum FieldTabletTab
    {
        Map,
        Ops,
        Facility,
        Drone
    }

    /// <summary>
    /// One text box on the tablet canvas. The anchor is a normalized point; the box hangs off it
    /// the way CreateText builds it: a Left box grows right from the anchor (pivot x 0), a Right
    /// box grows left (pivot x 1), a Center box straddles it (pivot x 0.5), and every box is
    /// vertically centred on the anchor (pivot y 0.5). Width, height and font size are canvas units.
    /// An Overflow box holds fixed strings that already fit and is never cut; every other box is
    /// cut at its width (Ellipsis, or Truncate when the font has no ellipsis glyph).
    /// </summary>
    internal readonly struct FieldTabletTextBox
    {
        internal FieldTabletTextBox(string name, float anchorX, float anchorY, float width, float height, float fontSize, FieldTabletTextAlign align, bool bold = false, bool overflow = false)
        {
            Name = name;
            AnchorX = anchorX;
            AnchorY = anchorY;
            Width = width;
            Height = height;
            FontSize = fontSize;
            Align = align;
            Bold = bold;
            Overflow = overflow;
        }

        internal string Name { get; }
        internal float AnchorX { get; }
        internal float AnchorY { get; }
        internal float Width { get; }
        internal float Height { get; }
        internal float FontSize { get; }
        internal FieldTabletTextAlign Align { get; }
        internal bool Bold { get; }
        internal bool Overflow { get; }

        internal float PivotX => Align == FieldTabletTextAlign.Right ? 1f : Align == FieldTabletTextAlign.Center ? 0.5f : 0f;
        internal float Left => AnchorX * FieldTabletLayout.ScreenWidth - PivotX * Width;
        internal float Right => Left + Width;
        internal float Bottom => AnchorY * FieldTabletLayout.ScreenHeight - Height * 0.5f;
        internal float Top => Bottom + Height;
    }

    /// <summary>
    /// The tablet's canvas size, tab sets and text budget, as data. The screen itself is the authored
    /// FieldTabletScreen prefab; what stays here is what code still reads: the canvas size, the
    /// visible row count, the tab sets, the text budget (the facility camera label column) and the
    /// code-built calibration overlay boxes. verification/FieldTabletChecks proves the budget from
    /// the same entries. Unity-free on purpose.
    /// </summary>
    internal static class FieldTabletLayout
    {
        // Canvas resolution matches the physical screen region aspect, which is 0.21328m x
        // 0.14803m = 1.4408:1 measured off the prop mesh - not the 16:10 this file assumed. These
        // are world-space canvas UNITS, not render-texture pixels: every UI number on the tablet is
        // expressed in them, and they stay fixed while the RT resizes underneath. Width and height
        // must stay in the aperture's ratio or the render texture is stretched onto the quad; at
        // 1844 x 1280 a canvas unit is square in both axes (8646 units/m).
        internal const int ScreenWidth = 1844;
        internal const int ScreenHeight = 1280;

        // Typography budget. fontSize is the em size in canvas units, and for the all-caps strings
        // this UI uses the visible glyph height is the cap height, ~0.70 x fontSize. The screen
        // occupies ~219x164 real pixels at Lethal Company's default 860x520 gameplay render
        // resolution, so 7.8 canvas units = 1 real pixel in both axes. The legibility floor is 8
        // real pixels of cap height: fontSize = (target_real_px x 7.8) / 0.70. Nothing on the
        // tablet screen goes below 80 - if a string does not fit at 80, cut the string. The
        // aperture correction narrowed the canvas from 2048 to 1844 units without touching these
        // sizes, so every string now costs 11% more of the width than it did.
        internal const float RowFontSize = 104f;      //  9.4
        internal const float ValueFontSize = 88f;     //  8.0
        internal const float HintFontSize = 80f;      //  7.3, hard floor
        internal const float MinFontSize = HintFontSize;

        // Width budget per character. The vanilla HUD font (IBM 3270, monospaced) advances 0.54 em
        // per glyph; 0.55 keeps a little slack.
        internal const float AdvanceEm = 0.55f;
        // TextMeshPro's Ellipsis and Truncate modes also cut vertically: a box shorter than the
        // font's ascender-to-descender line blanks its first line. The 3270 line height is not
        // measured offline and most fonts run 1.1-1.3 em, so every box that can be cut is at least
        // 1.4 em tall. Overflow boxes are never cut and are exempt.
        internal const float MinCutBoxHeightEm = 1.4f;

        // The suffix a cut string ends in. The 3270 SDF atlas is not guaranteed to carry U+2026,
        // so FieldTabletScreenRuntime probes the resolved font once and sets this; until then, and
        // when the glyph is missing, it is the ASCII "..." (TMP Truncate mode instead of Ellipsis).
        internal const string EllipsisGlyph = "\u2026";
        internal const string AsciiEllipsis = "...";
        internal static string EllipsisSuffix { get; private set; } = AsciiEllipsis;

        internal static void SetEllipsisGlyphSupported(bool supported)
            => EllipsisSuffix = supported ? EllipsisGlyph : AsciiEllipsis;

        // The C3 prefab has four row slots per list, so every list shows four rows and scrolls one
        // row at a time with its counter (S6b ruling 2). A longer list, such as FACILITY's fifth
        // row, is reached by scrolling.
        internal const int VisibleRows = 4;
        internal const float FirstRowY = 0.70f;
        internal const float RowLabelX = 0.10f;

        private static readonly FieldTabletTab[][] TabSets =
        {
            new[] { FieldTabletTab.Map, FieldTabletTab.Ops },
            new[] { FieldTabletTab.Map, FieldTabletTab.Ops, FieldTabletTab.Drone },
            new[] { FieldTabletTab.Map, FieldTabletTab.Ops, FieldTabletTab.Facility },
            new[] { FieldTabletTab.Map, FieldTabletTab.Ops, FieldTabletTab.Facility, FieldTabletTab.Drone }
        };

        internal static FieldTabletTab[] TabsFor(bool facility, bool drone) => TabSets[TabSetIndex(facility, drone)];

        internal static FieldTabletTab ResolveTab(FieldTabletTab current, FieldTabletTab[] tabs)
        {
            for (int i = 0; i < tabs.Length; i++)
                if (tabs[i] == current)
                    return current;
            return FieldTabletTab.Map;
        }

        internal static string TabName(FieldTabletTab tab)
        {
            switch (tab)
            {
                case FieldTabletTab.Map: return "MAP";
                case FieldTabletTab.Drone: return "DRONE";
                case FieldTabletTab.Ops: return "OPS";
                case FieldTabletTab.Facility: return "FACILITY";
                default: throw new ArgumentOutOfRangeException(nameof(tab), tab, "No name for this tab.");
            }
        }

        // The lit tab is amber, the others dim; weight and the underline follow the same selection.
        internal static FieldTabletColorRole TabRole(bool selected)
            => selected ? FieldTabletColorRole.Amber : FieldTabletColorRole.Dim;

        /// <summary>Boot has no tab; Target keeps the caller's underlying tab instead of owning one.</summary>
        internal static bool TryGetTab(FieldTabletView view, out FieldTabletTab tab)
        {
            switch (view)
            {
                case FieldTabletView.Facility:
                case FieldTabletView.FacilityLink:
                case FieldTabletView.FacilityLinking:
                    tab = FieldTabletTab.Facility;
                    return true;
                case FieldTabletView.Map:
                    tab = FieldTabletTab.Map;
                    return true;
                case FieldTabletView.Drone:
                    tab = FieldTabletTab.Drone;
                    return true;
                case FieldTabletView.Ops:
                case FieldTabletView.Crew:
                    tab = FieldTabletTab.Ops;
                    return true;
                default:
                    tab = default;
                    return false;
            }
        }

        /// <summary>The index of the screen's tab in <paramref name="tabs"/>; -1 when it has no tab or the tab is absent.</summary>
        internal static int TabIndexFor(FieldTabletView view, FieldTabletTab[] tabs)
        {
            if (!TryGetTab(view, out FieldTabletTab tab))
                return -1;
            // A plain loop: Array.IndexOf on an enum array can box through the default comparer.
            for (int i = 0; i < tabs.Length; i++)
            {
                if (tabs[i] == tab)
                    return i;
            }
            return -1;
        }

        /// <summary>The screen a tab switch lands on.</summary>
        internal static FieldTabletView ViewForTab(FieldTabletTab tab)
        {
            switch (tab)
            {
                case FieldTabletTab.Map: return FieldTabletView.Map;
                case FieldTabletTab.Drone: return FieldTabletView.Drone;
                case FieldTabletTab.Ops: return FieldTabletView.Ops;
                case FieldTabletTab.Facility: return FieldTabletView.Facility;
                default: throw new ArgumentOutOfRangeException(nameof(tab), tab, "No screen for this tab.");
            }
        }

        // The facility camera row label column: FieldTabletFacilityPlan.BuildCameras cuts camera names to it.
        internal static readonly FieldTabletTextBox RowLabel = new FieldTabletTextBox("RowLabel", RowLabelX, FirstRowY, 920f, 146f, RowFontSize, FieldTabletTextAlign.Left);

        // Dev aperture-calibration overlay: drawn over every screen on its own panel, so it is
        // held to the bounds and font floor but belongs to no view. Its three 1.4 em boxes are
        // taller than their 102-unit pitch; the 0.6 em caps they centre stay well apart.
        internal static readonly FieldTabletTextBox CalTitle = new FieldTabletTextBox("CalTitle", 0.5f, 0.265f, 1200f, 124f, ValueFontSize, FieldTabletTextAlign.Center, bold: true);
        internal static readonly FieldTabletTextBox CalOffset = new FieldTabletTextBox("CalOffset", 0.5f, 0.185f, 1200f, 124f, ValueFontSize, FieldTabletTextAlign.Center);
        internal static readonly FieldTabletTextBox CalSize = new FieldTabletTextBox("CalSize", 0.5f, 0.105f, 1200f, 124f, ValueFontSize, FieldTabletTextAlign.Center);
        internal static readonly FieldTabletTextBox[] CalibrationBoxes = { CalTitle, CalOffset, CalSize };

        /// <summary>Characters of the budgeted advance that fit the box's width.</summary>
        internal static int MaxChars(FieldTabletTextBox box)
            => (int)Math.Floor(box.Width / (AdvanceEm * box.FontSize));

        /// <summary>
        /// The value unchanged when it fits, otherwise cut to maxChars characters that end in the
        /// current <see cref="EllipsisSuffix"/>. Returns the same instance when nothing is cut, so
        /// callers can cache it.
        /// </summary>
        internal static string FitChars(string value, int maxChars) => FitChars(value, maxChars, EllipsisSuffix);

        /// <summary>
        /// The value unchanged when it fits, otherwise its first maxChars - suffix.Length characters
        /// and the suffix; the suffix counts against maxChars, and is itself cut when maxChars is
        /// no longer than it.
        /// </summary>
        internal static string FitChars(string value, int maxChars, string suffix)
        {
            if (string.IsNullOrEmpty(value) || maxChars <= 0)
                return string.Empty;
            if (value.Length <= maxChars)
                return value;
            int keep = maxChars - suffix.Length;
            return keep > 0 ? value.Substring(0, keep) + suffix : suffix.Substring(0, maxChars);
        }

        private static int TabSetIndex(bool facility, bool drone) => (facility ? 2 : 0) + (drone ? 1 : 0);
    }
}
