using System;
using System.Reflection;
using GameNetcodeStuff;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Every read from Y4NGZUpgrades into Better Armory (#267), and the mirror image of Better
    /// Armory's own <c>UpgradesBridge</c>.
    ///
    /// Neither assembly references the other. Better Armory's ammo reserve, ammo pickups,
    /// presentation and optional weapon-hosting capabilities are bound here by full type name,
    /// once, and cached. Capability results are read live so local settings remain authoritative.
    /// A required member that cannot be resolved logs one
    /// warning for the session and then permanently returns the value that means "Better Armory is
    /// not here": empty id lists, a zero balance, nothing to stop. Every one of those is a
    /// legitimate state on an Upgrades-only install, which is why no caller needs a second code path.
    ///
    /// Presence is answered by the Chainloader rather than by whether a type resolved, so a
    /// signature drift inside an installed Better Armory reads as a failure to warn about rather
    /// than as an absent plugin.
    /// </summary>
    internal static class ArmoryBridge
    {
        private const string AmmoApiTypeName = "Y4NGZUpgrades.Weapons.ArmoryAmmoReserveApi";
        private const string PresentationApiTypeName = "Y4NGZUpgrades.Weapons.ArmoryPresentationApi";
        private const string HostingApiTypeName = "Y4NGZUpgrades.Weapons.WeaponHostingApi";
        internal const string AmmoPickupTypeName = "Y4NGZUpgrades.Weapons.AmmoPickupItem";

        private static readonly string[] NoIds = new string[0];
        private static readonly Type[] OneString = { typeof(string) };

        /// <summary>Whether Better Armory is loaded at all, by BepInEx's plugin table.</summary>
        internal static bool IsArmoryPresent => OptionalPluginCapabilities.BetterArmory;

        // -- Ammo reserve (Employee File AMMUNITION panel) ---------------------------------------

        private static readonly Lazy<MethodInfo> AmmoFamilyIds =
            Method(AmmoApiTypeName, "GetAmmoFamilyIds", Type.EmptyTypes);
        private static readonly Lazy<MethodInfo> AmmoFamilyLabel =
            Method(AmmoApiTypeName, "GetAmmoFamilyLabel", OneString);
        private static readonly Lazy<MethodInfo> AmmoFamilyReserve =
            Method(AmmoApiTypeName, "GetAmmoFamilyReserve", OneString);

        internal static string[] GetAmmoFamilyIds() => Strings(AmmoFamilyIds, "GetAmmoFamilyIds");

        internal static string GetAmmoFamilyLabel(string familyId) =>
            Invoke(AmmoFamilyLabel, "GetAmmoFamilyLabel", familyId) as string ?? familyId;

        internal static int GetAmmoFamilyReserve(string familyId)
        {
            object value = Invoke(AmmoFamilyReserve, "GetAmmoFamilyReserve", familyId);
            return value is int amount ? amount : 0;
        }

        // -- Ammo pickups (Courier Drone side test) ----------------------------------------------

        private static readonly Lazy<Type> AmmoPickupType = new Lazy<Type>(() => FindType(AmmoPickupTypeName));

        /// <summary>
        /// Whether <paramref name="item"/> carries Better Armory's ammo pickup component. The type
        /// resolves once (null without Better Armory), so an Upgrades-only install pays one null check.
        /// </summary>
        internal static bool IsAmmoPickup(GrabbableObject item)
        {
            Type type = AmmoPickupType.Value;
            return type != null && item.GetComponent(type) != null;
        }

        // -- Held-item stow ----------------------------------------------------------------------

        private static readonly Lazy<MethodInfo> StopPresentation =
            Method(PresentationApiTypeName, "StopPresentationForHeldItemStow", new[] { typeof(PlayerControllerB) });

        private static readonly Lazy<Func<PlayerControllerB, GrabbableObject, bool>> SuppressHeldItemWorldMesh =
            new Lazy<Func<PlayerControllerB, GrabbableObject, bool>>(() =>
            {
                Type type = FindType(PresentationApiTypeName);
                MethodInfo method = type?.GetMethod(
                    "ShouldSuppressHeldItemWorldMesh",
                    BindingFlags.Public | BindingFlags.Static,
                    null,
                    new[] { typeof(PlayerControllerB), typeof(GrabbableObject) },
                    null);
                return method?.ReturnType == typeof(bool)
                    ? (Func<PlayerControllerB, GrabbableObject, bool>)Delegate.CreateDelegate(
                        typeof(Func<PlayerControllerB, GrabbableObject, bool>), method)
                    : null;
            });

        internal static void StopPresentationForHeldItemStow(PlayerControllerB player)
        {
            MethodInfo method = Resolve(StopPresentation, "StopPresentationForHeldItemStow");
            if (method == null || player == null)
                return;

            try { method.Invoke(null, new object[] { player }); }
            catch (Exception ex) { Warn("StopPresentationForHeldItemStow", ex); }
        }

        internal static bool ShouldSuppressHeldItemWorldMesh(PlayerControllerB player, GrabbableObject item)
        {
            if (player == null || item == null)
                return false;

            try { return SuppressHeldItemWorldMesh.Value?.Invoke(player, item) ?? false; }
            catch (Exception ex)
            {
                Warn("ShouldSuppressHeldItemWorldMesh", ex);
                return false;
            }
        }

        // -- Incoming firearm resistance (upgrade descriptions) ---------------------------------

        private static readonly Lazy<Func<bool>> IncomingFirearmResistance = new Lazy<Func<bool>>(() =>
        {
            Type type = FindType(HostingApiTypeName);
            MethodInfo method = type?.GetMethod(
                "IsIncomingFirearmResistanceAvailable",
                BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
            // Older Better Armory versions legitimately lack this optional capability.
            return method?.ReturnType == typeof(bool)
                ? (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), method)
                : null;
        });

        internal static bool SupportsIncomingFirearmResistance
        {
            get
            {
                try { return IncomingFirearmResistance.Value?.Invoke() ?? false; }
                catch (Exception ex)
                {
                    Warn("IsIncomingFirearmResistanceAvailable", ex);
                    return false;
                }
            }
        }

        // -- Plumbing ----------------------------------------------------------------------------

        private static Lazy<MethodInfo> Method(string typeName, string methodName, Type[] parameters)
        {
            return new Lazy<MethodInfo>(() =>
            {
                Type type = FindType(typeName);
                if (type == null)
                    return null;

                MethodInfo method = type.GetMethod(
                    methodName, BindingFlags.Public | BindingFlags.Static, null, parameters, null);
                if (method == null)
                {
                    Plugin.Log?.LogWarning(
                        $"[ArmoryBridge] {typeName}.{methodName} was not found. That bridge is " +
                        "disabled for this session.");
                }

                return method;
            });
        }

        private static MethodInfo Resolve(Lazy<MethodInfo> lazy, string member)
        {
            try { return lazy.Value; }
            catch (Exception ex)
            {
                Warn(member, ex);
                return null;
            }
        }

        private static object Invoke(Lazy<MethodInfo> lazy, string member, string argument)
        {
            MethodInfo method = Resolve(lazy, member);
            if (method == null)
                return null;

            try { return method.Invoke(null, new object[] { argument }); }
            catch (Exception ex)
            {
                Warn(method.Name, ex);
                return null;
            }
        }

        private static string[] Strings(Lazy<MethodInfo> lazy, string member)
        {
            MethodInfo method = Resolve(lazy, member);
            if (method == null)
                return NoIds;

            try { return method.Invoke(null, null) as string[] ?? NoIds; }
            catch (Exception ex)
            {
                Warn(method.Name, ex);
                return NoIds;
            }
        }

        /// <summary>One line per failing member for the whole session. These sit on menu-render
        /// and stow paths, both of which repeat.</summary>
        private static void Warn(string member, Exception ex)
        {
            if (!LogGate.Once("Y4NGZUpgrades.ArmoryBridge.call:" + member, LogScope.Session))
                return;
            Plugin.Log?.LogWarning($"[ArmoryBridge] {member} failed safely: {ex.Message}");
        }

        internal static Type FindType(string fullName)
        {
            if (!IsArmoryPresent)
                return null;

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

            if (LogGate.Once("Y4NGZUpgrades.ArmoryBridge.type:" + fullName, LogScope.Session))
            {
                Plugin.Log?.LogWarning(
                    $"[ArmoryBridge] Better Armory is installed but '{fullName}' was not found. " +
                    "That bridge is disabled for this session.");
            }

            return null;
        }
    }
}
