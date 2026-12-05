using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Gui;

// #1614: the right inspector is the authored InspectorPanel (_inspector, one per open menu, bound by the
// shell). Every renderer starts from ResetInspector, which hides each optional node and clears its text,
// then switches on and writes only what it shows. Static plate and label colours come from PlayerMenuTint;
// the code writes the state colours, computed as they were before the prefab.
public partial class PurchaseMenu
{
    private static TemplateList<LevelRowView> _levelRowList;
    private static InspectorView _levelRowListOwner;
    private static TemplateList<RequiresRowView> _requiresRowList;
    private static InspectorView _requiresRowListOwner;

    // Called from ReleaseViews (menu close, theme-rebuild teardown).
    private static void ReleaseInspectorViews()
    {
        _levelRowList = null;
        _levelRowListOwner = null;
        _requiresRowList = null;
        _requiresRowListOwner = null;
    }

    // - Shared inspector helpers (also used by the Employee File and Appearance inspectors) -

    /// <summary>
    /// Hides every optional inspector node and clears its text before a renderer fills the panel.
    /// The upgrade description keeps its scroll position for a re-render of the same upgrade
    /// (showUpgradeGui restores it); showing any other inspector forgets it.
    /// </summary>
    private static void ResetInspector()
    {
        ClearInspectorFocusTargets();
        MarkHudSurfaceDirty();
        InspectorView inspector = _inspector;
        if (inspector == null) return;

        ScrollRect descScroll = inspector.DescScroll;
        if (descScroll.gameObject.activeSelf) _detailScrollPosition = ScrollPosition(descScroll);
        else { _detailScrollOwner = null; _detailScrollPosition = 1f; }

        HideInspectorNode(inspector.PlayerPreview.gameObject);
        inspector.Name.text = string.Empty;
        HideInspectorNode(inspector.NameHdr.gameObject);
        HideInspectorLabel(inspector.RankStatus);
        inspector.MetricLine.text = string.Empty;
        HideInspectorNode(inspector.StatusBand.gameObject);
        HideInspectorLabel(inspector.InspectorMessage);

        HideInspectorLabel(inspector.SummaryHeader);
        HideInspectorLabel(inspector.Summary);
        HideInspectorNode(inspector.RequiresBlock.gameObject);
        HideInspectorLabel(inspector.Stats);
        HideInspectorLabel(inspector.AbilityStatus);
        HideInspectorLabel(inspector.AbilityControls);
        HideInspectorLabel(inspector.Desc);
        HideInspectorLabel(inspector.Lore);
        HideInspectorLabel(inspector.DescriptionFootnote);
        HideInspectorLabel(inspector.LevelsHeader);
        HideInspectorNode(inspector.LevelRows.gameObject);
        HideInspectorNode(descScroll.gameObject);
        HideInspectorNode(inspector.EmployeeFileScroll.gameObject);

        Button action = inspector.PurchaseBtn;
        action.onClick.RemoveAllListeners();
        inspector.PurchaseBtnLabel.text = string.Empty;
        HideInspectorNode(action.gameObject);
        HideInspectorLabel(inspector.PurchaseNotice);
        inspector.PurchaseBtnRoundedBorder.color = Palette.BorderHot;
    }

    /// <summary>
    /// The employee feed on top of every inspector: the preview render texture when the rig has a
    /// model, otherwise the offline caption. Dragging the surface turns the model.
    /// </summary>
    private static void BindPlayerPreview()
    {
        InspectorView inspector = _inspector;
        if (inspector == null) return;
        inspector.PlayerPreview.gameObject.SetActive(true);

        GameObject surface = inspector.PreviewSurface.gameObject;
        if (surface.GetComponent<PlayerPreviewDragHandler>() == null)
            surface.AddComponent<PlayerPreviewDragHandler>();

        Texture previewTexture = TryGetEmployeePreviewTexture();
        RawImage feed = inspector.PlayerPreviewTexture;
        feed.texture = previewTexture;
        TextMeshProUGUI offline = inspector.PreviewOffline;
        if (previewTexture != null)
        {
            inspector.PlayerPreviewTextureFitter.aspectRatio = previewTexture.width > 0 && previewTexture.height > 0
                ? (float)previewTexture.width / previewTexture.height
                : 1f;
            HideInspectorNode(offline.gameObject);
            feed.gameObject.SetActive(true);
        }
        else
        {
            HideInspectorNode(feed.gameObject);
            ShowInspectorLabel(offline, "EMPLOYEE FEED OFFLINE");
        }
    }

    /// <summary>
    /// The selected item's name, the same way in every inspector: uppercase on the header plate behind
    /// the accent marker. It carries no state colour; affordability lives in the COST metric and the button.
    /// </summary>
    private static void SetInspectorName(string name)
    {
        InspectorView inspector = _inspector;
        if (inspector == null) return;
        inspector.NameHdr.gameObject.SetActive(true);
        inspector.Name.text = (name ?? string.Empty).ToUpperInvariant();
    }

    /// <summary>Shows the status band under its kind's name (<c>EmoteStatusBand</c> etc.) with an empty metric line.</summary>
    private static void BeginInspectorMetrics(string statusBandName)
    {
        InspectorView inspector = _inspector;
        if (inspector == null) return;
        GameObject band = inspector.StatusBand.gameObject;
        band.name = statusBandName;
        band.SetActive(true);
        inspector.MetricLine.text = string.Empty;
    }

    /// <summary>
    /// Appends one metric to the band's single line: the name in Accent, then the value in its state
    /// colour, two spaces between metrics (Amendment 11). STATUS passes <paramref name="showLabel"/> false
    /// and shows only its value; COST passes the bare number (<see cref="FormatInspectorCost"/>).
    /// </summary>
    private static void AddInspectorMetric(string label, string value, Color valueColor, bool showLabel = true)
    {
        InspectorView inspector = _inspector;
        if (inspector == null) return;
        string metric = "<color=#" + ColorUtility.ToHtmlStringRGBA(valueColor) + ">"
            + (value ?? string.Empty).ToUpperInvariant() + "</color>";
        if (showLabel)
            metric = "<color=#" + ColorUtility.ToHtmlStringRGBA(Palette.Accent) + ">"
                + (label ?? string.Empty).ToUpperInvariant() + "</color> " + metric;
        TextMeshProUGUI line = inspector.MetricLine;
        line.text = string.IsNullOrEmpty(line.text) ? metric : line.text + "  " + metric;
    }

    /// <summary>The COST metric's value: the bare amount, or FREE.</summary>
    private static string FormatInspectorCost(int price)
    {
        return price <= 0 ? "FREE" : price.ToString();
    }

    /// <summary>The inspector's message line under the status band, named after its kind (<c>EmoteInspectorMessage</c> etc.).</summary>
    private static void SetInspectorMessage(string objectName, string text, Color color)
    {
        InspectorView inspector = _inspector;
        if (inspector == null) return;
        TextMeshProUGUI message = inspector.InspectorMessage;
        message.gameObject.name = objectName;
        message.color = color;
        ShowInspectorLabel(message, text);
    }

    /// <summary>
    /// The inspector's one action button, named after its kind (<c>PurchaseBtn</c>, <c>PlannedPurchaseBtn</c>,
    /// <c>SuitAction</c>, <c>EmotePurchaseBtn</c>, <c>CosmeticPurchaseBtn</c>). The plate colour goes on the
    /// button Image: the authored ColorTint shows it exactly at rest and lifts it on hover. A null
    /// <paramref name="focusId"/> leaves the button out of the keyboard focus list.
    /// </summary>
    private static Button BindInspectorAction(string objectName, string label, Color labelColor, Color plateColor,
        bool interactable, string focusId, UnityAction onClick)
    {
        InspectorView inspector = _inspector;
        if (inspector == null) return null;
        Button button = inspector.PurchaseBtn;
        GameObject go = button.gameObject;
        go.name = objectName;
        go.SetActive(true);
        inspector.PurchaseBtnImage.color = plateColor;
        TextMeshProUGUI text = inspector.PurchaseBtnLabel;
        text.text = label ?? string.Empty;
        text.color = labelColor;
        text.fontStyle = FontStyles.Normal;
        SetPurchaseButtonInteractable(button, text, interactable);
        button.onClick.RemoveAllListeners();
        if (onClick != null) button.onClick.AddListener(onClick);
        if (!string.IsNullOrEmpty(focusId)) RegisterInspectorAction(button, focusId);
        return button;
    }

    /// <summary>
    /// Sets an inspector action button's interactable state. A refused button keeps its resting
    /// plate - the authored disabled tint would otherwise grey it to a ghost over the ship - and a
    /// bold label, so the reason it gives stays legible.
    /// </summary>
    private static void SetPurchaseButtonInteractable(Button button, TMP_Text label, bool interactable)
    {
        if (button == null) return;
        button.interactable = interactable;
        if (interactable) return;

        ColorBlock colors = button.colors;
        colors.disabledColor = colors.normalColor;
        button.colors = colors;
        if (label != null) label.fontStyle = FontStyles.Bold;
    }

    private static void ShowInspectorLabel(TextMeshProUGUI label, string text)
    {
        label.text = text ?? string.Empty;
        if (!label.gameObject.activeSelf) label.gameObject.SetActive(true);
    }

    private static void HideInspectorLabel(TextMeshProUGUI label)
    {
        label.text = string.Empty;
        HideInspectorNode(label.gameObject);
    }

    private static void HideInspectorNode(GameObject node)
    {
        if (node.activeSelf) node.SetActive(false);
    }

    // - Inspector renderers -

    private static void RenderInspectorPlaceholder(string title, string message)
    {
        if (_detailView == null) return;

        ResetInspector();
        BindPlayerPreview();
        SetInspectorMessage("InspectorMessage", message, Palette.Body);
    }

    private static void RenderSkillTreeClassOverview(Y4NGZSkillTreeDefinition tree)
    {
        if (_detailView == null) return;

        ResetInspector();
        BindPlayerPreview();

        string displayName = tree != null && !string.IsNullOrWhiteSpace(tree.DisplayName)
            ? tree.DisplayName
            : "Perks";

        SetInspectorName(displayName);
    }

    private static void RenderPlannedSkillTreeNode(Y4NGZSkillTreeNodeDefinition node)
    {
        if (_detailView == null || node == null)
            return;

        ResetInspector();
        BindPlayerPreview();

        Color accent = Palette.Accent;
        SkillTreeLockState lockState = GetSkillTreeLockState(node, 0);
        bool locked = lockState.GateLocked || lockState.PrerequisiteLocked;
        SetInspectorName(node.DisplayName);

        BeginInspectorMetrics("PlannedStatusBand");
        AddInspectorMetric("TREE",
            node.Tree.ToString(),
            accent);
        AddInspectorMetric("STATUS",
            locked ? "LOCKED" : "PLANNED",
            locked ? Palette.Locked : Palette.Dim,
            showLabel: false);

        string body = GetPlannedSkillTreeNodeSummary(node);
        SetInspectorMessage("PlannedInspectorMessage", body, Palette.Body);

        string label = locked
            ? DescribeSkillTreeLock(node, lockState)
            : "- PLANNED -";
        BindInspectorAction("PlannedPurchaseBtn", label,
            locked ? Palette.Locked : Palette.Dim,
            PurchaseButtonBg(false),
            false, null, null);
    }

    private static void RenderEmoteInspector()
    {
        if (_detailView == null) return;

        ResetInspector();
        BindPlayerPreview();

        object selObj = _selectedEmoteForPurchase;
        bool hasSelection = selObj != null;
        bool owned = false;
        int price = 0;
        bool priceResolved = false;
        string selectedName = hasSelection ? "SELECTED EMOTE" : "SELECT EMOTE";
        string tierName = "";
        Color titleColor = hasSelection ? Palette.Primary : Palette.Dim;

        if (hasSelection)
        {
            try { owned = TmeIsEmoteUnlocked(selObj); } catch { owned = false; }

            var allForPrice = GetAllPurchasableEmotes();
            if (allForPrice != null)
            {
                foreach (var e in allForPrice)
                {
                    if (!ReferenceEquals(e.obj, selObj)) continue;
                    selectedName = Humanize(e.displayName);
                    tierName = e.rarityName;
                    price = GetEmotePriceForRarity(e.rarity);
                    priceResolved = true;
                    titleColor = e.rarityColor;
                    break;
                }
            }
        }

        SetInspectorName(selectedName);

        int curBxp = SafeCurrency();
        bool canAfford = hasSelection && !owned && priceResolved && curBxp >= price;
        BeginInspectorMetrics("EmoteStatusBand");
        AddInspectorMetric("TIER",
            hasSelection && !string.IsNullOrEmpty(tierName) ? tierName : "NONE",
            titleColor);
        AddInspectorMetric("STATUS",
            !hasSelection ? "WAITING" : owned ? "OWNED" : "LOCKED",
            owned ? Palette.Gold : hasSelection ? Palette.Body : Palette.Dim,
            showLabel: false);
        AddInspectorMetric("COST",
            hasSelection && !owned && priceResolved
                ? FormatInspectorCost(price)
                : owned ? "COMPLETE" : "--",
            canAfford || owned ? Palette.Gold : Palette.Warning);

        string bodyText;
        if (!hasSelection)
            bodyText = "Select an emote from the list to preview it here.";
        else if (owned)
            bodyText = "Owned. Selecting or equipping emotes will use this employee render.";
        else if (!priceResolved)
            bodyText = "The selected emote is no longer available from its provider.";
        else if (canAfford)
            bodyText = $"{tierName.ToUpperInvariant()} FILE READY\nCost: {FormatPurchasePrice(price)}";
        else
            bodyText = $"{tierName.ToUpperInvariant()} FILE LOCKED\nCost: {FormatPurchasePrice(price)}\nAvailable: {FormatMarks(curBxp)}";

        SetInspectorMessage("EmoteInspectorMessage", bodyText, Palette.Body);

        string buttonLabel;
        Color buttonBg, buttonText;
        if (!hasSelection)
        {
            buttonLabel = "SELECT EMOTE";
            buttonBg = PurchaseButtonBg(false);
            buttonText = Palette.Dim;
        }
        else if (owned)
        {
            buttonLabel = "- OWNED -";
            buttonBg = PurchaseButtonBg(false);
            buttonText = Palette.Gold;
        }
        else if (!priceResolved)
        {
            buttonLabel = "PRICE UNAVAILABLE";
            buttonBg = PurchaseButtonBg(false);
            buttonText = Palette.Dim;
        }
        else
        {
            buttonLabel = $"PURCHASE  {FormatPurchasePrice(price)}";
            buttonBg = PurchaseButtonBg(canAfford);
            buttonText = canAfford ? Palette.Accent : Palette.Warning;
        }

        BindInspectorAction("EmotePurchaseBtn", buttonLabel, buttonText, buttonBg, canAfford, "emote", () =>
        {
            if (!canAfford) { MenuAudio.PlayDeny(); return; }
            PurchaseSelectedEmote();
        });
    }

    private static void RenderCosmeticInspector()
    {
        if (_detailView == null) return;

        ResetInspector();
        BindPlayerPreview();

        string selectedId = _selectedCosmeticForPurchase;
        bool hasSelection = !string.IsNullOrEmpty(selectedId);
        var data = PlayerLevelStore.Get();
        int price = ResolvePurchasePrice(Plugin.CosmeticPrice.Value);
        int curTokens = SafeCurrency();
        _cosmeticState ??= CosmeticStateService.Capture();
        bool owned = hasSelection && _cosmeticState.IsOwned(selectedId);
        bool equipped = hasSelection && _cosmeticState.IsEquipped(selectedId);
        bool canAfford = hasSelection && !owned && curTokens >= price;

        string selectedName = hasSelection
            ? (!string.IsNullOrEmpty(_selectedCosmeticLabel) ? _selectedCosmeticLabel : Humanize(selectedId))
            : "SELECT COSMETIC";
        string typeName = hasSelection && !string.IsNullOrEmpty(_selectedCosmeticTypeLabel)
            ? _selectedCosmeticTypeLabel
            : "COSMETIC";

        SetInspectorName(selectedName);

        BeginInspectorMetrics("CosmeticStatusBand");
        AddInspectorMetric("TYPE",
            hasSelection ? typeName : "NONE",
            hasSelection ? Palette.Body : Palette.Dim);
        AddInspectorMetric("STATUS",
            !hasSelection ? "WAITING" : equipped ? "EQUIPPED" : owned ? "OWNED" : "LOCKED",
            equipped || owned ? Palette.Gold : hasSelection ? Palette.Body : Palette.Dim,
            showLabel: false);
        AddInspectorMetric("COST",
            hasSelection && !owned ? FormatInspectorCost(price) : owned ? "COMPLETE" : "--",
            canAfford || owned ? Palette.Gold : Palette.Warning);

        string bodyText;
        if (!hasSelection)
            bodyText = "Select a cosmetic file from the grid.";
        else if (equipped)
            bodyText = "Currently equipped.";
        else if (owned)
            bodyText = "Unlocked in this save.";
        else if (canAfford)
            bodyText = $"COSMETIC FILE READY\nCost: {FormatPurchasePrice(price)}";
        else
            bodyText = $"COSMETIC FILE LOCKED\nCost: {FormatPurchasePrice(price)}\nAvailable: {FormatMarks(curTokens)}";

        SetInspectorMessage("CosmeticInspectorMessage", bodyText, Palette.Body);

        string buttonLabel;
        Color buttonBg, buttonText;
        if (!hasSelection)
        {
            buttonLabel = "SELECT COSMETIC";
            buttonBg = PurchaseButtonBg(false);
            buttonText = Palette.Dim;
        }
        else if (owned)
        {
            buttonLabel = equipped ? "UNEQUIP" : "EQUIP";
            buttonBg = PurchaseButtonBg(true);
            buttonText = Palette.Gold;
        }
        else
        {
            buttonLabel = $"PURCHASE  {FormatPurchasePrice(price)}";
            buttonBg = PurchaseButtonBg(canAfford);
            buttonText = canAfford ? Palette.Accent : Palette.Warning;
        }

        string selectedScope = _cosmeticState.ScopeKey;
        BindInspectorAction("CosmeticPurchaseBtn", buttonLabel, buttonText, buttonBg,
            hasSelection && (equipped || _cosmeticState.Ready) && (owned || canAfford),
            "cosmetic", () =>
        {
            var live = CosmeticStateService.Capture();
            if (!string.Equals(live.ScopeKey, selectedScope, StringComparison.Ordinal) ||
                live.IsEquipped(selectedId) != equipped || live.IsOwned(selectedId) != owned)
            { MenuAudio.PlayDeny(); showPlayerLevel(); return; }
            if (equipped || owned)
            {
                ToggleMoreCompanyCosmeticSelection(selectedId);
                MenuAudio.PlayClick();
                RefreshPlayerLevelAfterCosmeticChange();
            }
            else PurchaseSelectedCosmetic(selectedId, selectedScope, price);
        });
    }

    /// <summary>
    /// The one line under the upgrade name: <c>RANK n / m   GENERAL</c> for a GENERAL node, else <c>RANK n / m</c>.
    /// </summary>
    private static void BindUpgradeRankStatus(int currentLevel, int maxLevel, Y4NGZSkillTreeNodeDefinition skillNode)
    {
        InspectorView inspector = _inspector;
        if (inspector == null) return;

        ShowInspectorLabel(inspector.RankStatus,
            InspectorRequirements.StatusLine(InspectorKindOf(skillNode), currentLevel, maxLevel));
    }

    // Which page a node's side panel belongs to: a flat-catalog node is the UPGRADES page, a General-tree
    // node is GENERAL, everything else sits in a class tree.
    private static InspectorNodeKind InspectorKindOf(Y4NGZSkillTreeNodeDefinition skillNode)
    {
        if (skillNode == null || skillNode.FlatCatalog) return InspectorNodeKind.Upgrades;
        return skillNode.Tree == UpgradeTree.General ? InspectorNodeKind.General : InspectorNodeKind.ClassTree;
    }

    // - Detail / purchase panel -
    public static void showUpgradeGui(Y4NGZUpgradeNode currentUpgrade)
    {
        Y4NGZSkillTreeNodeDefinition skillNode = currentUpgrade != null
            ? Y4NGZUpgradeManager.GetSkillTreeNode(currentUpgrade.Id)
            : null;
        showUpgradeGui(currentUpgrade, skillNode);
    }

    private static void showUpgradeGui(
        Y4NGZUpgradeNode currentUpgrade,
        Y4NGZSkillTreeNodeDefinition skillNode)
    {
        if (currentUpgrade == null)
        {
            currentSelection = null;
            RenderInspectorPlaceholder("EMPLOYEE PREVIEW", "Nothing selected.");
            return;
        }

        currentSelection = currentUpgrade;
        _selectedSkillTreeNodeId = skillNode?.UpgradeId ?? currentUpgrade.Id;
        location = _augmentsActive
            ? nameof(showAugments)
            : nameof(showUpgrades) + "," + currentUpgrade.SharedUpgrade;
        if (_detailView == null) return;
        _detailView.SetActive(true);

        ResetInspector();
        InspectorView inspector = _inspector;
        if (inspector == null) return;
        BindPlayerPreview();

        int  effectivePrice = ComputeEffectivePrice(currentUpgrade);
        bool maxed          = effectivePrice == int.MaxValue;
        bool canAfford      = !maxed && CurrencyManager.Instance.CurrencyAmount >= effectivePrice;
        int  currentLevel   = currentUpgrade.GetCurrentLevel();
        SkillTreeLockState lockState = GetSkillTreeLockState(skillNode, currentLevel);
        bool gateLocked = lockState.GateLocked;
        bool prerequisiteLocked = lockState.PrerequisiteLocked;
        // A client in a lobby buys nothing until the host's settings arrive (#806).
        bool waitingForHost = UpgradeTreeSettingsSource.PurchasesWaitingForHost;
        string displayName  = skillNode != null && !string.IsNullOrWhiteSpace(skillNode.DisplayName)
            ? skillNode.DisplayName
            : currentUpgrade.Name;

        Color detailTypeColor = Palette.Accent;
        SetInspectorName(displayName);
        bool purchasable = !maxed && !waitingForHost && !gateLocked && !prerequisiteLocked;
        BindUpgradeRankStatus(currentLevel, Mathf.Max(1, currentUpgrade.MaxUpgrade + 1), skillNode);

        // - Build description: stats + world-building -
        string statsText  = "";
        string loreText   = "";
        BuildUpgradeDescription(currentUpgrade, out statsText, out loreText);
        List<UpgradeLevelDetail> levelDetails = BuildUpgradeLevelDetails(
            currentUpgrade,
            out string summaryText);

        bool hasNotice = TryGetPurchaseNotice(currentUpgrade.Id, out string noticeText, out Color noticeColor);
        inspector.DescScroll.gameObject.SetActive(true);

        BindAbilityInspectorText(currentUpgrade.Id);
        BindRequirementsBlock(skillNode);
        if (levelDetails.Count > 0)
        {
            BindUpgradeLevelDetails(
                levelDetails,
                summaryText,
                AbilityInspectorStatus.DescribeDormant(currentUpgrade.Id),
                purchasable,
                detailTypeColor);
        }
        else if (!string.IsNullOrEmpty(statsText))
        {
            ShowInspectorLabel(inspector.Stats, statsText.TrimEnd());
        }

        // World-building text follows the mechanics.
        if (!string.IsNullOrEmpty(loreText))
            ShowInspectorLabel(inspector.Lore, loreText.Trim());

        // If no generated text, fall back to original Description
        if (string.IsNullOrEmpty(statsText) && string.IsNullOrEmpty(loreText))
            ShowInspectorLabel(inspector.Desc, currentUpgrade.Description);

        // The button (A9): LOCKED or OWNED on a dim plate, in Locked; otherwise BUY RANK n with its price, live
        // when affordable and Warning text and frame when not. InspectorRequirements decides which. The REQUIRES
        // block above names a missing perk; the tree's row plate shows the class-rank gate.
        InspectorPurchaseState buttonState = InspectorRequirements.PurchaseState(
            maxed, waitingForHost, gateLocked, prerequisiteLocked, skillNode != null);
        string btnLabel = InspectorRequirements.PurchaseLabel(buttonState, currentLevel + 1,
            buttonState == InspectorPurchaseState.Buy ? FormatPurchasePrice(effectivePrice) : null);
        Color  btnBg, btnTxt, btnFrame;
        Color  dimPlate = Palette.Shade(Palette.BgInput, 0.45f, 0.94f);
        Color  lockedFrame = Palette.Alpha(Palette.Locked, 0.60f);
        if (buttonState != InspectorPurchaseState.Buy)
        {
            btnBg    = dimPlate;
            btnTxt   = Palette.Locked;
            btnFrame = lockedFrame;
        }
        else
        {
            btnBg    = canAfford ? Palette.BtnActive : dimPlate;
            btnTxt   = canAfford ? Palette.RowButtonText : Palette.Warning;
            btnFrame = canAfford ? Palette.BorderHot : Palette.Alpha(Palette.Warning, 0.70f);
        }

        BindInspectorAction("PurchaseBtn", btnLabel, btnTxt, btnBg, purchasable, "upgrade", () =>
        {
            if (gateLocked)
            {
                MenuAudio.PlayDeny();
                return;
            }
            if (prerequisiteLocked)
            {
                MenuAudio.PlayDeny();
                return;
            }

            // The label this click acted on is the one rendered above; the charge is only
            // authorized for exactly that amount. If the live price has moved since (a save
            // re-point mid-menu), the manager refuses instead of charging a different number.
            int quotedPrice = effectivePrice;
            if (quotedPrice == int.MaxValue || CurrencyManager.Instance.CurrencyAmount < quotedPrice)
            {
                MenuAudio.PlayDeny();
                // A rejected purchase is a real failure, so the flash keeps the
                // danger red even though the resting wallet color is themed.
                PulseCurrency(Palette.Danger);
                SetPurchaseNotice(currentUpgrade.Id, "NOT ENOUGH TOKENS", Palette.Warning);
                ShowActiveUpgradeCatalog(currentUpgrade.SharedUpgrade);
                return;
            }

            // Read the tier at click time, like the price above, so the tier the sound announces
            // is the tier actually bought. The jingle only plays once the purchase went through.
            int purchasedTier = currentUpgrade.GetCurrentLevel() + 1;
            int investmentBefore = skillNode == null ? 0 : Y4NGZUpgradeManager.GetTreeInvestment(skillNode.Tree);
            Plugin.ExtendedLogging($"Purchasing: {currentUpgrade.Name}");
            // A successful rankup raises UpgradesChanged from inside this call. The rebuild that
            // event drives would rebind this very button mid-click, so it stands down while
            // _purchasing is set and the repaint at the end of this handler covers it (#435).
            Y4NGZUpgradePurchaseResult result;
            _purchasing = true;
            try
            {
                result = UpgradeApi.TriggerUpgradeRankup(currentUpgrade, quotedPrice);
            }
            finally
            {
                _purchasing = false;
            }
            string refusal = null;
            if (result == Y4NGZUpgradePurchaseResult.Success)
            {
                if (skillNode != null) RecordTierUnlocks(skillNode.Tree, investmentBefore);
                if (purchasedTier == 1) AbilityControlTips.Queue(currentUpgrade.Id);
                ClearPurchaseNotice();
                MenuAudio.PlayPurchase(purchasedTier);
                PulseCurrency(Palette.Gold);
            }
            else
            {
                MenuAudio.PlayDeny();
                PulseCurrency(Palette.Danger);
                refusal = DescribePurchaseFailure(result, currentUpgrade.Id);
                SetPurchaseNotice(currentUpgrade.Id, refusal, Palette.Danger);
            }

            RefreshCurrencyDisplay();
            // Always re-render: a failed attempt must repaint the price label it was refused
            // against, not leave the stale quote on screen.
            ShowActiveUpgradeCatalog(currentUpgrade.SharedUpgrade);
            // The inline notice stays; the refusal card opens after the repaint so the rebuild
            // cannot take it down.
            if (refusal != null) ShowRefusalPopup(refusal);
        });
        inspector.PurchaseBtnRoundedBorder.color = btnFrame;
        if (purchasable)
            inspector.PurchaseBtnLabel.fontStyle = FontStyles.Bold;

        // A refusal notice takes a line under the purchase button.
        if (hasNotice)
        {
            inspector.PurchaseNotice.color = noticeColor;
            ShowInspectorLabel(inspector.PurchaseNotice, noticeText);
        }

        // The description's height comes from its layout now: settle it before restoring the scroll.
        LayoutRebuilder.ForceRebuildLayoutImmediate(inspector.Rect);
        RestoreScroll(inspector.DescScroll, _detailScrollOwner == currentUpgrade.Id ? _detailScrollPosition : 1f);
        _detailScrollOwner = currentUpgrade.Id;
    }

    // The inspector's REQUIRES block (A9): one row per required upgrade of a class-tree node, told apart by
    // colour and by the OWNED / NOT OWNED word. Owned is one rank, the rule GetUpgradeLock uses, and an owned
    // node still lists what it needed. GENERAL and UPGRADES nodes and a node with nothing to list leave the
    // block hidden. The block leads the description.
    private static void BindRequirementsBlock(Y4NGZSkillTreeNodeDefinition skillNode)
    {
        InspectorView inspector = _inspector;
        InspectorNodeKind kind = InspectorKindOf(skillNode);
        if (inspector == null || kind != InspectorNodeKind.ClassTree)
            return;

        IReadOnlyList<string> ids = skillNode.PrerequisiteUpgradeIds;
        var requirements = new List<InspectorRequirement>(ids.Count);
        for (int i = 0; i < ids.Count; i++)
            requirements.Add(new InspectorRequirement(Y4NGZUpgradeManager.GetUpgradeDisplayName(ids[i]), Y4NGZUpgradeManager.GetLevel(ids[i])));

        IReadOnlyList<InspectorRequirementRow> rows = InspectorRequirements.Rows(kind, requirements);
        if (rows.Count == 0)
            return;

        if (!ReferenceEquals(_requiresRowListOwner, inspector))
        {
            _requiresRowList = new TemplateList<RequiresRowView>(inspector.RequiresRowTemplate);
            _requiresRowListOwner = inspector;
        }

        inspector.RequiresBlock.SetSiblingIndex(0);
        IReadOnlyList<RequiresRowView> views = _requiresRowList.Show(rows.Count, row => new RequiresRowView(row));
        for (int i = 0; i < views.Count; i++)
        {
            InspectorRequirementRow row = rows[i];
            Color state = row.Met ? Palette.Gold : Palette.Locked;
            _requiresRowList.Name(i, (i + 1).ToString());
            views[i].Diamond.color = state;
            views[i].Name.text = row.Name;
            views[i].Name.color = row.Met ? Palette.Body : Palette.Alpha(Palette.Body, 0.75f);
            views[i].State.text = row.State;
            views[i].State.color = state;
        }
        inspector.RequiresBlock.gameObject.SetActive(true);
    }

    // The authored summary leads (#435): the player reads what the file does before the rank
    // ladder that sells it. A rank the catalog does not describe still gets a row, carrying its
    // price and no sentence.
    private static void BindUpgradeLevelDetails(
        List<UpgradeLevelDetail> levels,
        string summaryText,
        string footnote,
        bool nextPurchasable,
        Color accent)
    {
        InspectorView inspector = _inspector;
        if (inspector == null || levels == null || levels.Count == 0)
            return;

        if (!string.IsNullOrWhiteSpace(summaryText))
        {
            ShowInspectorLabel(inspector.SummaryHeader, "DESCRIPTION");
            ShowInspectorLabel(inspector.Summary, UpgradeLevelCopy.EnsurePeriod(summaryText));
        }

        // A note about the file rather than a rank (the dormant-ownership sentence) closes
        // the description as a quiet footnote.
        if (!string.IsNullOrWhiteSpace(footnote))
            ShowInspectorLabel(inspector.DescriptionFootnote, "(i) " + footnote.Trim());

        ShowInspectorLabel(inspector.LevelsHeader, "LEVELS");

        if (!ReferenceEquals(_levelRowListOwner, inspector))
        {
            _levelRowList = new TemplateList<LevelRowView>(inspector.LevelRowTemplate);
            _levelRowListOwner = inspector;
        }
        IReadOnlyList<LevelRowView> rows = _levelRowList.Show(levels.Count, row => new LevelRowView(row));
        for (int i = 0; i < rows.Count; i++)
        {
            _levelRowList.Name(i, levels[i].Tier.ToString());
            BindUpgradeLevelRow(rows[i], levels[i], nextPurchasable, accent);
        }
        inspector.LevelRows.gameObject.SetActive(true);
    }

    private static void BindUpgradeLevelRow(
        LevelRowView row,
        UpgradeLevelDetail detail,
        bool nextPurchasable,
        Color accent)
    {
        // A rank with no authored copy collapses to its price line rather than padding the row
        // with an invented sentence (#435).
        string effectText = UpgradeLevelCopy.EnsurePeriod(detail.Effect);

        bool emphasized = detail.Next;
        bool future = !detail.Complete && !detail.Next;
        row.RootImage.color = emphasized
            ? Palette.Alpha(Palette.Gold, 0.10f)
            : Palette.Alpha(Palette.BgRow, detail.Complete ? 0.16f : 0.05f);
        row.LevelRowAccent.gameObject.SetActive(emphasized);

        Color marker = emphasized
            ? Palette.Gold
            : detail.Complete
                ? accent
                : future
                    ? Palette.Muted
                    : Palette.Accent;
        row.LevelDiamond.gameObject.name = "LevelDiamond_" + detail.Tier;
        row.LevelDiamond.color = Palette.Alpha(marker, emphasized ? 0.94f : 0.76f);
        row.LevelDiamondNumber.text = detail.Tier.ToString();
        row.LevelDiamondNumber.color = marker;

        // Owned ranks say so in Gold. The next rank keeps its plate and, when it can be bought,
        // a NEXT tag ahead of its cost.
        string status = detail.Complete
            ? "OWNED"
            : "COST: " + FormatBxpPrice(detail.Price);
        if (emphasized && nextPurchasable)
            status = $"<color=#{ColorUtility.ToHtmlStringRGBA(Palette.Accent)}>NEXT</color>  " + status;
        row.LevelCost.text = status;
        row.LevelCost.color = detail.Complete || emphasized ? Palette.Gold : Palette.Muted;

        row.LevelEffect.text = effectText;
        row.LevelEffect.color = future ? Palette.Muted : Palette.Body;
    }
}
