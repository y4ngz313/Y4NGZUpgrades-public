using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Y4NGZUpgrades.Gui;

public partial class PurchaseMenu
{
    // Final names and children are fixed before the first optional theme walk or geometry capture.
    private static void PrepareTierRowPlates()
    {
        foreach (RowPlateView plate in _shell.RowPlates)
        {
            foreach (string path in new[] { "Locked", "Open/Unit" })
            {
                Transform retired = plate.Root.transform.Find(path);
                if (retired == null) continue;
                retired.SetParent(null, false);
                UnityEngine.Object.Destroy(retired.gameObject);
            }
            plate.OpenPrice.name = "TierCostPill";
        }
    }

    private static readonly Dictionary<Transform, Action> TreeGeometry = new Dictionary<Transform, Action>();

    // Pool entries return to their authored geometry before either layout binds them.
    private static void RestoreTreeGeometry(Transform root)
    {
        if (root == null) return;
        if (!TreeGeometry.TryGetValue(root, out Action restore))
        {
            var restores = new List<Action>();
            foreach (RectTransform rect in root.GetComponentsInChildren<RectTransform>(true))
            {
                Vector2 min = rect.anchorMin, max = rect.anchorMax, pivot = rect.pivot;
                Vector2 position = rect.anchoredPosition, size = rect.sizeDelta;
                restores.Add(() =>
                {
                    if (rect == null) return;
                    rect.anchorMin = min; rect.anchorMax = max; rect.pivot = pivot;
                    rect.anchoredPosition = position; rect.sizeDelta = size;
                });
            }
            foreach (TMP_Text text in root.GetComponentsInChildren<TMP_Text>(true))
            {
                float size = text.fontSize, spacing = text.characterSpacing, lineSpacing = text.lineSpacing;
                TextAlignmentOptions alignment = text.alignment;
                bool autosize = text.enableAutoSizing;
                string content = text.text;
                restores.Add(() =>
                {
                    if (text == null) return;
                    text.fontSize = size; text.characterSpacing = spacing; text.lineSpacing = lineSpacing;
                    text.alignment = alignment; text.enableAutoSizing = autosize;
                    text.text = content;
                });
            }
            foreach (HorizontalLayoutGroup group in root.GetComponentsInChildren<HorizontalLayoutGroup>(true))
            {
                float spacing = group.spacing;
                bool width = group.childControlWidth, height = group.childControlHeight;
                restores.Add(() => { if (group == null) return; group.spacing = spacing; group.childControlWidth = width; group.childControlHeight = height; });
            }
            foreach (Image image in root.GetComponentsInChildren<Image>(true))
            {
                float multiplier = image.pixelsPerUnitMultiplier;
                restores.Add(() => { if (image != null && image.pixelsPerUnitMultiplier != multiplier) image.pixelsPerUnitMultiplier = multiplier; });
            }
            restore = () => { foreach (Action action in restores) action(); };
            TreeGeometry.Add(root, restore);
        }
        restore();
    }

}
