using System;
using GameNetcodeStuff;
using UnityEngine;
using UnityEngine.UI;

namespace Y4NGZUpgrades.Gui;

// The whole-figure picture on each suit card. The preview rig's camera visits a card figure for one
// render and goes back: the figure is built for the card's suit with the big preview's build, on a
// stage 60 m along +X from the rig origin on the preview layer (the big camera's frustum, far clip and
// the spotlight's range never reach it), rendered into the suit's own square render texture and
// destroyed. At most one picture per frame, after the big preview's render; the big render texture
// and the big figure are never touched.
public partial class PurchaseMenu
{
    private static readonly Vector3 SuitCardStageOffset = new Vector3(60f, 0f, 0f);
    private static readonly PreviewFigure _suitCardFigure = new PreviewFigure("SuitCardPreviewModel");
    private static readonly SuitPictureCache<RenderTexture, SuitPictureSlot> _suitPictures = new();
    private static readonly Func<SuitPictureSlot, SuitPictureKey> SuitPictureKeyOf = SuitPictureKeyFor;
    private static readonly Func<SuitPictureSlot, bool> SuitPictureSlotIsLive = IsSuitPictureSlotLive;
    private static bool _suitPictureWarned;

    // A bound suit card's picture slot and the part behind it.
    private readonly struct SuitPictureSlot
    {
        internal readonly RawImage Icon;
        internal readonly Image IconPane;

        internal SuitPictureSlot(RawImage icon, Image iconPane)
        {
            Icon = icon;
            IconPane = iconPane;
        }
    }

    private static void RegisterSuitPictureSlot(int suitId, CosmeticCardView card) =>
        _suitPictures.Register(suitId, new SuitPictureSlot(card.Icon, card.IconPane));

    private static void ClearSuitPictureSlots() => _suitPictures.ClearSlots();

    private static bool TryGetSuitPicture(int suitId, out RenderTexture picture) =>
        _suitPictures.TryGetShown(suitId, out picture);

    // Destroys every suit picture and the card figure, if one is half built.
    private static void ReleaseSuitPictures()
    {
        _suitPictures.ReleaseAll(DestroyRenderTexture);
        _suitCardFigure.Release();
    }

    // A slot renders only while its card is alive and on screen: a hidden pane reads as black and a
    // destroyed one cannot be measured.
    private static bool IsSuitPictureSlotLive(SuitPictureSlot slot) =>
        slot.Icon != null && slot.IconPane != null && slot.IconPane.gameObject.activeInHierarchy;

    private static SuitPictureKey SuitPictureKeyFor(SuitPictureSlot slot)
    {
        Color backdrop = PreviewBackdrop(slot.IconPane);
        return new SuitPictureKey(_cosmeticState?.Signature, backdrop.r, backdrop.g, backdrop.b);
    }

    private static void RenderNextSuitPictureIfDue()
    {
        if (!MenuController.IsOpen || _employeePreviewCamera == null
            || _employeePreviewRoot == null || !_employeePreviewRoot.activeInHierarchy)
            return;

        PlayerControllerB player = LocalPreviewPlayer();
        if (player == null || player.thisPlayerModel == null)
            return;

        int frame = Time.frameCount;
        if (!_suitPictures.TryTakeDue(frame, SuitPictureSlotIsLive, SuitPictureKeyOf,
                out int suitId, out SuitPictureSlot slot, out SuitPictureKey key))
        {
            if (_suitPictures.TryTakeFinishedRun(out int renders, out int frames, out double maxFrameMs))
                Plugin.ExtendedLogging(
                    $"[PMenu/Suits] {renders} suit pictures over {frames} frames, max {maxFrameMs:0.0} ms in one frame");
            return;
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        RectTransform iconRect = slot.Icon.rectTransform;
        int side = PlayerPreviewFraming.SuitCardPictureSide(iconRect.rect.height, PreviewPixelScale(iconRect));
        _suitPictures.TryGetShown(suitId, out RenderTexture shown);
        RenderTexture target = shown != null && shown.width == side && shown.IsCreated()
            ? shown
            : CreateSuitPictureTexture(side);

        bool rendered = RenderSuitPicture(player, suitId, target, PreviewBackdrop(slot.IconPane));
        if (!rendered)
        {
            if (target != shown)
                DestroyRenderTexture(target);
            target = shown;
        }
        else if (shown != null && shown != target)
        {
            DestroyRenderTexture(shown);
        }

        _suitPictures.Store(suitId, target, in key, watch.Elapsed.TotalMilliseconds, frame);
        if (rendered)
        {
            slot.Icon.texture = target;
            slot.Icon.color = Color.white;
            slot.Icon.gameObject.SetActive(true);
        }
    }

    private static RenderTexture CreateSuitPictureTexture(int side)
    {
        var texture = new RenderTexture(side, side, 24, RenderTextureFormat.ARGB32)
        {
            name = "Y4NGZ_SuitPictureRT",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
        };
        texture.Create();
        return texture;
    }

    // Builds the card figure on its stage, frames it square with the card fill, renders it into target
    // cleared to backdrop, and puts the shared camera and spotlight back as they were.
    private static bool RenderSuitPicture(PlayerControllerB player, int suitId, RenderTexture target, Color backdrop)
    {
        Camera camera = _employeePreviewCamera;
        Transform cameraTransform = camera.transform;
        Transform spotTransform = _employeePreviewSpotlight != null ? _employeePreviewSpotlight.transform : null;

        RenderTexture savedTarget = camera.targetTexture;
        float savedAspect = camera.aspect;
        float savedFov = camera.fieldOfView;
        float savedNear = camera.nearClipPlane;
        float savedFar = camera.farClipPlane;
        Color savedBackground = camera.backgroundColor;
        Vector3 savedCameraPosition = cameraTransform.localPosition;
        Quaternion savedCameraRotation = cameraTransform.localRotation;
        Vector3 savedSpotPosition = spotTransform != null ? spotTransform.localPosition : Vector3.zero;
        Quaternion savedSpotRotation = spotTransform != null ? spotTransform.localRotation : Quaternion.identity;
        RenderTexture previousActive = RenderTexture.active;
        try
        {
            if (!BuildPreviewFigure(_suitCardFigure, _employeePreviewRoot.transform, SuitCardStageOffset, player,
                    suitId, mirrorSelectedEmote: false))
                return false;

            // A card picture fills its square edge to edge; only the big preview keeps headroom.
            PreviewCameraFrame frame = PlayerPreviewFraming.SolveCameraFrame(
                _suitCardFigure.FramingBounds, 1f, 180f, PlayerPreviewFraming.SuitCardVerticalFill, 0f);
            camera.targetTexture = target;
            camera.aspect = frame.Aspect;
            camera.fieldOfView = frame.FieldOfView;
            camera.nearClipPlane = frame.NearClip;
            camera.farClipPlane = frame.FarClip;
            camera.backgroundColor = backdrop;
            cameraTransform.localPosition = SuitCardStageOffset + new Vector3(frame.CameraX, frame.CameraY, frame.CameraZ);
            cameraTransform.localRotation = Quaternion.identity;
            if (spotTransform != null)
            {
                spotTransform.localPosition =
                    SuitCardStageOffset + new Vector3(frame.SpotlightX, frame.SpotlightY, frame.SpotlightZ);
                spotTransform.localRotation = Quaternion.identity;
            }

            camera.enabled = false;
            camera.Render();
            return true;
        }
        catch (Exception e)
        {
            if (!_suitPictureWarned)
            {
                _suitPictureWarned = true;
                Plugin.CustomLogger?.LogWarning($"[Y4NGZMenu] Suit card picture failed: {e.Message}");
            }
            return false;
        }
        finally
        {
            camera.targetTexture = savedTarget;
            camera.aspect = savedAspect;
            camera.fieldOfView = savedFov;
            camera.nearClipPlane = savedNear;
            camera.farClipPlane = savedFar;
            camera.backgroundColor = savedBackground;
            cameraTransform.localPosition = savedCameraPosition;
            cameraTransform.localRotation = savedCameraRotation;
            if (spotTransform != null)
            {
                spotTransform.localPosition = savedSpotPosition;
                spotTransform.localRotation = savedSpotRotation;
            }
            camera.enabled = false;
            RenderTexture.active = previousActive;
            _suitCardFigure.Release();
        }
    }
}
