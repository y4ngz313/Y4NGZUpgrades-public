using System;
using System.Collections;
using System.Collections.Generic;
using GameNetcodeStuff;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Y4NGZUpgrades.Effects
{
    /// <summary>
    /// Nine Lives feedback. The saved owner hears the vanilla critical-injury sting, feels a big
    /// screen shake and sees the red vignette beat twice; every other player sees a short red light
    /// on the saved body, carried by <see cref="MessageName"/>. Shield Ready/Broken cues stay local.
    /// Every clip is a vanilla asset looked up at play time, never generated.
    ///
    /// No static field initializers on purpose: a reflection harness calls the pure members
    /// (<see cref="TryEncodeSlot"/>, <see cref="TryDecodeSlot"/>, <see cref="SaveVignetteAlpha"/>)
    /// outside Unity.
    /// </summary>
    internal static class NineLivesPresentation
    {
        internal const string MessageName = "Y4NGZ_NineLivesSave";

        private const float SavedVolume = 0.9f;
        private const float ShieldVolume = 0.45f;

        // Full red at 0 s and at BeatSeconds, dipping to BeatFloor between, then a shallower
        // release that ends at full red: the save leaves 1 HP, whose vanilla baseline is 0.99,
        // so the final restore does not flash.
        internal const float PulseSeconds = 0.8f;
        private const float BeatSeconds = 0.3f;
        private const float BeatFloor = 0.25f;
        private const float ReleaseFloor = 0.5f;

        // Point light on a teammate's save, in the CourierDrone death-flash red.
        private const float RemoteFlashSeconds = 0.45f;
        private const float RemoteFlashIntensity = 8f;
        private const float RemoteFlashRange = 5f;

        private enum Cue { Saved, Ready, Broken }

        private static AudioClip[] _clips;
        private static int _loggedCues;
        private static int _warnedCues;
        private static Coroutine _pulseRoutine;

        /// <summary>Owner-local presentation of a fresh death save, then the teammate broadcast.</summary>
        internal static void OnLocalSave(PlayerControllerB player)
        {
            try
            {
                PlayCue(Cue.Saved);
                HUDManager hud = HUDManager.Instance;
                if (hud != null)
                    hud.ShakeCamera(ScreenShakeType.Big);
                StartVignettePulse();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("Nine Lives save presentation failed: " + ex.Message);
            }

            BroadcastSave(player);
        }

        internal static void OnShieldReady()
        {
            PlayCue(Cue.Ready);
        }

        internal static void OnShieldBroken()
        {
            PlayCue(Cue.Broken);
        }

        /// <summary>Vignette alpha at <paramref name="seconds"/> into the save pulse; 1 outside it.</summary>
        internal static float SaveVignetteAlpha(float seconds)
        {
            if (!(seconds > 0f) || seconds >= PulseSeconds)
                return 1f;
            if (seconds < BeatSeconds)
                return Dip(seconds / BeatSeconds, BeatFloor);
            return Dip((seconds - BeatSeconds) / (PulseSeconds - BeatSeconds), ReleaseFloor);
        }

        // Cosine from 1 at phase 0 down to floor at phase 0.5 and back to 1 at phase 1.
        private static float Dip(float phase, float floor)
        {
            float wave = 0.5f + 0.5f * (float)Math.Cos(2.0 * Math.PI * phase);
            return floor + (1f - floor) * wave;
        }

        internal static bool TryEncodeSlot(int slot, out byte raw)
        {
            if (slot < 0 || slot > byte.MaxValue)
            {
                raw = 0;
                return false;
            }

            raw = (byte)slot;
            return true;
        }

        internal static bool TryDecodeSlot(byte raw, int playerCount, out int slot)
        {
            if (raw >= playerCount)
            {
                slot = -1;
                return false;
            }

            slot = raw;
            return true;
        }

        private static void PlayCue(Cue cue)
        {
            HUDManager hud = HUDManager.Instance;
            if (hud == null || hud.UIAudio == null)
                return;

            AudioClip clip = ResolveClip(cue);
            if (clip != null)
                hud.UIAudio.PlayOneShot(clip, cue == Cue.Saved ? SavedVolume : ShieldVolume);
        }

        private static AudioClip ResolveClip(Cue cue)
        {
            if (_clips == null)
                _clips = new AudioClip[3];

            int index = (int)cue;
            if (_clips[index] != null)
                return _clips[index];

            int bit = 1 << index;
            AudioClip clip = LookUpClip(cue, out string source);
            if (clip == null)
            {
                if ((_warnedCues & bit) == 0)
                {
                    _warnedCues |= bit;
                    Plugin.Log?.LogWarning($"Nine Lives: no vanilla clip found for the {cue} cue; it stays silent.");
                }
                return null;
            }

            _clips[index] = clip;
            if ((_loggedCues & bit) == 0)
            {
                _loggedCues |= bit;
                Plugin.Log?.LogInfo($"Nine Lives {cue} cue: '{clip.name}' ({clip.length:0.00} s) from {source}.");
            }
            return clip;
        }

        private static AudioClip LookUpClip(Cue cue, out string source)
        {
            HUDManager hud = HUDManager.Instance;
            if (cue == Cue.Saved)
            {
                source = "HUDManager.criticalInjury";
                return hud != null ? hud.criticalInjury : null;
            }

            if (cue == Cue.Ready)
            {
                source = "HUDManager.levelIncreaseSFX";
                return hud != null ? hud.levelIncreaseSFX : null;
            }

            JetpackItem jetpack = FindItemPrefabComponent<JetpackItem>();
            AudioClip broken = jetpack != null ? jetpack.jetpackBrokenSFX : null;
            if (broken != null)
            {
                source = "JetpackItem.jetpackBrokenSFX";
                return broken;
            }

            source = "PatcherTool.overheatClips[0]";
            PatcherTool patcher = FindItemPrefabComponent<PatcherTool>();
            return patcher != null ? FirstClip(patcher.overheatClips) : null;
        }

        private static AudioClip FirstClip(AudioClip[] clips)
        {
            return clips != null && clips.Length > 0 ? clips[0] : null;
        }

        private static T FindItemPrefabComponent<T>() where T : Component
        {
            StartOfRound round = StartOfRound.Instance;
            if (round == null || round.allItemsList == null)
                return null;

            List<Item> items = round.allItemsList.itemsList;
            if (items == null)
                return null;

            for (int i = 0; i < items.Count; i++)
            {
                Item item = items[i];
                if (item == null || item.spawnPrefab == null)
                    continue;

                T component = item.spawnPrefab.GetComponent<T>();
                if (component != null)
                    return component;
            }
            return null;
        }

        private static void StartVignettePulse()
        {
            if (_pulseRoutine != null)
            {
                Y4NGZPersistentRunner.Stop(_pulseRoutine);
                _pulseRoutine = null;
            }
            _pulseRoutine = Y4NGZPersistentRunner.Run(VignettePulse());
        }

        // Vanilla writes selfRedCanvasGroup.alpha only in UpdateHealthUI, so whatever this leaves
        // behind persists; every exit therefore restores the vanilla baseline. The canvas and last
        // seen health are captured so the restore still works when the local player vanishes mid-pulse.
        private static IEnumerator VignettePulse()
        {
            HUDManager hud = HUDManager.Instance;
            CanvasGroup canvas = hud != null ? hud.selfRedCanvasGroup : null;
            if (canvas == null)
            {
                _pulseRoutine = null;
                yield break;
            }

            PlayerControllerB start = LocalPlayer();
            int lastHealth = start != null ? start.health : 100;
            float started = Time.time;
            while (true)
            {
                float elapsed = Time.time - started;
                PlayerControllerB local = LocalPlayer();
                if (local != null)
                    lastHealth = local.health;

                if (elapsed >= PulseSeconds || canvas == null || local == null || local.isPlayerDead)
                    break;

                canvas.alpha = SaveVignetteAlpha(elapsed);
                yield return null;
            }

            if (canvas != null)
                canvas.alpha = VignetteBaseline(lastHealth);
            _pulseRoutine = null;
        }

        private static float VignetteBaseline(int health)
        {
            return health < 100 ? (100 - health) / 100f : 0f;
        }

        private static PlayerControllerB LocalPlayer()
        {
            GameNetworkManager network = GameNetworkManager.Instance;
            return network != null ? network.localPlayerController : null;
        }

        // A host owner tells every client itself; a client owner tells the server, which relays.
        private static void BroadcastSave(PlayerControllerB player)
        {
            try
            {
                NetworkManager network = NetworkManager.Singleton;
                CustomMessagingManager messages = network != null ? network.CustomMessagingManager : null;
                if (messages == null || !network.IsClient || player == null)
                    return;

                int slot = player.playerClientId <= int.MaxValue ? (int)player.playerClientId : -1;
                if (!TryEncodeSlot(slot, out byte raw))
                    return;

                if (network.IsServer)
                    SendToClients(network, messages, raw, NetworkManager.ServerClientId);
                else
                    Send(messages, NetworkManager.ServerClientId, raw);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("Nine Lives save broadcast failed: " + ex.Message);
            }
        }

        // Never sends to the host itself or back to the client the save came from.
        private static void SendToClients(
            NetworkManager network, CustomMessagingManager messages, byte raw, ulong excludeClientId)
        {
            IReadOnlyList<ulong> clients = network.ConnectedClientsIds;
            for (int i = 0; i < clients.Count; i++)
            {
                ulong clientId = clients[i];
                if (clientId == excludeClientId || clientId == NetworkManager.ServerClientId)
                    continue;

                try
                {
                    Send(messages, clientId, raw);
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogWarning($"Nine Lives save relay to client {clientId} failed: {ex.Message}");
                }
            }
        }

        private static void Send(CustomMessagingManager messages, ulong clientId, byte raw)
        {
            FastBufferWriter writer = new FastBufferWriter(sizeof(byte), Allocator.Temp);
            try
            {
                writer.WriteValueSafe(raw);
                messages.SendNamedMessage(MessageName, clientId, writer, NetworkDelivery.ReliableSequenced);
            }
            finally
            {
                writer.Dispose();
            }
        }

        /// <summary>Handler for <see cref="MessageName"/>; registered by NineLivesPatch.</summary>
        internal static void OnReceiveSave(ulong senderClientId, FastBufferReader reader)
        {
            try
            {
                NetworkManager network = NetworkManager.Singleton;
                if (network == null)
                    return;

                if (!reader.TryBeginRead(sizeof(byte)))
                {
                    Plugin.Log?.LogDebug($"Nine Lives: dropped a short {MessageName} from client {senderClientId}.");
                    return;
                }
                reader.ReadValue(out byte raw);

                if (network.IsServer)
                    ReceiveOnServer(network, senderClientId, raw);
                else
                    ReceiveOnClient(senderClientId, raw);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"Nine Lives: malformed {MessageName} from client {senderClientId}: {ex.Message}");
            }
        }

        private static void ReceiveOnServer(NetworkManager network, ulong senderClientId, byte raw)
        {
            // The host announces its own saves directly; only clients send to the server.
            if (senderClientId == NetworkManager.ServerClientId)
                return;
            if (!TryResolveSlot(raw, out PlayerControllerB player))
                return;
            if (player.actualClientId != senderClientId)
            {
                Plugin.Log?.LogDebug(
                    $"Nine Lives: dropped {MessageName} for slot {raw} from client {senderClientId} (not its player).");
                return;
            }

            PlayRemoteSaveCue(player);
            CustomMessagingManager messages = network.CustomMessagingManager;
            if (messages != null)
                SendToClients(network, messages, raw, senderClientId);
        }

        private static void ReceiveOnClient(ulong senderClientId, byte raw)
        {
            if (senderClientId != NetworkManager.ServerClientId)
                return;
            if (!TryResolveSlot(raw, out PlayerControllerB player))
                return;
            if (player == LocalPlayer())
                return;

            PlayRemoteSaveCue(player);
        }

        private static bool TryResolveSlot(byte raw, out PlayerControllerB player)
        {
            player = null;
            StartOfRound round = StartOfRound.Instance;
            if (round == null || round.allPlayerScripts == null)
                return false;
            if (!TryDecodeSlot(raw, round.allPlayerScripts.Length, out int slot))
                return false;

            player = round.allPlayerScripts[slot];
            return player != null;
        }

        /// <summary>Third-person cue, shared by the host and clients: a brief red light on the body.</summary>
        internal static void PlayRemoteSaveCue(PlayerControllerB player)
        {
            if (player == null || player.isPlayerDead || !player.isPlayerControlled)
                return;

            Transform anchor = player.upperSpine != null ? player.upperSpine : player.transform;
            GameObject flash = new GameObject("Y4NGZ_NineLivesSave_Light");
            flash.transform.SetParent(anchor, worldPositionStays: false);

            Light light = flash.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = new Color(1f, 0.22f, 0.12f);
            light.intensity = RemoteFlashIntensity;
            light.range = RemoteFlashRange;
            light.shadows = LightShadows.None;
            light.bounceIntensity = 0f;

            if (Y4NGZPersistentRunner.Run(FadeRemoteLight(flash, light)) == null)
                UnityEngine.Object.Destroy(flash);
        }

        private static IEnumerator FadeRemoteLight(GameObject flash, Light light)
        {
            float startIntensity = light.intensity;
            float elapsed = 0f;
            while (elapsed < RemoteFlashSeconds)
            {
                // Gone with the player body: nothing left to fade.
                if (light == null)
                    break;
                light.intensity = startIntensity * (1f - elapsed / RemoteFlashSeconds);
                elapsed += Time.deltaTime;
                yield return null;
            }

            if (flash != null)
                UnityEngine.Object.Destroy(flash);
        }
    }
}
