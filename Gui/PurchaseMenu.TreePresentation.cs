using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Gui;

// #806 P2: the drawn tree's chrome around its nodes: the four left-gutter row plates (price per row, or
// the lock and have/gate while the row's tier gate is shut), the lit and dim line layers, and the 0.48 s
// emphasis a purchase that opens a tier plays on that row's plate.
public partial class PurchaseMenu
{
    private static readonly HashSet<int> _pendingTierUnlocks = new HashSet<int>();
    // Lock glyph, 5 px gap, then the have/gate text: centred on the plate as one pair (A9 row heading).
    private const float RowPlateGlyphGap = 5f;
    private const float TierUnlockSeconds = 0.48f;

    // What the last successful purchase left for the repaint after it (ShowActiveUpgradeCatalog): the
    // focus key of the node bought, and the lowest tier it opened in its tree.
    private static string _pendingPurchaseFlashKey;
    private static int _pendingUnlockedTier = SkillTreeTierPresentation.NoTier;
    private static UpgradeTree _pendingUnlockedTreeClass;

    // Row r (1-4, bottom-up) sells ranks at r tokens ("4+" on row 4) and opens once the tree holds the gate
    // of tier r (the catalog's GatesFor, stored on the tree definition). have = ranks owned in this tree.
    private static void BindRowPlates(Y4NGZSkillTreeDefinition tree)
    {
        int have = Y4NGZUpgradeManager.GetTreeInvestment(tree.Tree);
        bool reduceMotion = Plugin.ReduceMenuMotion?.Value ?? false;
        RowPlateView[] plates = _shell.RowPlates;
        for (int row = 1; row <= plates.Length; row++)
        {
            RowPlateView plate = plates[row - 1];
            TierUnlockFeedback pulse = plate.Root.GetComponent<TierUnlockFeedback>();
            if (pulse != null)
                pulse.Stop();

            int gate = tree.GetGateRequirement(row);
            bool open = have >= gate;
            string price = row.ToString(CultureInfo.InvariantCulture) + (row == plates.Length ? "+" : "");
            string unit = row == 1 ? CurrencySingular : CurrencyPlural;

            plate.RootGroup.alpha = 1f;
            plate.Plate.color = open
                ? Palette.Shade(Palette.Accent, 0.16f, 0.95f)
                : Palette.Shade(Palette.BgInput, 0.40f, 0.96f);
            plate.Frame.color = open ? Palette.Alpha(Palette.Accent, 0.90f) : Palette.Alpha(Palette.Locked, 0.60f);
            plate.Open.SetActive(open);
            plate.Locked.SetActive(!open);
            if (open)
            {
                plate.OpenPrice.text = price;
                plate.OpenPrice.color = Palette.Accent;
                plate.OpenUnit.text = unit;
                plate.OpenUnit.color = Palette.RowButtonText;
            }
            else
            {
                plate.LockedPrice.text = price;
                plate.LockedPrice.color = Palette.Locked;
                plate.LockedUnit.text = unit;
                plate.LockedUnit.color = Palette.Locked;
                plate.LockGlyph.color = Palette.Locked;
                plate.HaveGate.text = have.ToString(CultureInfo.InvariantCulture) + "/" + gate.ToString(CultureInfo.InvariantCulture);
                plate.HaveGate.color = Palette.Locked;
                CentreLockPair(plate);
            }

            if (open && _pendingTierUnlocks.Contains(row) && !reduceMotion)
            {
                if (pulse == null)
                    pulse = plate.Root.AddComponent<TierUnlockFeedback>();
                pulse.Begin(plate.Plate, plate.OpenPrice);
            }
        }
    }

    // The glyph and the measured have/gate text share the plate's centre line.
    private static void CentreLockPair(RowPlateView plate)
    {
        RectTransform glyph = plate.LockGlyph.rectTransform;
        RectTransform text = plate.HaveGate.rectTransform;
        float textWidth = Mathf.Ceil(plate.HaveGate.GetPreferredValues(plate.HaveGate.text).x);
        float glyphWidth = glyph.rect.width;
        float left = (plate.Rect.rect.width - (glyphWidth + RowPlateGlyphGap + textWidth)) * 0.5f;
        glyph.anchoredPosition = new Vector2(left, glyph.anchoredPosition.y);
        text.anchoredPosition = new Vector2(left + glyphWidth + RowPlateGlyphGap, text.anchoredPosition.y);
        text.sizeDelta = new Vector2(textWidth + 1f, text.sizeDelta.y);
    }

    // Lit lines (the requirement is owned) go on LinesLit in Accent and dim ones on LinesDim in Locked; each
    // layer's authored CanvasGroup (0.60, 0.30) is the only alpha, so joints and crossings never double up.
    private static void BindTreeLines(SkillTreeLayoutResult layout)
    {
        LineLayers layers = SkillTreeLayout.LineRects(layout, id => Y4NGZUpgradeManager.GetLevel(id) > 0);
        ShowLineLayer(_litLines, NewLitLineView, layers.Lit, layers.LitExtra, Palette.Accent);
        ShowLineLayer(_dimLines, NewDimLineView, layers.Dim, layers.DimExtra, Palette.Locked);
    }

    private static void HideTreeLines()
    {
        _litLines?.Show(0, NewLitLineView);
        _dimLines?.Show(0, NewDimLineView);
    }

    private static TreeLineView NewLitLineView(Transform root) => new TreeLineView(root, PlayerMenuPaths.LitLine.Template);
    private static TreeLineView NewDimLineView(Transform root) => new TreeLineView(root, PlayerMenuPaths.DimLine.Template);

    private static void ShowLineLayer(TemplateList<TreeLineView> list, Func<Transform, TreeLineView> view,
        IReadOnlyList<TagRect> rects, IReadOnlyList<SkillTreeLine> extras, Color color)
    {
        IReadOnlyList<TreeLineView> lines = list.Show(rects.Count + extras.Count, view);
        for (int i = 0; i < rects.Count; i++)
        {
            TagRect r = rects[i];
            RectTransform rect = lines[i].Rect;
            rect.pivot = new Vector2(0f, 1f);
            rect.localRotation = Quaternion.identity;
            rect.anchoredPosition = TreeAreaPoint(r.Left, r.Top);
            rect.sizeDelta = new Vector2((float)r.Width, (float)r.Height);
            lines[i].RootImage.color = color;
        }

        // An extra requirement is a straight centre-to-centre segment: a 3-unit bar rotated about its middle.
        for (int i = 0; i < extras.Count; i++)
        {
            SkillTreeLine line = extras[i];
            RectTransform rect = lines[rects.Count + i].Rect;
            double dx = line.X1 - line.X0;
            double dy = line.Y1 - line.Y0;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = TreeAreaPoint((line.X0 + line.X1) / 2, (line.Y0 + line.Y1) / 2);
            rect.sizeDelta = new Vector2((float)Math.Sqrt(dx * dx + dy * dy), (float)SkillTreeLayout.LineWidth);
            // Reference y grows downward, Unity's upward: the angle flips sign.
            rect.localRotation = Quaternion.Euler(0f, 0f, (float)(-Math.Atan2(dy, dx) * 180.0 / Math.PI));
            lines[rects.Count + i].RootImage.color = color;
        }
    }

    // Runs once a purchase has gone through, before the catalog repaints.
    private static void RecordTierUnlocks(UpgradeTree tree, int before)
    {
        _pendingTierUnlocks.Clear();
        // GENERAL has no gate, so nothing in it can open a tier: it never raises the unlock popup.
        if (tree == UpgradeTree.General)
        {
            _pendingPurchaseFlashKey = string.IsNullOrEmpty(_selectedSkillTreeNodeId)
                ? null
                : "node:" + _selectedSkillTreeNodeId;
            _pendingUnlockedTier = SkillTreeTierPresentation.NoTier;
            _pendingUnlockedTreeClass = tree;
            return;
        }

        int after = Y4NGZUpgradeManager.GetTreeInvestment(tree);
        int lowest = SkillTreeTierPresentation.NoTier;
        foreach (var node in Y4NGZUpgradeManager.GetSkillTreeNodes(tree))
        {
            if (node.GateRequirement > before && node.GateRequirement <= after)
            {
                _pendingTierUnlocks.Add(node.Tier);
                if (lowest == SkillTreeTierPresentation.NoTier || node.Tier < lowest)
                    lowest = node.Tier;
            }
        }

        // The inspector's purchase button belongs to the selected node, so that is the node bought.
        _pendingPurchaseFlashKey = string.IsNullOrEmpty(_selectedSkillTreeNodeId)
            ? null
            : "node:" + _selectedSkillTreeNodeId;
        _pendingUnlockedTier = lowest == SkillTreeTierPresentation.NoTier
            ? lowest
            : SkillTreeTierPresentation.BandTier(lowest);
        _pendingUnlockedTreeClass = tree;
    }

    // Lives on a shell RowPlate_n for the shell's lifetime; each pulse restarts it. The repaint rebinds
    // the plate's colours, so Stop drops a running pulse without restoring stale ones.
    private sealed class TierUnlockFeedback : MonoBehaviour
    {
        internal void Begin(Image plate, TMP_Text price)
        {
            StopAllCoroutines();
            StartCoroutine(Play(plate, price));
        }

        internal void Stop() { StopAllCoroutines(); }

        private IEnumerator Play(Image plate, TMP_Text price)
        {
            Color rest = plate.color;
            Color textRest = price.color;
            Color lit = Palette.Shade(Palette.Accent, 0.24f, 0.96f);
            float elapsed = 0f;
            while (elapsed < TierUnlockSeconds)
            {
                elapsed += Time.unscaledDeltaTime;
                float emphasis = 1f - Mathf.SmoothStep(0f, 1f, elapsed / TierUnlockSeconds);
                plate.color = Color.Lerp(rest, lit, emphasis);
                price.color = Color.Lerp(textRest, Palette.Gold, emphasis);
                yield return null;
            }
            plate.color = rest;
            price.color = textRest;
        }
    }
}
