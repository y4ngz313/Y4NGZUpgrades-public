using System;
using System.Globalization;
using System.Reflection;
using Y4NGZUpgrades.Gui;

namespace Y4NGZUpgrades.UITheme
{
    /// <summary>
    /// Name-only bridge to Y4NGZCore's <c>QuotaStatusSnapshot</c> protocol 1: the quota facts only the
    /// host knows (the quota number and name, and what completing it unlocks and grants), which Monitor
    /// Takeover publishes on the host and on each client from the host's message. Read-only: the
    /// Employee File reads it once per render. Core is reached by reflection only and never referenced:
    /// without Core the bridge is inert and logs one Info line; a Core older than the type, speaking
    /// another protocol or missing the exact <c>TryRead</c> logs one warning; a read that throws logs one
    /// warning and leaves the bridge inert until <see cref="Shutdown"/>. The method resolves once per
    /// lifetime. No Unity type is named here, so the net8 checks compile this file.
    /// </summary>
    internal static class QuotaStatusBridge
    {
        private const string CoreTypeName = "Y4NGZCore.Modules.Quota.QuotaStatusSnapshot, Y4NGZCore";
        internal const int SupportedProtocolVersion = 1;

        private const string TryReadSignature =
            "TryRead(out int, out string, out bool, out int, out string, out int, out string)";

        private static readonly Func<string, Type> DefaultTypeResolver =
            typeName => Type.GetType(typeName, throwOnError: false);

        private static readonly Type[] TryReadParameters =
        {
            typeof(int).MakeByRefType(), typeof(string).MakeByRefType(), typeof(bool).MakeByRefType(),
            typeof(int).MakeByRefType(), typeof(string).MakeByRefType(),
            typeof(int).MakeByRefType(), typeof(string).MakeByRefType()
        };

        private static bool _resolved;
        private static MethodInfo _tryRead;

        /// <summary>Test seam: resolves an assembly-qualified type name, or returns null.</summary>
        internal static Func<string, Type> TypeResolver = DefaultTypeResolver;

        /// <summary>Log seams; the plugin host points them at its logger.</summary>
        internal static Action<string> Info;
        internal static Action<string> Warn;

        /// <summary>
        /// The facts Core holds now; false while nothing is published or the snapshot is not bound.
        /// Each call reads Core afresh, so the caller reads once per render, never per frame.
        /// </summary>
        internal static bool TryRead(out QuotaBlockFacts facts)
        {
            facts = default;
            if (!Resolve())
                return false;

            var arguments = new object[7];
            try
            {
                if (!(bool)_tryRead.Invoke(null, arguments))
                    return false;

                facts = new QuotaBlockFacts(
                    (int)arguments[0], (string)arguments[1], (bool)arguments[2],
                    (int)arguments[3], (string)arguments[4], (int)arguments[5], (string)arguments[6]);
                return true;
            }
            catch (Exception ex)
            {
                // Inert for the rest of this lifetime: the resolution stays, the method does not.
                _tryRead = null;
                facts = default;
                Warn?.Invoke("QuotaStatusSnapshot.TryRead failed (" + OptionalHudSurfaces.Describe(ex)
                    + "); the Employee File QUOTA block is off for this session.");
                return false;
            }
        }

        /// <summary>Forgets the resolution; the next read resolves again.</summary>
        internal static void Shutdown()
        {
            _tryRead = null;
            _resolved = false;
        }

        /// <summary>Test seam: <see cref="Shutdown"/>, then restore the default resolver and drop the log seams.</summary>
        internal static void ResetForTests()
        {
            Shutdown();
            TypeResolver = DefaultTypeResolver;
            Info = null;
            Warn = null;
        }

        private static bool Resolve()
        {
            if (_resolved)
                return _tryRead != null;

            _resolved = true;
            try
            {
                Func<string, Type> resolve = TypeResolver ?? DefaultTypeResolver;
                Type snapshot = resolve(CoreTypeName);
                if (snapshot == null)
                {
                    if (OptionalHudSurfaces.CoreIsPresent(resolve))
                        Warn?.Invoke(OptionalHudSurfaces.Tag + "Y4NGZCore has no QuotaStatusSnapshot; the Employee File QUOTA block is off; update Y4NGZCore.");
                    else
                        Info?.Invoke(OptionalHudSurfaces.Tag + "Y4NGZCore not found; the Employee File QUOTA block is off.");
                    return false;
                }

                FieldInfo version = snapshot.GetField("ProtocolVersion", BindingFlags.Public | BindingFlags.Static);
                object raw = version == null ? null : version.IsLiteral ? version.GetRawConstantValue() : version.GetValue(null);
                if (!(raw is int protocol) || protocol != SupportedProtocolVersion)
                {
                    string found = raw is int value ? value.ToString(CultureInfo.InvariantCulture)
                        : raw == null ? "<none>" : Convert.ToString(raw, CultureInfo.InvariantCulture);
                    Warn?.Invoke("Y4NGZCore's QuotaStatusSnapshot speaks protocol " + found + ", this plugin expects "
                        + SupportedProtocolVersion + "; the Employee File QUOTA block is off.");
                    return false;
                }

                MethodInfo tryRead = snapshot.GetMethod(
                    "TryRead", BindingFlags.Public | BindingFlags.Static, null, TryReadParameters, null);
                if (tryRead == null || tryRead.ReturnType != typeof(bool))
                {
                    Warn?.Invoke("Y4NGZCore's QuotaStatusSnapshot has no " + TryReadSignature
                        + "; the Employee File QUOTA block is off.");
                    return false;
                }

                _tryRead = tryRead;
                return true;
            }
            catch (Exception ex)
            {
                _tryRead = null;
                Warn?.Invoke("Y4NGZCore's QuotaStatusSnapshot could not be bound (" + OptionalHudSurfaces.Describe(ex)
                    + "); the Employee File QUOTA block is off.");
                return false;
            }
        }
    }
}
