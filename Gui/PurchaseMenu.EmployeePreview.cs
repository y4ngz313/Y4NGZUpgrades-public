using System;
using System.Collections.Generic;
using System.Reflection;
using GameNetcodeStuff;
using UnityEngine;
using UnityEngine.EventSystems;
using Y4NGZUpgrades.UITheme;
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
    private static EmployeePreviewTicker _employeePreviewTicker;
    private static GameObject          _employeePreviewModel;
    private static SkinnedMeshRenderer _previewBodyMesh;    // clone's LOD1
    private static SkinnedMeshRenderer _previewSourceMesh;  // player.thisPlayerModel
    private static PlayerControllerB   _previewSourcePlayer; // clone source, for per-tick liveness checks
    // ModelReplacementAPI mode. An MRAPI suit does not re-skin the scavenger:
    // it hides it and drives a separate replacement body that is a ROOT scene
    // object, not a child of the player. Cloning the player therefore yields
    // the hidden vanilla mesh, and pasting the suit material onto it smears a
    // texture authored for a completely different UV layout across it. When a
    // replacement is live we clone THAT instead and mirror its local
    // transforms; MRAPI has already posed (world-space bone copy plus per-bone
    // offsets) and auto-scaled it this frame, so there is no MRAPI math to
    // re-derive on our side. False => everything below is the vanilla path.
    private static bool       _previewUsesReplacement;
    private static GameObject _previewReplacementSource;
    // Latch for a replacement whose hierarchy we could not pair. Deliberately
    // NOT cleared by InvalidateEmployeePreviewModel: without it the vanilla
    // fallback would be torn down and retried every single tick.
    private static GameObject _previewReplacementRejected;
    // Pose mirroring: each tick copies localRotation from the real player's
    // spine bone chain onto the clone's, so the preview idles/crouches/emotes
    // exactly like the live character without needing its own Animator.
    private static readonly List<(Transform src, Transform dst)> _previewBonePairs = new();
    private static readonly List<(Transform src, Transform dst)> _previewEmoteBonePairs = new();
    private static Transform     _previewSpineRoot;
    private static Animator      _previewEmoteAnimatorSource;
    private static Transform     _previewEmoteSourceSpine;
    private static bool          _employeePreviewWarned;
    private static float         _employeePreviewYawOffset;
    private static float         _employeePreviewLastDragTime = -100f;
    private static float         _nextEmployeePreviewRenderAt;
    // TEMPORARY - blank-employee-preview investigation (model-replacement employee
    // preview renders empty). Remove with
    // LogEmployeePreviewDiagnostic and EmployeePreviewClearAlpha.
    private static float         _nextEmployeePreviewDiagnosticAt;
    private static bool          _employeePreviewStaleReplacementWarned;

    private sealed class EmployeePreviewTicker : MonoBehaviour
    {
        // LateUpdate so the real player's Animator + IK have already posed
        // the source bones this frame before we mirror them onto the clone.
        private void LateUpdate()
        {
            TickEmployeePreview();
            RenderEmployeePreviewIfDue();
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
            return _employeePreviewModel != null ? _employeePreviewTexture : null;
        }
        catch (Exception e)
        {
            if (!_employeePreviewWarned)
            {
                _employeePreviewWarned = true;
                Plugin.CustomLogger?.LogWarning($"[Y4NGZMenu] Employee preview failed: {e.Message}");
            }
            return null;
        }
    }

    private static void EnsureEmployeePreviewScene()
    {
        if (_employeePreviewTexture == null)
        {
            _employeePreviewTexture = new RenderTexture(1024, 1024, 24, RenderTextureFormat.ARGB32)
            {
                name = "Y4NGZ_EmployeePreviewRT",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            _employeePreviewTexture.Create();
        }

        if (_employeePreviewRoot == null)
        {
            _employeePreviewRoot = new GameObject("Y4NGZ_EmployeePreviewRig");
            _employeePreviewRoot.transform.position = EmployeePreviewOrigin;
            _employeePreviewTicker = _employeePreviewRoot.AddComponent<EmployeePreviewTicker>();
            _employeePreviewTicker.enabled = false;

            // Camera at the rig origin looking straight ahead (+Z); the model
            // holder sits 3m in front. Perspective + CameraType.Preview is
            // what TooManyEmotes uses - an HDRP-safe offscreen camera that
            // skips scene exposure/post so the character isn't washed out.
            var camGo = new GameObject("EmployeePreviewCamera");
            camGo.transform.SetParent(_employeePreviewRoot.transform, false);
            camGo.layer = EmployeePreviewLayer;

            _employeePreviewCamera = camGo.AddComponent<Camera>();
            _employeePreviewCamera.cameraType = CameraType.Preview;
            _employeePreviewCamera.clearFlags = CameraClearFlags.SolidColor;
            _employeePreviewCamera.backgroundColor = EmployeePreviewClearColor();
            _employeePreviewCamera.cullingMask = 1 << EmployeePreviewLayer;
            _employeePreviewCamera.nearClipPlane = 0.05f;
            _employeePreviewCamera.farClipPlane = 10f;
            _employeePreviewCamera.allowHDR = false;
            _employeePreviewCamera.allowMSAA = false;
            _employeePreviewCamera.targetTexture = _employeePreviewTexture;
            _employeePreviewCamera.enabled = false;

            // Spotlight riding on the camera, same numbers as TME's rig.
            // No cullingMask: HDRP ignores light culling masks, isolation
            // comes from the 40m range and the rig's remote position.
            var lightGo = new GameObject("EmployeePreviewSpotlight");
            lightGo.transform.SetParent(camGo.transform, false);
            lightGo.layer = EmployeePreviewLayer;
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Spot;
            light.intensity = 50f;
            light.range = 40f;
            light.innerSpotAngle = 100f;
            light.spotAngle = 120f;
        }
        else if (_employeePreviewCamera != null)
        {
            _employeePreviewCamera.targetTexture = _employeePreviewTexture;
            // The rig outlives a theme change, so re-read the clear color here
            // instead of only at construction.
            _employeePreviewCamera.backgroundColor = EmployeePreviewClearColor();
            _employeePreviewCamera.enabled = false;
        }

        if (_employeePreviewTicker == null && _employeePreviewRoot != null)
            _employeePreviewTicker = _employeePreviewRoot.GetComponent<EmployeePreviewTicker>();
    }

    // TEMPORARY - blank-employee-preview investigation (model-replacement employee
    // preview renders empty). Normally 0f, so the panel
    // behind the render texture supplies the visible plate. Forced to 1f to make the
    // clear itself visible: if the panel becomes an opaque plate that is still empty the
    // camera IS rendering and the model is not being drawn (cause #3 or #4); if the
    // starfield still shows through, Camera.Render never runs (cause #1). Restore to 0f
    // once the run has been read.
    private const float EmployeePreviewClearAlpha = 1f;

    // Near-black with a trace of the active hue. Alpha stays 0 so the panel
    // behind the render texture supplies the visible plate.
    private static Color EmployeePreviewClearColor()
    {
        Color tint = Color.Lerp(Color.black, UiTheme.Panel, 0.30f);
        return new Color(tint.r, tint.g, tint.b, EmployeePreviewClearAlpha);
    }

    private static void HideEmployeePreview()
    {
        SetEmployeePreviewPipelineActive(false);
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

    private static void RefreshEmployeePreviewModel(bool force)
    {
        if (!force && _employeePreviewModel != null)
            return;

        InvalidateEmployeePreviewModel();
        if (_employeePreviewRoot == null)
            return;

        var player = GameNetworkManager.Instance?.localPlayerController
                  ?? StartOfRound.Instance?.localPlayerController;
        if (player == null || player.thisPlayerModel == null)
            return;

        // Holder sits 3m in front of the camera facing it - same placement
        // TooManyEmotes uses for its preview clone.
        _employeePreviewModel = new GameObject("EmployeePreviewModel");
        _employeePreviewModel.transform.SetParent(_employeePreviewRoot.transform, false);
        _employeePreviewModel.transform.localPosition = new Vector3(0f, -1.25f, 3f);
        _employeePreviewModel.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);

        // ModelReplacementAPI first. The replacement body is what the rest of
        // the lobby actually sees, so it is what the profile has to show. The
        // rejected latch stops a model we already failed to pair from tearing
        // down and rebuilding the vanilla fallback on every tick.
        GameObject replacement = TryGetLocalReplacementModel(player);
        if (replacement != null && replacement != _previewReplacementRejected)
        {
            if (BuildReplacementPreviewModel(player, replacement))
                return;

            // Structurally unusable rig - drop the half-built clone and let the
            // vanilla recipe below draw something rather than blanking the panel.
            DestroyChildrenExcept(_employeePreviewModel.transform);
            _previewUsesReplacement   = false;
            _previewReplacementSource = null;
            _previewReplacementRejected = replacement;
            _previewBonePairs.Clear();
            if (!_employeePreviewReplacementWarned)
            {
                _employeePreviewReplacementWarned = true;
                Plugin.CustomLogger?.LogWarning(
                    "[Y4NGZMenu] ModelReplacementAPI body could not be mirrored - "
                    + "falling back to the vanilla employee preview.");
            }
        }

        var clone = Object.Instantiate(player.gameObject, _employeePreviewModel.transform, false);
        clone.name = "EmployeePreviewClone";
        clone.transform.localPosition = Vector3.zero;
        clone.transform.localRotation = Quaternion.identity;
        clone.transform.localScale = Vector3.one;

        Transform model   = clone.transform.Find("ScavengerModel");
        Transform metarig = model != null ? model.Find("metarig") : null;
        Transform spine   = metarig != null ? metarig.Find("spine") : null;
        if (spine == null)
        {
            InvalidateEmployeePreviewModel();
            return;
        }

        // Prune everything that isn't the visible body: the player root keeps
        // only ScavengerModel, the model keeps only LOD1 + metarig, the
        // metarig keeps only the spine bone chain. Same recipe as
        // TooManyEmotes' AnimationPreviewer.
        DestroyChildrenExcept(clone.transform, "ScavengerModel");
        DestroyChildrenExcept(model, "LOD1", "metarig");
        DestroyChildrenExcept(metarig, "spine");

        // The source player carries MoreCompany cosmetic instances parented
        // to its bones (hidden for the local player). Clear the cloned ghosts
        // before re-applying the live selection below.
        ClearCloneCosmetics(clone);

        StripCloneToRenderComponents(clone);

        _previewBodyMesh = null;
        foreach (var renderer in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (renderer.name != "LOD1") continue;
            _previewBodyMesh = renderer;
            break;
        }
        if (_previewBodyMesh == null)
        {
            InvalidateEmployeePreviewModel();
            return;
        }

        // The local player's body mesh is ShadowsOnly so you don't see your
        // own model in first person - flip the clone to a normal mesh.
        _previewBodyMesh.gameObject.SetActive(true);
        _previewBodyMesh.enabled = true;
        _previewBodyMesh.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
        _previewBodyMesh.updateWhenOffscreen = true;
        _previewBodyMesh.sharedMaterial = player.thisPlayerModel.sharedMaterial;

        ApplyMoreCompanyCosmeticsToPreview(metarig.gameObject);

        SetLayerRecursively(_employeePreviewModel, EmployeePreviewLayer);

        _previewSourceMesh   = player.thisPlayerModel;
        _previewSourcePlayer = player;
        Transform srcMetarig = player.transform.Find("ScavengerModel/metarig");
        Transform srcSpine   = srcMetarig != null ? srcMetarig.Find("spine") : null;
        _previewSpineRoot = spine;
        _previewBonePairs.Clear();
        if (srcSpine != null)
            BuildPreviewBonePairs(srcSpine, spine);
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
            Object.Destroy(component);
        }
    }

    // - ModelReplacementAPI (optional, reflection only) -
    // Soft dependency on purpose: this mod ships no assembly reference and no
    // vendored DLL for MRAPI, matching how MoreCompany is integrated in
    // PurchaseMenu.Cosmetics.cs. We need exactly one component lookup by type
    // and one public GameObject field, so reflection costs less than a
    // build-time dependency would.
    private static bool      _mrapiResolved;
    private static bool      _mrapiFailed;      // one-shot session kill switch
    private static Type      _mrapiBodyType;    // ModelReplacement.BodyReplacementBase
    private static FieldInfo _mrapiModelField;  // BodyReplacementBase.replacementModel
    private static bool      _employeePreviewReplacementWarned;

    private static bool ResolveModelReplacementReflection()
    {
        if (_mrapiFailed) return false;
        if (_mrapiResolved) return _mrapiBodyType != null && _mrapiModelField != null;
        _mrapiResolved = true;

        try
        {
            // Cheap gate first: one dictionary probe keeps the assembly scan
            // off the path entirely for the (common) no-MRAPI install, and
            // every later call short-circuits on _mrapiResolved.
            if (!BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("meow.ModelReplacementAPI"))
                return false;

            Assembly asm = null;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.GetName().Name == "ModelReplacementAPI") { asm = a; break; }
            }
            if (asm == null) return false;

            // BodyReplacementBase is abstract; every model pack subclasses it.
            // Unity's GetComponent(Type) matches derived components, so this
            // one type covers all of them.
            _mrapiBodyType = asm.GetType("ModelReplacement.BodyReplacementBase", false);
            _mrapiModelField = _mrapiBodyType?.GetField(
                "replacementModel", BindingFlags.Public | BindingFlags.Instance);
            return _mrapiBodyType != null && _mrapiModelField != null;
        }
        catch (Exception e)
        {
            // An optional dependency changing shape must never throw into the
            // 30Hz render loop - log once and stay on the vanilla path.
            _mrapiFailed = true;
            Plugin.CustomLogger?.LogWarning(
                $"[Y4NGZMenu] ModelReplacementAPI preview integration disabled: {e.Message}");
            return false;
        }
    }

    // Returns the live replacement body for this player, or null when MRAPI is
    // absent / no replacement suit is worn. MRAPI adds BodyReplacementBase to
    // the player's OWN GameObject and destroys it when the suit comes off, so
    // this doubles as the presence check the ticker polls.
    private static GameObject TryGetLocalReplacementModel(PlayerControllerB player)
    {
        if (player == null) return null;
        if (!ResolveModelReplacementReflection()) return null;

        try
        {
            var body = player.GetComponent(_mrapiBodyType);
            if (body == null) return null;
            // Unity-null the result too: the field can still hold a destroyed
            // model for the frame between suit swaps.
            var model = _mrapiModelField.GetValue(body) as GameObject;
            return model != null ? model : null;
        }
        catch (Exception e)
        {
            _mrapiFailed = true;
            Plugin.CustomLogger?.LogWarning(
                $"[Y4NGZMenu] ModelReplacementAPI preview integration disabled: {e.Message}");
            return null;
        }
    }

    // Clone MRAPI's live replacement body into the existing preview holder.
    // Returns false when the rig yields nothing renderable or the clone and
    // the live tree cannot be paired, so the caller can fall back to vanilla.
    private static bool BuildReplacementPreviewModel(PlayerControllerB player, GameObject replacement)
    {
        var clone = Object.Instantiate(replacement, _employeePreviewModel.transform, false);
        clone.name = "EmployeePreviewReplacementClone";
        clone.SetActive(true);

        // The live model is a ROOT object MRAPI drives in world space, so
        // Instantiate copies a world-space transform into our local slot. Pin
        // it to the holder origin - the holder already carries the placement
        // and the facing-the-camera 180 degree yaw - but keep the root scale,
        // which is MRAPI's height auto-fit and the only reason framing still
        // matches the vanilla path.
        clone.transform.localPosition = Vector3.zero;
        clone.transform.localRotation = Quaternion.identity;
        clone.transform.localScale    = replacement.transform.localScale;

        StripCloneToRenderComponents(clone);

        bool anyRenderer = false;
        foreach (var renderer in clone.GetComponentsInChildren<Renderer>(true))
        {
            if (!(renderer is SkinnedMeshRenderer) && !(renderer is MeshRenderer))
                continue;
            // MRAPI's ViewStateManager parks the live model on ShadowsOnly (and
            // its own layer) while the owner is in first person; the clone
            // inherits that state and would render nothing. Materials are left
            // alone - the replacement carries its own, and the vanilla suit
            // material is exactly the UV-mismatched texture we are fixing.
            renderer.enabled = true;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            if (renderer is SkinnedMeshRenderer skinned)
                skinned.updateWhenOffscreen = true; // no Animator => bounds never refresh
            anyRenderer = true;
        }
        if (!anyRenderer)
            return false;

        SetLayerRecursively(_employeePreviewModel, EmployeePreviewLayer);

        _previewBodyMesh     = null;  // suppresses the vanilla suit-material sync
        _previewSpineRoot    = null;  // TME emote mirroring needs vanilla bone names
        _previewSourceMesh   = player.thisPlayerModel;  // still the liveness sentinel
        _previewSourcePlayer = player;
        _previewBonePairs.Clear();
        if (!PairReplacementTransforms(replacement.transform, clone.transform, _previewBonePairs))
        {
            _previewBonePairs.Clear();
            return false;
        }

        // MoreCompany's CosmeticApplication resolves attachment points on a
        // vanilla metarig, which a replacement rig does not have, so cosmetics
        // are deliberately skipped here rather than attached to nothing.
        _previewUsesReplacement   = true;
        _previewReplacementSource = replacement;
        return true;
    }

    // Pair the clone against the live replacement tree. The clone came out of
    // Instantiate on that exact object, so the two trees are index-for-index
    // identical; walking by sibling index is both the cheapest match and the
    // only correct one, because model packs freely reuse bone names across
    // limbs and a name lookup would collapse them onto one another. Names are
    // still compared as a tripwire - if anything re-parents or adds to the live
    // model afterwards the structures diverge and we bail instead of posing the
    // wrong bone. The roots are excluded on purpose: the clone root is pinned
    // to the holder while the live root carries a world-space pose.
    private static bool PairReplacementTransforms(
        Transform src, Transform dst, List<(Transform src, Transform dst)> pairs)
    {
        if (src == null || dst == null || pairs == null) return false;
        if (src.childCount != dst.childCount) return false;

        for (int i = 0; i < dst.childCount; i++)
        {
            Transform s = src.GetChild(i);
            Transform d = dst.GetChild(i);
            if (s.name != d.name) return false;
            pairs.Add((s, d));
            if (!PairReplacementTransforms(s, d, pairs)) return false;
        }
        return true;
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
    private static void BuildPreviewBonePairs(Transform src, Transform dst)
    {
        BuildPreviewBonePairs(src, dst, _previewBonePairs);
    }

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

        if (_employeePreviewModel == null)
        {
            // Self-heal: menu can open before the local player is available,
            // and suit/cosmetic changes invalidate the model to force a
            // rebuild here.
            if (MenuController.IsOpen)
                RefreshEmployeePreviewModel(force: false);
            if (_employeePreviewModel == null)
                return;
        }

        // Source player went away (respawn/late join) - rebuild next tick.
        if (_previewSourceMesh == null)
        {
            InvalidateEmployeePreviewModel();
            return;
        }

        // A ModelReplacementAPI body can appear or vanish outside the suit path
        // this menu drives: mod-side equips never touch it, and even our own
        // suit switch invalidates synchronously while MRAPI spawns its model a
        // frame or two later, so the rebuild that switch triggers can land on
        // the vanilla body. Reference-compare what is live against what we
        // cloned. Cost when MRAPI is absent is a cached bool; when present it
        // is one GetComponent plus one cached FieldInfo read, and only while
        // the menu is open.
        GameObject liveReplacement = TryGetLocalReplacementModel(_previewSourcePlayer);
        if (_previewUsesReplacement
                ? liveReplacement != _previewReplacementSource
                : liveReplacement != null && liveReplacement != _previewReplacementRejected)
        {
            InvalidateEmployeePreviewModel();
            return;
        }

        if (_previewUsesReplacement)
        {
            // MRAPI re-fits the model root to player height, and the root is
            // deliberately outside the mirrored pairs, so carry its scale over
            // on its own. No suit-material sync here: the replacement body owns
            // its materials and the vanilla suit texture is UV garbage on it.
            Transform replacementClone = _employeePreviewModel.transform.childCount > 0
                ? _employeePreviewModel.transform.GetChild(0)
                : null;
            // liveReplacement can be C#-null here even though the compare above passed:
            // TryGetLocalReplacementModel returns a real null once MRAPI destroys the model,
            // while _previewReplacementSource still holds the destroyed-object wrapper, and
            // Unity's overloaded != treats those two as equal. Dereferencing it threw out of
            // LateUpdate before RenderEmployeePreviewIfDue could run, which blanks the panel
            // for exactly as long as the condition holds - so this is a candidate for the
            // blank preview, not only a latent hazard. Log it once if it ever happens.
            if (replacementClone != null && liveReplacement != null)
                replacementClone.localScale = liveReplacement.transform.localScale;
            else if (liveReplacement == null && !_employeePreviewStaleReplacementWarned)
            {
                _employeePreviewStaleReplacementWarned = true;
                Plugin.CustomLogger?.LogWarning(
                    "[Y4NGZMenu] preview diag: replacement mode with a destroyed live model - " +
                    "the liveness compare did not fire. This is the NRE path.");
            }

            CopyPreviewLocalTransforms(_previewBonePairs);
        }
        else
        {
            // Live suit sync - reference compare per frame, assignment only on
            // actual suit switches.
            if (_previewBodyMesh != null
                && _previewBodyMesh.sharedMaterial != _previewSourceMesh.sharedMaterial)
                _previewBodyMesh.sharedMaterial = _previewSourceMesh.sharedMaterial;

            // A selected emote still uses the same persistent Y4NGZ preview
            // body. We mirror TME's hidden animated skeleton into our clone;
            // otherwise we mirror the live player's current idle/crouch pose.
            if (!TryMirrorSelectedEmotePose())
                CopyPreviewPose(_previewBonePairs);
        }

        float idleSway = Time.unscaledTime - _employeePreviewLastDragTime < 1.5f
            ? 0f
            : Mathf.Sin(Time.unscaledTime * 0.55f) * 6f;
        float yaw = 180f + _employeePreviewYawOffset + idleSway;
        _employeePreviewModel.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
    }

    private static void RenderEmployeePreviewIfDue()
    {
        if (!MenuController.IsOpen)
            return;
        if (_employeePreviewRoot == null || !_employeePreviewRoot.activeInHierarchy)
            return;
        if (_employeePreviewCamera == null || _employeePreviewTexture == null || _employeePreviewModel == null)
            return;

        float time = Time.unscaledTime;
        if (time < _nextEmployeePreviewRenderAt)
            return;

        _nextEmployeePreviewRenderAt = time + EmployeePreviewRenderInterval;
        RenderTexture previousActive = RenderTexture.active;
        try
        {
            _employeePreviewCamera.targetTexture = _employeePreviewTexture;
            _employeePreviewCamera.enabled = false;
            LogEmployeePreviewDiagnostic();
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

    /// <summary>
    /// TEMPORARY - blank-employee-preview investigation (model-replacement employee
    /// preview renders empty). Sits immediately before
    /// Camera.Render, after every early-out in RenderEmployeePreviewIfDue, so the absence
    /// of the line is itself the signal. Read it as: no line at all -> the camera never
    /// renders (cause #1, the liveness compare invalidating every tick); zero active
    /// renderers -> the clone's GameObjects are inactive (#3); renderers active with
    /// bounds centred near (0, -1200 +/- 1.7, +3) and about 2.9m tall -> geometry and
    /// framing are fine, so the material is writing alpha 0 (#2); bounds wildly off ->
    /// the mirrored pose collapsed the rig (#4). Throttled to 1Hz; reads sharedMaterial,
    /// never material, so it cannot leak material instances.
    /// </summary>
    private static void LogEmployeePreviewDiagnostic()
    {
        float now = Time.unscaledTime;
        if (now < _nextEmployeePreviewDiagnosticAt)
            return;
        _nextEmployeePreviewDiagnosticAt = now + 1f;

        try
        {
            Transform holder = _employeePreviewModel.transform;
            Transform clone  = holder.childCount > 0 ? holder.GetChild(0) : null;

            int    activeRenderers = 0;
            bool   haveBounds      = false;
            Bounds bounds          = default;
            string shader          = "-";
            string renderType      = "-";

            if (clone != null)
            {
                foreach (var renderer in clone.GetComponentsInChildren<Renderer>(true))
                {
                    if (!renderer.enabled || !renderer.gameObject.activeInHierarchy)
                        continue;

                    activeRenderers++;
                    if (haveBounds)
                        bounds.Encapsulate(renderer.bounds);
                    else
                    {
                        bounds = renderer.bounds;
                        haveBounds = true;
                    }

                    if (shader == "-" && renderer.sharedMaterial != null)
                    {
                        shader = renderer.sharedMaterial.shader != null
                            ? renderer.sharedMaterial.shader.name
                            : "(null shader)";
                        string tag = renderer.sharedMaterial.GetTag("RenderType", false);
                        renderType = string.IsNullOrEmpty(tag) ? "(none)" : tag;
                    }
                }
            }

            string boundsText = haveBounds
                ? $"c{bounds.center.ToString("F2")} s{bounds.size.ToString("F2")}"
                : "(none)";

            Plugin.CustomLogger?.LogInfo(
                "[Y4NGZMenu] preview diag: " +
                $"replacement={_previewUsesReplacement} children={holder.childCount} " +
                $"cloneActive={(clone != null && clone.gameObject.activeInHierarchy)} " +
                $"cloneScaleY={(clone != null ? clone.lossyScale.y : 0f):F3} " +
                $"activeRenderers={activeRenderers} shader={shader} renderType={renderType} " +
                $"bounds={boundsText}");
        }
        catch (Exception e)
        {
            Plugin.CustomLogger?.LogWarning($"[Y4NGZMenu] preview diag failed: {e.Message}");
        }
    }

    private static bool TryMirrorSelectedEmotePose()
    {
        if (_previewingEmote == null || _previewSpineRoot == null)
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
            BuildPreviewBonePairs(sourceSpine, _previewSpineRoot, _previewEmoteBonePairs);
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

    // Full local TRS copy, used by the ModelReplacementAPI path. MRAPI has
    // already posed the live model this frame (it writes world-space bone
    // rotations right-multiplied by per-bone offsets) and applied its auto-fit
    // scale, and Unity stores the result as parent-relative locals. Replaying
    // those locals onto a structurally identical clone therefore reproduces the
    // pose exactly, with none of MRAPI's math repeated here. Position and scale
    // come along because replacement rigs are not uniformly scaled skeletons -
    // several packs animate bone scale, and some drive translation directly.
    private static bool CopyPreviewLocalTransforms(List<(Transform src, Transform dst)> pairs)
    {
        if (pairs == null || pairs.Count == 0)
            return false;

        bool copiedAny = false;
        for (int i = 0; i < pairs.Count; i++)
        {
            var (src, dst) = pairs[i];
            if (src == null || dst == null) continue;
            dst.localPosition = src.localPosition;
            dst.localRotation = src.localRotation;
            dst.localScale    = src.localScale;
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

    private static void InvalidateEmployeePreviewModel()
    {
        if (_employeePreviewModel != null)
        {
            _employeePreviewModel.SetActive(false);
            Object.Destroy(_employeePreviewModel);
        }
        _employeePreviewModel = null;
        _previewBodyMesh = null;
        _previewSourceMesh = null;
        _previewSourcePlayer = null;
        _previewSpineRoot = null;
        // _previewReplacementRejected deliberately survives: it is what stops a
        // rig we already failed to pair from being retried every tick.
        _previewUsesReplacement = false;
        _previewReplacementSource = null;
        _previewBonePairs.Clear();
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
