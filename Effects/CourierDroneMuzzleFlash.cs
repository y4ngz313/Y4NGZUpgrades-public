using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace Y4NGZUpgrades.Effects
{
    /// <summary>
    /// #806 S7: the Courier Drone gun's muzzle flash, drawn locally on every peer from the shot's
    /// muzzle and bore. One entry point, <see cref="Play"/>; each visual layer is its own private
    /// method, <see cref="PlayVanillaFlareLayer"/> and <see cref="PlayBetterArmoryLayer"/>.
    /// The flare layer is a runtime clone of the vanilla shotgun's <c>BulletParticleFlare</c> (flame
    /// flipbook plus the point light its Lights module carries), so it adds no bundle bytes and looks
    /// the same on every peer whether or not Better Armory is installed. With Better Armory installed,
    /// its own flash plays on top through a public seam bound by name (no reference either way).
    /// </summary>
    internal static class CourierDroneMuzzleFlash
    {
        private const string LogPrefix = "[Y4NGZ.Drone] muzzle flash:";
        private const string VanillaFlareChildName = "BulletParticleFlare";

        // Vanilla flare size multiplier for the drone. Better Armory draws this flare at 1x per-weapon
        // scale (0.5 to 1.3) on world models and 0.35x in first person; the drone barrel is ~8 cm on a
        // ~0.78 m body, so it sits near the small end of the world-model range.
        private const float FlareScale = 0.45f;

        // Renderer cap per particle, as a fraction of the viewport (vanilla authors 0.5).
        private const float MaxParticleSize = 0.12f;

        // Each lit flare spawns real-time point lights for ~0.18 s; the sprite still plays unlit
        // inside this window.
        private const float MinLitFlareIntervalSeconds = 0.15f;

        private const int PoolSize = 3;

        // The Better Armory seam, bound by name once per session; the type is found through
        // ArmoryBridge.FindType like every other Upgrades read into Better Armory. Pinned against
        // Better Armory's source by verification/SoftDependencyChecks.
        private const string BetterArmoryFlashTypeName = "Y4NGZUpgrades.Weapons.WeaponHostingApi";
        private const string BetterArmoryFlashMethodName = "PlayMuzzleFlashAt";
        private static readonly System.Type[] BetterArmoryFlashParameters =
            { typeof(Transform), typeof(Vector3), typeof(Vector3), typeof(float) };

        // Better Armory's flash size, times its Muzzle Flash Scale. Same as FlareScale: its flash is
        // authored at rifle size like the vanilla flare (its smallest pistol draws it at 0.75x), and
        // this barrel is smaller still.
        private const float BetterArmoryFlashScale = 0.45f;

        private delegate bool BetterArmoryFlashPlayer(Transform parent, Vector3 worldPosition, Vector3 worldForward, float scale);

        private sealed class FlareEntry
        {
            public GameObject Instance;
            public ParticleSystem[] Systems;
            public Vector3 BaseScale;
            public ParticleSystem.LightsModule Lights;
            public bool HasLight;
        }

        private static readonly List<FlareEntry> Pool = new List<FlareEntry>(PoolSize);

        private static GameObject _template;
        private static bool _templateLookupFailed;
        private static float _templateStartSizeMax = 1f;
        private static float _templateLightIntensity = 1f;
        private static float _lastLitFlareTime = float.NegativeInfinity;
        private static int _nextEntry;
        private static bool _loggedUnresolved;
        private static bool _loggedFailure;
        private static BetterArmoryFlashPlayer _betterArmoryFlash;
        private static bool _betterArmoryFlashResolved;
        private static bool _loggedBetterArmory;

        /// <summary>
        /// Flash at the barrel mouth. <paramref name="muzzle"/> may be null (the flash is then placed
        /// at <paramref name="worldPosition"/>, unparented). A muzzle takes the flare with it when the
        /// drone visual is destroyed. Never throws into the shot path.
        /// </summary>
        internal static void Play(Transform muzzle, Vector3 worldPosition, Vector3 worldDirection)
        {
            try
            {
                Vector3 facing = worldDirection;
                if (facing.sqrMagnitude < 1e-6f)
                {
                    if (muzzle == null)
                        return;
                    facing = muzzle.forward;
                }

                facing.Normalize();
                PlayVanillaFlareLayer(muzzle, worldPosition, facing);
                if (OptionalPluginCapabilities.BetterArmory)
                    PlayBetterArmoryLayer(muzzle, worldPosition, facing);
            }
            catch (System.Exception ex)
            {
                if (!_loggedFailure)
                {
                    _loggedFailure = true;
                    Plugin.Log?.LogWarning($"{LogPrefix} play failed: {ex}");
                }
            }
        }

        private static void PlayVanillaFlareLayer(Transform muzzle, Vector3 position, Vector3 facing)
        {
            GameObject template = ResolveTemplate();
            if (template == null)
                return;

            FlareEntry flare = RentFlare(template);
            GameObject instance = flare.Instance;

            // Random roll about the bore and a small size jitter, so rapid shots do not read as one
            // static image.
            Quaternion orientation = Quaternion.LookRotation(facing) * Quaternion.Euler(0f, 0f, Random.Range(0f, 360f));
            float effectiveScale = FlareScale * Random.Range(0.85f, 1.15f);

            // The flare is a billboard centred on its transform: push it forward by half its world
            // size so the rear edge sits at the muzzle.
            float worldStartSize = flare.BaseScale.x * effectiveScale * _templateStartSizeMax;
            Vector3 placedPosition = position + facing * (0.5f * worldStartSize);

            // A recycled flare may sit under another drone's muzzle: detach and restore the authored
            // scale first so a parent's scale is never baked into it.
            Transform placed = instance.transform;
            if (muzzle != null && placed.parent == muzzle)
            {
                placed.SetPositionAndRotation(placedPosition, orientation);
            }
            else
            {
                placed.SetParent(null, worldPositionStays: false);
                placed.localScale = flare.BaseScale;
                placed.SetPositionAndRotation(placedPosition, orientation);
                if (muzzle != null)
                    placed.SetParent(muzzle, worldPositionStays: true);
            }

            // Assign, never multiply: the flare's systems use Local scaling, so only its own
            // localScale sizes the particles and the parent compensation above must not leak in.
            placed.localScale = flare.BaseScale * effectiveScale;

            ApplyFlareLight(flare);

            if (!instance.activeSelf)
                instance.SetActive(true);

            ParticleSystem[] systems = flare.Systems;
            for (int i = 0; i < systems.Length; i++)
            {
                if (systems[i] == null)
                    continue;
                systems[i].Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                systems[i].Play(false);
            }
        }

        // Better Armory's own flash at the muzzle itself (it is authored to start at the bore, unlike
        // the centred flare billboard). A false return is Better Armory's call (Muzzle Flash Scale 0,
        // its asset missing, logged on its side), not a seam failure. A throw switches this layer off
        // for the session; the flare has already played.
        private static void PlayBetterArmoryLayer(Transform muzzle, Vector3 position, Vector3 facing)
        {
            BetterArmoryFlashPlayer play = ResolveBetterArmoryFlash();
            if (play == null)
                return;

            try
            {
                play(muzzle, position, facing, BetterArmoryFlashScale);
            }
            catch (System.Exception ex)
            {
                _betterArmoryFlash = null;
                LogBetterArmoryUnavailable("its flash threw: " + ex.Message);
            }
        }

        // Bound once: a missing type, or a renamed or re-signed method, latches the layer off.
        private static BetterArmoryFlashPlayer ResolveBetterArmoryFlash()
        {
            if (_betterArmoryFlashResolved)
                return _betterArmoryFlash;
            _betterArmoryFlashResolved = true;

            try
            {
                System.Type api = ArmoryBridge.FindType(BetterArmoryFlashTypeName);
                MethodInfo method = api != null
                    ? api.GetMethod(BetterArmoryFlashMethodName, BindingFlags.Public | BindingFlags.Static, null, BetterArmoryFlashParameters, null)
                    : null;
                if (method == null || method.ReturnType != typeof(bool))
                {
                    LogBetterArmoryUnavailable(api == null
                        ? $"type '{BetterArmoryFlashTypeName}' not found"
                        : $"no public static bool {BetterArmoryFlashMethodName}(Transform, Vector3, Vector3, float)");
                    return null;
                }

                _betterArmoryFlash = (BetterArmoryFlashPlayer)System.Delegate.CreateDelegate(typeof(BetterArmoryFlashPlayer), method);
            }
            catch (System.Exception ex)
            {
                _betterArmoryFlash = null;
                LogBetterArmoryUnavailable("binding threw: " + ex.Message);
            }

            return _betterArmoryFlash;
        }

        private static void LogBetterArmoryUnavailable(string reason)
        {
            if (_loggedBetterArmory)
                return;
            _loggedBetterArmory = true;
            Plugin.Log?.LogWarning($"{LogPrefix} Better Armory flash unavailable ({reason}); the drone gun shows the vanilla flare only.");
        }

        // One lit flare per MinLitFlareIntervalSeconds across all drones; the intensity is always set
        // from the authored base so pooled reuse never compounds.
        private static void ApplyFlareLight(FlareEntry flare)
        {
            if (!flare.HasLight)
                return;

            ParticleSystem.LightsModule lights = flare.Lights;
            float now = Time.time;
            if (now - _lastLitFlareTime < MinLitFlareIntervalSeconds)
            {
                lights.enabled = false;
                return;
            }

            _lastLitFlareTime = now;
            lights.enabled = true;
            lights.intensityMultiplier = _templateLightIntensity;
        }

        // Drops entries whose instance died (destroyed with a drone visual's muzzle, or a scene
        // unload), then fills the pool to PoolSize and reuses entries round-robin, so the oldest
        // flare is replayed in place.
        private static FlareEntry RentFlare(GameObject template)
        {
            for (int i = Pool.Count - 1; i >= 0; i--)
            {
                if (Pool[i].Instance == null)
                    Pool.RemoveAt(i);
            }

            if (Pool.Count < PoolSize)
            {
                FlareEntry created = CreateFlare(template);
                Pool.Add(created);
                return created;
            }

            if (_nextEntry >= Pool.Count)
                _nextEntry = 0;
            return Pool[_nextEntry++];
        }

        private static FlareEntry CreateFlare(GameObject template)
        {
            GameObject instance = Object.Instantiate(template);
            // The template is HideAndDontSave and Instantiate copies hideFlags; a live flare must be
            // an ordinary scene object so a scene load or a destroyed parent removes it.
            instance.hideFlags = HideFlags.None;
            instance.name = "Y4NGZ_CourierDroneMuzzleFlare";

            var entry = new FlareEntry
            {
                Instance = instance,
                Systems = instance.GetComponentsInChildren<ParticleSystem>(true),
                BaseScale = instance.transform.localScale,
            };

            ParticleSystem root = instance.GetComponent<ParticleSystem>();
            if (root != null)
            {
                entry.Lights = root.lights;
                entry.HasLight = entry.Lights.light != null;
            }

            return entry;
        }

        private static GameObject ResolveTemplate()
        {
            if (_template != null)
                return _template;
            if (_templateLookupFailed)
                return null;

            // No StartOfRound yet: not a verdict on the game's assets, so try again next shot.
            if (StartOfRound.Instance == null)
                return null;

            try
            {
                _template = BuildTemplate();
            }
            catch (System.Exception ex)
            {
                _template = null;
                LogUnresolved("building the template threw: " + ex.Message);
            }

            if (_template == null)
                _templateLookupFailed = true;
            return _template;
        }

        private static GameObject BuildTemplate()
        {
            ShotgunItem shotgun = FindVanillaShotgunPrefab();
            ParticleSystem pelletRoot = shotgun != null ? shotgun.gunShootParticle : null;
            if (pelletRoot == null)
            {
                LogUnresolved(shotgun == null
                    ? "no vanilla shotgun prefab resolved"
                    : "the vanilla shotgun has no gunShootParticle");
                return null;
            }

            ParticleSystem flare = FindVanillaFlare(pelletRoot);
            if (flare == null)
            {
                LogUnresolved($"'{pelletRoot.name}' has no child particle system that renders");
                return null;
            }

            // A private clone: nothing ever touches the vanilla prefab. An unparented Instantiate of
            // a prefab child can bake the parent chain's scale; the flare reads only its own.
            GameObject template = Object.Instantiate(flare.gameObject);
            template.transform.localPosition = Vector3.zero;
            template.transform.localRotation = Quaternion.identity;
            template.transform.localScale = flare.transform.localScale;

            _templateStartSizeMax = ReadStartSizeMax(flare);
            _templateLightIntensity = flare.lights.intensityMultiplier;

            ParticleSystemRenderer flareRenderer = template.GetComponent<ParticleSystemRenderer>();
            if (flareRenderer != null)
                flareRenderer.maxParticleSize = MaxParticleSize;

            template.SetActive(false);
            template.name = "Y4NGZ_CourierDroneFlare_Template";
            Object.DontDestroyOnLoad(template);
            template.hideFlags = HideFlags.HideAndDontSave;
            return template;
        }

        // The flare's largest authored start size (metres at unit scale); constant curves read their
        // max, a curve mode reads its multiplier.
        private static float ReadStartSizeMax(ParticleSystem flare)
        {
            ParticleSystem.MinMaxCurve startSize = flare.main.startSize;
            float max;
            switch (startSize.mode)
            {
                case ParticleSystemCurveMode.Constant:
                    max = startSize.constant;
                    break;
                case ParticleSystemCurveMode.TwoConstants:
                    max = startSize.constantMax;
                    break;
                default:
                    max = startSize.curveMultiplier;
                    break;
            }

            return max > 0f ? max : 1f;
        }

        // The flare by name; failing that, the first child system that actually draws (the pellet
        // root's render mode is None).
        private static ParticleSystem FindVanillaFlare(ParticleSystem pelletRoot)
        {
            ParticleSystem[] systems = pelletRoot.GetComponentsInChildren<ParticleSystem>(true);
            ParticleSystem fallback = null;
            for (int i = 0; i < systems.Length; i++)
            {
                ParticleSystem candidate = systems[i];
                if (candidate == null || candidate == pelletRoot)
                    continue;

                if (candidate.name == VanillaFlareChildName)
                    return candidate;

                if (fallback == null)
                {
                    ParticleSystemRenderer renderer = candidate.GetComponent<ParticleSystemRenderer>();
                    if (renderer != null && renderer.renderMode != ParticleSystemRenderMode.None)
                        fallback = candidate;
                }
            }

            return fallback;
        }

        private static ShotgunItem FindVanillaShotgunPrefab()
        {
            StartOfRound round = StartOfRound.Instance;
            List<Item> items = round != null && round.allItemsList != null ? round.allItemsList.itemsList : null;
            if (items != null)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    GameObject prefab = items[i] != null ? items[i].spawnPrefab : null;
                    ShotgunItem shotgun = prefab != null ? prefab.GetComponent<ShotgunItem>() : null;
                    if (shotgun != null)
                        return shotgun;
                }
            }

            ShotgunItem[] loaded = Resources.FindObjectsOfTypeAll<ShotgunItem>();
            for (int i = 0; i < loaded.Length; i++)
            {
                if (loaded[i] != null && !loaded[i].gameObject.scene.IsValid())
                    return loaded[i];
            }

            return null;
        }

        private static void LogUnresolved(string reason)
        {
            if (_loggedUnresolved)
                return;
            _loggedUnresolved = true;
            Plugin.Log?.LogWarning($"{LogPrefix} vanilla flare unavailable ({reason}); the drone gun fires without a flash.");
        }
    }
}
