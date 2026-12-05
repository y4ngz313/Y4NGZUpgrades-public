using System;
using System.Collections.Generic;
using System.Reflection;
using GameNetcodeStuff;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Y4NGZUpgrades.Upgrades;
using static Y4NGZUpgrades.Patches.TerminalUiKit;

namespace Y4NGZUpgrades.Patches
{
    internal static partial class FieldTabletScreenRuntime
    {
        /// <summary>
        /// Dev calibration pattern for the screen aperture (workstream A). Draws the render
        /// texture's own outer edge, so "flush" is a thing you can see: the amber band has to meet
        /// the bezel the whole way round with no baked albedo screen graphic showing beside it.
        /// The corner brackets make a clipped edge obvious even where the band blends into the
        /// bezel, and the readout shows the live rect so it can be nudged without alt-tabbing.
        /// </summary>
        private static void BuildCalibrationOverlay(RectTransform root)
        {
            _calibrationRoot = new GameObject("Calibration", typeof(RectTransform));
            _calibrationRoot.transform.SetParent(root, false);
            RectTransform rect = _calibrationRoot.GetComponent<RectTransform>();
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            const float border = 16f;
            CreateImage("CalEdgeTop", rect, new Vector2(0f, 1f), Vector2.one, new Vector2(0f, -border), Vector2.zero, ScreenAmber);
            CreateImage("CalEdgeBottom", rect, Vector2.zero, new Vector2(1f, 0f), Vector2.zero, new Vector2(0f, border), ScreenAmber);
            CreateImage("CalEdgeLeft", rect, Vector2.zero, new Vector2(0f, 1f), Vector2.zero, new Vector2(border, 0f), ScreenAmber);
            CreateImage("CalEdgeRight", rect, new Vector2(1f, 0f), Vector2.one, new Vector2(-border, 0f), Vector2.zero, ScreenAmber);

            BuildCalibrationCorner(rect, "CalCornerBL", new Vector2(0f, 0f), 1f, 1f);
            BuildCalibrationCorner(rect, "CalCornerBR", new Vector2(1f, 0f), -1f, 1f);
            BuildCalibrationCorner(rect, "CalCornerTL", new Vector2(0f, 1f), 1f, -1f);
            BuildCalibrationCorner(rect, "CalCornerTR", new Vector2(1f, 1f), -1f, -1f);

            const float crossArm = 220f;
            const float crossThick = 8f;
            CreateImage("CalCrossH", rect, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(-crossArm, -crossThick), new Vector2(crossArm, crossThick), ScreenCyan);
            CreateImage("CalCrossV", rect, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(-crossThick, -crossArm), new Vector2(crossThick, crossArm), ScreenCyan);

            // Kept clear of the centre crosshair's lower arm, which reaches y 0.33.
            CreateImage("CalReadoutPanel", rect, new Vector2(0.16f, 0.06f), new Vector2(0.84f, 0.31f),
                Vector2.zero, Vector2.zero, new Color(ScreenPanel.r, ScreenPanel.g, ScreenPanel.b, 0.92f));
            CreateText(rect, FieldTabletLayout.CalTitle, "APERTURE CAL", ScreenAmber);
            _calibrationOffsetReadout = CreateText(rect, FieldTabletLayout.CalOffset, string.Empty, ScreenGreen);
            _calibrationSizeReadout = CreateText(rect, FieldTabletLayout.CalSize, string.Empty, ScreenGreen);
            RefreshCalibrationReadout(ResolveScreenLocalOffset(), ResolveScreenLocalSize());

            _calibrationRoot.SetActive(false);
        }

        private static void BuildCalibrationCorner(RectTransform parent, string name, Vector2 corner, float signX, float signY)
        {
            const float arm = 260f;
            const float thick = 28f;
            const float inset = 34f;
            float nearX = inset * signX;
            float farX = (inset + arm) * signX;
            float nearY = inset * signY;
            float farY = (inset + arm) * signY;
            float thickX = (inset + thick) * signX;
            float thickY = (inset + thick) * signY;

            CreateImage(name + "H", parent, corner, corner,
                new Vector2(Mathf.Min(nearX, farX), Mathf.Min(nearY, thickY)),
                new Vector2(Mathf.Max(nearX, farX), Mathf.Max(nearY, thickY)), ScreenGreen);
            CreateImage(name + "V", parent, corner, corner,
                new Vector2(Mathf.Min(nearX, thickX), Mathf.Min(nearY, farY)),
                new Vector2(Mathf.Max(nearX, thickX), Mathf.Max(nearY, farY)), ScreenGreen);
        }

        /// <summary>
        /// A calibration-overlay text element placed by its <see cref="FieldTabletLayout"/> box (the
        /// screen itself is the bundle's prefab). Wrapping stays off. An Overflow box holds fixed strings
        /// that already fit and is never cut; every other box ellipsizes (or truncates, when the font has
        /// no U+2026), so a string that outgrows its column is cut inside it instead of running into its
        /// neighbour. Those boxes are at least <see cref="FieldTabletLayout.MinCutBoxHeightEm"/> tall, so
        /// the vertical half of the cut never blanks the line.
        /// </summary>
        private static TextMeshProUGUI CreateText(Transform parent, FieldTabletTextBox box, string text, Color color)
        {
            TextAlignmentOptions alignment = box.Align == FieldTabletTextAlign.Right ? TextAlignmentOptions.Right
                : box.Align == FieldTabletTextAlign.Center ? TextAlignmentOptions.Center
                : TextAlignmentOptions.Left;
            // Qualified: the tablet's box CreateText overload shadows the kit's.
            TextMeshProUGUI tmp = TerminalUiKit.CreateText(box.Name, parent, text, box.FontSize, box.Bold ? FontStyles.Bold : FontStyles.Normal,
                alignment, new Vector2(box.AnchorX, box.AnchorY), new Vector2(box.Width, box.Height), color);
            // The kit resolves the font without probing it; the probe sets _ellipsisGlyphSupported.
            TMP_FontAsset font = ResolveFont();
            if (font != null)
                ProbeEllipsisGlyph(font);
            tmp.overflowMode = box.Overflow ? TextOverflowModes.Overflow
                : _ellipsisGlyphSupported ? TextOverflowModes.Ellipsis
                : TextOverflowModes.Truncate;
            return tmp;
        }

        /// <summary>
        /// Text on the player's world-space crosshair canvas, NOT on the tablet screen. That canvas
        /// is a fixed 58-pixel square floating 0.8 m in front of the camera, so it is sized in that
        /// canvas's own units and is deliberately exempt from the tablet screen's typography budget.
        /// </summary>
        private static TextMeshProUGUI CreateWorldReticleText(string name, Transform parent, float size, Vector2 boxSize, Vector2 anchor)
        {
            // Qualified: the tablet's box CreateText overload shadows the kit's.
            TextMeshProUGUI tmp = TerminalUiKit.CreateText(name, parent, string.Empty, size, FontStyles.Bold, TextAlignmentOptions.Center, anchor, boxSize, ScreenAmber);
            // The reticle can be built before the screen rig (the drone pointer, or a tablet prop
            // not found yet), so it probes too: the layout's cut suffix follows the first font.
            TMP_FontAsset font = ResolveFont();
            if (font != null)
                ProbeEllipsisGlyph(font);
            return tmp;
        }

        private static void BuildSquareReticle(RectTransform root, List<Image> output, float thickness, float length, Color color)
        {
            output.Clear();
            output.Add(CreateReticleLine(root, "TopLeftH", new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, -thickness), new Vector2(length, 0f), color));
            output.Add(CreateReticleLine(root, "TopLeftV", new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, -length), new Vector2(thickness, 0f), color));
            output.Add(CreateReticleLine(root, "TopRightH", new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-length, -thickness), new Vector2(0f, 0f), color));
            output.Add(CreateReticleLine(root, "TopRightV", new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-thickness, -length), new Vector2(0f, 0f), color));
            output.Add(CreateReticleLine(root, "BottomLeftH", new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(length, thickness), color));
            output.Add(CreateReticleLine(root, "BottomLeftV", new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(thickness, length), color));
            output.Add(CreateReticleLine(root, "BottomRightH", new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-length, 0f), new Vector2(0f, thickness), color));
            output.Add(CreateReticleLine(root, "BottomRightV", new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-thickness, 0f), new Vector2(0f, length), color));
        }

        private static Image CreateReticleLine(RectTransform parent, string name, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax, Color color)
        {
            return CreateImage(name, parent, anchorMin, anchorMax, offsetMin, offsetMax, color);
        }

        private static void EnsurePlayerCrosshair(Camera camera)
        {
            if (_playerReticleRoot != null)
                return;
            if (camera == null)
                return;

            _playerReticleRoot = new GameObject("Y4NGZ_FieldTablet_PlayerWorldReticle");
            UnityEngine.Object.DontDestroyOnLoad(_playerReticleRoot);
            RectTransform rt = _playerReticleRoot.AddComponent<RectTransform>();
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(WorldReticleBasePixels, WorldReticleBasePixels);
            Canvas canvas = _playerReticleRoot.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = camera;
            canvas.sortingOrder = 0;
            CanvasGroup group = _playerReticleRoot.AddComponent<CanvasGroup>();
            group.alpha = 0f;
            group.blocksRaycasts = false;
            group.interactable = false;
            _playerReticleCanvas = canvas;
            _playerReticleGroup = group;
            _playerReticleRect = rt;
            _playerReticleCamera = camera;
            _playerReticleAppliedAlpha = 0f;
            _playerReticleAppliedSize = WorldReticleBasePixels;
            _playerReticleAppliedScale = float.NaN;
            SetLayerRecursively(_playerReticleRoot, 0);
            BuildSquareReticle(rt, PlayerReticleLines, 2.2f, 13f, ScreenAmber);
            _worldReticleLabel = CreateWorldReticleText("WorldReticleLabel", rt, WorldReticleLabelFontSize, new Vector2(150f, 18f), new Vector2(0.5f, 0f));
            _worldReticleLabel.rectTransform.anchoredPosition = new Vector2(0f, -18f);
            SetActiveIfChanged(_worldReticleLabel.gameObject, false);
            // #806: the bound key sits above the bracket (top-centre anchor, centre 11 px over the top edge).
            _worldReticleKeyLabel = CreateWorldReticleText("WorldReticleKey", rt, WorldReticleKeyFontSize, new Vector2(80f, 14f), new Vector2(0.5f, 1f));
            _worldReticleKeyLabel.rectTransform.anchoredPosition = new Vector2(0f, 11f);
            SetActiveIfChanged(_worldReticleKeyLabel.gameObject, false);
        }

        private static void SetLayerRecursively(GameObject root, int layer)
        {
            if (root == null)
                return;

            root.layer = layer;
            for (int i = 0; i < root.transform.childCount; i++)
                SetLayerRecursively(root.transform.GetChild(i).gameObject, layer);
        }
    }
}
