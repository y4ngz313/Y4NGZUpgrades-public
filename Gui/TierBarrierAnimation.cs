using System;

namespace Y4NGZUpgrades.Gui;

/// <summary>Presentation time only; rank changes remain authoritative throughout the transition.</summary>
internal sealed class TierBarrierAnimation
{
    internal const float Duration = 0.940f, ReducedDuration = 0.100f;
    internal const float LockedScale = 0.75f, LockedContrast = 0.42f;
    internal static float ContrastAtScale(float scale) => LockedContrast + (1 - LockedContrast) * Ramp(scale, LockedScale, 1);
    internal static float IdleAlpha(float seconds, bool reduced) => reduced ? 1 : 0.86f + 0.14f * (float)Math.Cos(seconds * Math.PI);
    internal float Elapsed { get; private set; }
    internal bool Active { get; private set; }
    internal bool Reduced { get; private set; }
    internal bool FinalTier { get; private set; }
    private bool skipFrame;

    internal void Begin(bool reduced, bool finalTier)
    {
        Elapsed = 0;
        Reduced = reduced;
        FinalTier = finalTier;
        Active = true;
        skipFrame = true;
    }

    internal void Advance(float unscaledDelta)
    {
        if (!Active) return;
        if (skipFrame) { skipFrame = false; return; }
        Elapsed = Math.Min(Reduced ? ReducedDuration : Duration,
            Elapsed + Math.Max(0, Math.Min(1f / 30f, unscaledDelta)));
        Active = Elapsed < (Reduced ? ReducedDuration : Duration);
    }

    internal void Snap() { Elapsed = Reduced ? ReducedDuration : Duration; Active = false; }
    internal float Crossfade => Ramp(Elapsed, 0, ReducedDuration);
    internal float Shackle => Reduced ? 0 : Ramp(Elapsed, 0, 0.120f);
    internal float Fall => Reduced ? 0 : Square(Ramp(Elapsed, 0.120f, 0.500f));
    internal float Travel => Reduced ? 1 : Smooth(Ramp(Elapsed, 0.500f, 0.820f));
    internal float Connectors => Reduced ? 1 : Ramp(Elapsed, 0.680f, 0.820f);
    internal float OldLock => !Reduced && Elapsed < 0.500f ? 1 : 0;
    internal float NewLock => FinalTier ? 0 : Reduced ? 1 : Ramp(Elapsed, 0.820f, Duration);
    internal float Rail => FinalTier ? 1 - Ramp(Elapsed, 0.820f, Duration) : 1;
    internal static float Ramp(float time, float start, float end) => Math.Max(0, Math.Min(1, (time - start) / (end - start)));
    private static float Square(float x) => x * x;
    private static float Smooth(float x) => x * x * (3 - 2 * x);
}
