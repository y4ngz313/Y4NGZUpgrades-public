using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Y4NGZUpgrades.Patches;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Gui;

// The authored inspector is shared by the menu pages. Each renderer resets its optional content
// before binding the selection; the prefab owns the stack and the code supplies state and layout weights.
public partial class PurchaseMenu
{
    private static Image[,] _hotbarCells;
    private static int? _inspectorWallet;
    private static TemplateList<LevelRowView> _levelRowList;
    private static TemplateList<RankPipView> _rankPipList;
    private static InspectorView _levelRowListOwner;
    private static TemplateList<RequiresRowView> _requiresRowList;
    private static InspectorView _requiresRowListOwner;
    private static InspectorPreviewResize _inspectorPreviewResize;

    // Called from ReleaseViews (menu close, theme-rebuild teardown).
    private static void ReleaseInspectorViews()
    {
        if (_inspectorPreviewResize != null) _inspectorPreviewResize.Stop();
        _inspectorPreviewResize = null;
        _hotbarCells = null;
        _inspectorWallet = null;
        _levelRowList = null;
        _rankPipList = null;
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
        _inspectorWallet = null;
        if (_hotbarCells != null)
            foreach (Image cell in _hotbarCells)
                if (cell != null) cell.gameObject.SetActive(false);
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
        inspector.MetricLine.text = string.Empty;
        HideInspectorNode(inspector.StatusBand.gameObject);
        HideInspectorLabel(inspector.InspectorMessage);

        HideInspectorLabel(inspector.Summary);
        HideInspectorNode(inspector.RequiresBlock.gameObject);
        HideInspectorLabel(inspector.AbilityStatus);
        HideInspectorLabel(inspector.AbilityControls);
        HideInspectorLabel(inspector.DescriptionFootnote);
        HideInspectorNode(inspector.RankLine.gameObject);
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
        if (inspector.PlayerPreviewTextureFitter != null)
        {
            inspector.PlayerPreviewTextureFitter.aspectMode = AspectRatioFitter.AspectMode.None;
            inspector.PlayerPreviewTextureFitter.enabled = false;
        }
        StretchPreviewFeed(feed);
        feed.texture = previewTexture;
        TextMeshProUGUI offline = inspector.PreviewOffline;
        if (previewTexture != null)
        {
            HideInspectorNode(offline.gameObject);
            feed.gameObject.SetActive(true);
        }
        else
        {
            HideInspectorNode(feed.gameObject);
            ShowInspectorLabel(offline, "EMPLOYEE FEED OFFLINE");
        }
    }

    private static void StretchPreviewFeed(RawImage feed)
    {
        if (feed == null) return;
        RectTransform rect = feed.rectTransform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        feed.uvRect = new Rect(0f, 0f, 1f, 1f);
    }

    private static void ApplyInspectorLayoutPlan(InspectorView inspector, InspectorPreviewLayoutPlan plan)
    {
        if (inspector == null) return;
        ApplyLayoutBoxSpec(inspector.PlayerPreviewLayout, plan.Preview);
        ApplyLayoutBoxSpec(inspector.DescScrollLayout, plan.DescScroll);
        ApplyLayoutBoxSpec(inspector.EmployeeFileScrollLayout, plan.EmployeeFileScroll);
    }

    private static void ApplyLayoutBoxSpec(LayoutElement element, LayoutBoxSpec spec)
    {
        if (element == null) return;
        element.minHeight = spec.MinHeight;
        element.preferredHeight = spec.PreferredHeight;
        element.flexibleHeight = spec.FlexibleHeight;
    }

    private static void FinalizeInspectorLayout(InspectorLayoutMode mode, float employeeFileContentHeight = 0f)
    {
        InspectorView inspector = _inspector;
        if (inspector == null) return;
        if (!MenuController.IsOpen)
        {
            ApplyInspectorLayoutPlan(inspector, PlayerPreviewFraming.PlanLayout(mode, employeeFileContentHeight));
            LayoutRebuilder.ForceRebuildLayoutImmediate(inspector.Rect);
            return;
        }
        if (_inspectorPreviewResize == null)
            _inspectorPreviewResize = inspector.Rect.gameObject.AddComponent<InspectorPreviewResize>();
        _inspectorPreviewResize.Begin(inspector, mode, PlayerPreviewFraming.PlanLayout(mode, employeeFileContentHeight));
    }

    // Lives on the inspector so a close or theme rebuild cancels the resize with its view.
    private sealed class InspectorPreviewResize : MonoBehaviour
    {
        private readonly InspectorPreviewResizeState _state = new InspectorPreviewResizeState();
        private readonly ActionRow _button = new ActionRow();
        private readonly ActionRow _notice = new ActionRow();
        private InspectorView _view;
        // The preview's room with the action at full height; the action's full height; and the most the preview
        // may keep while the action and the description have collapsed to nothing.
        private float _room, _actionHeight, _reach;
        internal bool Running => _state.Running;

        internal void Stop()
        {
            StopAllCoroutines();
            InspectorPreviewLayoutPlan plan = _state.Stop();
            RevealAction(1f);
            if (_view == null || _view.Rect == null || !ReferenceEquals(_view, _inspector)) return;
            ApplyInspectorLayoutPlan(_view, plan);
            LayoutRebuilder.ForceRebuildLayoutImmediate(_view.Rect);
            if (isActiveAndEnabled) SyncEmployeePreviewViewport(renderImmediately: true);
        }

        private void OnDisable() => Stop();

        // Cancels a running ease without applying its saved plan: the new plan replaces it in the same frame.
        internal void Begin(InspectorView inspector, InspectorLayoutMode mode, InspectorPreviewLayoutPlan plan)
        {
            float start = inspector.PlayerPreview.rectTransform.rect.height;
            StopAllCoroutines();
            _state.Stop();
            RevealAction(1f);
            _view = inspector;
            ApplyInspectorLayoutPlan(inspector, plan);
            LayoutRebuilder.ForceRebuildLayoutImmediate(inspector.Rect);
            float target = inspector.PlayerPreview.rectTransform.rect.height;
            MeasureRoom(inspector);
            start = Mathf.Min(start, _reach);
            _state.Begin(mode, plan, start, target, Plugin.ReduceMenuMotion?.Value ?? false);
            if (Running) StartCoroutine(Play(inspector, start, target));
            else SyncEmployeePreviewViewport(renderImmediately: true);
        }

        private void MeasureRoom(InspectorView inspector)
        {
            VerticalLayoutGroup stack = inspector.Rect.GetComponent<VerticalLayoutGroup>();
            Transform preview = inspector.PlayerPreview.transform, desc = inspector.DescScroll.transform;
            Transform button = inspector.PurchaseBtn.transform, notice = inspector.PurchaseNotice.transform;
            float occupied = stack.padding.vertical, action = 0f;
            int count = 0, trailing = 0;
            foreach (RectTransform child in inspector.Rect)
            {
                if (!child.gameObject.activeInHierarchy || child.GetComponent<LayoutElement>()?.ignoreLayout == true) continue;
                count++;
                bool collapses = child == desc || child == button || child == notice;
                // Only collapsed rows below the last row that keeps its height may sit past the bottom edge.
                trailing = collapses ? trailing + 1 : 0;
                if (child == preview || child == desc) continue;
                float height = LayoutUtility.GetMinHeight(child);
                occupied += height;
                if (child == button || child == notice) action += height;
            }
            _room = Mathf.Max(0f, inspector.Rect.rect.height - occupied - stack.spacing * Mathf.Max(0, count - 1));
            _actionHeight = action;
            _reach = _room + action + stack.spacing * trailing;
            _button.Capture(inspector.PurchaseBtn.gameObject);
            _notice.Capture(inspector.PurchaseNotice.gameObject);
        }

        private void RevealAction(float share)
        {
            _button.Reveal(share);
            _notice.Reveal(share);
        }

        private IEnumerator Play(InspectorView inspector, float start, float target)
        {
            float elapsed = 0f;
            while (Running)
            {
                bool reduceMotion = Plugin.ReduceMenuMotion?.Value ?? false;
                InspectorPreviewLayoutPlan plan = _state.At(start, target, elapsed, reduceMotion, _reach);
                ApplyInspectorLayoutPlan(inspector, plan);
                RevealAction(Running ? PlayerPreviewFraming.ActionReveal(plan.Preview.MinHeight, _room, _actionHeight) : 1f);
                LayoutRebuilder.ForceRebuildLayoutImmediate(inspector.Rect);
                SyncEmployeePreviewViewport(renderImmediately: true);
                if (!Running) yield break;
                yield return null;
                elapsed += Time.unscaledDeltaTime;
            }
        }
    }

    // One action row that grows in with the preview: its layout height and its vertical scale follow the share
    // shown, and a full share puts back the authored layout numbers.
    private sealed class ActionRow
    {
        private LayoutElement _layout;
        private float _min, _preferred;

        internal void Capture(GameObject row)
        {
            _layout = row.activeInHierarchy ? row.GetComponent<LayoutElement>() : null;
            if (_layout == null) return;
            _min = _layout.minHeight;
            _preferred = _layout.preferredHeight;
        }

        internal void Reveal(float share)
        {
            if (_layout == null) return;
            bool full = share >= 1f;
            _layout.minHeight = full ? _min : _min * share;
            _layout.preferredHeight = full ? _preferred : _min * share;
            _layout.transform.localScale = new Vector3(1f, full ? 1f : share, 1f);
            if (full) _layout = null;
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

    // Reuse one set across selections. A narrow inspector keeps the text alone.
    private static void BindHotbarCells(InspectorView inspector, int rank, bool hasNext)
    {
        const float pitch = 19f;
        const int count = NativeInventoryModel.PhysicalSlotCount;
        TextMeshProUGUI line = inspector.MetricLine;
        if (line.GetPreferredValues(line.text).x + pitch * count + 12f > line.rectTransform.rect.width)
            return;

        _hotbarCells ??= new Image[count, 3];
        int current = NativeInventoryModel.GetUnlockedSlotCount(rank);
        int next = hasNext ? NativeInventoryModel.GetUnlockedSlotCount(rank + 1) : current;
        for (int i = 0; i < count; i++)
        {
            // Optional skins cache names. Keep each slot's three states distinct and allocate lazily.
            int state = i < current ? 0 : i < next ? 1 : 2;
            Image cell = _hotbarCells[i, state];
            if (cell == null)
            {
                string name = state == 0 ? "SlotUnlocked" : state == 1 ? "SlotPreview" : "SlotEmpty";
                cell = new GameObject(name, typeof(RectTransform), typeof(Image)).GetComponent<Image>();
                _hotbarCells[i, state] = cell;
                cell.raycastTarget = false;
                RectTransform rect = cell.rectTransform;
                rect.SetParent(inspector.StatusBand.transform, false);
                rect.anchorMin = rect.anchorMax = new Vector2(1f, .5f);
                rect.anchoredPosition = new Vector2(-20f - pitch * (count - i - 1), 0f);
                rect.sizeDelta = new Vector2(15f, 15f);
            }
            cell.color = i < current ? Palette.Body : i < next ? Palette.Accent : Palette.Alpha(Palette.Dim, .35f);
            cell.gameObject.SetActive(true);
        }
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
        FinalizeInspectorLayout(InspectorLayoutMode.ExpandPreview);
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
        FinalizeInspectorLayout(InspectorLayoutMode.ExpandPreview);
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
        FinalizeInspectorLayout(InspectorLayoutMode.ExpandPreview);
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
        FinalizeInspectorLayout(InspectorLayoutMode.ExpandPreview);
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
        FinalizeInspectorLayout(InspectorLayoutMode.ExpandPreview);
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
        int wallet = SafeCurrency();
        _inspectorWallet = wallet;
        int missingTokens   = maxed ? 0 : Mathf.Max(0, effectivePrice - Mathf.Max(0, wallet));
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
        InspectorPurchaseState buttonState = InspectorRequirements.PurchaseState(
            maxed, waitingForHost, gateLocked, prerequisiteLocked, skillNode != null, missingTokens);
        bool purchasable = buttonState == InspectorPurchaseState.Buy;

        List<UpgradeLevelDetail> levelDetails = BuildUpgradeLevelDetails(
            currentUpgrade,
            out string summaryText);

        bool hasNotice = TryGetPurchaseNotice(currentUpgrade.Id, out string noticeText, out Color noticeColor);
        inspector.DescScroll.gameObject.SetActive(true);

        BindAbilityInspectorText(currentUpgrade.Id);
        BindRequirementsBlock(skillNode, lockState);
        if (levelDetails.Count > 0)
        {
            BindUpgradeLevelDetails(
                levelDetails,
                summaryText,
                AbilityInspectorStatus.DescribeDormant(currentUpgrade.Id),
                detailTypeColor,
                gateLocked || prerequisiteLocked,
                missingTokens == 0,
                waitingForHost,
                currentUpgrade.Id,
                effectivePrice);
        }
        // The action names its next rank and price, or the reason a purchase is unavailable.
        string reason = buttonState == InspectorPurchaseState.Locked
            ? DescribeSkillTreeLock(skillNode, lockState) : null;
        string btnLabel = InspectorRequirements.PurchaseLabel(buttonState, currentLevel + 1,
            purchasable ? FormatPurchasePrice(effectivePrice) : null, missingTokens, reason);
        bool blocked = buttonState == InspectorPurchaseState.Shortfall || buttonState == InspectorPurchaseState.Locked;
        Color btnBg = purchasable ? Palette.BtnActive : Palette.Shade(Palette.BgInput, 0.45f, 0.94f);
        Color btnTxt = purchasable ? Palette.RowButtonText : blocked ? Palette.Warning : Palette.Locked;
        Color btnFrame = purchasable ? Palette.BorderHot : Palette.Alpha(btnTxt, 0.65f);

        BindInspectorAction("PurchaseBtn", btnLabel, btnTxt, btnBg, purchasable, "upgrade", () =>
        {
            if (!purchasable)
            {
                MenuAudio.PlayDeny();
                return;
            }

            // The label this click acted on is the one rendered above; the charge is only
            // authorized for exactly that amount. If the live price has moved since (a save
            // re-point mid-menu), the manager refuses instead of charging a different number.
            int quotedPrice = effectivePrice;
            if (quotedPrice == int.MaxValue || SafeCurrency() < quotedPrice)
            {
                MenuAudio.PlayDeny();
                // A rejected purchase is a real failure, so the flash keeps the
                // danger red even though the resting wallet color is themed.
                PulseCurrency(Palette.Danger);
                SetPurchaseNotice(currentUpgrade.Id, "NOT ENOUGH TOKENS", Palette.Warning);
                ShowActiveUpgradeCatalog(currentUpgrade.SharedUpgrade);
                return;
            }

            // Read the tier at click time, like the price above: a first rank bought queues the ability tips.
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
                MenuAudio.PlayPurchase();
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
        inspector.PurchaseBtnLabel.fontStyle = FontStyles.Bold;
        WriteFooterHint();

        // A refusal notice takes a line under the purchase button.
        if (hasNotice)
        {
            inspector.PurchaseNotice.color = noticeColor;
            ShowInspectorLabel(inspector.PurchaseNotice, noticeText);
        }

        // Settle the balanced split between PlayerPreview and DescScroll before restoring scroll.
        FinalizeInspectorLayout(InspectorLayoutMode.UpgradeSplit);
        RestoreScroll(inspector.DescScroll, _detailScrollOwner == currentUpgrade.Id ? _detailScrollPosition : 1f);
        _detailScrollOwner = currentUpgrade.Id;
    }

    // Requirements follow the summary; a tier gate names the lower-tier ranks still needed.
    private static void BindRequirementsBlock(Y4NGZSkillTreeNodeDefinition skillNode, SkillTreeLockState lockState)
    {
        InspectorView inspector = _inspector;
        InspectorNodeKind kind = InspectorKindOf(skillNode);
        if (inspector == null || kind != InspectorNodeKind.ClassTree) return;

        IReadOnlyList<string> ids = skillNode.PrerequisiteUpgradeIds;
        var requirements = new List<InspectorRequirement>(ids.Count);
        for (int i = 0; i < ids.Count; i++)
            requirements.Add(new InspectorRequirement(Y4NGZUpgradeManager.GetUpgradeDisplayName(ids[i]), Y4NGZUpgradeManager.GetLevel(ids[i])));

        IReadOnlyList<InspectorRequirementRow> rows = InspectorRequirements.Rows(kind, requirements,
            lockState.GateLocked ? skillNode.GateRequirement : 0, lockState.GateInvestment,
            combinedTree: skillNode.Tree == UpgradeTree.Single);
        if (rows.Count == 0) return;

        if (!ReferenceEquals(_requiresRowListOwner, inspector))
        {
            _requiresRowList = new TemplateList<RequiresRowView>(inspector.RequiresRowTemplate);
            _requiresRowListOwner = inspector;
        }

        IReadOnlyList<RequiresRowView> views = _requiresRowList.Show(rows.Count, row => new RequiresRowView(row));
        for (int i = 0; i < views.Count; i++)
        {
            InspectorRequirementRow row = rows[i];
            _requiresRowList.Name(i, (i + 1).ToString());
            views[i].Diamond.color = row.Met ? Palette.Dim : Palette.Body;
            views[i].Name.text = row.Name;
            views[i].Name.color = row.Met ? Palette.Dim : Palette.Body;
        }
        inspector.RequiresBlock.gameObject.SetActive(true);
    }

    // The authored summary leads: the player reads what the file does before the ranks that
    // sell it. The ranks take the form their lines give: a number upgrade shows its rank
    // line and one line per stat, a mixed one its numbered ranks, a one-rank one UNLOCK. A rank the
    // catalog does not describe still gets a row, carrying its price and no sentence.
    private static void BindUpgradeLevelDetails(
        List<UpgradeLevelDetail> levels,
        string summaryText,
        string footnote,
        Color accent,
        bool locked,
        bool canAfford,
        bool waitingForHost,
        string upgradeId,
        int effectivePrice)
    {
        InspectorView inspector = _inspector;
        if (inspector == null || levels == null || levels.Count == 0)
            return;

        if (!string.IsNullOrWhiteSpace(summaryText))
            ShowInspectorLabel(inspector.Summary, "<line-height=29>" + UpgradeLevelCopy.EnsurePeriod(summaryText));

        // A note about the file rather than a rank (the dormant-ownership sentence) closes
        // the description as a quiet footnote.
        if (!string.IsNullOrWhiteSpace(footnote))
            ShowInspectorLabel(inspector.DescriptionFootnote, "(i) " + footnote.Trim());
        if (!ReferenceEquals(_levelRowListOwner, inspector))
        {
            _levelRowList = new TemplateList<LevelRowView>(inspector.LevelRowTemplate);
            _rankPipList = new TemplateList<RankPipView>(inspector.RankPipTemplate);
            _levelRowListOwner = inspector;
        }

        var effects = new string[levels.Count];
        int owned = 0;
        for (int i = 0; i < levels.Count; i++)
        {
            effects[i] = levels[i].Effect ?? string.Empty;
            if (levels[i].Complete) owned++;
        }
        UpgradeRankFormKind form = UpgradeRankForm.Classify(effects, out IReadOnlyList<UpgradeRankStat> stats);
        // The name and rank share the authored heading when its font has room for both.
        // A longer name keeps the full width and moves the rank into the scrollable content.
        string rankText = "RANK " + owned + "/" + levels.Count;
        TextMeshProUGUI title = inspector.Name;
        float available = title.rectTransform.rect.width;
        if (title.richText && title.GetPreferredValues(title.text).x + 12f < available * .68f
            && title.GetPreferredValues("<size=76%>" + rankText + "</size>").x <= available * .30f)
            title.text += "<pos=69%><size=76%>" + rankText + "</size>";
        else
            BindRankLine(inspector, owned, levels.Count, accent);

        // Use the inventory model for both native paths. Imported two-handed carry has a
        // different ID and must never advertise extra hotbar slots.
        bool slots = upgradeId == ExtraSlotUpgrade.UPGRADE_ID && levels.Count <= NativeInventoryModel.MaximumBonusSlots;
        bool needsQuote = form == UpgradeRankFormKind.Number && (locked || !canAfford)
            && !waitingForHost && effectivePrice != int.MaxValue;
        if (slots || needsQuote)
        {
            BeginInspectorMetrics("UpgradeStatusBand");
            if (slots)
            {
                string change = NativeInventoryModel.GetUnlockedSlotCount(owned).ToString();
                if (owned < levels.Count) change += " -> " + NativeInventoryModel.GetUnlockedSlotCount(owned + 1);
                AddInspectorMetric("HOTBAR", change, Palette.Body);
            }
            if (needsQuote)
                AddInspectorMetric("COST", FormatPurchasePrice(effectivePrice), Palette.Body);
            if (slots)
                BindHotbarCells(inspector, owned, owned < levels.Count);
        }
        IReadOnlyList<LevelRowView> rows;
        if (form == UpgradeRankFormKind.Number)
        {
            rows = _levelRowList.Show(stats.Count, row => new LevelRowView(row));
            for (int i = 0; i < rows.Count; i++)
            {
                _levelRowList.Name(i, (i + 1).ToString());
                BindStatRow(rows[i], stats[i], owned, accent, locked, upgradeId == "lethal_hands_training");
            }
        }
        else
        {
            rows = _levelRowList.Show(levels.Count, row => new LevelRowView(row));
            for (int i = 0; i < rows.Count; i++)
            {
                _levelRowList.Name(i, levels[i].Tier.ToString());
                BindRankRow(rows[i], levels[i], form == UpgradeRankFormKind.Single, accent, locked, canAfford);
                if (waitingForHost)
                    rows[i].LevelCost.gameObject.SetActive(false);
            }
        }
        inspector.LevelRows.gameObject.SetActive(true);
    }

    // RANK n/m and one pip per rank, the owned ones filled in the accent.
    private static void BindRankLine(InspectorView inspector, int owned, int ranks, Color accent)
    {
        inspector.RankLabel.text = "RANK " + owned + "/" + ranks;
        inspector.RankLabel.color = owned > 0 ? Palette.Body : Palette.Dim;
        IReadOnlyList<RankPipView> pips = _rankPipList.Show(ranks, pip => new RankPipView(pip));
        for (int i = 0; i < pips.Count; i++)
        {
            _rankPipList.Name(i, (i + 1).ToString());
            bool filled = i < owned;
            pips[i].RootImage.sprite = PlayerMenuBundle.Sprite(filled ? PlayerMenuPaths.Assets.PipFilled : PlayerMenuPaths.Assets.PipHollow);
            pips[i].RootImage.color = filled ? accent : Palette.Dim;
        }
        inspector.RankLine.gameObject.SetActive(true);
    }

    // One stat of a number upgrade: its label, the value owned, an arrow and the next rank's value (in the accent unless
    // the upgrade is locked); MAX once maxed.
    private static void BindStatRow(LevelRowView row, UpgradeRankStat stat, int owned, Color accent, bool locked, bool offBeforeUnlock)
    {
        int ranks = stat.Values.Length;
        row.RootImage.color = Color.clear;
        row.LevelEffect.text = "<line-height=21>" + stat.Label.ToUpperInvariant();
        row.LevelEffect.color = Palette.Body;
        bool hasValue = owned > 0 || offBeforeUnlock;
        row.LevelValue.gameObject.SetActive(hasValue);
        if (hasValue)
        {
            row.LevelValue.text = owned == 0 ? "OFF" : stat.Values[owned - 1].ToUpperInvariant();
            row.LevelValue.color = Palette.RowButtonText;
        }
        row.LevelNext.gameObject.SetActive(true);
        bool maxed = owned >= ranks;
        // TMP has no </alpha>: </color> pops back to the text's own colour and alpha, which a theme may have set.
        row.LevelNext.text = maxed ? "MAX" : "<alpha=#80>-></color> " + stat.Values[owned].ToUpperInvariant();
        row.LevelNext.color = maxed || locked ? Palette.Dim : accent;
        row.LevelCost.gameObject.SetActive(false);
        row.LevelTick.gameObject.SetActive(false);
    }

    // A mixed upgrade's rank (number, effect, then its price or a tick once owned) or a one-rank upgrade's UNLOCK row.
    // Owned ranks are lit, the next one is in the accent unless the upgrade is locked, later ones are dim.
    private static void BindRankRow(LevelRowView row, UpgradeLevelDetail detail, bool single, Color accent, bool locked,
        bool canAfford)
    {
        bool next = detail.Next && !locked;
        Color ink = detail.Complete ? Palette.RowButtonText : next ? accent : Palette.Dim;
        row.RootImage.color = Color.clear;
        string effect = single ? "UNLOCK" : (detail.Effect ?? string.Empty).Trim().TrimEnd('.').ToUpperInvariant();
        string number = single ? string.Empty
            : (detail.Complete || next ? "<b>" + detail.Tier + "</b>" : detail.Tier.ToString())
                + "<indent=" + UpgradeRankForm.NumberIndent + ">";
        row.LevelEffect.text = "<line-height=21>" + number + effect;
        row.LevelEffect.color = ink;
        row.LevelValue.gameObject.SetActive(false);
        row.LevelNext.gameObject.SetActive(false);
        row.LevelCost.gameObject.SetActive(!detail.Complete);
        row.LevelTick.gameObject.SetActive(detail.Complete);
        if (detail.Complete)
        {
            row.LevelTick.color = ink;
            return;
        }
        row.LevelCost.text = FormatBxpPrice(detail.Price);
        row.LevelCost.color = next && !canAfford ? Palette.Warning : ink;
    }
}
