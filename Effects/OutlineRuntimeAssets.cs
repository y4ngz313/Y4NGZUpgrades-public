using System.IO;
using System.Reflection;
using UnityEngine;

namespace Y4NGZUpgrades.Effects
{
    // Loads the outline halo shaders (see docs/OUTLINE_HALO.md) from the bundle beside the plugin DLL. Core and
    // Contracted ship the same bundle (same internal name), and a second load of a loaded bundle
    // returns null, so already-loaded bundles are probed by asset name first.
    internal static class OutlineRuntimeAssets
    {
        private const string BundleName = "y4ngz-outlinehalo.lethalbundle";
        private const string MaskShaderAssetName = "Y4NGZOutlineHaloMaskShader";
        private const string HaloShaderAssetName = "Y4NGZOutlineHaloShader";

        // A missing shader is looked for again at most this often, because every probe walks
        // every loaded bundle and outlines are requested many times a second.
        private const float RetrySeconds = 10f;

        private static Shader _maskShader;
        private static Shader _haloShader;
        private static AssetBundle _bundle;
        private static bool _bundleLoadAttempted;
        private static bool _missingLogged;
        private static float _nextAttemptAt;

        internal static bool TryGetShaders(out Shader maskShader, out Shader haloShader)
        {
            if ((_maskShader == null || _haloShader == null) && Time.unscaledTime >= _nextAttemptAt)
            {
                _nextAttemptAt = Time.unscaledTime + RetrySeconds;
                if (_maskShader == null)
                    _maskShader = FindShader(MaskShaderAssetName);
                if (_haloShader == null)
                    _haloShader = FindShader(HaloShaderAssetName);

                if ((_maskShader == null || _haloShader == null) && !_missingLogged)
                {
                    _missingLogged = true;
                    Plugin.Log?.LogWarning(
                        $"Outline halo shaders '{MaskShaderAssetName}' and '{HaloShaderAssetName}' could not be loaded; Ping, Sixth Sense and Buddy System outlines are invisible. Missing {BundleName}?");
                }
            }

            maskShader = _maskShader;
            haloShader = _haloShader;
            return maskShader != null && haloShader != null;
        }

        private static Shader FindShader(string assetName)
        {
            foreach (AssetBundle loaded in AssetBundle.GetAllLoadedAssetBundles())
            {
                // LoadAsset on a streamed scene bundle throws (BetterArmory-public #1), and after a
                // lobby cycle LethalLevelLoader keeps moon scene bundles in this list.
                if (loaded == null || loaded.isStreamedSceneAssetBundle)
                    continue;

                Shader shader;
                try
                {
                    shader = loaded.LoadAsset<Shader>(assetName);
                }
                catch (System.Exception)
                {
                    // Foreign bundle in an unknown state: a probe miss, not an error.
                    continue;
                }

                if (shader != null)
                    return shader;
            }

            EnsureBundleLoaded();
            return _bundle != null ? _bundle.LoadAsset<Shader>(assetName) : null;
        }

        private static void EnsureBundleLoaded()
        {
            if (_bundleLoadAttempted)
                return;

            _bundleLoadAttempted = true;
            string dllDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string bundlePath = Path.Combine(dllDir ?? "", BundleName);
            if (!File.Exists(bundlePath))
                return;

            _bundle = AssetBundle.LoadFromFile(bundlePath);
            if (_bundle == null)
                Plugin.Log?.LogWarning($"Failed to load outline halo bundle at {bundlePath}");
        }
    }
}
