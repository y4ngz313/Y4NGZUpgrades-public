using System;
using Y4NGZUpgrades.UITheme;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// The Command Net minimap's stock colours, derived from the palette accent, panel and white.
    /// Unity-free so checks can pin the stock output. The minimap always draws this look; a HUD theme
    /// restyles it through its <c>HudSurface.Minimap</c> slot instead (#1523).
    /// </summary>
    internal readonly struct CommandNetMinimapLook : IEquatable<CommandNetMinimapLook>
    {
        internal const float StockBorderThickness = 1.5f;
        internal const float StockBorderAlpha = 0.84f;
        internal const float StockGridAlpha = 0.20f;
        internal const float StockPanelAlpha = 0.76f;
        internal const float StockCameraMarkerAlpha = 0.98f;
        // The radar feed's RawImage tint: the palette white, so the vanilla radar keeps its own colours.
        internal const float StockRadarAlpha = 0.90f;
        // A neutral black veil over the feed; carries no hue, so every preset shares it.
        internal static readonly HudRgba StockScanline = new HudRgba(0f, 0f, 0f, 0.20f);

        internal readonly HudRgba Border, Grid, Panel, Radar, Scanline, BootLine, CameraMarker;

        private CommandNetMinimapLook(
            HudRgba border,
            HudRgba grid,
            HudRgba panel,
            HudRgba radar,
            HudRgba scanline,
            HudRgba bootLine,
            HudRgba cameraMarker)
        {
            Border = border;
            Grid = grid;
            Panel = panel;
            Radar = radar;
            Scanline = scanline;
            BootLine = bootLine;
            CameraMarker = cameraMarker;
        }

        internal static CommandNetMinimapLook Stock(HudRgba paletteAccent, HudRgba palettePanel, HudRgba paletteWhite)
        {
            return new CommandNetMinimapLook(
                paletteAccent.WithAlpha(StockBorderAlpha),
                paletteAccent.WithAlpha(StockGridAlpha),
                palettePanel.WithAlpha(StockPanelAlpha),
                paletteWhite.WithAlpha(StockRadarAlpha),
                StockScanline,
                paletteAccent.WithAlpha(StockBorderAlpha),
                paletteAccent.WithAlpha(StockCameraMarkerAlpha));
        }

        public bool Equals(CommandNetMinimapLook other)
        {
            return Border.Equals(other.Border)
                   && Grid.Equals(other.Grid)
                   && Panel.Equals(other.Panel)
                   && Radar.Equals(other.Radar)
                   && Scanline.Equals(other.Scanline)
                   && BootLine.Equals(other.BootLine)
                   && CameraMarker.Equals(other.CameraMarker);
        }

        public override bool Equals(object obj)
        {
            return obj is CommandNetMinimapLook other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 31 + Border.GetHashCode();
                hash = hash * 31 + Grid.GetHashCode();
                hash = hash * 31 + Panel.GetHashCode();
                hash = hash * 31 + Radar.GetHashCode();
                hash = hash * 31 + Scanline.GetHashCode();
                hash = hash * 31 + BootLine.GetHashCode();
                hash = hash * 31 + CameraMarker.GetHashCode();
                return hash;
            }
        }

        public static bool operator ==(CommandNetMinimapLook left, CommandNetMinimapLook right) => left.Equals(right);

        public static bool operator !=(CommandNetMinimapLook left, CommandNetMinimapLook right) => !left.Equals(right);
    }
}
