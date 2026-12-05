using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Y4NGZUpgrades.Interactive;
using Y4NGZUpgrades.Patches;

namespace Y4NGZUpgrades.Effects
{
    /// <summary>
    /// Compiles (without running) every method and constructor of the Escape Artist slide, mantle,
    /// stow and controller paths once per process, while the lobby loads, so the first slide does
    /// not pay Mono JIT time. The first slide in a process measured 7-18 ms on the owner and 23 ms
    /// on a peer against 2-3 ms warm.
    /// </summary>
    /// <remarks>
    /// None of the covered types names an optional mod's assembly at compile time (this project
    /// references only game libraries, LethalCompanyInputUtils, Y4NGZInteractions and DawnLib, all
    /// hard dependencies); Better Armory, BloodFX, CCTV, Contracted, Ship Systems and the rest are
    /// reached by reflection only, so compiling these bodies never loads a possibly absent
    /// assembly. Skipping type initializers (.cctor) is not a guarantee that none run: Mono still
    /// runs the static initializer of a type whose static fields a compiled body reads, at lobby
    /// join on the main thread, so those initializers must stay state-free.
    /// </remarks>
    internal static class EscapeArtistJitPrewarm
    {
        private const BindingFlags AllDeclared =
            BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.Public | BindingFlags.NonPublic;

        private static bool _ran;

        internal static void RunOnce()
        {
            if (_ran)
                return;

            _ran = true;

            Type[] roots =
            {
                typeof(SlideAnimationBridge),
                typeof(HeldItemStowService),
                typeof(HeldItemStowHandle),
                typeof(MovementPlayerAnimationRuntimeAssets),
                typeof(PanicSlidePatch),
                typeof(LedgeMantlePatch),
                typeof(EscapeArtistMovementRules),
                typeof(EscapeArtistBodyMetarig),
                typeof(ArmoryBridge),
            };

            var stopwatch = Stopwatch.StartNew();
            int compiled = 0;
            int failed = 0;
            for (int i = 0; i < roots.Length; i++)
                PrepareType(roots[i], ref compiled, ref failed);

            stopwatch.Stop();
            Plugin.Log?.LogInfo(
                $"[Escape Artist] JIT prewarm: {compiled} methods, {failed} failed, {stopwatch.ElapsedMilliseconds} ms");
        }

        private static void PrepareType(Type type, ref int compiled, ref int failed)
        {
            if (type == null || type.IsGenericTypeDefinition || type.ContainsGenericParameters)
                return;

            MethodBase[] methods;
            try
            {
                var found = new System.Collections.Generic.List<MethodBase>();
                found.AddRange(type.GetMethods(AllDeclared));
                found.AddRange(type.GetConstructors(AllDeclared));
                methods = found.ToArray();
            }
            catch (Exception)
            {
                failed++;
                return;
            }

            for (int i = 0; i < methods.Length; i++)
            {
                MethodBase method = methods[i];
                if (!IsCompilable(method))
                    continue;

                try
                {
                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
                    // On Mono PrepareMethod alone can leave the method uncompiled; asking for the
                    // native entry point is what forces the JIT.
                    method.MethodHandle.GetFunctionPointer();
                    compiled++;
                }
                catch (Exception)
                {
                    failed++;
                }
            }

            Type[] nested;
            try
            {
                nested = type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic);
            }
            catch (Exception)
            {
                failed++;
                return;
            }

            for (int i = 0; i < nested.Length; i++)
                PrepareType(nested[i], ref compiled, ref failed);
        }

        private static bool IsCompilable(MethodBase method)
        {
            if (method == null || method.IsAbstract || method.ContainsGenericParameters)
                return false;

            // Skipping the .cctor does not stop Mono from running the static initializers of types
            // whose static fields the compiled bodies read; those run at lobby join on the main
            // thread, so every covered type's static initializer must stay state-free.
            if (method.IsStatic && method is ConstructorInfo)
                return false;

            if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0)
                return false;

            MethodImplAttributes impl = method.GetMethodImplementationFlags();
            if ((impl & MethodImplAttributes.InternalCall) != 0)
                return false;

            // Runtime-provided bodies (delegate Invoke/BeginInvoke) and native bodies have no IL.
            return (impl & MethodImplAttributes.CodeTypeMask) == MethodImplAttributes.IL;
        }
    }
}
