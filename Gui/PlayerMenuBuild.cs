using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Y4NGZUpgrades.Gui;

internal readonly struct PlayerMenuBuildStep
{
    internal readonly string Name;
    internal readonly Action Run;
    internal readonly bool BackgroundOnly;

    internal PlayerMenuBuildStep(string name, Action run, bool backgroundOnly = false)
    { Name = name; Run = run; BackgroundOnly = backgroundOnly; }
}

// One cursor for the coroutine and an early open. A cancelled epoch cannot claim another step.
internal sealed class PlayerMenuBuild
{
    private IReadOnlyList<PlayerMenuBuildStep> _steps = Array.Empty<PlayerMenuBuildStep>();
    private int _next;
    private bool _running;
    private bool _cancelled = true;
    internal int Epoch { get; private set; }
    internal int Completed { get; private set; }
    internal int Executed { get; private set; }
    internal double Milliseconds { get; private set; }
    internal bool Ready => !_cancelled && !_running && Completed == _steps.Count;

    internal int Begin(IReadOnlyList<PlayerMenuBuildStep> steps)
    {
        Cancel();
        _steps = steps;
        _next = Completed = Executed = 0;
        Milliseconds = 0;
        _cancelled = false;
        return Epoch;
    }

    internal bool Advance(int epoch, bool background = true)
    {
        if (epoch != Epoch || _cancelled || _running || _next == _steps.Count) return false;
        PlayerMenuBuildStep step = _steps[_next++];
        _running = true;
        long started = Stopwatch.GetTimestamp();
        try
        {
            if (background || !step.BackgroundOnly)
            {
                step.Run();
                if (epoch == Epoch) Executed++;
            }
            if (epoch == Epoch) Completed++;
        }
        catch (Exception ex)
        {
            if (epoch == Epoch) Cancel();
            throw new InvalidOperationException($"PlayerMenu step '{step.Name}' failed.", ex);
        }
        finally
        {
            if (epoch == Epoch)
            {
                Milliseconds += (Stopwatch.GetTimestamp() - started) * 1000d / Stopwatch.Frequency;
                _running = false;
            }
        }
        return epoch == Epoch && !_cancelled;
    }

    internal void Complete(int epoch, bool background = true)
    {
        while (Advance(epoch, background)) { }
    }

    internal void Cancel()
    {
        Epoch++;
        _cancelled = true;
        _running = false;
        _steps = Array.Empty<PlayerMenuBuildStep>();
    }
}
