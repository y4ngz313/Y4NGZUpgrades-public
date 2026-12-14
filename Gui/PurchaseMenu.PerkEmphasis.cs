using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Gui;

public partial class PurchaseMenu
{
    // These graphics are presentation only. The node remains the navigation target,
    // and only the inspector can invoke a purchase.
    private sealed class PerkEmphasis
    {
        internal Y4NGZSkillTreeNodeDefinition Node;
        internal TreeNodeLargeView View;
        internal Image Cursor, Edge, NameBand, Required;
        internal bool Expanded => NameBand != null;
    }

    private static readonly List<PerkEmphasis> PerkMarks = new();
    private static string _litPerk;
    private static Image _traceStart, _traceSpine, _traceEnd;
    private static float _traceTime;

    private static Image PerkInk(Transform parent, string name, float left, float top, float width, float height)
    {
        Transform old = parent.Find(name);
        RectTransform rect = old != null ? (RectTransform)old : TierBarrierView.Rect(name, parent, left, top, width, height);
        Image ink = rect.GetComponent<Image>() ?? rect.gameObject.AddComponent<Image>();
        SetTreePart(rect, left, top, width, height);
        ink.raycastTarget = false;
        ink.gameObject.SetActive(false);
        return ink;
    }

    private static void BindPerkEmphasis(TreeNodeLargeView view, Y4NGZSkillTreeNodeDefinition node,
        TierBarrierLayout layout, int index, int price)
    {
        var box = layout.Layout.Nodes[index];
        float width = (float)box.Width, height = (float)box.Height;
        var entry = new PerkEmphasis { Node = node, View = view };
        PerkMarks.Add(entry);

        // In crowded layouts draw only inside the target, away from its neighbours.
        entry.Required = PerkInk(view.Rect, "PerkRequired", 5, height - 3, width - 10, 3);
        entry.Required.color = Palette.Accent;
        entry.Edge = PerkInk(view.Rect, "PerkEdge", 1, 5, 3, height - 10);
        entry.Edge.color = Palette.Accent;
        if (node.Tree == UpgradeTree.Single) return;

        string name = node.DisplayName.ToUpperInvariant();
        string cost = price == 0 ? "FREE" : price.ToString(System.Globalization.CultureInfo.InvariantCulture) + " T";
        TMP_Text label = view.NameLine1;
        float original = label.fontSize, spacing = label.characterSpacing;
        label.characterSpacing = 0;
        label.fontSize = 28;
        // Reserve the wider mono face before an optional skin replaces the stock font.
        float measured = Mathf.Max(label.GetPreferredValues(name).x, name.Length * 18);
        float measuredCost = view.Chip.gameObject.activeSelf ? Mathf.Max(view.Chip.GetPreferredValues(cost).x, cost.Length * 14) : 0;
        if (!layout.HasSideRoom(index, measured, measuredCost))
        {
            label.fontSize = original;
            label.characterSpacing = spacing;
            return;
        }

        float band = Mathf.Ceil(measured) + 20;
        SetTreePart(label.rectTransform, width + 16, height / 2 - 19, band, 38);
        label.text = name;
        label.color = Palette.Alpha(Palette.RowButtonText, .85f);
        view.NameLine2.text = string.Empty;
        view.NameLine2.gameObject.SetActive(false);
        SetTreePart(view.Icon.rectTransform, 20, 10, 60, 60);
        view.Icon.color = Palette.Alpha(view.Icon.color, 1);
        SetTreePart(view.Chip.rectTransform, -210, 30, 92, 36);
        view.Chip.fontSize = 22;
        if (view.Chip.gameObject.activeSelf) view.Chip.text = cost;
        SetTreePart(view.Check.rectTransform, -151, 34, 28, 28);
        SetTreePart(view.Lock.rectTransform, -151, 34, 28, 28);
        view.Lock.color = Palette.Alpha(view.Lock.color, 1);
        SetTreePart(view.Link.rectTransform, 5, 6, 15, 15);
        SetTreePart((RectTransform)view.PipRow.transform, 0, 77, width, SingleTreeLayout.PipSize);

        entry.NameBand = PerkInk(view.Rect, "PerkNameBand", width + 16, height / 2 - 19, band, 38);
        entry.NameBand.rectTransform.SetSiblingIndex(0);
        entry.NameBand.color = Color.clear;
        entry.Cursor = PerkInk(view.Rect, "PerkCursor", -20, height / 2 - 6, 12, 12);
        entry.Cursor.rectTransform.localRotation = Quaternion.Euler(0, 0, 45);
        entry.Cursor.color = Palette.Accent;
    }

    private static void SetPerkFocus(PerkEmphasis mark, bool on)
    {
        mark.Edge.gameObject.SetActive(on);
        if (!mark.Expanded) return;
        mark.Cursor.gameObject.SetActive(on);
        mark.NameBand.gameObject.SetActive(on);
        // The Hairline glyph pass reads the band's visibility on mesh rebuild.
        TMP_Text name = mark.View.NameLine1;
        name.color = Palette.Alpha(Palette.RowButtonText, on ? 1 : .85f);
        name.havePropertiesChanged = true;
        name.SetVerticesDirty();
    }

    static partial void ClearPerkEmphasis()
    {
        foreach (PerkEmphasis mark in PerkMarks)
        {
            if (mark.View.Rect == null) continue;
            SetPerkFocus(mark, false);
            mark.Required.gameObject.SetActive(false);
        }
        PerkMarks.Clear();
        _litPerk = null;
        HideTrace();
    }

    private static void HideTrace()
    {
        if (_traceSpine == null) return;
        _traceStart.gameObject.SetActive(false);
        _traceSpine.gameObject.SetActive(false);
        _traceEnd.gameObject.SetActive(false);
    }

    static partial void RefreshPerkEmphasis()
    {
        if (PerkMarks.Count == 0) return;
        string id = _selectedSkillTreeNodeId;
        if (_ringTarget != null && _nodeIdByFocusKey.TryGetValue(_ringTarget.Key, out string focused))
            id = focused;
        if (BarrierTime.Active) id = null;
        if (_litPerk != id)
        {
            _litPerk = id;
            HideTrace();
            PerkEmphasis selected = null;
            foreach (PerkEmphasis mark in PerkMarks)
            {
                bool on = mark.Node.UpgradeId == id;
                if (on) selected = mark;
                SetPerkFocus(mark, on);
                mark.Required.gameObject.SetActive(false);
            }
            if (selected != null) HighlightRequirements(selected);
            MarkHudSurfaceDirty();
        }

        if (_traceSpine != null && _traceSpine.gameObject.activeSelf && _traceTime < 1f)
        {
            _traceTime = Plugin.ReduceMenuMotion?.Value == true ? 1 : Mathf.Min(1f, _traceTime + Time.unscaledDeltaTime / .22f);
            _traceSpine.rectTransform.localScale = new Vector3(1, _traceTime, 1);
            _traceEnd.gameObject.SetActive(_traceTime >= 1);
        }
    }

    private static void HighlightRequirements(PerkEmphasis selected)
    {
        foreach (string id in selected.Node.PrerequisiteUpgradeIds)
        {
            foreach (PerkEmphasis required in PerkMarks)
            {
                if (required.Node.UpgradeId != id || required == selected) continue;
                required.Required.gameObject.SetActive(true);
                // Only one clear lane between centered nodes and the price column.
                // Never route a new line over another node, price, lock or sibling.
                if (!selected.Expanded || !required.Expanded || selected.Node.PrerequisiteUpgradeIds.Count != 1) continue;
                Vector2 start = required.View.Rect.anchoredPosition, end = selected.View.Rect.anchoredPosition;
                float lane = end.x - 96;
                Transform root = _shell.TreeArea;
                _traceStart = PerkInk(root, "PerkTraceStart", lane, -start.y, 96 - 50 * required.View.Rect.localScale.x, 2);
                _traceSpine = PerkInk(root, "PerkTraceSpine", lane, -start.y, 2, Mathf.Abs(end.y - start.y));
                _traceEnd = PerkInk(root, "PerkTraceEnd", lane, -end.y, 96 - 50 * selected.View.Rect.localScale.x, 2);
                if (end.y > start.y)
                {
                    _traceSpine.rectTransform.pivot = Vector2.zero;
                    _traceSpine.rectTransform.anchoredPosition = new Vector2(lane, start.y);
                }
                _traceStart.color = _traceSpine.color = _traceEnd.color = Palette.Accent;
                _traceStart.gameObject.SetActive(true);
                _traceSpine.gameObject.SetActive(true);
                _traceTime = 0;
            }
        }
    }
}
