using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using GameNetcodeStuff;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.Networking;
using DroneFireLookRules = Y4NGZUpgrades.Patches.CourierDronePatch.DroneFireLookRules;

namespace Y4NGZUpgrades.Effects
{
    internal static class CourierDroneRuntimeAssets
    {
        private const string BundleName = "y4ngz-steampunkdrone.lethalbundle";
        private const string AudioAssetFolderName = "CourierDrone";
        private const string PropellerLoopFileName = "PropellerLoop.mp3";
        private const string WakeupFileName = "WakeupRobot.mp3";
        private const string SendToEntranceFileName = "CommandSendToEntrance.mp3";
        private const string RecallFileName = "CommandRecall.mp3";
        private const string MagnetPickupFileName = "MagnetPickupLoop.mp3";
        private const float TargetLargestDimension = 0.78f;
        private const float PropellerVolume = 0.34f;
        private const float CommandVolume = 0.78f;
        private const float WakeupVolume = 0.82f;
        private const float MagnetVolume = 0.54f;
        private const float ImpactVolume = 0.72f;
        private const float FallbackImpactPitch = 0.6f;
        internal const string DroneHitboxName = "Y4NGZ_CourierDrone_Hitbox";
        // #782: MapRadar. The Y4NGZCompany #1840 layer audit chose it: its collision-matrix row excludes
        // Player, Enemies and PlayerRagdoll, and every vanilla query whose mask includes it passes
        // QueryTriggerInteraction.Ignore, so the trigger is seen only by queries that ask for triggers.
        private const int DroneHitboxLayer = 14;
        private const float DroneHitboxMinRadius = 0.3f;
        private const float DroneHitboxMaxRadius = 0.5f;

        private static readonly List<CourierDroneAudioController> ActiveAudioControllers = new List<CourierDroneAudioController>();
        private static readonly List<ParticleSystem> CompanionParticleBuffer = new List<ParticleSystem>();
        private static AssetBundle _bundle;
        private static GameObject _prefab;
        private static bool _loadAttempted;
        private static bool _loggedPrefab;
        private static bool _audioLoadStarted;
        private static AudioClip _propellerLoopClip;
        private static AudioClip _wakeupClip;
        private static AudioClip _sendToEntranceClip;
        private static AudioClip _recallClip;
        private static AudioClip _magnetPickupClip;
        private static AudioClip _impactClip;
        private static Material _dissolveMaterial;
        private static bool _dissolveMaterialLoadAttempted;
        private static bool _impactClipLoadAttempted;
        private static bool _loggedMissingBarrelParent;
        private static AudioMixerGroup _worldMixerGroup;
        private static readonly Dictionary<string, GameObject> CompanionPrefabs = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);

        internal static GameObject InstantiateDroneVisual(Vector3 position, Quaternion rotation)
        {
            GameObject prefab = LoadDronePrefab();
            if (prefab == null)
                return null;

            GameObject drone = UnityEngine.Object.Instantiate(prefab, position, rotation);
            drone.name = "Y4NGZ_SteampunkDrone";
            drone.SetActive(true);
            ForceLiveBodyRenderable(drone);
            StripColliders(drone);
            NormalizeSize(drone);
            EnsureBarrelSockets(drone);
            EnsureDroneHitbox(drone);
            EnsureSteampunkController(drone);
            EnsureDroneAudio(drone);
            TryFixMixerGroups(drone);
            LogSpawnDiagnostics(drone);
            return drone;
        }

        /// <summary>
        /// F-DRONE-11: the drone's AudioSources never had an outputAudioMixerGroup, so drone SFX
        /// bypassed the game mixer entirely - they ignored the player's SFX slider and were never
        /// occluded or ducked like vanilla sounds. Called after EnsureDroneAudio so the three runtime
        /// sources already exist on the object DawnLib walks.
        /// </summary>
        private static void TryFixMixerGroups(GameObject drone)
        {
            if (drone == null)
                return;

            try
            {
                DawnLibCompat.FixMixerGroups(drone);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"Courier Drone mixer group fixup skipped: {ex.Message}");
            }
        }

        /// <summary>
        /// Direct fallback for <see cref="TryFixMixerGroups"/>: borrows the group vanilla already
        /// routes a player's world audio through, so the drone obeys the same volume and routing
        /// even when DawnLib's walk misses a source added at runtime.
        /// </summary>
        private static AudioMixerGroup ResolveWorldMixerGroup()
        {
            if (_worldMixerGroup != null)
                return _worldMixerGroup;

            PlayerControllerB[] players = StartOfRound.Instance != null ? StartOfRound.Instance.allPlayerScripts : null;
            if (players == null)
                return null;

            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                AudioSource source = player != null ? player.movementAudio : null;
                if (source != null && source.outputAudioMixerGroup != null)
                {
                    _worldMixerGroup = source.outputAudioMixerGroup;
                    return _worldMixerGroup;
                }
            }

            return null;
        }

        internal static SteampunkDroneController EnsureSteampunkController(GameObject drone)
        {
            if (drone == null)
                return null;

            SteampunkDroneController controller = drone.GetComponentInChildren<SteampunkDroneController>(includeInactive: true);
            if (controller == null)
            {
                Animator animator = drone.GetComponentInChildren<Animator>(includeInactive: true);
                GameObject host = animator != null ? animator.gameObject : drone;
                controller = host.AddComponent<SteampunkDroneController>();
            }

            controller.Initialize(drone);
            return controller;
        }

        internal static void PlayLiftOff(GameObject drone)
        {
            SteampunkDroneController controller = EnsureSteampunkController(drone);
            if (controller != null)
                controller.PlayLiftOff();
        }

        internal static void PlayLand(GameObject drone)
        {
            SteampunkDroneController controller = EnsureSteampunkController(drone);
            if (controller != null)
                controller.PlayLand();
        }

        internal static void PlayMaterializeIn(GameObject drone)
        {
            SteampunkDroneController controller = EnsureSteampunkController(drone);
            if (controller != null)
                controller.PlayMaterializeIn();
        }

        internal static float PlayDematerializeOut(GameObject drone)
        {
            SteampunkDroneController controller = EnsureSteampunkController(drone);
            return controller != null ? controller.PlayDematerializeOut() : 0f;
        }

        internal static void PlayHitReaction(GameObject drone, bool largeHit, Vector3 joltDirection, float joltDistance, float joltSeconds)
        {
            SteampunkDroneController controller = EnsureSteampunkController(drone);
            if (controller != null)
            {
                controller.PlayHurt(largeHit);
                controller.PlayHitJolt(joltDirection, joltDistance, joltSeconds);
            }

            CourierDroneAudioController audio = GetAudioController(drone);
            if (audio != null)
                audio.PlayImpact();
        }

        internal static void PlayFireAttack(GameObject drone)
        {
            SteampunkDroneController controller = EnsureSteampunkController(drone);
            if (controller != null)
                controller.PlayFireAttack();
        }

        internal static void PlayGunKick(GameObject drone)
        {
            SteampunkDroneController controller = EnsureSteampunkController(drone);
            if (controller != null)
                controller.PlayGunKick();
        }

        internal static bool PlayDeath(GameObject drone)
        {
            SteampunkDroneController controller = EnsureSteampunkController(drone);
            if (controller == null)
                return false;

            controller.PlayDeath();
            return controller.HasAnimator;
        }

        internal static void SetFlashlight(GameObject drone, bool enabled)
        {
            SteampunkDroneController controller = EnsureSteampunkController(drone);
            if (controller != null)
                controller.SetFlashlight(enabled);
        }

        // Also hands back the controller, so the caller caches it with the anchor (CarryLiftOffset) and never looks it up per frame.
        internal static Transform FindCarryAnchor(GameObject drone, out SteampunkDroneController controller)
        {
            controller = EnsureSteampunkController(drone);
            return controller != null ? controller.CarryAnchor : null;
        }

        // #806: the gun fires from Y4NGZ_GunBarrelTip (EnsureBarrelSockets puts it on the barrel mouth, under the
        // Animator-driven body), else the bundle's rest-pose root child Y4NGZ_GrenadeMuzzle. Null when it has neither.
        internal static Transform FindGunMuzzle(GameObject drone)
        {
            if (drone == null)
                return null;

            Transform root = drone.transform;
            Transform muzzle = null;
            string socketName = DroneFireLookRules.ResolveGunSocketName(name => (muzzle = FindNamedTransform(root, name)) != null);
            return socketName != null ? muzzle : null;
        }

        // #782: the flame bursts from Y4NGZ_FlameMuzzle (the gun-barrel tip in the rebuilt bundle; #806 EnsureBarrelSockets
        // moves it onto the barrel under the body), else the older bundle's Y4NGZ_GrenadeMuzzle, else the drone root
        // (socketName "root"). Null only for a null drone.
        internal static Transform FindFlameMuzzle(GameObject drone, out string socketName)
        {
            socketName = "none";
            if (drone == null)
                return null;

            Transform socket = FindNamedTransform(drone.transform, "Y4NGZ_FlameMuzzle");
            if (socket != null)
            {
                socketName = "Y4NGZ_FlameMuzzle";
                return socket;
            }

            socket = FindNamedTransform(drone.transform, "Y4NGZ_GrenadeMuzzle");
            if (socket != null)
            {
                socketName = "Y4NGZ_GrenadeMuzzle";
                return socket;
            }

            socketName = "root";
            return drone.transform;
        }

        internal static GameObject InstantiateCompanionPrefab(string assetName, Vector3 position, Quaternion rotation)
        {
            GameObject prefab = LoadCompanionPrefab(assetName);
            return prefab != null ? UnityEngine.Object.Instantiate(prefab, position, rotation) : null;
        }

        // #782: the instance follows parent at local zero / identity; its scale is compensated to a world scale of 1 with Hierarchy scaling so it keeps its authored size
        // (Local scaling under the ~0.17-scaled drone made the pilot view lose the burst and put the Point Light at 0.16 m instead of 0.96 m).
        internal static GameObject InstantiateCompanionPrefab(string assetName, Transform parent)
        {
            GameObject prefab = LoadCompanionPrefab(assetName);
            if (prefab == null)
                return null;

            GameObject instance = UnityEngine.Object.Instantiate(prefab, parent, false);
            instance.transform.localPosition = Vector3.zero;
            instance.transform.localRotation = Quaternion.identity;

            Vector3 lossy = parent.lossyScale;
            instance.transform.localScale = new Vector3(
                Mathf.Abs(lossy.x) < 1e-4f ? 1f : 1f / lossy.x,
                Mathf.Abs(lossy.y) < 1e-4f ? 1f : 1f / lossy.y,
                Mathf.Abs(lossy.z) < 1e-4f ? 1f : 1f / lossy.z);

            instance.GetComponentsInChildren(true, CompanionParticleBuffer);
            for (int i = 0; i < CompanionParticleBuffer.Count; i++)
            {
                ParticleSystem.MainModule main = CompanionParticleBuffer[i].main;
                main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            }

            CompanionParticleBuffer.Clear();
            return instance;
        }

        internal static Material LoadDissolveMaterial()
        {
            if (_dissolveMaterialLoadAttempted)
                return _dissolveMaterial;

            _dissolveMaterialLoadAttempted = true;
            EnsureBundleLoaded();
            if (_bundle == null)
                return null;

            string[] directNames =
            {
                "M_SteampunkDroneDissolve",
                "assets/y4ngz/steampunkdrone/materials/m_steampunkdronedissolve.mat",
                "m_steampunkdronedissolve",
            };

            for (int i = 0; i < directNames.Length; i++)
            {
                Material material = _bundle.LoadAsset<Material>(directNames[i]);
                if (IsDissolveMaterial(material))
                {
                    _dissolveMaterial = material;
                    return _dissolveMaterial;
                }
            }

            string[] assetNames = _bundle.GetAllAssetNames();
            for (int i = 0; i < assetNames.Length; i++)
            {
                string normalized = assetNames[i].Replace('\\', '/');
                if (normalized.IndexOf("dissolve", StringComparison.OrdinalIgnoreCase) < 0
                    || !normalized.EndsWith(".mat", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                Material material = _bundle.LoadAsset<Material>(assetNames[i]);
                if (IsDissolveMaterial(material))
                {
                    _dissolveMaterial = material;
                    return _dissolveMaterial;
                }
            }

            return null;
        }

        internal static void EnsureDroneAudio(GameObject drone)
        {
            if (drone == null)
                return;

            CourierDroneAudioController audio = drone.GetComponent<CourierDroneAudioController>();
            if (audio == null)
                audio = drone.AddComponent<CourierDroneAudioController>();
            audio.Initialize();
        }

        internal static void PlayWakeupSound(GameObject drone)
        {
            CourierDroneAudioController audio = GetAudioController(drone);
            if (audio != null)
                audio.PlayWakeup();
        }

        internal static void PlaySendToEntranceSound(GameObject drone)
        {
            CourierDroneAudioController audio = GetAudioController(drone);
            if (audio != null)
                audio.PlaySendToEntrance();
        }

        internal static void PlayRecallSound(GameObject drone)
        {
            CourierDroneAudioController audio = GetAudioController(drone);
            if (audio != null)
                audio.PlayRecall();
        }

        internal static void StartMagnetSound(GameObject drone)
        {
            CourierDroneAudioController audio = GetAudioController(drone);
            if (audio != null)
                audio.StartMagnetLoop();
        }

        internal static void StopMagnetSound(GameObject drone)
        {
            CourierDroneAudioController audio = drone != null ? drone.GetComponent<CourierDroneAudioController>() : null;
            if (audio != null)
                audio.StopMagnetLoop();
        }

        /// <summary>
        /// F-DRONE-12: silences the wreck. Deliberately does NOT go through EnsureDroneAudio - the
        /// drone is being torn down, so adding an audio controller back onto it would be wrong.
        /// </summary>
        internal static void StopPropellerSound(GameObject drone)
        {
            CourierDroneAudioController audio = drone != null ? drone.GetComponent<CourierDroneAudioController>() : null;
            if (audio != null)
                audio.StopPropellerLoop();
        }

        private static CourierDroneAudioController GetAudioController(GameObject drone)
        {
            if (drone == null)
                return null;

            EnsureDroneAudio(drone);
            return drone.GetComponent<CourierDroneAudioController>();
        }

        private static GameObject LoadDronePrefab()
        {
            if (_prefab != null)
                return _prefab;

            EnsureBundleLoaded();
            if (_bundle == null)
                return null;

            _prefab = TryLoadNamedPrefab("Y4NGZ_SteampunkDrone")
                ?? TryLoadNamedPrefab("Y4NGZ_CourierDrone")
                ?? TryLoadNamedPrefab("HoveringDrone")
                ?? TryLoadNamedPrefab("Hovering drone")
                ?? FindFirstRenderablePrefab();

            if (_prefab == null)
                Plugin.Log?.LogWarning($"Courier Drone bundle '{BundleName}' did not contain a renderable prefab.");
            else if (!_loggedPrefab)
            {
                _loggedPrefab = true;
                int rendererCount = _prefab.GetComponentsInChildren<Renderer>(includeInactive: true).Length;
                Plugin.Log?.LogInfo($"Courier Drone visual loaded from '{BundleName}': {_prefab.name} ({rendererCount} renderer(s)).");
            }

            return _prefab;
        }

        private static GameObject TryLoadNamedPrefab(string assetName)
        {
            if (_bundle == null || string.IsNullOrWhiteSpace(assetName))
                return null;

            GameObject prefab = _bundle.LoadAsset<GameObject>(assetName);
            if (HasRenderer(prefab))
                return prefab;

            foreach (string path in _bundle.GetAllAssetNames())
            {
                if (!string.Equals(Path.GetFileNameWithoutExtension(path), assetName, StringComparison.OrdinalIgnoreCase))
                    continue;

                prefab = _bundle.LoadAsset<GameObject>(path);
                if (HasRenderer(prefab))
                    return prefab;
            }

            return null;
        }

        private static GameObject LoadCompanionPrefab(string assetName)
        {
            if (string.IsNullOrWhiteSpace(assetName))
                return null;
            if (CompanionPrefabs.TryGetValue(assetName, out GameObject cached))
                return cached;

            EnsureBundleLoaded();
            if (_bundle == null)
                return null;

            GameObject prefab = _bundle.LoadAsset<GameObject>(assetName);
            if (prefab == null)
            {
                foreach (string path in _bundle.GetAllAssetNames())
                {
                    if (!string.Equals(Path.GetFileNameWithoutExtension(path), assetName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    prefab = _bundle.LoadAsset<GameObject>(path);
                    if (prefab != null)
                        break;
                }
            }

            // F-DRONE-16: cache the miss as well. A missing asset used to return null silently AND
            // rescan GetAllAssetNames on every single call, so an absent effect prefab played as
            // nothing with no hint in the log. Caching null both stops the rescan and makes the
            // warning fire exactly once per asset name.
            CompanionPrefabs[assetName] = prefab;
            if (prefab == null)
            {
                Plugin.Log?.LogWarning(
                    $"Courier Drone companion prefab '{assetName}' is missing from bundle '{BundleName}'; that effect is skipped.");
            }

            return prefab;
        }

        private static Transform FindNamedTransform(Transform root, string exactName)
        {
            if (root == null || string.IsNullOrWhiteSpace(exactName))
                return null;

            Transform[] transforms = root.GetComponentsInChildren<Transform>(includeInactive: true);
            for (int i = 0; i < transforms.Length; i++)
            {
                Transform transform = transforms[i];
                if (transform != null && string.Equals(transform.name, exactName, StringComparison.OrdinalIgnoreCase))
                    return transform;
            }

            return null;
        }

        private static GameObject FindFirstRenderablePrefab()
        {
            if (_bundle == null)
                return null;

            GameObject[] prefabs = _bundle.LoadAllAssets<GameObject>();
            for (int i = 0; i < prefabs.Length; i++)
            {
                if (HasRenderer(prefabs[i]))
                    return prefabs[i];
            }

            return null;
        }

        private static bool HasRenderer(GameObject prefab)
        {
            return prefab != null && prefab.GetComponentInChildren<Renderer>(includeInactive: true) != null;
        }

        private static bool IsDissolveMaterial(Material material)
        {
            return material != null
                && material.shader != null
                && material.shader.name.IndexOf("Dissolve", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void EnsureBundleLoaded()
        {
            if (_loadAttempted)
                return;

            _loadAttempted = true;

            foreach (AssetBundle loaded in AssetBundle.GetAllLoadedAssetBundles())
            {
                // LoadAsset on a streamed scene bundle throws (BetterArmory-public #1), and after a
                // lobby cycle LethalLevelLoader keeps moon scene bundles in this list.
                if (loaded == null || loaded.isStreamedSceneAssetBundle)
                    continue;

                GameObject probe;
                try
                {
                    probe = loaded.LoadAsset<GameObject>("Y4NGZ_SteampunkDrone")
                        ?? loaded.LoadAsset<GameObject>("Y4NGZ_CourierDrone");
                }
                catch (System.Exception)
                {
                    // Foreign bundle in an unknown state — a probe miss, not an error.
                    continue;
                }

                if (HasRenderer(probe))
                {
                    _bundle = loaded;
                    return;
                }
            }

            string dllDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string bundlePath = Path.Combine(dllDir ?? "", BundleName);
            if (!File.Exists(bundlePath))
            {
                Plugin.Log?.LogWarning($"Courier Drone bundle not found at {bundlePath}. Falling back to placeholder visual.");
                return;
            }

            _bundle = AssetBundle.LoadFromFile(bundlePath);
            if (_bundle == null)
                Plugin.Log?.LogWarning($"Failed to load Courier Drone bundle at {bundlePath}. Falling back to placeholder visual.");
        }

        private static void StripColliders(GameObject drone)
        {
            Collider[] colliders = drone.GetComponentsInChildren<Collider>(includeInactive: true);
            for (int i = 0; i < colliders.Length; i++)
            {
                Collider collider = colliders[i];
                if (collider == null || SteampunkDroneController.IsBrokenPieceTransform(collider.transform))
                    continue;

                UnityEngine.Object.Destroy(collider);
            }
        }

        private static void ForceLiveBodyRenderable(GameObject drone)
        {
            Renderer[] renderers = drone.GetComponentsInChildren<Renderer>(includeInactive: true);
            Shader fallbackShader = Shader.Find("Standard") ?? Shader.Find("Sprites/Default");
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (!IsLiveBodyRenderer(renderer))
                    continue;

                ActivatePathToRoot(renderer.transform, drone.transform);
                renderer.gameObject.SetActive(true);
                renderer.enabled = true;

                Material[] materials = renderer.materials;
                for (int j = 0; j < materials.Length; j++)
                {
                    Material material = materials[j];
                    if (material == null)
                        continue;

                    if (fallbackShader != null && (material.shader == null || !material.shader.isSupported))
                    {
                        material.shader = fallbackShader;
                        material.color = new Color(0.55f, 0.95f, 1f, 1f);
                    }
                }
            }

            Animator animator = drone.GetComponentInChildren<Animator>(includeInactive: true);
            if (animator != null && !SteampunkDroneController.IsBrokenPieceTransform(animator.transform))
                ActivatePathToRoot(animator.transform, drone.transform);
        }

        private static void NormalizeSize(GameObject drone)
        {
            Renderer[] renderers = drone.GetComponentsInChildren<Renderer>(includeInactive: true);
            if (!TryCalculateLiveBodyBounds(renderers, out Bounds bounds, out _))
                return;

            float largest = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z));
            if (largest <= 0.001f || float.IsNaN(largest) || float.IsInfinity(largest))
                return;

            float scale = TargetLargestDimension / largest;
            if (scale <= 0.001f || float.IsNaN(scale) || float.IsInfinity(scale))
                return;

            drone.transform.localScale *= scale;
        }

        /// <summary>
        /// #806: Y4NGZ_GrenadeMuzzle and Y4NGZ_FlameMuzzle are root children at the rest pose, but every clip
        /// lifts BodyContainer ~1.1 m, so shots and flames started far below the visible barrel.
        /// BodyContainer/GrenadeSpawnPoint rides the body on the bore axis: the gun tip is created under it and
        /// the flame socket moved under it. Idempotent. Without GrenadeSpawnPoint nothing changes.
        /// </summary>
        private static void EnsureBarrelSockets(GameObject drone)
        {
            if (drone == null)
                return;

            Transform root = drone.transform;
            Transform body = FindNamedTransform(root, DroneFireLookRules.BodyContainerName);
            Transform barrel = (body != null ? FindNamedTransform(body, DroneFireLookRules.BarrelParentName) : null)
                ?? FindNamedTransform(root, DroneFireLookRules.BarrelParentName);
            if (barrel == null || SteampunkDroneController.IsBrokenPieceTransform(barrel))
            {
                if (!_loggedMissingBarrelParent)
                {
                    _loggedMissingBarrelParent = true;
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZ.Drone] {DroneFireLookRules.BarrelParentName} missing from the drone visual; the gun and flame keep the bundle's root-child sockets.");
                }

                return;
            }

            Transform tip = barrel.Find(DroneFireLookRules.GunBarrelTipName);
            if (tip == null)
            {
                tip = new GameObject(DroneFireLookRules.GunBarrelTipName).transform;
                tip.SetParent(barrel, worldPositionStays: false);
            }

            SetBarrelSocketPose(tip, DroneFireLookRules.GunBarrelTipForward);

            Transform flame = FindNamedTransform(root, DroneFireLookRules.FlameMuzzleName);
            if (flame != null)
            {
                if (flame.parent != barrel)
                    flame.SetParent(barrel, worldPositionStays: false);
                SetBarrelSocketPose(flame, DroneFireLookRules.FlameMuzzleForward);
            }
        }

        private static void SetBarrelSocketPose(Transform socket, float forward)
        {
            socket.localPosition = new Vector3(0f, 0f, forward);
            socket.localRotation = Quaternion.identity;
            socket.localScale = Vector3.one;
        }

        /// <summary>
        /// #782: the trigger Blacksite soldiers (Y4NGZCompany) see and shoot. Idempotent: finds or creates
        /// the child, re-enables it and fits it to the live body (bounds centre, world radius half the
        /// largest dimension, 0.3 to 0.5 m). Runs after StripColliders, which destroys only the colliders
        /// it enumerated, so this one survives. No Rigidbody (layer audit decision).
        /// #806: the Animator lifts BodyContainer ~1.1 m in flight, so a root child sat below the flying
        /// body. The hitbox is placed at the bounds centre of the renderers under BodyContainer (all of
        /// them without one) and lives under it (else under the root), so it rides the animated body from
        /// whatever pose this runs at.
        /// </summary>
        internal static void EnsureDroneHitbox(GameObject visual)
        {
            if (visual == null)
                return;

            Transform root = visual.transform;
            Transform parent = ResolveDroneHitboxParent(root);
            Transform hitbox = parent.Find(DroneHitboxName);
            bool created = hitbox == null;
            if (created)
            {
                hitbox = new GameObject(DroneHitboxName).transform;
                hitbox.SetParent(root, worldPositionStays: false);
            }

            GameObject hitboxObject = hitbox.gameObject;
            hitboxObject.layer = DroneHitboxLayer;
            if (!hitboxObject.activeSelf)
                hitboxObject.SetActive(true);

            float worldRadius = Mathf.Clamp(0.5f * TargetLargestDimension, DroneHitboxMinRadius, DroneHitboxMaxRadius);
            Renderer[] renderers = parent.GetComponentsInChildren<Renderer>(includeInactive: true);
            bool hasBounds = TryCalculateLiveBodyBounds(renderers, out Bounds bounds, out _);
            if (hasBounds)
            {
                hitbox.position = bounds.center;
                float largest = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z));
                if (largest > 0f && !float.IsInfinity(largest))
                    worldRadius = Mathf.Clamp(0.5f * largest, DroneHitboxMinRadius, DroneHitboxMaxRadius);
            }

            if (hitbox.parent != parent)
                hitbox.SetParent(parent, worldPositionStays: true);
            if (!hasBounds)
                hitbox.localPosition = Vector3.zero;

            SphereCollider sphere = hitboxObject.GetComponent<SphereCollider>();
            if (sphere == null)
                sphere = hitboxObject.AddComponent<SphereCollider>();

            Vector3 lossyScale = hitbox.lossyScale;
            float scale = Mathf.Max(Mathf.Abs(lossyScale.x), Mathf.Max(Mathf.Abs(lossyScale.y), Mathf.Abs(lossyScale.z)));
            sphere.isTrigger = true;
            sphere.center = Vector3.zero;
            sphere.radius = scale > 0.0001f ? worldRadius / scale : worldRadius;
            sphere.enabled = true;
            if (created)
            {
                Plugin.Log?.LogInfo(
                    $"[Y4NGZ.Drone] hitbox parent={parent.name} local={FormatVector(hitbox.localPosition)} worldRadius={worldRadius:0.###}");
            }

            Plugin.Log?.LogDebug(
                $"[Y4NGZ.Drone] hitbox: centreMinusPivot={FormatVector(hitbox.position - root.position)} worldRadius={worldRadius:0.###}");
        }

        /// <summary>
        /// The hitbox of <paramref name="visual"/> (under its BodyContainer, else a root child), or null.
        /// Searches the hierarchy: callers cache it.
        /// </summary>
        internal static Transform FindDroneHitbox(GameObject visual)
        {
            return visual != null ? ResolveDroneHitboxParent(visual.transform).Find(DroneHitboxName) : null;
        }

        // #806: the one hitbox parent lookup EnsureDroneHitbox and FindDroneHitbox share.
        private static Transform ResolveDroneHitboxParent(Transform root)
        {
            Transform body = SteampunkDroneController.FindLiveBodyContainer(root);
            return body != null ? body : root;
        }

        /// <summary>#782: the dying drone's wreck lingers for its explode animation and must not be hittable.</summary>
        internal static void DisableDroneHitbox(GameObject visual)
        {
            Transform hitbox = FindDroneHitbox(visual);
            SphereCollider sphere = hitbox != null ? hitbox.GetComponent<SphereCollider>() : null;
            if (sphere != null)
                sphere.enabled = false;
        }

        private static bool TryCalculateLiveBodyBounds(Renderer[] renderers, out Bounds bounds, out int activeCount)
        {
            bounds = new Bounds(Vector3.zero, Vector3.zero);
            activeCount = 0;
            if (renderers == null)
                return false;

            bool hasBounds = false;
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (!IsLiveBodyRenderer(renderer) || !renderer.gameObject.activeInHierarchy || !renderer.enabled)
                    continue;

                if (!hasBounds)
                {
                    bounds = renderer.bounds;
                    hasBounds = true;
                }
                else
                {
                    bounds.Encapsulate(renderer.bounds);
                }

                activeCount++;
            }

            return hasBounds;
        }

        private static bool IsLiveBodyRenderer(Renderer renderer)
        {
            return renderer != null
                && !SteampunkDroneController.IsBrokenPieceTransform(renderer.transform)
                && !IsFlashlightConeTransform(renderer.transform)
                && !IsEffectRenderer(renderer);
        }

        private static bool IsFlashlightConeTransform(Transform transform)
        {
            Transform current = transform;
            while (current != null)
            {
                string name = current.name ?? string.Empty;
                if (name.IndexOf("Y4NGZ_FlashlightCone", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("FlashlightCone", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("LightCone", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;

                current = current.parent;
            }

            return false;
        }

        private static bool IsEffectRenderer(Renderer renderer)
        {
            string name = renderer != null ? renderer.name ?? string.Empty : string.Empty;
            return renderer is ParticleSystemRenderer
                || renderer is TrailRenderer
                || renderer is LineRenderer
                || name.IndexOf("Trail", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Particle", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Dust", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Smoke", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Explosion", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("FireAttack", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void ActivatePathToRoot(Transform transform, Transform root)
        {
            Transform current = transform;
            while (current != null)
            {
                current.gameObject.SetActive(true);
                if (current == root)
                    break;
                current = current.parent;
            }
        }

        private static void LogSpawnDiagnostics(GameObject drone)
        {
            Renderer[] renderers = drone.GetComponentsInChildren<Renderer>(includeInactive: true);
            bool hasBounds = TryCalculateLiveBodyBounds(renderers, out Bounds bounds, out int activeCount);
            Plugin.Log?.LogInfo(
                $"Courier Drone visual spawned rendererCount={renderers.Length} activeCount={activeCount} finalScale={FormatVector(drone.transform.localScale)} boundsSize={FormatVector(bounds.size)}");

            // Runs after NormalizeSize: world offsets are metres at the final scale, local ones prefab units.
            Transform pivot = drone.transform;
            string boundsOffset = hasBounds
                ? $"world={FormatVector(bounds.center - pivot.position)} local={FormatVector(pivot.InverseTransformPoint(bounds.center))} boundsSize={FormatVector(bounds.size)}"
                : "none";
            Plugin.Log?.LogInfo(
                $"[Y4NGZ.Drone] spawn offsets: boundsCentreMinusPivot {boundsOffset} grenadeMuzzle {FormatMuzzleOffset(pivot, FindNamedTransform(pivot, "Y4NGZ_GrenadeMuzzle"))} flameMuzzle {FormatMuzzleOffset(pivot, FindNamedTransform(pivot, "Y4NGZ_FlameMuzzle"))} gunBarrelTip {FormatMuzzleOffset(pivot, FindNamedTransform(pivot, DroneFireLookRules.GunBarrelTipName))}");
        }

        private static string FormatMuzzleOffset(Transform pivot, Transform muzzle)
        {
            if (muzzle == null)
                return "missing";

            return $"local={FormatVector(pivot.InverseTransformPoint(muzzle.position))} world={FormatVector(muzzle.position - pivot.position)}";
        }

        internal static string FormatVector(Vector3 value)
        {
            return $"({value.x:0.###}, {value.y:0.###}, {value.z:0.###})";
        }

        private static void RegisterAudioController(CourierDroneAudioController controller)
        {
            if (controller == null || ActiveAudioControllers.Contains(controller))
                return;

            ActiveAudioControllers.Add(controller);
        }

        private static void UnregisterAudioController(CourierDroneAudioController controller)
        {
            ActiveAudioControllers.Remove(controller);
        }

        private static AudioClip ResolveImpactClip(out float pitch)
        {
            AudioClip bundleClip = LoadImpactClipFromBundle();
            if (bundleClip != null)
            {
                pitch = 1f;
                return bundleClip;
            }

            pitch = FallbackImpactPitch;
            return _sendToEntranceClip ?? _recallClip ?? _wakeupClip ?? _magnetPickupClip;
        }

        private static AudioClip LoadImpactClipFromBundle()
        {
            if (_impactClipLoadAttempted)
                return _impactClip;

            _impactClipLoadAttempted = true;
            EnsureBundleLoaded();
            if (_bundle == null)
                return null;

            string[] assetNames = _bundle.GetAllAssetNames();
            for (int i = 0; i < assetNames.Length; i++)
            {
                string normalized = assetNames[i].Replace('\\', '/');
                if (!LooksLikeImpactAudio(normalized))
                    continue;

                AudioClip clip = _bundle.LoadAsset<AudioClip>(assetNames[i]);
                if (clip != null)
                {
                    _impactClip = clip;
                    return _impactClip;
                }
            }

            return null;
        }

        private static bool LooksLikeImpactAudio(string assetName)
        {
            if (string.IsNullOrWhiteSpace(assetName))
                return false;

            bool audioFile = assetName.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
                || assetName.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)
                || assetName.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)
                || assetName.EndsWith(".aiff", StringComparison.OrdinalIgnoreCase)
                || assetName.EndsWith(".aif", StringComparison.OrdinalIgnoreCase);
            if (!audioFile)
                return false;

            return assetName.IndexOf("hurt", StringComparison.OrdinalIgnoreCase) >= 0
                || assetName.IndexOf("impact", StringComparison.OrdinalIgnoreCase) >= 0
                || assetName.IndexOf("metal", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void EnsureAudioLoading(MonoBehaviour fallbackHost)
        {
            if (_audioLoadStarted)
                return;

            MonoBehaviour host = Y4NGZPersistentRunner.Host != null
                ? Y4NGZPersistentRunner.Host
                : fallbackHost;
            if (host == null)
                return;

            _audioLoadStarted = true;
            host.StartCoroutine(LoadCourierDroneAudio());
        }

        private static IEnumerator LoadCourierDroneAudio()
        {
            yield return LoadAudioClip(PropellerLoopFileName, "Y4NGZ_CourierDrone_PropellerLoop", clip => _propellerLoopClip = clip);
            NotifyAudioControllers();

            yield return LoadAudioClip(WakeupFileName, "Y4NGZ_CourierDrone_Wakeup", clip => _wakeupClip = clip);
            NotifyAudioControllers();

            yield return LoadAudioClip(SendToEntranceFileName, "Y4NGZ_CourierDrone_SendToEntrance", clip => _sendToEntranceClip = clip);
            NotifyAudioControllers();

            yield return LoadAudioClip(RecallFileName, "Y4NGZ_CourierDrone_Recall", clip => _recallClip = clip);
            NotifyAudioControllers();

            yield return LoadAudioClip(MagnetPickupFileName, "Y4NGZ_CourierDrone_MagnetPickup", clip => _magnetPickupClip = clip);
            NotifyAudioControllers();
        }

        private static IEnumerator LoadAudioClip(string fileName, string clipName, Action<AudioClip> assignClip)
        {
            string path = FindCourierDroneAudioPath(fileName);
            if (string.IsNullOrWhiteSpace(path))
            {
                Plugin.Log?.LogWarning($"Courier Drone audio '{fileName}' was not found under Assets/{AudioAssetFolderName}.");
                yield break;
            }

            using (UnityWebRequest request = UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri, AudioType.MPEG))
            {
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success)
                {
                    Plugin.Log?.LogWarning($"Courier Drone audio '{fileName}' failed to load: {request.error}");
                    yield break;
                }

                AudioClip clip = DownloadHandlerAudioClip.GetContent(request);
                if (clip != null)
                    clip.name = clipName;
                assignClip?.Invoke(clip);
            }
        }

        private static string FindCourierDroneAudioPath(string fileName)
        {
            string assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (string.IsNullOrEmpty(assemblyDir))
                return null;

            string direct = Path.Combine(assemblyDir, "Assets", AudioAssetFolderName, fileName);
            return File.Exists(direct) ? direct : null;
        }

        private static void NotifyAudioControllers()
        {
            for (int i = ActiveAudioControllers.Count - 1; i >= 0; i--)
            {
                CourierDroneAudioController controller = ActiveAudioControllers[i];
                if (controller == null)
                {
                    ActiveAudioControllers.RemoveAt(i);
                    continue;
                }

                controller.RefreshLoadedClips();
            }
        }

        private sealed class CourierDroneAudioController : MonoBehaviour
        {
            private AudioSource _propellerSource;
            private AudioSource _oneShotSource;
            private AudioSource _magnetSource;
            private bool _initialized;
            private bool _pendingWakeup;
            private bool _pendingSendToEntrance;
            private bool _pendingRecall;
            private bool _pendingImpact;
            private bool _magnetRequested;
            private bool _propellerSuppressed;

            internal void Initialize()
            {
                EnsureSources();
                ApplyMixerGroup();
                RegisterAudioController(this);
                EnsureAudioLoading(this);
                RefreshLoadedClips();
            }

            internal void PlayWakeup()
            {
                PlayOrQueue(ref _pendingWakeup, _wakeupClip, WakeupVolume);
            }

            internal void PlaySendToEntrance()
            {
                PlayOrQueue(ref _pendingSendToEntrance, _sendToEntranceClip, CommandVolume);
            }

            internal void PlayRecall()
            {
                PlayOrQueue(ref _pendingRecall, _recallClip, CommandVolume);
            }

            internal void PlayImpact()
            {
                AudioClip clip = ResolveImpactClip(out float pitch);
                PlayOrQueue(ref _pendingImpact, clip, ImpactVolume, pitch);
            }

            internal void StartMagnetLoop()
            {
                EnsureSources();
                _magnetRequested = true;
                EnsureAudioLoading(this);

                if (_magnetPickupClip == null || _magnetSource == null)
                    return;

                _magnetSource.clip = _magnetPickupClip;
                if (!_magnetSource.isPlaying)
                    _magnetSource.Play();
            }

            internal void StopMagnetLoop()
            {
                _magnetRequested = false;
                if (_magnetSource != null)
                    _magnetSource.Stop();
            }

            /// <summary>
            /// F-DRONE-12: the suppression flag matters because RefreshLoadedClips is called back
            /// whenever a clip finishes loading, which would otherwise restart the loop on a wreck
            /// that is waiting out its death animation.
            /// </summary>
            internal void StopPropellerLoop()
            {
                _propellerSuppressed = true;
                if (_propellerSource != null)
                    _propellerSource.Stop();
            }

            internal void RefreshLoadedClips()
            {
                EnsureSources();
                ApplyMixerGroup();

                if (!_propellerSuppressed && _propellerSource != null && _propellerLoopClip != null)
                {
                    _propellerSource.clip = _propellerLoopClip;
                    if (isActiveAndEnabled && !_propellerSource.isPlaying)
                        _propellerSource.Play();
                }

                if (_pendingWakeup && _wakeupClip != null)
                    PlayOrQueue(ref _pendingWakeup, _wakeupClip, WakeupVolume);

                if (_pendingSendToEntrance && _sendToEntranceClip != null)
                    PlayOrQueue(ref _pendingSendToEntrance, _sendToEntranceClip, CommandVolume);

                if (_pendingRecall && _recallClip != null)
                    PlayOrQueue(ref _pendingRecall, _recallClip, CommandVolume);

                if (_pendingImpact)
                {
                    AudioClip impact = ResolveImpactClip(out float pitch);
                    PlayOrQueue(ref _pendingImpact, impact, ImpactVolume, pitch);
                }

                if (_magnetRequested && _magnetPickupClip != null)
                    StartMagnetLoop();
            }

            private void Awake()
            {
                Initialize();
            }

            private void OnEnable()
            {
                Initialize();
            }

            private void OnDisable()
            {
                UnregisterAudioController(this);
                if (_propellerSource != null)
                    _propellerSource.Stop();
                if (_magnetSource != null)
                    _magnetSource.Stop();
            }

            private void OnDestroy()
            {
                UnregisterAudioController(this);
            }

            private void EnsureSources()
            {
                if (_initialized)
                    return;

                _initialized = true;
                _propellerSource = gameObject.AddComponent<AudioSource>();
                ConfigureWorldSource(_propellerSource, PropellerVolume, loop: true, minDistance: 3.5f, maxDistance: 28f);

                _oneShotSource = gameObject.AddComponent<AudioSource>();
                ConfigureWorldSource(_oneShotSource, 1f, loop: false, minDistance: 5f, maxDistance: 34f);

                _magnetSource = gameObject.AddComponent<AudioSource>();
                ConfigureWorldSource(_magnetSource, MagnetVolume, loop: true, minDistance: 3.5f, maxDistance: 22f);
                ApplyMixerGroup();
            }

            /// <summary>
            /// F-DRONE-11: routes the three runtime sources through the game mixer. Re-run from
            /// Initialize/RefreshLoadedClips because StartOfRound - and therefore the group this
            /// borrows - may not exist yet the first time the sources are built.
            /// </summary>
            private void ApplyMixerGroup()
            {
                AudioMixerGroup group = ResolveWorldMixerGroup();
                if (group == null)
                    return;

                if (_propellerSource != null)
                    _propellerSource.outputAudioMixerGroup = group;
                if (_oneShotSource != null)
                    _oneShotSource.outputAudioMixerGroup = group;
                if (_magnetSource != null)
                    _magnetSource.outputAudioMixerGroup = group;
            }

            private static void ConfigureWorldSource(AudioSource source, float volume, bool loop, float minDistance, float maxDistance)
            {
                if (source == null)
                    return;

                source.playOnAwake = false;
                source.loop = loop;
                source.spatialBlend = 1f;
                source.dopplerLevel = 0f;
                source.rolloffMode = AudioRolloffMode.Logarithmic;
                source.minDistance = minDistance;
                source.maxDistance = maxDistance;
                source.volume = volume;
            }

            private void PlayOrQueue(ref bool pending, AudioClip clip, float volume, float pitch = 1f)
            {
                EnsureSources();
                EnsureAudioLoading(this);

                if (clip == null || _oneShotSource == null)
                {
                    pending = true;
                    return;
                }

                pending = false;
                float previousPitch = _oneShotSource.pitch;
                _oneShotSource.pitch = Mathf.Max(0.1f, pitch);
                _oneShotSource.PlayOneShot(clip, volume);
                _oneShotSource.pitch = previousPitch;
            }
        }
    }
}
