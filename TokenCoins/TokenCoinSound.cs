using System;
using System.Collections.Generic;
using System.IO;
using GameNetcodeStuff;
using UnityEngine;
using Y4NGZUpgrades.Gui;

namespace Y4NGZUpgrades.TokenCoins
{
    /// <summary>
    /// The coin pick-up sound: one mono 16-bit PCM WAV per coin in <c>Assets/TokenCoins</c>
    /// (<c>token_coin_bronze_pickup.wav</c> and so on), the silver and gold files pitched above bronze.
    /// The picker hears it flat on vanilla's UI audio beside the pop-up's own chime; everyone else
    /// hears it at the picker on the picker's item audio.
    /// </summary>
    internal static class TokenCoinSound
    {
        private const float PickerVolume = 0.85f;

        private static readonly AudioClip[] Clips = new AudioClip[TokenCoinRules.Denominations.Length];

        /// <summary>Loads every coin's clip; each missing or unreadable file is added to <paramref name="problems"/>.</summary>
        internal static void Load(string assetFolder, List<string> problems)
        {
            for (int i = 0; i < Clips.Length; i++)
                Clips[i] = LoadWav(TokenCoinRules.Denominations[i].Id + "_pickup.wav", assetFolder, problems);
        }

        internal static void Release()
        {
            for (int i = 0; i < Clips.Length; i++)
            {
                if (Clips[i] != null)
                    UnityEngine.Object.Destroy(Clips[i]);
                Clips[i] = null;
            }
        }

        /// <summary>The picker's sound for a fresh grant of <paramref name="tokens"/>.</summary>
        internal static void PlayForPicker(int tokens)
        {
            HUDManager hud = HUDManager.Instance;
            AudioClip clip = ClipFor(tokens);
            if (clip != null && hud != null && hud.UIAudio != null)
                hud.UIAudio.PlayOneShot(clip, PickerVolume);
        }

        /// <summary>The sound at <paramref name="picker"/> for everyone near them; bronze's when
        /// <paramref name="denominationId"/> names no coin.</summary>
        internal static void PlayAt(PlayerControllerB picker, string denominationId)
        {
            int tokens = TokenCoinRules.TryGet(denominationId, out TokenCoinDenomination denomination)
                ? denomination.Tokens
                : TokenCoinRules.Denominations[0].Tokens;
            AudioClip clip = ClipFor(tokens);
            if (clip != null && picker != null && picker.itemAudio != null)
                picker.itemAudio.PlayOneShot(clip, 1f);
        }

        private static AudioClip ClipFor(int tokens)
        {
            for (int i = 0; i < Clips.Length; i++)
            {
                if (TokenCoinRules.Denominations[i].Tokens == tokens)
                    return Clips[i];
            }
            return null;
        }

        private static AudioClip LoadWav(string fileName, string assetFolder, List<string> problems)
        {
            string path = UpgradeIconLoader.FindAssetPath(fileName, assetFolder);
            if (path == null)
            {
                problems.Add(fileName + " not found");
                return null;
            }

            AudioClip clip = null;
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                if (!TryFindPcm16(bytes, out int channels, out int sampleRate, out int dataOffset, out int dataLength))
                {
                    problems.Add(fileName + " is not a 16-bit PCM WAV");
                    return null;
                }

                var samples = new float[dataLength / 2];
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = BitConverter.ToInt16(bytes, dataOffset + 2 * i) / 32768f;

                clip = AudioClip.Create(
                    "Y4NGZ_" + Path.GetFileNameWithoutExtension(fileName), samples.Length / channels, channels, sampleRate, false);
                clip.SetData(samples, 0);
                clip.hideFlags = HideFlags.HideAndDontSave;
                return clip;
            }
            catch (Exception e)
            {
                if (clip != null)
                    UnityEngine.Object.Destroy(clip);
                problems.Add($"{fileName} could not be read ({e.Message})");
                return null;
            }
        }

        /// <summary>The format and sample block of a RIFF WAVE file holding 16-bit PCM.</summary>
        private static bool TryFindPcm16(byte[] bytes, out int channels, out int sampleRate, out int dataOffset, out int dataLength)
        {
            channels = sampleRate = dataOffset = dataLength = 0;
            if (bytes.Length < 12 || !Tag(bytes, 0, "RIFF") || !Tag(bytes, 8, "WAVE"))
                return false;

            bool pcm16 = false;
            int at = 12;
            while (at + 8 <= bytes.Length)
            {
                int size = BitConverter.ToInt32(bytes, at + 4);
                int body = at + 8;
                if (size < 0 || size > bytes.Length - body)
                    return false;

                if (Tag(bytes, at, "fmt ") && size >= 16)
                {
                    channels = BitConverter.ToInt16(bytes, body + 2);
                    sampleRate = BitConverter.ToInt32(bytes, body + 4);
                    pcm16 = BitConverter.ToInt16(bytes, body) == 1 && BitConverter.ToInt16(bytes, body + 14) == 16;
                }
                else if (Tag(bytes, at, "data"))
                {
                    dataOffset = body;
                    dataLength = size;
                }
                at = body + size + (size & 1);
            }

            return pcm16 && channels > 0 && sampleRate > 0 && dataLength >= 2 * channels;
        }

        private static bool Tag(byte[] bytes, int at, string tag) =>
            bytes[at] == tag[0] && bytes[at + 1] == tag[1] && bytes[at + 2] == tag[2] && bytes[at + 3] == tag[3];
    }
}
