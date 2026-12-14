using System;
using System.Collections.Generic;

namespace Y4NGZUpgrades.Gui;

// Owns reuse and retry decisions independently of the Unity coroutine and the key-press caller.
internal sealed class PlayerMenuPreparation
{
    private readonly Func<bool, IReadOnlyList<PlayerMenuBuildStep>> _steps;
    private readonly Action _release;
    private bool _started;
    private string _palette;
    internal PlayerMenuBuild Build { get; } = new PlayerMenuBuild();
    internal bool Ready => _started && Build.Ready;

    internal PlayerMenuPreparation(Func<bool, IReadOnlyList<PlayerMenuBuildStep>> steps, Action release)
    { _steps = steps; _release = release; }

    internal bool ThemeDiffers(string palette) => _started && _palette != palette;

    internal void Ensure(string palette, bool background = true)
    {
        if (ThemeDiffers(palette)) Discard();
        if (_started) return;
        try
        {
            _palette = palette;
            _started = true;
            Build.Begin(_steps(background));
        }
        catch { Discard(); throw; }
    }

    internal bool Advance(int epoch)
    {
        try { return Build.Advance(epoch); }
        catch { Discard(); throw; }
    }

    internal bool CompleteForOpen(string palette, out bool prewarmed)
    {
        prewarmed = false;
        Ensure(palette, background: false);
        bool alreadyReady = Ready;
        try { Build.Complete(Build.Epoch, background: false); }
        catch { Discard(); throw; }
        prewarmed = alreadyReady && Ready;
        return Ready;
    }

    // Close already owns the objects; forget the cursor before any teardown callback can restart it.
    internal void Forget()
    {
        _started = false;
        Build.Cancel();
    }

    internal void Discard()
    {
        Forget();
        _release();
    }
}
