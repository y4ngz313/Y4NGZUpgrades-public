using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Gui;

// Tier price pills and prerequisite connector layers.
public partial class PurchaseMenu
{
    private static string _pendingPurchaseFlashKey;

    private static void BindRowPlates(TierBarrierLayout layout, bool single)
    {
        for (int tier = 1; tier <= _shell.RowPlates.Length; tier++)
        {
            RowPlateView plate = _shell.RowPlates[tier - 1];
            plate.Root.name = (single ? SingleTreeLayout.RowPlatePrefix : "RowPlate_") + tier;
            RestoreTreeGeometry(plate.Root.transform);
            Vector2 corner = TreeAreaPoint(SkillTreeLayout.SpreadX(442, ReflowK), layout.TierCentres[tier] - 12);
            SetTreePart(plate.Rect, corner.x, -corner.y, 42, 24);
            plate.RootGroup.alpha = 1;
            plate.Plate.gameObject.SetActive(true);
            plate.Frame.gameObject.SetActive(true);
            plate.Plate.color = Palette.Shade(Palette.BgInput, 0.4f, 0.96f);
            plate.Frame.color = Palette.Alpha(Palette.Accent, 0.6f);
            plate.Open.SetActive(true);
            SetTreePart(plate.OpenPrice.rectTransform, 0, 0, 42, 24);
            plate.OpenPrice.text = tier.ToString(CultureInfo.InvariantCulture) + "T";
            plate.OpenPrice.fontSize = 16;
            plate.OpenPrice.alignment = TextAlignmentOptions.Center;
            plate.OpenPrice.color = Palette.Accent;
        }
    }

    private static void BindTreeLines(IReadOnlyList<SkillTreeLine> lines)
    {
        bool single = _activeSkillTreeClass == UpgradeTree.Single;
        if (!BarrierTime.Active)
        {
            _shell.LinesLit.GetComponent<CanvasGroup>().alpha = single ? 1f : 0.60f;
            _shell.LinesDim.GetComponent<CanvasGroup>().alpha = single ? 1f : 0.30f;
        }
        ShowLineLayer(_litLines, NewLitLineView, lines.Where(l => Y4NGZUpgradeManager.GetLevel(l.RequirementId) > 0).ToArray(), Palette.Accent);
        ShowLineLayer(_dimLines, NewDimLineView, lines.Where(l => Y4NGZUpgradeManager.GetLevel(l.RequirementId) == 0).ToArray(), Palette.Locked);
    }

    private static void HideTreeLines()
    {
        _litLines?.Show(0, NewLitLineView);
        _dimLines?.Show(0, NewDimLineView);
    }

    private static TreeLineView NewLitLineView(Transform root)
    {
        MarkHudSurfaceDirty();
        var view = new TreeLineView(root, PlayerMenuPaths.LitLine.Template);
        view.RootImage.color = Palette.Accent;
        return view;
    }
    private static TreeLineView NewDimLineView(Transform root)
    {
        MarkHudSurfaceDirty();
        var view = new TreeLineView(root, PlayerMenuPaths.DimLine.Template);
        view.RootImage.color = Palette.Locked;
        return view;
    }

    private static void ShowLineLayer(TemplateList<TreeLineView> list, Func<Transform, TreeLineView> view,
        IReadOnlyList<SkillTreeLine> segments, Color color)
    {
        IReadOnlyList<TreeLineView> lines = list.Show(segments.Count, view);
        for (int i = 0; i < segments.Count; i++)
        {
            SkillTreeLine line = segments[i];
            lines[i].Rect.name = (_activeSkillTreeClass == UpgradeTree.Single ? "Line_Single_" : "Line_") + i;
            PlaceTierLine(lines[i].Rect, line.X0, line.Y0, line.X1, line.Y1);
            if (!BarrierTime.Active) lines[i].RootImage.color = color;
            BindTierLine(lines[i], line);
        }
    }

    private static void PlaceTierLine(RectTransform rect, double x0, double y0, double x1, double y1)
    {
        double dx = x1 - x0, dy = y1 - y0;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = TreeAreaPoint((x0 + x1) / 2, (y0 + y1) / 2);
        rect.sizeDelta = new Vector2((float)Math.Sqrt(dx * dx + dy * dy), (float)SkillTreeLayout.LineWidth);
        rect.localRotation = Quaternion.Euler(0, 0, (float)(-Math.Atan2(dy, dx) * 180 / Math.PI));
    }

    // Called only by a successful purchase, never by opening the menu or loading a save.
    private static void RecordTierUnlocks(UpgradeTree tree, int before)
    {
        _pendingPurchaseFlashKey = string.IsNullOrEmpty(_selectedSkillTreeNodeId)
            ? null : "node:" + _selectedSkillTreeNodeId;
        PrepareTierBarrierTransition(tree, before);
    }
}
