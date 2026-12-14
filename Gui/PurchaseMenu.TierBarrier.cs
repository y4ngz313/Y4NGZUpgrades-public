using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Y4NGZUpgrades.Upgrades;
using Object = UnityEngine.Object;

namespace Y4NGZUpgrades.Gui;

public partial class PurchaseMenu
{
    private static TierBarrierLayout _barrierLayout, _barrierBefore, _pendingBarrierBefore;
    private static TierBarrierView _barrier, _fallingBarrier;
    private static readonly TierBarrierAnimation BarrierTime = new TierBarrierAnimation();
    private static readonly List<(TreeNodeView View, Graphic[] Graphics, TMP_Text[] Texts)> BarrierNodes
        = new List<(TreeNodeView, Graphic[], TMP_Text[])>();
    private static CanvasGroup _barrierSnapshot;
    private static RectMask2D _barrierMask;

    private static void PrepareTierBarrierTransition(UpgradeTree tree, int before)
    {
        _pendingBarrierBefore = null;
        if (tree == UpgradeTree.General || tree != _activeSkillTreeClass || _barrierLayout == null
            || BarrierTime.Active || _barrierLayout.Frontier == 0) return;
        Y4NGZSkillTreeDefinition definition = Y4NGZUpgradeManager.GetSkillTrees().FirstOrDefault(t => t.Tree == tree);
        if (definition == null) return;
        int after = Y4NGZUpgradeManager.GetTreeInvestment(tree);
        Y4NGZSkillTreeNodeDefinition bought = Y4NGZUpgradeManager.GetSkillTreeNode(_selectedSkillTreeNodeId);
        int opened = 0;
        for (int tier = 1; tier <= 4; tier++)
        {
            int have = tree == UpgradeTree.Single ? Y4NGZUpgradeManager.GetTreeInvestmentBelowTier(tree, tier) : after;
            int prior = tree == UpgradeTree.Single
                ? have - (bought != null && bought.Tier < tier ? Math.Max(0, after - before) : 0) : before;
            int gate = definition.GetGateRequirement(tier);
            if (prior < gate && have >= gate) opened++;
        }
        if (opened != 1) return;
        _pendingBarrierBefore = _barrierLayout;
        if (Plugin.ReduceMenuMotion?.Value ?? false)
            CaptureTierSnapshot();
    }

    private static void CaptureTierSnapshot()
    {
        RectTransform root = TierBarrierView.Rect("TierBarrierSnapshot", _shell.TreeArea, 0, 0,
            _shell.TreeArea.rect.width, _shell.TreeArea.rect.height);
        _barrierSnapshot = root.gameObject.AddComponent<CanvasGroup>();
        _barrierSnapshot.interactable = _barrierSnapshot.blocksRaycasts = false;
        foreach (Transform source in new[] { _shell.TreeNodes, _shell.LinesLit, _shell.LinesDim,
            _shell.RowPlates[0].Root.transform.parent, _barrier.Root })
        {
            GameObject copy = Object.Instantiate(source.gameObject, root, false);
            copy.name = source.name;
            foreach (Animator animator in copy.GetComponentsInChildren<Animator>(true)) animator.enabled = false;
            foreach (Graphic graphic in copy.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
        }
    }

    static partial void ClearPerkEmphasis();
    static partial void RefreshPerkEmphasis();

    // Every rebuild cancels the previous driver. Only the synchronous successful-purchase repaint carries a start state.
    private static void ClearTierBarrier()
    {
        BarrierTime.Snap();
        ClearPerkEmphasis();
        BarrierNodes.Clear();
        if (_barrierMask != null) _barrierMask.enabled = false;
        if (_barrier != null) Object.Destroy(_barrier.Root.gameObject);
        if (_fallingBarrier != null) Object.Destroy(_fallingBarrier.Root.gameObject);
        _barrier = _fallingBarrier = null;
        _barrierLayout = _barrierBefore = null;
        if (_pendingBarrierBefore == null) RemoveTierSnapshot();
    }

    private static void RemoveTierSnapshot()
    {
        if (_barrierSnapshot != null)
        {
            Object.Destroy(_barrierSnapshot.gameObject);
        }
        _barrierSnapshot = null;
    }

    private static void BeginTierBarrier(TierBarrierLayout layout)
    {
        _barrierLayout = layout;
        _barrierBefore = _pendingBarrierBefore;
        _pendingBarrierBefore = null;
        if (_barrierBefore != null && (_barrierBefore.Frontier == layout.Frontier
            || _barrierBefore.Layout.Nodes.Count != layout.Layout.Nodes.Count)) _barrierBefore = null;
        if (_barrierBefore != null)
            BarrierTime.Begin(Plugin.ReduceMenuMotion?.Value ?? false, layout.Frontier == 0);
        if (layout.Frontier != 0 || _barrierBefore != null)
        {
            _barrier = new TierBarrierView(_shell.TreeArea, Palette.Accent, ReflowK);
            _barrier.Count.text = layout.Have + "/" + layout.Gate;
        }
        if (_barrierBefore != null && !BarrierTime.Reduced)
        {
            _barrierMask = _shell.TreeArea.GetComponent<RectMask2D>() ?? _shell.TreeArea.gameObject.AddComponent<RectMask2D>();
            _barrierMask.enabled = true;
            _fallingBarrier = new TierBarrierView(_shell.TreeArea, Palette.Accent, ReflowK);
            _fallingBarrier.RailGroup.alpha = 0;
            int met = _activeSkillTreeClass == UpgradeTree.Single
                ? Y4NGZUpgradeManager.GetTreeInvestmentBelowTier(UpgradeTree.Single, _barrierBefore.Frontier)
                : Y4NGZUpgradeManager.GetTreeInvestment(_activeSkillTreeClass);
            _fallingBarrier.Count.text = met + "/" + _barrierBefore.Gate;
        }
        MarkHudSurfaceDirty();
    }

    private static void BindTierNode(TreeNodeView view)
    {
        view.Rect.pivot = new Vector2(0.5f, 0.5f);
        TierNodeInk.Bind(view, view.RootButton.colors.normalColor);
        BarrierNodes.Add((view, view.Root.GetComponentsInChildren<Graphic>(true), view.Root.GetComponentsInChildren<TMP_Text>(true)));
    }

    private static void BindTierLine(TreeLineView view, SkillTreeLine line)
    {
        CanvasGroup group = view.Root.GetComponent<CanvasGroup>() ?? view.Root.AddComponent<CanvasGroup>();
        bool added = _barrierBefore != null && !_barrierBefore.Layout.Lines.Any(l =>
            l.RequirementId == line.RequirementId && l.DependentId == line.DependentId);
        group.alpha = !BarrierTime.Active ? 1 : BarrierTime.Reduced ? BarrierTime.Crossfade
            : added ? BarrierTime.Connectors : 1;
    }

    internal static void SnapTierBarrier()
    {
        bool active = BarrierTime.Active;
        BarrierTime.Snap();
        ApplyTierBarrier();
        if (active) MarkHudSurfaceDirty();
    }

    internal static void TickTierBarrier()
    {
        if (_barrierLayout == null) return;
        bool reduced = Plugin.ReduceMenuMotion?.Value ?? false;
        bool active = BarrierTime.Active;
        if (active && reduced != BarrierTime.Reduced) BarrierTime.Snap();
        if (active) BarrierTime.Advance(Time.unscaledDeltaTime);
        if (active) ApplyTierBarrier();
        if (active && !BarrierTime.Active) MarkHudSurfaceDirty();
        RefreshPerkEmphasis();
        if (_barrier != null && _barrier.Glow.color.a > 0)
            _barrier.GlowGroup.alpha = TierBarrierAnimation.IdleAlpha(Time.unscaledTime, reduced);
    }

    private static void ApplyTierBarrier()
    {
        if (_barrierLayout == null) return;
        bool active = BarrierTime.Active && _barrierBefore != null;
        bool reduced = active && BarrierTime.Reduced;
        float blend = active && !reduced ? BarrierTime.Travel : 1;
        float fade = reduced ? BarrierTime.Crossfade : 1;
        if (_barrierMask != null) _barrierMask.enabled = active && !reduced && BarrierTime.OldLock > 0;
        for (int i = 0; i < BarrierNodes.Count; i++)
        {
            var card = BarrierNodes[i];
            TreeNodeView view = card.View;
            SkillTreeNodeBox to = _barrierLayout.Layout.Nodes[i];
            SkillTreeNodeBox from = active ? _barrierBefore.Layout.Nodes[i] : to;
            float scale = Mathf.Lerp((float)(active ? _barrierBefore.Scale(i) : _barrierLayout.Scale(i)), (float)_barrierLayout.Scale(i), blend);
            view.Rect.anchoredPosition = TreeAreaPoint(to.X, Mathf.Lerp((float)from.Y, (float)to.Y, blend));
            bool refreshInk = view.Rect.localScale.x != scale || !active;
            view.Rect.localScale = new Vector3(scale, scale, 1);
            view.RootGroup.alpha = fade;
            if (refreshInk)
            {
                foreach (Graphic graphic in card.Graphics) if (graphic != null) graphic.SetVerticesDirty();
                foreach (TMP_Text text in card.Texts) if (text != null) text.havePropertiesChanged = true;
            }
        }
        BindTreeLines(active && !reduced ? _barrierLayout.ConnectorsAt(_barrierBefore, blend) : _barrierLayout.Layout.Lines);
        for (int tier = 1; tier <= 4; tier++)
        {
            RowPlateView plate = _shell.RowPlates[tier - 1];
            double y = active ? _barrierBefore.TierCentres[tier] : _barrierLayout.TierCentres[tier];
            plate.Rect.anchoredPosition = TreeAreaPoint(SkillTreeLayout.SpreadX(442, ReflowK),
                Mathf.Lerp((float)y, (float)_barrierLayout.TierCentres[tier], blend) - 12);
            plate.RootGroup.alpha = fade;
        }
        if (_barrier != null)
        {
            double target = _barrierLayout.Frontier == 0 ? _barrierBefore?.RailY ?? 0 : _barrierLayout.RailY;
            double source = active ? _barrierBefore.RailY : target;
            _barrier.Place(Mathf.Lerp((float)source, (float)target, blend));
            _barrier.LockGroup.alpha = _barrierLayout.Frontier == 0 ? 0 : active && !reduced ? BarrierTime.NewLock : fade;
            _barrier.RailGroup.alpha = active && !reduced ? BarrierTime.Rail : _barrierLayout.Frontier == 0 ? 0 : fade;
        }
        if (_fallingBarrier != null)
        {
            _fallingBarrier.Place(_barrierBefore.RailY,
                (float)(SkillTreeLayout.TreeBottom - _barrierBefore.RailY + 160) * BarrierTime.Fall,
                8 * BarrierTime.Fall, BarrierTime.Shackle);
            _fallingBarrier.LockGroup.alpha = active ? BarrierTime.OldLock : 0;
        }
        if (_barrierSnapshot != null) _barrierSnapshot.alpha = 1 - fade;
        if (!active) RemoveTierSnapshot();
    }
}
