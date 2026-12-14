using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Gui;

// #806 P2: the PERKS page and the separate-mode UPGRADES page, bound onto the authored player menu
// prefabs. A class tab draws its tree bottom-up (A9): SkillTreeLayout places the TreeNodeLarge and
// TreeNodeSmall nodes, the line layers and the focus name tag inside TreeArea, beside the four row
// plates. GENERAL and the UPGRADES page are UpgradeTileGrid grids of TreeNodeLarge tiles.
// SkillTreeNodeLooks decides every node's look; this file maps its roles onto Palette, rents the pooled
// items and wires the mouse, the W/A/S/D keys and the wheel.
public partial class PurchaseMenu
{
    private const string NodeFocusPrefix = "node:";
    private const string ClassFocusPrefix = "class:";
    // The UPGRADES page heading; an overflowing GENERAL borrows the page with GENERAL's own heading.
    private const string UpgradesHeadingCaption = "NO RANK GATE, NO REQUIREMENTS, SORTED BY PRICE";

    // How W/A/S/D walk the page on screen; Navigation.MoveFocus asks TryMoveTreeFocus first.
    private enum TreeKeyRule
    {
        /// <summary>Not a tree or grid page: the generic row and column walk.</summary>
        None,
        /// <summary>The drawn tree, and a GENERAL grid that fits: the A9 cone rule on node centres.</summary>
        Cone,
        /// <summary>The UPGRADES page and an overflowing GENERAL: grid steps that keep the focus in view.</summary>
        Grid,
    }

    private static TreeKeyRule _treeKeyRule;
    private static SkillTreeNav _treeNav;
    // The node W last left for the class tabs; S from a tab comes back to it.
    private static string _treeReturnNodeId;
    private static UpgradeTileGrid.GridLayout _tileGrid;
    private static readonly List<string> _tileGridIds = new List<string>();
    // The grid's scroll offset in reference px, kept across repaints; a tab or page switch resets it.
    private static float _tileGridOffset;
    // The selected upgrade a catalog redraw left its own tab for, to keep the focused upgrade on screen (see
    // RenderClassTrees): while that upgrade is still the selection, every repaint keeps the remembered tab
    // instead of following the selection's tree. Cleared by a node click, a tab click, a selection that is no
    // longer this id, a redraw that finds focus back on the selection's tree, and closing or releasing the views.
    private static string _tabPinnedForSelectionId;

    // Focus keys, built once per node id (the node ids are the catalog's, so the table stays small) so a key
    // press maps a focus key to its node id and back without concatenating or slicing a string. readonly: the
    // close sweep leaves it alone.
    private static readonly Dictionary<string, string> _focusKeyByNodeId =
        new Dictionary<string, string>(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> _nodeIdByFocusKey =
        new Dictionary<string, string>(StringComparer.Ordinal);
    // The active class tab's focus key, set when the tabs are bound.
    private static string _activeClassFocusKey;
    private static UpgradesSubTab _activeUpgradesSubTab = UpgradesSubTab.Enforcer;

    // Hover of one bound node or tile; a pooled view's relay points at its latest binding.
    private sealed class TreeNodeBinding
    {
        internal TreeNodeView View;
        internal Color Frame;
        internal Color FrameHover;

        internal void SetHovered(bool hovered)
        {
            View.Frame.color = hovered ? FrameHover : Frame;
            MarkHudSurfaceDirty();
        }
    }

    // - PERKS page -

    private static void RenderClassTrees(bool shared, bool resetScroll)
    {
        string previousNodeId = !string.IsNullOrEmpty(_selectedSkillTreeNodeId)
            ? _selectedSkillTreeNodeId
            : currentSelection?.Id;
        // A pin belongs to one selection: another selection, or none, ends it.
        if (_tabPinnedForSelectionId != null
            && !string.Equals(_tabPinnedForSelectionId, previousNodeId, StringComparison.OrdinalIgnoreCase))
            _tabPinnedForSelectionId = null;
        location = nameof(showUpgrades) + "," + shared;
        _activeView = () => showUpgrades(shared, resetScroll: false);
        _augmentsActive = false;
        ShowView(_listView);
        // The full hint is set only once there is a tree to walk: both early
        // returns below register zero node targets, so advertising W/S/A/D
        // there would promise bindings that do nothing.
        SetFooterPage(PlayerMenuFooterPage.Minimal);
        RefreshCurrencyDisplay();
        ClearFocusTargets();
        ClearContent();
        if (_shell == null)
            return;
        if (resetScroll)
            _tileGridOffset = 0f;

        List<Y4NGZSkillTreeDefinition> trees = Y4NGZUpgradeManager.GetSkillTrees().ToList();
        if (trees.Count == 0)
        {
            ShowCatalogPage(treeArea: false, tabs: false, upgrades: false);
            RenderInspectorPlaceholder("PERKS", "No skill-tree data is registered.");
            return;
        }

        EnsureActiveSkillTree(trees, previousNodeId);
        // A catalog change may have moved the focused upgrade to another tab than the selected one's: draw
        // that tab so focus stays on it, and keep the selection where it was.
        Y4NGZSkillTreeNodeDefinition focusedNode = RedrawFocusedNode(trees);
        if (focusedNode != null)
        {
            Y4NGZSkillTreeNodeDefinition selection = ShownOnTabs(trees, previousNodeId);
            _tabPinnedForSelectionId = SkillTreeTierPresentation.PinsSelectionTab(selection?.Tree, focusedNode.Tree)
                ? previousNodeId
                : null;
            _activeSkillTreeClass = focusedNode.Tree;
        }
        Y4NGZSkillTreeDefinition activeTree = trees.FirstOrDefault(x => x.Tree == _activeSkillTreeClass)
            ?? trees[0];
        _activeSkillTreeClass = activeTree.Tree;

        Dictionary<string, Y4NGZUpgradeNode> upgradesById = UpgradesById(shared);
        List<Y4NGZSkillTreeNodeDefinition> nodes = Y4NGZUpgradeManager
            .GetSkillTreeNodes(activeTree.Tree)
            .ToList();

        bool single = activeTree.Tree == UpgradeTree.Single;
        ShowCatalogPage(treeArea: true, tabs: !single, upgrades: false);
        if (!single)
            BuildSkillTreeNavigation(trees, activeTree);
        else
            _activeClassFocusKey = null;
        if (nodes.Count == 0)
        {
            ShowTreeChrome(rowPlates: false, generalHeading: false);
            RenderSkillTreeClassOverview(activeTree);
            // The tabs are registered: a focused tab must come back, as on every other path.
            CommitFocusTargets();
            return;
        }

        string firstNodeId;
        bool scrolls = false;
        if (activeTree.Tree == UpgradeTree.General)
            firstNodeId = RenderGeneralTiles(nodes, upgradesById, out scrolls);
        else
            firstNodeId = RenderDrawnTree(activeTree, nodes, upgradesById);
        Y4NGZSkillTreeNodeDefinition selectedNode = SelectSkillTreeNodeForRender(nodes, previousNodeId);
        if (selectedNode == null && _tabPinnedForSelectionId != null)
            selectedNode = ShownOnTabs(trees, previousNodeId);
        if (selectedNode == null && SelectionVanished(previousNodeId))
            selectedNode = nodes.First(x => x.UpgradeId == firstNodeId);
        if (selectedNode != null)
        {
            upgradesById.TryGetValue(selectedNode.UpgradeId, out Y4NGZUpgradeNode selectedUpgrade);
            RenderSkillTreeSelection(selectedNode, selectedUpgrade);
        }
        else
        {
            currentSelection = null;
            _selectedSkillTreeNodeId = null;
            RenderSkillTreeClassOverview(activeTree);
        }

        RetargetVanishedFocus(firstNodeId);
        CommitFocusTargets();
        SetFooterPage(PlayerMenuFooterPage.Perks, scrolls);
    }

    // The class tabs, pooled; each tab's label fits its width (SkillTreeTabFit).
    private static void BuildSkillTreeNavigation(
        List<Y4NGZSkillTreeDefinition> trees,
        Y4NGZSkillTreeDefinition activeTree)
    {
        for (int i = 0; i < trees.Count; i++)
        {
            Y4NGZSkillTreeDefinition tree = trees[i];
            UpgradeTree captured = tree.Tree;
            bool active = tree.Tree == activeTree.Tree;
            TreeTabView tab = _treeTabPool.Rent(_shell.TreeTabs);
            BindTabLook(tab, "TreeTab_" + tree.DisplayName, tree.DisplayName, active, () =>
            {
                MenuAudio.PlayClick();
                _activeSkillTreeClass = captured;
                _tabPinnedForSelectionId = null;
                _selectedSkillTreeNodeId = null;
                currentSelection = null;
                showUpgrades(false, resetScroll: true);
            });
            // A9: the idle class tab keeps a faint accent frame and a regular label; the active one is bold.
            if (!active)
                tab.RoundedBorder.color = Palette.Alpha(Palette.Accent, 0.32f);
            tab.Label.fontStyle = active ? FontStyles.Bold : FontStyles.Normal;
            // 26 px when the label's width measured at 26 is under the tab width - 10, else 24 (SkillTreeTabFit).
            tab.Label.enableAutoSizing = false;
            tab.Label.fontSize = SkillTreeTabFit.LargeLabelSize;
            float widthAt26 = tab.Label.GetPreferredValues(tab.Label.text).x;
            tab.Label.fontSize = SkillTreeTabFit.LabelSize(trees.Count, widthAt26, ReflowK);
            // Row -1: the tabs sit above every node; W from a node with nothing above reaches them.
            string classKey = ClassFocusPrefix + captured;
            if (active)
                _activeClassFocusKey = classKey;
            RegisterFocusTarget(classKey, tab.Rect, tab.RootButton, -1, i, null);
        }
    }

    /// <summary>
    /// One segment tab: the cosmetics ALL / OWNED / EQUIPPED filters. A fresh <c>TreeTab</c> under
    /// <paramref name="parent"/> (the caller destroys it with its container). The caller registers focus.
    /// </summary>
    internal static TreeTabView BindSegmentTab(Transform parent, string name, string caption, bool active,
        UnityAction onClick)
    {
        TreeTabView tab = PlayerMenuBinder.Instantiate(PlayerMenuPaths.TreeTab.Address, parent,
            root => new TreeTabView(root));
        BindTabLook(tab, name, caption, active, onClick);
        return tab;
    }

    // Accent frame and underline when active, dim frame when not, uppercase label. Re-binds everything a
    // pooled class tab may carry.
    private static void BindTabLook(TreeTabView tab, string name, string caption, bool active, UnityAction onClick)
    {
        tab.Root.name = name;

        Color accent = Palette.Accent;
        Color bg = active
            ? Palette.BtnActive
            : Palette.Alpha(Palette.BgRow, FillGhost);
        Color hover = active
            ? Palette.Alpha(Palette.BtnActive, 1f)
            : Palette.Alpha(Palette.BgRowHover, FillSoft);
        Color text = active
            ? accent
            : Palette.Alpha(Palette.Dim, 0.54f);

        tab.RootImage.color = bg;
        Button button = tab.RootButton;
        ColorBlock cb = button.colors;
        cb.normalColor = bg;
        cb.highlightedColor = hover;
        cb.pressedColor = hover * 0.8f;
        cb.selectedColor = hover;
        cb.disabledColor = Palette.BtnDisabled;
        cb.colorMultiplier = 1f;
        cb.fadeDuration = 0.08f;
        button.colors = cb;

        tab.Label.text = caption.ToUpperInvariant();
        tab.Label.color = text;
        tab.RoundedBorder.color = active
            ? Palette.Alpha(accent, 0.92f)
            : Palette.Alpha(Palette.BorderDim, 0.32f);
        tab.TreeTabActiveUnderline.gameObject.SetActive(active);
        if (active)
            tab.TreeTabActiveUnderline.color = Palette.Alpha(accent, 0.95f);

        button.onClick.RemoveAllListeners();
        if (onClick != null)
            button.onClick.AddListener(onClick);
    }

    // A class tree drawn bottom-up: the row plates, both line layers, then every node at its laid-out box.
    // Returns the first node's id (the fallback a vanished selection or focus lands on).
    private static string RenderDrawnTree(Y4NGZSkillTreeDefinition tree, List<Y4NGZSkillTreeNodeDefinition> nodes,
        Dictionary<string, Y4NGZUpgradeNode> upgradesById)
    {
        TierBarrierLayout presentation = LayoutFor(tree, nodes);
        SkillTreeLayoutResult layout = presentation.Layout;
        BeginTierBarrier(presentation);
        bool single = tree.Tree == UpgradeTree.Single;
        ShowTreeChrome(rowPlates: true, generalHeading: single);
        if (single)
        {
            _shell.GeneralHeading.name = SingleTreeLayout.NoteName;
            _shell.GeneralHeading.text = SingleTreeLayout.Note;
            _shell.GeneralHeading.fontSize = 18;
            _shell.GeneralHeading.characterSpacing = 0;
            _shell.GeneralHeading.color = Palette.Dim;
            SetTreePart(_shell.GeneralHeading.rectTransform,
                (float)(SkillTreeLayout.SpreadX(446, ReflowK) - SkillTreeLayout.TreeLeft), 12, 732 * ReflowK, 24);
        }
        BindRowPlates(presentation, single);
        _treeKeyRule = TreeKeyRule.Cone;
        _treeNav = new SkillTreeNav(layout.NavPoints);

        int wallet = SafeCurrency();
        for (int i = 0; i < nodes.Count; i++)
        {
            Y4NGZSkillTreeNodeDefinition node = nodes[i];
            // Layout boxes retain the catalog input order.
            SkillTreeNodeBox box = layout.Nodes[i];
            upgradesById.TryGetValue(node.UpgradeId, out Y4NGZUpgradeNode upgrade);
            SkillTreeNodeLook look = DescribeTreeNode(node, upgrade, wallet, box.Row, box.Large, gridTile: false);
            int price = NextRankPrice(upgrade);
            Vector2 topLeft = TreeAreaPoint(box.X - box.Width / 2, box.Y - box.Height / 2);

            TreeNodeBinding binding;
            if (box.Large)
            {
                TreeNodeLargeView view = _treeNodeLargePool.Rent(_shell.TreeNodes);
                binding = BindTreeNode(view, node, upgrade, look, topLeft, (float)box.Width, (float)box.Height, tierTree: true);
                BindLargeMarks(view, look, box.NameLines, (float)box.Width, price);
                BindTierTreeMarks(view, look, box.NameLines, single);
                BindPerkEmphasis(view, node, presentation, i, price);
            }
            else
            {
                TreeNodeSmallView view = _treeNodeSmallPool.Rent(_shell.TreeNodes);
                binding = BindTreeNode(view, node, upgrade, look, topLeft, (float)box.Width, (float)box.Height, tierTree: true);
                BindSmallMarks(view, look, price);
            }

            BindTierNode(binding.View);

            // Rows top to bottom, columns by the solved x: the generic walk's cells (the inspector's W/S back here).
            int navRow = single && SingleUpgradeTree.TryGet(node.UpgradeId, out var slot)
                ? slot.Row : UpgradeTreeRules.TierCount - box.Row;
            RegisterFocusTarget(NodeFocusKey(node.UpgradeId), binding.View.Rect, binding.View.RootButton,
                navRow, (int)Math.Round(layout.NavPoints[i].X), null);
        }
        ApplyTierBarrier();
        return nodes[0].UpgradeId;
    }

    private static TierBarrierLayout LayoutFor(Y4NGZSkillTreeDefinition tree, List<Y4NGZSkillTreeNodeDefinition> nodes)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < nodes.Count; i++)
            ids.Add(nodes[i].UpgradeId);

        var inputs = new SkillTreeLayoutNode[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
        {
            Y4NGZSkillTreeNodeDefinition node = nodes[i];
            // The layout draws lines only inside one tree; a requirement elsewhere is the inspector's to list.
            var requires = new List<string>(node.PrerequisiteUpgradeIds.Count);
            foreach (string id in node.PrerequisiteUpgradeIds)
            {
                if (ids.Contains(id) && id != node.UpgradeId)
                    requires.Add(id);
            }
            inputs[i] = new SkillTreeLayoutNode(node.UpgradeId, node.DisplayName, node.CatalogOrder, node.Tier,
                node.Row, requires);
        }

        return new TierBarrierLayout(inputs, tree.Tree == UpgradeTree.Single, ReflowK,
            tier => tree.Tree == UpgradeTree.Single ? Y4NGZUpgradeManager.GetTreeInvestmentBelowTier(tree.Tree, tier)
                : Y4NGZUpgradeManager.GetTreeInvestment(tree.Tree), tree.GetGateRequirement);
    }

    // GENERAL: centred rows of large tiles under the heading, sorted by price; a GENERAL too tall for the
    // tree area takes the UPGRADES page and its scroll rules instead, moved down below the class tabs.
    private static string RenderGeneralTiles(List<Y4NGZSkillTreeNodeDefinition> nodes,
        Dictionary<string, Y4NGZUpgradeNode> upgradesById, out bool scrolls)
    {
        List<Y4NGZSkillTreeNodeDefinition> ordered = OrderTiles(nodes, upgradesById, out float width);
        float k = ReflowK;
        if (UpgradeTileGrid.GeneralOverflows(ordered.Count, width, k))
        {
            ShowCatalogPage(treeArea: false, tabs: true, upgrades: true);
            scrolls = RenderTileGrid(ordered, upgradesById, width, belowTabs: true, useGeneralHeading: true);
            return ordered[0].UpgradeId;
        }

        ShowTreeChrome(rowPlates: false, generalHeading: true);
        int columns = UpgradeTileGrid.Columns(width, k);
        int wallet = SafeCurrency();
        var points = new SkillTreeNavPoint[ordered.Count];
        for (int i = 0; i < ordered.Count; i++)
        {
            Y4NGZSkillTreeNodeDefinition node = ordered[i];
            TileRect tile = UpgradeTileGrid.GeneralTile(i, ordered.Count, width, k);
            TreeNodeLargeView view = _treeNodeLargePool.Rent(_shell.TreeNodes);
            BindTile(view, node, upgradesById, wallet, TreeAreaPoint(tile.Left, tile.Top), tile.Width);
            RegisterFocusTarget(NodeFocusKey(node.UpgradeId), view.Rect, view.RootButton,
                i / columns, i % columns, null);
            points[i] = new SkillTreeNavPoint(node.UpgradeId, tile.Left + tile.Width / 2.0, tile.Top + tile.Height / 2.0);
        }
        _treeKeyRule = TreeKeyRule.Cone;
        _treeNav = new SkillTreeNav(points);
        scrolls = false;
        return ordered[0].UpgradeId;
    }

    // - UPGRADES page (#435, #806, #2226 D12) -
    // The SeparateCatalog layout, and LGU-only mode with Late Game Upgrades installed, sell imported Late
    // Game Upgrades rows here: class and OWNED sub-tabs across _shell.TreeTabs above a price-sorted tile
    // grid, hiding any empty sub-tab when 0 entries match. ShowUpgradeCatalog only calls this with >= 1 row.
    private static void RenderUpgradesGrid(List<Y4NGZSkillTreeNodeDefinition> nodes, bool resetScroll)
    {
        string previousNodeId = !string.IsNullOrEmpty(_selectedSkillTreeNodeId)
            ? _selectedSkillTreeNodeId
            : currentSelection?.Id;

        location = nameof(showAugments);
        _activeView = () => showAugments(resetScroll: false);
        _augmentsActive = true;
        ShowView(_listView);
        RefreshCurrencyDisplay();
        ClearFocusTargets();
        ClearContent();
        if (_shell == null)
            return;
        if (resetScroll)
            _tileGridOffset = 0f;

        Dictionary<string, Y4NGZUpgradeNode> upgradesById = UpgradesById(false);
        Func<Y4NGZSkillTreeNodeDefinition, int> ownedLevelOf = node =>
            upgradesById.TryGetValue(node.UpgradeId, out Y4NGZUpgradeNode up)
                ? up.GetCurrentLevel()
                : Y4NGZUpgradeManager.GetLevel(node.UpgradeId);

        List<UpgradesSubTab> availableTabs = UpgradesCatalogTabs.AvailableTabs(
            nodes, EffectiveUpgradesTabTree, ownedLevelOf);
        _activeUpgradesSubTab = UpgradesCatalogTabs.ResolveActiveTab(availableTabs, _activeUpgradesSubTab);

        List<Y4NGZSkillTreeNodeDefinition> tabNodes = availableTabs.Count > 0
            ? UpgradesCatalogTabs.FilterNodes(nodes, _activeUpgradesSubTab, EffectiveUpgradesTabTree, ownedLevelOf)
            : nodes;
        if (tabNodes.Count == 0)
            tabNodes = nodes;

        bool showTabs = availableTabs.Count > 0;
        ShowCatalogPage(treeArea: false, tabs: showTabs, upgrades: true);
        if (showTabs)
            BuildUpgradesSubTabs(availableTabs, _activeUpgradesSubTab);

        List<Y4NGZSkillTreeNodeDefinition> ordered = OrderTiles(tabNodes, upgradesById, out float width);
        bool scrolls = RenderTileGrid(ordered, upgradesById, width, belowTabs: showTabs, useGeneralHeading: false);

        Y4NGZSkillTreeNodeDefinition selectedNode = SelectSkillTreeNodeForRender(tabNodes, previousNodeId);
        if (selectedNode == null && SelectionVanished(previousNodeId))
            selectedNode = ordered[0];
        if (selectedNode != null)
        {
            upgradesById.TryGetValue(selectedNode.UpgradeId, out Y4NGZUpgradeNode selectedUpgrade);
            RenderSkillTreeSelection(selectedNode, selectedUpgrade);
        }
        else
        {
            currentSelection = null;
            _selectedSkillTreeNodeId = null;
            RenderInspectorPlaceholder(
                showTabs ? "UPGRADES - " + UpgradesCatalogTabs.DisplayName(_activeUpgradesSubTab) : "UPGRADES",
                "Imported upgrades from Late Game Upgrades. Select one to read its file.");
        }

        RetargetVanishedFocus(ordered[0].UpgradeId);
        CommitFocusTargets();
        SetFooterPage(PlayerMenuFooterPage.Upgrades, scrolls);
    }

    private static UpgradeTree EffectiveUpgradesTabTree(Y4NGZSkillTreeNodeDefinition node)
    {
        if (node == null)
            return UpgradeTree.Enforcer;
        UpgradeTree home = UpgradeCatalogTable.TryGet(node.UpgradeId, out UpgradeCatalogTable.Entry entry)
            ? UpgradeTreeRules.FromClass(entry.TreeClass)
            : node.Tree;
        return UpgradesCatalogTabs.ClassifyTree(node.Tree, home);
    }

    private static void BuildUpgradesSubTabs(List<UpgradesSubTab> tabs, UpgradesSubTab activeTab)
    {
        for (int i = 0; i < tabs.Count; i++)
        {
            UpgradesSubTab captured = tabs[i];
            string caption = UpgradesCatalogTabs.DisplayName(captured);
            bool active = captured == activeTab;
            TreeTabView tab = _treeTabPool.Rent(_shell.TreeTabs);
            BindTabLook(tab, "TreeTab_Upgrades_" + caption, caption, active, () =>
            {
                MenuAudio.PlayClick();
                _activeUpgradesSubTab = captured;
                _selectedSkillTreeNodeId = null;
                currentSelection = null;
                showAugments(resetScroll: true);
            });
            if (!active)
                tab.RoundedBorder.color = Palette.Alpha(Palette.Accent, 0.32f);
            tab.Label.fontStyle = active ? FontStyles.Bold : FontStyles.Normal;
            tab.Label.enableAutoSizing = false;
            tab.Label.fontSize = SkillTreeTabFit.LargeLabelSize;
            float widthAt26 = tab.Label.GetPreferredValues(tab.Label.text).x;
            tab.Label.fontSize = SkillTreeTabFit.LabelSize(tabs.Count, widthAt26, ReflowK);
            string classKey = ClassFocusPrefix + "upgrades:" + captured;
            if (active)
                _activeClassFocusKey = classKey;
            RegisterFocusTarget(classKey, tab.Rect, tab.RootButton, -1, i, null);
        }
    }

    // The UPGRADES page's grid: tiles in the scrolled content, the scrollbar, grid keys. True when it scrolls.
    // Whenever _shell.TreeTabs sits above the grid (belowTabs), the page's top moves from the tree top (236)
    // to the bottom of the tab strip (288): heading strip 288-324, viewport and scrollbar track 324-912.
    private static bool RenderTileGrid(List<Y4NGZSkillTreeNodeDefinition> ordered,
        Dictionary<string, Y4NGZUpgradeNode> upgradesById, float width, bool belowTabs, bool useGeneralHeading)
    {
        UpgradeTileGrid.GridLayout grid = UpgradeTileGrid.Layout(ordered.Count, width,
            belowTabs ? UpgradeTileGrid.GeneralViewTop : UpgradeTileGrid.ViewTop, UpgradeTileGrid.ViewBottom, ReflowK);
        RectTransform page = _shell.UpgradesPage;
        float pageTop = belowTabs ? UpgradeTileGrid.GeneralStripTop - (float)SkillTreeLayout.TreeTop : 0f;
        page.offsetMax = new Vector2(page.offsetMax.x, -pageTop);
        _shell.UpgradesHeadingText.text = useGeneralHeading ? _shell.GeneralHeading.text : UpgradesHeadingCaption;
        _tileGrid = grid;
        _treeKeyRule = TreeKeyRule.Grid;
        _tileGridIds.Clear();

        RectTransform content = _shell.UpgradesContent;
        content.sizeDelta = new Vector2(content.sizeDelta.x, grid.Content);
        int wallet = SafeCurrency();
        for (int i = 0; i < ordered.Count; i++)
        {
            Y4NGZSkillTreeNodeDefinition node = ordered[i];
            TreeNodeLargeView view = _treeNodeLargePool.Rent(content);
            BindTile(view, node, upgradesById, wallet,
                new Vector2(grid.TileLeft(i) - UpgradeTileGrid.ViewLeft, -grid.TileContentTop(i)), width);
            RegisterFocusTarget(NodeFocusKey(node.UpgradeId), view.Rect, view.RootButton,
                grid.RowOf(i), grid.ColumnOf(i), null);
            _tileGridIds.Add(node.UpgradeId);
        }
        ApplyTileGridOffset(_tileGridOffset);
        return grid.MaxScroll > 0f;
    }

    // Moves the grid content to the clamped offset and the scrollbar handle with it.
    private static void ApplyTileGridOffset(float offset)
    {
        _tileGridOffset = _tileGrid.ClampOffset(offset);
        if (_shell == null)
            return;

        RectTransform content = _shell.UpgradesContent;
        content.anchoredPosition = new Vector2(content.anchoredPosition.x, _tileGridOffset);
        TileScrollbar bar = _tileGrid.Scrollbar(_tileGridOffset);
        _shell.UpgradesScrollTrack.gameObject.SetActive(bar.Visible);
        if (bar.Visible)
        {
            // The handle hangs from the track's top edge (anchors (0,1)-(1,1)).
            float top = bar.Top - _tileGrid.Top;
            RectTransform handle = _shell.UpgradesScrollHandle;
            handle.offsetMin = new Vector2(0f, -(top + bar.Height));
            handle.offsetMax = new Vector2(0f, -top);
        }
        MarkHudSurfaceDirty();
    }

    // The UPGRADES viewport's wheel (PlayerMenuWheelRelay): whole notches, focus untouched.
    private static void OnTileGridWheel(float notches)
    {
        if (_treeKeyRule != TreeKeyRule.Grid || _shell == null || !_shell.UpgradesPage.gameObject.activeInHierarchy)
            return;
        ApplyTileGridOffset(_tileGrid.Wheel(_tileGridOffset, -notches));
    }

    // Price then name, and the one width every tile shares: the widest name's large-node width.
    private static List<Y4NGZSkillTreeNodeDefinition> OrderTiles(IEnumerable<Y4NGZSkillTreeNodeDefinition> nodes,
        Dictionary<string, Y4NGZUpgradeNode> upgradesById, out float width)
    {
        List<Y4NGZSkillTreeNodeDefinition> ordered = UpgradeTileGrid.Order(nodes,
            node => new TileKey(TileCost(node, upgradesById), node.DisplayName));
        double widest = SkillTreeLayout.LargeWidth;
        for (int i = 0; i < ordered.Count; i++)
            widest = Math.Max(widest, SkillTreeLayout.LargeWidthForName(ordered[i].DisplayName.ToUpperInvariant()));
        width = (float)widest;
        return ordered;
    }

    // The rank 1 price setting (after the token policy), not the next rank's quote, so buying never reorders.
    private static int TileCost(Y4NGZSkillTreeNodeDefinition node, Dictionary<string, Y4NGZUpgradeNode> upgradesById)
    {
        return upgradesById.TryGetValue(node.UpgradeId, out Y4NGZUpgradeNode upgrade)
            ? ResolvePurchasePrice(upgrade.UnlockPrice)
            : node.Tier;
    }

    private static void BindTile(TreeNodeLargeView view, Y4NGZSkillTreeNodeDefinition node,
        Dictionary<string, Y4NGZUpgradeNode> upgradesById, int wallet, Vector2 topLeft, float width)
    {
        upgradesById.TryGetValue(node.UpgradeId, out Y4NGZUpgradeNode upgrade);
        SkillTreeNodeLook look = DescribeTreeNode(node, upgrade, wallet, node.Row, large: true, gridTile: true);
        BindTreeNode(view, node, upgrade, look, topLeft, width, UpgradeTileGrid.TileHeight);
        string[] lines = SkillTreeLayout.NameLines(node.DisplayName.ToUpperInvariant(), width);
        BindLargeMarks(view, look, lines, width, NextRankPrice(upgrade));
    }

    // - Node binding -

    // The look of one node. Every lock decision is the manager's (GetUpgradeLock); grid tiles carry none.
    private static SkillTreeNodeLook DescribeTreeNode(Y4NGZSkillTreeNodeDefinition node, Y4NGZUpgradeNode upgrade,
        int wallet, int row, bool large, bool gridTile)
    {
        var input = new SkillTreeNodeLookInput
        {
            Wallet = wallet,
            Row = row,
            Large = large,
            GridTile = gridTile,
        };
        if (upgrade == null)
        {
            // A planned row sells no ranks: it reads as out of reach (lock, no pips, no price).
            input.MaxRanks = 1;
            input.RankGated = true;
            input.NextRankPrice = int.MaxValue;
        }
        else
        {
            int level = upgrade.GetCurrentLevel();
            input.OwnedRanks = level;
            input.MaxRanks = Mathf.Max(1, upgrade.MaxUpgrade + 1);
            input.NextRankPrice = ComputeEffectivePrice(upgrade);
            if (!gridTile)
            {
                UpgradeLock locks = Y4NGZUpgradeManager.GetUpgradeLock(node, level);
                input.RankGated = (locks & UpgradeLock.Gate) != 0;
                input.RequirementMissing = (locks & UpgradeLock.Requires) != 0;
            }
        }
        SkillTreeNodeLook look = SkillTreeNodeLooks.Classify(in input);
        return gridTile ? look : SkillTreeNodeLooks.TierTree(in input, in look);
    }

    private static int NextRankPrice(Y4NGZUpgradeNode upgrade) =>
        upgrade == null ? int.MaxValue : ComputeEffectivePrice(upgrade);

    // The parts both node prefabs share. Everything a pooled node may carry is re-bound.
    private static TreeNodeBinding BindTreeNode(TreeNodeView view, Y4NGZSkillTreeNodeDefinition node,
        Y4NGZUpgradeNode upgrade, in SkillTreeNodeLook look, Vector2 topLeft, float width, float height, bool tierTree = false)
    {
        view.Root.name = (node.Tree == UpgradeTree.Single ? "TreeNode_Single_" : "TreeNode_") + node.UpgradeId;
        RestoreTreeGeometry(view.Root.transform);
        if (tierTree)
            SetTreePart(view.Icon.rectTransform, width / 2 - SingleTreeLayout.IconSize / 2, 4,
                SingleTreeLayout.IconSize, SingleTreeLayout.IconSize);
        RectTransform rect = view.Rect;
        rect.localScale = Vector3.one;
        rect.anchoredPosition = topLeft;
        rect.sizeDelta = new Vector2(width, height);
        // The 0.55 dim goes into each graphic's colour (Dimmed), not the root CanvasGroup: a group alpha would
        // also fade the KeyboardFocusRing, which A9 draws over the dimmed node at full Gold. The group stays at
        // 1 for the menu's own fades; the ring (Animator Focus) and PurchaseFlash keep their authored colours.
        float dim = look.NodeAlpha;
        view.RootGroup.alpha = 1f;

        // The Button's ColorTint on Plate is the whole plate colour, so the Image itself stays white.
        Color plate = LookColor(look.PlateFill);
        bool outOfReach = look.State == SkillTreeNodeState.NeedsUpgrade || look.State == SkillTreeNodeState.RankGate
            || look.State == SkillTreeNodeState.Both;
        Color hoverBase = look.State == SkillTreeNodeState.Owned ? Palette.Gold
            : outOfReach ? Palette.Locked : Palette.Accent;
        view.Plate.color = Palette.Neutral;
        Button button = view.RootButton;
        button.interactable = true;
        ColorBlock cb = button.colors;
        cb.normalColor = Dimmed(plate, dim);
        cb.highlightedColor = Dimmed(Color.Lerp(plate, Palette.Shade(hoverBase, 0.24f, 0.96f), 0.5f), dim);
        cb.pressedColor = Dimmed(Palette.BtnActive * 0.7f, dim);
        cb.selectedColor = cb.normalColor;
        cb.disabledColor = cb.normalColor;
        cb.colorMultiplier = 1f;
        cb.fadeDuration = 0.06f;
        button.colors = cb;

        Color frame = LookColor(look.Frame);
        var binding = new TreeNodeBinding
        {
            View = view,
            Frame = Dimmed(frame, dim),
            FrameHover = Dimmed(Palette.Alpha(frame, Mathf.Min(1f, frame.a + 0.30f)), dim),
        };
        view.Frame.color = binding.Frame;

        Texture2D texture = LoadUpgradeIconTexture(node.IconKey);
        view.Icon.gameObject.SetActive(texture != null);
        view.Icon.texture = texture;
        if (texture != null)
        {
            view.Icon.color = Dimmed(LookColor(look.Icon), dim);
            view.Icon.uvRect = FitIconUvRect(texture, view.Icon.rectTransform);
        }

        // One pip per rank (the prefab carries six): owned ranks Gold filled, the rest Locked hollow.
        int ranks = upgrade == null ? 0 : Mathf.Max(1, upgrade.MaxUpgrade + 1);
        int pips = look.ShowPips ? Mathf.Min(ranks, view.Pips.Length) : 0;
        view.PipRow.SetActive(pips > 0);
        Sprite filled = PlayerMenuBundle.Sprite(PlayerMenuPaths.Assets.PipFilled);
        Sprite hollow = PlayerMenuBundle.Sprite(PlayerMenuPaths.Assets.PipHollow);
        for (int i = 0; i < view.Pips.Length; i++)
        {
            Image pip = view.Pips[i];
            bool shown = i < pips;
            pip.gameObject.SetActive(shown);
            if (!shown)
                continue;
            bool gold = i < look.GoldPips;
            pip.sprite = gold ? filled : hollow;
            pip.color = Dimmed(gold ? Palette.Gold : Palette.Locked, dim);
        }

        view.Link.gameObject.SetActive(look.ShowChainMark);
        view.Link.color = Dimmed(Palette.Locked, dim);

        PlayerMenuHoverRelay relay = view.Root.GetComponent<PlayerMenuHoverRelay>();
        if (relay == null)
            relay = view.Root.AddComponent<PlayerMenuHoverRelay>();
        relay.Enter = () => binding.SetHovered(true);
        relay.Exit = () => binding.SetHovered(false);

        button.onClick.RemoveAllListeners();
        button.onClick.AddListener(() =>
        {
            MenuAudio.PlayClick();
            _tabPinnedForSelectionId = null;
            RenderSkillTreeSelection(node, upgrade);
        });
        return binding;
    }

    // A large node: up to two name lines, the owned check, the next-rank price chip and the gate lock.
    private static void BindLargeMarks(TreeNodeLargeView view, in SkillTreeNodeLook look, string[] lines, float width,
        int price)
    {
        float dim = look.NodeAlpha;
        BindNameLine(view.NameLine1, look.ShowName && lines.Length > 0 ? lines[0] : null, width, dim);
        BindNameLine(view.NameLine2, look.ShowName && lines.Length > 1 ? lines[1] : null, width, dim);
        view.Check.gameObject.SetActive(look.ShowCheck);
        view.Check.color = Dimmed(Palette.Gold, dim);
        bool chip = look.ChipVisible && price != int.MaxValue;
        view.Chip.gameObject.SetActive(chip);
        if (chip)
        {
            view.Chip.text = price.ToString(CultureInfo.InvariantCulture);
            view.Chip.color = Dimmed(LookColor(look.ChipRole), dim);
        }
        view.Lock.gameObject.SetActive(look.ShowLock);
        view.Lock.color = Dimmed(Palette.Locked, dim);
    }

    private static void SetTreePart(RectTransform rect, float x, float y, float width, float height)
    {
        rect.anchorMin = rect.anchorMax = new Vector2(0, 1);
        rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition = new Vector2(x, -y);
        rect.sizeDelta = new Vector2(width, height);
    }

    private static void BindTierTreeMarks(TreeNodeLargeView view, SkillTreeNodeLook look, string[] lines, bool single)
    {
        float width = single ? (float)SingleTreeLayout.NodeWidth : (float)TierBarrierLayout.ClassWidth;
        bool requires = look.State == SkillTreeNodeState.NeedsUpgrade || look.State == SkillTreeNodeState.Both;
        Color nameColor = Dimmed(requires ? Palette.Alpha(Palette.RowButtonText, 0.75f) : Palette.RowButtonText, look.NodeAlpha);
        BindName(view.NameLine1, lines[0], single ? (lines.Length == 1 ? SingleTreeLayout.NameTop : SingleTreeLayout.NameLine1Top) : 53);
        BindName(view.NameLine2, lines.Length > 1 ? lines[1] : null, single ? SingleTreeLayout.NameLine2Top : 70);
        view.Frame.pixelsPerUnitMultiplier = SingleTreeLayout.FrameMultiplier;
        var marks = new TierTreeMarks(width);
        PlaceMark(view.Chip.rectTransform, marks.Chip);
        view.Chip.fontSize = 18;
        view.Chip.alignment = TextAlignmentOptions.Right;
        PlaceMark(view.Check.rectTransform, marks.Check);
        PlaceMark(view.Lock.rectTransform, marks.Lock);
        PlaceMark(view.Link.rectTransform, marks.Link);
        SetTreePart((RectTransform)view.PipRow.transform, 0, single ? SingleTreeLayout.PipTop : 86, width, SingleTreeLayout.PipSize);
        HorizontalLayoutGroup pips = view.PipRow.GetComponent<HorizontalLayoutGroup>();
        if (pips != null)
        {
            pips.spacing = 4;
            pips.childControlWidth = pips.childControlHeight = false;
        }
        for (int i = 0; i < view.Pips.Length; i++)
        {
            view.Pips[i].rectTransform.sizeDelta = new Vector2(SingleTreeLayout.PipSize, SingleTreeLayout.PipSize);
            view.Pips[i].color = Dimmed(i < look.GoldPips ? (single ? Palette.Accent : Palette.Gold) : Palette.Locked, look.NodeAlpha);
        }

        void BindName(TMP_Text text, string name, float top)
        {
            text.gameObject.SetActive(name != null);
            if (name == null) return;
            SetTreePart(text.rectTransform, 3, top, width - 6, single ? SingleTreeLayout.NameLineHeight : 18);
            text.text = name;
            text.fontSize = single ? SingleTreeLayout.NameFontSize : 16;
            text.characterSpacing = 9;
            text.enableAutoSizing = false;
            text.alignment = TextAlignmentOptions.Center;
            if (text.GetPreferredValues(name).x > width - 6) text.characterSpacing = 0;
            float natural = text.GetPreferredValues(name).x;
            if (natural > width - 6) text.fontSize *= (width - 6) / natural;
            text.color = nameColor;
        }
        void PlaceMark(RectTransform rect, TagRect box) =>
            SetTreePart(rect, (float)box.Left, (float)box.Top, (float)box.Width, (float)box.Height);
    }

    // The name rule squeezes a long line by up to 1 px a character (SkillTreeLayout.NameSpacing); TMP
    // spacing is in hundredths of an em, so one reference pixel is 100 / fontSize.
    private static void BindNameLine(TextMeshProUGUI label, string text, float width, float dim)
    {
        label.gameObject.SetActive(text != null);
        if (text == null)
            return;
        label.text = text;
        label.color = Dimmed(Palette.RowButtonText, dim);
        label.characterSpacing = (float)SkillTreeLayout.NameSpacing(text, width) * 100f / label.fontSize;
    }

    // A small node's marks all sit on its corner badge: the price, the owned check or the gate lock.
    private static void BindSmallMarks(TreeNodeSmallView view, in SkillTreeNodeLook look, int price)
    {
        float dim = look.NodeAlpha;
        SkillTreeSmallBadge badge = look.Badge;
        if (badge == SkillTreeSmallBadge.Price && price == int.MaxValue)
            badge = SkillTreeSmallBadge.None;
        view.Badge.SetActive(badge != SkillTreeSmallBadge.None);

        bool chip = badge == SkillTreeSmallBadge.Price;
        view.BadgePlate.gameObject.SetActive(chip);
        view.BadgeFrame.gameObject.SetActive(chip);
        view.BadgePrice.gameObject.SetActive(chip);
        if (chip)
        {
            Color role = Dimmed(LookColor(look.BadgeFrameRole), dim);
            view.BadgePlate.color = Dimmed(Palette.Shade(Palette.BgInput, 0.30f, 0.98f), dim);
            view.BadgeFrame.color = role;
            view.BadgePrice.text = price.ToString(CultureInfo.InvariantCulture);
            view.BadgePrice.color = role;
        }
        view.BadgeCheck.gameObject.SetActive(badge == SkillTreeSmallBadge.Check);
        view.BadgeCheck.color = Dimmed(Palette.Gold, dim);
        view.BadgeLock.gameObject.SetActive(badge == SkillTreeSmallBadge.Lock);
        view.BadgeLock.color = Dimmed(Palette.Locked, dim);
    }

    // The node's dim (SkillTreeNodeLook.NodeAlpha) multiplied into one graphic's colour.
    private static Color Dimmed(Color color, float dim) => Palette.Alpha(color, color.a * dim);

    // SkillTreeNodeLooks names palette roles; these are their Palette colours.
    private static Color LookColor(LookRole role)
    {
        switch (role)
        {
            case LookRole.Accent: return Palette.Accent;
            case LookRole.Gold: return Palette.Gold;
            case LookRole.Locked: return Palette.Locked;
            case LookRole.Warning: return Palette.Warning;
            case LookRole.BgInput: return Palette.BgInput;
            case LookRole.RowText: return Palette.RowButtonText;
            case LookRole.Body: return Palette.Body;
            default: return Palette.Dim;
        }
    }

    private static Color LookColor(LookTint tint) => Palette.Alpha(LookColor(tint.Role), tint.Alpha);

    private static Color LookColor(LookShade shade) =>
        Palette.Shade(LookColor(shade.Role), shade.Strength, shade.Alpha);

    // A reference-space point (1920x1080, y down) as an anchored position under TreeArea's top-left.
    private static Vector2 TreeAreaPoint(double x, double y) =>
        new Vector2((float)(x - SkillTreeLayout.TreeLeft), (float)-(y - SkillTreeLayout.TreeTop));

    // The focus key of a node, built the first time the id is seen and reused after (see _focusKeyByNodeId).
    private static string NodeFocusKey(string nodeId)
    {
        if (_focusKeyByNodeId.TryGetValue(nodeId, out string key))
            return key;
        key = NodeFocusPrefix + nodeId;
        _focusKeyByNodeId[nodeId] = key;
        _nodeIdByFocusKey[key] = nodeId;
        return key;
    }

    // - Keys -

    // Navigation.MoveFocus asks this first. True when the press was the page's to answer (a move, or
    // deliberately nothing); false leaves it to the generic walk: the inspector, and A/D along the class tabs.
    private static bool TryMoveTreeFocus(int dx, int dy)
    {
        if (_treeKeyRule == TreeKeyRule.None)
            return false;

        string key = _focusIndex >= 0 && _focusIndex < _focusTargets.Count ? _focusTargets[_focusIndex].Key : null;
        if (key == null)
            return FocusTreeNode(TreeEntryNodeId(_selectedSkillTreeNodeId));

        if (key.StartsWith(ClassFocusPrefix, StringComparison.Ordinal))
        {
            // S drops back to the node W left; W has nothing above the tabs; A/D walk the tab row.
            if (dy > 0)
            {
                FocusTreeNode(TreeEntryNodeId(_treeReturnNodeId));
                return true;
            }
            return dy < 0;
        }

        // W from the inspector goes back to the node it shows, not the nearest row; with no selection on
        // the page the generic walk answers.
        if (dy < 0 && IsInspectorFocusKey(key))
            return FocusTreeNode(_selectedSkillTreeNodeId);

        if (!_nodeIdByFocusKey.TryGetValue(key, out string nodeId))
            return false;
        if (_treeKeyRule == TreeKeyRule.Cone)
        {
            SkillTreeNavStep step = _treeNav.Step(nodeId, NavKey(dx, dy), null);
            if (step.Kind == SkillTreeNavStepKind.Node)
                FocusTreeNode(step.NodeId);
            else if (step.Kind == SkillTreeNavStepKind.Tab)
                FocusActiveClassTab(nodeId);
            return true;
        }

        int index = _tileGridIds.IndexOf(nodeId);
        if (index < 0)
            return false;
        TileGridKey gridKey = dy < 0 ? TileGridKey.Up : dy > 0 ? TileGridKey.Down
            : dx < 0 ? TileGridKey.Left : TileGridKey.Right;
        _tileGrid.Step(index, _tileGridOffset, gridKey, out int next, out float offset);
        // The scroll-edge rule also pulls back a focus the wheel scrolled away.
        ApplyTileGridOffset(offset);
        if (next != index)
            FocusTreeNode(_tileGridIds[next]);
        else if (gridKey == TileGridKey.Up)
            FocusActiveClassTab(nodeId);
        return true;
    }

    private static SkillTreeNavKey NavKey(int dx, int dy) =>
        dy < 0 ? SkillTreeNavKey.W
        : dy > 0 ? SkillTreeNavKey.S
        : dx < 0 ? SkillTreeNavKey.A
        : dx > 0 ? SkillTreeNavKey.D
        : SkillTreeNavKey.Other;

    // The node a press from the tabs (or from no focus) lands on: preferred when it is on the page, else the first.
    private static string TreeEntryNodeId(string preferred)
    {
        if (_treeKeyRule == TreeKeyRule.Cone)
        {
            SkillTreeNavStep step = _treeNav.Step(null, SkillTreeNavKey.S, preferred);
            return step.Kind == SkillTreeNavStepKind.Node ? step.NodeId : null;
        }
        if (preferred != null && _tileGridIds.Contains(preferred))
            return preferred;
        return _tileGridIds.Count > 0 ? _tileGridIds[0] : null;
    }

    private static bool FocusTreeNode(string nodeId)
    {
        int target = nodeId == null ? -1 : FindFocusTarget(NodeFocusKey(nodeId));
        if (target < 0)
            return false;
        ScrollTileIntoView(_focusTargets[target].Key);
        if (target == _focusIndex)
            return true;
        MenuAudio.PlayNav();
        SetFocusIndex(target, scrollIntoView: false);
        return true;
    }

    // Every keyboard path onto a grid tile (the grid keys, the generic walk, Tab back from the inspector, a
    // restored focus) applies the grid's scroll-edge rule; the tiles have no ScrollRect. False for anything
    // that is not a tile on the current grid.
    private static bool ScrollTileIntoView(string focusKey)
    {
        if (_treeKeyRule != TreeKeyRule.Grid || focusKey == null
            || !_nodeIdByFocusKey.TryGetValue(focusKey, out string nodeId))
            return false;
        if (_tileGridIds.IndexOf(nodeId) < 0)
            return false;
        ApplyTileGridOffset(UpgradeTileGrid.RestoredOffset(_tileGrid, _tileGridIds, nodeId, _tileGridOffset));
        return true;
    }

    // W from a node with nothing above it: the active class tab, remembering the node for S.
    private static void FocusActiveClassTab(string fromNodeId)
    {
        int tab = FindFocusTarget(_activeClassFocusKey);
        if (tab < 0)
            return;
        _treeReturnNodeId = fromNodeId;
        MenuAudio.PlayNav();
        SetFocusIndex(tab, scrollIntoView: false);
    }

    // - Repaint after a catalog change -

    // A host snapshot removed the node that was selected: the first node takes the selection.
    private static bool SelectionVanished(string previousNodeId) =>
        _catalogRedrawFallback && !string.IsNullOrEmpty(previousNodeId);

    // The upgrade's node when this page still shows it on one of its tabs (a class tree or GENERAL), else null:
    // gone from the catalog, or imported flat onto the UPGRADES page.
    private static Y4NGZSkillTreeNodeDefinition ShownOnTabs(List<Y4NGZSkillTreeDefinition> trees, string nodeId)
    {
        if (string.IsNullOrEmpty(nodeId))
            return null;
        Y4NGZSkillTreeNodeDefinition node = Y4NGZUpgradeManager.GetSkillTreeNode(nodeId);
        if (node == null || node.FlatCatalog)
            return null;
        for (int i = 0; i < trees.Count; i++)
        {
            if (trees[i].Tree == node.Tree)
                return node;
        }
        return null;
    }

    // During a catalog redraw, the node the keyboard focus was on when it still exists on one of the page's
    // tabs (its tree may be a new one), else null: nothing focused, focus on the inspector, a tab or the rail,
    // or the upgrade is gone and RetargetVanishedFocus falls back to the first node. ClearFocusTargets has
    // already moved the focused key into _pendingFocusKey.
    private static Y4NGZSkillTreeNodeDefinition RedrawFocusedNode(List<Y4NGZSkillTreeDefinition> trees)
    {
        string key = _pendingFocusKey;
        if (!_catalogRedrawFallback || string.IsNullOrEmpty(key)
            || !_nodeIdByFocusKey.TryGetValue(key, out string nodeId))
            return null;
        return ShownOnTabs(trees, nodeId);
    }

    // ...and the keyboard focus, when that was on a node (or a class tab) the snapshot removed.
    private static void RetargetVanishedFocus(string firstNodeId)
    {
        string key = _pendingFocusKey;
        if (!_catalogRedrawFallback || string.IsNullOrEmpty(key) || FindFocusTarget(key) >= 0)
            return;
        if (key.StartsWith(NodeFocusPrefix, StringComparison.Ordinal))
            _pendingFocusKey = NodeFocusKey(firstNodeId);
        else if (key.StartsWith(ClassFocusPrefix, StringComparison.Ordinal))
            _pendingFocusKey = _activeClassFocusKey ?? NodeFocusKey(firstNodeId);
    }

    // - Shared by both catalogs -

    /// <summary>
    /// Re-enters whichever catalog the player is standing in. Both live in <c>_listView</c>, so a
    /// purchase, a refused quote or an expiring notice must repaint the one on screen instead of
    /// dropping an UPGRADES browser back into the class trees (#435). A purchase recorded by
    /// <see cref="RecordTierUnlocks"/> is announced once, after the repaint that shows it: the node
    /// bought flashes and the frontier transition runs inside its tree.
    /// </summary>
    private static void ShowActiveUpgradeCatalog(bool shared, bool resetScroll = false)
    {
        string flashKey = _pendingPurchaseFlashKey;
        _pendingPurchaseFlashKey = null;

        if (_augmentsActive)
            showAugments(resetScroll);
        else
            showUpgrades(shared, resetScroll);

        if (flashKey != null)
            FlashPurchased(flashKey);
    }

    private static string SkillTreeDisplayName(UpgradeTree tree)
    {
        IReadOnlyList<Y4NGZSkillTreeDefinition> trees = Y4NGZUpgradeManager.GetSkillTrees();
        for (int i = 0; i < trees.Count; i++)
        {
            if (trees[i].Tree == tree)
                return trees[i].DisplayName;
        }
        return tree.ToString();
    }

    private static Dictionary<string, Y4NGZUpgradeNode> UpgradesById(bool shared) =>
        UpgradeApi.GetUpgradeNodes()
            .Where(x => x.SharedUpgrade == shared)
            .GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);

    // Which of the list view's layers show: the tree area (tab strip, glass, plates, lines, nodes), the
    // class tabs, and the UPGRADES page.
    private static void ShowCatalogPage(bool treeArea, bool tabs, bool upgrades)
    {
        _shell.TreeArea.gameObject.SetActive(treeArea);
        _shell.TreeTabs.gameObject.SetActive(tabs);
        _shell.UpgradesPage.gameObject.SetActive(upgrades);
    }

    private static void ShowTreeChrome(bool rowPlates, bool generalHeading)
    {
        RowPlateView[] plates = _shell.RowPlates;
        for (int i = 0; i < plates.Length; i++)
            plates[i].Root.SetActive(rowPlates);
        _shell.GeneralHeading.gameObject.SetActive(generalHeading);
    }

    // Nodes, tiles and tabs return to their pools and the lines and the tag hide, before any rebuild.
    private static void ClearContent()
    {
        ClearTierBarrier();
        _treeKeyRule = TreeKeyRule.None;
        _treeNav = null;
        _tileGridIds.Clear();
        if (_shell == null)
            return;

        MarkHudSurfaceDirty();
        _treeNodeLargePool?.ReturnAll();
        _treeNodeSmallPool?.ReturnAll();
        _treeTabPool?.ReturnAll();
        HideTreeLines();
        _shell.FocusTag.gameObject.SetActive(false);
        _shell.GeneralHeading.gameObject.SetActive(false);
        RestoreTreeGeometry(_shell.GeneralHeading.transform);
        _shell.GeneralHeading.name = "GeneralHeading";
        SetAnchoredX(_shell.GeneralHeading.rectTransform, PlayerMenuReflow.HeadingX(ReflowK));
        SetWidth(_shell.GeneralHeading.rectTransform, PlayerMenuReflow.HeadingWidth(ReflowK));
    }

    // Nulls the view-backed state of the catalogs on close and on the theme rebuild (ReleaseViews).
    private static void ReleaseSkillTreeViews()
    {
        _pendingBarrierBefore = null;
        ClearTierBarrier();
        TreeGeometry.Clear();
        _treeKeyRule = TreeKeyRule.None;
        _tabPinnedForSelectionId = null;
        _treeNav = null;
        _tileGridIds.Clear();
        _catalogRedrawPending = false;
        _pendingPurchaseFlashKey = null;
    }

    // The fixed-size icon slots retain two displayed pixels around the drawing. Source-pixel
    // padding alone can shrink below half a display pixel and leave ink on the sampling boundary.
    private static Rect FitIconUvRect(Texture2D texture, RectTransform slot)
    {
        Rect uv = UpgradeIconLoader.VisibleUvRect(texture);
        Vector2 size = slot.sizeDelta;
        TagRect fitted = UpgradeIconFit.Fit(uv.x, uv.y, uv.width, uv.height,
            texture.width, texture.height, size.x, size.y);
        return new Rect((float)fitted.Left, (float)fitted.Top, (float)fitted.Width, (float)fitted.Height);
    }
}
