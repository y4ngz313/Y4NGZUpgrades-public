using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Y4NGZUpgrades.Effects;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// Burn panic driver hook (#608): one prefix on <c>EnemyAI.DoAIInterval</c> and on every
    /// override any loaded assembly declares, so a panicking enemy's species interval is replaced by
    /// <see cref="BurnReaction.TryDriveInterval"/> on its AI owner. Not a class-processor patch:
    /// plugins chainload in order, so the scan waits one frame for every later plugin's assembly.
    /// An enemy whose interval is not patched (an open generic declarer, a failed patch) is judged
    /// ineligible and only gets the cue.
    /// </summary>
    internal static class BurnReactionPatch
    {
        private const string IntervalMethodName = nameof(EnemyAI.DoAIInterval);
        private const BindingFlags DeclaredInstance =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        private static readonly HashSet<Type> PatchedDeclarers = new HashSet<Type>();
        private static readonly Dictionary<Type, bool> PatchedByType = new Dictionary<Type, bool>();
        private static readonly HashSet<Type> WarnedTypes = new HashSet<Type>();
        private static readonly List<string> PatchedNames = new List<string>();
        private static bool _applied;

        /// <summary>Started from Plugin.Awake on the persistent runner.</summary>
        internal static IEnumerator ApplyAfterOneFrame(Harmony harmony)
        {
            yield return null;
            Apply(harmony);
        }

        internal static void Apply(Harmony harmony)
        {
            if (_applied || harmony == null)
                return;
            _applied = true;

            try
            {
                PatchIntervals(harmony);
            }
            catch (Exception exception)
            {
                Plugin.Log?.LogWarning(
                    $"[BurnPanic] DoAIInterval scan failed; burning enemies only get the panic cue: {exception}");
            }
        }

        /// <summary>
        /// Whether the interval this enemy type actually runs carries the prefix: walks up to the
        /// first type declaring the override. Cached per type; called on a burn, never per frame.
        /// </summary>
        internal static bool IsIntervalPatched(Type type)
        {
            if (type == null)
                return false;
            if (PatchedByType.TryGetValue(type, out bool cached))
                return cached;

            bool patched = false;
            for (Type current = type; current != null; current = current.BaseType)
            {
                MethodInfo declared = current.GetMethod(IntervalMethodName, DeclaredInstance, null, Type.EmptyTypes, null);
                if (declared == null || !IsIntervalOverride(declared))
                    continue;
                patched = PatchedDeclarers.Contains(current);
                break;
            }

            PatchedByType[type] = patched;
            return patched;
        }

        private static void PatchIntervals(Harmony harmony)
        {
            MethodInfo prefixMethod = typeof(BurnReactionPatch).GetMethod(
                nameof(Prefix), BindingFlags.Static | BindingFlags.NonPublic);
            var prefix = new HarmonyMethod(prefixMethod);
            var targets = new List<MethodInfo>();
            int skipped = 0;

            MethodInfo baseMethod = typeof(EnemyAI).GetMethod(
                IntervalMethodName, DeclaredInstance, null, Type.EmptyTypes, null);
            if (baseMethod != null)
                targets.Add(baseMethod);

            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException exception)
                {
                    // A soft dependency the assembly references is absent; the rest still loads.
                    types = exception.Types;
                }
                catch (Exception)
                {
                    continue;
                }

                if (types == null)
                    continue;

                for (int i = 0; i < types.Length; i++)
                {
                    Type type = types[i];
                    if (type == null || type == typeof(EnemyAI))
                        continue;
                    try
                    {
                        if (!type.IsSubclassOf(typeof(EnemyAI)))
                            continue;
                        MethodInfo method = type.GetMethod(IntervalMethodName, DeclaredInstance, null, Type.EmptyTypes, null);
                        if (method == null || !IsIntervalOverride(method))
                            continue;
                        if (type.ContainsGenericParameters || method.IsAbstract || method.GetMethodBody() == null)
                        {
                            skipped++;
                            continue;
                        }

                        targets.Add(method);
                    }
                    catch (Exception)
                    {
                        // A type whose base chain cannot load is never a live enemy.
                    }
                }
            }

            for (int i = 0; i < targets.Count; i++)
            {
                MethodInfo target = targets[i];
                try
                {
                    harmony.Patch(target, prefix: prefix);
                    PatchedDeclarers.Add(target.DeclaringType);
                    PatchedNames.Add(target.DeclaringType.FullName);
                }
                catch (Exception exception)
                {
                    skipped++;
                    Plugin.Log?.LogWarning(
                        $"[BurnPanic] Could not patch {target.DeclaringType?.FullName}.{IntervalMethodName}; "
                        + $"its enemies only get the panic cue: {exception.Message}");
                }
            }

            // An answer cached before the scan finished would be stale.
            PatchedByType.Clear();
            Plugin.Log?.LogInfo(
                $"[BurnPanic] Patched {PatchedNames.Count} DoAIInterval overrides (skipped {skipped}): "
                + string.Join(", ", PatchedNames));
        }

        /// <summary>A real override of the virtual slot vanilla Update calls, not a hiding method.</summary>
        private static bool IsIntervalOverride(MethodInfo method)
        {
            return method.IsVirtual && method.GetBaseDefinition().DeclaringType == typeof(EnemyAI);
        }

        private static bool Prefix(EnemyAI __instance)
        {
            try
            {
                return !BurnReaction.TryDriveInterval(__instance);
            }
            catch (Exception exception)
            {
                Type type = ReferenceEquals(__instance, null) ? typeof(EnemyAI) : __instance.GetType();
                if (WarnedTypes.Add(type))
                {
                    Plugin.Log?.LogWarning(
                        $"[BurnPanic] DoAIInterval prefix failed for {type.FullName}; its own interval runs: {exception}");
                }

                BurnReaction.Abandon(__instance);
                return true;
            }
        }
    }
}
