using System;
using System.Collections;
using System.IO;
using BepInEx;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.Networking;

namespace Y4NGZUpgrades.Gui
{
    /// <summary>
    /// Authored sound set for the player menu. Clips live under <c>Assets/UI/MenuSfx</c> and load once per
    /// session; a sound asked for before its clip has loaded is skipped. Gains come from
    /// <see cref="MenuSoundSet"/>.
    /// </summary>
    internal static class MenuAudio
    {
        private static readonly AudioClip[] _clips = new AudioClip[MenuSoundSet.ClipCount];

        private static bool _loadStarted;
        private static AudioSource _fallbackSource;
        private static AudioMixerGroup _uiMixerGroup;

        /// <summary>Idempotent. Safe to call before a scene or HUD exists.</summary>
        internal static void Preload()
        {
            if (_loadStarted)
                return;

            MonoBehaviour host = Plugin.Instance;
            if (host == null || !host.isActiveAndEnabled)
                return;

            _loadStarted = true;
            host.StartCoroutine(LoadAll());
        }

        /// <summary>The section buttons and every keyboard focus move.</summary>
        internal static void PlayNav() => Play(MenuSound.Move);

        /// <summary>Any clickable surface without a sound of its own.</summary>
        internal static void PlayClick() => Play(MenuSound.Click);

        /// <summary>Closing the menu, by button, ESC, or P.</summary>
        internal static void PlayExit() => Play(MenuSound.Close);

        /// <summary>Every refused action.</summary>
        internal static void PlayDeny() => Play(MenuSound.Refused);

        /// <summary>Every purchase: upgrade ranks, suits, cosmetics and emotes.</summary>
        internal static void PlayPurchase() => Play(MenuSound.Buy);

        /// <summary><paramref name="gain"/> times the Appearance / Sound Volume setting.</summary>
        internal static float Scaled(float gain) =>
            gain * Mathf.Clamp01(Plugin.MenuSoundVolume != null ? Plugin.MenuSoundVolume.Value : 1f);

        // One of the event's loaded clips, at random when it has more than one.
        private static void Play(MenuSound sound)
        {
            int loaded = 0;
            for (int i = 0; i < _clips.Length; i++)
            {
                if (MenuSoundSet.SoundOf(i) == sound && _clips[i] != null)
                    loaded++;
            }

            int pick = UnityEngine.Random.Range(0, loaded);
            for (int i = 0; i < _clips.Length; i++)
            {
                if (MenuSoundSet.SoundOf(i) != sound || _clips[i] == null || pick-- > 0)
                    continue;

                float volume = Scaled(MenuSoundSet.Gain(i));
                if (volume > 0.001f)
                    Output().PlayOneShot(_clips[i], volume);
                return;
            }
        }

        // The menu can be opened in orbit before the in-game HUD audio source is live. One persistent 2D source
        // covers that window, routed to the UI mixer group once UIAudio has been seen.
        private static AudioSource Output()
        {
            HUDManager hud = HUDManager.Instance;
            if (hud != null && hud.UIAudio != null)
            {
                _uiMixerGroup = hud.UIAudio.outputAudioMixerGroup;
                return hud.UIAudio;
            }

            if (_fallbackSource == null)
            {
                var host = new GameObject("Y4NGZ_MenuAudio");
                UnityEngine.Object.DontDestroyOnLoad(host);
                _fallbackSource = host.AddComponent<AudioSource>();
                _fallbackSource.playOnAwake = false;
                _fallbackSource.loop = false;
                _fallbackSource.spatialBlend = 0f;
            }

            _fallbackSource.outputAudioMixerGroup = _uiMixerGroup;
            return _fallbackSource;
        }

        private static IEnumerator LoadAll()
        {
            for (int i = 0; i < MenuSoundSet.ClipCount; i++)
            {
                int index = i;
                yield return LoadClip(MenuSoundSet.File(index), clip => _clips[index] = clip);
            }
        }

        private static IEnumerator LoadClip(string fileName, Action<AudioClip> assign)
        {
            string path = ResolvePath(fileName);
            if (string.IsNullOrEmpty(path))
            {
                Plugin.CustomLogger?.LogWarning(
                    $"[PMenu] Menu sound missing: Assets/UI/{MenuSoundSet.Folder}/{fileName}");
                yield break;
            }

            using (UnityWebRequest request =
                UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri, AudioType.WAV))
            {
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success)
                {
                    Plugin.CustomLogger?.LogWarning(
                        $"[PMenu] Failed loading menu sound '{path}': {request.error}");
                    yield break;
                }

                AudioClip clip = DownloadHandlerAudioClip.GetContent(request);
                if (clip == null)
                    yield break;

                clip.name = "Y4NGZ_Menu_" + Path.GetFileNameWithoutExtension(fileName);
                assign(clip);
            }
        }

        private static string ResolvePath(string fileName)
        {
            string assemblyDir = Path.GetDirectoryName(typeof(MenuAudio).Assembly.Location) ?? string.Empty;
            string[] candidates =
            {
                Path.Combine(assemblyDir, "Assets", "UI", MenuSoundSet.Folder, fileName),
                Path.Combine(assemblyDir, "InteractiveAssets", "UI", MenuSoundSet.Folder, fileName),
                Path.Combine(Paths.PluginPath, "y4ngz-Y4NGZUpgrades", "Assets", "UI", MenuSoundSet.Folder, fileName),
                Path.Combine(Paths.PluginPath, "Y4NGZUpgrades", "Assets", "UI", MenuSoundSet.Folder, fileName)
            };

            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate))
                    return candidate;
            }

            return null;
        }
    }
}
