using System;

namespace Y4NGZUpgrades.Gui;

// The shell's columns for its Panel's width. The shell is authored 1500 units wide; a HUD theme may widen the Panel
// (its sizeDelta.x only) of a shell that carries the Marker child, and the menu lays itself out for the width it
// finds: every horizontal pad, column, gap and gutter of the shell grows by k = width / 1500, while nodes, tiles,
// cards, Theme and Close keep their size. k is 1 at 1500 and below, where every number here is the authored one.
// Unity-free: MenuInteractionChecks holds k = 1 to the PlayerMenuShell prefab and the wide widths to the column rules.
internal static class PlayerMenuReflow
{
    /// <summary>
    /// The empty child the shell build adds under Panel: this shell lays out its columns for any Panel width from
    /// 1500 to 1875 units. Made in code, never in the prefab, so an older bundle or build cannot claim it.
    /// </summary>
    internal const string Marker = "WidthReflow";

    /// <summary>The Panel's authored width.</summary>
    internal const float AuthoredWidth = 1500f;

    /// <summary>
    /// The widest Panel the shell lays out for; a wider one lays out at this width. Y4NGZUI's
    /// VisorPlayerMenuWidth.WidestWidth is the same number by value: the Immersive theme never writes a wider Panel.
    /// </summary>
    internal const float WidestWidth = 1875f;

    // The authored horizontal numbers (Y4NGZPlayerMenuAuthor.BuildShell): the body pad around the columns, the rail,
    // the inspector and the gap between columns; the centre between them (the tree area) and the headings 16 inside
    // it; the header's spacing, its two 48-unit controls (Theme, Close) 8 apart and 16 clear of the cells.
    internal const float BodyPad = 18f, RailWidth = 192f, InspectorWidth = 480f, ColumnGap = 10f;
    internal const float CentreWidth = (float)SkillTreeLayout.TreeWidth, HeadingInset = 16f;
    internal const float HeaderSpacing = 14f, HeaderControl = 48f, ControlGap = 8f, CellGap = 16f;

    // The cosmetics card grid: 230-wide cards 12 apart, three to a row, in content padded 8 either side.
    internal const float CardWidth = 230f, CardSpacing = 12f, CardContentPad = 16f;
    internal const int CardColumns = 3;

    /// <summary>The width the shell lays out for: the Panel's, held to AuthoredWidth..WidestWidth; a non-finite one is AuthoredWidth.</summary>
    internal static float LayoutWidth(float panelWidth)
    {
        return float.IsFinite(panelWidth) ? Math.Min(Math.Max(panelWidth, AuthoredWidth), WidestWidth) : AuthoredWidth;
    }

    /// <summary>k: the layout width over the authored one, exactly 1 at 1500 and below.</summary>
    internal static float K(float panelWidth) => LayoutWidth(panelWidth) / AuthoredWidth;

    /// <summary>The body pad: the outer gutters, the footer band's insets, the rail's left edge and Close's inset.</summary>
    internal static float Pad(float k) => BodyPad * k;

    /// <summary>The rail's right edge, from BodyShell's left.</summary>
    internal static float RailRight(float k) => (BodyPad + RailWidth) * k;

    /// <summary>The centre views' left edge, from BodyShell's left.</summary>
    internal static float CentreLeft(float k) => (BodyPad + RailWidth + ColumnGap) * k;

    /// <summary>The centre views' right edge, from BodyShell's right (negative).</summary>
    internal static float CentreRight(float k) => -(BodyPad + InspectorWidth + ColumnGap) * k;

    /// <summary>The inspector's left edge, from BodyShell's right (negative).</summary>
    internal static float InspectorLeft(float k) => -(BodyPad + InspectorWidth) * k;

    /// <summary>The header row's left padding.</summary>
    internal static int HeaderPadLeft(float k) => Round(BodyPad * k);

    /// <summary>The header row's right padding: the body pad, Theme and Close 8 k apart, 16 k clear of the cells.</summary>
    internal static int HeaderPadRight(float k) => Round((BodyPad + ControlGap + CellGap) * k + 2f * HeaderControl);

    /// <summary>The spacing between the header's cells.</summary>
    internal static float HeaderSpacingAt(float k) => HeaderSpacing * k;

    /// <summary>Theme's x: its right edge from the Panel's right, 8 k left of Close.</summary>
    internal static float ThemeX(float k) => -((BodyPad + ControlGap) * k + HeaderControl);

    /// <summary>The centre's width: the UPGRADES content the tile grid lays out in.</summary>
    internal static float CentreWidthAt(float k) => CentreWidth * k;

    /// <summary>GENERAL's and UPGRADES' heading left edge inside the centre.</summary>
    internal static float HeadingX(float k) => HeadingInset * k;

    /// <summary>GENERAL's and UPGRADES' heading width.</summary>
    internal static float HeadingWidth(float k) => (CentreWidth - 2f * HeadingInset) * k;

    /// <summary>A row plate's left edge inside the tree area: the spread gutter (SkillTreeLayout.SpreadX).</summary>
    internal static float RowPlateX(float k) =>
        (float)(SkillTreeLayout.SpreadX(SkillTreeLayout.GutterLeft, k) - SkillTreeLayout.TreeLeft);

    /// <summary>Card columns: three, more only once another card fits the padded centre at the authored spacing.</summary>
    internal static int CardColumnsAt(float k) => Math.Max(CardColumns,
        (int)Math.Floor((CentreWidth * k - CardContentPad + CardSpacing) / (CardWidth + CardSpacing)));

    /// <summary>
    /// The gap between cards. Three cards keep their width and the centre's room around them grows as it does at
    /// k = 1, so the gaps and the outer margins all grow by (772 k - 690) / 82; a row of more cards keeps 12.
    /// </summary>
    internal static float CardSpacingAt(float k) => CardColumnsAt(k) > CardColumns
        ? CardSpacing
        : CardSpacing * (CentreWidth * k - CardColumns * CardWidth) / (CentreWidth - CardColumns * CardWidth);

    private static int Round(float value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
}
