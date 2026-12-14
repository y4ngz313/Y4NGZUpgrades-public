using System;

namespace Y4NGZUpgrades.Gui;

// The stock content moves as one plane about the Panel centre; the plate never moves.
internal sealed class PlayerMenuSettle
{
    internal const float OpenSeconds = 0.18f;
    internal const float CloseSeconds = 0.12f;
    internal const float SmallScale = 0.98f;
    internal float Scale { get; private set; } = 1f;
    internal bool Running { get; private set; }
    private bool _opening;
    private float _from, _time;

    internal static bool Enabled(bool reduceMotion, bool themed) => !reduceMotion && !themed;

    internal void Begin(bool opening)
    {
        if (opening && !Running) Scale = SmallScale;
        _from = Scale;
        _time = 0f;
        _opening = opening;
        Running = true;
    }

    internal void Advance(float unscaledDeltaTime)
    {
        if (!Running) return;
        _time += Math.Max(0f, unscaledDeltaTime);
        float u = Math.Min(1f, _time / (_opening ? OpenSeconds : CloseSeconds));
        float inverse = 1f - u;
        float eased = _opening ? 1f - inverse * inverse * inverse : u * u * (3f - 2f * u);
        float target = _opening ? 1f : SmallScale;
        Scale = u == 1f ? target : _from + (target - _from) * eased;
        Running = u < 1f;
    }

    internal void Rest()
    {
        Running = false;
        Scale = 1f;
    }

    internal static float Pivot(float restPivot, float panelCentre, float scale) =>
        panelCentre + (restPivot - panelCentre) * scale;
}
