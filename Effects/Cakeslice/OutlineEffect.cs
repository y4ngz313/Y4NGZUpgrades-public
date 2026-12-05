using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using Y4NGZUpgrades.Effects;

namespace cakeslice
{
    // Draws the stepped halo (docs/OUTLINE_HALO.md) around every enabled Outline on the gameplay
    // camera: one HDRP custom pass at AfterPostProcess renders a mask of the outlined renderers,
    // marks the 8x8 blocks that hold any, copies the camera target and draws the two-band halo
    // outside the silhouettes onto it. The pass volume is enabled only while an outline is
    // registered, and the render textures are allocated on the first frame that draws one.
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Camera))]
    public sealed class OutlineEffect : MonoBehaviour
    {
        private const string DepthArrayKeyword = "Y4NGZ_HALO_DEPTH_ARRAY";
        private const int OccupancyPass = 0;
        private const int HaloPass = 1;

        private static readonly int MaskParamsId = Shader.PropertyToID("_Y4NGZHaloMaskParams");
        private static readonly int DepthParamsId = Shader.PropertyToID("_Y4NGZHaloDepthParams");
        private static readonly int SceneDepthId = Shader.PropertyToID("_Y4NGZHaloSceneDepth");
        private static readonly int SceneDepthArrayId = Shader.PropertyToID("_Y4NGZHaloSceneDepthX");
        private static readonly int RadiiId = Shader.PropertyToID("_Y4NGZHaloRadii");
        private static readonly int AlphasId = Shader.PropertyToID("_Y4NGZHaloAlphas");
        private static readonly int MaskId = Shader.PropertyToID("_Y4NGZHaloMask");
        private static readonly int OccupancyId = Shader.PropertyToID("_Y4NGZHaloOccupancy");
        private static readonly int SceneId = Shader.PropertyToID("_Y4NGZHaloScene");

        // Indexed by colour slot (OutlineHaloStyle.RedSlot, BlueSlot, GreenSlot).
        private static readonly int[] ColorIds =
        {
            Shader.PropertyToID("_Y4NGZHaloColor0"),
            Shader.PropertyToID("_Y4NGZHaloColor1"),
            Shader.PropertyToID("_Y4NGZHaloColor2")
        };

        public static OutlineEffect Instance { get; private set; }

        private readonly LinkedSet<Outline> _outlines = new LinkedSet<Outline>();

        private Camera _camera;
        private Material _maskMaterial;
        private Material _haloMaterial;
        private bool _depthArrayKeyword;
        private RenderTexture _maskTexture;
        private RenderTexture _occupancyTexture;
        private RenderTexture _sceneTexture;
        private GameObject _volumeObject;
        private CustomPassVolume _volume;
        private Y4NGZHDRPOutlinePass _pass;
        private bool _passWarningLogged;

        private void Awake()
        {
            if (Instance != null && Instance != this)
                Destroy(Instance);

            Instance = this;
            _camera = GetComponent<Camera>();
        }

        private void OnEnable()
        {
            // Outlines enabled while no effect was alive (a new gameplay camera) registered nowhere.
            Outline[] outlines = FindObjectsOfType<Outline>();
            for (int i = 0; i < outlines.Length; i++)
            {
                if (outlines[i] != null && outlines[i].isActiveAndEnabled)
                    _outlines.Add(outlines[i]);
            }

            UpdateVolumeState();
        }

        private void OnDisable()
        {
            if (_volume != null)
                _volume.enabled = false;
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;

            if (_volumeObject != null)
                Destroy(_volumeObject);
            _volumeObject = null;
            _volume = null;
            _pass = null;

            ReleaseTexture(ref _maskTexture);
            ReleaseTexture(ref _occupancyTexture);
            ReleaseTexture(ref _sceneTexture);

            if (_maskMaterial != null)
                Destroy(_maskMaterial);
            if (_haloMaterial != null)
                Destroy(_haloMaterial);
            _maskMaterial = null;
            _haloMaterial = null;
        }

        public void AddOutline(Outline outline)
        {
            if (outline == null)
                return;

            _outlines.Add(outline);
            UpdateVolumeState();
        }

        public void RemoveOutline(Outline outline)
        {
            if (ReferenceEquals(outline, null))
                return;

            _outlines.Remove(outline);
            UpdateVolumeState();
        }

        // HDRP schedules no pass while nothing is outlined (docs/OUTLINE_HALO.md section 7).
        private void UpdateVolumeState()
        {
            bool wanted = isActiveAndEnabled && _outlines.Count > 0 && EnsureMaterials() && EnsureVolume();
            if (_volume != null && _volume.enabled != wanted)
                _volume.enabled = wanted;
        }

        private bool EnsureMaterials()
        {
            if (_maskMaterial != null && _haloMaterial != null)
                return true;

            if (!OutlineRuntimeAssets.TryGetShaders(out Shader maskShader, out Shader haloShader))
                return false;

            if (_maskMaterial == null)
            {
                _maskMaterial = new Material(maskShader)
                {
                    name = "Y4NGZ Outline Halo Mask",
                    hideFlags = HideFlags.HideAndDontSave
                };
                _maskMaterial.DisableKeyword(DepthArrayKeyword);
                _depthArrayKeyword = false;
            }

            if (_haloMaterial == null)
            {
                _haloMaterial = new Material(haloShader)
                {
                    name = "Y4NGZ Outline Halo",
                    hideFlags = HideFlags.HideAndDontSave
                };
                _haloMaterial.SetVector(
                    AlphasId,
                    new Vector4(OutlineHaloStyle.NearAlpha, OutlineHaloStyle.FarAlpha, OutlineHaloStyle.HiddenAlphaFactor, 0f));

                // sRGB values on purpose: SetColor would linearise them, and the shader blends in sRGB.
                for (int slot = 0; slot < OutlineHaloStyle.SlotCount; slot++)
                    _haloMaterial.SetVector(ColorIds[slot], SrgbVector(OutlineHaloStyle.SlotColor(slot)));

                // A recreated material has none of the texture bindings; the next frame rebuilds them.
                ReleaseTexture(ref _maskTexture);
                ReleaseTexture(ref _occupancyTexture);
                ReleaseTexture(ref _sceneTexture);
            }

            return true;
        }

        private bool EnsureVolume()
        {
            if (_volume != null && _pass != null)
                return true;

            if (_camera == null)
                return false;

            if (_volumeObject == null)
            {
                _volumeObject = new GameObject("Y4NGZ_OutlineCustomPassVolume")
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                DontDestroyOnLoad(_volumeObject);
            }

            _volume = _volumeObject.GetComponent<CustomPassVolume>();
            if (_volume == null)
                _volume = _volumeObject.AddComponent<CustomPassVolume>();

            _volume.isGlobal = true;
            _volume.priority = 1000f;
            _volume.injectionPoint = CustomPassInjectionPoint.AfterPostProcess;
            _volume.targetCamera = _camera;
            _volume.customPasses.Clear();

            _pass = _volume.AddPassOfType(typeof(Y4NGZHDRPOutlinePass)) as Y4NGZHDRPOutlinePass;
            if (_pass == null)
            {
                if (!_passWarningLogged)
                {
                    _passWarningLogged = true;
                    Y4NGZUpgrades.Plugin.Log?.LogWarning("OutlineEffect: failed to register the HDRP custom pass; outlines are invisible.");
                }

                return false;
            }

            _pass.name = "Y4NGZ Outline Halo";
            _pass.enabled = true;
            _pass.targetColorBuffer = CustomPass.TargetBuffer.Camera;
            _pass.targetDepthBuffer = CustomPass.TargetBuffer.Camera;
            _pass.clearFlags = ClearFlag.None;
            _pass.Owner = this;
            Y4NGZUpgrades.Plugin.Log?.LogInfo($"OutlineEffect: HDRP custom pass registered on '{_camera.name}'.");
            return true;
        }

        // HDRP gameplay path (docs/OUTLINE_HALO.md sections 2 and 7).
        private void Render(CustomPassContext ctx)
        {
            if (_maskMaterial == null || _haloMaterial == null || _camera == null)
                return;

            RTHandle colorBuffer = ctx.cameraColorBuffer;
            RTHandle depthBuffer = ctx.cameraDepthBuffer;
            if (colorBuffer == null || colorBuffer.rt == null || depthBuffer == null || depthBuffer.rt == null)
                return;

            if (!HasDrawableOutline())
                return;

            // 1-2. Target size, band radii and the three persistent textures.
            int width = Mathf.Max(1, ctx.hdCamera.actualWidth);
            int height = Mathf.Max(1, ctx.hdCamera.actualHeight);
            EnsureTextures(width, height, colorBuffer.rt.graphicsFormat);

            CommandBuffer cmd = ctx.cmd;

            // 3. Mask: channel code, opacity and visibility of the nearest outlined surface.
            cmd.SetRenderTarget(_maskTexture);
            cmd.ClearRenderTarget(true, true, Color.clear);
            cmd.SetViewProjectionMatrices(_camera.worldToCameraMatrix, _camera.projectionMatrix);
            bool depthArray = depthBuffer.rt.dimension == TextureDimension.Tex2DArray;
            SetDepthArrayKeyword(depthArray);
            cmd.SetGlobalTexture(depthArray ? SceneDepthArrayId : SceneDepthId, depthBuffer);
            cmd.SetGlobalVector(DepthParamsId, EyeDepthParams(_camera));
            foreach (Outline outline in _outlines)
                DrawMask(cmd, outline);

            // 4. Occupancy: the 8x8 blocks that hold any outlined pixel.
            cmd.SetRenderTarget(_occupancyTexture);
            cmd.DrawProcedural(Matrix4x4.identity, _haloMaterial, OccupancyPass, MeshTopology.Triangles, 3);

            // 5. Scene copy, so the halo pass never reads the target it writes.
            cmd.CopyTexture(colorBuffer, 0, 0, 0, 0, width, height, _sceneTexture, 0, 0, 0, 0);

            // 6. Halo onto the camera target.
            HDUtils.DrawFullScreen(cmd, _haloMaterial, colorBuffer, (MaterialPropertyBlock)null, HaloPass);
        }

        private bool HasDrawableOutline()
        {
            foreach (Outline outline in _outlines)
            {
                if (IsDrawable(outline))
                    return true;
            }

            return false;
        }

        private static bool IsDrawable(Outline outline)
        {
            return outline != null
                && outline.enabled
                && outline.Renderer != null
                && outline.Renderer.enabled;
        }

        private void DrawMask(CommandBuffer cmd, Outline outline)
        {
            if (!IsDrawable(outline))
                return;

            int submeshes = outline.SubmeshCount;
            if (submeshes <= 0)
                return;

            cmd.SetGlobalVector(
                MaskParamsId,
                new Vector4((outline.color + 1) * 0.25f, Mathf.Clamp01(outline.opacity), 0f, 0f));
            for (int i = 0; i < submeshes; i++)
                cmd.DrawRenderer(outline.Renderer, _maskMaterial, i, 0);
        }

        private void SetDepthArrayKeyword(bool enabled)
        {
            if (_depthArrayKeyword == enabled)
                return;

            _depthArrayKeyword = enabled;
            if (enabled)
                _maskMaterial.EnableKeyword(DepthArrayKeyword);
            else
                _maskMaterial.DisableKeyword(DepthArrayKeyword);
        }

        // Linear eye depth is 1 / (x * deviceDepth + y).
        private static Vector4 EyeDepthParams(Camera camera)
        {
            float near = camera.nearClipPlane;
            float far = camera.farClipPlane;
            float x;
            float y;
            if (SystemInfo.usesReversedZBuffer)
            {
                x = -1f + far / near;
                y = 1f;
            }
            else
            {
                x = 1f - far / near;
                y = far / near;
            }

            return new Vector4(
                x / far,
                y / far,
                OutlineHaloStyle.HiddenDepthToleranceFraction,
                OutlineHaloStyle.HiddenDepthToleranceMetres);
        }

        private void EnsureTextures(int width, int height, GraphicsFormat sceneFormat)
        {
            bool resized = _maskTexture == null
                || _maskTexture.width != width
                || _maskTexture.height != height;

            if (resized || _occupancyTexture == null)
            {
                ReleaseTexture(ref _maskTexture);
                ReleaseTexture(ref _occupancyTexture);

                int block = OutlineHaloStyle.OccupancyBlockPixels;
                _maskTexture = CreateTexture(
                    new RenderTexture(width, height, 16, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear),
                    "Y4NGZ Outline Halo Mask");
                _occupancyTexture = CreateTexture(
                    new RenderTexture((width + block - 1) / block, (height + block - 1) / block, 0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear),
                    "Y4NGZ Outline Halo Occupancy");
                _haloMaterial.SetTexture(MaskId, _maskTexture);
                _haloMaterial.SetTexture(OccupancyId, _occupancyTexture);

                OutlineHaloStyle.BandRadii(height, out int nearBand, out int farBand);
                _haloMaterial.SetVector(RadiiId, new Vector4(nearBand, farBand, 0f, 0f));
            }

            if (_sceneTexture == null
                || _sceneTexture.width != width
                || _sceneTexture.height != height
                || _sceneTexture.graphicsFormat != sceneFormat)
            {
                ReleaseTexture(ref _sceneTexture);
                _sceneTexture = CreateTexture(new RenderTexture(width, height, 0, sceneFormat), "Y4NGZ Outline Halo Scene");
                _haloMaterial.SetTexture(SceneId, _sceneTexture);
            }
        }

        private static RenderTexture CreateTexture(RenderTexture texture, string name)
        {
            texture.name = name;
            texture.hideFlags = HideFlags.HideAndDontSave;
            texture.filterMode = FilterMode.Point;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.Create();
            return texture;
        }

        private static void ReleaseTexture(ref RenderTexture texture)
        {
            if (texture != null)
            {
                texture.Release();
                Destroy(texture);
            }

            texture = null;
        }

        private static Vector4 SrgbVector(byte[] rgb)
        {
            return new Vector4(rgb[0] / 255f, rgb[1] / 255f, rgb[2] / 255f, 1f);
        }

        public sealed class Y4NGZHDRPOutlinePass : CustomPass
        {
            internal OutlineEffect Owner;

            public override void Execute(CustomPassContext ctx)
            {
                OutlineEffect owner = Owner;
                if (owner == null || ctx.cmd == null || ctx.hdCamera == null)
                    return;

                if (ctx.hdCamera.camera != owner._camera)
                    return;

                owner.Render(ctx);
            }
        }
    }
}
