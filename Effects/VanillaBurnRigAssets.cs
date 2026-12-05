using System;
using UnityEngine;

namespace Y4NGZUpgrades.Effects
{
    /// <summary>
    /// Runtime acquisition of the vanilla Forest Giant burning rig (<c>ForestGiantAI.burningParticlesContainer</c>)
    /// so any burning enemy can wear a fitted clone of it. Nothing here is bundled: the flame subtree
    /// is read off whichever Forest Giant prefab the session already has loaded.
    /// The search is throttled and warns once, and every hop degrades to null so
    /// <see cref="BurningEnemyEffect"/> falls back to its procedural embers instead of throwing.
    /// </summary>
    internal static class VanillaBurnRigAssets
    {
        private const float SearchRetrySeconds = 2f;

        private static readonly Func<ForestGiantAI, bool> HasBurnRig =
            giant => giant.burningParticlesContainer != null;

        private static GameObject _rigTemplate;
        private static string _rigSource;
        private static float _nextSearchTime;

        /// <summary>Where the rig was found, for burn diagnostics; null until it resolves.</summary>
        internal static string RigSource => _rigSource;

        /// <summary>
        /// Clones the flame subtree under <paramref name="parent"/>, inactive and netcode-free.
        /// The caller positions, scales and activates it.
        /// </summary>
        internal static GameObject CloneRig(Transform parent)
        {
            ResolveAssets();
            return VanillaCloneStaging.CloneInactive(_rigTemplate, parent, "Y4NGZ_ForestGiantBurnRig");
        }

        private static void ResolveAssets()
        {
            if (_rigTemplate != null)
                return;
            if (Time.unscaledTime < _nextSearchTime)
                return;
            _nextSearchTime = Time.unscaledTime + SearchRetrySeconds;

            ForestGiantAI giant = VanillaEnemyPrefabs.Find(HasBurnRig, out string source);
            if (giant == null)
            {
                WarnMissingOnce("no Forest Giant prefab is loaded yet");
                return;
            }

            if (giant.burningParticlesContainer == null)
            {
                WarnMissingOnce("the Forest Giant prefab carries no burningParticlesContainer");
                return;
            }

            _rigTemplate = giant.burningParticlesContainer;
            _rigSource = source;

            Plugin.Log?.LogInfo(
                "[BurnRig] resolved the vanilla Forest Giant burning rig (particles=" +
                _rigTemplate.GetComponentsInChildren<ParticleSystem>(true).Length +
                ", lights=" + _rigTemplate.GetComponentsInChildren<Light>(true).Length + ").");
            if (Plugin.BurningDebugLogging != null && Plugin.BurningDebugLogging.Value)
            {
                Plugin.Log?.LogInfo(
                    "[BurnDebug] Forest Giant rig resolved from " + source + " (prefab '" + giant.gameObject.name +
                    "', asset=" + (!giant.gameObject.scene.IsValid() ? "true" : "false") + ")");
            }
        }

        private static void WarnMissingOnce(string reason)
        {
            if (!LogGate.Once("Y4NGZUpgrades.BurnRig.missing", LogScope.Session))
                return;
            Plugin.Log?.LogWarning(
                "[BurnRig] " + reason + "; burning enemies use the procedural effect and the search retries.");
        }
    }
}
