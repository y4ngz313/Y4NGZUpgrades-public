using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Y4NGZUpgrades.Gui;

// #1614: the SUITS / COSMETICS / EMOTES sections of the player menu, bound onto the authored prefabs.
// Suits and emotes are pooled ListRows (and one GroupHeader per emote tier) in the shell's CosScroll
// content; cosmetics are three TreeTab filters plus pooled CosmeticCards in the CardGrid. Row and card
// geometry lives in the prefabs; this file writes names, texts, state colours, clicks and focus cells.
public partial class PurchaseMenu
{
    // Top edges of laid-out cosmetic cards closer than this share one keyboard row.
    private const float CosmeticCardRowTolerance = 4f;

    private static readonly Func<Transform, GroupHeaderView> NewGroupHeaderView = t => new GroupHeaderView(t);

    // resetScroll: when true, snap content back to the top after rebuild.
    // Default false so in-page interactions (suit/cosmetic/emote clicks,
    // post-purchase rebuilds) preserve the user's scroll position. Only
    // tab/category/tier switches pass true.
    public static void showPlayerLevel(bool resetScroll = false)
    {
        if (_shell == null) return;

        float previousScroll = !resetScroll && _renderedCosCategory == _activeCosCategory
            ? ScrollPosition(_cosScrollRect) : 1f;
        _cosmeticState = CosmeticStateService.Capture();
        currentSelection = null;
        location = nameof(showPlayerLevel);
        _activeView = () => showPlayerLevel(resetScroll: false);
        ShowView(_playerLevelView);
        ClearFocusTargets();
        HideTooltip();

        // Selection/preview state intentionally persists across rebuilds.
        // The two-click purchase flow (click row to select, click again to
        // confirm) calls showPlayerLevel() to re-render with [SELECTED]
        // visuals - clearing _selectedEmoteForPurchase here would wipe that
        // state synchronously and break the second click. Selection IS reset
        // when the user changes category/tier (see rail handlers) and
        // when the menu is closed (MenuController.AnimateClose).
        ClearPlayerLevelContent();

        EnsureEmotesReflection();

        // The outer mode rail owns SUITS/COSMETICS/EMOTES. Snap the active
        // category back to a visible one if a provider disappears on a later
        // open (mod uninstall mid-session, etc.).
        var categories = new List<string> { CosCatSuits };
        if (GetCosmeticCollectionCount().total > 0) categories.Add(CosCatCosmetics);
        if (GetEmoteCollectionCount().total > 0) categories.Add(CosCatEmotes);
        if (!categories.Contains(_activeCosCategory)) _activeCosCategory = CosCatSuits;
        UpdateNavTabs(_playerLevelView);

        // Tier list is discovered lazily from TooManyEmotes - never hardcoded.
        if (_activeCosCategory == CosCatEmotes && _emotesAvailable)
            EnsureEmoteTiersDiscovered();

        if (_activeCosCategory == CosCatEmotes && _emotesAvailable)
            RenderEmoteInspector();
        else if (_activeCosCategory == CosCatCosmetics)
            RenderCosmeticInspector();
        else
            RenderSuitInspector();

        bool cosmetics = _activeCosCategory == CosCatCosmetics;
        _shell.CosmeticFilters.gameObject.SetActive(cosmetics);
        if (cosmetics) BindCosmeticFilters();

        if      (_activeCosCategory == CosCatSuits)     BindSuitsSection();
        else if (_activeCosCategory == CosCatCosmetics) BindCosmeticsSection();
        else if (_activeCosCategory == CosCatEmotes)    BindEmotesSection();

        // The view first, because the filter strip may just have toggled and resized the scroll; then the
        // content, so the scroll hint measures this category and not the previous category's layout.
        LayoutRebuilder.ForceRebuildLayoutImmediate(_shell.PlayerLevelView.rectTransform);
        LayoutRebuilder.ForceRebuildLayoutImmediate(_shell.CosScrollContent);
        SetFooterHint(HintDetails, _cosScrollRect);

        RestoreScroll(_cosScrollRect, previousScroll);
        _renderedCosCategory = _activeCosCategory;

        CommitFocusTargets();
    }

    // Parks every pooled row and card of the previous render and destroys the per-show items: the
    // cosmetic filter tabs and the emote tier headers. CardGrid is the CosScroll content's only
    // authored child; everything else there was put in by this file. Destroyed items are deactivated
    // first so this frame's layout pass already ignores them.
    private static void ClearPlayerLevelContent()
    {
        RectTransform content = _shell.CosScrollContent;
        _listRowPool.ReturnUnder(content);
        _cosmeticCardPool.ReturnAll();
        _shell.CardGrid.gameObject.SetActive(false);
        DestroyPlayerLevelChildren(_shell.CosmeticFilters, null);
        DestroyPlayerLevelChildren(content, _shell.CardGrid);
    }

    private static void DestroyPlayerLevelChildren(Transform parent, Transform keep)
    {
        for (int i = parent.childCount - 1; i >= 0; i--)
        {
            Transform child = parent.GetChild(i);
            if (child == keep) continue;
            child.gameObject.SetActive(false);
            Object.Destroy(child.gameObject);
        }
    }

    // - Player level: suits section (single column, full-width rows) -
    // Uppercase names, with the ownable row's fill style.
    private static void BindSuitsSection()
    {
        var sor = StartOfRound.Instance;
        var suits = new List<(int unlockableId, string name, bool isDefault)>();
        if (sor?.unlockablesList?.unlockables != null)
        {
            var list = sor.unlockablesList.unlockables;
            for (int i = 0; i < list.Count; i++)
            {
                var u = list[i];
                if (u == null) continue;
                if (u.unlockableType != 0)   continue;     // 0 = suit
                if (u.suitMaterial   == null) continue;
                string nm = !string.IsNullOrEmpty(u.unlockableName) ? u.unlockableName : ("Suit " + i);
                suits.Add((i, nm, u.alreadyUnlocked));
            }
        }

        if (suits.Count == 0)
        {
            BindPlayerLevelNotice("NoSuits", "No suits found.", Palette.Dim);
            return;
        }

        var data  = PlayerLevelStore.Get();
        int price = ResolvePurchasePrice(Plugin.SuitPrice.Value);
        int bxp   = SafeCurrency();

        for (int idx = 0; idx < suits.Count; idx++)
        {
            int    unlockableId = suits[idx].unlockableId;
            string suitName     = suits[idx].name;
            bool equipped = sor.localPlayerController != null && sor.localPlayerController.currentSuitID == unlockableId;
            bool   owned        = equipped || suits[idx].isDefault || data.suits.Contains(suitName, StringComparer.OrdinalIgnoreCase);
            string ownedRight   = equipped ? "[EQUIPPED]" : "[OWNED]";

            // The row shows the name uppercased; the focus key below stays on the
            // raw suit name so it never changes with presentation.
            ListRowView row = BindOwnableRow(
                "Suit_" + suitName, suitName.ToUpperInvariant(), ownedRight,
                price, owned, bxp,
                () => SelectSuitForInspection(unlockableId),
                selected: _selectedSuitId == unlockableId);
            RegisterFocusTarget("suit:" + suitName, row.Rect, row.RootButton, idx, 0, _cosScrollRect);
        }
    }

    // - Player level: cosmetics section (purchase + toggle) -
    private static void BindCosmeticsSection()
    {
        ResolveMCReflection();
        if (_mcInstancesField == null)
        {
            BindPlayerLevelNotice("NoCos", "MoreCompany not detected - cosmetics unavailable.", Palette.Dim);
            return;
        }

        var rawDict = _mcInstancesField.GetValue(null) as IDictionary;
        if (rawDict == null || rawDict.Count == 0)
        {
            BindPlayerLevelNotice("NoCos", "No cosmetics loaded.", Palette.Dim);
            return;
        }

        int price        = ResolvePurchasePrice(Plugin.CosmeticPrice.Value);
        int bxp          = SafeCurrency();
        var cards = new List<(string cosmeticId, string label, string typeLabel, Texture2D iconTex, bool owned, bool equipped, bool selected)>();
        foreach (DictionaryEntry entry in rawDict)
        {
            string cosmeticId = entry.Key as string;
            if (string.IsNullOrEmpty(cosmeticId) || entry.Value == null) continue;

            string typeStr = null;
            if (_mcCosmeticTypeField != null)
            {
                try
                {
                    var t = _mcCosmeticTypeField.GetValue(entry.Value);
                    if (t != null) typeStr = t.ToString();
                }
                catch { }
            }

            // MoreCompany CosmeticInstance.icon: the card thumbnail.
            Texture2D iconTex = null;
            if (_mcIconField != null)
            {
                try { iconTex = _mcIconField.GetValue(entry.Value) as Texture2D; }
                catch { }
            }

            bool   owned      = _cosmeticState.IsOwned(cosmeticId);
            bool   equipped   = _cosmeticState.IsEquipped(cosmeticId);
            if (_cosmeticFilter == "OWNED" && !owned || _cosmeticFilter == "EQUIPPED" && !equipped) continue;
            string prettyId   = GetCosmeticDisplayName(cosmeticId, entry.Value, iconTex, typeStr, out bool fromTypeFallback);
            string prettyType = HumanizeCosmeticType(typeStr);
            string label      = !string.IsNullOrEmpty(prettyType)
                && !fromTypeFallback
                && !string.Equals(prettyId, prettyType, StringComparison.OrdinalIgnoreCase)
                    ? $"{prettyId}  [{prettyType}]"
                    : prettyId;
            bool selected = string.Equals(_selectedCosmeticForPurchase, cosmeticId, StringComparison.OrdinalIgnoreCase);
            if (selected)
                SelectCosmeticForInspection(cosmeticId, label, prettyType);
            cards.Add((cosmeticId, label, prettyType, iconTex, owned, equipped, selected));
        }

        cards = cards.OrderBy(x => x.label, StringComparer.OrdinalIgnoreCase).ToList();
        if (cards.Count == 0)
        {
            BindPlayerLevelNotice("NoMatchingCosmetics", "No cosmetics in this filter.", Palette.Body);
            return;
        }

        _shell.CardGrid.gameObject.SetActive(true);
        var bound = new List<CosmeticCardView>(cards.Count);
        for (int i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            bound.Add(BindCosmeticCard(card.cosmeticId, card.label, card.typeLabel,
                card.iconTex, price, card.owned, card.equipped, card.selected, bxp));
        }

        // Real grid cells from the laid-out cards: W/S changes card row, A/D moves along one row.
        LayoutRebuilder.ForceRebuildLayoutImmediate(_shell.CosScrollContent);
        var positions = new List<(float x, float y)>(bound.Count);
        for (int i = 0; i < bound.Count; i++)
        {
            RectTransform rt = bound[i].Rect;
            Vector3 local = rt.localPosition;
            var r = rt.rect;
            positions.Add((local.x + r.xMin, local.y + r.yMax));
        }

        (int row, int col)[] cells = MenuFocusGrid.Cells(positions, CosmeticCardRowTolerance);
        for (int i = 0; i < bound.Count; i++)
        {
            RegisterFocusTarget("cosmetic:" + cards[i].cosmeticId, bound[i].Rect, bound[i].RootButton,
                cells[i].row, cells[i].col, _cosScrollRect);
        }
    }

    private static CosmeticCardView BindCosmeticCard(
        string cosmeticId,
        string label,
        string typeLabel,
        Texture2D iconTex,
        int price,
        bool owned,
        bool equipped,
        bool selected,
        int bxp)
    {
        CosmeticCardView card = _cosmeticCardPool.Rent(_shell.CardGrid);
        card.Root.name = "CosCard_" + cosmeticId;

        bool canAfford = owned || bxp >= price;
        Color normalCol;
        Color labelColor;
        Color statusColor;
        string statusText;

        // Only the price speaks to affordability. A whole grid tinted Warning at zero
        // tokens read as a wall of errors, so unowned cards keep the neutral plate.
        if (owned)
        {
            float tint = equipped ? 0.22f : 0.14f;
            float alpha = equipped ? 0.78f : 0.62f;
            normalCol = Palette.Shade(Palette.Gold, tint, alpha);
            labelColor = Palette.Primary;
            statusColor = Palette.Gold;
            statusText = equipped ? "EQUIPPED" : "OWNED";
        }
        else
        {
            normalCol = Palette.Alpha(Palette.BgInput, selected ? FillPlate : FillBand);
            labelColor = Palette.Primary;
            statusColor = canAfford ? Palette.Sale : Palette.Warning;
            statusText = FormatPurchasePrice(price);
        }

        card.RootImage.color = normalCol;
        card.BorderFrame.color = equipped || selected
            ? Palette.Gold
            : Palette.Alpha(Palette.Accent, FillMuted);

        bool hasIcon = iconTex != null;
        card.Icon.texture = iconTex;
        card.Icon.color = Color.white;
        card.Icon.gameObject.SetActive(hasIcon);
        card.NoIcon.text = "NO ICON";
        card.NoIcon.gameObject.SetActive(!hasIcon);

        card.Name.text = label;
        card.Name.color = labelColor;
        card.Status.text = statusText;
        card.Status.color = statusColor;

        string capturedId = cosmeticId;
        string capturedLabel = label;
        string capturedType = typeLabel;
        Button button = card.RootButton;
        button.interactable = true;
        button.onClick.RemoveAllListeners();
        button.onClick.AddListener(() =>
        {
            SelectCosmeticForInspection(capturedId, capturedLabel, capturedType);

            MenuAudio.PlayClick();
            showPlayerLevel();
        });

        // Hover caption: the full name and one status line.
        string tooltipStatus = owned ? statusText : "COST " + statusText;
        RectTransform anchor = card.Rect;
        PlayerMenuHoverRelay relay = card.Root.GetComponent<PlayerMenuHoverRelay>();
        if (relay == null) relay = card.Root.AddComponent<PlayerMenuHoverRelay>();
        relay.Enter = () => ShowTooltip(anchor, capturedLabel, tooltipStatus);
        relay.Exit = HideTooltip;

        return card;
    }

    /// <summary>One emote rarity caption; a toggle that expands or collapses its rows.</summary>
    private static GroupHeaderView BindEmoteTierHeader(int rarity, string tierName, int itemCount, bool expanded)
    {
        Color tierColor = GetTierColorForRarity(rarity);
        Color bg = expanded
            ? new Color(Palette.BgHeader.r, Palette.BgHeader.g, Palette.BgHeader.b, 0.88f)
            : new Color(Palette.BgRow.r, Palette.BgRow.g, Palette.BgRow.b, 0.68f);

        GroupHeaderView header = PlayerMenuBinder.Instantiate(
            PlayerMenuPaths.GroupHeader.Address, _shell.CosScrollContent, NewGroupHeaderView);
        header.Root.name = "EmoteTier_" + tierName;
        header.RootImage.color = bg;
        header.TierAccent.color = new Color(tierColor.r, tierColor.g, tierColor.b, expanded ? 0.86f : 0.52f);

        string marker = expanded ? "[-]" : "[+]";
        header.TierLabel.text = marker + "  " + tierName.ToUpperInvariant();
        header.TierLabel.color = tierColor;
        header.TierCount.text = itemCount + " FILES";

        header.RootButton.onClick.AddListener(() =>
        {
            MenuAudio.PlayClick();
            if (expanded)
                _expandedEmoteTiers.Remove(rarity);
            else
                _expandedEmoteTiers.Add(rarity);
            _activeEmoteTier = rarity;
            showPlayerLevel(resetScroll: false);
        });

        return header;
    }

    // - Player level: emotes section (TooManyEmotes, optional) -
    // Bridges Tokens to TooManyEmotes' built-in UnlockEmoteLocal.
    // Tiers render as closed accordions by default; opening a tier lists
    // its emote rows directly below the tier header in the same panel.
    private static void BindEmotesSection()
    {
        if (!_emotesAvailable) return;
        EnsureEmoteTiersDiscovered();
        var allEmotes = GetAllPurchasableEmotes();
        if (allEmotes == null) return;

        if (allEmotes.Count == 0)
        {
            BindPlayerLevelNotice("NoEmotes", "No emotes available.", Palette.Dim);
            return;
        }

        int bxp   = SafeCurrency();
        // One flat keyboard column: tier headers and the rows they reveal share
        // it, so W/S walks the accordion exactly as it reads.
        int focusRow = 0;

        var tierOrder = _discoveredTiers != null && _discoveredTiers.Count > 0
            ? _discoveredTiers
            : allEmotes.Select(e => (e.rarity, e.rarityName)).Distinct().OrderBy(e => e.rarity).ToList();

        for (int t = 0; t < tierOrder.Count; t++)
        {
            var tier = tierOrder[t];
            var tierEmotes = allEmotes
                .Where(e => e.rarity == tier.rarity)
                .OrderBy(e => Humanize(e.displayName), StringComparer.OrdinalIgnoreCase)
                .ToList();
            bool expanded = _expandedEmoteTiers.Contains(tier.rarity);

            GroupHeaderView header = BindEmoteTierHeader(tier.rarity, tier.Item2, tierEmotes.Count, expanded);
            RegisterFocusTarget("emoteTier:" + tier.rarity, header.Rect, header.RootButton, focusRow, 0, _cosScrollRect);
            focusRow++;

            if (!expanded) continue;

            for (int idx = 0; idx < tierEmotes.Count; idx++)
            {
                object emoteObj = tierEmotes[idx].obj;
                string label    = Humanize(tierEmotes[idx].displayName);
                string nodeName = tierEmotes[idx].emoteName;
                int    price    = GetEmotePriceForRarity(tierEmotes[idx].rarity);
                Color  tierCol  = tierEmotes[idx].rarityColor;
                bool   owned    = TmeIsEmoteUnlocked(emoteObj);
                bool   selected = _selectedEmoteForPurchase != null
                                  && ReferenceEquals(_selectedEmoteForPurchase, emoteObj);
                string ownedRight = "[OWNED]";

                ListRowView row = BindOwnableRow(
                    "Emote_" + nodeName, label, ownedRight,
                    price, owned, bxp,
                    () =>
                    {
                        MenuAudio.PlayClick();
                        _selectedEmoteForPurchase = emoteObj;
                        _previewingEmote          = emoteObj;
                        _activeEmoteTier          = tier.rarity;
                        PlayEmotePreview(emoteObj);
                        showPlayerLevel();
                    },
                    selected: selected);

                if (!owned)
                    row.Name.color = tierCol;

                RegisterFocusTarget("emote:" + nodeName, row.Rect, row.RootButton, focusRow, 0, _cosScrollRect);
                focusRow++;
            }
        }
    }

    // - Ownable row (suits, emotes) -
    // Name on the left, status badge on the right, plate tint by owned state:
    //   owned    - gold tinted, partial alpha
    //   for-sale - the neutral input plate whether or not it is affordable;
    //              only the price badge turns Warning
    // selected marks the row with the left-hand selector rail and a deeper depth line.
    private static ListRowView BindOwnableRow(
        string name, string nameLabel, string ownedRight,
        int price, bool owned, int bxp,
        UnityAction onClick, bool selected)
    {
        ListRowView row = RentPlayerLevelRow(name);

        bool canAfford = owned || bxp >= price;
        Color normalCol, textColor, rightColor;
        string rightStr;

        if (owned)
        {
            normalCol  = Palette.Shade(Palette.Gold, 0.14f, 0.66f);
            textColor  = Palette.Primary;
            rightColor = Palette.Gold;
            rightStr   = ownedRight;
        }
        else
        {
            normalCol  = Palette.Alpha(Palette.BgInput, FillBand);
            textColor  = Palette.Primary;
            rightColor = canAfford ? Palette.Sale : Palette.Warning;
            rightStr   = FormatPurchasePrice(price);
        }

        row.RootImage.color = normalCol;
        row.RowDepth.color = new Color(0f, 0f, 0f, selected ? 0.48f : 0.24f);
        row.RowSelectedRail.gameObject.SetActive(selected);
        if (selected) row.RowSelectedRail.color = Palette.Alpha(Palette.Accent, FillPlate);

        row.Name.text = nameLabel;
        row.Name.color = textColor;
        row.Right.gameObject.SetActive(true);
        row.Right.text = rightStr;
        row.Right.color = rightColor;

        row.RootButton.interactable = true;
        row.RootButton.onClick.AddListener(onClick);
        return row;
    }

    // An empty-section line (no suits, no cosmetics, no emotes) on an inert, plate-less row.
    private static void BindPlayerLevelNotice(string name, string message, Color color)
    {
        ListRowView row = RentPlayerLevelRow(name);
        row.RootImage.color = Palette.Transparent;
        row.RowDepth.color = Palette.Transparent;
        row.RowSelectedRail.gameObject.SetActive(false);
        row.Name.text = message;
        row.Name.color = color;
        row.Right.gameObject.SetActive(false);
        row.RootButton.interactable = false;
    }

    // Rents a ListRow into the CosScroll content and clears what another section may have left on it
    // (the pool is shared with the Augments rows).
    private static ListRowView RentPlayerLevelRow(string name)
    {
        ListRowView row = _listRowPool.Rent(_shell.CosScrollContent);
        row.Root.name = name;
        row.RowSelectedFill.gameObject.SetActive(false);
        row.RowSelectedOutline.gameObject.SetActive(false);
        row.ProgressPips.SetActive(false);
        row.SendBtn.gameObject.SetActive(false);
        row.RootButton.onClick.RemoveAllListeners();
        return row;
    }
}
