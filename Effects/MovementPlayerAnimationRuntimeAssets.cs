using System;
using System.IO;
using UnityEngine;
using Y4NGZInteractions.InteractionAnimationApi;

namespace Y4NGZUpgrades.Effects
{
    /// <summary>
    /// The Escape Artist slide and mantle interaction pack: three BodyWorld interactions on the
    /// movement player controller in y4ngz-movement-playeranimations.lethalbundle, read from the
    /// manifests beside the plugin DLL, registered with the interaction library and preloaded.
    /// </summary>
    internal static class MovementPlayerAnimationRuntimeAssets
    {
        internal const string PackId = "y4ngz.upgrades.escape_artist";
        internal const string SlideInteractionId = "y4ngz.escape_artist.slide";
        internal const string Mantle1mInteractionId = "y4ngz.escape_artist.mantle_1m";
        internal const string Mantle2mInteractionId = "y4ngz.escape_artist.mantle_2m";
        internal const string SlideBool = "Y4NGZ_Slide";
        internal const string MantleSpeedFloat = "Y4NGZ_MantleSpeed";
        internal const string FullBodyLayerName = "Y4NGZMovementFullBody";
        internal const string FirstPersonArmsLayerName = "Y4NGZMovementFirstPersonArms";
        internal const string LocalBodyLayerName = "Y4NGZMovementLocalBody";

        private const float RegistrationRetrySeconds = 2f;

        private static readonly string[] InteractionIds = { SlideInteractionId, Mantle1mInteractionId, Mantle2mInteractionId };

        private static readonly string[] ManifestFiles =
        {
            "y4ngz-movement-slide.manifest.json",
            "y4ngz-movement-mantle-1m.manifest.json",
            "y4ngz-movement-mantle-2m.manifest.json",
        };

        private static bool _registered;
        private static bool _preloaded;
        private static float _nextAttemptAt;
        private static string _lastFailure;

        /// <summary>Registers the pack and preloads its bundle while the plugin starts.</summary>
        internal static void Prewarm()
        {
            EnsureRegistered();
        }

        /// <summary>Lets the next <see cref="EnsureRegistered"/> retry a failed registration or preload at once.</summary>
        internal static void RetryRegistration()
        {
            if (!_registered || !_preloaded)
                _nextAttemptAt = 0f;
        }

        /// <summary>
        /// True once the pack is registered. While registration or the preload has not succeeded,
        /// tries again at most every two seconds.
        /// </summary>
        internal static bool EnsureRegistered()
        {
            if (_registered && _preloaded)
                return true;
            if (Time.realtimeSinceStartup < _nextAttemptAt)
                return _registered;
            _nextAttemptAt = Time.realtimeSinceStartup + RegistrationRetrySeconds;

            if (!_registered)
            {
                if (!TryRegister(out string reason))
                {
                    LogFailure("registration failed: " + reason);
                    return false;
                }

                _registered = true;
                Plugin.Log?.LogInfo("[Escape Artist] registered the slide and mantle interaction pack.");
            }

            _preloaded = TryPreload();
            return true;
        }

        private static bool TryRegister(out string reason)
        {
            string assetRootPath = Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? string.Empty;
            var interactions = new InteractionAnimationDefinition[InteractionIds.Length];
            for (int i = 0; i < InteractionIds.Length; i++)
            {
                string manifestPath = Path.Combine(assetRootPath, ManifestFiles[i]);
                string manifestJson;
                try
                {
                    manifestJson = File.ReadAllText(manifestPath);
                }
                catch (Exception ex)
                {
                    reason = "manifest_unreadable:" + manifestPath + ":" + ex.Message;
                    return false;
                }

                interactions[i] = new InteractionAnimationDefinition
                {
                    InteractionId = InteractionIds[i],
                    PresentationKind = InteractionAnimationPresentationKind.BodyWorld,
                    ManifestJson = manifestJson,
                };
            }

            var pack = new InteractionAnimationPackDefinition
            {
                PackId = PackId,
                Version = Plugin.Version,
                AssetRootPath = assetRootPath,
                Interactions = interactions,
            };
            if (LCInteractionAnimationAPI.TryRegisterInteractionPack(pack, out reason))
                return true;
            return string.Equals(reason, "pack_already_registered", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryPreload()
        {
            for (int i = 0; i < InteractionIds.Length; i++)
            {
                if (!LCInteractionAnimationAPI.TryPreloadInteractionAssets(PackId, InteractionIds[i], out string reason))
                {
                    LogFailure($"preload of {InteractionIds[i]} failed: {reason}");
                    return false;
                }
            }

            Plugin.Log?.LogInfo("[Escape Artist] preloaded the slide and mantle animation bundle.");
            return true;
        }

        private static void LogFailure(string failure)
        {
            if (string.Equals(failure, _lastFailure, StringComparison.Ordinal))
                return;
            _lastFailure = failure;
            Plugin.Log?.LogWarning("[Escape Artist] slide and mantle animation pack " + failure);
        }
    }
}
