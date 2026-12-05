using System;
using System.IO;
using UnityEngine;
using Y4NGZInteractions.InteractionAnimationApi;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// One Worklight interaction pack, registered from a manifest beside the DLL. A caller retries
    /// <see cref="TryEnsure"/> every use; attempts are two seconds apart and a missing manifest is
    /// logged once per lobby.
    /// </summary>
    internal sealed class WorklightPackRegistration
    {
        private const float RetrySeconds = 2f;

        private readonly string _packId;
        private readonly string _interactionId;
        private readonly string _manifestFileName;
        private readonly string _label;
        private readonly InteractionAnimationPresentationKind _kind;
        private bool _registered;
        private bool _missingManifestLogged;
        private float _nextAttemptAt;

        internal WorklightPackRegistration(
            string packId,
            string interactionId,
            string manifestFileName,
            InteractionAnimationPresentationKind kind,
            string label)
        {
            _packId = packId;
            _interactionId = interactionId;
            _manifestFileName = manifestFileName;
            _kind = kind;
            _label = label;
        }

        internal bool TryEnsure()
        {
            if (_registered)
                return true;
            if (Time.realtimeSinceStartup < _nextAttemptAt)
                return false;

            _nextAttemptAt = Time.realtimeSinceStartup + RetrySeconds;
            string pluginDirectory = Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
            string manifestPath = Path.Combine(pluginDirectory ?? string.Empty, _manifestFileName);
            if (!File.Exists(manifestPath))
            {
                if (!_missingManifestLogged)
                {
                    _missingManifestLogged = true;
                    Plugin.Log?.LogWarning($"[WorklightBeacon] {_label} manifest not found: {manifestPath}");
                }
                return false;
            }

            string manifestJson;
            try
            {
                manifestJson = File.ReadAllText(manifestPath);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[WorklightBeacon] {_label} manifest read failed: {ex.Message}");
                return false;
            }

            var pack = new InteractionAnimationPackDefinition
            {
                PackId = _packId,
                Version = Plugin.Version,
                AssetRootPath = pluginDirectory ?? string.Empty,
                Interactions = new[]
                {
                    new InteractionAnimationDefinition
                    {
                        InteractionId = _interactionId,
                        PresentationKind = _kind,
                        ManifestJson = manifestJson
                    }
                }
            };

            if (!LCInteractionAnimationAPI.TryRegisterInteractionPack(pack, out string reason))
            {
                if (string.Equals(reason, "pack_already_registered", StringComparison.OrdinalIgnoreCase))
                {
                    _registered = true;
                    return true;
                }

                Plugin.Log?.LogWarning($"[WorklightBeacon] {_label} pack registration failed: {reason}");
                return false;
            }

            _registered = true;
            _missingManifestLogged = false;
            Plugin.Log?.LogInfo($"[WorklightBeacon] registered {_label} animation pack.");
            return true;
        }

        internal void Reset()
        {
            _registered = false;
            _missingManifestLogged = false;
            _nextAttemptAt = 0f;
        }
    }
}
