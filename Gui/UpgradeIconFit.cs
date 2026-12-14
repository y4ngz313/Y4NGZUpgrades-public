using System;

namespace Y4NGZUpgrades.Gui
{
    /// <summary>A texture window that keeps transparent padding in displayed pixels.</summary>
    internal static class UpgradeIconFit
    {
        internal const double Margin = 2;

        internal static TagRect Fit(double left, double bottom, double width, double height,
            int textureWidth, int textureHeight, double slotWidth, double slotHeight)
        {
            double scale = Math.Max(width * textureWidth / Math.Max(1, slotWidth - 2 * Margin),
                height * textureHeight / Math.Max(1, slotHeight - 2 * Margin));
            double fittedWidth = scale * slotWidth / textureWidth;
            double fittedHeight = scale * slotHeight / textureHeight;
            return new TagRect(Start(left + width / 2, fittedWidth), Start(bottom + height / 2, fittedHeight),
                fittedWidth, fittedHeight);
        }

        private static double Start(double centre, double size) =>
            size <= 1 ? Math.Max(0, Math.Min(1 - size, centre - size / 2)) : centre - size / 2;
    }
}
