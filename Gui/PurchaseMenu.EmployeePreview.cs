using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using GameNetcodeStuff;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Y4NGZUpgrades.Gui;

public partial class PurchaseMenu
{
    // Persistent right-side employee render. ONE Y4NGZ-owned rig (camera +
    // spotlight + render texture + player clone) drives the preview for every
    // tab - upgrades, suits, cosmetics and emotes all show the same character.
    // Rig parameters mirror TooManyEmotes' AnimationPreviewer, the known-good
    // way to render a player clone under LC's HDRP pipeline (perspective
    // CameraType.Preview camera, plain spotlight, isolated layer). Layer 23
    // matches TME's render layer; the two rigs sit 200m apart vertically so
    // neither camera (far clip <= 10) can ever see the other's model, and
    // each spotlight (range 40) only reaches its own rig.
    private const int EmployeePreviewLayer = 23;
    private const float EmployeePreviewRenderInterval = 1f / 30f;
    private static readonly Vector3 EmployeePreviewOrigin = new Vector3(0f, -1200f, 0f);
    private static RenderTexture       _employeePreviewTexture;
    private static GameObject          _employeePreviewRoot;
    private static Camera              _employeePreviewCamera;
    private static Light               _employeePreviewSpotlight;
    private static EmployeePreviewTicker _employeePreviewTicker;
    private static Mesh                _employeePreviewBakeMesh;
    // The big preview's figure lives for this lobby; MenuController's close sweep skips readonly fields.
    private static readonly PreviewFigure _employeePreviewFigure = new PreviewFigure("EmployeePreviewModel");
    private static readonly HashSet<Type> _previewRejectedReplacementTypes = new();
    // The selected emote's pose source, mirrored onto the big preview's figure only.
    private static readonly List<(Transform src, Transform dst)> _previewEmoteBonePairs = new();
    private static Animator      _previewEmoteAnimatorSource;
    private static Transform     _previewEmoteSourceSpine;
    private static bool          _employeePreviewWarned;
    private static float         _employeePreviewYawOffset;
    private static float         _employeePreviewLastDragTime = -100f;
    private static float         _nextEmployeePreviewRenderAt;
    private static float         _employeePreviewCurrentYaw = 180f;
    private static float         _previewViewportAspect = PlayerPreviewFraming.DefaultViewportWidth / PlayerPreviewFraming.DefaultViewportHeight;
    private static object        _lastBoundedEmote;
    private static readonly List<PreviewLocalBounds> _previewRendererBoundsScratch = new();

    // One posed player clone and what built it. The big preview keeps one for the lobby and
    // re-poses it every tick; a suit card picture builds one, renders it once and
    // releases it.
    private sealed class PreviewFigure
    {
        internal readonly string ModelName;
        internal GameObject Model;
        internal SkinnedMeshRenderer BodyMesh;    // clone's LOD1
        internal SkinnedMeshRenderer SourceMesh;  // player.thisPlayerModel
        internal PlayerControllerB SourcePlayer;  // clone source, for per-tick liveness checks
        internal Transform SourceVest;
        internal Transform SpineRoot;
        // ModelReplacementAPI mode. An MRAPI suit does not re-skin the scavenger:
        // it hides it and drives a separate replacement body that is a ROOT scene
        // object, not a child of the player. Cloning the player therefore yields
        // the hidden vanilla mesh, and pasting the suit material onto it smears a
        // texture authored for a completely different UV layout across it. For such
        // a suit the figure clones the replacement model instead and poses it from a
        // hidden vanilla skeleton. False => everything below is the vanilla path.
        internal bool UsesReplacement;
        internal int SuitId = -1;
        internal Type ReplacementType;
        internal Transform ReplacementCloneRoot;
        internal Transform ModelTransformRef;
        internal Transform AvatarHips;
        internal Vector3 RootPositionOffset;
        internal readonly List<PreviewAvatarBoneBinding> AvatarBoneBindings = new();
        internal readonly List<PreviewCustomCosmeticBinding> CustomCosmeticBindings = new();
        internal readonly List<Material> CreatedMaterials = new();
        // Pose mirroring: copies localRotation from the real player's spine bone
        // chain onto the clone's, so the figure idles/crouches like the live
        // character without needing its own Animator.
        internal readonly List<(Transform src, Transform dst)> BonePairs = new();
        internal PreviewLocalBounds RestingBounds = PreviewLocalBounds.Default;
        internal PreviewLocalBounds ActiveBounds = PreviewLocalBounds.Default;
        internal bool HasBounds;

        internal PreviewFigure(string modelName)
        {
            ModelName = modelName;
        }

        internal PreviewLocalBounds FramingBounds => HasBounds ? ActiveBounds : PreviewLocalBounds.Default;

        // Drops the ModelReplacementAPI state after a failed replacement build, so the vanilla path
        // can build into the same holder.
        internal void ClearReplacementState()
        {
            UsesReplacement = false;
            ReplacementCloneRoot = null;
            ModelTransformRef = null;
            AvatarHips = null;
            AvatarBoneBindings.Clear();
            CustomCosmeticBindings.Clear();
            BonePairs.Clear();
        }

        internal void ReleaseCreatedMaterials()
        {
            for (int i = 0; i < CreatedMaterials.Count; i++)
            {
                Material mat = CreatedMaterials[i];
                if (mat != null)
                    Object.Destroy(mat);
            }
            CreatedMaterials.Clear();
        }

        // Destroys the model and the materials made for it and forgets everything that built it.
        internal void Release()
        {
            if (Model != null)
            {
                Model.SetActive(false);
                Object.Destroy(Model);
            }
            ReleaseCreatedMaterials();
            Model = null;
            BodyMesh = null;
            SourceMesh = null;
            SourcePlayer = null;
            SourceVest = null;
            SpineRoot = null;
            SuitId = -1;
            ReplacementType = null;
            RootPositionOffset = Vector3.zero;
            ClearReplacementState();
            RestingBounds = PreviewLocalBounds.Default;
            ActiveBounds = PreviewLocalBounds.Default;
            HasBounds = false;
        }
    }

    private struct PreviewAvatarBoneBinding
    {
        public Transform PreviewVanillaBone;
        public Transform AvatarBone;
        public Quaternion RotationOffset;
    }

    private struct PreviewCustomCosmeticBinding
    {
        public Transform CosmeticTransform;
        public Transform AvatarBone;
        public Vector3 PositionOffset;
        public Quaternion EffectiveRotationOffset;
    }

    private struct CapturedBoneOffsetInfo
    {
        public Quaternion Offset;
        public bool RenderMcc;
        public Vector3 MccPosition;
        public Quaternion MccRotation;
    }

    private static readonly (string lcName, HumanBodyBones humanBone)[] PreviewModelToAvatarBones =
    {
        ("spine", HumanBodyBones.Hips),
        ("spine.001", HumanBodyBones.Spine),
        ("shoulder.L", HumanBodyBones.LeftShoulder),
        ("arm.L_upper", HumanBodyBones.LeftUpperArm),
        ("arm.L_lower", HumanBodyBones.LeftLowerArm),
        ("hand.L", HumanBodyBones.LeftHand),
        ("finger5.L", HumanBodyBones.LeftLittleProximal),
        ("finger5.L.001", HumanBodyBones.LeftLittleIntermediate),
        ("finger4.L", HumanBodyBones.LeftRingProximal),
        ("finger4.L.001", HumanBodyBones.LeftRingIntermediate),
        ("finger3.L", HumanBodyBones.LeftMiddleProximal),
        ("finger3.L.001", HumanBodyBones.LeftMiddleIntermediate),
        ("finger2.L", HumanBodyBones.LeftIndexProximal),
        ("finger2.L.001", HumanBodyBones.LeftIndexIntermediate),
        ("finger1.L", HumanBodyBones.LeftThumbProximal),
        ("finger1.L.001", HumanBodyBones.LeftThumbDistal),
        ("shoulder.R", HumanBodyBones.RightShoulder),
        ("arm.R_upper", HumanBodyBones.RightUpperArm),
        ("arm.R_lower", HumanBodyBones.RightLowerArm),
        ("hand.R", HumanBodyBones.RightHand),
        ("finger5.R", HumanBodyBones.RightLittleProximal),
        ("finger5.R.001", HumanBodyBones.RightLittleIntermediate),
        ("finger4.R", HumanBodyBones.RightRingProximal),
        ("finger4.R.001", HumanBodyBones.RightRingIntermediate),
        ("finger3.R", HumanBodyBones.RightMiddleProximal),
        ("finger3.R.001", HumanBodyBones.RightMiddleIntermediate),
        ("finger2.R", HumanBodyBones.RightIndexProximal),
        ("finger2.R.001", HumanBodyBones.RightIndexIntermediate),
        ("finger1.R", HumanBodyBones.RightThumbProximal),
        ("finger1.R.001", HumanBodyBones.RightThumbDistal),
        ("spine.004", HumanBodyBones.Head),
        ("thigh.L", HumanBodyBones.LeftUpperLeg),
        ("shin.L", HumanBodyBones.LeftLowerLeg),
        ("foot.L", HumanBodyBones.LeftFoot),
        ("toe.L", HumanBodyBones.LeftToes),
        ("thigh.R", HumanBodyBones.RightUpperLeg),
        ("shin.R", HumanBodyBones.RightLowerLeg),
        ("foot.R", HumanBodyBones.RightFoot),
        ("toe.R", HumanBodyBones.RightToes),
    };

    private sealed class EmployeePreviewTicker : MonoBehaviour
    {
        // LateUpdate so the real player's Animator + IK have already posed
        // the source bones this frame before we mirror them onto the clone.
        // At most one suit card picture follows the big preview's render.
        private void LateUpdate()
        {
            TickEmployeePreview();
            SyncEmployeePreviewViewport(renderImmediately: false);
            RenderEmployeePreviewIfDue();
            RenderNextSuitPictureIfDue();
        }

        private void OnDestroy()
        {
            if (ReferenceEquals(_employeePreviewTicker, this))
                ReleaseEmployeePreviewResources();
        }
    }

    private sealed class PlayerPreviewDragHandler : MonoBehaviour, IBeginDragHandler, IDragHandler
    {
        public void OnBeginDrag(PointerEventData eventData)
        {
            _employeePreviewLastDragTime = Time.unscaledTime;
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (eventData == null) return;
            RotateEmployeePreview(eventData.delta.x);
        }
    }

    private static void RotateEmployeePreview(float deltaX)
    {
        _employeePreviewLastDragTime = Time.unscaledTime;
        _employeePreviewYawOffset = Mathf.Repeat(_employeePreviewYawOffset - deltaX * 0.42f, 360f);
    }

    private static Texture TryGetEmployeePreviewTexture()
    {
        try
        {
            if (!MenuController.IsOpen)
            {
                HideEmployeePreview();
                return null;
            }

            EnsureEmployeePreviewScene();
            SetEmployeePreviewPipelineActive(true);
            RefreshEmployeePreviewModel(force: false);
            return _employeePreviewFigure.Model != null ? _employeePreviewTexture : null;
        }
        catch (Exception e)
        {
            WarnEmployeePreview(e);
            return null;
        }
    }

    private static void WarnEmployeePreview(Exception e)
    {
        if (_employeePreviewWarned) return;
        _employeePreviewWarned = true;
        Plugin.CustomLogger?.LogWarning($"[Y4NGZMenu] Employee preview failed: {e.Message}");
    }

    // A preview fault leaves the menu usable; its visible lookup retries and shows FEED OFFLINE on failure.
    private static void GuardEmployeePreview(Action step)
    {
        try { step(); }
        catch (Exception e)
        {
            WarnEmployeePreview(e);
            ReleaseEmployeePreview();
        }
        finally { SetEmployeePreviewPipelineActive(false); }
    }

    private static void EnsureEmployeePreviewScene()
    {
        using var timing = PlayerMenuTiming.Step("preview rig and render target");
        EnsureEmployeePreviewRenderTexture();

        if (_employeePreviewRoot == null)
        {
            _employeePreviewRoot = new GameObject("Y4NGZ_EmployeePreviewRig");
            _employeePreviewRoot.transform.position = EmployeePreviewOrigin;
            _employeePreviewTicker = _employeePreviewRoot.AddComponent<EmployeePreviewTicker>();
            _employeePreviewTicker.enabled = false;

            // Perspective CameraType.Preview skips HDRP scene exposure/post so the isolated
            // layer renders with predictable tone; distance and FOV come from PlayerPreviewFraming.
            var camGo = new GameObject("EmployeePreviewCamera");
            camGo.transform.SetParent(_employeePreviewRoot.transform, false);
            camGo.layer = EmployeePreviewLayer;

            _employeePreviewCamera = camGo.AddComponent<Camera>();
            _employeePreviewCamera.cameraType = CameraType.Preview;
            _employeePreviewCamera.clearFlags = CameraClearFlags.SolidColor;
            _employeePreviewCamera.cullingMask = 1 << EmployeePreviewLayer;
            _employeePreviewCamera.fieldOfView = PlayerPreviewFraming.PortraitFovDegrees;
            _employeePreviewCamera.aspect = _previewViewportAspect;
            _employeePreviewCamera.nearClipPlane = 0.05f;
            _employeePreviewCamera.farClipPlane = 24f;
            _employeePreviewCamera.allowHDR = false;
            _employeePreviewCamera.allowMSAA = false;
            _employeePreviewCamera.targetTexture = _employeePreviewTexture;
            _employeePreviewCamera.enabled = false;

            // Spotlight parented to the rig root and held 3m in front of the framed model center
            // so HDRP inverse-square illuminance stays constant across camera framing distances.
            var lightGo = new GameObject("EmployeePreviewSpotlight");
            lightGo.transform.SetParent(_employeePreviewRoot.transform, false);
            lightGo.layer = EmployeePreviewLayer;
            _employeePreviewSpotlight = lightGo.AddComponent<Light>();
            _employeePreviewSpotlight.type = LightType.Spot;
            _employeePreviewSpotlight.intensity = 50f;
            _employeePreviewSpotlight.range = 40f;
            _employeePreviewSpotlight.innerSpotAngle = 100f;
            _employeePreviewSpotlight.spotAngle = 120f;
        }
        else if (_employeePreviewCamera != null)
        {
            _employeePreviewCamera.targetTexture = _employeePreviewTexture;
            _employeePreviewCamera.fieldOfView = PlayerPreviewFraming.PortraitFovDegrees;
            _employeePreviewCamera.aspect = _previewViewportAspect;
            _employeePreviewCamera.enabled = false;
        }

        if (_employeePreviewSpotlight == null && _employeePreviewRoot != null)
        {
            Transform lightTransform = _employeePreviewRoot.transform.Find("EmployeePreviewSpotlight");
            if (lightTransform != null)
                _employeePreviewSpotlight = lightTransform.GetComponent<Light>();
        }

        if (_employeePreviewTicker == null && _employeePreviewRoot != null)
            _employeePreviewTicker = _employeePreviewRoot.GetComponent<EmployeePreviewTicker>();

        ApplyEmployeePreviewCameraFraming(_employeePreviewCurrentYaw);
    }

    private static void EnsureEmployeePreviewRenderTexture()
    {
        TryReadPreviewViewportMetrics(out float rectWidth, out float rectHeight, out float pixelScale);
        PreviewRenderTargetSpec spec = PlayerPreviewFraming.SolveRenderTarget(rectWidth, rectHeight, pixelScale);
        _previewViewportAspect = spec.CameraAspect;

        bool recreate = _employeePreviewTexture == null
            || !_employeePreviewTexture.IsCreated()
            || PlayerPreviewFraming.ShouldRecreateRenderTexture(
                _employeePreviewTexture.width,
                _employeePreviewTexture.height,
                spec,
                _inspectorPreviewResize != null && _inspectorPreviewResize.Running);

        if (recreate)
        {
            ReleaseEmployeePreviewTexture();
            _employeePreviewTexture = new RenderTexture(spec.Width, spec.Height, 24, RenderTextureFormat.ARGB32)
            {
                name = "Y4NGZ_EmployeePreviewRT",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            _employeePreviewTexture.Create();
            _nextEmployeePreviewRenderAt = 0f;
        }

        if (_employeePreviewCamera != null)
        {
            _employeePreviewCamera.targetTexture = _employeePreviewTexture;
            _employeePreviewCamera.aspect = _previewViewportAspect;
            _employeePreviewCamera.fieldOfView = PlayerPreviewFraming.PortraitFovDegrees;
        }

        if (_inspector?.PlayerPreviewTexture != null && _employeePreviewFigure.Model != null)
        {
            if (_inspector.PlayerPreviewTexture.texture != _employeePreviewTexture)
                _inspector.PlayerPreviewTexture.texture = _employeePreviewTexture;
            if (!_inspector.PlayerPreviewTexture.gameObject.activeSelf)
                _inspector.PlayerPreviewTexture.gameObject.SetActive(true);
            if (_inspector.PreviewOffline != null && _inspector.PreviewOffline.gameObject.activeSelf)
                _inspector.PreviewOffline.gameObject.SetActive(false);
        }
    }

    private static bool TryReadPreviewViewportMetrics(
        out float rectWidth,
        out float rectHeight,
        out float pixelScale)
    {
        RectTransform rectTransform = _inspector?.PlayerPreviewTexture != null
            ? _inspector.PlayerPreviewTexture.rectTransform
            : _inspector?.PreviewSurface != null
                ? _inspector.PreviewSurface.rectTransform
                : null;

        if (rectTransform == null)
        {
            rectWidth = PlayerPreviewFraming.DefaultViewportWidth;
            rectHeight = PlayerPreviewFraming.DefaultViewportHeight;
            pixelScale = 1f;
            return false;
        }

        Rect rect = rectTransform.rect;
        rectWidth = rect.width;
        rectHeight = rect.height;
        pixelScale = PreviewPixelScale(rectTransform);
        return rectWidth > 1f && rectHeight > 1f;
    }

    // Screen pixels per menu unit at a UI rect.
    private static float PreviewPixelScale(RectTransform rectTransform)
    {
        float scale = Mathf.Abs(rectTransform.lossyScale.x);
        if (!float.IsFinite(scale) || scale <= 0.05f)
            scale = Screen.height > 0 ? Screen.height / 1080f : 1f;
        return scale;
    }

    internal static void SyncEmployeePreviewViewport(bool renderImmediately)
    {
        if (!MenuController.IsOpen || _employeePreviewRoot == null)
            return;

        EnsureEmployeePreviewRenderTexture();
        ApplyEmployeePreviewCameraFraming(_employeePreviewCurrentYaw);
        if (renderImmediately && _employeePreviewFigure.Model != null)
        {
            _nextEmployeePreviewRenderAt = 0f;
            RenderEmployeePreviewIfDue();
        }
    }

    private static void ApplyEmployeePreviewCameraFraming(float yawDegrees)
    {
        if (_employeePreviewCamera == null)
            return;

        PreviewCameraFrame frame = PlayerPreviewFraming.SolveCameraFrame(
            _employeePreviewFigure.FramingBounds, _previewViewportAspect, yawDegrees);

        _employeePreviewCamera.fieldOfView = frame.FieldOfView;
        _employeePreviewCamera.aspect = frame.Aspect;
        _employeePreviewCamera.nearClipPlane = frame.NearClip;
        _employeePreviewCamera.farClipPlane = frame.FarClip;
        _employeePreviewCamera.transform.localPosition = new Vector3(frame.CameraX, frame.CameraY, frame.CameraZ);
        _employeePreviewCamera.transform.localRotation = Quaternion.identity;

        if (_employeePreviewSpotlight != null)
        {
            _employeePreviewSpotlight.transform.localPosition =
                new Vector3(frame.SpotlightX, frame.SpotlightY, frame.SpotlightZ);
            _employeePreviewSpotlight.transform.localRotation = Quaternion.identity;
        }
    }

    private static void ReleaseEmployeePreviewTexture()
    {
        if (_employeePreviewCamera != null && ReferenceEquals(_employeePreviewCamera.targetTexture, _employeePreviewTexture))
            _employeePreviewCamera.targetTexture = null;

        if (_inspector?.PlayerPreviewTexture != null
            && ReferenceEquals(_inspector.PlayerPreviewTexture.texture, _employeePreviewTexture))
        {
            _inspector.PlayerPreviewTexture.texture = null;
        }

        if (_employeePreviewTexture != null)
        {
            DestroyRenderTexture(_employeePreviewTexture);
            _employeePreviewTexture = null;
        }
    }

    private static void DestroyRenderTexture(RenderTexture texture)
    {
        if (texture == null)
            return;
        if (ReferenceEquals(RenderTexture.active, texture))
            RenderTexture.active = null;
        texture.Release();
        Object.Destroy(texture);
    }

    private static void ReleaseEmployeePreviewResources()
    {
        ReleaseEmployeePreviewModel();
        ReleaseEmployeePreviewTexture();
        ReleaseSuitPictures();
        if (_employeePreviewBakeMesh != null)
        {
            Object.Destroy(_employeePreviewBakeMesh);
            _employeePreviewBakeMesh = null;
        }
    }

    // The colour a preview render clears to: the colour its backing UI part shows, composited over
    // black, read at render time. Alpha 0, so where alpha survives the part itself shows through.
    private static Color PreviewBackdrop(Graphic backing)
    {
        bool shown = backing != null && backing.isActiveAndEnabled;
        Color color = shown ? backing.color : Color.clear;
        var (r, g, b, a) = PlayerPreviewFraming.BackdropClearColor(shown, color.r, color.g, color.b, color.a);
        return new Color(r, g, b, a);
    }

    internal static void HideEmployeePreview()
    {
        SetEmployeePreviewPipelineActive(false);
        ReleaseEmployeePreviewTexture();
        ReleaseSuitPictures();
        // A ModelReplacementAPI figure is rebuilt on the next open, so a vest changed while closed shows.
        if (_employeePreviewFigure.UsesReplacement)
            ReleaseEmployeePreviewModel();
    }

    private static void PrepareEmployeePreviewRig()
    {
        EnsureEmployeePreviewScene();
        SetEmployeePreviewPipelineActive(false);
    }

    private static void WarmEmployeePreviewRender()
    {
        if (_employeePreviewRoot == null || _employeePreviewFigure.Model == null) return;
        _employeePreviewRoot.SetActive(true);
        try { RenderEmployeePreview(); }
        finally { SetEmployeePreviewPipelineActive(false); }
    }

    internal static void ReleaseEmployeePreview()
    {
        SetEmployeePreviewPipelineActive(false);
        ReleaseEmployeePreviewResources();
        GameObject root = _employeePreviewRoot;
        _employeePreviewTicker = null;
        _employeePreviewCamera = null;
        _employeePreviewSpotlight = null;
        _employeePreviewRoot = null;
        if (root != null) Object.Destroy(root);
    }

    private static void SetEmployeePreviewPipelineActive(bool active)
    {
        if (!active)
        {
            if (_employeePreviewCamera != null)
                _employeePreviewCamera.enabled = false;
            if (_employeePreviewTicker != null)
                _employeePreviewTicker.enabled = false;
            if (_employeePreviewRoot != null)
                _employeePreviewRoot.SetActive(false);
            _nextEmployeePreviewRenderAt = 0f;
            return;
        }

        bool wasActive = _employeePreviewRoot != null
            && _employeePreviewRoot.activeSelf
            && _employeePreviewTicker != null
            && _employeePreviewTicker.enabled;

        if (_employeePreviewRoot != null && !_employeePreviewRoot.activeSelf)
            _employeePreviewRoot.SetActive(true);

        if (_employeePreviewTicker == null && _employeePreviewRoot != null)
            _employeePreviewTicker = _employeePreviewRoot.GetComponent<EmployeePreviewTicker>();
        if (_employeePreviewTicker != null)
            _employeePreviewTicker.enabled = true;

        if (_employeePreviewCamera != null)
        {
            _employeePreviewCamera.targetTexture = _employeePreviewTexture;
            _employeePreviewCamera.enabled = false;
        }

        if (!wasActive)
            _nextEmployeePreviewRenderAt = 0f;
    }

    private static int ResolveTargetPreviewSuitId(PlayerControllerB player)
    {
        int fallback = player != null ? player.currentSuitID : 0;
        if (!MenuController.IsOpen
            || location != nameof(showPlayerLevel)
            || _activeCosCategory != CosCatSuits
            || _selectedSuitId < 0
            || (_suitCompare != null && _suitCompare.ShowWorn))
        {
            return fallback;
        }

        var unlockables = StartOfRound.Instance?.unlockablesList?.unlockables;
        if (unlockables == null
            || _selectedSuitId >= unlockables.Count
            || unlockables[_selectedSuitId]?.suitMaterial == null)
        {
            return fallback;
        }

        return _selectedSuitId;
    }

    private static Material ResolvePreviewSuitMaterial(PlayerControllerB player, int suitId)
    {
        var unlockables = StartOfRound.Instance?.unlockablesList?.unlockables;
        if (unlockables != null
            && suitId >= 0
            && suitId < unlockables.Count
            && unlockables[suitId]?.suitMaterial != null)
        {
            return unlockables[suitId].suitMaterial;
        }

        return player != null && player.thisPlayerModel != null
            ? player.thisPlayerModel.sharedMaterial
            : null;
    }

    private static string ResolveSuitUnlockableName(int suitId)
    {
        var unlockables = StartOfRound.Instance?.unlockablesList?.unlockables;
        if (unlockables != null && suitId >= 0 && suitId < unlockables.Count)
            return unlockables[suitId]?.unlockableName ?? string.Empty;
        return string.Empty;
    }

    private static PlayerControllerB LocalPreviewPlayer() =>
        GameNetworkManager.Instance?.localPlayerController
        ?? StartOfRound.Instance?.localPlayerController;

    private static void RefreshEmployeePreviewModel(bool force)
    {
        PreviewFigure figure = _employeePreviewFigure;
        if (!force && figure.Model != null)
            return;

        using var timing = PlayerMenuTiming.Step("preview model clone and materials");

        ReleaseEmployeePreviewModel();
        if (_employeePreviewRoot == null)
            return;

        var player = LocalPreviewPlayer();
        if (player == null || player.thisPlayerModel == null)
            return;

        _employeePreviewCurrentYaw = 180f;
        if (!BuildPreviewFigure(figure, _employeePreviewRoot.transform, Vector3.zero, player,
                ResolveTargetPreviewSuitId(player), mirrorSelectedEmote: true))
        {
            ReleaseEmployeePreviewModel();
            return;
        }

        _lastBoundedEmote = _previewingEmote;
        figure.SourceVest = LivePreviewVest(player);
        ApplyEmployeePreviewCameraFraming(_employeePreviewCurrentYaw);
    }

    private static Transform LivePreviewVest(PlayerControllerB player)
    {
        if (player == null) return null;
        GameObject replacement = TryGetLocalReplacementModel(player);
        Transform vest = replacement != null ? FindDeepChildContaining(replacement.transform, "Y4NGZ_DondaVestWorn") : null;
        return vest != null ? vest : FindDeepChildContaining(player.transform, "Y4NGZ_DondaVestWorn");
    }

    // Builds figure.Model under parent at localPosition, dressed in suitId: the ModelReplacementAPI body
    // when that suit has one that builds, else the scavenger in the suit's material; with the
    // MoreCompany cosmetics and the vest the live player wears; posed from the live player, or from the
    // emote being previewed when mirrorSelectedEmote is set; bounds measured. False leaves a
    // half-built figure for the caller to release.
    private static bool BuildPreviewFigure(
        PreviewFigure figure,
        Transform parent,
        Vector3 localPosition,
        PlayerControllerB player,
        int suitId,
        bool mirrorSelectedEmote)
    {
        string suitName = ResolveSuitUnlockableName(suitId);
        Type replacementType = ResolveSuitReplacementType(player, suitId, suitName);

        // Model holder faces -Z; PlayerPreviewFraming places the camera and spotlight along -Z
        // from the measured visual bounds.
        figure.Model = new GameObject(figure.ModelName);
        figure.Model.transform.SetParent(parent, false);
        figure.Model.transform.localPosition = localPosition;
        figure.Model.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);

        if (replacementType != null)
        {
            if (BuildCustomSuitPreviewModel(figure, player, suitId, suitName, replacementType, mirrorSelectedEmote))
            {
                figure.SuitId = suitId;
                figure.ReplacementType = replacementType;
                return true;
            }

            DestroyChildrenExcept(figure.Model.transform);
            figure.ReleaseCreatedMaterials();
            figure.ClearReplacementState();
            _previewRejectedReplacementTypes.Add(replacementType);
            if (!_employeePreviewReplacementWarned)
            {
                _employeePreviewReplacementWarned = true;
                Plugin.CustomLogger?.LogWarning(
                    $"[Y4NGZMenu] ModelReplacementAPI suit '{suitName}' ({replacementType.Name}) " +
                    "could not be built for preview - falling back to the vanilla employee preview.");
            }
        }

        return BuildVanillaPreviewFigure(figure, player, suitId);
    }

    private static bool BuildVanillaPreviewFigure(PreviewFigure figure, PlayerControllerB player, int suitId)
    {
        Transform srcScavengerRoot = player.transform.Find("ScavengerModel");
        if (srcScavengerRoot == null)
            return false;

        // Clone ScavengerModel directly under a clean wrapper rather than player.gameObject so
        // root-level player components (e.g. ModelReplacement.ViewStateManager) never run Awake().
        var clone = new GameObject("EmployeePreviewClone");
        clone.transform.SetParent(figure.Model.transform, false);
        clone.transform.localPosition = Vector3.zero;
        clone.transform.localRotation = Quaternion.identity;
        clone.transform.localScale = Vector3.one;

        GameObject modelGo = Object.Instantiate(srcScavengerRoot.gameObject, clone.transform, false);
        modelGo.name = "ScavengerModel";
        Transform model   = modelGo.transform;
        Transform metarig = model.Find("metarig");
        Transform spine   = metarig != null ? metarig.Find("spine") : null;
        if (spine == null)
            return false;

        // Prune everything that isn't the visible body: the model keeps only
        // LOD1 + metarig, the metarig keeps only the spine bone chain. Same
        // recipe as TooManyEmotes' AnimationPreviewer.
        DestroyChildrenExcept(model, "LOD1", "metarig");
        DestroyChildrenExcept(metarig, "spine");

        // The source player carries MoreCompany cosmetic instances parented
        // to its bones (hidden for the local player). Clear the cloned ghosts
        // before re-applying the live selection below.
        ClearCloneCosmetics(clone);

        StripCloneToRenderComponents(clone);

        figure.BodyMesh = null;
        foreach (var renderer in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (renderer.name != "LOD1") continue;
            figure.BodyMesh = renderer;
            break;
        }
        if (figure.BodyMesh == null)
            return false;

        // The local player's body mesh is ShadowsOnly so you don't see your
        // own model in first person - flip the clone to a normal mesh.
        figure.BodyMesh.gameObject.SetActive(true);
        figure.BodyMesh.enabled = true;
        figure.BodyMesh.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
        figure.BodyMesh.updateWhenOffscreen = true;
        Material targetSuitMaterial = ResolvePreviewSuitMaterial(player, suitId);
        if (targetSuitMaterial != null)
            figure.BodyMesh.sharedMaterial = targetSuitMaterial;

        ApplyMoreCompanyCosmeticsToPreview(metarig.gameObject);
        EnsureDondaVestOnVanillaPreview(player, clone, spine);

        SetLayerRecursively(figure.Model, EmployeePreviewLayer);

        figure.SourceMesh   = player.thisPlayerModel;
        figure.SourcePlayer = player;
        figure.SuitId       = suitId;
        figure.ReplacementType = null;
        Transform srcMetarig = player.transform.Find("ScavengerModel/metarig");
        Transform srcSpine   = srcMetarig != null ? srcMetarig.Find("spine") : null;
        figure.SpineRoot = spine;
        figure.BonePairs.Clear();
        if (srcSpine != null)
        {
            BuildPreviewBonePairs(srcSpine, spine, figure.BonePairs);
            CopyPreviewPose(figure.BonePairs);
        }

        MeasureFigureBounds(figure);
        return true;
    }

    // Strip behaviour - keep transforms and render components only. The clone
    // is posed by mirroring a live hierarchy each tick, so even the Animator
    // goes. On the ModelReplacementAPI path this is also what keeps the clone
    // out of MRAPI's own per-frame posing and ViewStateManager layer/shadow
    // work, which would otherwise fight the preview rig every frame.
    private static void StripCloneToRenderComponents(GameObject clone)
    {
        if (clone == null) return;
        foreach (var component in clone.GetComponentsInChildren<Component>(true))
        {
            if (component is Transform
                || component is SkinnedMeshRenderer
                || component is MeshRenderer
                || component is MeshFilter)
                continue;
            // An early open can activate this clone before deferred destruction runs.
            if (component is Behaviour behaviour) behaviour.enabled = false;
            if (component is AudioSource audio) { audio.playOnAwake = false; audio.Stop(); }
            if (component is ParticleSystem particles)
            {
                var main = particles.main;
                main.playOnAwake = false;
                particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
            Object.Destroy(component);
        }
    }

    // - ModelReplacementAPI (optional, reflection only) -
    private static bool       _mrapiResolved;
    private static bool       _mrapiFailed;
    private static Type       _mrapiApiType;              // ModelReplacement.ModelReplacementAPI
    private static FieldInfo  _mrapiReplacementsDictField; // RegisteredModelReplacements
    private static FieldInfo  _mrapiOverrideTypeField;     // RegisteredModelReplacementOverride
    private static FieldInfo  _mrapiDefaultTypeField;      // RegisteredModelReplacementDefault
    private static FieldInfo  _mrapiExceptionsListField;   // RegisteredModelReplacementExceptions
    private static Type       _mrapiBodyType;             // ModelReplacement.BodyReplacementBase
    private static FieldInfo  _mrapiModelField;           // BodyReplacementBase.replacementModel
    private static FieldInfo  _mrapiDontConvertField;     // BodyReplacementBase.DontConvertUnsupportedShaders
    private static FieldInfo  _mrapiCosmeticManagerField; // BodyReplacementBase.cosmeticManager
    private static PropertyInfo _mrapiSuitNameProp;       // BodyReplacementBase.suitName
    private static MethodInfo _mrapiLoadAssetsMethod;     // BodyReplacementBase.LoadAssetsAndReturnModel
    private static Type       _mrapiOffsetBuilderType;    // ModelReplacement.AvatarBodyUpdater.OffsetBuilder
    private static FieldInfo  _mrapiRootPosOffsetField;   // OffsetBuilder.rootPositionOffset
    private static FieldInfo  _mrapiRootScaleField;       // OffsetBuilder.rootScale
    private static Type       _mrapiRotationOffsetType;   // ModelReplacement.AvatarBodyUpdater.RotationOffset
    private static FieldInfo  _mrapiRotOffsetQuatField;   // RotationOffset.offset
    private static FieldInfo  _mrapiRenderMccField;       // RotationOffset.RenderMCC
    private static FieldInfo  _mrapiMccPosField;          // RotationOffset.MCCPosition
    private static FieldInfo  _mrapiMccRotField;          // RotationOffset.MCCRotation
    private static Type       _mrapiMaterialHelperType;   // ModelReplacement.Scripts.MaterialHelper
    private static object     _mrapiMaterialHelperInstance;
    private static MethodInfo _mrapiGetReplacementMatMethod;
    private static FieldInfo  _mrapiCosmeticInstancesField; // MoreCompanyCosmeticManager.cosmeticInstances
    private static bool       _employeePreviewReplacementWarned;

    private static bool ResolveModelReplacementReflection()
    {
        if (_mrapiFailed) return false;
        if (_mrapiResolved) return _mrapiBodyType != null && _mrapiLoadAssetsMethod != null;
        _mrapiResolved = true;

        try
        {
            if (!BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("meow.ModelReplacementAPI"))
                return false;

            Assembly asm = null;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.GetName().Name == "ModelReplacementAPI") { asm = a; break; }
            }
            if (asm == null) return false;

            const BindingFlags StaticAll = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            const BindingFlags InstanceAll = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            _mrapiApiType = asm.GetType("ModelReplacement.ModelReplacementAPI", false);
            if (_mrapiApiType != null)
            {
                _mrapiReplacementsDictField = _mrapiApiType.GetField("RegisteredModelReplacements", StaticAll);
                _mrapiOverrideTypeField     = _mrapiApiType.GetField("RegisteredModelReplacementOverride", StaticAll);
                _mrapiDefaultTypeField      = _mrapiApiType.GetField("RegisteredModelReplacementDefault", StaticAll);
                _mrapiExceptionsListField   = _mrapiApiType.GetField("RegisteredModelReplacementExceptions", StaticAll);
            }

            _mrapiBodyType = asm.GetType("ModelReplacement.BodyReplacementBase", false);
            if (_mrapiBodyType != null)
            {
                _mrapiModelField           = _mrapiBodyType.GetField("replacementModel", InstanceAll);
                _mrapiDontConvertField     = _mrapiBodyType.GetField("DontConvertUnsupportedShaders", InstanceAll);
                _mrapiCosmeticManagerField = _mrapiBodyType.GetField("cosmeticManager", InstanceAll);
                _mrapiSuitNameProp         = _mrapiBodyType.GetProperty("suitName", InstanceAll);
                _mrapiLoadAssetsMethod     = _mrapiBodyType.GetMethod("LoadAssetsAndReturnModel", InstanceAll, null, Type.EmptyTypes, null);
            }

            _mrapiOffsetBuilderType = asm.GetType("ModelReplacement.AvatarBodyUpdater.OffsetBuilder", false);
            if (_mrapiOffsetBuilderType != null)
            {
                _mrapiRootPosOffsetField = _mrapiOffsetBuilderType.GetField("rootPositionOffset", InstanceAll);
                _mrapiRootScaleField     = _mrapiOffsetBuilderType.GetField("rootScale", InstanceAll);
            }

            _mrapiRotationOffsetType = asm.GetType("ModelReplacement.AvatarBodyUpdater.RotationOffset", false);
            if (_mrapiRotationOffsetType != null)
            {
                _mrapiRotOffsetQuatField = _mrapiRotationOffsetType.GetField("offset", InstanceAll);
                _mrapiRenderMccField     = _mrapiRotationOffsetType.GetField("RenderMCC", InstanceAll);
                _mrapiMccPosField        = _mrapiRotationOffsetType.GetField("MCCPosition", InstanceAll);
                _mrapiMccRotField        = _mrapiRotationOffsetType.GetField("MCCRotation", InstanceAll);
            }

            _mrapiMaterialHelperType = asm.GetType("ModelReplacement.Scripts.MaterialHelper", false);
            if (_mrapiMaterialHelperType != null)
            {
                _mrapiMaterialHelperInstance = Activator.CreateInstance(_mrapiMaterialHelperType);
                _mrapiGetReplacementMatMethod = _mrapiMaterialHelperType.GetMethod(
                    "GetReplacementMaterial",
                    InstanceAll,
                    null,
                    new[] { typeof(Material), typeof(Material) },
                    null);
            }

            Type cosmMgrType = asm.GetType("ModelReplacement.Monobehaviors.MoreCompanyCosmeticManager", false);
            if (cosmMgrType != null)
                _mrapiCosmeticInstancesField = cosmMgrType.GetField("cosmeticInstances", InstanceAll);

            return _mrapiBodyType != null && _mrapiLoadAssetsMethod != null;
        }
        catch (Exception e)
        {
            _mrapiFailed = true;
            Plugin.CustomLogger?.LogWarning(
                $"[Y4NGZMenu] ModelReplacementAPI preview integration disabled: {e.Message}");
            return false;
        }
    }

    private static void ClearMrapiPlayerCosmeticCache(PlayerControllerB player)
    {
        if (player == null || !ResolveModelReplacementReflection())
            return;

        try
        {
            var body = player.GetComponent(_mrapiBodyType);
            if (body == null || _mrapiCosmeticManagerField == null || _mrapiCosmeticInstancesField == null)
                return;

            object mgr = _mrapiCosmeticManagerField.GetValue(body);
            if (mgr == null)
                return;

            if (_mrapiCosmeticInstancesField.GetValue(mgr) is IList list)
                list.Clear();
        }
        catch { }
    }

    private static GameObject TryGetLocalReplacementModel(PlayerControllerB player)
    {
        if (player == null || !ResolveModelReplacementReflection() || _mrapiModelField == null)
            return null;

        try
        {
            var body = player.GetComponent(_mrapiBodyType);
            if (body == null) return null;
            var model = _mrapiModelField.GetValue(body) as GameObject;
            return model != null ? model : null;
        }
        catch
        {
            return null;
        }
    }

    private static Type ResolveSuitReplacementType(PlayerControllerB player, int suitId, string suitName)
    {
        if (!ResolveModelReplacementReflection())
            return null;

        try
        {
            Type resolved = null;
            if (player != null && suitId == player.currentSuitID)
            {
                var liveBody = player.GetComponent(_mrapiBodyType);
                if (liveBody != null && _mrapiExceptionsListField?.GetValue(null) is IList exceptions)
                {
                    Type liveType = liveBody.GetType();
                    if (exceptions.Contains(liveType))
                        resolved = liveType;
                }
            }

            if (resolved == null && _mrapiOverrideTypeField != null)
                resolved = _mrapiOverrideTypeField.GetValue(null) as Type;

            if (resolved == null && !string.IsNullOrEmpty(suitName) &&
                _mrapiReplacementsDictField?.GetValue(null) is IDictionary dict)
            {
                string key = suitName.ToLower().Replace(" ", "");
                if (dict.Contains(key))
                    resolved = dict[key] as Type;
            }

            if (resolved == null && _mrapiDefaultTypeField != null)
                resolved = _mrapiDefaultTypeField.GetValue(null) as Type;

            if (resolved != null &&
                (!_mrapiBodyType.IsAssignableFrom(resolved) ||
                 resolved.IsAbstract ||
                 _previewRejectedReplacementTypes.Contains(resolved)))
            {
                return null;
            }

            return resolved;
        }
        catch
        {
            return null;
        }
    }

    private static bool BuildCustomSuitPreviewModel(
        PreviewFigure figure,
        PlayerControllerB player,
        int targetSuitId,
        string targetSuitName,
        Type replacementType,
        bool mirrorSelectedEmote)
    {
        GameObject probe = null;
        GameObject rawModel = null;
        GameObject clone = null;
        try
        {
            // Keep the probe inactive before AddComponent so BodyReplacementBase.Awake
            // never runs or touches the live player / ModelReplacementAPI.allBodies.
            probe = new GameObject("Y4NGZ_PreviewSuitProbe");
            probe.SetActive(false);
            Component bodyComp = probe.AddComponent(replacementType);
            if (bodyComp == null)
                return false;

            if (_mrapiSuitNameProp != null && _mrapiSuitNameProp.CanWrite)
                _mrapiSuitNameProp.SetValue(bodyComp, targetSuitName ?? string.Empty, null);

            bool dontConvertShaders = _mrapiDontConvertField != null &&
                _mrapiDontConvertField.GetValue(bodyComp) is bool flag && flag;

            rawModel = _mrapiLoadAssetsMethod.Invoke(bodyComp, null) as GameObject;
            if (rawModel == null)
                return false;

            clone = Object.Instantiate(rawModel);
            clone.name = "EmployeePreviewReplacementClone";

            // Destroy scene-instantiated templates (e.g. LGUEmotes) while leaving
            // direct asset-bundle prefabs untouched.
            if (rawModel.scene.IsValid() && rawModel != clone)
                Object.Destroy(rawModel);
            rawModel = null;

            Object.Destroy(probe);
            probe = null;

            // Measure SkinnedMeshRenderer bounds at unrotated world origin before parenting,
            // matching BodyReplacementBase.LoadModelReplacement's 1.465m half-height auto-fit.
            clone.SetActive(true);
            clone.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);

            Animator cloneAnimator = clone.GetComponentInChildren<Animator>(true);
            if (cloneAnimator == null)
            {
                Object.Destroy(clone);
                return false;
            }

            Vector3 rootPosOffset = Vector3.zero;
            Vector3 rootScale = Vector3.one;
            Component offsetBuilder = (_mrapiOffsetBuilderType != null && cloneAnimator != null)
                ? (cloneAnimator.GetComponent(_mrapiOffsetBuilderType) ?? clone.GetComponentInChildren(_mrapiOffsetBuilderType, true))
                : null;
            if (offsetBuilder != null)
            {
                if (_mrapiRootPosOffsetField?.GetValue(offsetBuilder) is Vector3 rpo)
                    rootPosOffset = rpo;
                if (_mrapiRootScaleField?.GetValue(offsetBuilder) is Vector3 rs)
                    rootScale = rs;
            }

            foreach (var cam in clone.GetComponentsInChildren<Camera>(true))
                cam.enabled = false;

            bool hasSkinnedBounds = false;
            Vector3 minB = Vector3.zero;
            Vector3 maxB = Vector3.zero;
            foreach (var smr in clone.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                smr.gameObject.SetActive(true);
                smr.enabled = true;
                smr.updateWhenOffscreen = true;
                Bounds b = smr.bounds;
                if (b.extents.sqrMagnitude <= 1e-8f)
                    continue;

                if (!hasSkinnedBounds)
                {
                    minB = b.min;
                    maxB = b.max;
                    hasSkinnedBounds = true;
                }
                else
                {
                    minB = Vector3.Min(minB, b.min);
                    maxB = Vector3.Max(maxB, b.max);
                }
            }

            if (hasSkinnedBounds)
            {
                float extentsY = (maxB.y - minB.y) * 0.5f;
                if (extentsY > 1e-4f)
                {
                    float targetExtents = 1.465f * (Mathf.Abs(rootScale.y) > 1e-4f ? Mathf.Abs(rootScale.y) : 1f);
                    // If rawModel was an asset prefab already mutated in-memory by MRAPI earlier this
                    // session, extentsY already equals 1.465 * rootScale.y; avoid multiplying rootScale twice.
                    if (Mathf.Abs(extentsY - targetExtents) > 0.02f)
                    {
                        clone.transform.localScale *= (1.465f / extentsY);
                        clone.transform.localScale = Vector3.Scale(clone.transform.localScale, rootScale);
                    }
                }
            }

            // Upgrade non-HDRP materials using MRAPI's MaterialHelper so Standard/built-in materials
            // render properly under Lethal Company's HDRP preview camera.
            UpgradePreviewReplacementMaterials(player, clone, dontConvertShaders, figure.CreatedMaterials);

            bool anyRenderer = false;
            foreach (var renderer in clone.GetComponentsInChildren<Renderer>(true))
            {
                if (!(renderer is SkinnedMeshRenderer) && !(renderer is MeshRenderer))
                    continue;
                renderer.gameObject.SetActive(true);
                renderer.enabled = true;
                renderer.renderingLayerMask = 513u;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                anyRenderer = true;
            }

            if (!anyRenderer)
            {
                Object.Destroy(clone);
                return false;
            }

            // Capture humanoid bone transforms + RotationOffset metadata BEFORE StripCloneToRenderComponents
            // removes Animator and RotationOffset MonoBehaviours.
            bool hasUpperChest = cloneAnimator.GetBoneTransform(HumanBodyBones.UpperChest) != null;
            var avatarBonesByLcName = new Dictionary<string, (Transform bone, CapturedBoneOffsetInfo info)>(StringComparer.Ordinal);

            void RecordBone(string lcName, Transform boneTransform)
            {
                if (boneTransform == null)
                    return;
                avatarBonesByLcName[lcName] = (boneTransform, ReadCapturedBoneOffsetInfo(boneTransform));
            }

            for (int i = 0; i < PreviewModelToAvatarBones.Length; i++)
            {
                var entry = PreviewModelToAvatarBones[i];
                RecordBone(entry.lcName, cloneAnimator.GetBoneTransform(entry.humanBone));
            }
            if (hasUpperChest)
            {
                RecordBone("spine.002", cloneAnimator.GetBoneTransform(HumanBodyBones.Chest));
                RecordBone("spine.003", cloneAnimator.GetBoneTransform(HumanBodyBones.UpperChest));
            }
            else
            {
                RecordBone("spine.003", cloneAnimator.GetBoneTransform(HumanBodyBones.Chest));
            }

            if (!avatarBonesByLcName.TryGetValue("spine", out var hipsEntry) || hipsEntry.bone == null)
            {
                Object.Destroy(clone);
                return false;
            }

            Vector3 fittedLocalScale = clone.transform.localScale;
            clone.transform.SetParent(figure.Model.transform, false);
            clone.transform.localPosition = Vector3.zero;
            clone.transform.localRotation = Quaternion.identity;
            clone.transform.localScale = fittedLocalScale;

            StripCloneToRenderComponents(clone);

            // Build a hidden skeleton-only vanilla ScavengerModel/metarig/spine under the figure's model
            // so both live idle/crouch poses and TooManyEmotes preview poses drive custom suits identically.
            Transform srcScavengerModel = player.transform.Find("ScavengerModel");
            if (srcScavengerModel == null)
            {
                Object.Destroy(clone);
                return false;
            }

            GameObject poseRigGo = Object.Instantiate(srcScavengerModel.gameObject, figure.Model.transform, false);
            poseRigGo.name = "EmployeePreviewPoseSkeleton";
            DestroyChildrenExcept(poseRigGo.transform, "LOD1", "metarig");
            Transform poseModelRef = poseRigGo.transform.Find("LOD1");
            Transform poseMetarig = poseRigGo.transform.Find("metarig");
            Transform poseSpine = poseMetarig != null ? poseMetarig.Find("spine") : null;
            if (poseSpine == null)
            {
                Object.Destroy(poseRigGo);
                Object.Destroy(clone);
                return false;
            }

            if (poseModelRef != null)
                DestroyChildrenExcept(poseModelRef);
            DestroyChildrenExcept(poseMetarig, "spine");
            ClearCloneCosmetics(poseRigGo);
            StripToTransformsOnly(poseRigGo);

            figure.AvatarBoneBindings.Clear();
            foreach (var kvp in avatarBonesByLcName)
            {
                Transform previewVanillaBone = string.Equals(kvp.Key, "spine", StringComparison.Ordinal)
                    ? poseSpine
                    : FindDeepChild(poseSpine, kvp.Key);
                if (previewVanillaBone == null || kvp.Value.bone == null)
                    continue;

                figure.AvatarBoneBindings.Add(new PreviewAvatarBoneBinding
                {
                    PreviewVanillaBone = previewVanillaBone,
                    AvatarBone = kvp.Value.bone,
                    RotationOffset = kvp.Value.info.Offset,
                });
            }

            if (figure.AvatarBoneBindings.Count == 0)
            {
                Object.Destroy(poseRigGo);
                Object.Destroy(clone);
                return false;
            }

            figure.CustomCosmeticBindings.Clear();
            AttachMoreCompanyCosmeticsToCustomSuitPreview(figure, avatarBonesByLcName);
            AttachDondaVestToCustomSuitPreview(figure, player, targetSuitId, avatarBonesByLcName);

            SetLayerRecursively(figure.Model, EmployeePreviewLayer);

            figure.BodyMesh = null;
            figure.SourceMesh = player.thisPlayerModel;
            figure.SourcePlayer = player;
            figure.SpineRoot = poseSpine;
            figure.ReplacementCloneRoot = clone.transform;
            figure.ModelTransformRef = poseModelRef != null ? poseModelRef : poseRigGo.transform;
            figure.AvatarHips = hipsEntry.bone;
            figure.RootPositionOffset = rootPosOffset;
            figure.UsesReplacement = true;

            figure.BonePairs.Clear();
            Transform srcSpine = srcScavengerModel.Find("metarig/spine");
            if (srcSpine != null)
            {
                BuildPreviewBonePairs(srcSpine, poseSpine, figure.BonePairs);
                if (!(mirrorSelectedEmote && TryMirrorSelectedEmotePose()))
                    CopyPreviewPose(figure.BonePairs);
            }

            PoseCustomSuitPreviewFromSkeleton(figure);
            MeasureFigureBounds(figure);
            return true;
        }
        catch (Exception e)
        {
            if (rawModel != null && rawModel.scene.IsValid() && rawModel != clone)
                Object.Destroy(rawModel);
            if (probe != null)
                Object.Destroy(probe);
            if (clone != null)
                Object.Destroy(clone);
            if (!_employeePreviewReplacementWarned)
            {
                _employeePreviewReplacementWarned = true;
                Plugin.CustomLogger?.LogWarning(
                    $"[Y4NGZMenu] Custom suit preview build failed ({replacementType?.Name}): {e.Message}");
            }
            return false;
        }
    }

    private static CapturedBoneOffsetInfo ReadCapturedBoneOffsetInfo(Transform bone)
    {
        var result = new CapturedBoneOffsetInfo
        {
            Offset = Quaternion.identity,
            RenderMcc = true,
            MccPosition = Vector3.zero,
            MccRotation = Quaternion.identity,
        };

        if (bone == null || _mrapiRotationOffsetType == null)
            return result;

        try
        {
            Component comp = bone.GetComponent(_mrapiRotationOffsetType);
            if (comp == null)
                return result;

            if (_mrapiRotOffsetQuatField?.GetValue(comp) is Quaternion off)
                result.Offset = off;
            if (_mrapiRenderMccField?.GetValue(comp) is bool render)
                result.RenderMcc = render;
            if (_mrapiMccPosField?.GetValue(comp) is Vector3 pos)
                result.MccPosition = pos;
            if (_mrapiMccRotField?.GetValue(comp) is Quaternion rot)
                result.MccRotation = rot;
        }
        catch { }

        return result;
    }

    private static void UpgradePreviewReplacementMaterials(
        PlayerControllerB player,
        GameObject clone,
        bool dontConvertShaders,
        List<Material> createdMaterials)
    {
        if (dontConvertShaders ||
            clone == null ||
            _mrapiMaterialHelperInstance == null ||
            _mrapiGetReplacementMatMethod == null)
        {
            return;
        }

        Material baseSuitMat = ResolveDefaultVanillaSuitMaterial(player);
        if (baseSuitMat == null)
            return;

        Material tempGameMat = new Material(baseSuitMat);
        createdMaterials.Add(tempGameMat);
        var mapped = new Dictionary<Material, Material>();

        foreach (var renderer in clone.GetComponentsInChildren<Renderer>(true))
        {
            Material[] shared = renderer.sharedMaterials;
            if (shared == null || shared.Length == 0)
                continue;

            bool changed = false;
            for (int i = 0; i < shared.Length; i++)
            {
                Material srcMat = shared[i];
                if (srcMat == null || srcMat.shader == null)
                    continue;

                if (!mapped.TryGetValue(srcMat, out Material upgraded))
                {
                    try
                    {
                        upgraded = _mrapiGetReplacementMatMethod.Invoke(
                            _mrapiMaterialHelperInstance,
                            new object[] { tempGameMat, srcMat }) as Material;
                    }
                    catch
                    {
                        upgraded = srcMat;
                    }

                    if (upgraded == null)
                        upgraded = srcMat;
                    if (!ReferenceEquals(upgraded, srcMat))
                        createdMaterials.Add(upgraded);
                    mapped[srcMat] = upgraded;
                }

                if (!ReferenceEquals(upgraded, srcMat))
                {
                    shared[i] = upgraded;
                    changed = true;
                }
            }

            if (changed)
                renderer.sharedMaterials = shared;
        }
    }

    private static Material ResolveDefaultVanillaSuitMaterial(PlayerControllerB player)
    {
        var unlockables = StartOfRound.Instance?.unlockablesList?.unlockables;
        if (unlockables != null)
        {
            for (int i = 0; i < unlockables.Count; i++)
            {
                if (unlockables[i]?.suitMaterial != null)
                    return unlockables[i].suitMaterial;
            }
        }
        return player != null && player.thisPlayerModel != null
            ? player.thisPlayerModel.sharedMaterial
            : null;
    }

    private static void StripToTransformsOnly(GameObject root)
    {
        if (root == null) return;
        foreach (var component in root.GetComponentsInChildren<Component>(true))
        {
            if (component is Transform)
                continue;
            Object.Destroy(component);
        }
    }

    private static void AttachMoreCompanyCosmeticsToCustomSuitPreview(
        PreviewFigure figure,
        Dictionary<string, (Transform bone, CapturedBoneOffsetInfo info)> avatarBonesByLcName)
    {
        ResolveMCReflection();
        if (_mcInstancesField == null || _mcSelectedField == null)
            return;

        var selected = _mcSelectedField.GetValue(null) as IList;
        if (selected == null || selected.Count == 0)
            return;

        var rawDict = _mcInstancesField.GetValue(null) as IDictionary;
        if (rawDict == null || rawDict.Count == 0)
            return;

        try
        {
            foreach (object selEntry in selected)
            {
                string cosmeticId = CosmeticSelectionKey(selEntry);
                if (string.IsNullOrEmpty(cosmeticId))
                    continue;

                object instanceObj = FindMoreCompanyCosmeticInstance(rawDict, cosmeticId);
                Component prefabComp = instanceObj as Component;
                if (prefabComp == null || prefabComp.gameObject == null)
                    continue;

                string typeStr = _mcCosmeticTypeField?.GetValue(instanceObj)?.ToString()?.ToUpperInvariant() ?? string.Empty;
                string targetLcBone = MapCosmeticTypeToLcBone(typeStr);
                if (string.IsNullOrEmpty(targetLcBone) ||
                    !avatarBonesByLcName.TryGetValue(targetLcBone, out var boneEntry) ||
                    boneEntry.bone == null ||
                    !boneEntry.info.RenderMcc)
                {
                    continue;
                }

                Quaternion effectiveMccRot =
                    boneEntry.info.MccRotation == Quaternion.identity && boneEntry.info.Offset != Quaternion.identity
                        ? Quaternion.Inverse(boneEntry.info.Offset)
                        : boneEntry.info.MccRotation;

                GameObject cosClone = Object.Instantiate(prefabComp.gameObject, figure.Model.transform, false);
                cosClone.name = "PreviewMCC_" + cosmeticId;
                cosClone.SetActive(true);
                cosClone.transform.localScale = prefabComp.transform.localScale * 0.38f;
                StripCloneToRenderComponents(cosClone);
                EnablePreviewRenderersOnObject(cosClone);

                figure.CustomCosmeticBindings.Add(new PreviewCustomCosmeticBinding
                {
                    CosmeticTransform = cosClone.transform,
                    AvatarBone = boneEntry.bone,
                    PositionOffset = boneEntry.info.MccPosition,
                    EffectiveRotationOffset = effectiveMccRot,
                });
            }
        }
        catch (Exception e)
        {
            if (!_previewCosmeticsWarned)
            {
                _previewCosmeticsWarned = true;
                Plugin.CustomLogger?.LogWarning($"[Y4NGZMenu] custom suit preview cosmetics failed: {e.Message}");
            }
        }
    }

    private static object FindMoreCompanyCosmeticInstance(IDictionary rawDict, string cosmeticId)
    {
        if (rawDict.Contains(cosmeticId))
            return rawDict[cosmeticId];

        foreach (DictionaryEntry entry in rawDict)
        {
            if (entry.Key is string key && string.Equals(key, cosmeticId, StringComparison.OrdinalIgnoreCase))
                return entry.Value;
        }
        return null;
    }

    private static string MapCosmeticTypeToLcBone(string typeStr)
    {
        switch (typeStr)
        {
            case "HAT": return "spine.004";
            case "CHEST": return "spine.003";
            case "R_LOWER_ARM": return "arm.R_lower";
            case "WRIST": return "hand.L";
            case "HIP": return "spine";
            case "L_SHIN": return "shin.L";
            case "R_SHIN": return "shin.R";
            default: return null;
        }
    }

    private static void EnsureDondaVestOnVanillaPreview(
        PlayerControllerB player,
        GameObject clone,
        Transform previewSpine)
    {
        Transform existing = FindDeepChildContaining(clone.transform, "Y4NGZ_DondaVestWorn");
        if (existing != null)
        {
            existing.gameObject.SetActive(true);
            EnablePreviewRenderersOnObject(existing.gameObject);
            return;
        }

        GameObject liveRep = TryGetLocalReplacementModel(player);
        Transform liveVest = liveRep != null ? FindDeepChildContaining(liveRep.transform, "Y4NGZ_DondaVestWorn") : null;
        if (liveVest == null)
            return;

        Transform chestBone = FindDeepChild(previewSpine, "spine.003");
        if (chestBone == null)
            return;

        GameObject vestClone = Object.Instantiate(liveVest.gameObject, chestBone, false);
        vestClone.name = "Y4NGZ_DondaVestWorn_Preview";
        vestClone.SetActive(true);
        StripCloneToRenderComponents(vestClone);
        EnablePreviewRenderersOnObject(vestClone);
    }

    private static void AttachDondaVestToCustomSuitPreview(
        PreviewFigure figure,
        PlayerControllerB player,
        int targetSuitId,
        Dictionary<string, (Transform bone, CapturedBoneOffsetInfo info)> avatarBonesByLcName)
    {
        if (player == null || !avatarBonesByLcName.TryGetValue("spine.003", out var chestEntry) || chestEntry.bone == null)
            return;

        GameObject liveRep = TryGetLocalReplacementModel(player);
        Transform liveVestOnRep = liveRep != null
            ? FindDeepChildContaining(liveRep.transform, "Y4NGZ_DondaVestWorn")
            : null;
        if (liveVestOnRep != null && targetSuitId == player.currentSuitID)
        {
            GameObject vestClone = Object.Instantiate(liveVestOnRep.gameObject, chestEntry.bone, false);
            vestClone.name = "Y4NGZ_DondaVestWorn_Preview";
            vestClone.transform.localPosition = liveVestOnRep.localPosition;
            vestClone.transform.localRotation = liveVestOnRep.localRotation;
            vestClone.transform.localScale = liveVestOnRep.localScale;
            vestClone.SetActive(true);
            StripCloneToRenderComponents(vestClone);
            EnablePreviewRenderersOnObject(vestClone);
            return;
        }

        Transform liveVest = liveVestOnRep ?? FindDeepChildContaining(player.transform, "Y4NGZ_DondaVestWorn");
        if (liveVest == null)
            return;

        GameObject fallbackClone = Object.Instantiate(liveVest.gameObject, figure.Model.transform, false);
        fallbackClone.name = "Y4NGZ_DondaVestWorn_Preview";
        fallbackClone.transform.localScale = liveVest.lossyScale;
        fallbackClone.SetActive(true);
        StripCloneToRenderComponents(fallbackClone);
        EnablePreviewRenderersOnObject(fallbackClone);

        Quaternion effectiveRot = chestEntry.info.Offset != Quaternion.identity
            ? Quaternion.Inverse(chestEntry.info.Offset) * liveVest.localRotation
            : liveVest.localRotation;

        figure.CustomCosmeticBindings.Add(new PreviewCustomCosmeticBinding
        {
            CosmeticTransform = fallbackClone.transform,
            AvatarBone = chestEntry.bone,
            PositionOffset = Vector3.zero,
            EffectiveRotationOffset = effectiveRot,
        });
    }

    private static void EnablePreviewRenderersOnObject(GameObject obj)
    {
        if (obj == null) return;
        foreach (var renderer in obj.GetComponentsInChildren<Renderer>(true))
        {
            if (!(renderer is SkinnedMeshRenderer) && !(renderer is MeshRenderer))
                continue;
            renderer.gameObject.SetActive(true);
            renderer.enabled = true;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            if (renderer is SkinnedMeshRenderer smr)
                smr.updateWhenOffscreen = true;
        }
    }

    private static Transform FindDeepChildContaining(Transform root, string substring)
    {
        if (root == null || string.IsNullOrEmpty(substring))
            return null;

        for (int i = 0; i < root.childCount; i++)
        {
            Transform child = root.GetChild(i);
            if (child.name.IndexOf(substring, StringComparison.OrdinalIgnoreCase) >= 0)
                return child;

            Transform nested = FindDeepChildContaining(child, substring);
            if (nested != null)
                return nested;
        }
        return null;
    }

    private static void PoseCustomSuitPreviewFromSkeleton(PreviewFigure figure)
    {
        if (figure.ReplacementCloneRoot == null || figure.SpineRoot == null)
            return;

        if (figure.ModelTransformRef != null)
        {
            figure.ReplacementCloneRoot.SetPositionAndRotation(
                figure.ModelTransformRef.position,
                figure.ModelTransformRef.rotation);
        }

        if (figure.AvatarHips != null)
        {
            figure.AvatarHips.position =
                figure.SpineRoot.position + figure.SpineRoot.TransformVector(figure.RootPositionOffset);
        }

        for (int i = 0; i < figure.AvatarBoneBindings.Count; i++)
        {
            var binding = figure.AvatarBoneBindings[i];
            if (binding.PreviewVanillaBone == null || binding.AvatarBone == null)
                continue;

            binding.AvatarBone.rotation = binding.PreviewVanillaBone.rotation * binding.RotationOffset;
        }

        Quaternion holderRot = figure.Model != null
            ? figure.Model.transform.rotation
            : Quaternion.identity;

        for (int i = 0; i < figure.CustomCosmeticBindings.Count; i++)
        {
            var cos = figure.CustomCosmeticBindings[i];
            if (cos.CosmeticTransform == null || cos.AvatarBone == null)
                continue;

            Vector3 worldPos = cos.AvatarBone.position + (holderRot * cos.PositionOffset);
            Quaternion worldRot = cos.AvatarBone.rotation * cos.EffectiveRotationOffset;
            cos.CosmeticTransform.SetPositionAndRotation(worldPos, worldRot);
        }
    }

    private static void DestroyChildrenExcept(Transform parent, params string[] keep)
    {
        for (int i = parent.childCount - 1; i >= 0; i--)
        {
            var child = parent.GetChild(i);
            bool keepIt = false;
            for (int k = 0; k < keep.Length; k++)
            {
                if (child.name == keep[k]) { keepIt = true; break; }
            }
            if (!keepIt)
            {
                child.gameObject.SetActive(false);
                Object.Destroy(child.gameObject);
            }
        }
    }

    // Walk the destination spine chain and pair each bone with the
    // same-named bone on the real player. Ghost children that are being
    // destroyed this frame produce dead pairs; the tick null-checks them.
    private static void BuildPreviewBonePairs(
        Transform src, Transform dst, List<(Transform src, Transform dst)> pairs)
    {
        if (src == null || dst == null || pairs == null) return;
        pairs.Add((src, dst));
        for (int i = 0; i < dst.childCount; i++)
        {
            var d = dst.GetChild(i);
            var s = src.Find(d.name);
            if (s != null)
                BuildPreviewBonePairs(s, d, pairs);
        }
    }

    private static void TickEmployeePreview()
    {
        if (!MenuController.IsOpen)
            return;
        if (_employeePreviewRoot != null && !_employeePreviewRoot.activeInHierarchy)
            return;

        PreviewFigure figure = _employeePreviewFigure;
        if (figure.Model == null)
        {
            // Self-heal: menu can open before the local player is available,
            // and suit/cosmetic changes invalidate the model to force a
            // rebuild here.
            if (MenuController.IsOpen)
                RefreshEmployeePreviewModel(force: false);
            if (figure.Model == null)
                return;
        }

        // Source player went away (respawn/late join) - rebuild next tick.
        if (figure.SourceMesh == null)
        {
            ReleaseEmployeePreviewModel();
            return;
        }

        int desiredSuitId = ResolveTargetPreviewSuitId(figure.SourcePlayer);
        string desiredSuitName = ResolveSuitUnlockableName(desiredSuitId);
        Type desiredReplacementType = ResolveSuitReplacementType(figure.SourcePlayer, desiredSuitId, desiredSuitName);
        if (desiredSuitId != figure.SuitId || desiredReplacementType != figure.ReplacementType)
        {
            ReleaseEmployeePreviewModel();
            return;
        }

        float idleSway = Time.unscaledTime - _employeePreviewLastDragTime < 1.5f
            ? 0f
            : Mathf.Sin(Time.unscaledTime * 0.55f) * 6f;
        float yaw = 180f + _employeePreviewYawOffset + idleSway;
        _employeePreviewCurrentYaw = yaw;
        figure.Model.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);

        if (figure.UsesReplacement)
        {
            if (figure.ReplacementCloneRoot == null)
            {
                ReleaseEmployeePreviewModel();
                return;
            }

            if (!TryMirrorSelectedEmotePose())
                CopyPreviewPose(figure.BonePairs);

            PoseCustomSuitPreviewFromSkeleton(figure);
        }
        else
        {
            Material targetMat = ResolvePreviewSuitMaterial(figure.SourcePlayer, desiredSuitId);
            if (figure.BodyMesh != null && targetMat != null && figure.BodyMesh.sharedMaterial != targetMat)
                figure.BodyMesh.sharedMaterial = targetMat;

            // A selected emote still uses the same persistent Y4NGZ preview
            // body. We mirror TME's hidden animated skeleton into our clone;
            // otherwise we mirror the live player's current idle/crouch pose.
            if (!TryMirrorSelectedEmotePose())
                CopyPreviewPose(figure.BonePairs);
        }

        RefreshEmployeePreviewBoundsForPoseChange(figure);
        ApplyEmployeePreviewCameraFraming(yaw);
    }

    private static void MeasureFigureBounds(PreviewFigure figure)
    {
        if (TryMeasureModelLocalBounds(figure.Model.transform, out PreviewLocalBounds measured))
        {
            figure.RestingBounds = measured;
            figure.ActiveBounds = measured;
            figure.HasBounds = true;
        }
        else
        {
            figure.RestingBounds = PreviewLocalBounds.Default;
            figure.ActiveBounds = PreviewLocalBounds.Default;
            figure.HasBounds = false;
        }
    }

    private static void RefreshEmployeePreviewBoundsForPoseChange(PreviewFigure figure)
    {
        if (figure.HasBounds && ReferenceEquals(_lastBoundedEmote, _previewingEmote))
            return;

        _lastBoundedEmote = _previewingEmote;
        if (!TryMeasureModelLocalBounds(figure.Model.transform, out PreviewLocalBounds measured))
            return;

        if (!figure.HasBounds)
        {
            figure.RestingBounds = measured;
            figure.ActiveBounds = measured;
            figure.HasBounds = true;
            return;
        }

        figure.ActiveBounds = _previewingEmote != null
            ? PlayerPreviewFraming.EnvelopeBounds(figure.RestingBounds, measured)
            : measured;
        if (_previewingEmote == null)
            figure.RestingBounds = measured;
    }

    private static bool TryMeasureModelLocalBounds(Transform modelRoot, out PreviewLocalBounds combined)
    {
        combined = PreviewLocalBounds.Default;
        if (modelRoot == null)
            return false;

        _previewRendererBoundsScratch.Clear();
        foreach (Renderer renderer in modelRoot.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                continue;

            if (renderer is SkinnedMeshRenderer smr)
            {
                if (smr.sharedMesh == null)
                    continue;
                if (TryMeasureSkinnedRendererLocalBounds(modelRoot, smr, out PreviewLocalBounds skinnedBox))
                    _previewRendererBoundsScratch.Add(skinnedBox);
            }
            else if (renderer is MeshRenderer mr)
            {
                if (TryMeasureStaticRendererLocalBounds(modelRoot, mr, out PreviewLocalBounds meshBox))
                    _previewRendererBoundsScratch.Add(meshBox);
            }
        }

        bool ok = PlayerPreviewFraming.TryCombineRendererBounds(_previewRendererBoundsScratch, out combined);
        _previewRendererBoundsScratch.Clear();
        return ok;
    }

    private static bool TryMeasureSkinnedRendererLocalBounds(
        Transform modelRoot,
        SkinnedMeshRenderer smr,
        out PreviewLocalBounds localBounds)
    {
        try
        {
            if (_employeePreviewBakeMesh == null)
                _employeePreviewBakeMesh = new Mesh { name = "Y4NGZ_EmployeePreviewBakeMesh" };
            else
                _employeePreviewBakeMesh.Clear();

            smr.BakeMesh(_employeePreviewBakeMesh, false);
            if (_employeePreviewBakeMesh.vertexCount > 0)
            {
                _employeePreviewBakeMesh.RecalculateBounds();
                Bounds baked = _employeePreviewBakeMesh.bounds;
                if (baked.extents.sqrMagnitude > 1e-8f)
                {
                    Transform smrTransform = smr.transform;
                    Vector3 pos = smrTransform.position;
                    Quaternion rot = smrTransform.rotation;
                    return TryTransformBoundsToRoot(
                        modelRoot,
                        baked,
                        corner => pos + (rot * corner),
                        out localBounds);
                }
            }
        }
        catch
        {
            // Fall back to renderer world AABB below if BakeMesh fails on a third-party mesh.
        }

        return TryTransformWorldAabbToRoot(modelRoot, smr.bounds, out localBounds);
    }

    private static bool TryMeasureStaticRendererLocalBounds(
        Transform modelRoot,
        MeshRenderer mr,
        out PreviewLocalBounds localBounds)
    {
        MeshFilter filter = mr.GetComponent<MeshFilter>();
        if (filter != null && filter.sharedMesh != null)
        {
            Bounds meshBounds = filter.sharedMesh.bounds;
            if (meshBounds.extents.sqrMagnitude > 1e-8f)
            {
                Transform meshTransform = mr.transform;
                return TryTransformBoundsToRoot(
                    modelRoot,
                    meshBounds,
                    corner => meshTransform.TransformPoint(corner),
                    out localBounds);
            }
        }

        return TryTransformWorldAabbToRoot(modelRoot, mr.bounds, out localBounds);
    }

    private static bool TryTransformWorldAabbToRoot(
        Transform modelRoot,
        Bounds worldBounds,
        out PreviewLocalBounds localBounds)
    {
        if (worldBounds.extents.sqrMagnitude <= 1e-8f)
        {
            localBounds = default;
            return false;
        }

        return TryTransformBoundsToRoot(modelRoot, worldBounds, corner => corner, out localBounds);
    }

    private static bool TryTransformBoundsToRoot(
        Transform modelRoot,
        Bounds sourceBounds,
        Func<Vector3, Vector3> toWorld,
        out PreviewLocalBounds localBounds)
    {
        Vector3 c = sourceBounds.center;
        Vector3 e = sourceBounds.extents;
        Vector3 min = Vector3.zero;
        Vector3 max = Vector3.zero;
        bool any = false;

        for (int ix = -1; ix <= 1; ix += 2)
        {
            for (int iy = -1; iy <= 1; iy += 2)
            {
                for (int iz = -1; iz <= 1; iz += 2)
                {
                    Vector3 corner = new Vector3(c.x + e.x * ix, c.y + e.y * iy, c.z + e.z * iz);
                    Vector3 local = modelRoot.InverseTransformPoint(toWorld(corner));
                    if (!any)
                    {
                        min = local;
                        max = local;
                        any = true;
                    }
                    else
                    {
                        min = Vector3.Min(min, local);
                        max = Vector3.Max(max, local);
                    }
                }
            }
        }

        if (!any)
        {
            localBounds = default;
            return false;
        }

        localBounds = PreviewLocalBounds.FromMinMax(min.x, min.y, min.z, max.x, max.y, max.z);
        return true;
    }

    private static void RenderEmployeePreviewIfDue()
    {
        if (!MenuController.IsOpen)
            return;
        if (_employeePreviewRoot == null || !_employeePreviewRoot.activeInHierarchy)
            return;
        if (_employeePreviewCamera == null || _employeePreviewTexture == null || _employeePreviewFigure.Model == null)
            return;

        float time = Time.unscaledTime;
        if (time < _nextEmployeePreviewRenderAt)
            return;

        _nextEmployeePreviewRenderAt = time + EmployeePreviewRenderInterval;
        RenderEmployeePreview();
    }

    private static void RenderEmployeePreview()
    {
        using var timing = PlayerMenuTiming.Step("preview render");
        RenderTexture previousActive = RenderTexture.active;
        try
        {
            _employeePreviewCamera.targetTexture = _employeePreviewTexture;
            _employeePreviewCamera.backgroundColor = PreviewBackdrop(_inspector?.PreviewSurface);
            _employeePreviewCamera.enabled = false;
            _employeePreviewCamera.Render();
        }
        catch (Exception e)
        {
            if (!_employeePreviewWarned)
            {
                _employeePreviewWarned = true;
                Plugin.CustomLogger?.LogWarning($"[Y4NGZMenu] Employee preview render failed: {e.Message}");
            }
        }
        finally
        {
            RenderTexture.active = previousActive;
            if (_employeePreviewCamera != null)
                _employeePreviewCamera.enabled = false;
        }
    }

    // Mirrors TME's hidden animated skeleton onto the big preview's figure while an emote is previewed.
    private static bool TryMirrorSelectedEmotePose()
    {
        Transform spineRoot = _employeePreviewFigure.SpineRoot;
        if (_previewingEmote == null || spineRoot == null)
            return false;

        Animator animator = TryGetTmePreviewAnimator();
        if (animator == null)
            return false;

        Transform sourceSpine = FindPreviewSpine(animator.transform);
        if (sourceSpine == null)
            return false;

        if (_previewEmoteAnimatorSource != animator
            || _previewEmoteSourceSpine != sourceSpine
            || _previewEmoteBonePairs.Count == 0)
        {
            _previewEmoteAnimatorSource = animator;
            _previewEmoteSourceSpine = sourceSpine;
            _previewEmoteBonePairs.Clear();
            BuildPreviewBonePairs(sourceSpine, spineRoot, _previewEmoteBonePairs);
        }

        return CopyPreviewPose(_previewEmoteBonePairs);
    }

    private static bool CopyPreviewPose(List<(Transform src, Transform dst)> pairs)
    {
        if (pairs == null || pairs.Count == 0)
            return false;

        bool copiedAny = false;
        for (int i = 0; i < pairs.Count; i++)
        {
            var (src, dst) = pairs[i];
            if (src == null || dst == null) continue;
            dst.localRotation = src.localRotation;
            if (i == 0) dst.localPosition = src.localPosition;
            copiedAny = true;
        }

        return copiedAny;
    }

    private static Transform FindPreviewSpine(Transform root)
    {
        if (root == null) return null;

        Transform spine = root.Find("ScavengerModel/metarig/spine")
                       ?? root.Find("metarig/spine")
                       ?? root.Find("spine");
        if (spine != null) return spine;

        return FindDeepChild(root, "spine");
    }

    private static Transform FindDeepChild(Transform root, string name)
    {
        if (root == null) return null;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform child = root.GetChild(i);
            if (child.name == name)
                return child;
            Transform nested = FindDeepChild(child, name);
            if (nested != null)
                return nested;
        }
        return null;
    }

    internal static void InvalidateEmployeePreviewModel()
    {
        ReleaseEmployeePreviewModel();
        if (!MenuController.IsOpen) PlayerMenuPrewarm.InvalidatePreview();
    }

    private static void ReleaseEmployeePreviewModel()
    {
        _employeePreviewFigure.Release();
        _lastBoundedEmote = null;
        ClearPreviewEmotePoseSource();
    }

    private static void SetLayerRecursively(GameObject root, int layer)
    {
        if (root == null) return;
        root.layer = layer;
        for (int i = 0; i < root.transform.childCount; i++)
            SetLayerRecursively(root.transform.GetChild(i).gameObject, layer);
    }

    private static void ClearPreviewEmotePoseSource()
    {
        _previewEmoteAnimatorSource = null;
        _previewEmoteSourceSpine = null;
        _previewEmoteBonePairs.Clear();
    }
}
