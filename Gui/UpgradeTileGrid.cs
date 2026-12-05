using System;
using System.Collections.Generic;
using System.Linq;

namespace Y4NGZUpgrades.Gui;

// The A9 tile grids (#806 P2): the GENERAL tab and the scrolling UPGRADES page. Pure arithmetic in the
// 1920x1080 reference space (origin top left, y down) so MenuInteractionChecks holds it to the M0 numbers;
// no Unity types. The caller passes the tile width (the widest large node's width from the name rule: 132
// with the current names); tiles are 110 tall. A Panel k times its authored width (PlayerMenuReflow.K) widens the
// area to 772k from the same left edge: tiles keep their size, a row holds the whole columns that fit and stays
// centred, its leftover width split either side.

/// <summary>The sort key of one tile: the rank 1 price, then the display name.</summary>
internal readonly struct TileKey
{
    internal readonly int Cost;
    internal readonly string Name;

    internal TileKey(int cost, string name)
    {
        Cost = cost;
        Name = name ?? string.Empty;
    }
}

/// <summary>Tile order: Cost ascending, then ordinal on the upper-cased display names.</summary>
internal sealed class TileKeyComparer : IComparer<TileKey>
{
    internal static readonly TileKeyComparer Instance = new TileKeyComparer();

    /// <summary>
    /// Cost first; equal costs compare <c>string.CompareOrdinal</c> on <c>ToUpperInvariant()</c> names, so a
    /// space sorts before every letter (JET FUEL before JETPACK THRUSTERS).
    /// </summary>
    public int Compare(TileKey a, TileKey b)
    {
        int byCost = a.Cost.CompareTo(b.Cost);
        if (byCost != 0)
            return byCost;
        return string.CompareOrdinal(a.Name.ToUpperInvariant(), b.Name.ToUpperInvariant());
    }
}

/// <summary>A tile's rectangle in reference units.</summary>
internal readonly struct TileRect
{
    internal readonly float Left;
    internal readonly float Top;
    internal readonly float Width;
    internal readonly float Height;

    internal TileRect(float left, float top, float width, float height)
    {
        Left = left;
        Top = top;
        Width = width;
        Height = height;
    }

    internal float Right => Left + Width;
    internal float Bottom => Top + Height;
}

/// <summary>A W/A/S/D press on the tile grid.</summary>
internal enum TileGridKey
{
    Up,
    Left,
    Down,
    Right
}

/// <summary>The scrollbar handle: <see cref="Visible"/> is false when nothing scrolls.</summary>
internal readonly struct TileScrollbar
{
    internal readonly bool Visible;
    internal readonly float Top;
    internal readonly float Height;

    internal TileScrollbar(bool visible, float top, float height)
    {
        Visible = visible;
        Top = top;
        Height = height;
    }
}

internal static class UpgradeTileGrid
{
    internal const float TileHeight = 110f;
    internal const float GapX = 12f;
    internal const float GapY = 26f;
    internal const float RowPitch = TileHeight + GapY;

    /// <summary>The tree area at k = 1 (SkillTreeLayout's): x 430-1202, 772 wide, centre 816.</summary>
    internal const float AreaLeft = (float)SkillTreeLayout.TreeLeft;
    internal const float AreaWidth = (float)SkillTreeLayout.TreeWidth;

    /// <summary>The area's centre at k: 816 at k = 1.</summary>
    internal static float CentreX(float k) => AreaLeft + AreaWidth * k / 2f;

    /// <summary>Width the tile columns may use at k: the area less 16 k either side, plus the one gap past the last tile.</summary>
    internal static float ColumnSpan(float k) => (AreaWidth - 32f) * k + GapX;

    /// <summary>GENERAL: the tree top (below the tabs), the first row's drop below it, the heading anchor.</summary>
    internal const float TreeTop = 296f;
    internal const float GeneralFirstRowDrop = 46f;
    internal const float GeneralHeadingX = 446f;
    internal const float GeneralHeadingY = 314f;

    /// <summary>The viewport, shared by UPGRADES and a GENERAL that does not fit above <see cref="ViewBottom"/>.</summary>
    internal const float ViewLeft = AreaLeft;
    internal const float ViewTop = 272f;
    internal const float ViewBottom = 912f;
    internal const float ViewHeight = ViewBottom - ViewTop;

    /// <summary>Content padding above the first and below the last row, and the focus clearance at the viewport edges.</summary>
    internal const float ContentPad = 10f;
    internal const float FocusClearance = 10f;

    /// <summary>The wheel moves one row pitch a notch.</summary>
    internal const float WheelNotch = RowPitch;

    /// <summary>Tiles sorted Cost then name; stable.</summary>
    internal static List<T> Order<T>(IEnumerable<T> items, Func<T, TileKey> key)
    {
        return items.OrderBy(key, TileKeyComparer.Instance).ToList();
    }

    /// <summary>Columns a row holds at <paramref name="tileWidth"/> in an area k times as wide: 5 at 132, 6 at 112 at k = 1; at least one.</summary>
    internal static int Columns(float tileWidth, float k = 1f)
    {
        return Math.Max(1, (int)Math.Floor(ColumnSpan(k) / (tileWidth + GapX)));
    }

    internal static int RowCount(int count, int columns)
    {
        return count <= 0 ? 0 : (count + columns - 1) / columns;
    }

    // ---- GENERAL --------------------------------------------------------------------------------------

    /// <summary>
    /// GENERAL tile <paramref name="index"/> of <paramref name="count"/>: centres only the columns in use
    /// (<c>min(columns, count)</c>), first row 46 below the tree top.
    /// </summary>
    internal static TileRect GeneralTile(int index, int count, float tileWidth, float k = 1f)
    {
        int columns = Columns(tileWidth, k);
        int shown = Math.Max(1, Math.Min(columns, count));
        float x0 = CentreX(k) - (shown * tileWidth + (shown - 1) * GapX) / 2f;
        return new TileRect(
            x0 + (index % columns) * (tileWidth + GapX),
            TreeTop + GeneralFirstRowDrop + (index / columns) * RowPitch,
            tileWidth,
            TileHeight);
    }

    /// <summary>True when GENERAL's last row ends below y 912, so GENERAL takes the UPGRADES viewport and scroll rules.</summary>
    internal static bool GeneralOverflows(int count, float tileWidth, float k = 1f)
    {
        if (count <= 0)
            return false;
        return GeneralTile(count - 1, count, tileWidth, k).Bottom > ViewBottom;
    }

    // ---- UPGRADES (and an overflowing GENERAL) --------------------------------------------------------

    /// <summary>The scrolling grid's geometry for <paramref name="count"/> tiles of <paramref name="tileWidth"/>.</summary>
    internal static GridLayout Layout(int count, float tileWidth)
    {
        return new GridLayout(count, tileWidth, ViewTop, ViewBottom, 1f);
    }

    /// <summary>
    /// The same grid in a viewport from <paramref name="viewTop"/> to <paramref name="viewBottom"/> in an area k times
    /// as wide: an overflowing GENERAL scrolls below the class tabs and its heading strip (<see cref="GeneralViewTop"/>).
    /// </summary>
    internal static GridLayout Layout(int count, float tileWidth, float viewTop, float viewBottom, float k = 1f)
    {
        return new GridLayout(count, tileWidth, viewTop, viewBottom, k);
    }

    /// <summary>
    /// The scroll offset after a catalog redraw restored focus onto tile <paramref name="focusedId"/> of the
    /// freshly sorted grid (<paramref name="tileIds"/>, in grid order): the old offset clamped to the new
    /// content, then moved by the scroll-edge rule (<see cref="GridLayout.EnsureVisible"/>) only when the tile
    /// now sits outside the viewport, so the smallest whole-row change shows it whole. An id that is not on the
    /// grid, or none, leaves the clamped offset. The restored focus never waits on how the redraw was reached.
    /// </summary>
    internal static float RestoredOffset(in GridLayout grid, IReadOnlyList<string> tileIds, string focusedId,
        float oldOffset)
    {
        int tile = -1;
        if (focusedId != null && tileIds != null)
        {
            for (int i = 0; i < tileIds.Count; i++)
            {
                if (string.Equals(tileIds[i], focusedId, StringComparison.Ordinal))
                {
                    tile = i;
                    break;
                }
            }
        }
        return grid.EnsureVisible(tile, oldOffset);
    }

    /// <summary>An overflowing GENERAL: tab strip to 288, its heading strip 288-324, then the viewport to 912.</summary>
    internal const float GeneralStripTop = 288f;
    internal const float GeneralViewTop = 324f;

    /// <summary>
    /// The viewport grid: centres every column, content = 10 + rows * 110 + (rows - 1) * 26 + 10, scroll
    /// 0..content - the viewport height (640 on UPGRADES).
    /// </summary>
    internal readonly struct GridLayout
    {
        internal readonly int Count;
        internal readonly float TileWidth;
        internal readonly int Columns;
        internal readonly int Rows;
        internal readonly float X0;
        internal readonly float Content;
        internal readonly float MaxScroll;
        /// <summary>The viewport's top and bottom on screen.</summary>
        internal readonly float Top;
        internal readonly float Bottom;

        internal GridLayout(int count, float tileWidth, float viewTop, float viewBottom, float k)
        {
            Count = Math.Max(0, count);
            TileWidth = tileWidth;
            Columns = UpgradeTileGrid.Columns(tileWidth, k);
            Rows = RowCount(Count, Columns);
            X0 = CentreX(k) - (Columns * tileWidth + (Columns - 1) * GapX) / 2f;
            Content = Rows == 0
                ? 2f * ContentPad
                : ContentPad + Rows * TileHeight + (Rows - 1) * GapY + ContentPad;
            Top = viewTop;
            Bottom = viewBottom;
            MaxScroll = Math.Max(0f, Content - (viewBottom - viewTop));
        }

        internal int RowOf(int index) => index / Columns;
        internal int ColumnOf(int index) => index % Columns;

        internal float TileLeft(int index) => X0 + ColumnOf(index) * (TileWidth + GapX);

        /// <summary>Tile top inside the content (before the viewport offset).</summary>
        internal float TileContentTop(int index) => ContentPad + RowOf(index) * RowPitch;

        /// <summary>Tile rectangle on screen at scroll <paramref name="offset"/>; clipped tiles keep their rectangle.</summary>
        internal TileRect TileOnScreen(int index, float offset)
        {
            return new TileRect(TileLeft(index), Top + TileContentTop(index) - offset, TileWidth, TileHeight);
        }

        internal float ClampOffset(float offset) => Math.Max(0f, Math.Min(MaxScroll, offset));

        /// <summary>The wheel: <paramref name="notches"/> down (negative up) at 136 px each, clamped; focus is not touched.</summary>
        internal float Wheel(float offset, float notches) => ClampOffset(offset + notches * WheelNotch);

        /// <summary>
        /// Offsets that keep tile <paramref name="index"/> whole inside the viewport and at least 10 px clear of
        /// its top and bottom: <c>[lower, upper]</c> (lower may be negative).
        /// </summary>
        internal void AllowedOffsets(int index, out float lower, out float upper)
        {
            float contentTop = TileContentTop(index);
            upper = contentTop + Top - (Top + FocusClearance);
            lower = contentTop + Top + TileHeight - (Bottom - FocusClearance);
        }

        /// <summary>True when the tile is whole inside the viewport with the 10 px clearance at <paramref name="offset"/>.</summary>
        internal bool IsInView(int index, float offset)
        {
            AllowedOffsets(index, out float lower, out float upper);
            return offset >= lower && offset <= upper;
        }

        /// <summary>
        /// The scroll-edge rule: the view moves in whole rows (136 k) and ends with the tile in view. Above the
        /// window the offset becomes its upper bound; below it the smallest whole-row offset at or past the lower
        /// bound, clamped to the maximum; inside the window it stays.
        /// </summary>
        internal float EnsureVisible(int index, float offset)
        {
            offset = ClampOffset(offset);
            if (Count == 0 || index < 0 || index >= Count)
                return offset;

            AllowedOffsets(index, out float lower, out float upper);
            if (offset > upper)
                return ClampOffset(upper);
            if (offset < lower)
                return ClampOffset((float)Math.Ceiling(lower / RowPitch) * RowPitch);
            return offset;
        }

        /// <summary>
        /// The tile a key goes to, or -1 when it has no target. W/S keep the column (a shorter last row gives
        /// its last tile); A/D walk the row; nothing wraps.
        /// </summary>
        internal int Target(int index, TileGridKey key)
        {
            if (Count == 0 || index < 0 || index >= Count)
                return -1;

            int row = RowOf(index);
            int column = ColumnOf(index);
            switch (key)
            {
                case TileGridKey.Up:
                    return row > 0 ? index - Columns : -1;
                case TileGridKey.Down:
                    return row < Rows - 1 ? Math.Min(index + Columns, Count - 1) : -1;
                case TileGridKey.Left:
                    return column > 0 ? index - 1 : -1;
                case TileGridKey.Right:
                    return column < Columns - 1 && index + 1 < Count ? index + 1 : -1;
                default:
                    return -1;
            }
        }

        /// <summary>
        /// One W/A/S/D press: the new focus (unchanged with no target) and the scroll offset after the
        /// scroll-edge rule, which also pulls back a focus the wheel scrolled out of view.
        /// </summary>
        internal void Step(int index, float offset, TileGridKey key, out int newIndex, out float newOffset)
        {
            int target = Target(index, key);
            newIndex = target >= 0 ? target : index;
            newOffset = EnsureVisible(newIndex, offset);
        }

        /// <summary>The scrollbar handle: the track at the area's right edge over the viewport (y 272-912 on UPGRADES); hidden when nothing scrolls.</summary>
        internal TileScrollbar Scrollbar(float offset)
        {
            float view = Bottom - Top;
            if (MaxScroll <= 0f)
                return new TileScrollbar(false, Top, view);

            float height = (float)Math.Round(view * view / Content);
            float top = Top + (view - height) * ClampOffset(offset) / MaxScroll;
            return new TileScrollbar(true, top, height);
        }
    }
}
