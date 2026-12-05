using System;
using System.Reflection;
using BepInEx.Bootstrap;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// #701: asks BloodFX whether a dead player's body was gibbed, so Inspire can refuse to revive
    /// it. BloodFX is optional (a soft BepInDependency), so Upgrades never references its assembly
    /// at compile time: <c>BloodFXGibApi.IsBodyGibbed(int)</c> is found once, by full name, in the
    /// assembly of the plugin registered as <see cref="OptionalPluginCapabilities.BloodFxGuid"/>
    /// and bound to a cached delegate. Without BloodFX, or with an API whose shape drifted, every
    /// answer is false and Inspire revives on the roll alone.
    ///
    /// HOST ONLY: BloodFX records gibs on the host, so the answer is authoritative only there. Ask
    /// it from the host's revive decision, never to decide anything on a client.
    /// </summary>
    internal static class OptionalBloodFxBridge
    {
        internal const string GibApiTypeName = "Y4NGZCompany.Experience.BloodFX.BloodFXGibApi";
        private const string IsBodyGibbedMethodName = "IsBodyGibbed";

        // Set on the first query; the bridge never resolves again. The delegate stays null when
        // BloodFX is absent or incompatible and is cleared after a call throws.
        private static bool _resolved;
        private static Func<int, bool> _isBodyGibbed;

        /// <summary>True when BloodFX is loaded and its gib query is bound.</summary>
        internal static bool IsAvailable
        {
            get
            {
                if (!_resolved)
                    Resolve();

                return _isBodyGibbed != null;
            }
        }

        /// <summary>True when BloodFX gibbed the body of the dead player in
        /// <paramref name="playerSlot"/> (the <c>allPlayerScripts</c> index). False whenever BloodFX
        /// is absent or incompatible, or its query failed, so the revive proceeds on the roll.</summary>
        internal static bool IsBodyGibbed(int playerSlot)
        {
            if (!_resolved)
                Resolve();

            Func<int, bool> isBodyGibbed = _isBodyGibbed;
            if (isBodyGibbed == null)
                return false;

            try
            {
                return isBodyGibbed(playerSlot);
            }
            catch (Exception ex)
            {
                _isBodyGibbed = null;
                Plugin.Log?.LogWarning(
                    $"[OptionalBloodFxBridge] {GibApiTypeName}.{IsBodyGibbedMethodName} failed " +
                    $"({ex.GetBaseException().Message}); the gib check is off for this session and " +
                    "Inspire revives on the roll alone.");
                return false;
            }
        }

        /// <summary>Binds <c>public static bool BloodFXGibApi.IsBodyGibbed(int)</c> from
        /// <paramref name="bloodFxAssembly"/>. Pure reflection: null when the assembly is null or
        /// the type or that exact signature is missing.</summary>
        internal static Func<int, bool> BindIsBodyGibbed(Assembly bloodFxAssembly)
        {
            if (bloodFxAssembly == null)
                return null;

            Type api = bloodFxAssembly.GetType(GibApiTypeName, false);
            MethodInfo method = api?.GetMethod(
                IsBodyGibbedMethodName,
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[] { typeof(int) },
                null);
            if (method == null || method.ReturnType != typeof(bool))
                return null;

            return (Func<int, bool>)Delegate.CreateDelegate(typeof(Func<int, bool>), method);
        }

        private static void Resolve()
        {
            _resolved = true;

            try
            {
                if (!Chainloader.PluginInfos.TryGetValue(OptionalPluginCapabilities.BloodFxGuid, out var plugin))
                    return;

                if (plugin.Instance == null)
                {
                    if (ReferenceEquals(plugin.Instance, null))
                    {
                        Plugin.Log?.LogWarning(
                            "[Y4NGZUpgrades.BloodFx] BloodFX is installed but has no plugin instance (it did not start); "
                            + "the gib check is skipped and Inspire revives on the roll alone; check the BepInEx log for a BloodFX error.");
                    }
                    else
                    {
                        Plugin.Log?.LogDebug(
                            "[Y4NGZUpgrades.BloodFx] BloodFX's plugin object reads as destroyed (BepInEx HideManagerGameObject = false); "
                            + "the gib check is skipped.");
                    }

                    return;
                }

                _isBodyGibbed = BindIsBodyGibbed(plugin.Instance.GetType().Assembly);
            }
            catch (Exception ex)
            {
                _isBodyGibbed = null;
                Plugin.Log?.LogWarning(
                    $"[OptionalBloodFxBridge] binding {GibApiTypeName}.{IsBodyGibbedMethodName} failed " +
                    $"({ex.GetBaseException().Message}); the gib check is skipped and Inspire revives on the roll alone.");
                return;
            }

            if (_isBodyGibbed == null)
            {
                Plugin.Log?.LogWarning(
                    $"[OptionalBloodFxBridge] BloodFX is installed but '{GibApiTypeName}.{IsBodyGibbedMethodName}(int)' " +
                    "was not found; the gib check is skipped and Inspire revives on the roll alone.");
                return;
            }

            Plugin.Log?.LogInfo(
                $"[OptionalBloodFxBridge] BloodFX gib check bound ({GibApiTypeName}.{IsBodyGibbedMethodName}).");
        }
    }
}
