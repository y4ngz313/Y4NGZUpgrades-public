using System;
using System.Globalization;
using System.Reflection;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// Ship Systems' public battery state, <c>ShipSystemsApi.IsBatteryBroken()</c> and
    /// <c>IsShipPowerOnline()</c>, bound once per session as delegates for the battery XP hooks.
    /// A <c>ShipSystemsApi</c> without <c>ProtocolVersion</c> is protocol 1. Another protocol, a missing
    /// or misshapen call, or a missing hook target leaves every hook off with one Warning; Ship
    /// Systems absent binds nothing and logs nothing.
    /// </summary>
    internal sealed class ShipBatteryStateLink
    {
        internal const string ApiTypeName = "Y4NGZCompany.ShipSystems.Layout.ShipSystemsApi";
        internal const int SupportedProtocolVersion = 1;

        private const string MissingMembersWarning =
            "[Progression] Ship Systems is installed but its battery restore/break members were not found; "
            + "ship battery XP is inactive.";

        private readonly Func<string> _label;
        private readonly Action<string> _warn;
        private readonly Action<string> _debug;

        private bool _resolved;
        private bool _available;
        private Func<bool> _isBatteryBroken;
        private Func<bool> _isShipPowerOnline;
        private bool _readFailureWarned;

        internal ShipBatteryStateLink(Func<string> label, Action<string> warn, Action<string> debug)
        {
            _label = label;
            _warn = warn;
            _debug = debug;
        }

        /// <summary>
        /// Binds the two calls and, through <paramref name="resolveHooks"/>, the hook targets; the first
        /// answer is kept for the session.
        /// </summary>
        internal bool Bind(bool shipSystemsLoaded, Func<Type> findApi, Func<bool> resolveHooks)
        {
            if (_resolved)
                return _available;

            _resolved = true;
            if (!shipSystemsLoaded)
                return false;

            try
            {
                Type api = findApi();
                FieldInfo version = api?.GetField("ProtocolVersion", BindingFlags.Public | BindingFlags.Static);
                if (version != null)
                {
                    object raw = version.IsLiteral ? version.GetRawConstantValue() : null;
                    if (!(raw is int protocol) || protocol != SupportedProtocolVersion)
                    {
                        string found = raw is int value
                            ? value.ToString(CultureInfo.InvariantCulture)
                            : "not an int constant";
                        _warn($"[Progression] {_label()} battery protocol is {found}, Y4NGZUpgrades supports "
                            + $"{SupportedProtocolVersion}; ship battery XP is inactive.");
                        return false;
                    }
                }

                Func<bool> isBatteryBroken = BindCall(api, "IsBatteryBroken");
                Func<bool> isShipPowerOnline = BindCall(api, "IsShipPowerOnline");
                if (isBatteryBroken == null || isShipPowerOnline == null)
                {
                    return Unavailable(api == null
                        ? "ShipSystemsApi not found"
                        : "ShipSystemsApi.IsBatteryBroken or IsShipPowerOnline is missing or not public static bool()");
                }

                if (!resolveHooks())
                    return Unavailable("a ShipSystemsController battery hook target was not found");

                _isBatteryBroken = isBatteryBroken;
                _isShipPowerOnline = isShipPowerOnline;
                return _available = true;
            }
            catch (Exception ex)
            {
                return Unavailable("binding threw " + ex);
            }
        }

        /// <summary>Ship Systems' answer; false when unbound or when the call throws.</summary>
        internal bool IsBatteryBroken() => Read(_isBatteryBroken);

        /// <summary>Ship Systems' answer; false when unbound or when the call throws.</summary>
        internal bool IsShipPowerOnline() => Read(_isShipPowerOnline);

        private bool Read(Func<bool> call)
        {
            if (call == null)
                return false;

            try
            {
                return call();
            }
            catch (Exception ex)
            {
                if (!_readFailureWarned)
                {
                    _readFailureWarned = true;
                    _warn($"[Progression] {_label()} failed to report the ship battery state; ship battery XP "
                        + "may credit or skip a restore wrongly.");
                    _debug("[Progression] Ship battery state exception: " + ex);
                }

                return false;
            }
        }

        private bool Unavailable(string detail)
        {
            _warn(MissingMembersWarning);
            _debug("[Progression] Ship battery XP bind: " + detail + ".");
            return false;
        }

        private static Func<bool> BindCall(Type api, string name)
        {
            MethodInfo method = api?.GetMethod(
                name,
                BindingFlags.Public | BindingFlags.Static,
                null,
                Type.EmptyTypes,
                null);
            return method != null && method.ReturnType == typeof(bool)
                ? (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), method)
                : null;
        }
    }
}
