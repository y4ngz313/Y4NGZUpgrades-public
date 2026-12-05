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
    // FocusTag/Label sits 14 px in from either end of the tag.
    private const float FocusTagPadding = 28f;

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

    // One solve per tree, run again only when its inputs (ids, names, catalog order, tiers, rows, requirements)
    // change, so reopening the menu or repainting after a purchase lays nothing out; a new menu width (ReflowK)
    // only draws the same solve wider.
    // readonly and free of views, so the close sweep keeps it; a catalog change clears it (FlushCatalogRedraw).
    private static readonly Dictionary<UpgradeTree, TreeLayoutEntry> _treeLayouts =
        new Dictionary<UpgradeTree, TreeLayoutEntry>();

    private sealed class TreeLayoutEntry
    {
        internal readonly SkillTreeLayoutNode[] Inputs;
        internal readonly SkillTreeLayoutResult Layout;
        internal readonly SkillTreeNav Nav;
        // Each node's focus name tag, placed the first time the node is focused; the entry dies with the layout cache.
        internal readonly TagPlacement[] Tags;

        internal TreeLayoutEntry(SkillTreeLayoutNode[] inputs, SkillTreeLayoutResult layout, SkillTreeNav nav)
        {
            Inputs = inputs;
            Layout = layout;
            Nav = nav;
            Tags = new TagPlacement[layout.Nodes.Count];
        }
    }

    private struct TagPlacement
    {
        internal bool Placed;
        /// <summary>False when no candidate fit inside the tree area.</summary>
        internal bool Fits;
        internal TagRect Rect;
    }

    // Hover and focus of one bound node or tile; a pooled view's relay points at its latest binding.
    private sealed class TreeNodeBinding
    {
        internal TreeNodeView View;
        internal Color Frame;
        internal Color FrameHover;
        // Set on a small or gate-locked node, whose name is not drawn on it: focus shows the name tag.
        internal string TagName;
        internal TreeLayoutEntry Entry;
        internal int NodeIndex;

        internal void SetHovered(bool hovered)
        {
            View.Frame.color = hovered ? FrameHover : Frame;
            MarkHudSurfaceDirty();
        }

        internal void SetFocused(bool focused) => ShowFocusTag(this, focused);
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
        SetFooterHint(HintMinimal);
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

        ShowCatalogPage(treeArea: true, tabs: true, upgrades: false);
        BuildSkillTreeNavigation(trees, activeTree);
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
        SetFooterHint(HintDetails, scrolls);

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
        _pendingTierUnlocks.Clear();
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
        TreeLayoutEntry entry = LayoutFor(tree.Tree, nodes);
        SkillTreeLayoutResult layout = entry.Layout;
        ShowTreeChrome(rowPlates: true, generalHeading: false);
        BindRowPlates(tree);
        BindTreeLines(layout);
        _treeKeyRule = TreeKeyRule.Cone;
        _treeNav = entry.Nav;

        int wallet = SafeCurrency();
        for (int i = 0; i < nodes.Count; i++)
        {
            Y4NGZSkillTreeNodeDefinition node = nodes[i];
            // The cache matched these inputs in this order, so box i is node i.
            SkillTreeNodeBox box = layout.Nodes[i];
            upgradesById.TryGetValue(node.UpgradeId, out Y4NGZUpgradeNode upgrade);
            SkillTreeNodeLook look = DescribeTreeNode(node, upgrade, wallet, box.Row, box.Large, gridTile: false);
            int price = NextRankPrice(upgrade);
            Vector2 topLeft = TreeAreaPoint(box.X - box.Width / 2, box.Y - box.Height / 2);

            TreeNodeBinding binding;
            if (box.Large)
            {
                TreeNodeLargeView view = _treeNodeLargePool.Rent(_shell.TreeNodes);
                binding = BindTreeNode(view, node, upgrade, look, topLeft, (float)box.Width, (float)box.Height);
                BindLargeMarks(view, look, box.NameLines, (float)box.Width, price);
            }
            else
            {
                TreeNodeSmallView view = _treeNodeSmallPool.Rent(_shell.TreeNodes);
                binding = BindTreeNode(view, node, upgrade, look, topLeft, (float)box.Width, (float)box.Height);
                BindSmallMarks(view, look, price);
            }

            Action<bool> onFocusChanged = null;
            if (!box.Large || look.ShowLock)
            {
                binding.TagName = node.DisplayName.ToUpperInvariant();
                binding.Entry = entry;
                binding.NodeIndex = i;
                onFocusChanged = binding.SetFocused;
            }

            // Rows top to bottom, columns by the solved x: the generic walk's cells (the inspector's W/S back here).
            RegisterFocusTarget(NodeFocusKey(node.UpgradeId), binding.View.Rect, binding.View.RootButton,
                UpgradeTreeRules.TierCount - box.Row, (int)Math.Round(layout.NavPoints[i].X), null, onFocusChanged);
        }
        return nodes[0].UpgradeId;
    }

    private static TreeLayoutEntry LayoutFor(UpgradeTree tree, List<Y4NGZSkillTreeNodeDefinition> nodes)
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

        double spread = ReflowK;
        bool solved = _treeLayouts.TryGetValue(tree, out TreeLayoutEntry cached) && SameLayoutInputs(cached.Inputs, inputs);
        if (solved && cached.Layout.Spread == spread)
            return cached;

        SkillTreeLayoutResult layout = (solved ? cached.Layout : SkillTreeLayout.Compute(inputs)).WithSpread(spread);
        var entry = new TreeLayoutEntry(inputs, layout, solved ? cached.Nav : new SkillTreeNav(layout.NavPoints));
        _treeLayouts[tree] = entry;
        return entry;
    }

    private static bool SameLayoutInputs(SkillTreeLayoutNode[] a, SkillTreeLayoutNode[] b)
    {
        if (a.Length != b.Length)
            return false;
        for (int i = 0; i < a.Length; i++)
        {
            SkillTreeLayoutNode x = a[i];
            SkillTreeLayoutNode y = b[i];
            if (!string.Equals(x.Id, y.Id, StringComparison.Ordinal)
                || !string.Equals(x.Name, y.Name, StringComparison.Ordinal)
                || x.CatalogOrder != y.CatalogOrder || x.Tier != y.Tier || x.Row != y.Row
                || x.Requires.Count != y.Requires.Count)
                return false;
            for (int r = 0; r < x.Requires.Count; r++)
            {
                if (!string.Equals(x.Requires[r], y.Requires[r], StringComparison.Ordinal))
                    return false;
            }
        }
        return true;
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
            scrolls = RenderTileGrid(ordered, upgradesById, width, general: true);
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

    // - UPGRADES page (#435, #806) -
    // The SeparateCatalog layout, and LGU-only mode with Late Game Upgrades installed, sell every imported
    // Late Game Upgrades row here: one scrolling grid of large tiles sorted by price, with no tabs, no rank
    // gate and no requirements. Those rows register with gate 0 and no connections, and GetSkillTreeNodes
    // already excludes them. ShowUpgradeCatalog only calls this with at least one row.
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
        ShowCatalogPage(treeArea: false, tabs: false, upgrades: true);
        List<Y4NGZSkillTreeNodeDefinition> ordered = OrderTiles(nodes, upgradesById, out float width);
        bool scrolls = RenderTileGrid(ordered, upgradesById, width, general: false);
        SetFooterHint(HintDetails, scrolls);

        Y4NGZSkillTreeNodeDefinition selectedNode = SelectSkillTreeNodeForRender(nodes, previousNodeId);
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
            RenderInspectorPlaceholder("UPGRADES",
                "Imported upgrades from Late Game Upgrades. Select one to read its file.");
        }

        RetargetVanishedFocus(ordered[0].UpgradeId);
        CommitFocusTargets();
        _pendingTierUnlocks.Clear();
    }

    // The UPGRADES page's grid: tiles in the scrolled content, the scrollbar, grid keys. True when it scrolls.
    // An overflowing GENERAL (general) moves the page's top from the tree top (236) to the bottom of the tab
    // strip (288): heading strip 288-324 with GENERAL's heading, viewport and scrollbar track 324-912.
    private static bool RenderTileGrid(List<Y4NGZSkillTreeNodeDefinition> ordered,
        Dictionary<string, Y4NGZUpgradeNode> upgradesById, float width, bool general)
    {
        UpgradeTileGrid.GridLayout grid = UpgradeTileGrid.Layout(ordered.Count, width,
            general ? UpgradeTileGrid.GeneralViewTop : UpgradeTileGrid.ViewTop, UpgradeTileGrid.ViewBottom, ReflowK);
        RectTransform page = _shell.UpgradesPage;
        float pageTop = general ? UpgradeTileGrid.GeneralStripTop - (float)SkillTreeLayout.TreeTop : 0f;
        page.offsetMax = new Vector2(page.offsetMax.x, -pageTop);
        _shell.UpgradesHeadingText.text = general ? _shell.GeneralHeading.text : UpgradesHeadingCaption;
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
        return SkillTreeNodeLooks.Classify(in input);
    }

    private static int NextRankPrice(Y4NGZUpgradeNode upgrade) =>
        upgrade == null ? int.MaxValue : ComputeEffectivePrice(upgrade);

    // The parts both node prefabs share. Everything a pooled node may carry is re-bound.
    private static TreeNodeBinding BindTreeNode(TreeNodeView view, Y4NGZSkillTreeNodeDefinition node,
        Y4NGZUpgradeNode upgrade, in SkillTreeNodeLook look, Vector2 topLeft, float width, float height)
    {
        view.Root.name = "TreeNode_" + node.UpgradeId;
        RectTransform rect = view.Rect;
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

    // The name tag beside a focused small or gate-locked node, placed by the A9 rule clear of other nodes.
    private static void ShowFocusTag(TreeNodeBinding node, bool focused)
    {
        if (_shell == null)
            return;
        RectTransform tag = _shell.FocusTag;
        if (!focused)
        {
            tag.gameObject.SetActive(false);
            return;
        }

        TextMeshProUGUI label = _shell.FocusTagLabel;
        label.text = node.TagName;
        ref TagPlacement placement = ref node.Entry.Tags[node.NodeIndex];
        if (!placement.Placed)
        {
            float width = Mathf.Ceil(label.GetPreferredValues(node.TagName).x) + FocusTagPadding;
            try
            {
                placement.Rect = SkillTreeLayout.PlaceFocusTag(node.Entry.Layout, node.Entry.Layout.Nodes[node.NodeIndex].Id,
                    width);
                placement.Fits = true;
            }
            catch (ArgumentException)
            {
                // No candidate fits inside the tree area: the inspector still names the node.
                placement.Fits = false;
            }
            placement.Placed = true;
        }

        if (!placement.Fits)
        {
            tag.gameObject.SetActive(false);
            return;
        }
        TagRect place = placement.Rect;
        tag.anchoredPosition = TreeAreaPoint(place.Left, place.Top);
        tag.sizeDelta = new Vector2((float)place.Width, (float)place.Height);
        tag.gameObject.SetActive(true);
        MarkHudSurfaceDirty();
    }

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
            _pendingFocusKey = _activeClassFocusKey;
    }

    // - Shared by both catalogs -

    /// <summary>
    /// Re-enters whichever catalog the player is standing in. Both live in <c>_listView</c>, so a
    /// purchase, a refused quote or an expiring notice must repaint the one on screen instead of
    /// dropping an UPGRADES browser back into the class trees (#435). A purchase recorded by
    /// <see cref="RecordTierUnlocks"/> is announced once, after the repaint that shows it: the node
    /// bought flashes, and the lowest tier it opened gets its notice.
    /// </summary>
    private static void ShowActiveUpgradeCatalog(bool shared, bool resetScroll = false)
    {
        string flashKey = _pendingPurchaseFlashKey;
        int unlockedTier = _pendingUnlockedTier;
        UpgradeTree unlockedTree = _pendingUnlockedTreeClass;
        _pendingPurchaseFlashKey = null;
        _pendingUnlockedTier = SkillTreeTierPresentation.NoTier;

        if (_augmentsActive)
            showAugments(resetScroll);
        else
            showUpgrades(shared, resetScroll);

        if (flashKey != null)
            FlashPurchased(flashKey);
        if (unlockedTier != SkillTreeTierPresentation.NoTier)
            ShowTierUnlockPopup(unlockedTier, SkillTreeDisplayName(unlockedTree));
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
    }

    // Nulls the view-backed state of the catalogs on close and on the theme rebuild (ReleaseViews).
    private static void ReleaseSkillTreeViews()
    {
        _treeKeyRule = TreeKeyRule.None;
        _tabPinnedForSelectionId = null;
        _treeNav = null;
        _tileGridIds.Clear();
        _catalogRedrawPending = false;
        _pendingPurchaseFlashKey = null;
        _pendingUnlockedTier = SkillTreeTierPresentation.NoTier;
    }

    // Tree tiles fit the drawing, not the PNG's transparent canvas (UpgradeIconLoader.VisibleUvRect).
    // The icon slot carries no fitter, so the window's shorter side widens to the slot's aspect around
    // the drawing - what FitInParent did - and slides back inside the texture when it fits there.
    private static Rect FitIconUvRect(Texture2D texture, RectTransform slot)
    {
        Rect uv = UpgradeIconLoader.VisibleUvRect(texture);
        Rect box = slot.rect;
        float drawingWidth = uv.width * texture.width;
        float drawingHeight = uv.height * texture.height;
        if (box.width <= 0f || box.height <= 0f || drawingWidth <= 0f || drawingHeight <= 0f)
            return uv;

        float slotAspect = box.width / box.height;
        if (drawingWidth / drawingHeight < slotAspect)
        {
            float width = drawingHeight * slotAspect / texture.width;
            uv.x = FitUvWindow(uv.center.x, width);
            uv.width = width;
        }
        else
        {
            float height = drawingWidth / slotAspect / texture.height;
            uv.y = FitUvWindow(uv.center.y, height);
            uv.height = height;
        }
        return uv;
    }

    // Start of a UV window of this size centred on centre, moved back inside 0..1 when it fits there.
    private static float FitUvWindow(float centre, float size)
    {
        float start = centre - size * 0.5f;
        return size <= 1f ? Mathf.Clamp(start, 0f, 1f - size) : start;
    }
}
