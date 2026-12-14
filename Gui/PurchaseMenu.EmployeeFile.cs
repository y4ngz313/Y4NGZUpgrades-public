using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Y4NGZUpgrades.UITheme;
using Y4NGZUpgrades.Upgrades;
using Object = UnityEngine.Object;

namespace Y4NGZUpgrades.Gui;

// #1614 / #2226: the Employee File hub bound onto the authored player menu prefabs. A dedicated
// QUOTA & REWARDS card sits pinned above PERFORMANCE RECORD (record sections and stat rows are
// clones of EmployeeFile's RecordSection_ and PerformanceRow_ templates); the side panel is the
// InspectorPanel's EmployeeFileScroll (COLLECTION and AMMUNITION). Static colours come from
// PlayerMenuTint; only colours that depend on state are written here.
public partial class PurchaseMenu
{
    private sealed class QuotaCardView
    {
        internal RectTransform Root;
        internal Image Plate;
        internal Image BorderFrame;
        internal Image Underline;
        internal TextMeshProUGUI Title;
        internal Image DaysPlate;
        internal Image DaysBorder;
        internal TextMeshProUGUI DaysLabel;
        internal TextMeshProUGUI QuotaCaption;
        internal TextMeshProUGUI ProgressValue;
        internal Image ProgBg;
        internal Image ProgFill;
        internal PerformanceRowView UnlockRow;
        internal PerformanceRowView GrantRow;
    }

    // Template clones, kept in place across rebuilds. Plain C# objects, so MenuController's close
    // sweep leaves them alone: ReleaseViews drops them through ReleaseEmployeeFileViews.
    private static QuotaCardView _quotaCardView;
    private static EmployeeFileView _quotaCardOwner;
    private static TemplateList<RecordSectionView> _recordSectionList;
    private static TemplateList<PerformanceRowView> _performanceRowList;
    private static TemplateList<CollectionRowView> _collectionRowList;
    private static TemplateList<AmmoSummaryRowView> _ammoSummaryRowList;
    // Ammunition families with a reserve, refilled by each inspector render.
    private static readonly List<(int index, int reserve)> _stockedAmmo = new List<(int index, int reserve)>();
    // PerformanceRow_/Label's authored anchorMin.y. A Context line lifts the label to
    // RecordLabelContextAnchorY; a reused clone without one drops back to this.
    private static float _recordLabelAnchorMinY;

    private const float RecordLabelContextAnchorY = 0.44f;
    // The chevron's corner points down when its section is expanded, right when collapsed.
    private const float RecordChevronExpanded = -45f;
    private const float RecordChevronCollapsed = 45f;
    private const string RecordLeaderSample = "..........";

    private static void ReleaseEmployeeFileViews()
    {
        _quotaCardView = null;
        _quotaCardOwner = null;
        _recordSectionList = null;
        _performanceRowList = null;
        _collectionRowList = null;
        _ammoSummaryRowList = null;
    }

    // - Employee File hub -
    public static void showEmployeeFile() => ShowEmployeeFile(capture: true);

    private static void ShowEmployeeFile(bool capture)
    {
        using var timing = PlayerMenuTiming.Step("employee content, icons and preview");
        if (capture) _cosmeticState = CosmeticStateService.Capture(importInitial: MenuController.IsOpen);
        currentSelection = null;
        location = nameof(showEmployeeFile);
        _activeView = () => showEmployeeFile();
        ShowView(_employeeFileView);
        RefreshCurrencyDisplay();
        ClearFocusTargets();
        RenderEmployeeQuotaCard();
        RenderEmployeePerformanceRecord();
        RenderEmployeeFileInspector();
        CommitFocusTargets();
        SetFooterPage(PlayerMenuFooterPage.EmployeeFile, _employeeFileUi?.PerformanceScroll);
    }

    private static void RenderEmployeeQuotaCard()
    {
        EmployeeFileView view = _employeeFileUi;
        if (view == null)
            return;

        EnsureRecordTemplateLists(view);
        QuotaCardView cardView = EnsureQuotaCardView(view);
        TimeOfDay day = TimeOfDay.Instance;
        bool hasTimeOfDay = day != null;
        bool hasSnapshot = QuotaStatusBridge.TryRead(out QuotaBlockFacts facts);
        EmployeeFileQuotaCard card = EmployeeFileQuotaRows.BuildCard(
            hasSnapshot,
            in facts,
            hasTimeOfDay,
            hasTimeOfDay ? day.quotaFulfilled : 0,
            hasTimeOfDay ? day.profitQuota : 0,
            hasTimeOfDay ? day.daysUntilDeadline : 0,
            hasTimeOfDay && day.timeUntilDeadline <= 0f);

        cardView.Plate.color = Palette.BgHeader;
        cardView.BorderFrame.color = Palette.BorderHot;
        cardView.Underline.color = Palette.BorderHot;
        cardView.Title.text = card.Title;
        cardView.Title.color = Palette.RowButtonText;

        cardView.DaysPlate.color = Palette.Alpha(Palette.BgInput, FillBand);
        cardView.DaysBorder.color = card.DaysUrgent ? Palette.Warning : Palette.BorderHot;
        cardView.DaysLabel.text = card.DaysLeftBadge;
        cardView.DaysLabel.color = card.DaysUrgent ? Palette.Warning : Palette.Gold;

        cardView.QuotaCaption.text = card.QuotaCaption;
        cardView.QuotaCaption.color = Palette.Alpha(Palette.Body, 1f);
        cardView.ProgressValue.text = card.ProgressText;
        cardView.ProgressValue.color = card.QuotaMet ? Palette.Sale : Palette.Primary;

        cardView.ProgBg.color = Palette.ScrollTrack;
        cardView.ProgFill.color = card.QuotaMet ? Palette.Sale : Palette.Accent;
        cardView.ProgFill.fillAmount = card.ProgressFill;

        cardView.UnlockRow.Root.SetActive(card.HasRewardRows);
        cardView.GrantRow.Root.SetActive(card.HasRewardRows);
        if (card.HasRewardRows)
        {
            BindPerformanceRowContent(cardView.UnlockRow, card.UnlockRow, 0);
            BindPerformanceRowContent(cardView.GrantRow, card.GrantRow, 1);
        }

        MarkHudSurfaceDirty();
    }

    private static QuotaCardView EnsureQuotaCardView(EmployeeFileView view)
    {
        if (_quotaCardView != null && ReferenceEquals(_quotaCardOwner, view) && _quotaCardView.Root != null)
            return _quotaCardView;

        // Naming follows PlayerMenuParts / HairlinePlayerMenuLook / VisorPlayerMenuLook conventions:
        // *StatusBand -> Fill plate, BorderFrame / RoundedBorder -> StockBorder, Underline -> Rule,
        // ProgBg -> Track, ProgFill -> Meter, PerformanceTitle -> Header/Title, CollectionTotal -> Value.
        var bandGo = new GameObject("QuotaStatusBand", typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup));
        RectTransform bandRt = bandGo.GetComponent<RectTransform>();
        bandRt.SetParent(view.Rect, false);
        bandRt.SetSiblingIndex(0);

        Image plate = bandGo.GetComponent<Image>();
        plate.color = Palette.BgHeader;
        plate.raycastTarget = false;

        VerticalLayoutGroup layout = bandGo.GetComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(14, 14, 10, 12);
        layout.spacing = 8f;
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        Image borderFrame = CreateOverlayImage("BorderFrame", bandRt, view.BorderFrame);
        borderFrame.color = Palette.BorderHot;

        var underlineGo = new GameObject("Underline", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
        RectTransform underlineRt = underlineGo.GetComponent<RectTransform>();
        underlineRt.SetParent(bandRt, false);
        underlineRt.anchorMin = new Vector2(0f, 0f);
        underlineRt.anchorMax = new Vector2(1f, 0f);
        underlineRt.pivot = new Vector2(0.5f, 0f);
        underlineRt.offsetMin = Vector2.zero;
        underlineRt.offsetMax = new Vector2(0f, 1f);
        underlineGo.GetComponent<LayoutElement>().ignoreLayout = true;
        Image underline = underlineGo.GetComponent<Image>();
        underline.color = Palette.BorderHot;
        underline.raycastTarget = false;

        // Top row: QUOTA & REWARDS header + DAYS LEFT badge.
        RectTransform headerRow = CreateLayoutRow("HeaderRow", bandRt, 28f);
        TextMeshProUGUI title = CreateQuotaText("PerformanceTitle", headerRow, view.PerformanceTitle,
            view.PerformanceTitle.fontSize, FontStyles.Bold, TextAlignmentOptions.MidlineLeft);
        RectTransform titleRt = title.rectTransform;
        titleRt.anchorMin = Vector2.zero;
        titleRt.anchorMax = Vector2.one;
        titleRt.offsetMin = Vector2.zero;
        titleRt.offsetMax = new Vector2(-194f, 0f);

        var daysGo = new GameObject("DaysStatusBand", typeof(RectTransform), typeof(Image));
        RectTransform daysRt = daysGo.GetComponent<RectTransform>();
        daysRt.SetParent(headerRow, false);
        daysRt.anchorMin = new Vector2(1f, 0.5f);
        daysRt.anchorMax = new Vector2(1f, 0.5f);
        daysRt.pivot = new Vector2(1f, 0.5f);
        daysRt.anchoredPosition = Vector2.zero;
        daysRt.sizeDelta = new Vector2(186f, 26f);
        Image daysPlate = daysGo.GetComponent<Image>();
        daysPlate.color = Palette.Alpha(Palette.BgInput, FillBand);
        daysPlate.raycastTarget = false;

        Image roundedSource = _inspector != null ? _inspector.PurchaseBtnRoundedBorder : view.BorderFrame;
        Image daysBorder = CreateOverlayImage("RoundedBorder", daysRt, roundedSource, ignoreLayout: false);
        TextMeshProUGUI daysLabel = CreateQuotaText("CollectionTotal", daysRt, view.PerformanceTitle,
            18f, FontStyles.Bold, TextAlignmentOptions.Center, plainText: true);
        RectTransform daysLabelRt = daysLabel.rectTransform;
        daysLabelRt.anchorMin = Vector2.zero;
        daysLabelRt.anchorMax = Vector2.one;
        daysLabelRt.offsetMin = new Vector2(8f, 0f);
        daysLabelRt.offsetMax = new Vector2(-8f, 0f);

        // Progress caption + $Fulfilled / $Quota row.
        RectTransform progressRow = CreateLayoutRow("QuotaProgressRow", bandRt, 26f);
        TextMeshProUGUI caption = CreateQuotaText("Label", progressRow, view.PerformanceTitle,
            19f, FontStyles.Normal, TextAlignmentOptions.MidlineLeft, plainText: true);
        RectTransform captionRt = caption.rectTransform;
        captionRt.anchorMin = new Vector2(0f, 0f);
        captionRt.anchorMax = new Vector2(0.58f, 1f);
        captionRt.offsetMin = Vector2.zero;
        captionRt.offsetMax = new Vector2(-8f, 0f);

        TextMeshProUGUI progressValue = CreateQuotaText("CollectionTotal", progressRow, view.PerformanceTitle,
            22f, FontStyles.Bold, TextAlignmentOptions.MidlineRight, plainText: true);
        RectTransform valueRt = progressValue.rectTransform;
        valueRt.anchorMin = new Vector2(0.58f, 0f);
        valueRt.anchorMax = new Vector2(1f, 1f);
        valueRt.offsetMin = new Vector2(8f, 0f);
        valueRt.offsetMax = Vector2.zero;

        // Visual quota fill bar (ProgBg / ProgFill match Shell's RankCell meter hierarchy).
        Sprite solidSprite = _shell != null && _shell.ProgFill != null ? _shell.ProgFill.sprite : null;
        var progBgGo = new GameObject("ProgBg", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
        RectTransform progBgRt = progBgGo.GetComponent<RectTransform>();
        progBgRt.SetParent(bandRt, false);
        LayoutElement progLe = progBgGo.GetComponent<LayoutElement>();
        progLe.minHeight = 10f;
        progLe.preferredHeight = 10f;
        Image progBg = progBgGo.GetComponent<Image>();
        progBg.sprite = solidSprite;
        progBg.color = Palette.ScrollTrack;
        progBg.raycastTarget = false;

        var progFillGo = new GameObject("ProgFill", typeof(RectTransform), typeof(Image));
        RectTransform progFillRt = progFillGo.GetComponent<RectTransform>();
        progFillRt.SetParent(progBgRt, false);
        Stretch(progFillRt);
        Image progFill = progFillGo.GetComponent<Image>();
        progFill.sprite = solidSprite;
        progFill.type = Image.Type.Filled;
        progFill.fillMethod = Image.FillMethod.Horizontal;
        progFill.fillOrigin = (int)Image.OriginHorizontal.Left;
        progFill.fillAmount = 0f;
        progFill.color = Palette.Accent;
        progFill.raycastTarget = false;

        // Optional MonitorTakeover reward rows cloned from EmployeeFile's authored PerformanceRow_ template.
        PerformanceRowView unlockRow = CloneQuotaRewardRow(view.PerformanceRowTemplate, bandRt, "PerformanceRow_quota_unlock");
        PerformanceRowView grantRow = CloneQuotaRewardRow(view.PerformanceRowTemplate, bandRt, "PerformanceRow_quota_grant");

        PlayerMenuBinder.ApplyRuntimeFont(bandGo);

        _quotaCardOwner = view;
        _quotaCardView = new QuotaCardView
        {
            Root = bandRt,
            Plate = plate,
            BorderFrame = borderFrame,
            Underline = underline,
            Title = title,
            DaysPlate = daysPlate,
            DaysBorder = daysBorder,
            DaysLabel = daysLabel,
            QuotaCaption = caption,
            ProgressValue = progressValue,
            ProgBg = progBg,
            ProgFill = progFill,
            UnlockRow = unlockRow,
            GrantRow = grantRow
        };
        return _quotaCardView;
    }

    private static RectTransform CreateLayoutRow(string name, Transform parent, float height)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(LayoutElement));
        RectTransform rt = go.GetComponent<RectTransform>();
        rt.SetParent(parent, false);
        LayoutElement le = go.GetComponent<LayoutElement>();
        le.minHeight = height;
        le.preferredHeight = height;
        return rt;
    }

    private static Image CreateOverlayImage(string name, Transform parent, Image template, bool ignoreLayout = true)
    {
        var go = ignoreLayout
            ? new GameObject(name, typeof(RectTransform), typeof(Image), typeof(LayoutElement))
            : new GameObject(name, typeof(RectTransform), typeof(Image));
        RectTransform rt = go.GetComponent<RectTransform>();
        rt.SetParent(parent, false);
        Stretch(rt);
        if (ignoreLayout)
            go.GetComponent<LayoutElement>().ignoreLayout = true;
        Image img = go.GetComponent<Image>();
        if (template != null)
        {
            img.sprite = template.sprite;
            img.type = template.type;
            img.pixelsPerUnitMultiplier = template.pixelsPerUnitMultiplier;
        }
        img.raycastTarget = false;
        return img;
    }

    private static TextMeshProUGUI CreateQuotaText(
        string name,
        Transform parent,
        TextMeshProUGUI fontSource,
        float fontSize,
        FontStyles style,
        TextAlignmentOptions alignment,
        bool plainText = false)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
        RectTransform rt = go.GetComponent<RectTransform>();
        rt.SetParent(parent, false);
        TextMeshProUGUI text = go.GetComponent<TextMeshProUGUI>();
        if (fontSource != null)
        {
            text.font = fontSource.font;
            text.fontSharedMaterial = fontSource.fontSharedMaterial;
            text.characterSpacing = fontSource.characterSpacing;
        }
        text.fontSize = fontSize;
        text.fontStyle = style;
        text.alignment = alignment;
        text.enableWordWrapping = false;
        text.overflowMode = TextOverflowModes.Ellipsis;
        text.richText = !plainText;
        text.parseCtrlCharacters = !plainText;
        text.raycastTarget = false;
        return text;
    }

    private static PerformanceRowView CloneQuotaRewardRow(Transform template, Transform parent, string name)
    {
        GameObject clone = Object.Instantiate(template.gameObject, parent, false);
        clone.name = name;
        clone.SetActive(false);
        PlayerMenuBinder.Prepare(clone, null);
        return new PerformanceRowView(clone.transform);
    }

    private static void RenderEmployeePerformanceRecord()
    {
        EmployeeFileView view = _employeeFileUi;
        if (view == null)
            return;

        EnsureRecordTemplateLists(view);
        ScrollRect recordScroll = view.PerformanceScroll;
        float previousPosition = ScrollPosition(recordScroll);

        EmployeeStatisticsData stats = EmployeeStatistics.CurrentSnapshot;

        view.PerformanceTitle.text = "PERFORMANCE RECORD";

        // This round's own counters on the header's lower line; hidden when there are none.
        string roundSummary = BuildRoundDeltaSummary(EmployeeStatistics.CurrentRoundSnapshot);
        if (roundSummary != null)
            view.PerformanceRoundSummary.text = roundSummary;
        view.PerformanceRoundSummary.gameObject.SetActive(roundSummary != null);

        // The record is themed clusters inside a scroll strip: the list can grow, and W/S walks
        // it (#255). A collapsed cluster shows its header only.
        PerformanceCluster[] clusters = BuildPerformanceClusters(stats);
        int rowCount = 0;
        for (int c = 0; c < clusters.Length; c++)
        {
            if (_expandedRecordSections.Contains(clusters[c].Title))
                rowCount += clusters[c].Stats.Length;
        }

        IReadOnlyList<RecordSectionView> sections =
            _recordSectionList.Show(clusters.Length, t => new RecordSectionView(t));
        IReadOnlyList<PerformanceRowView> rows =
            _performanceRowList.Show(rowCount, t => new PerformanceRowView(t));

        // Each template's clones sit after that template, so sections and rows arrive in two runs.
        // Moving every shown item to the end in reading order puts each section directly above its
        // own rows; the inactive templates and spare clones stay ahead, where the layout skips them.
        int focusRow = 0;
        int r = 0;
        for (int c = 0; c < clusters.Length; c++)
        {
            string title = clusters[c].Title;
            bool expanded = _expandedRecordSections.Contains(title);
            _recordSectionList.Name(c, title);
            sections[c].Rect.SetAsLastSibling();
            BindRecordSection(sections[c], title, clusters[c].Stats.Length, expanded, focusRow++, recordScroll);
            if (!expanded) continue;

            PerformanceStat[] entries = clusters[c].Stats;
            for (int s = 0; s < entries.Length; s++, r++)
            {
                _performanceRowList.Name(r, entries[s].Key);
                rows[r].Rect.SetAsLastSibling();
                BindPerformanceRow(rows[r], entries[s], focusRow++, recordScroll);
            }
        }

        // The leaders and the section re-anchor need final rects. The root's layout group sizes the
        // pinned quota card and the scroll strip; Viewport carries no layout controller, so the
        // content's own group (which sizes the rows) needs its own pass.
        LayoutRebuilder.ForceRebuildLayoutImmediate(view.Rect);
        LayoutRebuilder.ForceRebuildLayoutImmediate(view.Content);
        if (_quotaCardView != null)
        {
            if (_quotaCardView.UnlockRow.Root.activeSelf)
                SizeRecordLeader(_quotaCardView.UnlockRow);
            if (_quotaCardView.GrantRow.Root.activeSelf)
                SizeRecordLeader(_quotaCardView.GrantRow);
        }
        for (int i = 0; i < rows.Count; i++)
            SizeRecordLeader(rows[i]);

        // A section toggle keeps the clicked header where it was on screen.
        if (_recordAnchorTitle != null)
        {
            for (int c = 0; c < clusters.Length; c++)
            {
                if (clusters[c].Title == _recordAnchorTitle)
                {
                    _recordRestoreY = Mathf.Max(0f, RecordTopInContent(sections[c].Rect) - _recordAnchorOffset);
                    break;
                }
            }

            float overflow = Mathf.Max(0f, view.Content.rect.height - recordScroll.viewport.rect.height);
            previousPosition = overflow <= 1f ? 1f : 1f - Mathf.Clamp01(_recordRestoreY / overflow);
            _recordAnchorTitle = null;
        }
        RestoreScroll(recordScroll, previousPosition);
    }

    private static void EnsureRecordTemplateLists(EmployeeFileView view)
    {
        if (_recordSectionList == null || _recordSectionList.Template != view.RecordSectionTemplate)
            _recordSectionList = new TemplateList<RecordSectionView>(view.RecordSectionTemplate);

        if (_performanceRowList == null || _performanceRowList.Template != view.PerformanceRowTemplate)
        {
            _performanceRowList = new TemplateList<PerformanceRowView>(view.PerformanceRowTemplate);
            var label = PlayerMenuResolver.Find(view.PerformanceRowTemplate, PlayerMenuPaths.PerformanceRow.Label)
                as RectTransform;
            _recordLabelAnchorMinY = label != null ? label.anchorMin.y : 0f;
        }
    }

    // Distance from the content's top edge to the item's top edge. The content's layout group
    // anchors every child to that edge, so the item's top offset is exactly that distance.
    private static float RecordTopInContent(RectTransform item) => -item.offsetMax.y;

    private static void BindRecordSection(
        RecordSectionView section, string title, int statCount, bool expanded, int row, ScrollRect scroller)
    {
        section.Label.text = title;
        // The count stands in for the hidden rows, so only a collapsed section shows it.
        section.StatCount.text = expanded ? string.Empty : statCount + " STATS";
        section.Chevron.localRotation = Quaternion.Euler(0f, 0f,
            expanded ? RecordChevronExpanded : RecordChevronCollapsed);

        RectTransform rect = section.Rect;
        Button button = section.RootButton;
        button.onClick.RemoveAllListeners();
        button.onClick.AddListener(() =>
        {
            _recordAnchorTitle = title;
            RectTransform content = scroller != null ? scroller.content : null;
            _recordAnchorOffset = RecordTopInContent(rect) - (content != null ? content.anchoredPosition.y : 0f);
            if (!_expandedRecordSections.Remove(title)) _expandedRecordSections.Add(title);
            MenuAudio.PlayClick();
            showEmployeeFile();
        });
        RegisterFocusTarget("record:" + title, rect, button, row, 0, scroller);
    }

    private static Color BindPerformanceRowContent(PerformanceRowView row, PerformanceStat stat, int index)
    {
        // Alternate rows carry a faint plate; the rest sit on the strip's own wash, and
        // the dotted leader carries the eye from name to value across either.
        Color plate = index % 2 == 0 ? Palette.Alpha(Palette.BgRow, FillGhost) : Palette.Transparent;
        row.RootImage.color = plate;
        row.RecordRail.color = Palette.BorderHot;

        // Icon keys are the upgrade glyphs; a key that does not resolve shows an ASCII marker,
        // never a missing-texture box.
        Texture2D texture = LoadUpgradeIconTexture(stat.IconKey);
        bool hasIcon = texture != null;
        row.Icon.texture = texture;
        row.Icon.gameObject.SetActive(hasIcon);
        if (!hasIcon) row.IconMarker.text = ">";
        row.IconMarker.gameObject.SetActive(!hasIcon);

        // A plain-text row (host-sent text) prints any tag or escape such as \n in it as written; every
        // other row keeps the prefab's rich text and control-character parsing. Clones are reused, so
        // every bind sets both ways.
        row.Value.richText = !stat.PlainText;
        row.Context.richText = !stat.PlainText;
        row.Value.parseCtrlCharacters = !stat.PlainText;
        row.Context.parseCtrlCharacters = !stat.PlainText;
        row.Label.text = stat.Label;
        bool hasContext = !string.IsNullOrEmpty(stat.Context);
        RectTransform labelRt = row.Label.rectTransform;
        labelRt.anchorMin = new Vector2(labelRt.anchorMin.x,
            hasContext ? RecordLabelContextAnchorY : _recordLabelAnchorMinY);
        if (hasContext) row.Context.text = stat.Context;
        row.Context.gameObject.SetActive(hasContext);
        row.Value.text = stat.Value;
        // Sized once the layout has given the row its width (SizeRecordLeader).
        row.Leader.gameObject.SetActive(false);
        return plate;
    }

    private static void BindPerformanceRow(PerformanceRowView row, PerformanceStat stat, int index, ScrollRect scroller)
    {
        Color plate = BindPerformanceRowContent(row, stat, index);

        // Readable, not actionable: no Button, so ENTER on a record row is a deny rather than a
        // silent nothing, and W/S still scrolls it into view. The row has no focus ring, so focus
        // lifts the plate to the row hover fill and paints the rail in the ring's gold.
        RegisterFocusTarget(stat.Key, row.Rect, null, index, 0, scroller, focused =>
        {
            row.RootImage.color = focused ? Palette.BgRowHover : plate;
            row.RecordRail.color = focused ? Palette.Alpha(Palette.Gold, FillOpaque) : Palette.BorderHot;
        });
    }

    /// <summary>
    /// The Muted dotted leader from the end of a record row's name to the start of its value. The
    /// dot count comes from the row width less both texts' preferred widths, so it neither runs
    /// under the value nor stops short; under three dots it stays hidden. Assumes the label is
    /// anchored at the row's left edge and the value at its right edge (as authored).
    /// </summary>
    private static void SizeRecordLeader(PerformanceRowView row)
    {
        TMP_Text leader = row.Leader;
        float rowWidth = row.Rect.rect.width;
        if (rowWidth <= 0f) return;

        TMP_Text label = row.Label;
        TMP_Text value = row.Value;
        RectTransform labelRt = label.rectTransform;
        RectTransform valueRt = value.rectTransform;
        float labelRoom = rowWidth * (labelRt.anchorMax.x - labelRt.anchorMin.x) + labelRt.offsetMax.x - labelRt.offsetMin.x;
        float valueRoom = rowWidth * (valueRt.anchorMax.x - valueRt.anchorMin.x) + valueRt.offsetMax.x - valueRt.offsetMin.x;
        float left = labelRt.offsetMin.x + Mathf.Min(label.GetPreferredValues(label.text).x, labelRoom) + Space2;
        float right = -valueRt.offsetMax.x + Mathf.Min(value.GetPreferredValues(value.text).x, valueRoom) + Space2;

        // Measured live: the prefab ships the leader inactive, and an inactive label may never have
        // initialised its text state.
        leader.gameObject.SetActive(true);
        float dotWidth = leader.GetPreferredValues(RecordLeaderSample).x / RecordLeaderSample.Length;
        int dots = dotWidth > 0f ? Mathf.FloorToInt((rowWidth - left - right) / dotWidth) : 0;
        if (dots < 3)
        {
            leader.gameObject.SetActive(false);
            return;
        }

        leader.text = new string('.', dots);
        RectTransform leaderRt = leader.rectTransform;
        leaderRt.anchorMin = new Vector2(0f, labelRt.anchorMin.y);
        leaderRt.anchorMax = new Vector2(1f, labelRt.anchorMax.y);
        leaderRt.offsetMin = new Vector2(left, labelRt.offsetMin.y);
        leaderRt.offsetMax = new Vector2(-right, labelRt.offsetMax.y);
    }

    private static void RenderEmployeeFileInspector()
    {
        InspectorView inspector = _inspector;
        if (inspector == null)
            return;

        ResetInspector();
        BindPlayerPreview();
        EnsureEmployeeFileInspectorLists(inspector);

        // COLLECTION and AMMUNITION both grow with content that is defined
        // elsewhere - a new skill tree, a new ammunition family - so they live
        // in a scroll strip below the preview; overflow scrolls instead of
        // drawing past the inspector's bottom edge.
        ScrollRect listScroll = inspector.EmployeeFileScroll;
        listScroll.gameObject.SetActive(true);

        var ghost = GetSkillTreeCollectionCount(UpgradeTree.Ghost);
        var technician = GetSkillTreeCollectionCount(UpgradeTree.Technician);
        var enforcer = GetSkillTreeCollectionCount(UpgradeTree.Enforcer);
        var foreman = GetSkillTreeCollectionCount(UpgradeTree.Foreman);
        var general = GetSkillTreeCollectionCount(UpgradeTree.General);
        var suits = GetSuitCollectionCount();
        var cosmetics = GetCosmeticCollectionCount();
        var emotes = GetEmoteCollectionCount();

        var classPerkRows = new (string label, int owned, int total)[]
        {
            ("GHOST PERKS", ghost.owned, ghost.total),
            ("TECHNICIAN PERKS", technician.owned, technician.total),
            ("ENFORCER PERKS", enforcer.owned, enforcer.total),
            ("FOREMAN PERKS", foreman.owned, foreman.total)
        };
        // The four class rows in both layouts, GENERAL PERKS after them when that tree holds a node.
        var collectionRows = new List<(string label, int owned, int total)>(
            EmployeeFileCollectionRows.PerkRows(classPerkRows, general));
        collectionRows.Add(("SUITS", suits.owned, suits.total));
        if (cosmetics.total > 0)
            collectionRows.Add(("COSMETICS", cosmetics.owned, cosmetics.total));
        if (emotes.total > 0)
            collectionRows.Add(("EMOTES", emotes.owned, emotes.total));

        // The ammo reserve lives in Better Armory, so the families and their balances come across
        // the bridge (#267). Without that plugin the array is empty and the panel stays hidden -
        // there is no ammunition to report on an Upgrades-only install.
        string[] ammoFamilyIds = ArmoryBridge.IsArmoryPresent
            ? ArmoryBridge.GetAmmoFamilyIds()
            : Array.Empty<string>();

        inspector.CollectionTitle.text = "COLLECTION";
        var totals = EmployeeFileCollectionRows.Totals(collectionRows);
        inspector.CollectionTotal.text = totals.owned.ToString("N0") + " / " + totals.total.ToString("N0");

        // D3 (#1523): rows with nothing owned and ammo families at zero reserve are hidden; the title total still counts every candidate row.
        EmployeeFileCollectionRows.KeepOwned(collectionRows);
        bool hasCollection = collectionRows.Count > 0;

        // With nothing owned at all, one entry-less row binds as the dim NONE line so the
        // category never reads blank.
        int inspectorRow = 10000;
        IReadOnlyList<CollectionRowView> rows =
            _collectionRowList.Show(hasCollection ? collectionRows.Count : 1, t => new CollectionRowView(t));
        for (int i = 0; i < rows.Count; i++)
        {
            _collectionRowList.Name(i, i.ToString());
            CollectionRowView rowView = rows[i];
            BindEmployeeCollectionRow(rowView, hasCollection ? collectionRows[i] : default);
            if (hasCollection)
            {
                RegisterFocusTarget("inspector:collection:" + i, rowView.Rect, null, inspectorRow++, 0, listScroll, focused =>
                {
                    rowView.Label.color = focused ? Palette.Gold : Palette.Alpha(Palette.Body, 1f);
                    MarkHudSurfaceDirty();
                });
            }
        }

        bool showAmmunition = ArmoryBridge.IsArmoryPresent && ammoFamilyIds.Length > 0;
        inspector.AmmunitionPanel.gameObject.SetActive(showAmmunition);
        if (showAmmunition)
        {
            inspector.AmmunitionTitle.text = "AMMUNITION";
            _stockedAmmo.Clear();
            for (int i = 0; i < ammoFamilyIds.Length; i++)
                _stockedAmmo.Add((i, ArmoryBridge.GetAmmoFamilyReserve(ammoFamilyIds[i])));
            EmployeeFileCollectionRows.KeepStockedAmmo(_stockedAmmo);
            bool hasAmmo = _stockedAmmo.Count > 0;
            // As COLLECTION: with no family in stock, one dim NONE line.
            IReadOnlyList<AmmoSummaryRowView> ammoRows =
                _ammoSummaryRowList.Show(hasAmmo ? _stockedAmmo.Count : 1, t => new AmmoSummaryRowView(t));
            for (int i = 0; i < ammoRows.Count; i++)
            {
                _ammoSummaryRowList.Name(i, i.ToString());
                AmmoSummaryRowView ammoView = ammoRows[i];
                BindEmployeeAmmoRow(
                    ammoView,
                    hasAmmo ? ArmoryBridge.GetAmmoFamilyLabel(ammoFamilyIds[_stockedAmmo[i].index]) : string.Empty,
                    hasAmmo ? _stockedAmmo[i].reserve : 0);
                if (hasAmmo)
                {
                    RegisterFocusTarget("inspector:ammo:" + i, ammoView.Rect, null, inspectorRow++, 0, listScroll, focused =>
                    {
                        ammoView.Label.color = focused ? Palette.Gold : Palette.Alpha(Palette.Body, 1f);
                        MarkHudSurfaceDirty();
                    });
                }
            }
        }
        else
        {
            _ammoSummaryRowList.Show(0, t => new AmmoSummaryRowView(t));
        }

        LayoutRebuilder.ForceRebuildLayoutImmediate(listScroll.content);
        float contentHeight = LayoutUtility.GetPreferredHeight(listScroll.content);
        if (contentHeight <= 0f)
            contentHeight = listScroll.content.rect.height;
        FinalizeInspectorLayout(InspectorLayoutMode.EmployeeFile, contentHeight);

        // showEmployeeFile commits focus after this renderer, so the reset has
        // to yield to a pending focus restore rather than re-pin over it.
        ResetScrollForRebuild(listScroll, listScroll.content);
    }

    private static void EnsureEmployeeFileInspectorLists(InspectorView inspector)
    {
        if (_collectionRowList == null || _collectionRowList.Template != inspector.CollectionRowTemplate)
            _collectionRowList = new TemplateList<CollectionRowView>(inspector.CollectionRowTemplate);
        if (_ammoSummaryRowList == null || _ammoSummaryRowList.Template != inspector.AmmoSummaryRowTemplate)
            _ammoSummaryRowList = new TemplateList<AmmoSummaryRowView>(inspector.AmmoSummaryRowTemplate);
    }

    // An entry with nothing owned binds as the dim NONE line. Pooled clones move between the two,
    // so each bind writes the label colour, the count and the bar's visibility; the bar, fill and
    // count colours are never changed, so the template tint stands.
    private static void BindEmployeeCollectionRow(CollectionRowView row, (string label, int owned, int total) entry)
    {
        int owned = Mathf.Max(0, entry.owned);
        int total = Mathf.Max(0, entry.total);
        bool hasOwned = owned > 0;
        row.Label.text = hasOwned ? entry.label : "NONE";
        row.Label.color = hasOwned ? Palette.Alpha(Palette.Body, 1f) : Palette.Dim;
        row.Count.text = hasOwned ? owned.ToString("N0") + " / " + total.ToString("N0") : string.Empty;
        // CollectionFill is the bar's child, so this shows or hides both.
        row.CollectionBar.gameObject.SetActive(hasOwned);
        // The owned share; the bar's own plate shows the remainder.
        row.CollectionFill.fillAmount = total > 0 ? Mathf.Clamp01((float)owned / total) : 0f;
    }

    // A zero reserve binds as the dim NONE line, without its bullet; see BindEmployeeCollectionRow.
    private static void BindEmployeeAmmoRow(AmmoSummaryRowView row, string labelText, int amount)
    {
        int reserve = Mathf.Max(0, amount);
        bool hasReserve = reserve > 0;
        row.Bullet.gameObject.SetActive(hasReserve);
        row.Label.text = hasReserve ? labelText : "NONE";
        row.Label.color = hasReserve ? Palette.Alpha(Palette.Body, 1f) : Palette.Dim;
        row.Amount.text = hasReserve ? reserve.ToString("N0") : string.Empty;
        row.Amount.color = reserve > 0 ? Palette.Primary : Palette.Muted;
    }
}
