using System;

namespace Y4NGZUpgrades.Gui;

internal static class PlayerMenuScale
{
    // Immersive puts the size factor in its canvas scaler. Other themes use a height-matched canvas.
    internal static float Fit(float canvasWidth, float canvasHeight, float panelWidth, float panelHeight,
        float menuScale, float sizeFactor, bool canvasOwnsSize)
    {
        float requested = menuScale * (canvasOwnsSize ? 1f : sizeFactor);
        if (canvasWidth <= 0f || canvasHeight <= 0f || panelWidth <= 0f || panelHeight <= 0f)
            return requested;
        float fit = Math.Min((canvasWidth - 40f) / panelWidth, (canvasHeight - 40f) / panelHeight);
        return Math.Min(requested, Math.Max(0.1f, fit));
    }
}
