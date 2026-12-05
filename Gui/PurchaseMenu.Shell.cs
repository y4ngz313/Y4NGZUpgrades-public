using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Y4NGZUpgrades.UITheme;
using Object = UnityEngine.Object;

namespace Y4NGZUpgrades.Gui;

// #1614: the menu frame is the authored PlayerMenuShell prefab (PlayerMenuBundle). This part opens it
// in the contract's instantiate order, binds the header, the rail and the five views, and owns the
// popup layer's notice card and hover caption. The views are plain C# objects that MenuController's
// reflective sweep never sees, so ReleaseViews drops them on every teardown route.
public partial class PurchaseMenu
{
    // - Views of the open shell (the section renderers bind into these) -
    internal static ShellView _shell;
    internal static InspectorView _inspector;
    internal static EmployeeFileView _employeeFileUi;
    internal static PlayerMenuPool<TreeNodeLargeView> _treeNodeLargePool;
    internal static PlayerMenuPool<TreeNodeSmallView> _treeNodeSmallPool;
    internal static PlayerMenuPool<TreeTabView> _treeTabPool;
    // The drawn tree's line segments: clones of each layer's Line_ template, kept in place.
    private static TemplateList<TreeLineView> _dimLines;
    private static TemplateList<TreeLineView> _litLines;
    internal static PlayerMenuPool<ListRowView> _listRowPool;
    internal static PlayerMenuPool<CosmeticCardView> _cosmeticCardPool;

    // One RailItem per visible section, parallel to _visibleSections. readonly, so the reflective
    // sweep leaves it alone; ReleaseViews and BuildModeRail own emptying it.
    private static readonly List<RailItemView> _railItems = new List<RailItemView>();

    // The rail section (or non-rail view) on screen, so SectionSwitch plays on a real switch and not
    // on the rebuild a purchase, a tab or a filter makes inside the same section.
    private static object _shownSectionMarker;

    // Rank bar elements
    private static TMP_Text         _rankNameText;
    private static TMP_Text         _rankXpText;
    private static Image            _rankFillBar;

    private const string MenuUnavailableTitle = "Y4NGZ menu unavailable";

    public static void initMenu()
    {
        if (_root != null) return;
        // A missing or incomplete bundle keeps the menu closed: no root, cursor and input untouched,
        // no code-drawn fallback. The bundle logged the full reason once.
        if (!PlayerMenuBundle.TryEnsureLoaded(out _))
        {
            HUDManager.Instance?.DisplayTip(MenuUnavailableTitle,
                PlayerMenuBundle.BundleName + " is missing or incomplete. See the BepInEx log.", isWarning: true);
            return;
        }
        Plugin.ExtendedLogging("Building Y4NGZ Menu from " + PlayerMenuBundle.BundleName);

        InstallThemeHook();
        InstallCatalogHook();
        // MenuController's reflective teardown only clears Unity-object statics, so a close
        // taken from the Augments catalog would otherwise leave this set for the next open.
        _augmentsActive = false;
        _cosmeticState = CosmeticStateService.Capture();
        BuildShell();
        // Before the controller starts the open, so the theme's intro can replace the stock fade.
        BindHudSurface(_root);
        // A theme's bind may widen the Panel: the shell is laid out for it before the first section is drawn.
        ApplyPanelWidth();
        MenuController controller = _root.AddComponent<MenuController>();
        controller.Init(_root, _shell.RootAnimator, _shell.Panel, new[]
        {
            _shell.EmployeeFileViewGroup, _shell.ListViewGroup, _shell.DetailViewGroup,
            _shell.TradeViewGroup, _shell.PlayerLevelViewGroup,
        });

        OpenCursor();
        try
        {
            showEmployeeFile();
        }
        finally
        {
            // Open fires last, once the first section is built (contract: instantiate order, step 8).
            controller.PlayOpen();
        }
    }

    // The whole menu binds palette colours when it is built, so the only way to re-theme it
    // correctly is to rebuild it. Reached mainly through the in-menu theme picker, and also through
    // ConfigurationManager's F1 overlay; both change the theme without closing this menu. Destroy is
    // deferred, so the stale controller is superseded first or its OnDisable would clear the latch
    // and open flag the rebuilt menu just set.
    private static void OnUiThemeChanged(HudColorPreset preset)
    {
        if (_root == null || _rebuildingForTheme) return;

        Action restore = _activeView;
        _rebuildingForTheme = true;
        try
        {
            GameObject stale = _root;
            _root = null;
            if (stale != null)
            {
                // The theme restores the stock view before the old root goes; initMenu binds the new one.
                UnbindHudSurface(stale);
                stale.GetComponent<MenuController>()?.Supersede();
                ReleaseViews();
                Object.Destroy(stale);
            }

            initMenu();
            restore?.Invoke();
        }
        catch (Exception e)
        {
            Plugin.CustomLogger?.LogError($"[PMenu] Theme rebuild failed: {e}");
        }
        finally
        {
            // The superseded controller skipped its release because the replacement re-claims the
            // station HUD in OpenCursor; with no live replacement (bundle unavailable, build threw)
            // nothing would, so release it here. A successful rebuild keeps the claim, no flicker.
            OptionalStationHudHold.AfterRebuild(_root != null && _root.GetComponent<MenuController>() != null);
            _rebuildingForTheme = false;
        }
    }

    /// <summary>
    /// Drops every view, pool and popup handle of the shell. Called from MenuController's close and
    /// OnDisable and from the theme rebuild's teardown; the GameObjects die with the shell root.
    /// </summary>
    internal static void ReleaseViews()
    {
        _shell = null;
        _inspector = null;
        _employeeFileUi = null;
        _treeNodeLargePool = null;
        _treeNodeSmallPool = null;
        _treeTabPool = null;
        _dimLines = null;
        _litLines = null;
        _listRowPool = null;
        _cosmeticCardPool = null;
        _railItems.Clear();
        _shownSectionMarker = null;
        _popup = null;
        _popupModal = false;
        _tooltip = null;
        _themePicker = null;
        _themeRows = null;
        ReleaseSkillTreeViews();
        ReleaseInspectorViews();
        ReleaseEmployeeFileViews();
    }

    /// <summary>True when <paramref name="root"/> is the open shell's root, so the teardown of a
    /// stale root leaves the views of a newer menu alone.</summary>
    internal static bool IsShellRoot(GameObject root) =>
        _shell != null && root != null && ReferenceEquals(_shell.Root, root);

    // Contract "Instantiate order for P1b", steps 2-5: the shell with ReduceMotion and the fitted
    // Panel scale, the header in place, the rail, then the inspector and the Employee File centre.
    private static void BuildShell()
    {
        ShellView shell = PlayerMenuBinder.InstantiateShell();
        try
        {
            _shell = shell;
            _root = shell.Root;
            _shownSectionMarker = null;
            PlayerMenuBinder.SetReduceMotion(shell.RootAnimator, Plugin.ReduceMenuMotion?.Value ?? false);
            shell.RootGroup.interactable = true;
            shell.RootGroup.blocksRaycasts = true;
            shell.Panel.localScale = Vector3.one * FittedMenuScale(shell.Rect, shell.Panel);
            // Tells a HUD theme that this shell lays its columns out for a wider Panel (PlayerMenuReflow.Marker).
            new GameObject(PlayerMenuReflow.Marker, typeof(RectTransform)).transform.SetParent(shell.Panel, false);
            _reflowWidth = PlayerMenuReflow.AuthoredWidth;

            _listView = shell.ListView.gameObject;
            _detailView = shell.DetailView.gameObject;
            _tradeView = shell.TradeView.gameObject;
            _playerLevelView = shell.PlayerLevelView.gameObject;
            _employeeFileView = shell.EmployeeFileView.gameObject;
            _cosScrollRect = shell.CosScroll;
            _cosScrollContent = shell.CosScrollContent;
            _currencyText = shell.Currency;
            _rankNameText = shell.RankName;
            _rankXpText = shell.RankXp;
            _rankFillBar = shell.ProgFill;
            _footerHint = shell.Hint;
            _employeeFileButton = shell.EmployeeFileCell;
            _modeRail = shell.ModeRail.gameObject;

            BindHeader(shell);
            SetFooterHint(HintDefault);
            BuildModeRail();

            _inspector = PlayerMenuBinder.Instantiate(PlayerMenuPaths.Inspector.Address, shell.DetailView,
                t => new InspectorView(t));
            Stretch(_inspector.Rect);
            _employeeFileUi = PlayerMenuBinder.Instantiate(PlayerMenuPaths.EmployeeFile.Address, shell.EmployeeFileView,
                t => new EmployeeFileView(t));
            Stretch(_employeeFileUi.Rect);

            Transform shellRoot = shell.Root.transform;
            _treeNodeLargePool = new PlayerMenuPool<TreeNodeLargeView>(PlayerMenuPaths.TreeNodeLarge.Address, shellRoot,
                t => new TreeNodeLargeView(t));
            _treeNodeSmallPool = new PlayerMenuPool<TreeNodeSmallView>(PlayerMenuPaths.TreeNodeSmall.Address, shellRoot,
                t => new TreeNodeSmallView(t));
            _treeTabPool = new PlayerMenuPool<TreeTabView>(PlayerMenuPaths.TreeTab.Address, shellRoot,
                t => new TreeTabView(t));
            _dimLines = new TemplateList<TreeLineView>(shell.DimLineTemplate);
            _litLines = new TemplateList<TreeLineView>(shell.LitLineTemplate);
            _listRowPool = new PlayerMenuPool<ListRowView>(PlayerMenuPaths.ListRow.Address, shellRoot,
                t => new ListRowView(t));
            _cosmeticCardPool = new PlayerMenuPool<CosmeticCardView>(PlayerMenuPaths.CosmeticCard.Address, shellRoot,
                t => new CosmeticCardView(t));
            // The UPGRADES viewport's wheel scrolls the tile grid, which has no ScrollRect (#806 P2).
            shell.UpgradesViewport.gameObject.AddComponent<PlayerMenuWheelRelay>().Scrolled = OnTileGridWheel;

            RenderInspectorPlaceholder("EMPLOYEE PREVIEW", "Select a perk, suit, cosmetic, emote, or crew trade.");
        }
        catch
        {
            // A half-bound shell must not hold the _root guard closed for the next open.
            ReleaseViews();
            _root = null;
            if (shell.Root != null) Object.Destroy(shell.Root);
            throw;
        }
    }

    private static void Stretch(RectTransform rect)
    {
        if (rect == null) return;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }

    // - Header: the cells are bound in place; nothing is instantiated there -
    private static void BindHeader(ShellView shell)
    {
        string playerName = StartOfRound.Instance?.localPlayerController?.playerUsername ?? "EMPLOYEE";

        _employeeFileButton.onClick.AddListener(() =>
        {
            MenuAudio.PlayNav();
            _selectedCosmeticForPurchase = null;
            _selectedEmoteForPurchase = null;
            _previewingEmote = null;
            StopEmotePreview();
            showEmployeeFile();
        });
        _employeeFileButton.interactable = true;
        shell.FileTitle.text = "EMPLOYEE FILE";
        shell.PlayerName.text = "PLAYER: " + playerName.ToUpperInvariant();

        shell.CloseBtn.onClick.AddListener(() =>
        {
            // CloseMenu plays the exit sound for every close path.
            _root?.GetComponent<MenuController>()?.CloseMenu();
        });

        // Y4NGZUI picks the theme on its own settings page, so the button exists only for another
        // preset owner (#1523).
        bool themePicker = ThemePickerOffered;
        shell.ThemeButton.gameObject.SetActive(themePicker);
        if (themePicker)
            shell.ThemeButton.onClick.AddListener(ToggleThemeDropdown);

        RefreshCurrencyDisplay();
        RefreshRankDisplay();
    }

    private static void RefreshRankDisplay()
    {
        if (_rankNameText == null) return;

        string name = ProgressionApi.RankName;
        int rankIndex = ProgressionApi.RankIndex;
        int totalRanks = RankCatalog.Count;
        int rankXp = ProgressionApi.RankXp;
        RankDefinition rank = RankCatalog.GetRank(rankXp);
        float progress = Mathf.Clamp01(ProgressionApi.RankProgress);

        // RankIndex is 0-based (Applicant is index 0); the player-facing level is 1-based. The level
        // shares the name's line and size; only the dim ink sets it apart.
        _rankNameText.text = name.ToUpperInvariant() + "  "
            + ColorTag(Palette.Dim, "LEVEL " + (rankIndex + 1));
        if (_rankXpText != null)
        {
            bool maxRank = rankIndex >= totalRanks - 1;
            _rankXpText.text = maxRank
                ? "MAX RANK"
                : $"NEXT RANK: {Mathf.Max(0, rank.EndXp - rankXp)} XP";
        }
        BxpAvailable = true;
        BxpCurrentLevel = rankIndex;
        BxpTotalLevels = totalRanks;
        BxpCurrentName = name;
        BxpTotal = rankXp;

        if (_rankFillBar != null)
            _rankFillBar.fillAmount = progress;

        NotifyRankChanged();
    }

    // - Rail: one RailItem per visible section, in Sections order -
    private static void BuildModeRail()
    {
        RefreshVisibleSections();
        for (int i = 0; i < _railItems.Count; i++)
        {
            GameObject old = _railItems[i].Root;
            if (old == null) continue;
            // Out of the rail's layout group at once; the destroy itself is deferred.
            old.SetActive(false);
            Object.Destroy(old);
        }
        _railItems.Clear();
        if (_shell == null || _shell.ModeRail == null) return;

        for (int i = 0; i < _visibleSections.Count; i++)
        {
            SectionDef section = _visibleSections[i];
            RailItemView item = PlayerMenuBinder.Instantiate(PlayerMenuPaths.RailItem.Address, _shell.ModeRail,
                t => new RailItemView(t));
            item.Root.name = "Mode_" + section.Label;
            item.Label.text = section.Label;
            item.ModeIcon.sprite = PlayerMenuBundle.Sprite(section.IconSprite);
            item.RootButton.interactable = true;

            int captured = i;
            item.RootButton.onClick.AddListener(() => ShowSection(captured));
            _railItems.Add(item);
        }
    }

    /// <summary>
    /// Re-derives the rail from a fresh availability snapshot. A provider that finishes loading
    /// after the menu opened, or a catalog re-registration that adds or empties the Augments
    /// section (#435), changes which rows the rail should offer without a reopen.
    /// </summary>
    private static void RebuildModeRail()
    {
        if (_modeRail == null || _shell == null) return;
        MarkHudSurfaceDirty();
        BuildModeRail();
        UpdateNavTabs(_activeSectionView);
    }

    // - Views -
    private static void ShowView(GameObject view)
    {
        // Any view entry, including a keyboard section change, closes the theme
        // dropdown; the section's own nav sound covers it.
        CloseThemeDropdown();
        HideTooltip();
        MarkHudSurfaceDirty();
        if (_employeeFileView != null)
            _employeeFileView.SetActive(view == _employeeFileView);
        if (_listView != null)
            _listView.SetActive(view == _listView);
        // No section reaches the trade view (#1614): it stays as authored, inactive.
        if (_tradeView != null)
            _tradeView.SetActive(false);
        if (_playerLevelView != null)
            _playerLevelView.SetActive(view == _playerLevelView);
        if (_detailView != null)
            _detailView.SetActive(true);
        _activeSectionView = view;
        UpdateNavTabs(view);

        // The SectionSwitch clip owns the five views' alphas.
        int section = ActiveSectionIndex;
        object marker = section >= 0 ? _visibleSections[section] : (object)view;
        if (!ReferenceEquals(marker, _shownSectionMarker))
        {
            _shownSectionMarker = marker;
            if (_shell != null)
                PlayerMenuBinder.FireSectionSwitch(_shell.RootAnimator);
        }

        if (view != _playerLevelView || _activeCosCategory != CosCatEmotes)
            StopEmotePreview();
    }

    private static void UpdateNavTabs(GameObject view)
    {
        int count = Mathf.Min(_visibleSections.Count, _railItems.Count);
        for (int i = 0; i < count; i++)
        {
            RailItemView item = _railItems[i];
            if (item.Root == null) continue;

            bool active = _visibleSections[i].IsActive != null && _visibleSections[i].IsActive(view);
            SetNavButtonVisual(item.RootImage, item.Label, item.ModeIcon, item.BorderFrame, active, Palette.NavText);
        }

        if (_shell != null)
            SetNavButtonVisual(_shell.EmployeeFileCellImage, _shell.FileTitle, null,
                _shell.EmployeeFileCellRoundedBorder, view == _employeeFileView, Palette.Accent);
    }

    // The plate takes the colour written here; hover, press and disabled are the prefab's ColorTint
    // over it (contract rule 9). The outline is the item's own frame, not its focus ring.
    private static void SetNavButtonVisual(Image plate, TMP_Text label, Image icon, Image outline,
        bool active, Color inactiveText)
    {
        if (plate == null || label == null) return;

        Color bg = active
            ? Palette.Alpha(Palette.BtnActive, FillOpaque)
            : Palette.Alpha(Palette.BgRow, FillPlate);
        Color txt = active ? Palette.Gold : inactiveText;

        plate.color = bg;
        label.color = txt;
        if (icon != null)
            icon.color = txt;
        if (outline != null)
            outline.color = txt;
    }

    // - Popup layer: notice card -
    // A refused purchase is a modal notice (Danger); a tier unlock is a non-modal one (Accent) that
    // leaves after TierNoticeSeconds of real time or with the next menu key, which still does its job.
    private const float TierNoticeSeconds = 2.5f;
    private static PopupView _popup;
    private static Color _popupScrimColor;
    private static bool _popupModal;
    private static float _noticeUntil;
    private static int _noticeShownFrame = -1;
    private static int _perkNoticeShownFrame = -1;

    private static bool PopupShown => _popup != null && _popup.Root != null && _popup.Root.activeSelf;

    /// <summary>A modal notice is up: it takes ESC and ENTER and holds every other menu key.</summary>
    internal static bool ModalPopupOpen => _popupModal && PopupShown;

    private static void ShowRefusalPopup(string body)
    {
        PopupView popup = EnsurePopup();
        if (popup == null) return;
        BindPopup(popup, "PURCHASE REFUSED", body, Palette.Danger, modal: true);
    }

    private static void ShowTierUnlockPopup(int tier, string treeName)
    {
        PopupView popup = EnsurePopup();
        if (popup == null) return;
        string tree = string.IsNullOrEmpty(treeName) ? "SKILL" : treeName.ToUpperInvariant();
        // The purchase callback can grant a perk before its post-purchase repaint discovers
        // a newly unlocked tier. Keep both messages on the same card for this frame.
        if (!_popupModal && PopupShown && _perkNoticeShownFrame == Time.frameCount)
        {
            popup.Body.text += "\nTIER " + tier + " UNLOCKED - " + tree + " TREE";
            return;
        }
        BindPopup(popup, "TIER " + tier + " UNLOCKED", tree + " TREE", Palette.Accent, modal: false);
        _noticeUntil = Time.unscaledTime + TierNoticeSeconds;
        _noticeShownFrame = Time.frameCount;
    }

    /// <summary>Shows an auto-granted native perk through the existing non-modal notice.</summary>
    internal static void ShowPerkUnlockPopup(string name)
    {
        if (ModalPopupOpen) return;
        PopupView popup = EnsurePopup();
        if (popup == null) return;
        BindPopup(popup, "PERK UNLOCKED", name, Palette.Accent, modal: false);
        _noticeUntil = Time.unscaledTime + TierNoticeSeconds;
        _noticeShownFrame = Time.frameCount;
        _perkNoticeShownFrame = Time.frameCount;
    }

    /// <summary>Closes an open modal notice with the menu click. True when one was open.</summary>
    internal static bool DismissModalPopup()
    {
        if (!ModalPopupOpen) return false;
        HidePopup();
        MenuAudio.PlayClick();
        return true;
    }

    /// <summary>Polled by MenuController before it reads the menu keys: a non-modal notice leaves on
    /// its timer or with any menu key, and that key is then processed as usual.</summary>
    internal static void TickNoticePopup()
    {
        if (_popupModal || !PopupShown) return;
        if (Time.unscaledTime >= _noticeUntil
            || (Time.frameCount != _noticeShownFrame && AnyMenuKeyPressed()))
            HidePopup();
    }

    private static bool AnyMenuKeyPressed()
    {
        IngameKeybinds keybinds = Plugin.Keybinds;
        if (keybinds == null) return false;
        return UpgradeInput.WasPressed(keybinds.PlayerMenuClose)
            || UpgradeInput.WasPressed(keybinds.PurchaseMenu)
            || UpgradeInput.WasPressed(keybinds.PlayerMenuInspector)
            || UpgradeInput.WasPressed(keybinds.PlayerMenuPreviousSection)
            || UpgradeInput.WasPressed(keybinds.PlayerMenuNextSection)
            || UpgradeInput.WasPressed(keybinds.PlayerMenuUp)
            || UpgradeInput.WasPressed(keybinds.PlayerMenuDown)
            || UpgradeInput.WasPressed(keybinds.PlayerMenuLeft)
            || UpgradeInput.WasPressed(keybinds.PlayerMenuRight)
            || UpgradeInput.WasPressed(keybinds.PlayerMenuSelect);
    }

    // One card per shell, made on first use and reused.
    private static PopupView EnsurePopup()
    {
        if (_shell == null || _shell.PopupLayer == null) return null;
        if (_popup != null) return _popup;

        _popup = PlayerMenuBinder.Instantiate(PlayerMenuPaths.Popup.Address, _shell.PopupLayer, t => new PopupView(t));
        _popupScrimColor = _popup.DismissImage.color;
        _popup.OkBtnLabel.text = "OK";
        _popup.OkBtn.onClick.AddListener(OnPopupDismissClicked);
        _popup.Dismiss.onClick.AddListener(OnPopupDismissClicked);
        _popup.Root.SetActive(false);
        return _popup;
    }

    private static void BindPopup(PopupView popup, string title, string body, Color tint, bool modal)
    {
        HideTooltip();
        popup.Title.text = title;
        popup.Body.text = body ?? string.Empty;
        popup.BorderFrame.color = tint;
        popup.AccentBar.color = tint;
        // The non-modal notice takes no click and no key: the menu keeps working through it.
        popup.RootGroup.interactable = modal;
        popup.RootGroup.blocksRaycasts = modal;
        popup.DismissImage.color = modal ? _popupScrimColor : Palette.Transparent;
        popup.Buttons.SetActive(modal);
        _popupModal = modal;

        popup.Root.transform.SetAsLastSibling();
        popup.Root.SetActive(true);
        // ENTER dismisses a modal card as its OK button would, so OK carries the focus ring.
        PlayerMenuBinder.SetFocus(popup.OkBtnAnimator, modal);
        MarkHudSurfaceDirty();
    }

    private static void OnPopupDismissClicked()
    {
        if (HidePopup())
            MenuAudio.PlayClick();
    }

    private static bool HidePopup()
    {
        if (!PopupShown) return false;
        PlayerMenuBinder.SetFocus(_popup.OkBtnAnimator, false);
        _popup.Root.SetActive(false);
        _popupModal = false;
        MarkHudSurfaceDirty();
        return true;
    }

    // - Popup layer: hover caption -
    // Beside the item, inside the centre column, clamped so it never covers the inspector.
    private const float TooltipGap = 8f;
    private static TooltipView _tooltip;
    private static readonly Vector3[] CornerBuffer = new Vector3[4];

    private static void ShowTooltip(RectTransform anchor, string title, string body)
    {
        if (anchor == null || _shell == null || _shell.PopupLayer == null) return;
        if (_tooltip == null)
        {
            _tooltip = PlayerMenuBinder.Instantiate(PlayerMenuPaths.Tooltip.Address, _shell.PopupLayer,
                t => new TooltipView(t));
            // New graphics under the menu root: the theme sees them on its next refresh.
            MarkHudSurfaceDirty();
        }

        _tooltip.Title.text = title ?? string.Empty;
        _tooltip.Body.text = body ?? string.Empty;
        GameObject root = _tooltip.Root;
        root.transform.SetAsLastSibling();
        if (!root.activeSelf) root.SetActive(true);
        // The caption sizes itself to its text; measure it before placing it.
        LayoutRebuilder.ForceRebuildLayoutImmediate(_tooltip.Rect);
        PlaceTooltip(_tooltip.Rect, anchor, _shell.PopupLayer);
    }

    internal static void HideTooltip()
    {
        if (_tooltip == null || _tooltip.Root == null || !_tooltip.Root.activeSelf) return;
        _tooltip.Root.SetActive(false);
    }

    private static void PlaceTooltip(RectTransform tip, RectTransform anchor, RectTransform layer)
    {
        Rect layerRect = layer.rect;
        Rect item = RectInLayer(anchor, layer);
        RectTransform columnRt = _activeSectionView != null ? _activeSectionView.transform as RectTransform : null;
        Rect column = columnRt != null ? RectInLayer(columnRt, layer) : layerRect;

        float left = column.xMin;
        float right = column.xMax;
        if (_shell.DetailView != null)
        {
            Rect detail = RectInLayer(_shell.DetailView, layer);
            if (detail.xMin < right) right = detail.xMin;
        }

        // Right of the item when it fits, otherwise left of it, always inside [left, right].
        Vector2 size = tip.rect.size;
        float x = item.xMax + TooltipGap;
        if (x + size.x > right)
            x = item.xMin - TooltipGap - size.x;
        x = Mathf.Clamp(x, left, Mathf.Max(left, right - size.x));

        float top = Mathf.Min(item.yMax, column.yMax);
        if (top - size.y < column.yMin)
            top = Mathf.Min(column.yMin + size.y, column.yMax);

        // The caption hangs from its top-left corner, anchored to the layer's top-left.
        tip.anchoredPosition = new Vector2(x - layerRect.xMin, top - layerRect.yMax);
    }

    private static Rect RectInLayer(RectTransform target, RectTransform layer)
    {
        target.GetWorldCorners(CornerBuffer);
        Vector3 a = layer.InverseTransformPoint(CornerBuffer[0]);
        Vector3 b = layer.InverseTransformPoint(CornerBuffer[2]);
        return Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
    }
}
