using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;

namespace Y4NGZUpgrades.Interactive.Patches
{
    [HarmonyPatch]
    internal static class WorldCuePatch
    {
        private const int HighValueScrapThreshold = 80;

        [HarmonyPatch(typeof(GrabbableObject), "Start")]
        [HarmonyPostfix]
        private static void PostGrabbableStart(GrabbableObject __instance)
        {
            HighValueScrapGlint.Ensure(__instance, HighValueScrapThreshold);
        }

        [HarmonyPatch(typeof(GrabbableObject), nameof(GrabbableObject.SetScrapValue))]
        [HarmonyPostfix]
        private static void PostSetScrapValue(GrabbableObject __instance)
        {
            HighValueScrapGlint.Ensure(__instance, HighValueScrapThreshold);
        }

        [HarmonyPatch(typeof(HUDManager), "PingScan_performed")]
        [HarmonyPostfix]
        private static void PostPingScan(HUDManager __instance, float ___playerPingingScan)
        {
            if (___playerPingingScan < 0.2f) return;
            ScanAudioAccent.PlayScanAccent(__instance);
        }

        // Per-round reset, dispatched by RoundLifecycle.RoundStarted. It used to postfix
        // StartOfRound.StartGame, which never runs on a client (#214).
        internal static void OnRoundStarted()
        {
            HighValueScrapGlint.Reset();
        }

        internal static void OnEndOfGame()
        {
            HighValueScrapGlint.Reset();
        }
    }

    internal static class HighValueScrapGlint
    {
        private static readonly List<GrabbableObject> Candidates = new List<GrabbableObject>();
        private static HighValueScrapGlintDriver _driver;

        internal static void Ensure(GrabbableObject item, int valueThreshold)
        {
            if (item == null || item.itemProperties == null || !item.itemProperties.isScrap) return;
            if (item.scrapValue < valueThreshold) return;

            if (!Candidates.Contains(item))
                Candidates.Add(item);

            EnsureDriver();
        }

        internal static void Reset()
        {
            Candidates.Clear();
            if (_driver != null) _driver.ClearTarget();
        }

        internal static GrabbableObject FindNearestCandidate(PlayerControllerB player, float maxDistance)
        {
            if (player == null) return null;

            Vector3 playerPosition = player.transform.position;
            float maxSqrDistance = maxDistance * maxDistance;
            float bestSqrDistance = maxSqrDistance;
            GrabbableObject best = null;

            for (int i = Candidates.Count - 1; i >= 0; i--)
            {
                GrabbableObject item = Candidates[i];
                if (!IsValidCandidate(item))
                {
                    Candidates.RemoveAt(i);
                    continue;
                }

                float sqrDistance = (item.transform.position - playerPosition).sqrMagnitude;
                if (sqrDistance > bestSqrDistance) continue;

                best = item;
                bestSqrDistance = sqrDistance;
            }

            return best;
        }

        private static void EnsureDriver()
        {
            if (_driver != null) return;

            GameObject host = new GameObject("Y4NGZ_HighValueScrapGlintDriver");
            Object.DontDestroyOnLoad(host);
            _driver = host.AddComponent<HighValueScrapGlintDriver>();
        }

        private static bool IsValidCandidate(GrabbableObject item)
        {
            return item != null
                   && item.itemProperties != null
                   && item.itemProperties.isScrap
                   && item.scrapValue >= 80
                   && !item.isHeld
                   && !item.isPocketed
                   && !item.isHeldByEnemy;
        }
    }

    internal sealed class HighValueScrapGlintDriver : MonoBehaviour
    {
        private const float CheckInterval = 0.35f;
        private const float MaxDistance = 18f;

        private Light _light;
        private GrabbableObject _target;
        private Renderer _targetRenderer;
        private float _nextCheckTime;
        private float _nextPulseTime;
        private float _pulseStartTime = -999f;
        private float _pulseDuration = 0.38f;

        private void Awake()
        {
            GameObject lightGo = new GameObject("Y4NGZ_HighValueScrapGlintLight");
            lightGo.transform.SetParent(transform, worldPositionStays: false);
            _light = lightGo.AddComponent<Light>();
            _light.type = LightType.Point;
            _light.color = new Color(1f, 0.78f, 0.48f);
            _light.range = 0.85f;
            _light.intensity = 0f;
            _light.enabled = false;
            _light.shadows = LightShadows.None;
            ScheduleNextPulse();
        }

        private void Update()
        {
            if (Time.time >= _nextCheckTime)
            {
                _nextCheckTime = Time.time + CheckInterval;
                PlayerControllerB player = GameNetworkManager.Instance?.localPlayerController;
                if (player == null || player.isPlayerDead)
                {
                    ClearTarget();
                    return;
                }

                GrabbableObject nextTarget = HighValueScrapGlint.FindNearestCandidate(player, MaxDistance);
                if (nextTarget != _target)
                {
                    _target = nextTarget;
                    _targetRenderer = _target != null
                        ? _target.GetComponentInChildren<Renderer>(includeInactive: false)
                        : null;
                }
            }

            UpdateLightPulse();
        }

        internal void ClearTarget()
        {
            _target = null;
            _targetRenderer = null;
            if (_light != null)
            {
                _light.intensity = 0f;
                _light.enabled = false;
            }
        }

        private void UpdateLightPulse()
        {
            if (_target == null || _light == null)
            {
                if (_light != null) _light.enabled = false;
                return;
            }

            if (_targetRenderer != null)
            {
                Bounds bounds = _targetRenderer.bounds;
                _light.transform.position = bounds.center + Vector3.up * Mathf.Min(0.18f, bounds.extents.y * 0.35f);
            }
            else
            {
                _light.transform.position = _target.transform.position + Vector3.up * 0.15f;
            }

            if (Time.time >= _nextPulseTime)
            {
                _pulseStartTime = Time.time;
                _pulseDuration = Random.Range(0.28f, 0.42f);
                ScheduleNextPulse();
            }

            float t = Mathf.Clamp01((Time.time - _pulseStartTime) / _pulseDuration);
            float pulse = t < 1f ? Mathf.Sin(t * Mathf.PI) : 0f;
            float valueScale = Mathf.Clamp(_target.scrapValue / 145f, 0.45f, 1f);
            float intensity = pulse * Mathf.Lerp(0.12f, 0.3f, valueScale);
            _light.intensity = intensity;
            _light.enabled = intensity > 0.01f;
        }

        private void ScheduleNextPulse()
        {
            _nextPulseTime = Time.time + Random.Range(3.8f, 7.8f);
        }
    }

    internal static class ScanAudioAccent
    {
        private static readonly RaycastHit[] ScanHits = new RaycastHit[32];
        private static AudioClip _scrapScanClip;
        private static AudioClip _creatureScanClip;
        private static AudioClip _genericScanClip;

        internal static void PlayScanAccent(HUDManager hud)
        {
            if (hud == null || hud.UIAudio == null) return;

            ScanCategory category = ResolveDominantCategory();
            switch (category)
            {
                case ScanCategory.Creature:
                    hud.UIAudio.PlayOneShot(GetCreatureScanClip(), 0.11f);
                    break;
                case ScanCategory.Scrap:
                    hud.UIAudio.PlayOneShot(GetScrapScanClip(), 0.12f);
                    break;
                default:
                    hud.UIAudio.PlayOneShot(GetGenericScanClip(), 0.08f);
                    break;
            }
        }

        private static ScanCategory ResolveDominantCategory()
        {
            PlayerControllerB player = GameNetworkManager.Instance?.localPlayerController;
            if (player == null || player.gameplayCamera == null) return ScanCategory.Generic;

            Transform camera = player.gameplayCamera.transform;
            int count = Physics.SphereCastNonAlloc(
                new Ray(camera.position + camera.forward * 20f, camera.forward),
                20f,
                ScanHits,
                80f,
                4194304);

            bool sawScrap = false;
            for (int i = 0; i < count && i < ScanHits.Length; i++)
            {
                ScanNodeProperties node = ScanHits[i].transform != null
                    ? ScanHits[i].transform.GetComponent<ScanNodeProperties>()
                    : null;
                if (node == null) continue;

                if (node.creatureScanID != -1 || node.nodeType == 1)
                    return ScanCategory.Creature;
                if (node.nodeType == 2)
                    sawScrap = true;
            }

            return sawScrap ? ScanCategory.Scrap : ScanCategory.Generic;
        }

        private static AudioClip GetScrapScanClip()
        {
            if (_scrapScanClip != null) return _scrapScanClip;
            _scrapScanClip = MakeToneClip("Y4NGZ_ScanScrapAccent", 1320f, 1760f, 0.055f, 0.32f);
            return _scrapScanClip;
        }

        private static AudioClip GetCreatureScanClip()
        {
            if (_creatureScanClip != null) return _creatureScanClip;
            _creatureScanClip = MakeToneClip("Y4NGZ_ScanCreatureAccent", 520f, 390f, 0.075f, 0.4f);
            return _creatureScanClip;
        }

        private static AudioClip GetGenericScanClip()
        {
            if (_genericScanClip != null) return _genericScanClip;
            _genericScanClip = MakeToneClip("Y4NGZ_ScanGenericAccent", 900f, 980f, 0.045f, 0.24f);
            return _genericScanClip;
        }

        private static AudioClip MakeToneClip(string name, float startHz, float endHz, float duration, float gain)
        {
            const int sampleRate = 44100;
            int sampleCount = Mathf.CeilToInt(sampleRate * duration);
            float[] data = new float[sampleCount];

            for (int i = 0; i < sampleCount; i++)
            {
                float t = (float)i / sampleRate;
                float p = Mathf.Clamp01(t / duration);
                float hz = Mathf.Lerp(startHz, endHz, p);
                float envelope = Mathf.Sin(p * Mathf.PI);
                data[i] = Mathf.Sin(2f * Mathf.PI * hz * t) * envelope * gain;
            }

            AudioClip clip = AudioClip.Create(name, sampleCount, 1, sampleRate, false);
            clip.SetData(data, 0);
            clip.hideFlags = HideFlags.HideAndDontSave;
            return clip;
        }

        private enum ScanCategory
        {
            Generic,
            Scrap,
            Creature
        }
    }
}
