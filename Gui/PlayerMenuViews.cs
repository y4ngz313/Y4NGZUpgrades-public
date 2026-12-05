using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Y4NGZUpgrades.Gui;

// Resolves the bind points of one player menu prefab instance (or prefab asset) by path, once. A missing
// node or component becomes a Missing entry ("<address>[/<template>]/<path>: missing <Type>") instead of an
// exception, so the bundle check can name every gap in one error (#1614).
internal sealed class PlayerMenuResolver
{
    internal const string RootPath = ".";

    private readonly Transform _root;
    private readonly string _address;
    private readonly string _template;
    private List<string> _missing;

    internal PlayerMenuResolver(Transform root, string address, string template = null)
    {
        _root = root;
        _address = address;
        _template = template;
        if (root == null)
            Report(RootPath, nameof(Transform));
    }

    internal IReadOnlyList<string> Missing =>
        _missing != null ? _missing : (IReadOnlyList<string>)Array.Empty<string>();

    // "." is the root itself; any other path is a Transform.Find path under it (inactive nodes included).
    internal static Transform Find(Transform root, string path)
    {
        if (root == null || string.IsNullOrEmpty(path))
            return null;
        return path == RootPath ? root : root.Find(path);
    }

    internal Transform Node(string path)
    {
        if (_root == null)
            return null;
        Transform node = Find(_root, path);
        if (node == null)
            Report(path, nameof(Transform));
        return node;
    }

    internal GameObject Go(string path)
    {
        if (_root == null)
            return null;
        Transform node = Find(_root, path);
        if (node == null)
        {
            Report(path, nameof(GameObject));
            return null;
        }

        return node.gameObject;
    }

    internal T Get<T>(string path) where T : Component
    {
        if (_root == null)
            return null;
        Transform node = Find(_root, path);
        T component = node != null ? node.GetComponent<T>() : null;
        if (component == null)
        {
            Report(path, typeof(T).Name);
            return null;
        }

        return component;
    }

    private void Report(string path, string type)
    {
        _missing ??= new List<string>();
        string owner = _template == null ? _address : _address + "/" + _template;
        _missing.Add(owner + "/" + path + ": missing " + type);
    }
}

// Base of every player menu view: handles are resolved once in the derived constructor through Resolver.
// Views are plain C# objects; PurchaseMenu keeps them in its statics and nulls them on close.
// Handle fields are named after the contract node (the path's last segment, prefixed with parent segments
// where that alone is ambiguous). A node with several handles keeps the bare name for its primary one
// (RectTransform of a container, Button, label, ScrollRect, graphic) and suffixes the others (Image,
// Animator, Group, Layout, Fitter). The prefab root's handles are RootImage, RootButton, RootGroup and
// RootAnimator; a node bound only for SetActive is a GameObject.
internal abstract class PlayerMenuView
{
    private protected readonly PlayerMenuResolver Resolver;

    private protected PlayerMenuView(Transform root, string address, string template = null)
    {
        Resolver = new PlayerMenuResolver(root, address, template);
        Root = root != null ? root.gameObject : null;
        Rect = root != null ? Resolver.Get<RectTransform>(PlayerMenuResolver.RootPath) : null;
    }

    internal IReadOnlyList<string> Missing => Resolver.Missing;
    internal GameObject Root { get; }
    internal RectTransform Rect { get; }
}

// Prefab PlayerMenuShell.
internal sealed class ShellView : PlayerMenuView
{
    internal readonly CanvasGroup RootGroup;
    internal readonly Animator RootAnimator;
    internal readonly Image Overlay;
    internal readonly RectTransform Panel;
    internal readonly Image PanelImage;
    internal readonly Image Header;
    internal readonly HorizontalLayoutGroup HeaderLayout;
    internal readonly Image HeaderBorderFrame;
    internal readonly Button EmployeeFileCell;
    internal readonly Image EmployeeFileCellImage;
    internal readonly Animator EmployeeFileCellAnimator;
    internal readonly Image EmployeeFileCellRoundedBorder;
    internal readonly TextMeshProUGUI FileTitle;
    internal readonly Image EmployeeFileCellKeyboardFocusRingRoundedBorder;
    internal readonly Image RankCell;
    internal readonly Image RankCellRoundedBorder;
    internal readonly TextMeshProUGUI RankName;
    internal readonly Image ProgBg;
    internal readonly Image ProgFill;
    internal readonly TextMeshProUGUI RankXp;
    internal readonly Image BankCell;
    internal readonly Image BankCellRoundedBorder;
    internal readonly TextMeshProUGUI Currency;
    internal readonly TextMeshProUGUI PlayerName;
    internal readonly Button ThemeButton;
    internal readonly Image ThemeButtonImage;
    internal readonly Animator ThemeButtonAnimator;
    internal readonly Image Brush;
    internal readonly Image ThemeButtonKeyboardFocusRingRoundedBorder;
    internal readonly Button CloseBtn;
    internal readonly Image CloseBtnImage;
    internal readonly Animator CloseBtnAnimator;
    internal readonly TextMeshProUGUI CloseBtnLabel;
    internal readonly Image CloseBtnKeyboardFocusRingRoundedBorder;
    internal readonly Image BodyShell;
    internal readonly Image GutterLeft;
    internal readonly Image GutterRight;
    internal readonly Image GutterTop;
    internal readonly Image GutterBottom;
    internal readonly Image GutterFooter;
    internal readonly Image GutterRail;
    internal readonly Image GutterInspector;
    internal readonly Image BodyShellBorderFrame;
    internal readonly RectTransform ModeRail;
    internal readonly Image ModeRailImage;
    internal readonly Image ModeRailRoundedBorder;
    internal readonly RectTransform EmployeeFileView;
    internal readonly Image EmployeeFileViewImage;
    internal readonly CanvasGroup EmployeeFileViewGroup;
    internal readonly Image ListView;
    internal readonly CanvasGroup ListViewGroup;
    internal readonly RectTransform TreeTabs;
    internal readonly RectTransform TreeArea;
    internal readonly RowPlateView[] RowPlates;
    internal readonly RectTransform LinesDim;
    internal readonly RectTransform LinesLit;
    internal readonly Transform DimLineTemplate;
    internal readonly Transform LitLineTemplate;
    internal readonly RectTransform TreeNodes;
    internal readonly RectTransform FocusTag;
    internal readonly TextMeshProUGUI FocusTagLabel;
    internal readonly TextMeshProUGUI GeneralHeading;
    internal readonly RectTransform UpgradesPage;
    internal readonly TextMeshProUGUI UpgradesHeadingText;
    internal readonly RectTransform UpgradesViewport;
    internal readonly RectTransform UpgradesContent;
    internal readonly Image UpgradesScrollTrack;
    internal readonly RectTransform UpgradesScrollHandle;
    internal readonly RectTransform DetailView;
    internal readonly Image DetailViewImage;
    internal readonly CanvasGroup DetailViewGroup;
    internal readonly Image TradeView;
    internal readonly CanvasGroup TradeViewGroup;
    internal readonly ScrollRect TradeScroll;
    internal readonly RectTransform TradeScrollContent;
    internal readonly Image TradeScrollVScrollbar;
    internal readonly Image TradeScrollHandle;
    internal readonly Image PlayerLevelView;
    internal readonly CanvasGroup PlayerLevelViewGroup;
    internal readonly RectTransform CosmeticFilters;
    internal readonly ScrollRect CosScroll;
    internal readonly RectTransform CosScrollContent;
    internal readonly RectTransform CardGrid;
    internal readonly GridLayoutGroup CardGridLayout;
    internal readonly Image CosScrollVScrollbar;
    internal readonly Image CosScrollHandle;
    internal readonly Image FooterBand;
    internal readonly Image FooterBandRoundedBorder;
    internal readonly TextMeshProUGUI Hint;
    internal readonly RectTransform PopupLayer;

    internal ShellView(Transform root)
        : base(root, PlayerMenuPaths.Shell.Address)
    {
        PlayerMenuResolver r = Resolver;
        RootGroup = r.Get<CanvasGroup>(PlayerMenuPaths.Shell.Root);
        RootAnimator = r.Get<Animator>(PlayerMenuPaths.Shell.Root);
        Overlay = r.Get<Image>(PlayerMenuPaths.Shell.Overlay);
        Panel = r.Get<RectTransform>(PlayerMenuPaths.Shell.Panel);
        PanelImage = r.Get<Image>(PlayerMenuPaths.Shell.Panel);
        Header = r.Get<Image>(PlayerMenuPaths.Shell.Header);
        HeaderLayout = r.Get<HorizontalLayoutGroup>(PlayerMenuPaths.Shell.Header);
        HeaderBorderFrame = r.Get<Image>(PlayerMenuPaths.Shell.HeaderBorderFrame);
        EmployeeFileCell = r.Get<Button>(PlayerMenuPaths.Shell.EmployeeFileCell);
        EmployeeFileCellImage = r.Get<Image>(PlayerMenuPaths.Shell.EmployeeFileCell);
        EmployeeFileCellAnimator = r.Get<Animator>(PlayerMenuPaths.Shell.EmployeeFileCell);
        EmployeeFileCellRoundedBorder = r.Get<Image>(PlayerMenuPaths.Shell.EmployeeFileCellRoundedBorder);
        FileTitle = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Shell.FileTitle);
        EmployeeFileCellKeyboardFocusRingRoundedBorder = r.Get<Image>(PlayerMenuPaths.Shell.EmployeeFileCellKeyboardFocusRingRoundedBorder);
        RankCell = r.Get<Image>(PlayerMenuPaths.Shell.RankCell);
        RankCellRoundedBorder = r.Get<Image>(PlayerMenuPaths.Shell.RankCellRoundedBorder);
        RankName = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Shell.RankName);
        ProgBg = r.Get<Image>(PlayerMenuPaths.Shell.ProgBg);
        ProgFill = r.Get<Image>(PlayerMenuPaths.Shell.ProgFill);
        RankXp = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Shell.RankXp);
        BankCell = r.Get<Image>(PlayerMenuPaths.Shell.BankCell);
        BankCellRoundedBorder = r.Get<Image>(PlayerMenuPaths.Shell.BankCellRoundedBorder);
        Currency = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Shell.Currency);
        PlayerName = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Shell.PlayerName);
        ThemeButton = r.Get<Button>(PlayerMenuPaths.Shell.ThemeButton);
        ThemeButtonImage = r.Get<Image>(PlayerMenuPaths.Shell.ThemeButton);
        ThemeButtonAnimator = r.Get<Animator>(PlayerMenuPaths.Shell.ThemeButton);
        Brush = r.Get<Image>(PlayerMenuPaths.Shell.Brush);
        ThemeButtonKeyboardFocusRingRoundedBorder = r.Get<Image>(PlayerMenuPaths.Shell.ThemeButtonKeyboardFocusRingRoundedBorder);
        CloseBtn = r.Get<Button>(PlayerMenuPaths.Shell.CloseBtn);
        CloseBtnImage = r.Get<Image>(PlayerMenuPaths.Shell.CloseBtn);
        CloseBtnAnimator = r.Get<Animator>(PlayerMenuPaths.Shell.CloseBtn);
        CloseBtnLabel = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Shell.CloseBtnLabel);
        CloseBtnKeyboardFocusRingRoundedBorder = r.Get<Image>(PlayerMenuPaths.Shell.CloseBtnKeyboardFocusRingRoundedBorder);
        BodyShell = r.Get<Image>(PlayerMenuPaths.Shell.BodyShell);
        GutterLeft = r.Get<Image>(PlayerMenuPaths.Shell.GutterLeft);
        GutterRight = r.Get<Image>(PlayerMenuPaths.Shell.GutterRight);
        GutterTop = r.Get<Image>(PlayerMenuPaths.Shell.GutterTop);
        GutterBottom = r.Get<Image>(PlayerMenuPaths.Shell.GutterBottom);
        GutterFooter = r.Get<Image>(PlayerMenuPaths.Shell.GutterFooter);
        GutterRail = r.Get<Image>(PlayerMenuPaths.Shell.GutterRail);
        GutterInspector = r.Get<Image>(PlayerMenuPaths.Shell.GutterInspector);
        BodyShellBorderFrame = r.Get<Image>(PlayerMenuPaths.Shell.BodyShellBorderFrame);
        ModeRail = r.Get<RectTransform>(PlayerMenuPaths.Shell.ModeRail);
        ModeRailImage = r.Get<Image>(PlayerMenuPaths.Shell.ModeRail);
        ModeRailRoundedBorder = r.Get<Image>(PlayerMenuPaths.Shell.ModeRailRoundedBorder);
        EmployeeFileView = r.Get<RectTransform>(PlayerMenuPaths.Shell.EmployeeFileView);
        EmployeeFileViewImage = r.Get<Image>(PlayerMenuPaths.Shell.EmployeeFileView);
        EmployeeFileViewGroup = r.Get<CanvasGroup>(PlayerMenuPaths.Shell.EmployeeFileView);
        ListView = r.Get<Image>(PlayerMenuPaths.Shell.ListView);
        ListViewGroup = r.Get<CanvasGroup>(PlayerMenuPaths.Shell.ListView);
        TreeTabs = r.Get<RectTransform>(PlayerMenuPaths.Shell.TreeTabs);
        TreeArea = r.Get<RectTransform>(PlayerMenuPaths.Shell.TreeArea);
        // Row 1 to 4, bottom-up, each a nested RowPlate instance bound through its own view.
        RowPlates = new[]
        {
            new RowPlateView(r.Node(PlayerMenuPaths.Shell.RowPlate1)),
            new RowPlateView(r.Node(PlayerMenuPaths.Shell.RowPlate2)),
            new RowPlateView(r.Node(PlayerMenuPaths.Shell.RowPlate3)),
            new RowPlateView(r.Node(PlayerMenuPaths.Shell.RowPlate4)),
        };
        LinesDim = r.Get<RectTransform>(PlayerMenuPaths.Shell.LinesDim);
        LinesLit = r.Get<RectTransform>(PlayerMenuPaths.Shell.LinesLit);
        DimLineTemplate = r.Node(PlayerMenuPaths.DimLine.Template);
        LitLineTemplate = r.Node(PlayerMenuPaths.LitLine.Template);
        TreeNodes = r.Get<RectTransform>(PlayerMenuPaths.Shell.TreeNodes);
        FocusTag = r.Get<RectTransform>(PlayerMenuPaths.Shell.FocusTag);
        FocusTagLabel = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Shell.FocusTagLabel);
        GeneralHeading = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Shell.GeneralHeading);
        UpgradesPage = r.Get<RectTransform>(PlayerMenuPaths.Shell.UpgradesPage);
        UpgradesHeadingText = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Shell.UpgradesHeadingText);
        UpgradesViewport = r.Get<RectTransform>(PlayerMenuPaths.Shell.UpgradesViewport);
        UpgradesContent = r.Get<RectTransform>(PlayerMenuPaths.Shell.UpgradesContent);
        UpgradesScrollTrack = r.Get<Image>(PlayerMenuPaths.Shell.UpgradesScrollTrack);
        UpgradesScrollHandle = r.Get<RectTransform>(PlayerMenuPaths.Shell.UpgradesScrollHandle);
        DetailView = r.Get<RectTransform>(PlayerMenuPaths.Shell.DetailView);
        DetailViewImage = r.Get<Image>(PlayerMenuPaths.Shell.DetailView);
        DetailViewGroup = r.Get<CanvasGroup>(PlayerMenuPaths.Shell.DetailView);
        TradeView = r.Get<Image>(PlayerMenuPaths.Shell.TradeView);
        TradeViewGroup = r.Get<CanvasGroup>(PlayerMenuPaths.Shell.TradeView);
        TradeScroll = r.Get<ScrollRect>(PlayerMenuPaths.Shell.TradeScroll);
        TradeScrollContent = r.Get<RectTransform>(PlayerMenuPaths.Shell.TradeScrollContent);
        TradeScrollVScrollbar = r.Get<Image>(PlayerMenuPaths.Shell.TradeScrollVScrollbar);
        TradeScrollHandle = r.Get<Image>(PlayerMenuPaths.Shell.TradeScrollHandle);
        PlayerLevelView = r.Get<Image>(PlayerMenuPaths.Shell.PlayerLevelView);
        PlayerLevelViewGroup = r.Get<CanvasGroup>(PlayerMenuPaths.Shell.PlayerLevelView);
        CosmeticFilters = r.Get<RectTransform>(PlayerMenuPaths.Shell.CosmeticFilters);
        CosScroll = r.Get<ScrollRect>(PlayerMenuPaths.Shell.CosScroll);
        CosScrollContent = r.Get<RectTransform>(PlayerMenuPaths.Shell.CosScrollContent);
        CardGrid = r.Get<RectTransform>(PlayerMenuPaths.Shell.CardGrid);
        CardGridLayout = r.Get<GridLayoutGroup>(PlayerMenuPaths.Shell.CardGrid);
        CosScrollVScrollbar = r.Get<Image>(PlayerMenuPaths.Shell.CosScrollVScrollbar);
        CosScrollHandle = r.Get<Image>(PlayerMenuPaths.Shell.CosScrollHandle);
        FooterBand = r.Get<Image>(PlayerMenuPaths.Shell.FooterBand);
        FooterBandRoundedBorder = r.Get<Image>(PlayerMenuPaths.Shell.FooterBandRoundedBorder);
        Hint = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Shell.Hint);
        PopupLayer = r.Get<RectTransform>(PlayerMenuPaths.Shell.PopupLayer);
    }
}

// Prefab RailItem.
internal sealed class RailItemView : PlayerMenuView
{
    internal readonly Button RootButton;
    internal readonly Image RootImage;
    internal readonly Animator RootAnimator;
    internal readonly Image BorderFrame;
    internal readonly TextMeshProUGUI Label;
    internal readonly Image ModeIcon;
    internal readonly Image RoundedBorder;

    internal RailItemView(Transform root)
        : base(root, PlayerMenuPaths.RailItem.Address)
    {
        PlayerMenuResolver r = Resolver;
        RootButton = r.Get<Button>(PlayerMenuPaths.RailItem.Root);
        RootImage = r.Get<Image>(PlayerMenuPaths.RailItem.Root);
        RootAnimator = r.Get<Animator>(PlayerMenuPaths.RailItem.Root);
        BorderFrame = r.Get<Image>(PlayerMenuPaths.RailItem.BorderFrame);
        Label = r.Get<TextMeshProUGUI>(PlayerMenuPaths.RailItem.Label);
        ModeIcon = r.Get<Image>(PlayerMenuPaths.RailItem.ModeIcon);
        RoundedBorder = r.Get<Image>(PlayerMenuPaths.RailItem.RoundedBorder);
    }
}

// Prefab TreeTab.
internal sealed class TreeTabView : PlayerMenuView
{
    internal readonly Button RootButton;
    internal readonly Image RootImage;
    internal readonly Animator RootAnimator;
    internal readonly Image RoundedBorder;
    internal readonly TextMeshProUGUI Label;
    internal readonly Image TreeTabActiveUnderline;
    internal readonly Image KeyboardFocusRingRoundedBorder;

    internal TreeTabView(Transform root)
        : base(root, PlayerMenuPaths.TreeTab.Address)
    {
        PlayerMenuResolver r = Resolver;
        RootButton = r.Get<Button>(PlayerMenuPaths.TreeTab.Root);
        RootImage = r.Get<Image>(PlayerMenuPaths.TreeTab.Root);
        RootAnimator = r.Get<Animator>(PlayerMenuPaths.TreeTab.Root);
        RoundedBorder = r.Get<Image>(PlayerMenuPaths.TreeTab.RoundedBorder);
        Label = r.Get<TextMeshProUGUI>(PlayerMenuPaths.TreeTab.Label);
        TreeTabActiveUnderline = r.Get<Image>(PlayerMenuPaths.TreeTab.TreeTabActiveUnderline);
        KeyboardFocusRingRoundedBorder = r.Get<Image>(PlayerMenuPaths.TreeTab.KeyboardFocusRingRoundedBorder);
    }
}

// The parts TreeNodeLarge and TreeNodeSmall share: the drawn tree, the GENERAL grid and the UPGRADES grid
// bind either through these handles and add the size-specific marks.
internal abstract class TreeNodeView : PlayerMenuView
{
    internal readonly Button RootButton;
    internal readonly Image RootImage;
    internal readonly CanvasGroup RootGroup;
    internal readonly Animator RootAnimator;
    internal readonly Image Plate;
    internal readonly Image Frame;
    internal readonly RawImage Icon;
    internal readonly GameObject PipRow;
    internal readonly Image[] Pips;
    internal readonly Image Link;
    internal readonly CanvasGroup KeyboardFocusRingGroup;
    internal readonly Image RoundedBorder;
    internal readonly Image PurchaseFlash;

    private protected TreeNodeView(Transform root, string address, string pips, string[] pip, string link,
        string ring, string ringBorder, string flash)
        : base(root, address)
    {
        PlayerMenuResolver r = Resolver;
        RootButton = r.Get<Button>(PlayerMenuResolver.RootPath);
        RootImage = r.Get<Image>(PlayerMenuResolver.RootPath);
        RootGroup = r.Get<CanvasGroup>(PlayerMenuResolver.RootPath);
        RootAnimator = r.Get<Animator>(PlayerMenuResolver.RootPath);
        // Both node prefabs name Plate, Frame and Icon alike.
        Plate = r.Get<Image>(PlayerMenuPaths.TreeNodeLarge.Plate);
        Frame = r.Get<Image>(PlayerMenuPaths.TreeNodeLarge.Frame);
        Icon = r.Get<RawImage>(PlayerMenuPaths.TreeNodeLarge.Icon);
        PipRow = r.Go(pips);
        Pips = new Image[pip.Length];
        for (int i = 0; i < pip.Length; i++)
            Pips[i] = r.Get<Image>(pip[i]);
        Link = r.Get<Image>(link);
        KeyboardFocusRingGroup = r.Get<CanvasGroup>(ring);
        RoundedBorder = r.Get<Image>(ringBorder);
        PurchaseFlash = r.Get<Image>(flash);
    }
}

// Prefab TreeNodeLarge: a drawn-tree large node, and every GENERAL and UPGRADES tile.
internal sealed class TreeNodeLargeView : TreeNodeView
{
    private static readonly string[] PipPaths =
    {
        PlayerMenuPaths.TreeNodeLarge.Pip1, PlayerMenuPaths.TreeNodeLarge.Pip2, PlayerMenuPaths.TreeNodeLarge.Pip3,
        PlayerMenuPaths.TreeNodeLarge.Pip4, PlayerMenuPaths.TreeNodeLarge.Pip5, PlayerMenuPaths.TreeNodeLarge.Pip6,
    };

    internal readonly TextMeshProUGUI NameLine1;
    internal readonly TextMeshProUGUI NameLine2;
    internal readonly Image Check;
    internal readonly TextMeshProUGUI Chip;
    internal readonly Image Lock;

    internal TreeNodeLargeView(Transform root)
        : base(root, PlayerMenuPaths.TreeNodeLarge.Address, PlayerMenuPaths.TreeNodeLarge.Pips, PipPaths,
            PlayerMenuPaths.TreeNodeLarge.Link, PlayerMenuPaths.TreeNodeLarge.KeyboardFocusRing,
            PlayerMenuPaths.TreeNodeLarge.RoundedBorder, PlayerMenuPaths.TreeNodeLarge.PurchaseFlash)
    {
        PlayerMenuResolver r = Resolver;
        NameLine1 = r.Get<TextMeshProUGUI>(PlayerMenuPaths.TreeNodeLarge.NameLine1);
        NameLine2 = r.Get<TextMeshProUGUI>(PlayerMenuPaths.TreeNodeLarge.NameLine2);
        Check = r.Get<Image>(PlayerMenuPaths.TreeNodeLarge.Check);
        Chip = r.Get<TextMeshProUGUI>(PlayerMenuPaths.TreeNodeLarge.Chip);
        Lock = r.Get<Image>(PlayerMenuPaths.TreeNodeLarge.Lock);
    }
}

// Prefab TreeNodeSmall: a drawn-tree small node; its marks sit on the corner badge.
internal sealed class TreeNodeSmallView : TreeNodeView
{
    private static readonly string[] PipPaths =
    {
        PlayerMenuPaths.TreeNodeSmall.Pip1, PlayerMenuPaths.TreeNodeSmall.Pip2, PlayerMenuPaths.TreeNodeSmall.Pip3,
        PlayerMenuPaths.TreeNodeSmall.Pip4, PlayerMenuPaths.TreeNodeSmall.Pip5, PlayerMenuPaths.TreeNodeSmall.Pip6,
    };

    internal readonly GameObject Badge;
    internal readonly Image BadgePlate;
    internal readonly Image BadgeFrame;
    internal readonly TextMeshProUGUI BadgePrice;
    internal readonly Image BadgeCheck;
    internal readonly Image BadgeLock;

    internal TreeNodeSmallView(Transform root)
        : base(root, PlayerMenuPaths.TreeNodeSmall.Address, PlayerMenuPaths.TreeNodeSmall.Pips, PipPaths,
            PlayerMenuPaths.TreeNodeSmall.Link, PlayerMenuPaths.TreeNodeSmall.KeyboardFocusRing,
            PlayerMenuPaths.TreeNodeSmall.RoundedBorder, PlayerMenuPaths.TreeNodeSmall.PurchaseFlash)
    {
        PlayerMenuResolver r = Resolver;
        Badge = r.Go(PlayerMenuPaths.TreeNodeSmall.Badge);
        BadgePlate = r.Get<Image>(PlayerMenuPaths.TreeNodeSmall.BadgePlate);
        BadgeFrame = r.Get<Image>(PlayerMenuPaths.TreeNodeSmall.BadgeFrame);
        BadgePrice = r.Get<TextMeshProUGUI>(PlayerMenuPaths.TreeNodeSmall.BadgePrice);
        BadgeCheck = r.Get<Image>(PlayerMenuPaths.TreeNodeSmall.BadgeCheck);
        BadgeLock = r.Get<Image>(PlayerMenuPaths.TreeNodeSmall.BadgeLock);
    }
}

// Prefab RowPlate: the drawn tree's left-gutter row price plate; the shell nests one per row (RowPlate_1..4).
internal sealed class RowPlateView : PlayerMenuView
{
    internal readonly CanvasGroup RootGroup;
    internal readonly Image Plate;
    internal readonly Image Frame;
    internal readonly GameObject Open;
    internal readonly TextMeshProUGUI OpenPrice;
    internal readonly TextMeshProUGUI OpenUnit;
    internal readonly GameObject Locked;
    internal readonly TextMeshProUGUI LockedPrice;
    internal readonly TextMeshProUGUI LockedUnit;
    internal readonly Image LockGlyph;
    internal readonly TextMeshProUGUI HaveGate;

    internal RowPlateView(Transform root)
        : base(root, PlayerMenuPaths.RowPlate.Address)
    {
        PlayerMenuResolver r = Resolver;
        RootGroup = r.Get<CanvasGroup>(PlayerMenuPaths.RowPlate.Root);
        Plate = r.Get<Image>(PlayerMenuPaths.RowPlate.Plate);
        Frame = r.Get<Image>(PlayerMenuPaths.RowPlate.Frame);
        Open = r.Go(PlayerMenuPaths.RowPlate.Open);
        OpenPrice = r.Get<TextMeshProUGUI>(PlayerMenuPaths.RowPlate.OpenPrice);
        OpenUnit = r.Get<TextMeshProUGUI>(PlayerMenuPaths.RowPlate.OpenUnit);
        Locked = r.Go(PlayerMenuPaths.RowPlate.Locked);
        LockedPrice = r.Get<TextMeshProUGUI>(PlayerMenuPaths.RowPlate.LockedPrice);
        LockedUnit = r.Get<TextMeshProUGUI>(PlayerMenuPaths.RowPlate.LockedUnit);
        LockGlyph = r.Get<Image>(PlayerMenuPaths.RowPlate.LockGlyph);
        HaveGate = r.Get<TextMeshProUGUI>(PlayerMenuPaths.RowPlate.HaveGate);
    }
}

// Template LinesDim/Line_ or LinesLit/Line_ inside PlayerMenuShell: one 3-unit tree line segment.
internal sealed class TreeLineView : PlayerMenuView
{
    internal readonly Image RootImage;

    internal TreeLineView(Transform root, string template)
        : base(root, PlayerMenuPaths.DimLine.Host, template)
    {
        RootImage = Resolver.Get<Image>(PlayerMenuResolver.RootPath);
    }
}

// Prefab ListRow.
internal sealed class ListRowView : PlayerMenuView
{
    internal readonly Button RootButton;
    internal readonly Image RootImage;
    internal readonly Animator RootAnimator;
    internal readonly Image RowDepth;
    internal readonly Image RowSelectedFill;
    internal readonly Image RowSelectedRail;
    internal readonly Image RowSelectedOutline;
    internal readonly TextMeshProUGUI Name;
    internal readonly TextMeshProUGUI Right;
    internal readonly GameObject ProgressPips;
    internal readonly Image[] Pips;
    internal readonly Button SendBtn;
    internal readonly Image SendBtnImage;
    internal readonly Animator SendBtnAnimator;
    internal readonly TextMeshProUGUI SendBtnLabel;
    internal readonly Image SendBtnKeyboardFocusRingRoundedBorder;
    internal readonly Image KeyboardFocusRingRoundedBorder;
    internal readonly Image PurchaseFlash;

    internal ListRowView(Transform root)
        : base(root, PlayerMenuPaths.ListRow.Address)
    {
        PlayerMenuResolver r = Resolver;
        RootButton = r.Get<Button>(PlayerMenuPaths.ListRow.Root);
        RootImage = r.Get<Image>(PlayerMenuPaths.ListRow.Root);
        RootAnimator = r.Get<Animator>(PlayerMenuPaths.ListRow.Root);
        RowDepth = r.Get<Image>(PlayerMenuPaths.ListRow.RowDepth);
        RowSelectedFill = r.Get<Image>(PlayerMenuPaths.ListRow.RowSelectedFill);
        RowSelectedRail = r.Get<Image>(PlayerMenuPaths.ListRow.RowSelectedRail);
        RowSelectedOutline = r.Get<Image>(PlayerMenuPaths.ListRow.RowSelectedOutline);
        Name = r.Get<TextMeshProUGUI>(PlayerMenuPaths.ListRow.Name);
        Right = r.Get<TextMeshProUGUI>(PlayerMenuPaths.ListRow.Right);
        ProgressPips = r.Go(PlayerMenuPaths.ListRow.ProgressPips);
        Pips = new[]
        {
            r.Get<Image>(PlayerMenuPaths.ListRow.Pip0),
            r.Get<Image>(PlayerMenuPaths.ListRow.Pip1),
            r.Get<Image>(PlayerMenuPaths.ListRow.Pip2),
            r.Get<Image>(PlayerMenuPaths.ListRow.Pip3),
            r.Get<Image>(PlayerMenuPaths.ListRow.Pip4),
            r.Get<Image>(PlayerMenuPaths.ListRow.Pip5),
            r.Get<Image>(PlayerMenuPaths.ListRow.Pip6),
            r.Get<Image>(PlayerMenuPaths.ListRow.Pip7),
        };
        SendBtn = r.Get<Button>(PlayerMenuPaths.ListRow.SendBtn);
        SendBtnImage = r.Get<Image>(PlayerMenuPaths.ListRow.SendBtn);
        SendBtnAnimator = r.Get<Animator>(PlayerMenuPaths.ListRow.SendBtn);
        SendBtnLabel = r.Get<TextMeshProUGUI>(PlayerMenuPaths.ListRow.SendBtnLabel);
        SendBtnKeyboardFocusRingRoundedBorder = r.Get<Image>(PlayerMenuPaths.ListRow.SendBtnKeyboardFocusRingRoundedBorder);
        KeyboardFocusRingRoundedBorder = r.Get<Image>(PlayerMenuPaths.ListRow.KeyboardFocusRingRoundedBorder);
        PurchaseFlash = r.Get<Image>(PlayerMenuPaths.ListRow.PurchaseFlash);
    }
}

// Prefab GroupHeader.
internal sealed class GroupHeaderView : PlayerMenuView
{
    internal readonly Button RootButton;
    internal readonly Image RootImage;
    internal readonly Animator RootAnimator;
    internal readonly Image TierAccent;
    internal readonly Image TierDepth;
    internal readonly TextMeshProUGUI TierLabel;
    internal readonly TextMeshProUGUI TierCount;
    internal readonly Image RoundedBorder;

    internal GroupHeaderView(Transform root)
        : base(root, PlayerMenuPaths.GroupHeader.Address)
    {
        PlayerMenuResolver r = Resolver;
        RootButton = r.Get<Button>(PlayerMenuPaths.GroupHeader.Root);
        RootImage = r.Get<Image>(PlayerMenuPaths.GroupHeader.Root);
        RootAnimator = r.Get<Animator>(PlayerMenuPaths.GroupHeader.Root);
        TierAccent = r.Get<Image>(PlayerMenuPaths.GroupHeader.TierAccent);
        TierDepth = r.Get<Image>(PlayerMenuPaths.GroupHeader.TierDepth);
        TierLabel = r.Get<TextMeshProUGUI>(PlayerMenuPaths.GroupHeader.TierLabel);
        TierCount = r.Get<TextMeshProUGUI>(PlayerMenuPaths.GroupHeader.TierCount);
        RoundedBorder = r.Get<Image>(PlayerMenuPaths.GroupHeader.RoundedBorder);
    }
}

// Prefab CosmeticCard.
internal sealed class CosmeticCardView : PlayerMenuView
{
    internal readonly Button RootButton;
    internal readonly Image RootImage;
    internal readonly Animator RootAnimator;
    internal readonly Image BorderFrame;
    internal readonly Image IconPane;
    internal readonly RawImage Icon;
    internal readonly TextMeshProUGUI NoIcon;
    internal readonly TextMeshProUGUI Name;
    internal readonly TextMeshProUGUI Status;
    internal readonly Image RoundedBorder;
    internal readonly Image PurchaseFlash;

    internal CosmeticCardView(Transform root)
        : base(root, PlayerMenuPaths.CosmeticCard.Address)
    {
        PlayerMenuResolver r = Resolver;
        RootButton = r.Get<Button>(PlayerMenuPaths.CosmeticCard.Root);
        RootImage = r.Get<Image>(PlayerMenuPaths.CosmeticCard.Root);
        RootAnimator = r.Get<Animator>(PlayerMenuPaths.CosmeticCard.Root);
        BorderFrame = r.Get<Image>(PlayerMenuPaths.CosmeticCard.BorderFrame);
        IconPane = r.Get<Image>(PlayerMenuPaths.CosmeticCard.IconPane);
        Icon = r.Get<RawImage>(PlayerMenuPaths.CosmeticCard.Icon);
        NoIcon = r.Get<TextMeshProUGUI>(PlayerMenuPaths.CosmeticCard.NoIcon);
        Name = r.Get<TextMeshProUGUI>(PlayerMenuPaths.CosmeticCard.Name);
        Status = r.Get<TextMeshProUGUI>(PlayerMenuPaths.CosmeticCard.Status);
        RoundedBorder = r.Get<Image>(PlayerMenuPaths.CosmeticCard.RoundedBorder);
        PurchaseFlash = r.Get<Image>(PlayerMenuPaths.CosmeticCard.PurchaseFlash);
    }
}

// Prefab InspectorPanel.
internal sealed class InspectorView : PlayerMenuView
{
    internal readonly Image PlayerPreview;
    internal readonly Image PreviewSurface;
    internal readonly RawImage PlayerPreviewTexture;
    internal readonly AspectRatioFitter PlayerPreviewTextureFitter;
    internal readonly TextMeshProUGUI PreviewOffline;
    internal readonly Image NameHdr;
    internal readonly Image NameAccent;
    internal readonly TextMeshProUGUI Name;
    internal readonly TextMeshProUGUI RankStatus;
    internal readonly Image StatusBand;
    internal readonly TextMeshProUGUI MetricLine;
    internal readonly TextMeshProUGUI InspectorMessage;
    internal readonly ScrollRect DescScroll;
    internal readonly TextMeshProUGUI SummaryHeader;
    internal readonly TextMeshProUGUI Summary;
    internal readonly RectTransform RequiresBlock;
    internal readonly TextMeshProUGUI RequiresHeading;
    internal readonly TextMeshProUGUI Stats;
    internal readonly TextMeshProUGUI AbilityStatus;
    internal readonly TextMeshProUGUI AbilityControls;
    internal readonly TextMeshProUGUI Desc;
    internal readonly TextMeshProUGUI Lore;
    internal readonly TextMeshProUGUI DescriptionFootnote;
    internal readonly TextMeshProUGUI LevelsHeader;
    internal readonly RectTransform LevelRows;
    internal readonly Image DescScrollVScrollbar;
    internal readonly Image DescScrollHandle;
    internal readonly ScrollRect EmployeeFileScroll;
    internal readonly Image CollectionPanel;
    internal readonly Image CollectionPanelBorderFrame;
    internal readonly TextMeshProUGUI CollectionTitle;
    internal readonly TextMeshProUGUI CollectionTotal;
    internal readonly Image AmmunitionPanel;
    internal readonly Image AmmunitionPanelBorderFrame;
    internal readonly TextMeshProUGUI AmmunitionTitle;
    internal readonly Image EmployeeFileScrollVScrollbar;
    internal readonly Image EmployeeFileScrollHandle;
    internal readonly Button PurchaseBtn;
    internal readonly Image PurchaseBtnImage;
    internal readonly Animator PurchaseBtnAnimator;
    internal readonly Image PurchaseBtnRoundedBorder;
    internal readonly TextMeshProUGUI PurchaseBtnLabel;
    internal readonly Image KeyboardFocusRingRoundedBorder;
    internal readonly TextMeshProUGUI PurchaseNotice;
    internal readonly Transform LevelRowTemplate;
    internal readonly Transform CollectionRowTemplate;
    internal readonly Transform AmmoSummaryRowTemplate;
    internal readonly Transform RequiresRowTemplate;

    internal InspectorView(Transform root)
        : base(root, PlayerMenuPaths.Inspector.Address)
    {
        PlayerMenuResolver r = Resolver;
        PlayerPreview = r.Get<Image>(PlayerMenuPaths.Inspector.PlayerPreview);
        PreviewSurface = r.Get<Image>(PlayerMenuPaths.Inspector.PreviewSurface);
        PlayerPreviewTexture = r.Get<RawImage>(PlayerMenuPaths.Inspector.PlayerPreviewTexture);
        PlayerPreviewTextureFitter = r.Get<AspectRatioFitter>(PlayerMenuPaths.Inspector.PlayerPreviewTexture);
        PreviewOffline = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.PreviewOffline);
        NameHdr = r.Get<Image>(PlayerMenuPaths.Inspector.NameHdr);
        NameAccent = r.Get<Image>(PlayerMenuPaths.Inspector.NameAccent);
        Name = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.Name);
        RankStatus = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.RankStatus);
        StatusBand = r.Get<Image>(PlayerMenuPaths.Inspector.StatusBand);
        MetricLine = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.MetricLine);
        InspectorMessage = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.InspectorMessage);
        DescScroll = r.Get<ScrollRect>(PlayerMenuPaths.Inspector.DescScroll);
        SummaryHeader = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.SummaryHeader);
        Summary = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.Summary);
        RequiresBlock = r.Get<RectTransform>(PlayerMenuPaths.Inspector.RequiresBlock);
        RequiresHeading = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.RequiresHeading);
        Stats = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.Stats);
        AbilityStatus = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.AbilityStatus);
        AbilityControls = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.AbilityControls);
        Desc = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.Desc);
        Lore = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.Lore);
        DescriptionFootnote = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.DescriptionFootnote);
        LevelsHeader = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.LevelsHeader);
        LevelRows = r.Get<RectTransform>(PlayerMenuPaths.Inspector.LevelRows);
        DescScrollVScrollbar = r.Get<Image>(PlayerMenuPaths.Inspector.DescScrollVScrollbar);
        DescScrollHandle = r.Get<Image>(PlayerMenuPaths.Inspector.DescScrollHandle);
        EmployeeFileScroll = r.Get<ScrollRect>(PlayerMenuPaths.Inspector.EmployeeFileScroll);
        CollectionPanel = r.Get<Image>(PlayerMenuPaths.Inspector.CollectionPanel);
        CollectionPanelBorderFrame = r.Get<Image>(PlayerMenuPaths.Inspector.CollectionPanelBorderFrame);
        CollectionTitle = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.CollectionTitle);
        CollectionTotal = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.CollectionTotal);
        AmmunitionPanel = r.Get<Image>(PlayerMenuPaths.Inspector.AmmunitionPanel);
        AmmunitionPanelBorderFrame = r.Get<Image>(PlayerMenuPaths.Inspector.AmmunitionPanelBorderFrame);
        AmmunitionTitle = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.AmmunitionTitle);
        EmployeeFileScrollVScrollbar = r.Get<Image>(PlayerMenuPaths.Inspector.EmployeeFileScrollVScrollbar);
        EmployeeFileScrollHandle = r.Get<Image>(PlayerMenuPaths.Inspector.EmployeeFileScrollHandle);
        PurchaseBtn = r.Get<Button>(PlayerMenuPaths.Inspector.PurchaseBtn);
        PurchaseBtnImage = r.Get<Image>(PlayerMenuPaths.Inspector.PurchaseBtn);
        PurchaseBtnAnimator = r.Get<Animator>(PlayerMenuPaths.Inspector.PurchaseBtn);
        PurchaseBtnRoundedBorder = r.Get<Image>(PlayerMenuPaths.Inspector.PurchaseBtnRoundedBorder);
        PurchaseBtnLabel = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.PurchaseBtnLabel);
        KeyboardFocusRingRoundedBorder = r.Get<Image>(PlayerMenuPaths.Inspector.KeyboardFocusRingRoundedBorder);
        PurchaseNotice = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Inspector.PurchaseNotice);
        LevelRowTemplate = r.Node(PlayerMenuPaths.LevelRow.Template);
        CollectionRowTemplate = r.Node(PlayerMenuPaths.CollectionRow.Template);
        AmmoSummaryRowTemplate = r.Node(PlayerMenuPaths.AmmoSummaryRow.Template);
        RequiresRowTemplate = r.Node(PlayerMenuPaths.RequiresRow.Template);
    }
}

// Template DescScroll/Viewport/Content/RequiresBlock/RequiresRow_ inside InspectorPanel; constructed on a clone (or the template).
internal sealed class RequiresRowView : PlayerMenuView
{
    internal readonly Image Diamond;
    internal readonly TextMeshProUGUI Name;
    internal readonly TextMeshProUGUI State;

    internal RequiresRowView(Transform root)
        : base(root, PlayerMenuPaths.RequiresRow.Host, PlayerMenuPaths.RequiresRow.Template)
    {
        PlayerMenuResolver r = Resolver;
        Diamond = r.Get<Image>(PlayerMenuPaths.RequiresRow.Diamond);
        Name = r.Get<TextMeshProUGUI>(PlayerMenuPaths.RequiresRow.Name);
        State = r.Get<TextMeshProUGUI>(PlayerMenuPaths.RequiresRow.State);
    }
}

// Template DescScroll/Viewport/Content/LevelRows/LevelRow_ inside InspectorPanel; constructed on a clone (or the template).
internal sealed class LevelRowView : PlayerMenuView
{
    internal readonly Image RootImage;
    internal readonly Image LevelRowAccent;
    internal readonly Image LevelDiamond;
    internal readonly TextMeshProUGUI LevelDiamondNumber;
    internal readonly TextMeshProUGUI LevelCost;
    internal readonly TextMeshProUGUI LevelEffect;

    internal LevelRowView(Transform root)
        : base(root, PlayerMenuPaths.LevelRow.Host, PlayerMenuPaths.LevelRow.Template)
    {
        PlayerMenuResolver r = Resolver;
        RootImage = r.Get<Image>(PlayerMenuPaths.LevelRow.Root);
        LevelRowAccent = r.Get<Image>(PlayerMenuPaths.LevelRow.LevelRowAccent);
        LevelDiamond = r.Get<Image>(PlayerMenuPaths.LevelRow.LevelDiamond);
        LevelDiamondNumber = r.Get<TextMeshProUGUI>(PlayerMenuPaths.LevelRow.LevelDiamondNumber);
        LevelCost = r.Get<TextMeshProUGUI>(PlayerMenuPaths.LevelRow.LevelCost);
        LevelEffect = r.Get<TextMeshProUGUI>(PlayerMenuPaths.LevelRow.LevelEffect);
    }
}

// Template EmployeeFileScroll/Viewport/Content/CollectionPanel/CollectionRow_ inside InspectorPanel; constructed on a clone (or the template).
internal sealed class CollectionRowView : PlayerMenuView
{
    internal readonly TextMeshProUGUI Label;
    internal readonly TextMeshProUGUI Count;
    internal readonly Image CollectionBar;
    internal readonly Image CollectionFill;

    internal CollectionRowView(Transform root)
        : base(root, PlayerMenuPaths.CollectionRow.Host, PlayerMenuPaths.CollectionRow.Template)
    {
        PlayerMenuResolver r = Resolver;
        Label = r.Get<TextMeshProUGUI>(PlayerMenuPaths.CollectionRow.Label);
        Count = r.Get<TextMeshProUGUI>(PlayerMenuPaths.CollectionRow.Count);
        CollectionBar = r.Get<Image>(PlayerMenuPaths.CollectionRow.CollectionBar);
        CollectionFill = r.Get<Image>(PlayerMenuPaths.CollectionRow.CollectionFill);
    }
}

// Template EmployeeFileScroll/Viewport/Content/AmmunitionPanel/AmmoSummaryRow_ inside InspectorPanel; constructed on a clone (or the template).
internal sealed class AmmoSummaryRowView : PlayerMenuView
{
    internal readonly Image Bullet;
    internal readonly TextMeshProUGUI Label;
    internal readonly TextMeshProUGUI Amount;

    internal AmmoSummaryRowView(Transform root)
        : base(root, PlayerMenuPaths.AmmoSummaryRow.Host, PlayerMenuPaths.AmmoSummaryRow.Template)
    {
        PlayerMenuResolver r = Resolver;
        Bullet = r.Get<Image>(PlayerMenuPaths.AmmoSummaryRow.Bullet);
        Label = r.Get<TextMeshProUGUI>(PlayerMenuPaths.AmmoSummaryRow.Label);
        Amount = r.Get<TextMeshProUGUI>(PlayerMenuPaths.AmmoSummaryRow.Amount);
    }
}

// Prefab EmployeeFile.
internal sealed class EmployeeFileView : PlayerMenuView
{
    internal readonly Image PerformanceHeader;
    internal readonly Image BorderFrame;
    internal readonly TextMeshProUGUI PerformanceTitle;
    internal readonly TextMeshProUGUI PerformanceRoundSummary;
    internal readonly ScrollRect PerformanceScroll;
    internal readonly RectTransform Content;
    internal readonly Image VScrollbar;
    internal readonly Image Handle;
    internal readonly Transform RecordSectionTemplate;
    internal readonly Transform PerformanceRowTemplate;

    internal EmployeeFileView(Transform root)
        : base(root, PlayerMenuPaths.EmployeeFile.Address)
    {
        PlayerMenuResolver r = Resolver;
        PerformanceHeader = r.Get<Image>(PlayerMenuPaths.EmployeeFile.PerformanceHeader);
        BorderFrame = r.Get<Image>(PlayerMenuPaths.EmployeeFile.BorderFrame);
        PerformanceTitle = r.Get<TextMeshProUGUI>(PlayerMenuPaths.EmployeeFile.PerformanceTitle);
        PerformanceRoundSummary = r.Get<TextMeshProUGUI>(PlayerMenuPaths.EmployeeFile.PerformanceRoundSummary);
        PerformanceScroll = r.Get<ScrollRect>(PlayerMenuPaths.EmployeeFile.PerformanceScroll);
        Content = r.Get<RectTransform>(PlayerMenuPaths.EmployeeFile.Content);
        VScrollbar = r.Get<Image>(PlayerMenuPaths.EmployeeFile.VScrollbar);
        Handle = r.Get<Image>(PlayerMenuPaths.EmployeeFile.Handle);
        RecordSectionTemplate = r.Node(PlayerMenuPaths.RecordSection.Template);
        PerformanceRowTemplate = r.Node(PlayerMenuPaths.PerformanceRow.Template);
    }
}

// Template PerformanceScroll/Viewport/Content/RecordSection_ inside EmployeeFile; constructed on a clone (or the template).
internal sealed class RecordSectionView : PlayerMenuView
{
    internal readonly Button RootButton;
    internal readonly Image RootImage;
    internal readonly Animator RootAnimator;
    internal readonly RectTransform Chevron;
    internal readonly Image Base;
    internal readonly Image Side;
    internal readonly TextMeshProUGUI Label;
    internal readonly TextMeshProUGUI StatCount;
    internal readonly Image Underline;
    internal readonly Image RoundedBorder;

    internal RecordSectionView(Transform root)
        : base(root, PlayerMenuPaths.RecordSection.Host, PlayerMenuPaths.RecordSection.Template)
    {
        PlayerMenuResolver r = Resolver;
        RootButton = r.Get<Button>(PlayerMenuPaths.RecordSection.Root);
        RootImage = r.Get<Image>(PlayerMenuPaths.RecordSection.Root);
        RootAnimator = r.Get<Animator>(PlayerMenuPaths.RecordSection.Root);
        Chevron = r.Get<RectTransform>(PlayerMenuPaths.RecordSection.Chevron);
        Base = r.Get<Image>(PlayerMenuPaths.RecordSection.Base);
        Side = r.Get<Image>(PlayerMenuPaths.RecordSection.Side);
        Label = r.Get<TextMeshProUGUI>(PlayerMenuPaths.RecordSection.Label);
        StatCount = r.Get<TextMeshProUGUI>(PlayerMenuPaths.RecordSection.StatCount);
        Underline = r.Get<Image>(PlayerMenuPaths.RecordSection.Underline);
        RoundedBorder = r.Get<Image>(PlayerMenuPaths.RecordSection.RoundedBorder);
    }
}

// Template PerformanceScroll/Viewport/Content/PerformanceRow_ inside EmployeeFile; constructed on a clone (or the template).
internal sealed class PerformanceRowView : PlayerMenuView
{
    internal readonly Image RootImage;
    internal readonly Image RecordRail;
    internal readonly Image IconPane;
    internal readonly RawImage Icon;
    internal readonly TextMeshProUGUI IconMarker;
    internal readonly TextMeshProUGUI Label;
    internal readonly TextMeshProUGUI Context;
    internal readonly TextMeshProUGUI Value;
    internal readonly TextMeshProUGUI Leader;

    internal PerformanceRowView(Transform root)
        : base(root, PlayerMenuPaths.PerformanceRow.Host, PlayerMenuPaths.PerformanceRow.Template)
    {
        PlayerMenuResolver r = Resolver;
        RootImage = r.Get<Image>(PlayerMenuPaths.PerformanceRow.Root);
        RecordRail = r.Get<Image>(PlayerMenuPaths.PerformanceRow.RecordRail);
        IconPane = r.Get<Image>(PlayerMenuPaths.PerformanceRow.IconPane);
        Icon = r.Get<RawImage>(PlayerMenuPaths.PerformanceRow.Icon);
        IconMarker = r.Get<TextMeshProUGUI>(PlayerMenuPaths.PerformanceRow.IconMarker);
        Label = r.Get<TextMeshProUGUI>(PlayerMenuPaths.PerformanceRow.Label);
        Context = r.Get<TextMeshProUGUI>(PlayerMenuPaths.PerformanceRow.Context);
        Value = r.Get<TextMeshProUGUI>(PlayerMenuPaths.PerformanceRow.Value);
        Leader = r.Get<TextMeshProUGUI>(PlayerMenuPaths.PerformanceRow.Leader);
    }
}

// Prefab Popup.
internal sealed class PopupView : PlayerMenuView
{
    internal readonly CanvasGroup RootGroup;
    internal readonly Button Dismiss;
    internal readonly Image DismissImage;
    internal readonly Image Card;
    internal readonly Image BorderFrame;
    internal readonly Image AccentBar;
    internal readonly TextMeshProUGUI Title;
    internal readonly TextMeshProUGUI Body;
    internal readonly GameObject Buttons;
    internal readonly Button OkBtn;
    internal readonly Image OkBtnImage;
    internal readonly Animator OkBtnAnimator;
    internal readonly TextMeshProUGUI OkBtnLabel;
    internal readonly Image RoundedBorder;

    internal PopupView(Transform root)
        : base(root, PlayerMenuPaths.Popup.Address)
    {
        PlayerMenuResolver r = Resolver;
        RootGroup = r.Get<CanvasGroup>(PlayerMenuPaths.Popup.Root);
        Dismiss = r.Get<Button>(PlayerMenuPaths.Popup.Dismiss);
        DismissImage = r.Get<Image>(PlayerMenuPaths.Popup.Dismiss);
        Card = r.Get<Image>(PlayerMenuPaths.Popup.Card);
        BorderFrame = r.Get<Image>(PlayerMenuPaths.Popup.BorderFrame);
        AccentBar = r.Get<Image>(PlayerMenuPaths.Popup.AccentBar);
        Title = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Popup.Title);
        Body = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Popup.Body);
        Buttons = r.Go(PlayerMenuPaths.Popup.Buttons);
        OkBtn = r.Get<Button>(PlayerMenuPaths.Popup.OkBtn);
        OkBtnImage = r.Get<Image>(PlayerMenuPaths.Popup.OkBtn);
        OkBtnAnimator = r.Get<Animator>(PlayerMenuPaths.Popup.OkBtn);
        OkBtnLabel = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Popup.OkBtnLabel);
        RoundedBorder = r.Get<Image>(PlayerMenuPaths.Popup.RoundedBorder);
    }
}

// Prefab Tooltip.
internal sealed class TooltipView : PlayerMenuView
{
    internal readonly Image RootImage;
    internal readonly Image BorderFrame;
    internal readonly TextMeshProUGUI Title;
    internal readonly TextMeshProUGUI Body;

    internal TooltipView(Transform root)
        : base(root, PlayerMenuPaths.Tooltip.Address)
    {
        PlayerMenuResolver r = Resolver;
        RootImage = r.Get<Image>(PlayerMenuPaths.Tooltip.Root);
        BorderFrame = r.Get<Image>(PlayerMenuPaths.Tooltip.BorderFrame);
        Title = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Tooltip.Title);
        Body = r.Get<TextMeshProUGUI>(PlayerMenuPaths.Tooltip.Body);
    }
}

// Prefab ThemePicker.
internal sealed class ThemePickerView : PlayerMenuView
{
    internal readonly Button ThemeDismiss;
    internal readonly Image ThemeDropdown;
    internal readonly Image BorderFrame;
    internal readonly TextMeshProUGUI ThemeCaption;
    internal readonly Transform ThemeRowTemplate;

    internal ThemePickerView(Transform root)
        : base(root, PlayerMenuPaths.ThemePicker.Address)
    {
        PlayerMenuResolver r = Resolver;
        ThemeDismiss = r.Get<Button>(PlayerMenuPaths.ThemePicker.ThemeDismiss);
        ThemeDropdown = r.Get<Image>(PlayerMenuPaths.ThemePicker.ThemeDropdown);
        BorderFrame = r.Get<Image>(PlayerMenuPaths.ThemePicker.BorderFrame);
        ThemeCaption = r.Get<TextMeshProUGUI>(PlayerMenuPaths.ThemePicker.ThemeCaption);
        ThemeRowTemplate = r.Node(PlayerMenuPaths.ThemeRow.Template);
    }
}

// Template ThemeDropdown/ThemeRow_ inside ThemePicker; constructed on a clone (or the template).
internal sealed class ThemeRowView : PlayerMenuView
{
    internal readonly Button RootButton;
    internal readonly Image RootImage;
    internal readonly Animator RootAnimator;
    internal readonly Image BorderFrame;
    internal readonly Image Swatch;
    internal readonly TextMeshProUGUI Label;
    internal readonly Image ThemeCurrent;
    internal readonly Image RoundedBorder;

    internal ThemeRowView(Transform root)
        : base(root, PlayerMenuPaths.ThemeRow.Host, PlayerMenuPaths.ThemeRow.Template)
    {
        PlayerMenuResolver r = Resolver;
        RootButton = r.Get<Button>(PlayerMenuPaths.ThemeRow.Root);
        RootImage = r.Get<Image>(PlayerMenuPaths.ThemeRow.Root);
        RootAnimator = r.Get<Animator>(PlayerMenuPaths.ThemeRow.Root);
        BorderFrame = r.Get<Image>(PlayerMenuPaths.ThemeRow.BorderFrame);
        Swatch = r.Get<Image>(PlayerMenuPaths.ThemeRow.Swatch);
        Label = r.Get<TextMeshProUGUI>(PlayerMenuPaths.ThemeRow.Label);
        ThemeCurrent = r.Get<Image>(PlayerMenuPaths.ThemeRow.ThemeCurrent);
        RoundedBorder = r.Get<Image>(PlayerMenuPaths.ThemeRow.RoundedBorder);
    }
}

internal static class PlayerMenuViews
{
    // Constructs every prefab view on its prefab asset and every template view on the template inside
    // its host prefab asset; appends each Missing entry, and "<address>: prefab missing" for a null prefab.
    internal static void ValidateAll(Func<string, GameObject> prefab, List<string> errors)
    {
        if (prefab == null) throw new ArgumentNullException(nameof(prefab));
        if (errors == null) throw new ArgumentNullException(nameof(errors));

        Transform root;
        if (TryRoot(prefab, PlayerMenuPaths.Shell.Address, errors, out root))
        {
            var shell = new ShellView(root);
            errors.AddRange(shell.Missing);
            foreach (RowPlateView rowPlate in shell.RowPlates)
                errors.AddRange(rowPlate.Missing);
            if (shell.DimLineTemplate != null)
                errors.AddRange(new TreeLineView(shell.DimLineTemplate, PlayerMenuPaths.DimLine.Template).Missing);
            if (shell.LitLineTemplate != null)
                errors.AddRange(new TreeLineView(shell.LitLineTemplate, PlayerMenuPaths.LitLine.Template).Missing);
        }
        if (TryRoot(prefab, PlayerMenuPaths.RailItem.Address, errors, out root))
            errors.AddRange(new RailItemView(root).Missing);
        if (TryRoot(prefab, PlayerMenuPaths.TreeTab.Address, errors, out root))
            errors.AddRange(new TreeTabView(root).Missing);
        if (TryRoot(prefab, PlayerMenuPaths.TreeNodeLarge.Address, errors, out root))
            errors.AddRange(new TreeNodeLargeView(root).Missing);
        if (TryRoot(prefab, PlayerMenuPaths.TreeNodeSmall.Address, errors, out root))
            errors.AddRange(new TreeNodeSmallView(root).Missing);
        if (TryRoot(prefab, PlayerMenuPaths.RowPlate.Address, errors, out root))
            errors.AddRange(new RowPlateView(root).Missing);
        if (TryRoot(prefab, PlayerMenuPaths.ListRow.Address, errors, out root))
            errors.AddRange(new ListRowView(root).Missing);
        if (TryRoot(prefab, PlayerMenuPaths.GroupHeader.Address, errors, out root))
            errors.AddRange(new GroupHeaderView(root).Missing);
        if (TryRoot(prefab, PlayerMenuPaths.CosmeticCard.Address, errors, out root))
            errors.AddRange(new CosmeticCardView(root).Missing);
        if (TryRoot(prefab, PlayerMenuPaths.Inspector.Address, errors, out root))
        {
            var inspector = new InspectorView(root);
            errors.AddRange(inspector.Missing);
            if (inspector.LevelRowTemplate != null)
                errors.AddRange(new LevelRowView(inspector.LevelRowTemplate).Missing);
            if (inspector.RequiresRowTemplate != null)
                errors.AddRange(new RequiresRowView(inspector.RequiresRowTemplate).Missing);
            if (inspector.CollectionRowTemplate != null)
                errors.AddRange(new CollectionRowView(inspector.CollectionRowTemplate).Missing);
            if (inspector.AmmoSummaryRowTemplate != null)
                errors.AddRange(new AmmoSummaryRowView(inspector.AmmoSummaryRowTemplate).Missing);
        }
        if (TryRoot(prefab, PlayerMenuPaths.EmployeeFile.Address, errors, out root))
        {
            var employeeFile = new EmployeeFileView(root);
            errors.AddRange(employeeFile.Missing);
            if (employeeFile.RecordSectionTemplate != null)
                errors.AddRange(new RecordSectionView(employeeFile.RecordSectionTemplate).Missing);
            if (employeeFile.PerformanceRowTemplate != null)
                errors.AddRange(new PerformanceRowView(employeeFile.PerformanceRowTemplate).Missing);
        }
        if (TryRoot(prefab, PlayerMenuPaths.Popup.Address, errors, out root))
            errors.AddRange(new PopupView(root).Missing);
        if (TryRoot(prefab, PlayerMenuPaths.Tooltip.Address, errors, out root))
            errors.AddRange(new TooltipView(root).Missing);
        if (TryRoot(prefab, PlayerMenuPaths.ThemePicker.Address, errors, out root))
        {
            var themePicker = new ThemePickerView(root);
            errors.AddRange(themePicker.Missing);
            if (themePicker.ThemeRowTemplate != null)
                errors.AddRange(new ThemeRowView(themePicker.ThemeRowTemplate).Missing);
        }
    }

    private static bool TryRoot(Func<string, GameObject> prefab, string address, List<string> errors, out Transform root)
    {
        GameObject asset = prefab(address);
        if (asset == null)
        {
            errors.Add(address + ": prefab missing");
            root = null;
            return false;
        }

        root = asset.transform;
        return true;
    }
}
