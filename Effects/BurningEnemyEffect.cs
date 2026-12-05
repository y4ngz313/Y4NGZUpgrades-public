using System.Collections.Generic;
using GameNetcodeStuff;
using Unity.Netcode;
using UnityEngine;

namespace Y4NGZUpgrades.Effects
{
    internal sealed class BurningEnemyEffect : MonoBehaviour
    {
        private const int BurnHitId = -9401;
        private const bool RigAudioEnabled = true;
        private const float DefaultLightIntensity = 2.2f;
        private const float MinimumVisibleLightIntensity = 4.5f;
        private const float FadeOutSeconds = 1f;
        private const float PanicBlendSeconds = 0.3f;
        private const float BlackEmission = 0.001f;

        private static readonly int EmissiveColorProperty = Shader.PropertyToID("_EmissiveColor");
        private static readonly int EmissionColorProperty = Shader.PropertyToID("_EmissionColor");
        private static readonly int EmissiveExposureWeightProperty = Shader.PropertyToID("_EmissiveExposureWeight");

        // A burn landing during another's fade puts two effects on one renderer; they share the
        // pre-burn snapshot and only the last one out restores it.
        private static readonly BurnGlowLedger<GlowSnapshot> GlowLedger = new BurnGlowLedger<GlowSnapshot>();
        private static readonly BurnEmitterSlot[] SlotBuffer = new BurnEmitterSlot[BurnRigFit.MaxEmitters];
        private static readonly HashSet<BurningEnemyEffect> ActiveEffects = new HashSet<BurningEnemyEffect>();
        private static readonly BundledAudioClips FireAudio = new BundledAudioClips("y4ngz-fire-audio.bundle", "BurnAudio");

        private static Material _particleMaterial;
        private static Material _softParticleMaterial;
        private static bool _particleMaterialSearched;

        private EnemyAI _enemy;
        private ForestGiantAI _giant;
        private string _enemyName;
        private float _endTime;
        private float _nextDamageTick;
        private float _tickInterval;
        private int _damagePerTick;
        private int _sourcePlayerId = -1;
        private bool _stopping;
        private bool _visualsBuilt;
        private bool _nativeTakeover;
        private bool _visualsReleased;
        private bool _audioStopped;
        private float _fadeEndTime;
        private float _panicBlend;
        private float _appliedFlameBlend;
        private float _lightSeed;
        private float _glowSeed;

        private Renderer[] _bodyRenderers;
        private Bounds _body;
        private float _bodyHeight;

        private ParticleSystem[] _particles;
        private Transform[] _flameEmitters;
        private RigFollower[] _followers;
        private Light _light;
        private float _lightBaseIntensity;
        private float _lightBaseRange;
        private float _lightRestScale = 1f;
        private AudioSource _loopAudio;
        private AudioSource _tailAudio;
        private double _tailDeadline;

        private GlowTarget[] _glowTargets;
        private MaterialPropertyBlock _glowBlock;
        private bool _glowReleased;

        internal bool IsStopping => _stopping;

        private static bool DiagnosticsOn => Plugin.BurningDebugLogging != null && Plugin.BurningDebugLogging.Value;

        private void Awake()
        {
            ActiveEffects.Add(this);
        }

        internal static void ClearAll()
        {
            foreach (BurningEnemyEffect effect in ActiveEffects)
            {
                if (effect == null) continue;
                effect.StopOwnedAudio();
                effect.gameObject.SetActive(false);
                Destroy(effect.gameObject);
            }
            ActiveEffects.Clear();
        }

        public void Refresh(EnemyAI enemy, int sourcePlayerId, float duration, int damagePerTick, float tickInterval)
        {
            // A fading effect is never revived: the caller skips it and starts a fresh one.
            if (_stopping) return;

            _enemy = enemy;
            // #701: a weaker refresh (a 0-per-tick drone burst on a 1-per-tick burn) keeps the burn's
            // damage and the source it credits; duration and interval still refresh.
            int newDamagePerTick = Mathf.Max(0, damagePerTick);
            if (!EnemyStatusEffects.ShouldKeepCurrentBurn(_damagePerTick, newDamagePerTick))
            {
                _sourcePlayerId = sourcePlayerId;
                _damagePerTick = newDamagePerTick;
            }
            else if (DiagnosticsOn)
            {
                Plugin.Log?.LogInfo(
                    $"[BurnDebug] refresh '{_enemyName}' kept damagePerTick={_damagePerTick} source={_sourcePlayerId} " +
                    $"over incoming damagePerTick={newDamagePerTick} source={sourcePlayerId}.");
            }

            _tickInterval = Mathf.Max(0.1f, tickInterval);
            _endTime = Mathf.Max(_endTime, Time.time + Mathf.Max(0.1f, duration));

            if (_nextDamageTick <= 0f)
                _nextDamageTick = Time.time + Mathf.Min(_tickInterval, 0.35f);

            EnsureVisuals();
        }

        private void EnsureVisuals()
        {
            if (_visualsBuilt || _enemy == null) return;
            _visualsBuilt = true;

            int lightsBefore = DiagnosticsOn ? FindObjectsOfType<Light>().Length : 0;
            _enemyName = _enemy.gameObject.name;
            _giant = _enemy as ForestGiantAI;
            _lightSeed = Random.value;
            _glowSeed = Random.value;

            CacheRenderers();
            MeasureBody();
            transform.SetParent(_enemy.transform, worldPositionStays: true);
            transform.position = _body.center;
            AcquireGlow();

            string path;
            int emitters = 0;
            int anchored = 0;
            if (IsNativeGiantBurning())
            {
                // Vanilla state 2 already set the giant alight; a second rig and loop would double it.
                _nativeTakeover = true;
                path = "native-giant";
            }
            else
            {
                // The vanilla Forest Giant rig is the intended look. The procedural embers stay as the
                // fallback for sessions where that prefab never becomes reachable; the choice is made
                // once per effect because a burn only lasts a few seconds anyway.
                if (!TryBuildVanillaRig(out path, out emitters, out anchored))
                {
                    BuildProceduralVisuals();
                    path = "procedural";
                    emitters = 1;
                }

                EnsureLoopAudio();
            }

            if (DiagnosticsOn)
            {
                Plugin.Log?.LogInfo(
                    $"[BurnDebug] rig '{_enemyName}' path={path} source={VanillaBurnRigAssets.RigSource ?? "none"} " +
                    $"h={_bodyHeight:0.00} emitters={emitters} anchored={anchored} " +
                    $"scale={BurnRigFit.FlameScale(_bodyHeight, 0f):0.000} lightsBefore={lightsBefore}");
            }
        }

        private bool IsNativeGiantBurning()
        {
            return _giant != null
                   && _giant.burningParticlesContainer != null
                   && _giant.burningParticlesContainer.activeInHierarchy;
        }

        private void BuildProceduralVisuals()
        {
            GameObject flameGo = new GameObject("Y4NGZ_BurningEnemy_Embers");
            flameGo.transform.SetParent(transform, worldPositionStays: false);
            flameGo.transform.localPosition = Vector3.zero;
            flameGo.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);
            ParticleSystem flames = flameGo.AddComponent<ParticleSystem>();
            ConfigureEmbers(flames);

            GameObject smokeGo = new GameObject("Y4NGZ_BurningEnemy_Smoke");
            smokeGo.transform.SetParent(transform, worldPositionStays: false);
            smokeGo.transform.localPosition = Vector3.up * 0.12f;
            ParticleSystem smoke = smokeGo.AddComponent<ParticleSystem>();
            ConfigureSmoke(smoke);
            _particles = new[] { flames, smoke };

            GameObject lightGo = new GameObject("Y4NGZ_BurningEnemy_Light");
            lightGo.transform.SetParent(transform, worldPositionStays: false);
            lightGo.transform.localPosition = Vector3.zero;
            Light light = lightGo.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = new Color(1f, 0.42f, 0.12f);
            light.range = 8.5f;
            light.bounceIntensity = 0.28f;
            AdoptLight(light, ResolveVisibleLightIntensity());
        }

        /// <summary>
        /// Dresses the enemy in a clone of the giant's rig. The rig's flames emit from the giant's
        /// own body mesh, so a clone keeps pointing at the prefab's renderer and never emits on
        /// anyone else: the giant gets its shapes retargeted, everyone else gets sphere emitters
        /// fitted to the body. Returns false whenever the rig is unreachable or has no flame
        /// template, so the caller builds the procedural embers instead.
        /// </summary>
        private bool TryBuildVanillaRig(out string path, out int emitters, out int anchored)
        {
            path = null;
            emitters = 0;
            anchored = 0;
            GameObject rig = VanillaBurnRigAssets.CloneRig(transform);
            if (rig == null)
                return false;

            // Particle systems default to Local scaling, which ignores the transforms sized below.
            ParticleSystem[] particles = rig.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < particles.Length; i++)
            {
                if (particles[i] == null) continue;
                ParticleSystem.MainModule main = particles[i].main;
                main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            }

            Light fireLight = KeepOnlyFireLight(rig);
            if (TryRetargetVanillaLayout(particles, out emitters))
            {
                path = "vanilla-layout";
                Transform root = rig.transform;
                Transform enemyRoot = _enemy.transform;
                root.SetPositionAndRotation(enemyRoot.position, enemyRoot.rotation);
                SetWorldScale(root, enemyRoot.lossyScale);
                if (fireLight != null)
                    AdoptLight(fireLight, fireLight.intensity);
            }
            else if (BuildFittedRig(rig, particles, fireLight, out emitters, out anchored))
            {
                path = "fitted";
            }
            else
            {
                Destroy(rig);
                return false;
            }

            _particles = rig.GetComponentsInChildren<ParticleSystem>(true);
            rig.SetActive(true);
            return true;
        }

        /// <summary>
        /// Only FireLight is a burn light; ParticleLight is authored off and must never reach the
        /// budget, which would switch it on. HDRP's light data requires its Light, so a bare light
        /// holder goes as a whole and anything else keeps a disabled, unregistered Light.
        /// </summary>
        private static Light KeepOnlyFireLight(GameObject rig)
        {
            Light[] lights = rig.GetComponentsInChildren<Light>(true);
            Light fireLight = null;
            for (int i = 0; i < lights.Length; i++)
            {
                Light light = lights[i];
                if (light == null) continue;
                if (fireLight == null && light.gameObject.name == "FireLight")
                {
                    fireLight = light;
                    continue;
                }

                GameObject holder = light.gameObject;
                if (holder != rig && holder.transform.childCount == 0 && holder.GetComponent<ParticleSystem>() == null)
                    DestroyImmediate(holder);
                else
                    light.enabled = false;
            }

            return fireLight;
        }

        /// <summary>
        /// The giant path: when every renderer-shaped system finds a renderer on this enemy with
        /// the same mesh, the authored layout already fits and only the shapes need pointing at it.
        /// </summary>
        private bool TryRetargetVanillaLayout(ParticleSystem[] particles, out int retargeted)
        {
            retargeted = 0;
            Renderer[] targets = new Renderer[particles.Length];
            int rendererShaped = 0;
            for (int i = 0; i < particles.Length; i++)
            {
                if (particles[i] == null) continue;
                ParticleSystem.ShapeModule shape = particles[i].shape;
                if (!shape.enabled || !IsRendererShape(shape.shapeType)) continue;

                rendererShaped++;
                targets[i] = FindShapeTarget(shape);
                if (targets[i] == null)
                    return false;
            }

            // Nothing to retarget means the layout cannot be checked against this body; fit it.
            if (rendererShaped == 0)
                return false;

            for (int i = 0; i < particles.Length; i++)
            {
                if (targets[i] == null) continue;
                ParticleSystem.ShapeModule shape = particles[i].shape;
                if (shape.shapeType == ParticleSystemShapeType.SkinnedMeshRenderer)
                    shape.skinnedMeshRenderer = (SkinnedMeshRenderer)targets[i];
                else
                    shape.meshRenderer = (MeshRenderer)targets[i];

                // Authored as one-shots that vanilla's giant burn outlives; ours last the whole burn.
                ParticleSystem.MainModule main = particles[i].main;
                main.loop = true;
                retargeted++;
            }

            return true;
        }

        private Renderer FindShapeTarget(ParticleSystem.ShapeModule shape)
        {
            bool skinned = shape.shapeType == ParticleSystemShapeType.SkinnedMeshRenderer;
            Mesh mesh;
            if (skinned)
            {
                SkinnedMeshRenderer source = shape.skinnedMeshRenderer;
                mesh = source != null ? source.sharedMesh : null;
            }
            else
            {
                MeshRenderer source = shape.meshRenderer;
                MeshFilter filter = source != null ? source.GetComponent<MeshFilter>() : null;
                mesh = filter != null ? filter.sharedMesh : null;
            }

            if (mesh == null || _bodyRenderers == null)
                return null;

            for (int i = 0; i < _bodyRenderers.Length; i++)
            {
                Renderer renderer = _bodyRenderers[i];
                if (renderer == null) continue;
                if (skinned)
                {
                    if (renderer is SkinnedMeshRenderer skinnedRenderer && skinnedRenderer.sharedMesh == mesh)
                        return skinnedRenderer;
                }
                else if (renderer is MeshRenderer meshRenderer)
                {
                    MeshFilter filter = meshRenderer.GetComponent<MeshFilter>();
                    if (filter != null && filter.sharedMesh == mesh)
                        return meshRenderer;
                }
            }

            return null;
        }

        /// <summary>
        /// Everyone but the giant: the rig's flame template becomes sphere emitters placed over the
        /// body bounds and sized by height, with BrightFlash, one smoke column and FireLight, each
        /// pinned to the nearest bone in range so the fire rides the posed limbs.
        /// </summary>
        private bool BuildFittedRig(GameObject rig, ParticleSystem[] particles, Light fireLight, out int emitters, out int anchored)
        {
            emitters = 0;
            anchored = 0;
            ParticleSystem flameTemplate = FindParticles(particles, "LingeringFire", prefix: false);
            if (flameTemplate == null)
                flameTemplate = FirstMeshShaped(particles);
            if (flameTemplate == null)
                return false;

            ParticleSystem brightFlash = FindParticles(particles, "BrightFlash", prefix: false);
            if (brightFlash == flameTemplate)
                brightFlash = null;
            ParticleSystem smoke = FindParticles(particles, "Smoke", prefix: true);
            if (smoke == flameTemplate || smoke == brightFlash)
                smoke = null;

            // The effect object sits at the body centre; the root keeps world scale 1 so a local
            // scale under it is a world scale.
            Transform root = rig.transform;
            root.localPosition = Vector3.zero;
            root.localRotation = Quaternion.identity;
            SetWorldScale(root, Vector3.one);

            float h = _bodyHeight;
            Vector3 center = _body.center;
            Vector3 size = _body.size;
            int count = BurnRigFit.PlaceEmitters(center.x, center.y, center.z, size.x, size.y, size.z, SlotBuffer);
            float flameScale = BurnRigFit.FlameScale(h, 0f);
            float radius = BurnRigFit.EmitterRadius(h);

            Transform[] bones = CollectBones(out BurnFitPoint[] bonePoints);
            float snapDistance = BurnRigFit.AnchorSnapDistance(h);
            List<RigFollower> followers = new List<RigFollower>(count + 3);

            // Copies come off the untouched template so every emitter starts from authored values.
            float authoredRate = flameTemplate.emission.rateOverTimeMultiplier;
            float authoredLifetime = flameTemplate.main.startLifetimeMultiplier;
            ParticleSystem[] flames = new ParticleSystem[count];
            flames[0] = flameTemplate;
            for (int i = 1; i < count; i++)
                flames[i] = Instantiate(flameTemplate, root);

            float rate = BurnRigFit.EmitterRate(authoredRate, h, count);
            float lifetime = authoredLifetime * BurnRigFit.LifetimeScale(h);
            _flameEmitters = new Transform[brightFlash != null ? count + 1 : count];
            for (int i = 0; i < count; i++)
            {
                Vector3 slot = ToVector(SlotBuffer[i].Position);
                ConfigureFittedFlame(flames[i], root, slot, flameScale, radius, rate);
                ParticleSystem.MainModule main = flames[i].main;
                main.startLifetimeMultiplier = lifetime;
                _flameEmitters[i] = flames[i].transform;
                if (TryAnchor(followers, flames[i].transform, slot, bones, bonePoints, snapDistance))
                    anchored++;
            }

            if (brightFlash != null)
            {
                Vector3 slot = ToVector(SlotBuffer[FlashSlot(count)].Position);
                float flashRate = BurnRigFit.EmitterRate(brightFlash.emission.rateOverTimeMultiplier, h, 1);
                ConfigureFittedFlame(brightFlash, root, slot, flameScale, 0.5f * radius, flashRate);
                _flameEmitters[count] = brightFlash.transform;
                if (TryAnchor(followers, brightFlash.transform, slot, bones, bonePoints, snapDistance))
                    anchored++;
            }

            if (smoke != null)
            {
                // The column rises off the top of the body; its authored tilt and 0.5 scale are kept.
                Transform smokeTransform = smoke.transform;
                Vector3 top = new Vector3(center.x, _body.max.y + 0.05f * h, center.z);
                Vector3 authoredScale = smokeTransform.localScale;
                smokeTransform.position = top;
                SetWorldScale(smokeTransform, authoredScale * flameScale);
                ParticleSystem.EmissionModule emission = smoke.emission;
                emission.rateOverTimeMultiplier = BurnRigFit.EmitterRate(emission.rateOverTimeMultiplier, h, 1);
                if (TryAnchor(followers, smokeTransform, top, bones, bonePoints, snapDistance))
                    anchored++;
            }

            if (fireLight != null)
            {
                fireLight.transform.position = center;
                fireLight.range = BurnRigFit.LightRange(h);
                AdoptLight(fireLight, fireLight.intensity * BurnRigFit.LightIntensityScale(h, 0f));
                if (TryAnchor(followers, fireLight.transform, center, bones, bonePoints, snapDistance))
                    anchored++;
            }

            _followers = followers.Count > 0 ? followers.ToArray() : null;
            emitters = count;
            return true;
        }

        private static void ConfigureFittedFlame(
            ParticleSystem ps, Transform root, Vector3 worldPosition, float worldScale, float worldRadius, float rate)
        {
            // Directly under the root, so the panic boost is a plain local scale.
            Transform t = ps.transform;
            if (t.parent != root)
                t.SetParent(root, worldPositionStays: false);
            t.position = worldPosition;
            t.localScale = Vector3.one * worldScale;

            ParticleSystem.MainModule main = ps.main;
            main.loop = true;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;

            ParticleSystem.ShapeModule shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.position = Vector3.zero;
            shape.scale = Vector3.one;
            shape.radius = worldRadius / worldScale;

            ParticleSystem.EmissionModule emission = ps.emission;
            emission.rateOverTimeMultiplier = rate;
        }

        /// <summary>The flash covers the middle of the body: Middle, else Single, else the first Lower slot.</summary>
        private static int FlashSlot(int count)
        {
            for (int i = 0; i < count; i++)
            {
                if (SlotBuffer[i].Role == BurnEmitterRole.Middle || SlotBuffer[i].Role == BurnEmitterRole.Single)
                    return i;
            }

            for (int i = 0; i < count; i++)
            {
                if (SlotBuffer[i].Role == BurnEmitterRole.Lower)
                    return i;
            }

            return 0;
        }

        private static ParticleSystem FindParticles(ParticleSystem[] particles, string name, bool prefix)
        {
            for (int i = 0; i < particles.Length; i++)
            {
                ParticleSystem ps = particles[i];
                if (ps == null) continue;
                string objectName = ps.gameObject.name;
                if (prefix ? objectName.StartsWith(name, System.StringComparison.Ordinal) : objectName == name)
                    return ps;
            }

            return null;
        }

        private static ParticleSystem FirstMeshShaped(ParticleSystem[] particles)
        {
            for (int i = 0; i < particles.Length; i++)
            {
                if (particles[i] == null) continue;
                ParticleSystemShapeType type = particles[i].shape.shapeType;
                if (type == ParticleSystemShapeType.Mesh || IsRendererShape(type))
                    return particles[i];
            }

            return null;
        }

        private static bool IsRendererShape(ParticleSystemShapeType type)
        {
            return type == ParticleSystemShapeType.SkinnedMeshRenderer || type == ParticleSystemShapeType.MeshRenderer;
        }

        /// <summary>
        /// Pins a rig item to the nearest bone in snap range with a rotation-only offset. Followers
        /// are driven in LateUpdate rather than reparented, which would inherit arbitrary bone scale
        /// and leave the item outside the effect object's lifetime.
        /// </summary>
        private static bool TryAnchor(
            List<RigFollower> followers, Transform target, Vector3 slot, Transform[] bones, BurnFitPoint[] bonePoints,
            float snapDistance)
        {
            int index = BurnRigFit.ChooseAnchor(
                new BurnFitPoint(slot.x, slot.y, slot.z), bonePoints, bonePoints.Length, snapDistance);
            if (index < 0)
                return false;

            Transform bone = bones[index];
            followers.Add(new RigFollower
            {
                Target = target,
                Bone = bone,
                Offset = Quaternion.Inverse(bone.rotation) * (slot - bone.position),
            });
            return true;
        }

        /// <summary>Distinct skinning bones of the cached body renderers, with their build-time positions.</summary>
        private Transform[] CollectBones(out BurnFitPoint[] points)
        {
            List<Transform> bones = new List<Transform>();
            if (_bodyRenderers != null)
            {
                for (int i = 0; i < _bodyRenderers.Length; i++)
                {
                    SkinnedMeshRenderer skinned = _bodyRenderers[i] as SkinnedMeshRenderer;
                    Transform[] skinnedBones = skinned != null ? skinned.bones : null;
                    if (skinnedBones == null) continue;

                    for (int b = 0; b < skinnedBones.Length; b++)
                    {
                        Transform bone = skinnedBones[b];
                        if (bone != null && !bones.Contains(bone))
                            bones.Add(bone);
                    }
                }
            }

            points = new BurnFitPoint[bones.Count];
            for (int i = 0; i < bones.Count; i++)
            {
                Vector3 position = bones[i].position;
                points[i] = new BurnFitPoint(position.x, position.y, position.z);
            }

            return bones.ToArray();
        }

        /// <summary>Runs after the animator writes the pose, so the flames sit on the posed limbs.</summary>
        private void LateUpdate()
        {
            if (_followers == null) return;

            for (int i = 0; i < _followers.Length; i++)
            {
                Transform target = _followers[i].Target;
                Transform bone = _followers[i].Bone;
                if (target == null || bone == null) continue;
                target.position = bone.position + bone.rotation * _followers[i].Offset;
            }
        }

        /// <summary>The effect's one fire light: shadows off, budgeted, and the base the flicker scales.</summary>
        private void AdoptLight(Light light, float baseIntensity)
        {
            // Shadow-casting fire lights are what makes several burning enemies hurt at once.
            light.shadows = LightShadows.None;
            light.intensity = baseIntensity;
            _light = light;
            _lightBaseIntensity = baseIntensity;
            _lightBaseRange = light.range;
            _lightRestScale = BurnRigFit.LightIntensityScale(_bodyHeight, 0f);
            BurningFireLightBudget.Register(light);
        }

        private void EnsureLoopAudio()
        {
            if (_loopAudio != null || _nativeTakeover || _audioStopped || !RigAudioEnabled)
                return;

            AudioClip clip = FireAudio.Get("burn_body_loop");
            if (clip == null)
                return;

            // The giant carries its burning loop on a separate source on its own root, not inside the
            // particle container, so the effect builds one.
            _loopAudio = gameObject.AddComponent<AudioSource>();
            _loopAudio.clip = clip;
            _loopAudio.loop = true;
            _loopAudio.playOnAwake = false;
            _loopAudio.spatialBlend = 1f;
            _loopAudio.rolloffMode = AudioRolloffMode.Linear;
            _loopAudio.minDistance = 1f;
            _loopAudio.maxDistance = Mathf.Lerp(8f, 22f, BurnRigFit.ParticleScale(_bodyHeight));
            _loopAudio.volume = 0f;
            _loopAudio.Play();
        }

        private void StartEmberTail()
        {
            if (_nativeTakeover || _audioStopped || !RigAudioEnabled)
                return;

            AudioClip clip = FireAudio.Get("ember_tail");
            if (clip == null) return;

            // Keep both sources on this owner, not a detached PlayClipAtPoint object. The root
            // outlives its visuals, but enemy despawn and forced cleanup still own the full tail.
            _tailAudio = gameObject.AddComponent<AudioSource>();
            _tailAudio.clip = clip;
            _tailAudio.loop = false;
            _tailAudio.playOnAwake = false;
            _tailAudio.spatialBlend = 1f;
            _tailAudio.rolloffMode = AudioRolloffMode.Linear;
            _tailAudio.minDistance = 1f;
            _tailAudio.maxDistance = Mathf.Lerp(8f, 22f, BurnRigFit.ParticleScale(_bodyHeight));
            _tailAudio.volume = 1f;
            _tailAudio.Play();
            // Playback owns its exact end. The DSP-time watchdog allows a buffer's grace and
            // bounds a stuck source without cutting the selected four-second clip at the fade.
            _tailDeadline = AudioSettings.dspTime + clip.length + 0.25d;
        }

        private void StopOwnedAudio()
        {
            _audioStopped = true;
            if (_loopAudio != null) _loopAudio.Stop();
            if (_tailAudio != null) _tailAudio.Stop();
        }

        /// <summary>
        /// Body renderers only: enabled skinned and mesh renderers of the enemy. Particle, line and
        /// trail renderers and the radar dot are not the body, and our own rig is excluded. Read off
        /// the hierarchy rather than <c>EnemyAI.skinnedMeshRenderers</c>, which Bundy leaves empty.
        /// </summary>
        private void CacheRenderers()
        {
            if (_enemy == null || _bodyRenderers != null) return;

            int mapRadarLayer = LayerMask.NameToLayer("MapRadar");
            Renderer[] allRenderers = _enemy.GetComponentsInChildren<Renderer>(includeInactive: false);
            List<Renderer> body = new List<Renderer>(allRenderers.Length);
            for (int i = 0; i < allRenderers.Length; i++)
            {
                Renderer renderer = allRenderers[i];
                if (renderer == null || !renderer.enabled) continue;
                if (!(renderer is SkinnedMeshRenderer) && !(renderer is MeshRenderer)) continue;
                if (mapRadarLayer >= 0 && renderer.gameObject.layer == mapRadarLayer) continue;
                if (renderer.transform.IsChildOf(transform)) continue;
                body.Add(renderer);
            }

            _bodyRenderers = body.ToArray();
        }

        private void MeasureBody()
        {
            if (TryResolveBodyBounds(out Bounds bounds))
            {
                _body = bounds;
                _bodyHeight = bounds.size.y;
                return;
            }

            // No usable renderer: the eye sits near the top of the creature, so its height above
            // the root is a workable stand-in. Without an eye the height stays unknown and the fit
            // uses its small-creature values.
            float height = 0f;
            if (_enemy.eye != null)
                height = Mathf.Max(0f, _enemy.eye.position.y - _enemy.transform.position.y) * 1.15f;
            _bodyHeight = height;
            _body = new Bounds(_enemy.transform.position + Vector3.up * (height * 0.5f), new Vector3(0f, height, 0f));
        }

        private bool TryResolveBodyBounds(out Bounds bounds)
        {
            bounds = default;
            if (_bodyRenderers == null || _bodyRenderers.Length == 0)
                return false;

            bool found = false;
            for (int i = 0; i < _bodyRenderers.Length; i++)
            {
                Renderer renderer = _bodyRenderers[i];
                if (renderer == null || !renderer.enabled) continue;

                if (!found)
                {
                    bounds = renderer.bounds;
                    found = true;
                    continue;
                }

                bounds.Encapsulate(renderer.bounds);
            }

            return found;
        }

        private static void SetWorldScale(Transform target, Vector3 worldScale)
        {
            Vector3 inherited = target.parent != null ? target.parent.lossyScale : Vector3.one;
            target.localScale = new Vector3(
                DivideScale(worldScale.x, inherited.x),
                DivideScale(worldScale.y, inherited.y),
                DivideScale(worldScale.z, inherited.z));
        }

        private static float DivideScale(float value, float by)
        {
            return Mathf.Abs(by) > 0.0001f ? value / by : value;
        }

        private static Vector3 ToVector(BurnFitPoint point)
        {
            return new Vector3(point.X, point.Y, point.Z);
        }

        private static void ConfigureEmbers(ParticleSystem ps)
        {
            ParticleSystem.MainModule main = ps.main;
            main.duration = 0.8f;
            main.loop = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.32f, 0.72f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.16f, 0.72f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.08f, 0.28f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1f, 0.66f, 0.16f, 0.92f),
                new Color(1f, 0.18f, 0.03f, 0.55f));
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.gravityModifier = -0.05f;

            ParticleSystem.EmissionModule emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = 58f;

            ParticleSystem.ShapeModule shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.48f;
            shape.position = Vector3.zero;

            ParticleSystem.ColorOverLifetimeModule colorOverLifetime = ps.colorOverLifetime;
            colorOverLifetime.enabled = true;
            Gradient gradient = new Gradient();
            gradient.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(1f, 0.72f, 0.18f), 0f),
                    new GradientColorKey(new Color(1f, 0.34f, 0.05f), 0.42f),
                    new GradientColorKey(new Color(0.18f, 0.04f, 0.01f), 1f)
                },
                new[]
                {
                    new GradientAlphaKey(0.88f, 0f),
                    new GradientAlphaKey(0.62f, 0.45f),
                    new GradientAlphaKey(0f, 1f)
                });
            colorOverLifetime.color = gradient;

            ParticleSystem.SizeOverLifetimeModule sizeOverLifetime = ps.sizeOverLifetime;
            sizeOverLifetime.enabled = true;
            AnimationCurve size = new AnimationCurve();
            size.AddKey(0f, 0.35f);
            size.AddKey(0.22f, 1.0f);
            size.AddKey(1f, 0.08f);
            sizeOverLifetime.size = new ParticleSystem.MinMaxCurve(1f, size);

            ParticleSystemRenderer renderer = ps.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.minParticleSize = 0.02f;
            renderer.maxParticleSize = 0.85f;
            renderer.sortingFudge = 4f;
            Material material = ResolveParticleMaterial();
            if (material != null)
                renderer.sharedMaterial = material;
        }

        private static void ConfigureSmoke(ParticleSystem ps)
        {
            ParticleSystem.MainModule main = ps.main;
            main.duration = 1.2f;
            main.loop = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.7f, 1.45f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.04f, 0.28f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.22f, 0.62f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.16f, 0.13f, 0.11f, 0.18f),
                new Color(0.42f, 0.34f, 0.26f, 0.28f));
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.gravityModifier = -0.02f;

            ParticleSystem.EmissionModule emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = 11f;

            ParticleSystem.ShapeModule shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.42f;
            shape.position = Vector3.zero;

            ParticleSystem.ColorOverLifetimeModule colorOverLifetime = ps.colorOverLifetime;
            colorOverLifetime.enabled = true;
            Gradient gradient = new Gradient();
            gradient.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(0.36f, 0.28f, 0.22f), 0f),
                    new GradientColorKey(new Color(0.18f, 0.15f, 0.13f), 1f)
                },
                new[]
                {
                    new GradientAlphaKey(0f, 0f),
                    new GradientAlphaKey(0.22f, 0.28f),
                    new GradientAlphaKey(0f, 1f)
                });
            colorOverLifetime.color = gradient;

            ParticleSystem.SizeOverLifetimeModule sizeOverLifetime = ps.sizeOverLifetime;
            sizeOverLifetime.enabled = true;
            AnimationCurve size = new AnimationCurve();
            size.AddKey(0f, 0.25f);
            size.AddKey(0.45f, 1.0f);
            size.AddKey(1f, 1.35f);
            sizeOverLifetime.size = new ParticleSystem.MinMaxCurve(1f, size);

            ParticleSystemRenderer renderer = ps.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.minParticleSize = 0.04f;
            renderer.maxParticleSize = 1.1f;
            renderer.sortingFudge = 1f;
            Material material = ResolveSoftParticleMaterial();
            if (material != null)
                renderer.sharedMaterial = material;
        }

        private void Update()
        {
            BurningFireLightBudget.Tick();

            // A despawned enemy takes its burn with it.
            if (_enemy == null || (_enemy.NetworkObject != null && !_enemy.NetworkObject.IsSpawned))
            {
                StopOwnedAudio();
                Destroy(gameObject);
                return;
            }

            // Native fire can take over during the visual fade or the audio-only tail too.
            CheckNativeTakeover();

            if (_stopping)
            {
                AdvanceFadeOut();
                return;
            }

            // Death does not end the burn: the corpse keeps burning until the burn runs out.
            if (Time.time >= _endTime)
            {
                BeginFadeOut();
                AdvanceFadeOut();
                return;
            }

            float panicTarget = !_enemy.isEnemyDead && BurnReaction.IsPanicking(_enemy) ? 1f : 0f;
            _panicBlend = Mathf.MoveTowards(_panicBlend, panicTarget, Time.deltaTime / PanicBlendSeconds);

            if (!_nativeTakeover)
            {
                EnsureLoopAudio();
                ApplyFlameScale();
                ApplyLight();
                // Same ramp rate the giant uses on its own burning loop.
                if (_loopAudio != null && _loopAudio.volume < 1f)
                    _loopAudio.volume = Mathf.Min(1f, _loopAudio.volume + Time.deltaTime * 0.5f);
            }

            ApplyGlow(1f);

            if (IsDamageAuthority() && _damagePerTick > 0 && Time.time >= _nextDamageTick)
            {
                _nextDamageTick = Time.time + _tickInterval;
                ApplyDamageTick();
            }
        }

        /// <summary>Panic swells the fitted flames; the giant's own layout keeps its authored size.</summary>
        private void ApplyFlameScale()
        {
            if (_flameEmitters == null || _panicBlend == _appliedFlameBlend) return;
            _appliedFlameBlend = _panicBlend;

            Vector3 scale = Vector3.one * BurnRigFit.FlameScale(_bodyHeight, _panicBlend);
            for (int i = 0; i < _flameEmitters.Length; i++)
            {
                if (_flameEmitters[i] != null)
                    _flameEmitters[i].localScale = scale;
            }
        }

        private void ApplyLight()
        {
            if (_light == null) return;
            float panic = BurnRigFit.LightIntensityScale(_bodyHeight, _panicBlend) / _lightRestScale;
            _light.intensity = _lightBaseIntensity * panic * BurnRigFit.Flicker(Time.time, _lightSeed);
        }

        /// <summary>
        /// Vanilla state 2 can set a giant alight while ours burns; from then on its own fire is the
        /// look, so ours stops for the rest of the burn and the glow carries on.
        /// </summary>
        private void CheckNativeTakeover()
        {
            if (_nativeTakeover || !IsNativeGiantBurning()) return;
            _nativeTakeover = true;

            StopEmission();
            ReleaseLight();
            if (_light != null)
                _light.enabled = false;
            StopOwnedAudio();

            if (DiagnosticsOn)
                Plugin.Log?.LogInfo($"[BurnDebug] native giant fire took over '{_enemyName}'; our rig, light and audio stopped.");
        }

        private void ApplyDamageTick()
        {
            if (_enemy == null || _enemy.isEnemyDead) return;

            PlayerControllerB sourcePlayer = ResolveSourcePlayer();
            _enemy.HitEnemy(_damagePerTick, sourcePlayer, false, BurnHitId);

            int skipLocalPlayerId = -1;
            PlayerControllerB localPlayer = GameNetworkManager.Instance?.localPlayerController;
            if (localPlayer != null)
                skipLocalPlayerId = (int)localPlayer.playerClientId;

            if (skipLocalPlayerId >= 0)
                _enemy.HitEnemyClientRpc(_damagePerTick, skipLocalPlayerId, false, BurnHitId);
        }

        private bool IsDamageAuthority()
        {
            return NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer;
        }

        private PlayerControllerB ResolveSourcePlayer()
        {
            if (_sourcePlayerId < 0 || StartOfRound.Instance == null || StartOfRound.Instance.allPlayerScripts == null)
                return null;
            if (_sourcePlayerId >= StartOfRound.Instance.allPlayerScripts.Length)
                return null;
            return StartOfRound.Instance.allPlayerScripts[_sourcePlayerId];
        }

        /// <summary>Natural expiry starts the ember cue alongside the one-second visual/loop fade.</summary>
        private void BeginFadeOut()
        {
            if (_stopping) return;
            _stopping = true;
            _fadeEndTime = Time.time + FadeOutSeconds;

            StartEmberTail();
            StopEmission();
            // Handed back so the budget stops re-enabling it mid-fade.
            ReleaseLight();
        }

        private void AdvanceFadeOut()
        {
            if (_visualsReleased)
            {
                FinishTailIfReady();
                return;
            }

            float remaining = Mathf.Clamp01((_fadeEndTime - Time.time) / FadeOutSeconds);

            if (_light != null)
            {
                _light.range = _lightBaseRange * remaining;
                _light.intensity = _lightBaseIntensity * remaining;
            }

            if (_loopAudio != null)
                _loopAudio.volume = Mathf.Max(0f, _loopAudio.volume - Time.deltaTime / FadeOutSeconds);

            ApplyGlow(remaining);
            if (remaining > 0f) return;

            ReleaseGlow();
            if (_loopAudio != null) _loopAudio.Stop();
            // Previously the whole root died here. Remove only its visual children now so no
            // particles, light, glow or follower work lingers while the root owns the one-shot.
            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                GameObject child = transform.GetChild(i).gameObject;
                child.SetActive(false);
                Destroy(child);
            }
            _particles = null;
            _flameEmitters = null;
            _followers = null;
            _light = null;
            _visualsReleased = true;
            FinishTailIfReady();
        }

        private void FinishTailIfReady()
        {
            if (_tailAudio != null && _tailAudio.isPlaying && AudioSettings.dspTime < _tailDeadline)
                return;
            StopOwnedAudio();
            Destroy(gameObject);
        }

        private void StopEmission()
        {
            if (_particles == null) return;
            for (int i = 0; i < _particles.Length; i++)
            {
                if (_particles[i] != null)
                    _particles[i].Stop(true, ParticleSystemStopBehavior.StopEmitting);
            }
        }

        private void ReleaseLight()
        {
            if (_light != null)
                BurningFireLightBudget.Unregister(_light);
        }

        /// <summary>
        /// Glow targets: body renderers with a material that can glow (HDRP _EmissiveColor, or
        /// _EmissionColor with _EMISSION on) and does not already. The pre-burn state goes into the
        /// shared ledger once per renderer.
        /// </summary>
        private void AcquireGlow()
        {
            if (_bodyRenderers == null) return;

            List<GlowTarget> targets = new List<GlowTarget>(_bodyRenderers.Length);
            for (int i = 0; i < _bodyRenderers.Length; i++)
            {
                Renderer renderer = _bodyRenderers[i];
                if (renderer == null || !TryFindGlowMaterial(renderer, out Material material, out bool hdrp))
                    continue;

                int key = renderer.GetInstanceID();
                GlowLedger.Acquire(key, () => CaptureGlow(renderer, material, hdrp));
                targets.Add(new GlowTarget { Renderer = renderer, Key = key, Hdrp = hdrp });
            }

            _glowTargets = targets.ToArray();
            _glowBlock = new MaterialPropertyBlock();
        }

        private static bool TryFindGlowMaterial(Renderer renderer, out Material material, out bool hdrp)
        {
            Material[] shared = renderer.sharedMaterials;
            for (int i = 0; i < shared.Length; i++)
            {
                Material candidate = shared[i];
                if (candidate == null) continue;

                if (candidate.HasProperty(EmissiveColorProperty))
                {
                    if (!IsBlack(candidate.GetColor(EmissiveColorProperty))) continue;
                    material = candidate;
                    hdrp = true;
                    return true;
                }

                if (candidate.HasProperty(EmissionColorProperty) && candidate.IsKeywordEnabled("_EMISSION"))
                {
                    if (!IsBlack(candidate.GetColor(EmissionColorProperty))) continue;
                    material = candidate;
                    hdrp = false;
                    return true;
                }
            }

            material = null;
            hdrp = false;
            return false;
        }

        private static bool IsBlack(Color color)
        {
            return Mathf.Max(color.r, Mathf.Max(color.g, color.b)) < BlackEmission;
        }

        private static GlowSnapshot CaptureGlow(Renderer renderer, Material material, bool hdrp)
        {
            GlowSnapshot snapshot = new GlowSnapshot { HadBlock = renderer.HasPropertyBlock(), Hdrp = hdrp };
            if (hdrp)
            {
                snapshot.Emission = material.GetColor(EmissiveColorProperty);
                snapshot.ExposureWeight = material.HasProperty(EmissiveExposureWeightProperty)
                    ? material.GetFloat(EmissiveExposureWeightProperty)
                    : 1f;
            }
            else
            {
                snapshot.Emission = material.GetColor(EmissionColorProperty);
            }

            return snapshot;
        }

        /// <summary>
        /// An emissive-only ember glow through the property block; the albedo is never touched, so
        /// the creature reads as lit by its fire rather than painted orange. Exposure weight 0 keeps
        /// the glow display-referred, the same at noon and at night.
        /// </summary>
        private void ApplyGlow(float fade)
        {
            if (_glowTargets == null || _glowTargets.Length == 0) return;

            float strength = BurnRigFit.GlowIntensity * BurnRigFit.Flicker(Time.time, _glowSeed)
                             * (1f + BurnRigFit.PanicLightBoost * _panicBlend) * fade;
            Color glow = new Color(
                BurnRigFit.GlowR * strength, BurnRigFit.GlowG * strength, BurnRigFit.GlowB * strength, 1f);

            for (int i = 0; i < _glowTargets.Length; i++)
            {
                Renderer renderer = _glowTargets[i].Renderer;
                if (renderer == null) continue;

                renderer.GetPropertyBlock(_glowBlock);
                if (_glowTargets[i].Hdrp)
                {
                    _glowBlock.SetColor(EmissiveColorProperty, glow);
                    _glowBlock.SetFloat(EmissiveExposureWeightProperty, 0f);
                }
                else
                {
                    _glowBlock.SetColor(EmissionColorProperty, glow);
                }

                renderer.SetPropertyBlock(_glowBlock);
            }
        }

        /// <summary>
        /// Hands every glow key back once. Only the last holder of a renderer restores it: no block
        /// before the burn clears it, otherwise the captured material values go back into the
        /// block it has now. A destroyed renderer still releases its key.
        /// </summary>
        private void ReleaseGlow()
        {
            if (_glowReleased || _glowTargets == null) return;
            _glowReleased = true;

            for (int i = 0; i < _glowTargets.Length; i++)
            {
                if (!GlowLedger.Release(_glowTargets[i].Key, out GlowSnapshot snapshot)) continue;
                Renderer renderer = _glowTargets[i].Renderer;
                if (renderer == null) continue;

                if (!snapshot.HadBlock)
                {
                    renderer.SetPropertyBlock(null);
                    continue;
                }

                renderer.GetPropertyBlock(_glowBlock);
                if (snapshot.Hdrp)
                {
                    _glowBlock.SetColor(EmissiveColorProperty, snapshot.Emission);
                    _glowBlock.SetFloat(EmissiveExposureWeightProperty, snapshot.ExposureWeight);
                }
                else
                {
                    _glowBlock.SetColor(EmissionColorProperty, snapshot.Emission);
                }

                renderer.SetPropertyBlock(_glowBlock);
            }
        }

        private static float ResolveVisibleLightIntensity()
        {
            return Mathf.Max(MinimumVisibleLightIntensity, DefaultLightIntensity);
        }

        private static Material ResolveParticleMaterial()
        {
            Material heldFlamethrowerMaterial = ResolveHeldFlamethrowerParticleMaterial();
            if (heldFlamethrowerMaterial != null)
            {
                _particleMaterial = heldFlamethrowerMaterial;
                return _particleMaterial;
            }

            if (_particleMaterialSearched) return _particleMaterial;
            _particleMaterialSearched = true;

            ParticleSystemRenderer[] renderers = Resources.FindObjectsOfTypeAll<ParticleSystemRenderer>();
            for (int i = 0; i < renderers.Length; i++)
            {
                ParticleSystemRenderer renderer = renderers[i];
                if (renderer == null || renderer.sharedMaterial == null || renderer.gameObject == null) continue;

                string name = renderer.gameObject.name.ToLowerInvariant();
                if (name.Contains("fire") || name.Contains("flame") || name.Contains("burn"))
                {
                    _particleMaterial = renderer.sharedMaterial;
                    return _particleMaterial;
                }
            }

            for (int i = 0; i < renderers.Length; i++)
            {
                ParticleSystemRenderer renderer = renderers[i];
                if (renderer == null || renderer.sharedMaterial == null || renderer.gameObject == null) continue;

                string name = renderer.gameObject.name.ToLowerInvariant();
                if (name.Contains("spark") || name.Contains("smoke") || name.Contains("explosion"))
                {
                    _particleMaterial = renderer.sharedMaterial;
                    return _particleMaterial;
                }
            }

            _particleMaterial = CreateFallbackParticleMaterial();
            return _particleMaterial;
        }

        private static Material ResolveHeldFlamethrowerParticleMaterial()
        {
            PlayerControllerB localPlayer = GameNetworkManager.Instance?.localPlayerController;
            GrabbableObject held = localPlayer != null ? localPlayer.currentlyHeldObjectServer : null;
            if (!HeldObjectLooksLikeFlamethrower(held)) return null;

            ParticleSystemRenderer[] renderers = held.GetComponentsInChildren<ParticleSystemRenderer>(includeInactive: true);
            Material firstUsableMaterial = null;
            for (int i = 0; i < renderers.Length; i++)
            {
                ParticleSystemRenderer renderer = renderers[i];
                if (renderer == null || renderer.sharedMaterial == null) continue;

                if (firstUsableMaterial == null)
                    firstUsableMaterial = renderer.sharedMaterial;

                string rendererName = renderer.gameObject != null ? renderer.gameObject.name : string.Empty;
                string materialName = renderer.sharedMaterial.name;
                string haystack = (rendererName + " " + materialName).ToLowerInvariant();
                if (haystack.Contains("flame") || haystack.Contains("fire") || haystack.Contains("thrower"))
                    return renderer.sharedMaterial;
            }

            return firstUsableMaterial;
        }

        private static bool HeldObjectLooksLikeFlamethrower(GrabbableObject held)
        {
            if (held == null) return false;
            if (NameSuggestsFlamethrower(held.GetType().FullName)) return true;
            if (NameSuggestsFlamethrower(held.name)) return true;

            Item item = held.itemProperties;
            if (item == null) return false;

            return NameSuggestsFlamethrower(item.itemName)
                   || NameSuggestsFlamethrower(item.name);
        }

        private static bool NameSuggestsFlamethrower(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;

            string lower = value.ToLowerInvariant();
            return lower.Contains("flamethrower")
                   || lower.Contains("flame thrower")
                   || lower.Contains("flame_thrower")
                   || lower.Contains("flame-thrower");
        }

        private static Material ResolveSoftParticleMaterial()
        {
            if (_softParticleMaterial != null) return _softParticleMaterial;
            _softParticleMaterial = CreateFallbackParticleMaterial("Y4NGZ_BurningEnemy_SoftParticleMaterial");
            return _softParticleMaterial;
        }

        private static Material CreateFallbackParticleMaterial()
        {
            return CreateFallbackParticleMaterial("Y4NGZ_BurningEnemy_FallbackParticleMaterial");
        }

        private static Material CreateFallbackParticleMaterial(string materialName)
        {
            Shader shader = Shader.Find("Particles/Standard Unlit");
            if (shader == null)
                shader = Shader.Find("Legacy Shaders/Particles/Additive");
            if (shader == null)
                shader = Shader.Find("Sprites/Default");
            if (shader == null)
                return null;

            Material material = new Material(shader)
            {
                name = materialName,
                hideFlags = HideFlags.HideAndDontSave
            };
            Texture2D texture = CreateSoftParticleTexture();
            if (texture != null)
            {
                if (material.HasProperty("_MainTex"))
                    material.SetTexture("_MainTex", texture);
                if (material.HasProperty("_BaseMap"))
                    material.SetTexture("_BaseMap", texture);
            }
            // White is the shader default for the main colour; only the legacy tint needs setting.
            if (material.HasProperty("_TintColor"))
                material.SetColor("_TintColor", Color.white);
            material.renderQueue = 3000;
            return material;
        }

        private static Texture2D CreateSoftParticleTexture()
        {
            const int size = 64;
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false)
            {
                name = "Y4NGZ_BurningEnemy_SoftParticleTexture",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size * 2f - 1f;
                    float v = (y + 0.5f) / size * 2f - 1f;
                    float dist = Mathf.Sqrt(u * u + v * v);
                    float alpha = Mathf.Clamp01(1f - dist);
                    alpha = alpha * alpha * (3f - 2f * alpha);
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
                }
            }

            texture.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            return texture;
        }

        private void OnDisable()
        {
            // Disabled/destroy-pending owners must not swallow a same-frame burn refresh.
            _stopping = true;
            StopOwnedAudio();
        }

        /// <summary>
        /// Covers despawn and forced teardown as well as the end of the owned ember tail.
        /// </summary>
        private void OnDestroy()
        {
            ActiveEffects.Remove(this);
            StopOwnedAudio();
            ReleaseLight();
            ReleaseGlow();

            if (DiagnosticsOn)
            {
                int ownLights = GetComponentsInChildren<Light>(false).Length;
                Plugin.Log?.LogInfo(
                    $"[BurnDebug] burn ended '{_enemyName}' ownLights={ownLights} " +
                    $"sceneLights={FindObjectsOfType<Light>().Length} glowEntries={GlowLedger.Count}");
            }
        }

        private struct RigFollower
        {
            internal Transform Target;
            internal Transform Bone;
            internal Vector3 Offset;
        }

        private struct GlowTarget
        {
            internal Renderer Renderer;
            internal int Key;
            internal bool Hdrp;
        }

        /// <summary>A renderer's pre-burn glow state: whether it had a block, and the material's values.</summary>
        private struct GlowSnapshot
        {
            internal bool HadBlock;
            internal bool Hdrp;
            internal Color Emission;
            internal float ExposureWeight;
        }
    }
}
