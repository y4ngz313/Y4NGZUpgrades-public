using System;
using System.Collections.Generic;
using System.Reflection;
using GameNetcodeStuff;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Y4NGZUpgrades.UITheme
{
    // Mirrors Core's HudColorPreset numbers: the provider's value is read by number.
    internal enum HudColorPreset
    {
        Default = 0,

        // 1 was Orange (retired #1523 S1; a provider's 1 reads as Default). Never reuse.

        Green = 2,
        Blue = 3
    }

    // Mirrors Core's UiColorTheme numbers.
    internal enum UiColorTheme
    {
        // 0 was Orange (retired #1523 S1). Never reuse.

        Green = 1,
        Blue = 2,
        Vanilla = 3
    }

    /// <summary>
    /// Upgrades-owned UI palette facade. It mirrors Y4NGZUI's selected palette through reflection,
    /// retains Contracted's delegating facade as a legacy fallback, and otherwise supplies the
    /// authored Vanilla table. This keeps every Upgrades UI usable without placing either presentation
    /// assembly in this project's reference table.
    /// </summary>
    internal static class UiTheme
    {
        private static readonly string[] ExternalTypeNames =
        {
            "Y4NGZUI.UiTheme, Y4NGZUI",
            "Y4NGZCompany.Experience.UITheme.UiTheme, Y4NGZCompany",
        };

        private static readonly OptionalTypeResolver ExternalThemeResolver =
            new OptionalTypeResolver(
                ExternalTypeNames,
                typeName => Type.GetType(typeName, throwOnError: false));

        private static Type _externalType;
        private static EventInfo _externalThemeChanged;
        private static Delegate _externalThemeHandler;
        private static Func<int, bool> _protectedSlotResolver;
        private static bool _initialized;

        // Preset picker surface: the provider's CommitPreset(<preset enum>), the enum it takes
        // and its CurrentPreset property. Resolved once per initialization lifetime, like the
        // type itself; the enum is only ever named here, never referenced at compile time.
        private static bool _presetApiResolved;
        private static MethodInfo _commitPreset;
        private static PropertyInfo _currentPresetProperty;
        private static Type _presetType;
        private static IReadOnlyList<string> _presetNames = Array.Empty<string>();
        // The retired preset's name (#1523 S1), as an older provider's enum still declares it.
        private const string RetiredPresetName = "Orange";

        // Contracted's facade forwards CommitPreset to this handler, which only Y4NGZUI installs.
        // The field lookup is cached; its value is read live because the owner sets it at Awake.
        private const string LegacyPresetCommandsTypeName =
            "Y4NGZCompany.Experience.UITheme.UiThemeCommands, Y4NGZCore";
        private static bool _legacyPresetHandlerResolved;
        private static FieldInfo _legacyPresetHandlerField;

        // The authored Vanilla table (#RRGGBBAA), copied once from Core's UiPalette.Vanilla. That table
        // and Y4NGZCompany docs/ui-presentation/11-color-themes-and-performance.md are the source of
        // truth: change a hex there first, then here. Read only when no theme provider answers.
        private static readonly PaletteData Vanilla = new PaletteData(
            accent: Rgba(0xFF7600FF),
            dim: Rgba(0xF36400E0),
            faint: Rgba(0x8A40003D),
            panel: Rgba(0x2A0A00E0),
            backplate: Rgba(0x2A0A00D1),
            border: Rgba(0xFF760099),
            white: Rgba(0xFFFFFFFF),
            muted: Rgba(0x959595D9),
            warning: Rgba(0xFFD000FF),
            danger: Rgba(0xDB211AFF));

        // A provider older than the Backplate and Border slots derives them as its palette did.
        private const float DerivedBackplateAlpha = 0.82f;
        private const float DerivedBorderAlpha = 0.6f;

        internal static event Action<HudColorPreset> ThemeChanged;

        internal static Func<int, bool> ProtectedSlotResolver
        {
            get => _protectedSlotResolver;
            set
            {
                _protectedSlotResolver = value;
                WriteExternalProtectedSlotResolver(value);
            }
        }

        /// <summary>
        /// The provider's effective preset. Default, the retired 1 (an older provider's Orange) and
        /// any unknown value read as Default.
        /// </summary>
        internal static HudColorPreset CurrentPreset
        {
            get
            {
                object value = ReadExternalProperty("CurrentPreset");
                if (value != null)
                {
                    try
                    {
                        int raw = Convert.ToInt32(value);
                        if (raw == (int)HudColorPreset.Green || raw == (int)HudColorPreset.Blue)
                            return (HudColorPreset)raw;
                    }
                    catch (Exception ex)
                    {
                        OptionalBridgeLog.Failed("UiTheme.CurrentPreset", "the preset reads as Default", ex);
                    }
                }

                return HudColorPreset.Default;
            }
        }

        internal static UiColorTheme CurrentTheme
        {
            get
            {
                switch (CurrentPreset)
                {
                    case HudColorPreset.Green: return UiColorTheme.Green;
                    case HudColorPreset.Blue: return UiColorTheme.Blue;
                    default: return UiColorTheme.Vanilla;
                }
            }
        }

        internal static Color Accent => ReadExternalColor("Accent", Vanilla.Accent);
        internal static Color Dim => ReadExternalColor("Dim", Vanilla.Dim);
        internal static Color Faint => ReadExternalColor("Faint", Vanilla.Faint);
        internal static Color Panel => ReadExternalColor("Panel", Vanilla.Panel);
        internal static Color Backplate =>
            ReadExternalColor("Backplate", "Panel", DerivedBackplateAlpha, Vanilla.Backplate);
        internal static Color Border => ReadExternalColor("Border", "Accent", DerivedBorderAlpha, Vanilla.Border);
        // Every provider that predates White draws it pure white, which is also the table's White.
        internal static Color White => ReadExternalColor("White", Vanilla.White);
        internal static Color Muted => ReadExternalColor("Muted", Vanilla.Muted);
        internal static Color Warning => ReadExternalColor("Warning", Vanilla.Warning);
        internal static Color Danger => ReadExternalColor("Danger", Vanilla.Danger);

        /// <summary>
        /// True when a theme owner can actually commit a preset: Y4NGZUI directly, or Contracted's
        /// facade with Y4NGZUI's handler installed. Without Y4NGZUI the facade's CommitPreset is a
        /// silent no-op, which is why the method's mere existence is not enough (#549).
        /// </summary>
        internal static bool CanPickPreset
        {
            get
            {
                ResolvePresetApi();
                return _commitPreset != null && HasPresetOwner();
            }
        }

        /// <summary>
        /// Simple name of the assembly that owns preset commits: the provider's own assembly when
        /// that is Y4NGZUI, else the assembly behind the handler installed on Contracted's facade.
        /// Null without an owner or when it cannot be read. Reads only; resolves like
        /// <see cref="CanPickPreset"/>.
        /// </summary>
        internal static string PresetOwnerAssemblyName
        {
            get
            {
                ResolvePresetApi();
                if (_externalType == null)
                    return null;

                try
                {
                    string provider = _externalType.Assembly.GetName().Name;
                    if (provider == "Y4NGZUI")
                        return provider;

                    if (!HasPresetOwner())
                        return null;

                    Delegate handler = _legacyPresetHandlerField?.GetValue(null) as Delegate;
                    return handler?.Method.DeclaringType?.Assembly.GetName().Name;
                }
                catch (Exception ex)
                {
                    OptionalBridgeLog.Failed("UiTheme.PresetOwner", "the preset owner reads as unknown", ex);
                    return null;
                }
            }
        }

        /// <summary>
        /// The provider's preset names in declared order, without the retired Orange an older
        /// provider still declares; empty without a provider.
        /// </summary>
        internal static IReadOnlyList<string> PresetNames
        {
            get
            {
                ResolvePresetApi();
                return _presetNames;
            }
        }

        /// <summary>
        /// The provider's active preset name, or null when it cannot be read. An older provider's
        /// retired Orange reads as its Default name, as <see cref="CurrentPreset"/> does.
        /// </summary>
        internal static string CurrentPresetName
        {
            get
            {
                ResolvePresetApi();
                if (_currentPresetProperty == null)
                    return null;

                try
                {
                    if (!(_currentPresetProperty.GetValue(null) is Enum preset))
                        return null;

                    string name = preset.ToString();
                    return IsRetiredPreset(name)
                        ? Enum.ToObject(preset.GetType(), (int)HudColorPreset.Default).ToString()
                        : name;
                }
                catch (Exception ex)
                {
                    OptionalBridgeLog.Failed("UiTheme.CurrentPreset", "the preset name reads as unknown", ex);
                    return null;
                }
            }
        }

        /// <summary>
        /// Commits <paramref name="name"/> through the provider, which saves it and raises
        /// ThemeChanged. False without a provider, for an unknown or retired name, or when the call fails.
        /// </summary>
        internal static bool TryCommitPreset(string name)
        {
            ResolvePresetApi();
            if (_commitPreset == null || string.IsNullOrEmpty(name) || IsRetiredPreset(name))
                return false;
            if (!HasPresetOwner())
                return false;

            try
            {
                object preset = Enum.Parse(_presetType, name);
                _commitPreset.Invoke(null, new[] { preset });
                return true;
            }
            catch (Exception ex)
            {
                Exception cause = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                OptionalBridgeLog.WarnOnce("commit:" + name, "[Y4NGZUpgrades] UI theme preset '" + name + "' could not be committed: " + cause.Message, ex);
                return false;
            }
        }

        // The retired Orange preset (#1523 S1). An older provider still declares it; it is never
        // listed, reported as current or committed.
        private static bool IsRetiredPreset(string name)
        {
            return string.Equals(name, RetiredPresetName, StringComparison.OrdinalIgnoreCase);
        }

        private static IReadOnlyList<string> LivePresetNames(Type presetType)
        {
            var names = new List<string>();
            foreach (string name in Enum.GetNames(presetType))
            {
                if (!IsRetiredPreset(name))
                    names.Add(name);
            }

            return names.AsReadOnly();
        }

        internal static void Initialize()
        {
            if (_initialized)
                return;

            _initialized = true;
            ResolveExternalTheme();
            if (_externalType == null && OptionalPluginCapabilities.Y4NGZUi)
                OptionalBridgeLog.Missing("Y4NGZUI", "UiTheme", "UI palettes use the built-in Vanilla table");
            ResolvePresetApi();
            SubscribeToExternalTheme();
            WriteExternalProtectedSlotResolver(_protectedSlotResolver);
        }

        internal static void Shutdown()
        {
            if (_externalThemeChanged != null && _externalThemeHandler != null)
            {
                try { _externalThemeChanged.RemoveEventHandler(null, _externalThemeHandler); }
                catch (Exception ex)
                {
                    OptionalBridgeLog.Failed("UiTheme.ThemeChanged (unsubscribe)", "the provider may keep calling a stale handler", ex);
                }
            }

            WriteExternalProtectedSlotResolver(null);
            _externalThemeChanged = null;
            _externalThemeHandler = null;
            _externalType = null;
            _presetApiResolved = false;
            _commitPreset = null;
            _currentPresetProperty = null;
            _presetType = null;
            _presetNames = Array.Empty<string>();
            _legacyPresetHandlerResolved = false;
            _legacyPresetHandlerField = null;
            ExternalThemeResolver.Reset();
            ThemeChanged = null;
            _initialized = false;
        }

        internal static void Refresh()
        {
            ResolveExternalTheme();
            MethodInfo refresh = _externalType?.GetMethod(
                "Refresh", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (refresh != null)
            {
                try
                {
                    refresh.Invoke(null, null);
                    if (_externalThemeHandler != null)
                        return;
                }
                catch (Exception ex)
                {
                    OptionalBridgeLog.Failed("UiTheme.Refresh", "the theme change is raised locally instead", ex);
                }
            }

            RaiseThemeChanged();
        }

        private static void ResolveExternalTheme()
        {
            _externalType = ExternalThemeResolver.Resolve();
        }

        private static void ResolvePresetApi()
        {
            if (_presetApiResolved)
                return;

            _presetApiResolved = true;
            ResolveExternalTheme();
            if (_externalType == null)
                return;

            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                _currentPresetProperty = _externalType.GetProperty("CurrentPreset", flags);
                foreach (MethodInfo method in _externalType.GetMethods(flags))
                {
                    if (method.Name != "CommitPreset")
                        continue;

                    ParameterInfo[] parameters = method.GetParameters();
                    if (parameters.Length != 1 || !parameters[0].ParameterType.IsEnum)
                        continue;

                    _presetType = parameters[0].ParameterType;
                    _presetNames = LivePresetNames(_presetType);
                    _commitPreset = method;
                    break;
                }

                if (IsY4ngzUiProvider())
                {
                    if (_currentPresetProperty == null)
                        OptionalBridgeLog.Missing("Y4NGZUI", "UiTheme.CurrentPreset", "the preset reads as Default");
                    if (_commitPreset == null)
                        OptionalBridgeLog.Missing("Y4NGZUI", "UiTheme.CommitPreset(<preset enum>)", "the menu cannot pick a theme preset");
                }
            }
            catch (Exception ex)
            {
                _commitPreset = null;
                _currentPresetProperty = null;
                _presetType = null;
                _presetNames = Array.Empty<string>();
                OptionalBridgeLog.WarnOnce("presetApi", "[Y4NGZUpgrades] UI theme preset picker unavailable: " + ex.Message, ex);
            }
        }

        private static bool HasPresetOwner()
        {
            if (_externalType == null)
                return false;

            try
            {
                if (IsY4ngzUiProvider())
                    return true;

                if (!_legacyPresetHandlerResolved)
                {
                    _legacyPresetHandlerResolved = true;
                    _legacyPresetHandlerField = Type.GetType(LegacyPresetCommandsTypeName, throwOnError: false)
                        ?.GetField("CommitPresetHandler", BindingFlags.Static | BindingFlags.Public);
                }

                return _legacyPresetHandlerField?.GetValue(null) != null;
            }
            catch (Exception ex)
            {
                OptionalBridgeLog.Failed("UiTheme.PresetOwner", "the theme preset picker is hidden", ex);
                return false;
            }
        }

        private static bool IsY4ngzUiProvider()
        {
            return _externalType != null && _externalType.Assembly.GetName().Name == "Y4NGZUI";
        }

        private static void SubscribeToExternalTheme()
        {
            if (_externalType == null || _externalThemeHandler != null)
                return;

            try
            {
                _externalThemeChanged = _externalType.GetEvent(
                    "ThemeChanged", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                Type handlerType = _externalThemeChanged?.EventHandlerType;
                Type[] genericArguments = handlerType?.GetGenericArguments();
                if (handlerType == null || genericArguments == null || genericArguments.Length != 1)
                {
                    if (IsY4ngzUiProvider())
                        OptionalBridgeLog.Missing("Y4NGZUI", "UiTheme.ThemeChanged event", "theme changes reach this plugin only on its own refresh");
                    return;
                }

                MethodInfo callback = typeof(UiTheme).GetMethod(
                    nameof(OnExternalThemeChanged), BindingFlags.Static | BindingFlags.NonPublic)
                    ?.MakeGenericMethod(genericArguments[0]);
                if (callback == null)
                    return;

                _externalThemeHandler = Delegate.CreateDelegate(handlerType, callback);
                _externalThemeChanged.AddEventHandler(null, _externalThemeHandler);
            }
            catch (Exception ex)
            {
                _externalThemeChanged = null;
                _externalThemeHandler = null;
                OptionalBridgeLog.Failed("UiTheme.ThemeChanged (subscribe)", "theme changes reach this plugin only on its own refresh", ex);
            }
        }

        private static void OnExternalThemeChanged<T>(T ignored)
        {
            RaiseThemeChanged();
        }

        private static void RaiseThemeChanged()
        {
            Action<HudColorPreset> handlers = ThemeChanged;
            if (handlers == null)
                return;

            HudColorPreset preset = CurrentPreset;
            foreach (Delegate callback in handlers.GetInvocationList())
            {
                try { ((Action<HudColorPreset>)callback)(preset); }
                catch (Exception ex) { OptionalBridgeLog.WarnOnce("listener", "[Y4NGZUpgrades] UI theme listener failed: " + ex.Message, ex); }
            }
        }

        private static object ReadExternalProperty(string name)
        {
            ResolveExternalTheme();
            try
            {
                return _externalType?.GetProperty(
                    name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                    ?.GetValue(null);
            }
            catch (Exception ex)
            {
                OptionalBridgeLog.Failed("UiTheme." + name, "that palette slot falls back to the built-in Vanilla table", ex);
                return null;
            }
        }

        private static Color ReadExternalColor(string name, Color fallback)
        {
            object value = ReadExternalProperty(name);
            return value is Color color ? color : fallback;
        }

        /// <summary>
        /// Reads <paramref name="name"/>; a provider without it derives it from its
        /// <paramref name="source"/> slot at <paramref name="alpha"/>, and with no provider the
        /// table's <paramref name="fallback"/> answers.
        /// </summary>
        private static Color ReadExternalColor(string name, string source, float alpha, Color fallback)
        {
            if (ReadExternalProperty(name) is Color color)
                return color;
            if (ReadExternalProperty(source) is Color derived)
            {
                derived.a = alpha;
                return derived;
            }

            return fallback;
        }

        // 0xRRGGBBAA, as the authored tables are written.
        private static Color Rgba(uint rgba)
        {
            return new Color32((byte)(rgba >> 24), (byte)(rgba >> 16), (byte)(rgba >> 8), (byte)rgba);
        }

        private static void WriteExternalProtectedSlotResolver(Func<int, bool> resolver)
        {
            ResolveExternalTheme();
            try
            {
                FieldInfo field = _externalType?.GetField(
                    "ProtectedSlotResolver", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (field != null && (resolver == null || field.FieldType.IsInstanceOfType(resolver)))
                    field.SetValue(null, resolver);
                else if (IsY4ngzUiProvider())
                    OptionalBridgeLog.Missing("Y4NGZUI", "UiTheme.ProtectedSlotResolver", "protected hotbar slots are not tinted");
            }
            catch (Exception ex)
            {
                OptionalBridgeLog.Failed("UiTheme.ProtectedSlotResolver", "protected hotbar slots are not tinted", ex);
            }
        }

        private readonly struct PaletteData
        {
            internal readonly Color Accent;
            internal readonly Color Dim;
            internal readonly Color Faint;
            internal readonly Color Panel;
            internal readonly Color Backplate;
            internal readonly Color Border;
            internal readonly Color White;
            internal readonly Color Muted;
            internal readonly Color Warning;
            internal readonly Color Danger;

            internal PaletteData(
                Color accent,
                Color dim,
                Color faint,
                Color panel,
                Color backplate,
                Color border,
                Color white,
                Color muted,
                Color warning,
                Color danger)
            {
                Accent = accent;
                Dim = dim;
                Faint = faint;
                Panel = panel;
                Backplate = backplate;
                Border = border;
                White = white;
                Muted = muted;
                Warning = warning;
                Danger = danger;
            }
        }
    }

    /// <summary>Upgrades-owned gameplay overlay visibility gate with an optional report probe.</summary>
    internal static class GameplayUiVisibility
    {
        private const string GameplaySceneName = "SampleSceneRelay";
        private const string ReportTypeName =
            "Y4NGZCompany.Contracts._Shared.ContractPerformanceReportUi, Y4NGZCompany";

        private static readonly string[] VisibilityTypeNames =
        {
            "Y4NGZUI.GameplayUiVisibility, Y4NGZUI",
            "Y4NGZCompany.Experience.UITheme.GameplayUiVisibility, Y4NGZCompany",
        };

        private static bool _initialized;
        private static bool _lastPublishedVisibility;
        private static PropertyInfo _reportActiveProperty;
        private static bool _reportProbeResolved;
        private static bool _externalVisibilityResolved;
        private static PropertyInfo _externalVisibilityProperty;

        internal static event Action<bool> VisibilityChanged;
        internal static bool IsVisible => ComputeVisibility();

        internal static void Initialize()
        {
            if (_initialized)
                return;
            _initialized = true;
            SceneManager.sceneLoaded += OnSceneLoaded;
            _lastPublishedVisibility = ComputeVisibility();
        }

        internal static void Shutdown()
        {
            if (!_initialized)
                return;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            VisibilityChanged = null;
            _initialized = false;
            _externalVisibilityResolved = false;
            _externalVisibilityProperty = null;
        }

        internal static void PublishCurrentState(bool force = false)
        {
            bool visible = ComputeVisibility();
            if (!force && visible == _lastPublishedVisibility)
                return;
            _lastPublishedVisibility = visible;
            Action<bool> handlers = VisibilityChanged;
            if (handlers == null)
                return;
            foreach (Delegate callback in handlers.GetInvocationList())
            {
                try { ((Action<bool>)callback)(visible); }
                catch (Exception ex) { OptionalBridgeLog.WarnOnce("visibilityListener", "[Y4NGZUpgrades.UiBridge] A gameplay UI visibility listener threw (" + OptionalHudSurfaces.Describe(ex) + "); that listener misses this change; check the listener's owner.", ex); }
            }
        }

        private static bool ComputeVisibility()
        {
            if (TryReadExternalVisibility(out bool externalVisible))
                return externalVisible;

            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded || scene.name != GameplaySceneName)
                return false;

            PlayerControllerB player = GameNetworkManager.Instance?.localPlayerController
                                       ?? StartOfRound.Instance?.localPlayerController;
            if (player != null && player.quickMenuManager != null && player.quickMenuManager.isMenuOpen)
                return false;
            if (PlayerIsUsingTerminal(player))
                return false;
            return !IsRoundEndReportActive();
        }

        private static bool TryReadExternalVisibility(out bool visible)
        {
            if (!_externalVisibilityResolved)
            {
                _externalVisibilityResolved = true;
                for (int i = 0; i < VisibilityTypeNames.Length && _externalVisibilityProperty == null; i++)
                {
                    Type type = Type.GetType(VisibilityTypeNames[i], throwOnError: false);
                    _externalVisibilityProperty = type?.GetProperty(
                        "IsVisible", BindingFlags.Static | BindingFlags.Public);
                }
                if (_externalVisibilityProperty == null && OptionalPluginCapabilities.Y4NGZUi)
                    OptionalBridgeLog.Missing("Y4NGZUI", "GameplayUiVisibility.IsVisible", "overlay visibility follows the scene and menu checks");
            }

            try
            {
                if (_externalVisibilityProperty?.GetValue(null) is bool value)
                {
                    visible = value;
                    return true;
                }
            }
            catch (Exception ex) { OptionalBridgeLog.Failed("GameplayUiVisibility.IsVisible", "overlay visibility follows the scene and menu checks", ex); }

            visible = false;
            return false;
        }

        private static bool PlayerIsUsingTerminal(PlayerControllerB player)
        {
            if (player == null)
                return false;
            FieldInfo field = typeof(PlayerControllerB).GetField(
                "inTerminalMenu", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return field != null && field.GetValue(player) is bool active && active;
        }

        private static bool IsRoundEndReportActive()
        {
            if (!_reportProbeResolved)
            {
                _reportProbeResolved = true;
                Type type = OptionalPluginCapabilities.Contracted
                    ? Type.GetType(ReportTypeName, throwOnError: false)
                    : null;
                _reportActiveProperty = type?.GetProperty(
                    "IsRoundEndPresentationActive",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (_reportActiveProperty == null && OptionalPluginCapabilities.Contracted)
                    OptionalBridgeLog.Missing("Contracted", "ContractPerformanceReportUi.IsRoundEndPresentationActive", "the round-end report does not hide the overlay");
            }

            try
            {
                return _reportActiveProperty != null
                       && _reportActiveProperty.GetValue(null) is bool active
                       && active;
            }
            catch (Exception ex)
            {
                OptionalBridgeLog.Failed("ContractPerformanceReportUi.IsRoundEndPresentationActive", "the round-end report does not hide the overlay", ex);
                return false;
            }
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            PublishCurrentState(force: true);
        }
    }

    internal static class GameplayHudMotion
    {
        private static readonly string[] MotionTypeNames =
        {
            "Y4NGZUI.GameplayHudMotion, Y4NGZUI",
            "Y4NGZCompany.Experience.UITheme.GameplayHudMotion, Y4NGZCompany",
        };

        private static bool _initialized;
        private static Type _externalType;
        private static PropertyInfo _externalCurrentOffset;
        private static EventInfo _externalMotionSampled;
        private static Delegate _externalMotionHandler;

        internal static Vector2 CurrentOffset { get; private set; }
        internal static event Action<Vector2> MotionSampled;

        internal static void Initialize()
        {
            if (_initialized)
                return;

            _initialized = true;
            ResolveExternalMotion();
            SceneManager.sceneLoaded += OnSceneLoaded;
            Publish(ReadExternalOffset());
        }

        internal static void Shutdown()
        {
            if (!_initialized)
                return;

            SceneManager.sceneLoaded -= OnSceneLoaded;
            if (_externalMotionSampled != null && _externalMotionHandler != null)
            {
                try { _externalMotionSampled.RemoveEventHandler(null, _externalMotionHandler); }
                catch (Exception ex) { OptionalBridgeLog.Failed("GameplayHudMotion.MotionSampled (unsubscribe)", "the provider may keep calling a stale handler", ex); }
            }

            _externalType = null;
            _externalCurrentOffset = null;
            _externalMotionSampled = null;
            _externalMotionHandler = null;
            CurrentOffset = Vector2.zero;
            MotionSampled = null;
            _initialized = false;
        }

        private static void ResolveExternalMotion()
        {
            for (int i = 0; i < MotionTypeNames.Length && _externalType == null; i++)
                _externalType = Type.GetType(MotionTypeNames[i], throwOnError: false);
            if (_externalType == null)
            {
                if (OptionalPluginCapabilities.Y4NGZUi)
                    OptionalBridgeLog.Missing("Y4NGZUI", "GameplayHudMotion", "HUD parallax stays at zero");
                return;
            }

            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public;
            _externalCurrentOffset = _externalType.GetProperty("CurrentOffset", flags);
            _externalMotionSampled = _externalType.GetEvent("MotionSampled", flags);
            if (_externalType.Assembly.GetName().Name == "Y4NGZUI")
            {
                if (_externalCurrentOffset == null)
                    OptionalBridgeLog.Missing("Y4NGZUI", "GameplayHudMotion.CurrentOffset", "HUD parallax starts at zero");
                if (_externalMotionSampled == null)
                    OptionalBridgeLog.Missing("Y4NGZUI", "GameplayHudMotion.MotionSampled", "HUD parallax is not pushed to this plugin");
            }
            if (_externalMotionSampled == null)
                return;

            try
            {
                MethodInfo callback = typeof(GameplayHudMotion).GetMethod(
                    nameof(OnExternalMotionSampled), BindingFlags.Static | BindingFlags.NonPublic);
                _externalMotionHandler = Delegate.CreateDelegate(
                    _externalMotionSampled.EventHandlerType, callback);
                _externalMotionSampled.AddEventHandler(null, _externalMotionHandler);
            }
            catch (Exception ex)
            {
                _externalMotionSampled = null;
                _externalMotionHandler = null;
                OptionalBridgeLog.Failed("GameplayHudMotion.MotionSampled (subscribe)", "HUD parallax is not pushed to this plugin", ex);
            }
        }

        private static Vector2 ReadExternalOffset()
        {
            try
            {
                return _externalCurrentOffset?.GetValue(null) is Vector2 offset
                    ? offset
                    : Vector2.zero;
            }
            catch (Exception ex)
            {
                OptionalBridgeLog.Failed("GameplayHudMotion.CurrentOffset", "HUD parallax reads as zero", ex);
                return Vector2.zero;
            }
        }

        private static void OnExternalMotionSampled(Vector2 offset)
        {
            Publish(offset);
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            Publish(_externalType != null ? ReadExternalOffset() : Vector2.zero);
        }

        private static void Publish(Vector2 offset)
        {
            CurrentOffset = offset;
            Action<Vector2> handlers = MotionSampled;
            if (handlers == null)
                return;
            foreach (Delegate callback in handlers.GetInvocationList())
            {
                try { ((Action<Vector2>)callback)(offset); }
                catch (Exception ex) { OptionalBridgeLog.WarnOnce("motionListener", "[Y4NGZUpgrades.UiBridge] A HUD motion listener threw (" + OptionalHudSurfaces.Describe(ex) + "); that listener misses this sample; check the listener's owner.", ex); }
            }
        }
    }

    /// <summary>
    /// One Warning per key per session for the optional UI providers' failures; a failing call's
    /// exception text goes to a separate Debug line.
    /// </summary>
    internal static class OptionalBridgeLog
    {
        private const string ProviderCheck = "check that Y4NGZUI and Contracted match this Y4NGZUpgrades release";

        /// <summary>A reflected call into a loaded provider threw.</summary>
        internal static void Failed(string member, string effect, Exception ex)
        {
            if (!LogGate.Once("Y4NGZUpgrades.UiBridge.failed:" + member, LogScope.Session))
                return;

            Plugin.Log?.LogWarning("[Y4NGZUpgrades.UiBridge] " + member + " failed (" + OptionalHudSurfaces.Describe(ex)
                + "); " + effect + "; " + ProviderCheck + ".");
            Plugin.Log?.LogDebug(ex.ToString());
        }

        /// <summary>A loaded provider lacks a type or member, or has it in another shape.</summary>
        internal static void Missing(string owner, string member, string effect)
        {
            if (!LogGate.Once("Y4NGZUpgrades.UiBridge.missing:" + member, LogScope.Session))
                return;

            Plugin.Log?.LogWarning("[Y4NGZUpgrades.UiBridge] " + owner + " has no " + member
                + " (or it has another shape); " + effect + "; " + ProviderCheck + ".");
        }

        /// <summary>One Warning for a line the caller already built.</summary>
        internal static void WarnOnce(string key, string message, Exception ex)
        {
            if (!LogGate.Once("Y4NGZUpgrades.UiBridge.once:" + key, LogScope.Session))
                return;

            Plugin.Log?.LogWarning(message);
            Plugin.Log?.LogDebug(ex.ToString());
        }
    }
}
