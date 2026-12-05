using System;
using System.Reflection;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// #622: answers "is this vanilla <see cref="Turret"/> one of the Portal Gun's sentries?" so
    /// the Field Operations tablet (aim pick and host device rule) can leave them alone.
    ///
    /// Y4NGZUpgrades never references the PortalGun assembly. The registry type
    /// <c>Y4NGZUpgrades.Weapons.PortalSentryRegistry</c> is found once, by full name, in the loaded
    /// assemblies (the same scan <see cref="ArmoryBridge"/> uses), and its
    /// <c>IsSentry(ulong)</c> is bound once to a cached delegate so per-frame callers do not
    /// allocate. With PortalGun absent, or with a registry whose shape drifted, resolution logs one
    /// line for the session and every call returns false: every turret is then an ordinary turret.
    /// </summary>
    internal static class PortalSentryBridge
    {
        private const string RegistryTypeName = "Y4NGZUpgrades.Weapons.PortalSentryRegistry";
        private const string IsSentryMethodName = "IsSentry";

        private static bool _resolved;
        private static Func<ulong, bool> _isSentry;

        /// <summary>True when <paramref name="turret"/> is a spawned Portal Gun sentry. False for a
        /// null or unspawned turret and whenever PortalGun is not installed.</summary>
        internal static bool IsSentry(Turret turret)
        {
            if (turret == null || !turret.IsSpawned)
                return false;

            if (!_resolved)
                Resolve();

            Func<ulong, bool> isSentry = _isSentry;
            return isSentry != null && isSentry(turret.NetworkObjectId);
        }

        private static void Resolve()
        {
            _resolved = true;

            try
            {
                Type registry = FindType(RegistryTypeName);
                if (registry == null)
                {
                    Plugin.Log?.LogInfo(
                        "[PortalSentryBridge] PortalGun is not loaded; no turret is treated as a sentry.");
                    return;
                }

                MethodInfo method = registry.GetMethod(
                    IsSentryMethodName,
                    BindingFlags.Public | BindingFlags.Static,
                    null,
                    new[] { typeof(ulong) },
                    null);
                if (method == null || method.ReturnType != typeof(bool))
                {
                    Plugin.Log?.LogWarning(
                        $"[PortalSentryBridge] '{RegistryTypeName}.{IsSentryMethodName}(ulong)' was not found. " +
                        "Sentry exclusion is disabled for this session.");
                    return;
                }

                _isSentry = (Func<ulong, bool>)Delegate.CreateDelegate(typeof(Func<ulong, bool>), method);
            }
            catch (Exception ex)
            {
                _isSentry = null;
                Plugin.Log?.LogWarning($"[PortalSentryBridge] binding failed safely: {ex.Message}");
            }
        }

        private static Type FindType(string fullName)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    Type type = assembly.GetType(fullName, throwOnError: false);
                    if (type != null)
                        return type;
                }
                catch
                {
                }
            }

            return null;
        }
    }
}
