using System;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>The MAP tab's zoom input rule: the zoom keys and the mouse wheel. Unity-free on purpose.</summary>
    internal static class FieldTabletMapZoom
    {
        internal const float Step = 0.12f;
        internal const float ScrollDeadzone = 0.01f;

        /// <summary>The zoom change for one frame: one step per zoom key pressed, one step toward the
        /// wheel's direction when it moves past the deadzone. Positive zooms in.</summary>
        internal static float MapZoomStep(bool zoomIn, bool zoomOut, float scrollY)
        {
            float delta = 0f;
            if (zoomIn)
                delta += Step;
            if (zoomOut)
                delta -= Step;
            if (Math.Abs(scrollY) > ScrollDeadzone)
                delta += scrollY > 0f ? Step : -Step;
            return delta;
        }
    }
}
