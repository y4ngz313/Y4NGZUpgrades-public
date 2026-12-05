using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using Y4NGZUpgrades.UITheme;

namespace Y4NGZUpgrades.Gui;

// Re-tints the static graphics of one player menu prefab instance from the live Palette right after it is
// instantiated (#1614). The table is P1a's authored colour slot per graphic (Y4NGZPlayerMenuAuthor.cs,
// round 3) with each author name mapped to its live Palette expression; fixed colours (scanline and
// dimmer literals, white thumbnails) are not listed. Template rows tint the inactive template
// inside its host, so every clone inherits the colour. State colours are written by the lanes afterwards.
// A path that does not resolve is skipped here; PlayerMenuResolver reports it.
internal static class PlayerMenuTint
{
    private readonly struct Entry
    {
        internal readonly string Path;
        internal readonly Func<Color> Tint;

        internal Entry(string path, Func<Color> tint)
        {
            Path = path;
            Tint = tint;
        }
    }

    // Built once per address on first use; the colours are read live on every Apply.
    private static readonly Dictionary<string, Entry[]> Tables = new Dictionary<string, Entry[]>(StringComparer.Ordinal);

    internal static void Apply(Transform root, string address)
    {
        if (root == null || string.IsNullOrEmpty(address))
            return;
        if (!Tables.TryGetValue(address, out Entry[] entries))
        {
            entries = Build(address);
            Tables[address] = entries;
        }

        for (int i = 0; i < entries.Length; i++)
        {
            Transform node = PlayerMenuResolver.Find(root, entries[i].Path);
            if (node == null)
                continue;
            Graphic graphic = node.GetComponent<Graphic>();
            if (graphic != null)
                graphic.color = entries[i].Tint();
        }
    }

    private static Entry[] Build(string address)
    {
        switch (address)
        {
            case PlayerMenuPaths.Shell.Address:
                return new[]
                {
                    new Entry(PlayerMenuPaths.Shell.Overlay, () => Palette.BgOverlay),
                    new Entry(PlayerMenuPaths.Shell.Panel, () => Palette.Backframe),
                    new Entry(PlayerMenuPaths.Shell.Header, () => Palette.BgHeader),
                    new Entry(PlayerMenuPaths.Shell.HeaderBorderFrame, () => Palette.BorderHot),
                    new Entry(PlayerMenuPaths.Shell.EmployeeFileCell, () => Palette.Shade(Palette.Accent, 0.10f, 0.92f)),
                    new Entry(PlayerMenuPaths.Shell.EmployeeFileCellRoundedBorder, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.Shell.FileTitle, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.Shell.EmployeeFileCellKeyboardFocusRingRoundedBorder, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.Shell.RankCell, () => Palette.Shade(Palette.Accent, 0.16f, 0.80f)),
                    new Entry(PlayerMenuPaths.Shell.RankCellRoundedBorder, () => Palette.BorderDim),
                    new Entry(PlayerMenuPaths.Shell.RankName, () => Palette.NavText),
                    new Entry(PlayerMenuPaths.Shell.ProgBg, () => Palette.ScrollTrack),
                    new Entry(PlayerMenuPaths.Shell.ProgFill, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.Shell.RankXp, () => Palette.Dim),
                    new Entry(PlayerMenuPaths.Shell.BankCell, () => Palette.Shade(Palette.Accent, 0.16f, 0.80f)),
                    new Entry(PlayerMenuPaths.Shell.BankCellRoundedBorder, () => Palette.BorderDim),
                    new Entry(PlayerMenuPaths.Shell.Currency, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.Shell.PlayerName, () => Palette.NavText),
                    new Entry(PlayerMenuPaths.Shell.ThemeButton, () => Palette.BtnNormal),
                    new Entry(PlayerMenuPaths.Shell.Brush, () => Palette.NavText),
                    new Entry(PlayerMenuPaths.Shell.ThemeButtonKeyboardFocusRingRoundedBorder, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.Shell.CloseBtn, () => Palette.BtnNormal),
                    new Entry(PlayerMenuPaths.Shell.CloseBtnLabel, () => Palette.NavText),
                    new Entry(PlayerMenuPaths.Shell.CloseBtnKeyboardFocusRingRoundedBorder, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.Shell.BodyShell, () => Palette.BgPanel),
                    new Entry(PlayerMenuPaths.Shell.BodyShellBorderFrame, () => Palette.BorderDim),
                    new Entry(PlayerMenuPaths.Shell.ModeRail, () => Palette.Alpha(Palette.BgInput, 0.55f)),
                    new Entry(PlayerMenuPaths.Shell.ModeRailRoundedBorder, () => Palette.BorderDim),
                    new Entry(PlayerMenuPaths.Shell.EmployeeFileView, () => Palette.Alpha(Palette.BgInput, 0.35f)),
                    new Entry(PlayerMenuPaths.Shell.ListView, () => Palette.Alpha(Palette.BgInput, 0f)),
                    new Entry(PlayerMenuPaths.Shell.TabStrip, () => Palette.Alpha(Palette.BgInput, 0.35f)),
                    new Entry(PlayerMenuPaths.Shell.TreeGlass, () => Palette.Shade(Palette.BgInput, 0.60f, 0.60f)),
                    new Entry(PlayerMenuPaths.DimLine.Template, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.LitLine.Template, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.Shell.FocusTagPlate, () => Palette.Alpha(Palette.Accent, 0.22f)),
                    new Entry(PlayerMenuPaths.Shell.FocusTagFrame, () => Palette.Alpha(Palette.Gold, 0.95f)),
                    new Entry(PlayerMenuPaths.Shell.FocusTagLabel, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.Shell.GeneralHeading, () => Palette.Dim),
                    new Entry(PlayerMenuPaths.Shell.UpgradesHeadingStrip, () => Palette.Alpha(Palette.BgInput, 0.35f)),
                    new Entry(PlayerMenuPaths.Shell.UpgradesHeadingText, () => Palette.Dim),
                    new Entry(PlayerMenuPaths.Shell.UpgradesViewport, () => Palette.Shade(Palette.BgInput, 0.60f, 0.60f)),
                    new Entry(PlayerMenuPaths.Shell.UpgradesScrollTrack, () => Palette.ScrollTrack),
                    new Entry(PlayerMenuPaths.Shell.UpgradesScrollHandle, () => Palette.ScrollHandle),
                    new Entry(PlayerMenuPaths.Shell.RowPlate1 + "/" + PlayerMenuPaths.RowPlate.Plate, () => Palette.Shade(Palette.BgInput, 0.45f, 0.94f)),
                    new Entry(PlayerMenuPaths.Shell.RowPlate1 + "/" + PlayerMenuPaths.RowPlate.Frame, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.Shell.RowPlate1 + "/" + PlayerMenuPaths.RowPlate.OpenPrice, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.Shell.RowPlate1 + "/" + PlayerMenuPaths.RowPlate.OpenUnit, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.Shell.RowPlate1 + "/" + PlayerMenuPaths.RowPlate.LockedPrice, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.Shell.RowPlate1 + "/" + PlayerMenuPaths.RowPlate.LockedUnit, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.Shell.RowPlate1 + "/" + PlayerMenuPaths.RowPlate.LockGlyph, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.Shell.RowPlate1 + "/" + PlayerMenuPaths.RowPlate.HaveGate, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.Shell.RowPlate2 + "/" + PlayerMenuPaths.RowPlate.Plate, () => Palette.Shade(Palette.BgInput, 0.45f, 0.94f)),
                    new Entry(PlayerMenuPaths.Shell.RowPlate2 + "/" + PlayerMenuPaths.RowPlate.Frame, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.Shell.RowPlate2 + "/" + PlayerMenuPaths.RowPlate.OpenPrice, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.Shell.RowPlate2 + "/" + PlayerMenuPaths.RowPlate.OpenUnit, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.Shell.RowPlate2 + "/" + PlayerMenuPaths.RowPlate.LockedPrice, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.Shell.RowPlate2 + "/" + PlayerMenuPaths.RowPlate.LockedUnit, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.Shell.RowPlate2 + "/" + PlayerMenuPaths.RowPlate.LockGlyph, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.Shell.RowPlate2 + "/" + PlayerMenuPaths.RowPlate.HaveGate, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.Shell.RowPlate3 + "/" + PlayerMenuPaths.RowPlate.Plate, () => Palette.Shade(Palette.BgInput, 0.45f, 0.94f)),
                    new Entry(PlayerMenuPaths.Shell.RowPlate3 + "/" + PlayerMenuPaths.RowPlate.Frame, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.Shell.RowPlate3 + "/" + PlayerMenuPaths.RowPlate.OpenPrice, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.Shell.RowPlate3 + "/" + PlayerMenuPaths.RowPlate.OpenUnit, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.Shell.RowPlate3 + "/" + PlayerMenuPaths.RowPlate.LockedPrice, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.Shell.RowPlate3 + "/" + PlayerMenuPaths.RowPlate.LockedUnit, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.Shell.RowPlate3 + "/" + PlayerMenuPaths.RowPlate.LockGlyph, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.Shell.RowPlate3 + "/" + PlayerMenuPaths.RowPlate.HaveGate, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.Shell.RowPlate4 + "/" + PlayerMenuPaths.RowPlate.Plate, () => Palette.Shade(Palette.BgInput, 0.45f, 0.94f)),
                    new Entry(PlayerMenuPaths.Shell.RowPlate4 + "/" + PlayerMenuPaths.RowPlate.Frame, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.Shell.RowPlate4 + "/" + PlayerMenuPaths.RowPlate.OpenPrice, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.Shell.RowPlate4 + "/" + PlayerMenuPaths.RowPlate.OpenUnit, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.Shell.RowPlate4 + "/" + PlayerMenuPaths.RowPlate.LockedPrice, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.Shell.RowPlate4 + "/" + PlayerMenuPaths.RowPlate.LockedUnit, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.Shell.RowPlate4 + "/" + PlayerMenuPaths.RowPlate.LockGlyph, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.Shell.RowPlate4 + "/" + PlayerMenuPaths.RowPlate.HaveGate, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.Shell.DetailView, () => Palette.BgInput),
                    new Entry(PlayerMenuPaths.Shell.TradeView, () => Palette.Alpha(Palette.BgInput, 0.35f)),
                    new Entry(PlayerMenuPaths.Shell.TradeScrollVScrollbar, () => Palette.ScrollTrack),
                    new Entry(PlayerMenuPaths.Shell.TradeScrollHandle, () => Palette.ScrollHandle),
                    new Entry(PlayerMenuPaths.Shell.PlayerLevelView, () => Palette.Alpha(Palette.BgInput, 0.35f)),
                    new Entry(PlayerMenuPaths.Shell.CosScrollVScrollbar, () => Palette.ScrollTrack),
                    new Entry(PlayerMenuPaths.Shell.CosScrollHandle, () => Palette.ScrollHandle),
                    new Entry(PlayerMenuPaths.Shell.FooterBand, () => Palette.BgInput),
                    new Entry(PlayerMenuPaths.Shell.FooterBandRoundedBorder, () => Palette.Alpha(Palette.Accent, 0.30f)),
                    new Entry(PlayerMenuPaths.Shell.Hint, () => Palette.Alpha(Palette.Body, 1f)),
                };
            case PlayerMenuPaths.RailItem.Address:
                return new[]
                {
                    new Entry(PlayerMenuPaths.RailItem.Root, () => Palette.Shade(Palette.Accent, 0.12f, 0.86f)),
                    new Entry(PlayerMenuPaths.RailItem.BorderFrame, () => Palette.BorderHot),
                    new Entry(PlayerMenuPaths.RailItem.Label, () => Palette.NavText),
                    new Entry(PlayerMenuPaths.RailItem.ModeIcon, () => Palette.NavText),
                    new Entry(PlayerMenuPaths.RailItem.RoundedBorder, () => Palette.Gold),
                };
            case PlayerMenuPaths.TreeTab.Address:
                return new[]
                {
                    new Entry(PlayerMenuPaths.TreeTab.Root, () => Palette.Alpha(Palette.BgRow, 0.30f)),
                    new Entry(PlayerMenuPaths.TreeTab.RoundedBorder, () => Palette.Alpha(Palette.Accent, 0.32f)),
                    new Entry(PlayerMenuPaths.TreeTab.Label, () => Palette.Alpha(Palette.Dim, 0.54f)),
                    new Entry(PlayerMenuPaths.TreeTab.TreeTabActiveUnderline, () => Palette.Alpha(Palette.Gold, 0.95f)),
                    new Entry(PlayerMenuPaths.TreeTab.KeyboardFocusRingRoundedBorder, () => Palette.Gold),
                };
            case PlayerMenuPaths.TreeNodeLarge.Address:
                return new[]
                {
                    new Entry(PlayerMenuPaths.TreeNodeLarge.Root, () => Palette.Alpha(Palette.BgInput, 0f)),
                    new Entry(PlayerMenuPaths.TreeNodeLarge.Plate, () => Palette.Shade(Palette.BgInput, 0.45f, 0.94f)),
                    new Entry(PlayerMenuPaths.TreeNodeLarge.Frame, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.TreeNodeLarge.Icon, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.TreeNodeLarge.NameLine1, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.TreeNodeLarge.NameLine2, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.TreeNodeLarge.Pip1, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.TreeNodeLarge.Pip2, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.TreeNodeLarge.Pip3, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.TreeNodeLarge.Pip4, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.TreeNodeLarge.Pip5, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.TreeNodeLarge.Pip6, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.TreeNodeLarge.Check, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.TreeNodeLarge.Chip, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.TreeNodeLarge.Lock, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.TreeNodeLarge.Link, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.TreeNodeLarge.RoundedBorder, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.TreeNodeLarge.PurchaseFlash, () => Palette.Alpha(Palette.Gold, 0.85f)),
                };
            case PlayerMenuPaths.TreeNodeSmall.Address:
                return new[]
                {
                    new Entry(PlayerMenuPaths.TreeNodeSmall.Root, () => Palette.Alpha(Palette.BgInput, 0f)),
                    new Entry(PlayerMenuPaths.TreeNodeSmall.Plate, () => Palette.Shade(Palette.BgInput, 0.45f, 0.94f)),
                    new Entry(PlayerMenuPaths.TreeNodeSmall.Frame, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.TreeNodeSmall.Icon, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.TreeNodeSmall.Pip1, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.TreeNodeSmall.Pip2, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.TreeNodeSmall.Pip3, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.TreeNodeSmall.Pip4, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.TreeNodeSmall.Pip5, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.TreeNodeSmall.Pip6, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.TreeNodeSmall.BadgePlate, () => Palette.Shade(Palette.BgInput, 0.30f, 0.98f)),
                    new Entry(PlayerMenuPaths.TreeNodeSmall.BadgeFrame, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.TreeNodeSmall.BadgePrice, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.TreeNodeSmall.BadgeCheck, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.TreeNodeSmall.BadgeLock, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.TreeNodeSmall.Link, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.TreeNodeSmall.RoundedBorder, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.TreeNodeSmall.PurchaseFlash, () => Palette.Alpha(Palette.Gold, 0.85f)),
                };
            case PlayerMenuPaths.RowPlate.Address:
                return new[]
                {
                    new Entry(PlayerMenuPaths.RowPlate.Plate, () => Palette.Shade(Palette.BgInput, 0.45f, 0.94f)),
                    new Entry(PlayerMenuPaths.RowPlate.Frame, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.RowPlate.OpenPrice, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.RowPlate.OpenUnit, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.RowPlate.LockedPrice, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.RowPlate.LockedUnit, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.RowPlate.LockGlyph, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.RowPlate.HaveGate, () => Palette.Locked),
                };
            case PlayerMenuPaths.ListRow.Address:
                return new[]
                {
                    new Entry(PlayerMenuPaths.ListRow.Root, () => Palette.BgRow),
                    new Entry(PlayerMenuPaths.ListRow.RowDepth, () => Palette.Shade(UiTheme.Panel, 0.4f, 0.70f)),
                    new Entry(PlayerMenuPaths.ListRow.RowSelectedFill, () => Palette.Alpha(Palette.BgRowHover, 0.90f)),
                    new Entry(PlayerMenuPaths.ListRow.RowSelectedRail, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.ListRow.RowSelectedOutline, () => Palette.BorderHot),
                    new Entry(PlayerMenuPaths.ListRow.Name, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.ListRow.Right, () => Palette.Dim),
                    new Entry(PlayerMenuPaths.ListRow.Pip0, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.ListRow.Pip1, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.ListRow.Pip2, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.ListRow.Pip3, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.ListRow.Pip4, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.ListRow.Pip5, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.ListRow.Pip6, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.ListRow.Pip7, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.ListRow.SendBtn, () => Palette.BtnNormal),
                    new Entry(PlayerMenuPaths.ListRow.SendBtnLabel, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.ListRow.SendBtnKeyboardFocusRingRoundedBorder, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.ListRow.KeyboardFocusRingRoundedBorder, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.ListRow.PurchaseFlash, () => Palette.Alpha(Palette.Gold, 0.85f)),
                };
            case PlayerMenuPaths.GroupHeader.Address:
                return new[]
                {
                    new Entry(PlayerMenuPaths.GroupHeader.Root, () => Palette.Alpha(Palette.BgRow, 0.68f)),
                    new Entry(PlayerMenuPaths.GroupHeader.TierAccent, () => Palette.Alpha(Palette.Accent, 0.86f)),
                    new Entry(PlayerMenuPaths.GroupHeader.TierLabel, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.GroupHeader.TierCount, () => Palette.Dim),
                    new Entry(PlayerMenuPaths.GroupHeader.RoundedBorder, () => Palette.Gold),
                };
            case PlayerMenuPaths.CosmeticCard.Address:
                return new[]
                {
                    new Entry(PlayerMenuPaths.CosmeticCard.Root, () => Palette.BgRow),
                    new Entry(PlayerMenuPaths.CosmeticCard.BorderFrame, () => Palette.BorderDim),
                    new Entry(PlayerMenuPaths.CosmeticCard.IconPane, () => Palette.Shell),
                    new Entry(PlayerMenuPaths.CosmeticCard.NoIcon, () => Palette.Dim),
                    new Entry(PlayerMenuPaths.CosmeticCard.Name, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.CosmeticCard.Status, () => Palette.Dim),
                    new Entry(PlayerMenuPaths.CosmeticCard.RoundedBorder, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.CosmeticCard.PurchaseFlash, () => Palette.Alpha(Palette.Gold, 0.85f)),
                };
            case PlayerMenuPaths.Inspector.Address:
                return new[]
                {
                    new Entry(PlayerMenuPaths.Inspector.PlayerPreview, () => Palette.BgInput),
                    new Entry(PlayerMenuPaths.Inspector.PreviewSurface, () => Palette.Shell),
                    new Entry(PlayerMenuPaths.Inspector.PreviewOffline, () => Palette.Dim),
                    new Entry(PlayerMenuPaths.Inspector.NameHdr, () => Palette.BgHeader),
                    new Entry(PlayerMenuPaths.Inspector.NameAccent, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.Inspector.Name, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.Inspector.RankStatus, () => Palette.Dim),
                    new Entry(PlayerMenuPaths.Inspector.StatusBand, () => Palette.BgRow),
                    new Entry(PlayerMenuPaths.Inspector.MetricLine, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.Inspector.InspectorMessage, () => Palette.Dim),
                    new Entry(PlayerMenuPaths.Inspector.SummaryHeader, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.Inspector.Summary, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.Inspector.RequiresHeading, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.RequiresRow.Template + "/" + PlayerMenuPaths.RequiresRow.Diamond, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.RequiresRow.Template + "/" + PlayerMenuPaths.RequiresRow.Name, () => Palette.Alpha(Palette.Body, 0.75f)),
                    new Entry(PlayerMenuPaths.RequiresRow.Template + "/" + PlayerMenuPaths.RequiresRow.State, () => Palette.Locked),
                    new Entry(PlayerMenuPaths.Inspector.Stats, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.Inspector.AbilityStatus, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.Inspector.AbilityControls, () => Palette.Alpha(Palette.Body, 1f)),
                    new Entry(PlayerMenuPaths.Inspector.Desc, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.Inspector.Lore, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.Inspector.DescriptionFootnote, () => Palette.Alpha(Palette.Body, 1f)),
                    new Entry(PlayerMenuPaths.Inspector.LevelsHeader, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.LevelRow.Template, () => Palette.BgRow),
                    new Entry(PlayerMenuPaths.LevelRow.Template + "/" + PlayerMenuPaths.LevelRow.LevelRowAccent, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.LevelRow.Template + "/" + PlayerMenuPaths.LevelRow.LevelDiamond, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.LevelRow.Template + "/" + PlayerMenuPaths.LevelRow.LevelDiamondNumber, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.LevelRow.Template + "/" + PlayerMenuPaths.LevelRow.LevelCost, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.LevelRow.Template + "/" + PlayerMenuPaths.LevelRow.LevelEffect, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.Inspector.DescScrollVScrollbar, () => Palette.ScrollTrack),
                    new Entry(PlayerMenuPaths.Inspector.DescScrollHandle, () => Palette.ScrollHandle),
                    new Entry(PlayerMenuPaths.Inspector.EmployeeFileScrollVScrollbar, () => Palette.ScrollTrack),
                    new Entry(PlayerMenuPaths.Inspector.EmployeeFileScrollHandle, () => Palette.ScrollHandle),
                    new Entry(PlayerMenuPaths.Inspector.CollectionPanel, () => Palette.BgInput),
                    new Entry(PlayerMenuPaths.Inspector.CollectionPanelBorderFrame, () => Palette.BorderHot),
                    new Entry(PlayerMenuPaths.Inspector.CollectionTitle, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.Inspector.CollectionTotal, () => Palette.Dim),
                    new Entry(PlayerMenuPaths.CollectionRow.Template + "/" + PlayerMenuPaths.CollectionRow.Label, () => Palette.Alpha(Palette.Body, 1f)),
                    new Entry(PlayerMenuPaths.CollectionRow.Template + "/" + PlayerMenuPaths.CollectionRow.Count, () => Palette.Dim),
                    new Entry(PlayerMenuPaths.CollectionRow.Template + "/" + PlayerMenuPaths.CollectionRow.CollectionBar, () => Palette.Alpha(Palette.Accent, 0.18f)),
                    new Entry(PlayerMenuPaths.CollectionRow.Template + "/" + PlayerMenuPaths.CollectionRow.CollectionFill, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.Inspector.AmmunitionPanel, () => Palette.BgInput),
                    new Entry(PlayerMenuPaths.Inspector.AmmunitionPanelBorderFrame, () => Palette.BorderHot),
                    new Entry(PlayerMenuPaths.Inspector.AmmunitionTitle, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.AmmoSummaryRow.Template + "/" + PlayerMenuPaths.AmmoSummaryRow.Bullet, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.AmmoSummaryRow.Template + "/" + PlayerMenuPaths.AmmoSummaryRow.Label, () => Palette.Alpha(Palette.Body, 1f)),
                    new Entry(PlayerMenuPaths.AmmoSummaryRow.Template + "/" + PlayerMenuPaths.AmmoSummaryRow.Amount, () => Palette.Dim),
                    new Entry(PlayerMenuPaths.Inspector.PurchaseBtn, () => Palette.BtnNormal),
                    new Entry(PlayerMenuPaths.Inspector.PurchaseBtnRoundedBorder, () => Palette.BorderHot),
                    new Entry(PlayerMenuPaths.Inspector.PurchaseBtnLabel, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.Inspector.KeyboardFocusRingRoundedBorder, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.Inspector.PurchaseNotice, () => Palette.Warning),
                };
            case PlayerMenuPaths.EmployeeFile.Address:
                return new[]
                {
                    new Entry(PlayerMenuPaths.EmployeeFile.PerformanceHeader, () => Palette.BgHeader),
                    new Entry(PlayerMenuPaths.EmployeeFile.BorderFrame, () => Palette.BorderHot),
                    new Entry(PlayerMenuPaths.EmployeeFile.PerformanceTitle, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.EmployeeFile.PerformanceRoundSummary, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.EmployeeFile.VScrollbar, () => Palette.ScrollTrack),
                    new Entry(PlayerMenuPaths.EmployeeFile.Handle, () => Palette.ScrollHandle),
                    new Entry(PlayerMenuPaths.RecordSection.Template, () => Palette.Alpha(Palette.Shade(Palette.Accent, 0.10f, 1f), 0.6f)),
                    new Entry(PlayerMenuPaths.RecordSection.Template + "/" + PlayerMenuPaths.RecordSection.Base, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.RecordSection.Template + "/" + PlayerMenuPaths.RecordSection.Side, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.RecordSection.Template + "/" + PlayerMenuPaths.RecordSection.Label, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.RecordSection.Template + "/" + PlayerMenuPaths.RecordSection.StatCount, () => Palette.Dim),
                    new Entry(PlayerMenuPaths.RecordSection.Template + "/" + PlayerMenuPaths.RecordSection.Underline, () => Palette.Alpha(Palette.Accent, 0.45f)),
                    new Entry(PlayerMenuPaths.RecordSection.Template + "/" + PlayerMenuPaths.RecordSection.RoundedBorder, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.PerformanceRow.Template, () => Palette.BgRow),
                    new Entry(PlayerMenuPaths.PerformanceRow.Template + "/" + PlayerMenuPaths.PerformanceRow.RecordRail, () => Palette.BorderHot),
                    new Entry(PlayerMenuPaths.PerformanceRow.Template + "/" + PlayerMenuPaths.PerformanceRow.IconPane, () => Palette.Shell),
                    new Entry(PlayerMenuPaths.PerformanceRow.Template + "/" + PlayerMenuPaths.PerformanceRow.Icon, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.PerformanceRow.Template + "/" + PlayerMenuPaths.PerformanceRow.IconMarker, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.PerformanceRow.Template + "/" + PlayerMenuPaths.PerformanceRow.Label, () => Palette.Alpha(Palette.Body, 1f)),
                    new Entry(PlayerMenuPaths.PerformanceRow.Template + "/" + PlayerMenuPaths.PerformanceRow.Context, () => Palette.Muted),
                    new Entry(PlayerMenuPaths.PerformanceRow.Template + "/" + PlayerMenuPaths.PerformanceRow.Value, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.PerformanceRow.Template + "/" + PlayerMenuPaths.PerformanceRow.Leader, () => Palette.Muted),
                };
            case PlayerMenuPaths.Popup.Address:
                return new[]
                {
                    new Entry(PlayerMenuPaths.Popup.Card, () => Palette.Alpha(Palette.BgHeader, 0.97f)),
                    new Entry(PlayerMenuPaths.Popup.BorderFrame, () => Palette.BorderHot),
                    new Entry(PlayerMenuPaths.Popup.AccentBar, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.Popup.Title, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.Popup.Body, () => Palette.Alpha(Palette.Body, 1f)),
                    new Entry(PlayerMenuPaths.Popup.OkBtn, () => Palette.BtnNormal),
                    new Entry(PlayerMenuPaths.Popup.OkBtnLabel, () => Palette.RowButtonText),
                    new Entry(PlayerMenuPaths.Popup.RoundedBorder, () => Palette.Gold),
                };
            case PlayerMenuPaths.Tooltip.Address:
                return new[]
                {
                    new Entry(PlayerMenuPaths.Tooltip.Root, () => Palette.Alpha(Palette.BgHeader, 0.97f)),
                    new Entry(PlayerMenuPaths.Tooltip.BorderFrame, () => Palette.BorderDim),
                    new Entry(PlayerMenuPaths.Tooltip.Title, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.Tooltip.Body, () => Palette.RowButtonText),
                };
            case PlayerMenuPaths.ThemePicker.Address:
                return new[]
                {
                    new Entry(PlayerMenuPaths.ThemePicker.ThemeDropdown, () => Palette.Alpha(Palette.BgHeader, 0.97f)),
                    new Entry(PlayerMenuPaths.ThemePicker.BorderFrame, () => Palette.Alpha(Palette.Accent, 0.55f)),
                    new Entry(PlayerMenuPaths.ThemePicker.ThemeCaption, () => Palette.Dim),
                    new Entry(PlayerMenuPaths.ThemeRow.Template, () => Palette.Alpha(Palette.BgInput, 0.90f)),
                    new Entry(PlayerMenuPaths.ThemeRow.Template + "/" + PlayerMenuPaths.ThemeRow.BorderFrame, () => Palette.BorderDim),
                    new Entry(PlayerMenuPaths.ThemeRow.Template + "/" + PlayerMenuPaths.ThemeRow.Swatch, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.ThemeRow.Template + "/" + PlayerMenuPaths.ThemeRow.Label, () => Palette.Accent),
                    new Entry(PlayerMenuPaths.ThemeRow.Template + "/" + PlayerMenuPaths.ThemeRow.ThemeCurrent, () => Palette.Gold),
                    new Entry(PlayerMenuPaths.ThemeRow.Template + "/" + PlayerMenuPaths.ThemeRow.RoundedBorder, () => Palette.Gold),
                };
            default:
                return Array.Empty<Entry>();
        }
    }
}
