using System;
using System.Diagnostics;

namespace Y4NGZUpgrades.Gui;

internal static class PlayerMenuTiming
{
    private static bool _firstOpenLogged;

    internal static void Reset() => _firstOpenLogged = false;
    internal static long Start() => Stopwatch.GetTimestamp();
    internal static double Elapsed(long started) => (Stopwatch.GetTimestamp() - started) * 1000d / Stopwatch.Frequency;
    internal static Scope Step(string name) => new Scope(name);

    // Called only after the controller, content and open motion all succeeded.
    internal static void FirstOpen(long started, bool prewarmed, double attachMilliseconds)
    {
        if (_firstOpenLogged) return;
        _firstOpenLogged = true;
        Plugin.CustomLogger?.LogInfo(FormattableString.Invariant(
            $"PlayerMenu first open: {Elapsed(started):F2} ms (prewarmed={(prewarmed ? "true" : "false")}, attach={attachMilliseconds:F2} ms)"));
    }

    internal readonly struct Scope : IDisposable
    {
        private readonly string _name;
        private readonly long _started;

        internal Scope(string name)
        {
            _name = name;
            _started = _firstOpenLogged ? 0 : Start();
        }

        public void Dispose()
        {
            if (_started != 0 && !_firstOpenLogged)
                Plugin.CustomLogger?.LogDebug(FormattableString.Invariant($"PlayerMenu step: {_name}, {Elapsed(_started):F2} ms"));
        }
    }
}
