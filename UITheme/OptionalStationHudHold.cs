using System;
using System.Reflection;

namespace Y4NGZUpgrades.UITheme
{
    /// <summary>
    /// Name-only bridge to Y4NGZCore's station HUD hold (#1523 S2): while the player menu is open and
    /// Y4NGZUI's <c>Hide HUD At Stations</c> setting is on, the stock HUD groups except the control
    /// tips are held at alpha 0 through Core's <c>StationHudHold</c> under the holder
    /// <see cref="Holder"/>. The setting reaches Core through <c>StationHudHideSignal</c>; without
    /// Y4NGZUI nothing is published, and without Core this bridge does nothing and logs nothing (the
    /// HUD surfaces bridge reports an absent Core), so the menu never hides the HUD. With a Core that
    /// lacks one of the two types or a member, it logs one warning naming it. Core is reached by
    /// reflection only and never referenced. Members resolve once per lifetime into cached delegates,
    /// so a call after the first resolve allocates nothing; a Core call that throws logs one warning
    /// and leaves the bridge inert until <see cref="Shutdown"/>. No Unity type is named here, so the
    /// net8 checks compile this file.
    /// </summary>
    internal static class OptionalStationHudHold
    {
        /// <summary>The holder id this plugin claims under in Core's HUD suppression registry.</summary>
        internal const string Holder = "Y4NGZUpgrades.PurchaseMenu";

        private const string SignalTypeName = "Y4NGZCore.Modules.Hud.StationHudHideSignal, Y4NGZCore";
        private const string HoldTypeName = "Y4NGZCompany.Experience.UITheme.StationHudHold, Y4NGZCore";

        private static readonly Func<string, Type> DefaultTypeResolver =
            typeName => Type.GetType(typeName, throwOnError: false);

        private static bool _resolved;
        private static bool _held;
        private static Func<bool> _isPublished;
        private static Func<bool> _hideAtStations;
        private static Action<string> _hold;
        private static Action<string> _release;
        private static Action<string> _releaseNow;

        /// <summary>Test seam: resolves an assembly-qualified type name, or returns null.</summary>
        internal static Func<string, Type> TypeResolver = DefaultTypeResolver;

        /// <summary>True while this bridge holds the HUD under <see cref="Holder"/>.</summary>
        internal static bool IsHeld => _held;

        /// <summary>
        /// Call every frame the menu is open: holds (re-asserts) the HUD while Core is present, a
        /// publisher exists and the setting is on; otherwise, if this bridge holds, releases it with
        /// Core's fade. <paramref name="open"/> false (the close began) releases the same way.
        /// </summary>
        internal static void Observe(bool open)
        {
            if (open && Bind())
            {
                try
                {
                    if (_isPublished() && _hideAtStations())
                    {
                        _hold(Holder);
                        _held = true;
                        return;
                    }
                }
                catch (Exception ex)
                {
                    Fail("Hold", ex);
                    return;
                }
            }

            if (_held)
                ReleaseHeld(now: false);
        }

        /// <summary>Instant release, when this bridge holds: death, an interrupted close, a destroyed root.</summary>
        internal static void ReleaseNow()
        {
            if (_held)
                ReleaseHeld(now: true);
        }

        /// <summary>
        /// Plugin teardown: releases a held claim instantly through Core (guarded, never throws),
        /// then forgets the resolution; the next use resolves again.
        /// </summary>
        internal static void Shutdown()
        {
            ReleaseNow();
            _isPublished = null;
            _hideAtStations = null;
            _hold = null;
            _release = null;
            _releaseNow = null;
            _held = false;
            _resolved = false;
        }

        /// <summary>
        /// A theme rebuild has finished (built or failed). The superseded controller's teardown skipped
        /// the release because its replacement re-claims the same holder in OpenCursor, so only when no
        /// live replacement menu exists does the claim have to be released here, instantly.
        /// </summary>
        internal static void AfterRebuild(bool replacementOpen)
        {
            if (!replacementOpen)
                ReleaseNow();
        }

        /// <summary>Test seam: <see cref="Shutdown"/>, then restore the default resolver.</summary>
        internal static void ResetForTests()
        {
            Shutdown();
            TypeResolver = DefaultTypeResolver;
        }

        private static void ReleaseHeld(bool now)
        {
            _held = false;
            try
            {
                (now ? _releaseNow : _release)(Holder);
            }
            catch (Exception ex)
            {
                Fail(now ? "ReleaseNow" : "Release", ex);
            }
        }

        private static bool Bind()
        {
            if (_resolved)
                return _hold != null;

            _resolved = true;
            Func<string, Type> resolve = TypeResolver ?? DefaultTypeResolver;
            try
            {
                Type signal = resolve(SignalTypeName);
                Type hold = resolve(HoldTypeName);
                Func<bool> isPublished = signal == null ? null : Getter(signal, "IsPublished");
                Func<bool> hideAtStations = signal == null ? null : Getter(signal, "HideAtStations");
                Action<string> holdMethod = hold == null ? null : Method(hold, "Hold");
                Action<string> release = hold == null ? null : Method(hold, "Release");
                Action<string> releaseNow = hold == null ? null : Method(hold, "ReleaseNow");
                string missing = signal == null ? "StationHudHideSignal"
                    : hold == null ? "StationHudHold"
                    : isPublished == null ? "StationHudHideSignal.IsPublished"
                    : hideAtStations == null ? "StationHudHideSignal.HideAtStations"
                    : holdMethod == null ? "StationHudHold.Hold(string)"
                    : release == null ? "StationHudHold.Release(string)"
                    : releaseNow == null ? "StationHudHold.ReleaseNow(string)"
                    : null;
                if (missing == null)
                {
                    _isPublished = isPublished;
                    _hideAtStations = hideAtStations;
                    _hold = holdMethod;
                    _release = release;
                    _releaseNow = releaseNow;
                    return true;
                }

                if (OptionalHudSurfaces.CoreIsPresent(resolve))
                    OptionalHudSurfaces.Warn?.Invoke(OptionalHudSurfaces.Tag + "Y4NGZCore has no " + missing
                        + "; the player menu keeps the HUD for this session; update Y4NGZCore.");
                return false;
            }
            catch (Exception ex)
            {
                OptionalHudSurfaces.Warn?.Invoke(OptionalHudSurfaces.Tag + "StationHudHold could not be bound ("
                    + OptionalHudSurfaces.Describe(ex) + "); the player menu keeps the HUD for this session; check the Y4NGZCore version.");
                return false;
            }
        }

        private static Func<bool> Getter(Type type, string name)
        {
            MethodInfo getter = type.GetProperty(name, BindingFlags.Public | BindingFlags.Static, null, typeof(bool), Type.EmptyTypes, null)
                ?.GetGetMethod();
            return getter == null ? null : (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), getter);
        }

        private static Action<string> Method(Type type, string name)
        {
            MethodInfo method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
            return method == null || method.ReturnType != typeof(void)
                ? null
                : (Action<string>)Delegate.CreateDelegate(typeof(Action<string>), method);
        }

        // One warning, then inert for the rest of this lifetime. A hold Core could not release is
        // Core's to restore at its own boundaries.
        private static void Fail(string operation, Exception ex)
        {
            _isPublished = null;
            _hideAtStations = null;
            _hold = null;
            _release = null;
            _releaseNow = null;
            _held = false;
            OptionalHudSurfaces.Warn?.Invoke("StationHudHold." + operation + " failed (" + OptionalHudSurfaces.Describe(ex)
                + "); the player menu keeps the HUD for this session.");
        }
    }
}
