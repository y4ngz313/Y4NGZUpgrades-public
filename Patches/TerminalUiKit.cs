using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// The shared green-terminal screen look: palette, pixel sprite, screen font, text and image
    /// builders, and change-only color writes. Used by the Field Operations tablet screen and the
    /// Courier Drone pilot HUD.
    /// </summary>
    internal static class TerminalUiKit
    {
        // Contrast budget. Each color is alpha-composited over ScreenPanel and measured as a WCAG
        // relative-luminance ratio; primary text needs 7:1, secondary 4.5:1. The measured ratios
        // are recorded in docs/WORKFLOW_MOVEMENT_AND_TABLET_RUNTIME.md - re-derive them if a value
        // changes. Do not drop the alpha of a text color to "de-emphasise" it: ScreenDim at 0.72
        // measures 3.39:1 and fails the gate that the same color at 0.95 passes.
        internal static readonly Color ScreenGreen = new Color(0.13f, 1f, 0.18f, 0.95f);   // 13.00:1
        internal static readonly Color ScreenDim = new Color(0.10f, 0.62f, 0.16f, 0.95f);  //  5.13:1
        internal static readonly Color ScreenPanel = new Color(0.012f, 0.055f, 0.03f, 1f); // background
        internal static readonly Color ScreenAmber = new Color(1f, 0.70f, 0.26f, 0.95f);   //  9.94:1
        internal static readonly Color ScreenCyan = new Color(0.30f, 0.95f, 1f, 0.92f);    // 12.27:1
        internal static readonly Color ScreenRed = new Color(1f, 0.26f, 0.22f, 0.95f);     //  5.20:1

        private static Sprite _pixelSprite;
        private static TMP_FontAsset _font;
        private static readonly Dictionary<TMP_Text, Color> CachedTextColors = new Dictionary<TMP_Text, Color>();
        private static readonly Dictionary<Graphic, Color> CachedGraphicColors = new Dictionary<Graphic, Color>();

        internal static TMP_FontAsset ResolveFont()
        {
            if (_font != null)
                return _font;
            try
            {
                if (HUDManager.Instance != null && HUDManager.Instance.controlTipLines != null)
                {
                    for (int i = 0; i < HUDManager.Instance.controlTipLines.Length; i++)
                    {
                        TextMeshProUGUI line = HUDManager.Instance.controlTipLines[i];
                        if (line != null && line.font != null)
                        {
                            _font = line.font;
                            return _font;
                        }
                    }
                }
            }
            catch
            {
                return null;
            }
            return null;
        }

        internal static Sprite GetPixelSprite()
        {
            if (_pixelSprite != null)
                return _pixelSprite;

            Texture2D tex = new Texture2D(1, 1, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            tex.SetPixel(0, 0, Color.white);
            tex.Apply(false, true);
            _pixelSprite = Sprite.Create(tex, new Rect(0f, 0f, 1f, 1f), new Vector2(0.5f, 0.5f));
            _pixelSprite.hideFlags = HideFlags.HideAndDontSave;
            return _pixelSprite;
        }

        internal static TextMeshProUGUI CreateText(string name, Transform parent, string text, float size, FontStyles style, TextAlignmentOptions alignment, Vector2 anchor, Vector2 boxSize, Color color)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = anchor;
            rt.anchorMax = anchor;
            rt.pivot = new Vector2(alignment == TextAlignmentOptions.Right ? 1f : alignment == TextAlignmentOptions.Center ? 0.5f : 0f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = boxSize;
            TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
            tmp.text = text;
            tmp.fontSize = size;
            tmp.fontStyle = style;
            tmp.alignment = alignment;
            tmp.color = color;
            tmp.raycastTarget = false;
            tmp.enableWordWrapping = false;
            TMP_FontAsset font = ResolveFont();
            if (font != null)
                tmp.font = font;
            return tmp;
        }

        internal static Image CreateImage(string name, Transform parent, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax, Color color)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.offsetMin = offsetMin;
            rt.offsetMax = offsetMax;
            Image img = go.AddComponent<Image>();
            img.sprite = GetPixelSprite();
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        internal static void BuildSegmentRow(Transform parent, string name, float anchorMinX, float anchorMaxX, float anchorMinY, float anchorMaxY, int count, List<Image> output, float segmentInset = 8f)
        {
            output.Clear();
            GameObject rowGo = new GameObject(name);
            rowGo.transform.SetParent(parent, false);
            RectTransform row = rowGo.AddComponent<RectTransform>();
            row.anchorMin = new Vector2(anchorMinX, anchorMinY);
            row.anchorMax = new Vector2(anchorMaxX, anchorMaxY);
            row.offsetMin = Vector2.zero;
            row.offsetMax = Vector2.zero;
            for (int i = 0; i < count; i++)
            {
                Image segment = CreateImage("Segment" + i, row,
                    new Vector2(i / (float)count, 0f),
                    new Vector2((i + 1) / (float)count, 1f),
                    new Vector2(segmentInset, 0f), new Vector2(-segmentInset, 0f),
                    ScreenGreen);
                output.Add(segment);
            }
        }

        internal static void BuildBoxOutline(RectTransform parent, string name, Vector2 anchorMin, Vector2 anchorMax, float thickness, Color color)
        {
            GameObject boxGo = new GameObject(name);
            boxGo.transform.SetParent(parent, false);
            RectTransform box = boxGo.AddComponent<RectTransform>();
            box.anchorMin = anchorMin;
            box.anchorMax = anchorMax;
            box.offsetMin = Vector2.zero;
            box.offsetMax = Vector2.zero;
            CreateImage("Top", box, new Vector2(0f, 1f), Vector2.one, new Vector2(0f, -thickness), Vector2.zero, color);
            CreateImage("Bottom", box, Vector2.zero, new Vector2(1f, 0f), Vector2.zero, new Vector2(0f, thickness), color);
            CreateImage("Left", box, Vector2.zero, new Vector2(0f, 1f), Vector2.zero, new Vector2(thickness, 0f), color);
            CreateImage("Right", box, new Vector2(1f, 0f), Vector2.one, new Vector2(-thickness, 0f), Vector2.zero, color);
        }

        internal static void SetSegmentBar(List<Image> segments, float normalized, Color litColor)
        {
            int lit = Mathf.RoundToInt(Mathf.Clamp01(normalized) * segments.Count);
            for (int i = 0; i < segments.Count; i++)
            {
                if (segments[i] == null)
                    continue;
                SetColorIfChanged(segments[i], i < lit
                    ? litColor
                    : new Color(litColor.r, litColor.g, litColor.b, 0.14f));
            }
        }

        internal static void SetColorIfChanged(TMP_Text target, Color value)
        {
            if (target == null)
                return;
            if (CachedTextColors.TryGetValue(target, out Color cached) && cached == value)
                return;
            if (!CachedTextColors.ContainsKey(target) && target.color == value)
            {
                CachedTextColors[target] = value;
                return;
            }

            target.color = value;
            CachedTextColors[target] = value;
        }

        internal static void SetColorIfChanged(Graphic target, Color value)
        {
            if (target == null)
                return;
            if (CachedGraphicColors.TryGetValue(target, out Color cached) && cached == value)
                return;
            if (!CachedGraphicColors.ContainsKey(target) && target.color == value)
            {
                CachedGraphicColors[target] = value;
                return;
            }

            target.color = value;
            CachedGraphicColors[target] = value;
        }

        internal static void ClearColorWriteCaches()
        {
            CachedTextColors.Clear();
            CachedGraphicColors.Clear();
        }

        /// <summary>
        /// Drops these graphics from the change-only color cache, so a torn-down screen leaves no
        /// destroyed keys behind. The pilot HUD calls it for every segment list it handed to
        /// <see cref="SetSegmentBar"/> before it destroys them.
        /// </summary>
        internal static void ForgetColorWrites(List<Image> graphics)
        {
            if (graphics == null)
                return;
            for (int i = 0; i < graphics.Count; i++)
            {
                if (!ReferenceEquals(graphics[i], null))
                    CachedGraphicColors.Remove(graphics[i]);
            }
        }
    }
}
