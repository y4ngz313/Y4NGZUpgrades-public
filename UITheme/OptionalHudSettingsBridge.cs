using System;
using System.Collections.Generic;
using System.Reflection;

namespace Y4NGZUpgrades.UITheme
{
    /// <summary>
    /// Reflection-only bridge to <c>Y4NGZCore.Modules.ModuleCapabilityRegistry</c>'s
    /// <c>"y4ngz.ui.hud-settings"</c> capability (<c>D8</c>). Registers the 3-mode
    /// <c>"Player name tags"</c> <c>HudSettingsDropdown</c> with live preview and commit callbacks,
    /// retrying automatically on <c>CapabilityRegistered</c> and <c>StartOfRound</c>/<c>HUDManager</c>
    /// awake so plugin load order never matters. Degrades cleanly as a silent no-op when
    /// <c>Y4NGZCore</c> or <c>Y4NGZUI</c> is absent. Unity-free so <c>HudSkinChecks</c> compiles it.
    /// </summary>
    internal static class OptionalHudSettingsBridge
    {
        internal const string CapabilityId = "y4ngz.ui.hud-settings";
        internal const string Section = "Elements";
        internal const string RowId = "y4ngz.upgrades.player-name-tags";
        internal const string RowLabel = "Player name tags";
        internal const string RowDescription =
            "Orbit Rank + Hover shows crewmate rank tags in orbit and look-at names on moons; "
            + "Vanilla Hover Only shows only look-at names; Off hides all player name tags.";

        private const string RegistryTypeName = "Y4NGZCore.Modules.ModuleCapabilityRegistry, Y4NGZCore";
        private const string HostTypeName = "Y4NGZCompany.Experience.UITheme.IHudSettingsHost, Y4NGZCore";
        private const string ControlTypeName = "Y4NGZCompany.Experience.UITheme.HudSettingsControl, Y4NGZCore";
        private const string DropdownTypeName = "Y4NGZCompany.Experience.UITheme.HudSettingsDropdown, Y4NGZCore";

        private static readonly string[] DefaultOptions =
        {
            "Orbit Rank + Hover",
            "Vanilla Hover Only",
            "Off"
        };

        private static readonly Func<string, Type> DefaultTypeResolver =
            typeName => Type.GetType(typeName, throwOnError: false);

        private static OptionalTypeResolver _registryResolver = CreateResolver(RegistryTypeName);
        private static OptionalTypeResolver _hostResolver = CreateResolver(HostTypeName);
        private static OptionalTypeResolver _controlResolver = CreateResolver(ControlTypeName);
        private static OptionalTypeResolver _dropdownResolver = CreateResolver(DropdownTypeName);

        private static bool _installed;
        private static bool _contractBound;
        private static bool _disabled;
        private static EventInfo _capabilityRegisteredEvent;
        private static Delegate _capabilityRegisteredHandler;
        private static MethodInfo _getCapabilityMethod;
        private static MethodInfo _hostRegisterMethod;
        private static ConstructorInfo _dropdownConstructor;
        private static object _registeredHost;

        private static IReadOnlyList<string> _options = DefaultOptions;
        private static int _defaultIndex;
        private static Func<int> _read;
        private static Action<int> _commit;
        private static Action<int> _preview;
        private static bool _warnedFailure;

        /// <summary>Test seam: resolves an assembly-qualified type name, or returns null.</summary>
        internal static Func<string, Type> TypeResolver = DefaultTypeResolver;

        /// <summary>Log seam for unexpected contract skew when Core is present.</summary>
        internal static Action<string> Warn;

        /// <summary>True once the dropdown row has been accepted by the current live host.</summary>
        internal static bool IsRegistered => _registeredHost != null;

        internal static void Install(
            Func<int> read,
            Action<int> commit,
            Action<int> preview,
            IReadOnlyList<string> options = null,
            int defaultIndex = 0)
        {
            _read = read ?? throw new ArgumentNullException(nameof(read));
            _commit = commit ?? throw new ArgumentNullException(nameof(commit));
            _preview = preview;
            _options = options ?? DefaultOptions;
            _defaultIndex = defaultIndex;
            _installed = true;

            TryRegister();
        }

        /// <summary>
        /// Safe to call repeatedly (e.g. from <c>StartOfRound.Awake</c> and <c>HUDManager.Awake</c>)
        /// so late-loaded optional assemblies still bind and register exactly once per host instance.
        /// </summary>
        internal static bool TryRegister()
        {
            if (_disabled || !_installed || _read == null || _commit == null)
                return false;

            try
            {
                if (!EnsureContractBound())
                    return false;

                object host = _getCapabilityMethod.Invoke(null, new object[] { CapabilityId });
                if (host == null)
                    return false;

                if (ReferenceEquals(host, _registeredHost))
                    return true;

                object dropdown = _dropdownConstructor.Invoke(new object[]
                {
                    RowId,
                    RowLabel,
                    RowDescription,
                    _options,
                    _defaultIndex,
                    _read,
                    _commit,
                    _preview
                });

                object result = _hostRegisterMethod.Invoke(host, new object[] { Section, dropdown });
                if (result is bool accepted && !accepted)
                    return false;

                _registeredHost = host;
                return true;
            }
            catch (Exception ex)
            {
                _disabled = true;
                WarnOnce("Registering '" + RowId + "' with Y4NGZUI HUD settings failed ("
                    + OptionalHudSurfaces.Describe(ex)
                    + "); the player name tags option remains configurable in Y4NGZUpgrades.cfg.");
                return false;
            }
        }

        internal static void Shutdown()
        {
            if (_capabilityRegisteredEvent != null && _capabilityRegisteredHandler != null)
            {
                try
                {
                    _capabilityRegisteredEvent.RemoveEventHandler(null, _capabilityRegisteredHandler);
                }
                catch
                {
                    // Teardown is best-effort.
                }
            }

            _capabilityRegisteredEvent = null;
            _capabilityRegisteredHandler = null;
            _getCapabilityMethod = null;
            _hostRegisterMethod = null;
            _dropdownConstructor = null;
            _registeredHost = null;
            _contractBound = false;
            _disabled = false;
            _installed = false;
            _read = null;
            _commit = null;
            _preview = null;
            _options = DefaultOptions;
            _defaultIndex = 0;
            _warnedFailure = false;

            _registryResolver.Reset();
            _hostResolver.Reset();
            _controlResolver.Reset();
            _dropdownResolver.Reset();
        }

        internal static void ResetForTests()
        {
            Shutdown();
            TypeResolver = DefaultTypeResolver;
            Warn = null;
            RebuildResolvers();
        }

        private static bool EnsureContractBound()
        {
            if (_disabled)
                return false;

            if (_contractBound)
                return _getCapabilityMethod != null && _hostRegisterMethod != null && _dropdownConstructor != null;

            try
            {
                // Reset resolvers before binding so a retry on StartOfRound/HUDManager Awake can still
                // discover an assembly that loaded after Plugin.Awake.
                RebuildResolvers();

                Type registryType = _registryResolver.Resolve();
                if (registryType == null)
                {
                    // Y4NGZCore is absent: completely normal standalone install.
                    return false;
                }

                _contractBound = true;
                Type hostType = _hostResolver.Resolve();
                Type controlType = _controlResolver.Resolve();
                Type dropdownType = _dropdownResolver.Resolve();
                if (hostType == null || controlType == null || dropdownType == null)
                {
                    _disabled = true;
                    WarnOnce("Y4NGZCore is present without HUD settings host contracts; '" + RowId + "' stays in Y4NGZUpgrades.cfg only.");
                    return false;
                }

                MethodInfo genericGet = null;
                foreach (MethodInfo candidate in registryType.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (candidate.Name == "Get"
                        && candidate.IsGenericMethodDefinition
                        && candidate.GetGenericArguments().Length == 1
                        && candidate.GetParameters().Length == 1
                        && candidate.GetParameters()[0].ParameterType == typeof(string))
                    {
                        genericGet = candidate;
                        break;
                    }
                }

                MethodInfo registerMethod = hostType.GetMethod(
                    "Register",
                    BindingFlags.Public | BindingFlags.Instance,
                    null,
                    new[] { typeof(string), controlType },
                    null);

                ConstructorInfo dropdownCtor = dropdownType.GetConstructor(
                    BindingFlags.Public | BindingFlags.Instance,
                    null,
                    new[]
                    {
                        typeof(string),
                        typeof(string),
                        typeof(string),
                        typeof(IReadOnlyList<string>),
                        typeof(int),
                        typeof(Func<int>),
                        typeof(Action<int>),
                        typeof(Action<int>)
                    },
                    null);

                if (genericGet == null || registerMethod == null || dropdownCtor == null)
                {
                    _disabled = true;
                    WarnOnce("Y4NGZCore HUD settings contract shape differs from expected; '" + RowId + "' stays in Y4NGZUpgrades.cfg only.");
                    return false;
                }

                _getCapabilityMethod = genericGet.MakeGenericMethod(hostType);
                _hostRegisterMethod = registerMethod;
                _dropdownConstructor = dropdownCtor;

                SubscribeCapabilityRegistered(registryType);
                return true;
            }
            catch (Exception ex)
            {
                _disabled = true;
                _contractBound = true;
                _getCapabilityMethod = null;
                _hostRegisterMethod = null;
                _dropdownConstructor = null;
                WarnOnce("Binding Y4NGZCore HUD settings capability failed ("
                    + OptionalHudSurfaces.Describe(ex)
                    + "); '" + RowId + "' stays in Y4NGZUpgrades.cfg only.");
                return false;
            }
        }

        private static void SubscribeCapabilityRegistered(Type registryType)
        {
            if (_capabilityRegisteredHandler != null)
                return;

            EventInfo registeredEvent = registryType.GetEvent(
                "CapabilityRegistered",
                BindingFlags.Public | BindingFlags.Static);
            if (registeredEvent == null || registeredEvent.EventHandlerType != typeof(Action<string>))
                return;

            Action<string> callback = OnCapabilityRegistered;
            _capabilityRegisteredEvent = registeredEvent;
            _capabilityRegisteredHandler = callback;
            registeredEvent.AddEventHandler(null, callback);
        }

        private static void OnCapabilityRegistered(string capabilityId)
        {
            if (string.Equals(capabilityId?.Trim(), CapabilityId, StringComparison.OrdinalIgnoreCase))
                TryRegister();
        }

        private static OptionalTypeResolver CreateResolver(string typeName)
        {
            return new OptionalTypeResolver(
                new[] { typeName },
                name => (TypeResolver ?? DefaultTypeResolver)(name));
        }

        private static void RebuildResolvers()
        {
            _registryResolver = CreateResolver(RegistryTypeName);
            _hostResolver = CreateResolver(HostTypeName);
            _controlResolver = CreateResolver(ControlTypeName);
            _dropdownResolver = CreateResolver(DropdownTypeName);
        }

        private static void WarnOnce(string message)
        {
            if (_warnedFailure)
                return;
            _warnedFailure = true;
            Warn?.Invoke("[Y4NGZUpgrades.HudSettings] " + message);
        }
    }
}
