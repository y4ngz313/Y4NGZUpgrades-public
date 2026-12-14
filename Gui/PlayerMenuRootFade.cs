using System;

namespace Y4NGZUpgrades.Gui;

// The root alpha is written after the Animator; section fades remain on its separate layer.
internal sealed class PlayerMenuRootFade
{
    internal const float OpenSeconds = 0.18f;
    internal const float CloseSeconds = 0.12f;
    internal const float MaxStepSeconds = 1f / 30f;
    internal float Alpha { get; private set; }
    internal bool Running { get; private set; }
    private float _from, _target, _elapsed, _duration;
    private int _startedFrame;

    internal void Begin(bool opening, float current, bool reduce, int frame)
    {
        _from = current;
        _target = opening ? 1f : 0f;
        _duration = opening ? OpenSeconds : CloseSeconds;
        _elapsed = 0f;
        _startedFrame = frame;
        Alpha = reduce ? _target : current;
        Running = !reduce;
    }

    internal void Advance(float delta, int frame, bool reduce)
    {
        if (!Running) return;
        if (reduce) { Alpha = _target; Running = false; return; }
        if (frame == _startedFrame) return;
        _elapsed += Math.Max(0f, Math.Min(delta, MaxStepSeconds));
        float t = _duration - _elapsed <= 0.000001f ? 1f : _elapsed / _duration;
        Alpha = t == 1f ? _target : _from + (_target - _from) * t * t * (3f - 2f * t);
        Running = t < 1f;
    }
}
