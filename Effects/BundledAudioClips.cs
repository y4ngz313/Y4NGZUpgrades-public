using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace Y4NGZUpgrades.Effects
{
    /// <summary>
    /// Audio clips from one Upgrades-owned asset bundle beside the Upgrades DLL, independent of
    /// Better Armory. The bundle and each clip load on first use; a failure warns once a session
    /// and the load retries after <see cref="RetrySeconds"/>.
    /// </summary>
    internal sealed class BundledAudioClips
    {
        private const float RetrySeconds = 2f;
        private readonly Dictionary<string, AudioClip> _clips = new Dictionary<string, AudioClip>();
        private readonly Dictionary<string, float> _nextClipRetry = new Dictionary<string, float>();
        private readonly string _bundleName;
        private readonly string _logTag;
        private AssetBundle _bundle;
        private float _nextBundleRetry;

        internal BundledAudioClips(string bundleName, string logTag)
        {
            _bundleName = bundleName;
            _logTag = logTag;
        }

        internal AudioClip Get(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (_clips.TryGetValue(name, out AudioClip cached) && cached != null)
                return cached;
            if (_nextClipRetry.TryGetValue(name, out float retryAt) && Time.unscaledTime < retryAt)
                return null;
            _nextClipRetry[name] = Time.unscaledTime + RetrySeconds;

            EnsureBundleLoaded();
            if (_bundle == null) return null;
            try
            {
                AudioClip clip = _bundle.LoadAsset<AudioClip>(name);
                if (clip != null)
                {
                    _clips[name] = clip;
                    _nextClipRetry.Remove(name);
                    return clip;
                }
                WarnOnce(name, $"Clip '{name}' is missing from {_bundleName}; that sound stays silent and loading will retry; check that {_bundleName} beside Y4NGZUpgrades.dll is the one shipped with this version.");
            }
            catch (Exception ex)
            {
                WarnOnce(name, $"Could not load clip '{name}' from {_bundleName}: {ex.Message}; that sound stays silent and loading will retry; check that {_bundleName} beside Y4NGZUpgrades.dll is the one shipped with this version.");
            }
            return null;
        }

        /// <summary>Drops the cached clips and their retry times; the bundle stays loaded.</summary>
        internal void ClearClips()
        {
            _clips.Clear();
            _nextClipRetry.Clear();
        }

        private void EnsureBundleLoaded()
        {
            if (_bundle != null || Time.unscaledTime < _nextBundleRetry) return;
            _nextBundleRetry = Time.unscaledTime + RetrySeconds;
            try
            {
                string directory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                string path = Path.Combine(directory ?? "", _bundleName);
                BundleFiles.FindOrLoad(path, out _bundle);
                if (_bundle == null)
                    WarnOnce(_bundleName, $"Could not load {_bundleName} beside the Upgrades DLL; its sounds stay silent and loading will retry; check that {_bundleName} sits beside Y4NGZUpgrades.dll in the plugin folder.");
            }
            catch (Exception ex)
            {
                WarnOnce(_bundleName, $"Could not load {_bundleName}: {ex.Message}; its sounds stay silent and loading will retry; check that {_bundleName} sits beside Y4NGZUpgrades.dll in the plugin folder and is not damaged.");
            }
        }

        private void WarnOnce(string key, string message)
        {
            if (LogGate.Once("Y4NGZUpgrades.BundledAudio." + _bundleName + "." + key, LogScope.Session))
                Plugin.Log?.LogWarning("[" + _logTag + "] " + message);
        }
    }
}
