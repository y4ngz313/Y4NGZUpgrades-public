using System;

namespace Y4NGZUpgrades.Gui
{
    /// <summary>The wrapped combined tree, in the menu's reference coordinates.</summary>
    internal static class SingleTreeLayout
    {
    internal const string RowPlatePrefix = "RowPlate_Single_";
    internal const string NoteName = "SingleTreeNote";

        internal const double ColumnWidth = 640.0 / 7;
        internal const double NodeWidth = 88;
        internal const double NodeHeight = 78;
        internal const float IconSize = 42;
        internal const float NameTop = 49, NameLine1Top = 42, NameLine2Top = 55, NameLineHeight = 15, NameFontSize = 13;
        // Vanilla's node frame is the stock frame-rounded sprite (3 px stroke at multiplier 1) drawn at the spec's 2 px;
        // the pips sit at least 1.5 px under the second name line's ink and 3 px inside that stroke.
        internal const float FrameMultiplier = 1.5f, FrameStroke = 3f / FrameMultiplier;
        internal const float PipTop = 68, PipSize = 6;
        internal const string Note = "TIERS OPEN AT 3, 7 AND 11 RANKS IN LOWER TIERS";
        internal static string[] NameLines(string name)
        {
            name = name.ToUpperInvariant();
            if (name.Length * 9 <= NodeWidth - 6 || name.IndexOf(' ') < 0)
                return new[] { name };
            int split = name.LastIndexOf(' ');
            return new[] { name.Substring(0, split), name.Substring(split + 1) };
        }

    }
}
