using System;

namespace Y4NGZUpgrades.Effects
{
    // The colour a caller asks for. Names and values are part of the bridge API that
    // ForemanPingPatch, SixthSensePatch and SquadSightPatch call; SlotFor maps them to a colour.
    internal enum UpgradeOutlineChannel
    {
        Danger = 0,
        Friendly = 1,
        Utility = 2
    }

    // The stepped halo style table (docs/OUTLINE_HALO.md sections 1-3): band radii, alphas, palette,
    // the vanilla scan-node pop-in and fade, and the rule that picks one value for a shared outline.
    // Plain C# with no UnityEngine reference, so verification/OutlineHaloChecks compiles this file
    // and pins every number.
    internal static class OutlineHaloStyle
    {
        internal const int ReferenceTargetHeight = 520;
        internal const int NearBandPixels = 2;
        internal const int FarBandPixels = 4;
        internal const int MaxNearBandPixels = 4;
        internal const int MaxFarBandPixels = 8;
        internal const float NearAlpha = 0.45f;
        internal const float FarAlpha = 0.18f;
        internal const float HiddenAlphaFactor = 0.40f;
        internal const float HiddenDepthToleranceFraction = 0.02f;
        internal const float HiddenDepthToleranceMetres = 0.05f;
        internal const int OccupancyBlockPixels = 8;
        internal const float PopInSeconds = 0.45f;
        internal const float FadeOutSeconds = 0.2333f;

        // Colour slots of this copy: cakeslice.Outline.color and the shader's _Y4NGZHaloColor<slot>.
        internal const int RedSlot = 0;
        internal const int BlueSlot = 1;
        internal const int GreenSlot = 2;
        internal const int SlotCount = 3;

        // No colour slot yet: the start value of a KeepStrongest fold.
        internal const int NoSlot = -1;

        // Vanilla scan colours, sRGB 0-255.
        internal static readonly byte[] Red = { 255, 10, 0 };
        internal static readonly byte[] Blue = { 0, 178, 255 };
        internal static readonly byte[] Green = { 88, 255, 0 };

        // ObjectScannerUIAppear.anim, Circle CanvasGroup alpha.
        internal static readonly float[] PopInKeyTimes = { 0f, 0.0667f, 0.25f, 0.45f };
        internal static readonly float[] PopInKeyValues = { 0f, 0.3f, 0.8425f, 1f };

        // ObjectScannerUIDisappear.anim, Circle CanvasGroup alpha. Vanilla authors this clip but
        // never plays it (scan nodes are SetActive(false)).
        internal static readonly float[] FadeKeyTimes = { 0f, 0.0333f, 0.1167f, 0.2333f };
        internal static readonly float[] FadeKeyValues = { 1f, 1f, 0.3f, 0f };

        // Danger is red (enemies, traps), Friendly blue (teammates), Utility green on a scrap item
        // and blue on everything else (tools, entrances, mainframes, locations, interactables).
        internal static int SlotFor(UpgradeOutlineChannel channel, bool isScrap)
        {
            switch (channel)
            {
                case UpgradeOutlineChannel.Danger:
                    return RedSlot;
                case UpgradeOutlineChannel.Friendly:
                    return BlueSlot;
                default:
                    return isScrap ? GreenSlot : BlueSlot;
            }
        }

        internal static byte[] SlotColor(int slot)
        {
            switch (slot)
            {
                case RedSlot:
                    return Red;
                case BlueSlot:
                    return Blue;
                case GreenSlot:
                    return Green;
                default:
                    throw new ArgumentOutOfRangeException(nameof(slot), slot, "Outline colour slot must be 0, 1 or 2.");
            }
        }

        // One outline tracked by several drivers (nested targets) shows the strongest: fold every
        // active driver through this from opacity 0 and NoSlot. The highest opacity wins and gives
        // its colour slot, a tie goes to the lower slot (red, then blue, then green), and NaN never
        // wins, so the result does not depend on the order of the drivers.
        internal static void KeepStrongest(float opacity, int slot, ref float strongestOpacity, ref int strongestSlot)
        {
            if (opacity > strongestOpacity
                || (opacity == strongestOpacity && (strongestSlot == NoSlot || slot < strongestSlot)))
            {
                strongestOpacity = opacity;
                strongestSlot = slot;
            }
        }

        // Band radii in target pixels for a target (mask) height; the far cap of 8 bounds the
        // shader's per-pixel loop.
        internal static void BandRadii(int targetHeight, out int near, out int far)
        {
            double scale = targetHeight / (double)ReferenceTargetHeight;
            near = Clamp((int)Math.Floor(NearBandPixels * scale + 0.5), 1, MaxNearBandPixels);
            far = Clamp((int)Math.Floor(FarBandPixels * scale + 0.5), near + 1, MaxFarBandPixels);
        }

        internal static float PopIn(float t)
        {
            return float.IsNaN(t) ? 0f : Evaluate(PopInKeyTimes, PopInKeyValues, t);
        }

        internal static float Fade(float t)
        {
            return float.IsNaN(t) ? 0f : Evaluate(FadeKeyTimes, FadeKeyValues, t);
        }

        // The pop-in time that reaches this opacity; PopIn rises strictly, so it is unique.
        internal static float InversePopIn(float opacity)
        {
            int last = PopInKeyValues.Length - 1;
            if (!(opacity > PopInKeyValues[0]))
                return PopInKeyTimes[0];
            if (opacity >= PopInKeyValues[last])
                return PopInKeyTimes[last];

            for (int i = 1; i <= last; i++)
            {
                if (opacity > PopInKeyValues[i])
                    continue;

                float u = (opacity - PopInKeyValues[i - 1]) / (PopInKeyValues[i] - PopInKeyValues[i - 1]);
                return PopInKeyTimes[i - 1] + (PopInKeyTimes[i] - PopInKeyTimes[i - 1]) * u;
            }

            return PopInKeyTimes[last];
        }

        // One envelope per outlined target: pop in from shownAt while held, then fade from the
        // level the hold reached.
        internal static float Opacity(float now, float shownAt, float holdUntil)
        {
            if (now <= holdUntil)
                return PopIn(now - shownAt);

            return PopIn(holdUntil - shownAt) * Fade(now - holdUntil);
        }

        internal static bool FadeFinished(float now, float holdUntil)
        {
            float t = now - holdUntil;
            return float.IsNaN(t) || t >= FadeOutSeconds;
        }

        private static float Evaluate(float[] times, float[] values, float t)
        {
            int last = times.Length - 1;
            if (t <= times[0])
                return values[0];
            if (t >= times[last])
                return values[last];

            for (int i = 1; i <= last; i++)
            {
                if (t > times[i])
                    continue;

                float u = (t - times[i - 1]) / (times[i] - times[i - 1]);
                return values[i - 1] + (values[i] - values[i - 1]) * u;
            }

            return values[last];
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value < min)
                return min;
            return value > max ? max : value;
        }
    }
}
