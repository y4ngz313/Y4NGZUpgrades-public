using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Y4NGZUpgrades.Gui;

// The SUITS / COSMETICS / EMOTES sections of the player menu, bound onto the authored prefabs.
// Suits and cosmetics are pooled CosmeticCards in the CardGrid (cosmetics with three TreeTab filters
// above); emotes are pooled ListRows (and one GroupHeader per emote tier) in the shell's CosScroll
// content. Row and card geometry lives in the prefabs; this file writes names, texts, state colours,
// clicks and focus cells.
public partial class PurchaseMenu
{
    // Top edges of laid-out cards closer than this share one keyboard row.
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

        RestoreScroll(_cosScrollRect, previousScroll);
        _renderedCosCategory = _activeCosCategory;

        CommitFocusTargets();
        PlayerMenuFooterPage footerPage = _activeCosCategory == CosCatCosmetics
            ? PlayerMenuFooterPage.Cosmetics
            : _activeCosCategory == CosCatEmotes
                ? PlayerMenuFooterPage.Emotes
                : PlayerMenuFooterPage.Suits;
        SetFooterPage(footerPage, _cosScrollRect);
    }

    // Parks every pooled row and card of the previous render, forgets the suit cards' picture slots, and
    // destroys the per-show items: the cosmetic filter tabs and the emote tier headers. CardGrid is the
    // CosScroll content's only authored child; everything else there was put in by this file. Destroyed
    // items are deactivated first so this frame's layout pass already ignores them.
    private static void ClearPlayerLevelContent()
    {
        RectTransform content = _shell.CosScrollContent;
        _listRowPool.ReturnUnder(content);
        _cosmeticCardPool.ReturnAll();
        ClearSuitPictureSlots();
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

    // - Player level: suits section (cards, as cosmetics) -
    // One card per suit, in catalog order; a card shows the suit's picture once it is rendered.
    private static void BindSuitsSection()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var sor = StartOfRound.Instance;
        var unlockables = sor?.unlockablesList?.unlockables;
        var catalog = new List<SuitCatalogEntry>(unlockables?.Count ?? 0);
        if (unlockables != null)
        {
            for (int i = 0; i < unlockables.Count; i++)
            {
                var u = unlockables[i];
                catalog.Add(u == null
                    ? new SuitCatalogEntry(i, null, isSuit: false, hasMaterial: false,
                        alreadyUnlocked: false, hasBeenUnlockedByPlayer: false)
                    : new SuitCatalogEntry(i, u.unlockableName, isSuit: u.unlockableType == 0,
                        hasMaterial: u.suitMaterial != null, u.alreadyUnlocked, u.hasBeenUnlockedByPlayer));
            }
        }

        List<SuitCatalogEntry> suits = PlayerMenuCards.SuitCards(catalog);
        if (suits.Count == 0)
        {
            BindPlayerLevelNotice("NoSuits", "No suits found.", Palette.Dim);
            return;
        }

        var data  = PlayerLevelStore.Get();
        int price = ResolvePurchasePrice(Plugin.SuitPrice.Value);
        int bxp   = SafeCurrency();
        string priceText = FormatPurchasePrice(price);
        int currentSuitId = sor.localPlayerController != null ? sor.localPlayerController.currentSuitID : -1;

        _shell.CardGrid.gameObject.SetActive(true);
        var bound = new List<CosmeticCardView>(suits.Count);
        var focusKeys = new List<string>(suits.Count);
        for (int idx = 0; idx < suits.Count; idx++)
        {
            SuitCatalogEntry suit = suits[idx];
            int  unlockableId = suit.UnlockableId;
            bool equipped     = currentSuitId == unlockableId;
            bool owned        = equipped || ProgressionSuitRules.IsSuitOwned(
                suit.AlreadyUnlocked, suit.HasBeenUnlockedByPlayer, data.suits, suit.Name);
            bool pictureReady = TryGetSuitPicture(unlockableId, out RenderTexture picture);
            PlayerMenuCardFace face = PlayerMenuCards.Suit(
                suit.Name, owned, equipped, _selectedSuitId == unlockableId, owned || bxp >= price, priceText, pictureReady);

            CosmeticCardView card = BindPlayerMenuCard(in face, picture, () => SelectSuitForInspection(unlockableId));
            RegisterSuitPictureSlot(unlockableId, card);
            bound.Add(card);
            // The focus key stays on the raw suit name so it never changes with presentation.
            focusKeys.Add("suit:" + suit.Name);
        }

        RegisterCardGridFocus(bound, focusKeys);
        Plugin.ExtendedLogging($"[PMenu/Suits] {bound.Count} suit cards bound in {watch.Elapsed.TotalMilliseconds:0.0} ms");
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
        string priceText = FormatPurchasePrice(price);
        var bound = new List<CosmeticCardView>(cards.Count);
        var focusKeys = new List<string>(cards.Count);
        for (int i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            string capturedId = card.cosmeticId;
            string capturedLabel = card.label;
            string capturedType = card.typeLabel;
            PlayerMenuCardFace face = PlayerMenuCards.Cosmetic(card.cosmeticId, card.label, card.owned, card.equipped,
                card.selected, card.owned || bxp >= price, priceText, card.iconTex != null);
            bound.Add(BindPlayerMenuCard(in face, card.iconTex, () =>
            {
                SelectCosmeticForInspection(capturedId, capturedLabel, capturedType);
                MenuAudio.PlayClick();
                showPlayerLevel();
            }));
            focusKeys.Add("cosmetic:" + card.cosmeticId);
        }

        RegisterCardGridFocus(bound, focusKeys);
    }

    // Real grid cells from the laid-out cards: W/S changes card row, A/D moves along one row.
    private static void RegisterCardGridFocus(List<CosmeticCardView> cards, List<string> focusKeys)
    {
        LayoutRebuilder.ForceRebuildLayoutImmediate(_shell.CosScrollContent);
        var positions = new List<(float x, float y)>(cards.Count);
        for (int i = 0; i < cards.Count; i++)
        {
            RectTransform rt = cards[i].Rect;
            Vector3 local = rt.localPosition;
            var r = rt.rect;
            positions.Add((local.x + r.xMin, local.y + r.yMax));
        }

        (int row, int col)[] cells = MenuFocusGrid.Cells(positions, CosmeticCardRowTolerance);
        for (int i = 0; i < cards.Count; i++)
        {
            RegisterFocusTarget(focusKeys[i], cards[i].Rect, cards[i].RootButton,
                cells[i].row, cells[i].col, _cosScrollRect);
        }
    }

    // A card's name area is narrow, so a name word wider than it (a custom suit's RETROGOLDENFREDDY)
    // would break mid-word. TMP auto-sizing shrinks the name until its longest word fits, down to
    // CardNameMinScale of the prefab size; a longer word still breaks there, at a readable size. Set
    // once when the card is created, before any theme restyles it, so a theme's size writes stay the
    // theme's.
    private const float CardNameMinScale = 0.75f;

    private static CosmeticCardView NewCosmeticCard(Transform root)
    {
        var card = new CosmeticCardView(root);
        TextMeshProUGUI name = card.Name;
        name.fontSizeMax = name.fontSize;
        name.fontSizeMin = name.fontSize * CardNameMinScale;
        name.enableAutoSizing = true;
        return card;
    }

    // One painter for every CosmeticCard, cosmetic or suit: the face's texts, the stock plate, border and
    // status colours, the picture pane and the click.
    //   owned    - gold tinted plate, deeper when equipped; status Gold
    //   for-sale - the neutral input plate whether or not it is affordable;
    //              only the price turns Warning
    private static CosmeticCardView BindPlayerMenuCard(in PlayerMenuCardFace face, Texture picture, UnityAction onClick)
    {
        CosmeticCardView card = _cosmeticCardPool.Rent(_shell.CardGrid);
        card.Root.name = face.ObjectName;

        card.RootImage.color = face.Plate switch
        {
            PlayerMenuCardPlate.Equipped => Palette.Shade(Palette.Gold, 0.22f, 0.78f),
            PlayerMenuCardPlate.Owned    => Palette.Shade(Palette.Gold, 0.14f, 0.62f),
            _                            => Palette.Alpha(Palette.BgInput, face.Selected ? FillPlate : FillBand),
        };
        card.BorderFrame.color = face.BrightBorder
            ? Palette.Gold
            : Palette.Alpha(Palette.Accent, FillMuted);

        bool showPicture = face.Picture == PlayerMenuCardPicture.Picture;
        card.Icon.texture = showPicture ? picture : null;
        card.Icon.color = Color.white;
        card.Icon.gameObject.SetActive(showPicture);
        card.NoIcon.text = "NO ICON";
        card.NoIcon.gameObject.SetActive(face.Picture == PlayerMenuCardPicture.NoIconLabel);

        card.Name.text = face.Name;
        card.Name.color = Palette.Primary;
        card.Status.text = face.Status;
        card.Status.color = face.StatusTone switch
        {
            PlayerMenuCardTone.Gold => Palette.Gold,
            PlayerMenuCardTone.Sale => Palette.Sale,
            _                       => Palette.Warning,
        };

        Button button = card.RootButton;
        button.interactable = true;
        button.onClick.RemoveAllListeners();
        button.onClick.AddListener(onClick);

        // No hover tooltip: the card shows its own label and status, and a click opens the InspectorPanel.
        PlayerMenuHoverRelay relay = card.Root.GetComponent<PlayerMenuHoverRelay>();
        if (relay != null)
        {
            relay.Enter = null;
            relay.Exit = null;
        }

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

    // - Ownable row (emotes) -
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
