using System;
using System.Collections.Generic;

namespace Y4NGZUpgrades.Gui;

internal enum InspectorLayoutMode
{
    ExpandPreview = 0,
    EmployeeFile = 1,
    UpgradeSplit = 2,
}

internal readonly struct LayoutBoxSpec
{
    internal readonly float MinHeight;
    internal readonly float PreferredHeight;
    internal readonly float FlexibleHeight;

    internal LayoutBoxSpec(float minHeight, float preferredHeight, float flexibleHeight)
    {
        MinHeight = minHeight;
        PreferredHeight = preferredHeight;
        FlexibleHeight = flexibleHeight;
    }
}

internal readonly struct InspectorPreviewLayoutPlan
{
    internal readonly LayoutBoxSpec Preview;
    internal readonly LayoutBoxSpec DescScroll;
    internal readonly LayoutBoxSpec EmployeeFileScroll;

    internal InspectorPreviewLayoutPlan(
        LayoutBoxSpec preview,
        LayoutBoxSpec descScroll,
        LayoutBoxSpec employeeFileScroll)
    {
        Preview = preview;
        DescScroll = descScroll;
        EmployeeFileScroll = employeeFileScroll;
    }
}

// Keeps the final layout available when a resize completes, is interrupted or its view is disabled.
internal sealed class InspectorPreviewResizeState
{
    internal bool Running { get; private set; }
    private bool _laidOut;
    private InspectorLayoutMode _mode;
    private InspectorPreviewLayoutPlan _plan;

    internal void Begin(InspectorLayoutMode mode, InspectorPreviewLayoutPlan plan, float start, float target, bool reduceMotion)
    {
        Running = _laidOut && !reduceMotion && Math.Abs(target - start) > 0.5f
            && !(_mode == InspectorLayoutMode.UpgradeSplit && mode == InspectorLayoutMode.UpgradeSplit);
        _laidOut = true;
        _mode = mode;
        _plan = plan;
    }

    internal InspectorPreviewLayoutPlan Stop()
    {
        Running = false;
        return _plan;
    }

    internal InspectorPreviewLayoutPlan At(float start, float target, float elapsed, bool reduceMotion, float availableHeight)
    {
        if (!Running || reduceMotion || elapsed >= PlayerPreviewFraming.ResizeSeconds) return Stop();
        float height = Math.Max(0f, Math.Min(availableHeight, PlayerPreviewFraming.ResizeHeight(start, target, elapsed, false)));
        return new InspectorPreviewLayoutPlan(new LayoutBoxSpec(height, height, 0f),
            new LayoutBoxSpec(0f, _plan.DescScroll.PreferredHeight, _plan.DescScroll.FlexibleHeight), _plan.EmployeeFileScroll);
    }
}

internal readonly struct PreviewRenderTargetSpec
{
    internal readonly int Width;
    internal readonly int Height;
    internal readonly float CameraAspect;

    internal PreviewRenderTargetSpec(int width, int height, float cameraAspect)
    {
        Width = width;
        Height = height;
        CameraAspect = cameraAspect;
    }
}

internal readonly struct PreviewLocalBounds
{
    internal readonly float CenterX;
    internal readonly float CenterY;
    internal readonly float CenterZ;
    internal readonly float SizeX;
    internal readonly float SizeY;
    internal readonly float SizeZ;

    internal PreviewLocalBounds(
        float centerX,
        float centerY,
        float centerZ,
        float sizeX,
        float sizeY,
        float sizeZ)
    {
        CenterX = centerX;
        CenterY = centerY;
        CenterZ = centerZ;
        SizeX = sizeX;
        SizeY = sizeY;
        SizeZ = sizeZ;
    }

    internal float MinX => CenterX - SizeX * 0.5f;
    internal float MaxX => CenterX + SizeX * 0.5f;
    internal float MinY => CenterY - SizeY * 0.5f;
    internal float MaxY => CenterY + SizeY * 0.5f;
    internal float MinZ => CenterZ - SizeZ * 0.5f;
    internal float MaxZ => CenterZ + SizeZ * 0.5f;

    internal static PreviewLocalBounds FromMinMax(
        float minX,
        float minY,
        float minZ,
        float maxX,
        float maxY,
        float maxZ)
    {
        return new PreviewLocalBounds(
            (minX + maxX) * 0.5f,
            (minY + maxY) * 0.5f,
            (minZ + maxZ) * 0.5f,
            maxX - minX,
            maxY - minY,
            maxZ - minZ);
    }

    internal static PreviewLocalBounds Default => new PreviewLocalBounds(
        0f,
        PlayerPreviewFraming.DefaultCenterY,
        0f,
        PlayerPreviewFraming.DefaultWidth,
        PlayerPreviewFraming.DefaultHeight,
        PlayerPreviewFraming.DefaultDepth);
}

internal readonly struct PreviewCameraFrame
{
    internal readonly float FieldOfView;
    internal readonly float Aspect;
    internal readonly float Distance;
    internal readonly float NearClip;
    internal readonly float FarClip;
    internal readonly float TargetX;
    internal readonly float TargetY;
    internal readonly float TargetZ;
    internal readonly float CameraX;
    internal readonly float CameraY;
    internal readonly float CameraZ;
    internal readonly float SpotlightX;
    internal readonly float SpotlightY;
    internal readonly float SpotlightZ;
    internal readonly float CenterPlaneHeightFill;
    internal readonly float FrontHorizontalFill;

    internal PreviewCameraFrame(
        float fieldOfView,
        float aspect,
        float distance,
        float nearClip,
        float farClip,
        float targetX,
        float targetY,
        float targetZ,
        float cameraX,
        float cameraY,
        float cameraZ,
        float spotlightX,
        float spotlightY,
        float spotlightZ,
        float centerPlaneHeightFill,
        float frontHorizontalFill)
    {
        FieldOfView = fieldOfView;
        Aspect = aspect;
        Distance = distance;
        NearClip = nearClip;
        FarClip = farClip;
        TargetX = targetX;
        TargetY = targetY;
        TargetZ = targetZ;
        CameraX = cameraX;
        CameraY = cameraY;
        CameraZ = cameraZ;
        SpotlightX = spotlightX;
        SpotlightY = spotlightY;
        SpotlightZ = spotlightZ;
        CenterPlaneHeightFill = centerPlaneHeightFill;
        FrontHorizontalFill = frontHorizontalFill;
    }
}

/// <summary>
/// Unity-free layout, render-target sizing, backdrop, and 3D camera framing rules for the right-column
/// <c>InspectorPanel</c> character preview.
/// </summary>
internal static class PlayerPreviewFraming
{
    // Right-column vertical budget inside DetailView (676 canvas units tall, 14 padding, 10 spacing).
    internal const float DetailViewHeight = 676f;
    internal const int InspectorPad = 14;
    internal const float InspectorSpacing = 10f;
    internal const float ResizeSeconds = 0.2f;

    internal static float ResizeHeight(float start, float target, float elapsed, bool reduceMotion)
    {
        float t = reduceMotion ? 1f : Clamp(elapsed / ResizeSeconds, 0f, 1f);
        return start + (target - start) * t * t * (3f - 2f * t);
    }

    /// <summary>
    /// The share of the action rows shown while the preview still holds room they need: whatever the preview
    /// keeps past <paramref name="room"/> (its room with the action at full height) comes out of the action, so
    /// the action grows in as the preview shrinks instead of the preview dropping when the action appears.
    /// </summary>
    internal static float ActionReveal(float previewHeight, float room, float actionHeight)
        => actionHeight <= 0f ? 1f : Clamp((room + actionHeight - previewHeight) / actionHeight, 0f, 1f);

    internal const float PreviewMinHeight = 220f;
    internal const float PreviewPreferredHeight = 256f;
    internal const float PreviewFlexibleHeight = 1f;

    internal const float UpgradeDescMinHeight = 224f;
    internal const float UpgradeDescPreferredHeight = 260f;
    internal const float UpgradeDescFlexibleHeight = 1f;

    internal const float EmployeeFileScrollFallbackHeight = 120f;
    internal const float EmployeeFileScrollMaxHeight = 264f;

    // Preview surface render-target sizing and reallocation hysteresis.
    internal const float DefaultViewportWidth = 446f;
    internal const float DefaultViewportHeight = 414f;
    internal const float SupersampleFactor = 1.5f;
    internal const int MinDimensionPx = 256;
    internal const int MinShortEdgePx = 480;
    internal const int MaxLongEdgePx = 1536;
    internal const int QuantizeStepPx = 16;
    internal const int RecreateDimensionThresholdPx = 32;
    internal const float RecreateRelativeThreshold = 0.06f;
    internal const float RecreateAspectThreshold = 0.04f;
    internal const float MinAspect = 0.25f;
    internal const float MaxAspect = 4.0f;

    // Portrait camera framing parameters.
    internal const float PortraitFovDegrees = 30f;
    internal const float TargetVerticalFill = 0.825f;
    internal const float MaxVerticalFrontFill = 0.90f;
    // How far above the figure's centre the camera aims, as a share of its height, so the helmet clears
    // the preview's top edge (the bounds reach below the feet and stop short of the helmet's top).
    internal const float HeadroomFraction = 0.05f;
    internal const float MaxHorizontalFill = 0.86f;
    internal const float MinCharacterHeight = 0.35f;
    internal const float MinCharacterHorizontalAxis = 0.10f;
    internal const float MaxValidRendererSpan = 6.5f;
    internal const float SpotlightDistance = 3.0f;

    // The most a framed figure's front-most head or feet edge may fill the frame's height.
    internal const float MaxFrontFillCeiling = 0.995f;

    // Suit card pictures: a square render target per suit, the figure filling most of its height.
    internal const float SuitCardVerticalFill = 0.95f;
    internal const float SuitCardDefaultIconHeight = 138f;
    internal const int SuitCardMinSidePx = 64;
    internal const int SuitCardMaxSidePx = 384;

    internal const float DefaultHeight = 2.40f;
    internal const float DefaultWidth = 0.78f;
    internal const float DefaultDepth = 0.44f;
    internal const float DefaultCenterY = 1.20f;

    internal static InspectorPreviewLayoutPlan PlanLayout(
        InspectorLayoutMode mode,
        float employeeFileContentHeight = 0f)
    {
        var preview = new LayoutBoxSpec(PreviewMinHeight, PreviewPreferredHeight, PreviewFlexibleHeight);
        switch (mode)
        {
            case InspectorLayoutMode.UpgradeSplit:
                return new InspectorPreviewLayoutPlan(
                    preview,
                    new LayoutBoxSpec(UpgradeDescMinHeight, UpgradeDescPreferredHeight, UpgradeDescFlexibleHeight),
                    new LayoutBoxSpec(EmployeeFileScrollFallbackHeight, EmployeeFileScrollFallbackHeight, 0f));

            case InspectorLayoutMode.EmployeeFile:
                float fileHeight = SolveEmployeeFileScrollHeight(employeeFileContentHeight);
                return new InspectorPreviewLayoutPlan(
                    preview,
                    new LayoutBoxSpec(UpgradeDescMinHeight, UpgradeDescPreferredHeight, 0f),
                    new LayoutBoxSpec(fileHeight, fileHeight, 0f));

            default:
                return new InspectorPreviewLayoutPlan(
                    preview,
                    new LayoutBoxSpec(UpgradeDescMinHeight, UpgradeDescPreferredHeight, 0f),
                    new LayoutBoxSpec(EmployeeFileScrollFallbackHeight, EmployeeFileScrollFallbackHeight, 0f));
        }
    }

    internal static float SolveEmployeeFileScrollHeight(float contentHeight)
    {
        if (!float.IsFinite(contentHeight) || contentHeight <= 0f)
            return EmployeeFileScrollFallbackHeight;

        float wholeUnits = (float)Math.Ceiling(contentHeight);
        return Math.Min(wholeUnits, EmployeeFileScrollMaxHeight);
    }

    /// <summary>
    /// Distributes <paramref name="containerHeight"/> across active vertical layout children using
    /// uGUI's <c>HorizontalOrVerticalLayoutGroup</c> min / preferred / flexible rules.
    /// </summary>
    internal static float[] SolveVerticalStack(
        float containerHeight,
        int verticalPadding,
        float spacing,
        IReadOnlyList<LayoutBoxSpec> activeChildren)
    {
        if (activeChildren == null || activeChildren.Count == 0)
            return Array.Empty<float>();

        int count = activeChildren.Count;
        var heights = new float[count];
        float chrome = verticalPadding + spacing * Math.Max(0, count - 1);
        float totalMin = chrome;
        float totalPreferred = chrome;
        float totalFlexible = 0f;

        for (int i = 0; i < count; i++)
        {
            LayoutBoxSpec child = activeChildren[i];
            float min = Math.Max(0f, child.MinHeight);
            float pref = Math.Max(min, child.PreferredHeight);
            float flex = Math.Max(0f, child.FlexibleHeight);
            totalMin += min;
            totalPreferred += pref;
            totalFlexible += flex;
        }

        float minToPrefLerp = 0f;
        if (totalMin != totalPreferred)
            minToPrefLerp = Clamp((containerHeight - totalMin) / (totalPreferred - totalMin), 0f, 1f);

        float flexiblePerUnit = 0f;
        if (containerHeight > totalPreferred && totalFlexible > 0f)
            flexiblePerUnit = (containerHeight - totalPreferred) / totalFlexible;

        for (int i = 0; i < count; i++)
        {
            LayoutBoxSpec child = activeChildren[i];
            float min = Math.Max(0f, child.MinHeight);
            float pref = Math.Max(min, child.PreferredHeight);
            float flex = Math.Max(0f, child.FlexibleHeight);
            float size = min + (pref - min) * minToPrefLerp;
            size += flex * flexiblePerUnit;
            heights[i] = size;
        }

        return heights;
    }

    internal static PreviewRenderTargetSpec SolveRenderTarget(
        float rectWidth,
        float rectHeight,
        float pixelScale)
    {
        if (!float.IsFinite(rectWidth) || !float.IsFinite(rectHeight) || rectWidth <= 1f || rectHeight <= 1f)
        {
            rectWidth = DefaultViewportWidth;
            rectHeight = DefaultViewportHeight;
        }

        if (!float.IsFinite(pixelScale) || pixelScale <= 0.05f)
            pixelScale = 1f;

        float aspect = Clamp(rectWidth / rectHeight, MinAspect, MaxAspect);
        float rawWidth = rectWidth * pixelScale * SupersampleFactor;
        float rawHeight = rectHeight * pixelScale * SupersampleFactor;

        float shortEdge = Math.Min(rawWidth, rawHeight);
        if (shortEdge < MinShortEdgePx && shortEdge > 0f)
        {
            float scaleUp = MinShortEdgePx / shortEdge;
            rawWidth *= scaleUp;
            rawHeight *= scaleUp;
        }

        float longEdge = Math.Max(rawWidth, rawHeight);
        if (longEdge > MaxLongEdgePx && longEdge > 0f)
        {
            float scaleDown = MaxLongEdgePx / longEdge;
            rawWidth *= scaleDown;
            rawHeight *= scaleDown;
        }

        int height = ClampInt(Quantize(rawHeight, QuantizeStepPx), MinDimensionPx, MaxLongEdgePx);
        int width = ClampInt(Quantize(height * aspect, QuantizeStepPx), MinDimensionPx, MaxLongEdgePx);
        return new PreviewRenderTargetSpec(width, height, aspect);
    }

    /// <summary>
    /// Side in pixels of a suit card picture's square render target: the card Icon rect's height in
    /// screen pixels, supersampled, quantized to 16 and clamped to [64, 384].
    /// </summary>
    internal static int SuitCardPictureSide(float iconRectHeight, float pixelScale)
    {
        if (!float.IsFinite(iconRectHeight) || iconRectHeight <= 1f)
            iconRectHeight = SuitCardDefaultIconHeight;
        if (!float.IsFinite(pixelScale) || pixelScale <= 0.05f)
            pixelScale = 1f;

        return ClampInt(
            Quantize(iconRectHeight * pixelScale * SupersampleFactor, QuantizeStepPx),
            SuitCardMinSidePx,
            SuitCardMaxSidePx);
    }

    /// <summary>
    /// Clear colour of a preview render: the colour its backing UI part shows composited over black,
    /// alpha 0. HDRP writes alpha 1 into the render texture, so this RGB is what shows behind the
    /// figure; a hidden or fully transparent part leaves black. The menu canvas blends in linear light
    /// while <c>camera.backgroundColor</c> is given in sRGB, so each sRGB channel is taken to linear,
    /// scaled by the part's alpha, and taken back to sRGB.
    /// </summary>
    internal static (float r, float g, float b, float a) BackdropClearColor(
        bool partShown,
        float r,
        float g,
        float b,
        float alpha)
    {
        if (!partShown || !(alpha > 0f))
            return (0f, 0f, 0f, 0f);

        float a = Math.Min(alpha, 1f);
        return (
            LinearToSrgb(a * SrgbToLinear(r)),
            LinearToSrgb(a * SrgbToLinear(g)),
            LinearToSrgb(a * SrgbToLinear(b)),
            0f);
    }

    // IEC 61966-2-1 sRGB transfer functions.
    private static float SrgbToLinear(float c) =>
        c <= 0.04045f ? c / 12.92f : (float)Math.Pow((c + 0.055f) / 1.055f, 2.4);

    private static float LinearToSrgb(float c) =>
        c <= 0.0031308f ? c * 12.92f : 1.055f * (float)Math.Pow(c, 1.0 / 2.4) - 0.055f;

    internal static bool ShouldRecreateRenderTexture(
        int currentWidth,
        int currentHeight,
        PreviewRenderTargetSpec desired,
        bool resizing = false)
    {
        if (currentWidth <= 0 || currentHeight <= 0)
            return true;
        if (resizing)
            return false;
        if (desired.Width <= 0 || desired.Height <= 0)
            return false;

        int deltaW = Math.Abs(desired.Width - currentWidth);
        int deltaH = Math.Abs(desired.Height - currentHeight);
        if (deltaW == 0 && deltaH == 0)
            return false;

        float currentAspect = (float)currentWidth / currentHeight;
        float desiredRtAspect = (float)desired.Width / desired.Height;
        if (Math.Abs(desiredRtAspect - currentAspect) >= RecreateAspectThreshold)
            return true;

        if (deltaW >= RecreateDimensionThresholdPx || deltaH >= RecreateDimensionThresholdPx)
            return true;

        return (float)deltaW / currentWidth >= RecreateRelativeThreshold
            || (float)deltaH / currentHeight >= RecreateRelativeThreshold;
    }

    /// <summary>
    /// Combines per-renderer local AABBs into one character bounds box, ignoring degenerate boxes
    /// and filtering oversized VFX/aura outlier meshes when valid body meshes are present.
    /// </summary>
    internal static bool TryCombineRendererBounds(
        IReadOnlyList<PreviewLocalBounds> rendererBounds,
        out PreviewLocalBounds combined)
    {
        combined = PreviewLocalBounds.Default;
        if (rendererBounds == null || rendererBounds.Count == 0)
            return false;

        bool hasBounded = false;
        for (int i = 0; i < rendererBounds.Count; i++)
        {
            PreviewLocalBounds b = rendererBounds[i];
            if (IsValidBounds(b) && MaxAxis(b) <= MaxValidRendererSpan)
            {
                hasBounded = true;
                break;
            }
        }

        bool any = false;
        float minX = 0f, minY = 0f, minZ = 0f;
        float maxX = 0f, maxY = 0f, maxZ = 0f;

        for (int i = 0; i < rendererBounds.Count; i++)
        {
            PreviewLocalBounds b = rendererBounds[i];
            if (!IsValidBounds(b))
                continue;
            if (hasBounded && MaxAxis(b) > MaxValidRendererSpan)
                continue;

            if (!any)
            {
                minX = b.MinX;
                minY = b.MinY;
                minZ = b.MinZ;
                maxX = b.MaxX;
                maxY = b.MaxY;
                maxZ = b.MaxZ;
                any = true;
            }
            else
            {
                minX = Math.Min(minX, b.MinX);
                minY = Math.Min(minY, b.MinY);
                minZ = Math.Min(minZ, b.MinZ);
                maxX = Math.Max(maxX, b.MaxX);
                maxY = Math.Max(maxY, b.MaxY);
                maxZ = Math.Max(maxZ, b.MaxZ);
            }
        }

        if (!any)
            return false;

        combined = PreviewLocalBounds.FromMinMax(minX, minY, minZ, maxX, maxY, maxZ);
        return true;
    }

    internal static PreviewLocalBounds EnvelopeBounds(PreviewLocalBounds primary, PreviewLocalBounds secondary)
    {
        if (!IsValidBounds(primary))
            return IsValidBounds(secondary) ? secondary : PreviewLocalBounds.Default;
        if (!IsValidBounds(secondary))
            return primary;

        return PreviewLocalBounds.FromMinMax(
            Math.Min(primary.MinX, secondary.MinX),
            Math.Min(primary.MinY, secondary.MinY),
            Math.Min(primary.MinZ, secondary.MinZ),
            Math.Max(primary.MaxX, secondary.MaxX),
            Math.Max(primary.MaxY, secondary.MaxY),
            Math.Max(primary.MaxZ, secondary.MaxZ));
    }

    /// <summary>
    /// Camera, clip planes and spotlight that frame <paramref name="bounds"/>. The figure's height fills
    /// <paramref name="verticalFill"/> of the frame at its centre plane (the big preview's
    /// <see cref="TargetVerticalFill"/> unless given), unless its front edge or its width needs more room.
    /// The camera aims <paramref name="headroomFraction"/> of the height above the figure's centre (the big
    /// preview's <see cref="HeadroomFraction"/> unless given) and the fill holds that lower half, so the feet
    /// keep their place and the head gets room above it.
    /// </summary>
    internal static PreviewCameraFrame SolveCameraFrame(
        PreviewLocalBounds bounds,
        float aspect,
        float yawDegrees = 180f,
        float verticalFill = TargetVerticalFill,
        float headroomFraction = HeadroomFraction)
    {
        if (!IsValidBounds(bounds))
            bounds = PreviewLocalBounds.Default;

        float sizeX = Math.Max(bounds.SizeX, MinCharacterHorizontalAxis);
        float sizeY = Math.Max(bounds.SizeY, MinCharacterHeight);
        float sizeZ = Math.Max(bounds.SizeZ, MinCharacterHorizontalAxis);
        float clampedAspect = Clamp(
            float.IsFinite(aspect) && aspect > 0.05f ? aspect : 1f,
            MinAspect,
            MaxAspect);

        float halfFovRad = PortraitFovDegrees * 0.5f * ((float)Math.PI / 180f);
        float tanHalfFovY = (float)Math.Tan(halfFovRad);
        float tanHalfFovX = clampedAspect * tanHalfFovY;

        float halfH = sizeY * 0.5f;
        float headroom = sizeY * Math.Max(0f, headroomFraction);
        float framedHalfH = halfH + headroom;
        float halfW = sizeX * 0.5f;
        float halfD = sizeZ * 0.5f;
        float halfRadiusXZ = (float)Math.Sqrt(halfW * halfW + halfD * halfD);
        float headFootRadius = Math.Min(halfW, halfD);

        float fill = float.IsFinite(verticalFill) && verticalFill > 0.05f
            ? Math.Min(verticalFill, MaxFrontFillCeiling)
            : TargetVerticalFill;
        float frontFill = Math.Min(MaxFrontFillCeiling, MaxVerticalFrontFill + (fill - TargetVerticalFill));
        float verticalDist = framedHalfH / (fill * tanHalfFovY);
        float verticalFrontDist = headFootRadius + framedHalfH / (frontFill * tanHalfFovY);
        float horizontalDist = halfRadiusXZ + halfRadiusXZ / (MaxHorizontalFill * tanHalfFovX);
        float distance = Math.Max(verticalDist, Math.Max(verticalFrontDist, horizontalDist));

        float yawRad = (float.IsFinite(yawDegrees) ? yawDegrees : 180f) * ((float)Math.PI / 180f);
        float sin = (float)Math.Sin(yawRad);
        float cos = (float)Math.Cos(yawRad);
        float targetX = bounds.CenterX * cos + bounds.CenterZ * sin;
        float targetY = bounds.CenterY + headroom;
        float targetZ = -bounds.CenterX * sin + bounds.CenterZ * cos;

        float nearClip = Clamp(distance - halfRadiusXZ * 2.5f, 0.05f, 0.50f);
        float farClip = Math.Max(20f, distance + halfRadiusXZ * 4f + 4f);
        float centerHeightFill = sizeY / (2f * distance * tanHalfFovY);
        float frontDepth = Math.Max(nearClip, distance - halfRadiusXZ);
        float frontHorizontalFill = halfRadiusXZ / (frontDepth * tanHalfFovX);

        return new PreviewCameraFrame(
            PortraitFovDegrees,
            clampedAspect,
            distance,
            nearClip,
            farClip,
            targetX,
            targetY,
            targetZ,
            targetX,
            targetY,
            targetZ - distance,
            targetX,
            targetY,
            targetZ - SpotlightDistance,
            centerHeightFill,
            frontHorizontalFill);
    }

    private static bool IsValidBounds(PreviewLocalBounds b)
    {
        return float.IsFinite(b.CenterX)
            && float.IsFinite(b.CenterY)
            && float.IsFinite(b.CenterZ)
            && float.IsFinite(b.SizeX)
            && float.IsFinite(b.SizeY)
            && float.IsFinite(b.SizeZ)
            && b.SizeY > 1e-3f
            && (b.SizeX > 1e-4f || b.SizeZ > 1e-4f);
    }

    private static float MaxAxis(PreviewLocalBounds b) =>
        Math.Max(b.SizeY, Math.Max(b.SizeX, b.SizeZ));

    private static int Quantize(float value, int step)
    {
        if (step <= 1)
            return (int)Math.Round(value, MidpointRounding.AwayFromZero);
        return (int)Math.Round(value / step, MidpointRounding.AwayFromZero) * step;
    }

    private static float Clamp(float value, float min, float max) =>
        value < min ? min : (value > max ? max : value);

    private static int ClampInt(int value, int min, int max) =>
        value < min ? min : (value > max ? max : value);
}
