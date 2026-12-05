namespace Y4NGZUpgrades.Gui;

// The single bind-path table of the authored player menu bundle (#1614). Generated from the P1a
// contract (runtime-assets/source/player-menu/Editor/contract.tsv): one const per bind point whose
// "sets" column is non-empty. A prefab class starts with Address and lists Transform.Find paths under
// that prefab ("." is the root). A template class names its Host prefab and the Template path inside it;
// its other paths are relative to the template. scripts/player-menu-bindpaths.py parses this file
// with a regex: keep one plain `internal const string Name = "literal";` per line.
internal static class PlayerMenuPaths
{
    internal static class Shell
    {
        internal const string Address = "PlayerMenuShell";
        internal const string Root = ".";
        internal const string Overlay = "Overlay";
        internal const string Panel = "Panel";
        internal const string Header = "Panel/Header";
        internal const string HeaderBorderFrame = "Panel/Header/BorderFrame";
        internal const string EmployeeFileCell = "Panel/Header/EmployeeFileCell";
        internal const string EmployeeFileCellRoundedBorder = "Panel/Header/EmployeeFileCell/RoundedBorder";
        internal const string FileTitle = "Panel/Header/EmployeeFileCell/FileTitle";
        internal const string EmployeeFileCellKeyboardFocusRingRoundedBorder = "Panel/Header/EmployeeFileCell/KeyboardFocusRing/RoundedBorder";
        internal const string RankCell = "Panel/Header/RankCell";
        internal const string RankCellRoundedBorder = "Panel/Header/RankCell/RoundedBorder";
        internal const string RankName = "Panel/Header/RankCell/RankName";
        internal const string ProgBg = "Panel/Header/RankCell/ProgBg";
        internal const string ProgFill = "Panel/Header/RankCell/ProgBg/ProgFill";
        internal const string RankXp = "Panel/Header/RankCell/RankXp";
        internal const string BankCell = "Panel/Header/BankCell";
        internal const string BankCellRoundedBorder = "Panel/Header/BankCell/RoundedBorder";
        internal const string Currency = "Panel/Header/BankCell/Currency";
        internal const string PlayerName = "Panel/Header/BankCell/PlayerName";
        internal const string ThemeButton = "Panel/ThemeButton";
        internal const string Brush = "Panel/ThemeButton/PaintbrushGlyph/Brush";
        internal const string ThemeButtonKeyboardFocusRingRoundedBorder = "Panel/ThemeButton/KeyboardFocusRing/RoundedBorder";
        internal const string CloseBtn = "Panel/CloseBtn";
        internal const string CloseBtnLabel = "Panel/CloseBtn/Label";
        internal const string CloseBtnKeyboardFocusRingRoundedBorder = "Panel/CloseBtn/KeyboardFocusRing/RoundedBorder";
        internal const string BodyShell = "Panel/BodyShell";
        internal const string GutterLeft = "Panel/BodyShell/Scanlines/Gutter_Left";
        internal const string GutterRight = "Panel/BodyShell/Scanlines/Gutter_Right";
        internal const string GutterTop = "Panel/BodyShell/Scanlines/Gutter_Top";
        internal const string GutterBottom = "Panel/BodyShell/Scanlines/Gutter_Bottom";
        internal const string GutterFooter = "Panel/BodyShell/Scanlines/Gutter_Footer";
        internal const string GutterRail = "Panel/BodyShell/Scanlines/Gutter_Rail";
        internal const string GutterInspector = "Panel/BodyShell/Scanlines/Gutter_Inspector";
        internal const string BodyShellBorderFrame = "Panel/BodyShell/BorderFrame";
        internal const string ModeRail = "Panel/BodyShell/ModeRail";
        internal const string ModeRailRoundedBorder = "Panel/BodyShell/ModeRail/RoundedBorder";
        internal const string EmployeeFileView = "Panel/BodyShell/EmployeeFileView";
        internal const string ListView = "Panel/BodyShell/ListView";
        internal const string TreeTabs = "Panel/BodyShell/ListView/TreeTabs";
        internal const string TreeArea = "Panel/BodyShell/ListView/TreeArea";
        internal const string TabStrip = "Panel/BodyShell/ListView/TreeArea/TabStrip";
        internal const string TreeGlass = "Panel/BodyShell/ListView/TreeArea/TreeGlass";
        internal const string RowPlates = "Panel/BodyShell/ListView/TreeArea/RowPlates";
        internal const string RowPlate1 = "Panel/BodyShell/ListView/TreeArea/RowPlates/RowPlate_1";
        internal const string RowPlate2 = "Panel/BodyShell/ListView/TreeArea/RowPlates/RowPlate_2";
        internal const string RowPlate3 = "Panel/BodyShell/ListView/TreeArea/RowPlates/RowPlate_3";
        internal const string RowPlate4 = "Panel/BodyShell/ListView/TreeArea/RowPlates/RowPlate_4";
        internal const string LinesDim = "Panel/BodyShell/ListView/TreeArea/LinesDim";
        internal const string LinesLit = "Panel/BodyShell/ListView/TreeArea/LinesLit";
        internal const string TreeNodes = "Panel/BodyShell/ListView/TreeArea/Nodes";
        internal const string FocusTag = "Panel/BodyShell/ListView/TreeArea/FocusTag";
        internal const string FocusTagPlate = "Panel/BodyShell/ListView/TreeArea/FocusTag/Plate";
        internal const string FocusTagFrame = "Panel/BodyShell/ListView/TreeArea/FocusTag/Frame";
        internal const string FocusTagLabel = "Panel/BodyShell/ListView/TreeArea/FocusTag/Label";
        internal const string GeneralHeading = "Panel/BodyShell/ListView/TreeArea/GeneralHeading";
        internal const string UpgradesPage = "Panel/BodyShell/ListView/UpgradesPage";
        internal const string UpgradesHeadingStrip = "Panel/BodyShell/ListView/UpgradesPage/HeadingStrip";
        internal const string UpgradesHeadingText = "Panel/BodyShell/ListView/UpgradesPage/HeadingText";
        internal const string UpgradesViewport = "Panel/BodyShell/ListView/UpgradesPage/Viewport";
        internal const string UpgradesContent = "Panel/BodyShell/ListView/UpgradesPage/Viewport/Content";
        internal const string UpgradesScrollTrack = "Panel/BodyShell/ListView/UpgradesPage/ScrollTrack";
        internal const string UpgradesScrollHandle = "Panel/BodyShell/ListView/UpgradesPage/ScrollTrack/ScrollHandle";
        internal const string DetailView = "Panel/BodyShell/DetailView";
        internal const string TradeView = "Panel/BodyShell/TradeView";
        internal const string TradeScroll = "Panel/BodyShell/TradeView/TradeScroll";
        internal const string TradeScrollContent = "Panel/BodyShell/TradeView/TradeScroll/Viewport/Content";
        internal const string TradeScrollVScrollbar = "Panel/BodyShell/TradeView/TradeScroll/VScrollbar";
        internal const string TradeScrollHandle = "Panel/BodyShell/TradeView/TradeScroll/VScrollbar/SlidingArea/Handle";
        internal const string PlayerLevelView = "Panel/BodyShell/PlayerLevelView";
        internal const string CosmeticFilters = "Panel/BodyShell/PlayerLevelView/CosmeticFilters";
        internal const string CosScroll = "Panel/BodyShell/PlayerLevelView/CosContentArea/CosScroll";
        internal const string CosScrollContent = "Panel/BodyShell/PlayerLevelView/CosContentArea/CosScroll/Viewport/Content";
        internal const string CardGrid = "Panel/BodyShell/PlayerLevelView/CosContentArea/CosScroll/Viewport/Content/CardGrid";
        internal const string CosScrollVScrollbar = "Panel/BodyShell/PlayerLevelView/CosContentArea/CosScroll/VScrollbar";
        internal const string CosScrollHandle = "Panel/BodyShell/PlayerLevelView/CosContentArea/CosScroll/VScrollbar/SlidingArea/Handle";
        internal const string FooterBand = "Panel/BodyShell/FooterBand";
        internal const string FooterBandRoundedBorder = "Panel/BodyShell/FooterBand/RoundedBorder";
        internal const string Hint = "Panel/BodyShell/FooterBand/Hint";
        internal const string PopupLayer = "Panel/PopupLayer";
    }

    internal static class RailItem
    {
        internal const string Address = "RailItem";
        internal const string Root = ".";
        internal const string BorderFrame = "BorderFrame";
        internal const string Label = "ModeContent/Label";
        internal const string ModeIcon = "ModeContent/ModeIcon";
        internal const string RoundedBorder = "KeyboardFocusRing/RoundedBorder";
    }

    internal static class TreeTab
    {
        internal const string Address = "TreeTab";
        internal const string Root = ".";
        internal const string RoundedBorder = "RoundedBorder";
        internal const string Label = "Label";
        internal const string TreeTabActiveUnderline = "TreeTabActiveUnderline";
        internal const string KeyboardFocusRingRoundedBorder = "KeyboardFocusRing/RoundedBorder";
    }

    internal static class TreeNodeLarge
    {
        internal const string Address = "TreeNodeLarge";
        internal const string Root = ".";
        internal const string Plate = "Plate";
        internal const string Frame = "Frame";
        internal const string Icon = "Icon";
        internal const string NameLine1 = "NameLine1";
        internal const string NameLine2 = "NameLine2";
        internal const string Pips = "Pips";
        internal const string Pip1 = "Pips/Pip_1";
        internal const string Pip2 = "Pips/Pip_2";
        internal const string Pip3 = "Pips/Pip_3";
        internal const string Pip4 = "Pips/Pip_4";
        internal const string Pip5 = "Pips/Pip_5";
        internal const string Pip6 = "Pips/Pip_6";
        internal const string Check = "Check";
        internal const string Chip = "Chip";
        internal const string Lock = "Lock";
        internal const string Link = "Link";
        internal const string KeyboardFocusRing = "KeyboardFocusRing";
        internal const string RoundedBorder = "KeyboardFocusRing/RoundedBorder";
        internal const string PurchaseFlash = "PurchaseFlash";
    }

    internal static class TreeNodeSmall
    {
        internal const string Address = "TreeNodeSmall";
        internal const string Root = ".";
        internal const string Plate = "Plate";
        internal const string Frame = "Frame";
        internal const string Icon = "Icon";
        internal const string Pips = "Pips";
        internal const string Pip1 = "Pips/Pip_1";
        internal const string Pip2 = "Pips/Pip_2";
        internal const string Pip3 = "Pips/Pip_3";
        internal const string Pip4 = "Pips/Pip_4";
        internal const string Pip5 = "Pips/Pip_5";
        internal const string Pip6 = "Pips/Pip_6";
        internal const string Badge = "Badge";
        internal const string BadgePlate = "Badge/BadgePlate";
        internal const string BadgeFrame = "Badge/BadgeFrame";
        internal const string BadgePrice = "Badge/BadgePrice";
        internal const string BadgeCheck = "Badge/BadgeCheck";
        internal const string BadgeLock = "Badge/BadgeLock";
        internal const string Link = "Link";
        internal const string KeyboardFocusRing = "KeyboardFocusRing";
        internal const string RoundedBorder = "KeyboardFocusRing/RoundedBorder";
        internal const string PurchaseFlash = "PurchaseFlash";
    }

    internal static class RowPlate
    {
        internal const string Address = "RowPlate";
        internal const string Root = ".";
        internal const string Plate = "Plate";
        internal const string Frame = "Frame";
        internal const string Open = "Open";
        internal const string OpenPrice = "Open/Price";
        internal const string OpenUnit = "Open/Unit";
        internal const string Locked = "Locked";
        internal const string LockedPrice = "Locked/Price";
        internal const string LockedUnit = "Locked/Unit";
        internal const string LockGlyph = "Locked/LockGlyph";
        internal const string HaveGate = "Locked/HaveGate";
    }

    internal static class DimLine
    {
        internal const string Host = "PlayerMenuShell";
        internal const string Template = "Panel/BodyShell/ListView/TreeArea/LinesDim/Line_";
        internal const string Root = ".";
    }

    internal static class LitLine
    {
        internal const string Host = "PlayerMenuShell";
        internal const string Template = "Panel/BodyShell/ListView/TreeArea/LinesLit/Line_";
        internal const string Root = ".";
    }

    internal static class RequiresRow
    {
        internal const string Host = "InspectorPanel";
        internal const string Template = "DescScroll/Viewport/Content/RequiresBlock/RequiresRow_";
        internal const string Root = ".";
        internal const string Diamond = "Diamond";
        internal const string Name = "Name";
        internal const string State = "State";
    }

    internal static class ListRow
    {
        internal const string Address = "ListRow";
        internal const string Root = ".";
        internal const string RowDepth = "RowDepth";
        internal const string RowSelectedFill = "RowSelectedFill";
        internal const string RowSelectedRail = "RowSelectedRail";
        internal const string RowSelectedOutline = "RowSelectedOutline";
        internal const string Name = "Name";
        internal const string Right = "Right";
        internal const string ProgressPips = "ProgressPips";
        internal const string Pip0 = "ProgressPips/Pip_0";
        internal const string Pip1 = "ProgressPips/Pip_1";
        internal const string Pip2 = "ProgressPips/Pip_2";
        internal const string Pip3 = "ProgressPips/Pip_3";
        internal const string Pip4 = "ProgressPips/Pip_4";
        internal const string Pip5 = "ProgressPips/Pip_5";
        internal const string Pip6 = "ProgressPips/Pip_6";
        internal const string Pip7 = "ProgressPips/Pip_7";
        internal const string SendBtn = "SendBtn";
        internal const string SendBtnLabel = "SendBtn/Label";
        internal const string SendBtnKeyboardFocusRingRoundedBorder = "SendBtn/KeyboardFocusRing/RoundedBorder";
        internal const string KeyboardFocusRingRoundedBorder = "KeyboardFocusRing/RoundedBorder";
        internal const string PurchaseFlash = "PurchaseFlash";
    }

    internal static class GroupHeader
    {
        internal const string Address = "GroupHeader";
        internal const string Root = ".";
        internal const string TierAccent = "TierAccent";
        internal const string TierDepth = "TierDepth";
        internal const string TierLabel = "TierLabel";
        internal const string TierCount = "TierCount";
        internal const string RoundedBorder = "KeyboardFocusRing/RoundedBorder";
    }

    internal static class CosmeticCard
    {
        internal const string Address = "CosmeticCard";
        internal const string Root = ".";
        internal const string BorderFrame = "BorderFrame";
        internal const string IconPane = "IconPane";
        internal const string Icon = "IconPane/Icon";
        internal const string NoIcon = "IconPane/NoIcon";
        internal const string Name = "Name";
        internal const string Status = "Status";
        internal const string RoundedBorder = "KeyboardFocusRing/RoundedBorder";
        internal const string PurchaseFlash = "PurchaseFlash";
    }

    internal static class Inspector
    {
        internal const string Address = "InspectorPanel";
        internal const string PlayerPreview = "PlayerPreview";
        internal const string PreviewSurface = "PlayerPreview/PreviewSurface";
        internal const string PlayerPreviewTexture = "PlayerPreview/PreviewSurface/PlayerPreviewTexture";
        internal const string PreviewOffline = "PlayerPreview/PreviewSurface/PreviewOffline";
        internal const string NameHdr = "NameHdr";
        internal const string NameAccent = "NameHdr/NameAccent";
        internal const string Name = "NameHdr/Name";
        internal const string RankStatus = "RankStatus";
        internal const string StatusBand = "StatusBand";
        internal const string MetricLine = "StatusBand/MetricLine";
        internal const string InspectorMessage = "InspectorMessage";
        internal const string DescScroll = "DescScroll";
        internal const string SummaryHeader = "DescScroll/Viewport/Content/SummaryHeader";
        internal const string Summary = "DescScroll/Viewport/Content/Summary";
        internal const string RequiresBlock = "DescScroll/Viewport/Content/RequiresBlock";
        internal const string RequiresHeading = "DescScroll/Viewport/Content/RequiresBlock/RequiresHeading";
        internal const string Stats = "DescScroll/Viewport/Content/Stats";
        internal const string AbilityStatus = "DescScroll/Viewport/Content/AbilityStatus";
        internal const string AbilityControls = "DescScroll/Viewport/Content/AbilityControls";
        internal const string Desc = "DescScroll/Viewport/Content/Desc";
        internal const string Lore = "DescScroll/Viewport/Content/Lore";
        internal const string DescriptionFootnote = "DescScroll/Viewport/Content/DescriptionFootnote";
        internal const string LevelsHeader = "DescScroll/Viewport/Content/LevelsHeader";
        internal const string LevelRows = "DescScroll/Viewport/Content/LevelRows";
        internal const string DescScrollVScrollbar = "DescScroll/VScrollbar";
        internal const string DescScrollHandle = "DescScroll/VScrollbar/SlidingArea/Handle";
        internal const string EmployeeFileScroll = "EmployeeFileScroll";
        internal const string CollectionPanel = "EmployeeFileScroll/Viewport/Content/CollectionPanel";
        internal const string CollectionPanelBorderFrame = "EmployeeFileScroll/Viewport/Content/CollectionPanel/BorderFrame";
        internal const string CollectionTitle = "EmployeeFileScroll/Viewport/Content/CollectionPanel/CollectionHead/CollectionTitle";
        internal const string CollectionTotal = "EmployeeFileScroll/Viewport/Content/CollectionPanel/CollectionHead/CollectionTotal";
        internal const string AmmunitionPanel = "EmployeeFileScroll/Viewport/Content/AmmunitionPanel";
        internal const string AmmunitionPanelBorderFrame = "EmployeeFileScroll/Viewport/Content/AmmunitionPanel/BorderFrame";
        internal const string AmmunitionTitle = "EmployeeFileScroll/Viewport/Content/AmmunitionPanel/AmmunitionTitle";
        internal const string EmployeeFileScrollVScrollbar = "EmployeeFileScroll/VScrollbar";
        internal const string EmployeeFileScrollHandle = "EmployeeFileScroll/VScrollbar/SlidingArea/Handle";
        internal const string PurchaseBtn = "PurchaseBtn";
        internal const string PurchaseBtnRoundedBorder = "PurchaseBtn/RoundedBorder";
        internal const string PurchaseBtnLabel = "PurchaseBtn/Label";
        internal const string KeyboardFocusRingRoundedBorder = "PurchaseBtn/KeyboardFocusRing/RoundedBorder";
        internal const string PurchaseNotice = "PurchaseNotice";
    }

    internal static class LevelRow
    {
        internal const string Host = "InspectorPanel";
        internal const string Template = "DescScroll/Viewport/Content/LevelRows/LevelRow_";
        internal const string Root = ".";
        internal const string LevelRowAccent = "LevelRowAccent";
        internal const string LevelDiamond = "LevelDiamond_";
        internal const string LevelDiamondNumber = "LevelDiamond_/LevelDiamondNumber";
        internal const string LevelCost = "LevelCost";
        internal const string LevelEffect = "LevelEffect";
    }

    internal static class CollectionRow
    {
        internal const string Host = "InspectorPanel";
        internal const string Template = "EmployeeFileScroll/Viewport/Content/CollectionPanel/CollectionRow_";
        internal const string Label = "Label";
        internal const string Count = "Count";
        internal const string CollectionBar = "CollectionBar";
        internal const string CollectionFill = "CollectionBar/CollectionFill";
    }

    internal static class AmmoSummaryRow
    {
        internal const string Host = "InspectorPanel";
        internal const string Template = "EmployeeFileScroll/Viewport/Content/AmmunitionPanel/AmmoSummaryRow_";
        internal const string Bullet = "Bullet";
        internal const string Label = "Label";
        internal const string Amount = "Amount";
    }

    internal static class EmployeeFile
    {
        internal const string Address = "EmployeeFile";
        internal const string PerformanceHeader = "PerformanceHeader";
        internal const string BorderFrame = "PerformanceHeader/BorderFrame";
        internal const string PerformanceTitle = "PerformanceHeader/PerformanceTitle";
        internal const string PerformanceRoundSummary = "PerformanceHeader/PerformanceRoundSummary";
        internal const string PerformanceScroll = "PerformanceScroll";
        internal const string Content = "PerformanceScroll/Viewport/Content";
        internal const string VScrollbar = "PerformanceScroll/VScrollbar";
        internal const string Handle = "PerformanceScroll/VScrollbar/SlidingArea/Handle";
    }

    internal static class RecordSection
    {
        internal const string Host = "EmployeeFile";
        internal const string Template = "PerformanceScroll/Viewport/Content/RecordSection_";
        internal const string Root = ".";
        internal const string Chevron = "Chevron";
        internal const string Base = "Chevron/Base";
        internal const string Side = "Chevron/Side";
        internal const string Label = "Label";
        internal const string StatCount = "StatCount";
        internal const string Underline = "Underline";
        internal const string RoundedBorder = "KeyboardFocusRing/RoundedBorder";
    }

    internal static class PerformanceRow
    {
        internal const string Host = "EmployeeFile";
        internal const string Template = "PerformanceScroll/Viewport/Content/PerformanceRow_";
        internal const string Root = ".";
        internal const string RecordRail = "RecordRail";
        internal const string IconPane = "IconPane";
        internal const string Icon = "IconPane/Icon";
        internal const string IconMarker = "IconPane/IconMarker";
        internal const string Label = "Label";
        internal const string Context = "Context";
        internal const string Value = "Value";
        internal const string Leader = "Leader";
    }

    internal static class Popup
    {
        internal const string Address = "Popup";
        internal const string Root = ".";
        internal const string Dismiss = "Dismiss";
        internal const string Card = "Card";
        internal const string BorderFrame = "Card/BorderFrame";
        internal const string AccentBar = "Card/AccentBar";
        internal const string Title = "Card/Title";
        internal const string Body = "Card/Body";
        internal const string Buttons = "Card/Buttons";
        internal const string OkBtn = "Card/Buttons/OkBtn";
        internal const string OkBtnLabel = "Card/Buttons/OkBtn/Label";
        internal const string RoundedBorder = "Card/Buttons/OkBtn/KeyboardFocusRing/RoundedBorder";
    }

    internal static class Tooltip
    {
        internal const string Address = "Tooltip";
        internal const string Root = ".";
        internal const string BorderFrame = "BorderFrame";
        internal const string Title = "Title";
        internal const string Body = "Body";
    }

    internal static class ThemePicker
    {
        internal const string Address = "ThemePicker";
        internal const string ThemeDismiss = "ThemeDismiss";
        internal const string ThemeDropdown = "ThemeDropdown";
        internal const string BorderFrame = "ThemeDropdown/BorderFrame";
        internal const string ThemeCaption = "ThemeDropdown/ThemeCaption";
    }

    internal static class ThemeRow
    {
        internal const string Host = "ThemePicker";
        internal const string Template = "ThemeDropdown/ThemeRow_";
        internal const string Root = ".";
        internal const string BorderFrame = "BorderFrame";
        internal const string Swatch = "Swatch";
        internal const string Label = "Label";
        internal const string ThemeCurrent = "ThemeCurrent";
        internal const string RoundedBorder = "KeyboardFocusRing/RoundedBorder";
    }

    internal static class Assets
    {
        internal const string IconUpgrades = "sprites/icon-upgrades";
        internal const string IconAugments = "sprites/icon-augments";
        internal const string IconSuits = "sprites/icon-suits";
        internal const string IconCosmetics = "sprites/icon-cosmetics";
        internal const string IconEmotes = "sprites/icon-emotes";
        internal const string PipFilled = "sprites/pip-filled";
        internal const string PipHollow = "sprites/pip-hollow";
        internal const string PlaceholderFont = "fonts/placeholder-sdf";
    }
}
