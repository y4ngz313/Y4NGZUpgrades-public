using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using Y4NGZUpgrades;
using Y4NGZUpgrades.Upgrades;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Y4NGZUpgrades.UITheme;

namespace Y4NGZUpgrades.Gui;

// -
//  PURCHASE MENU
// -
public partial class PurchaseMenu
{
    // -
    //  DESIGN TOKENS
    // -
    // The prefabs own every size, gap and font size. What stays here are the
    // alpha steps the state colours are computed with, and the one gap the
    // record leader is measured with.
    private const float Space2 = 8f;   // gap between a record label or value and its dotted leader

    // - Fill alpha scale -
    // Opacity of a palette slot used as a state fill on a prefab plate or row.
    private const float FillGhost   = 0.30f;  // view background behind a scroll list; record row plate
    private const float FillMuted   = 0.42f;  // progress track
    private const float FillSoft    = 0.48f;  // odd rows
    private const float FillBand    = 0.76f;  // upgrade and theme list rows
    private const float FillPlate   = 0.82f;  // inactive rail button
    private const float FillOpaque  = 0.98f;  // active rail button

    // - State -
    private static GameObject       _root;
    private static TMP_Text         _currencyText;
    private static GameObject       _listView;
    private static GameObject       _detailView;
    private static GameObject       _tradeView;
    private static GameObject       _playerLevelView;
    private static GameObject       _employeeFileView;
    private static Button           _employeeFileButton;
    // Footer keyboard legend. Rewritten per view by SetFooterHint so the
    // advertised bindings are always the ones HandleKeyboardNavigation runs.
    private static TMP_Text         _footerHint;
    // The view the rail is currently pointing at. Section identity is resolved
    // through the registry rather than through one static field per tab.
    private static GameObject       _activeSectionView;
    private static UpgradeTree _activeSkillTreeClass = UpgradeTree.Enforcer;
    private static string _selectedSkillTreeNodeId;
    // The PERKS page (the class trees) and the flat Augments catalog share _listView, so this is
    // what tells the rail, the inspector and every re-render which of the two is on screen (#435).
    private static bool _augmentsActive;
    // Set only while a purchase click is inside the manager. The rankup raises UpgradesChanged
    // from there, and the click handler repaints for itself afterwards.
    private static bool _purchasing;

    // - PLAYER COSMETICS sub-state -
    // Left-rail category for the PLAYER COSMETICS tab. Mirrors how
    // ENHANCEMENTS uses a category bar above its scroll list, but rotated
    // to a vertical rail to match the design spec. Each category gets its
    // own scroll content; we tear down + rebuild on switch so layout is
    // anchored to y=0 from the top of its own scroll content.
    private const string CosCatSuits     = "SUITS";
    private const string CosCatCosmetics = "COSMETICS";
    private const string CosCatEmotes    = "EMOTES";
    private static string _activeCosCategory = CosCatSuits;
    private static Transform        _cosScrollContent;
    private static ScrollRect       _cosScrollRect;

    // Selected emote for the two-click preview-purchase flow. Cleared on
    // category switch, on tier switch, on row purchase, and on menu close.
    private static object _selectedEmoteForPurchase;

    // Selected cosmetic for the same inspect-then-purchase flow used by
    // upgrades/emotes. Owned cosmetic cards still toggle equip directly.
    private static string _selectedCosmeticForPurchase;
    private static string _selectedCosmeticLabel;
    private static string _selectedCosmeticTypeLabel;

    // Whatever emote is currently being shown on TooManyEmotes' preview rig.
    // Tracked here so we can keep auto-previewing the first emote in a tier
    // when entering EMOTES with no user selection yet (Bug 1b: rig was empty
    // grey because no emote was active to wake the camera).
    private static object _previewingEmote;

    // EMOTES tier sub-state. _discoveredTiers is filled lazily once
    // TooManyEmotes' emote list is available; tier names + rarities come
    // straight from UnlockableEmote.rarity / .rarityText with no hardcoding.
    private static int                            _activeEmoteTier = int.MinValue;
    private static List<(int rarity, string name)> _discoveredTiers;
    private static readonly HashSet<int> _expandedEmoteTiers = new HashSet<int>();
    private static readonly Dictionary<int, ConfigEntry<int>> _tierPriceConfigs = new();

    public static Y4NGZUpgradeNode currentSelection;
    public static string             location;

    // - Public entry point -
    // Every view registers how to re-enter itself, so a rebuild can land the
    // player back where they were instead of on the Employee File.
    private static Action _activeView;
    private static bool _themeHookInstalled;
    private static bool _rebuildingForTheme;
    private static bool _catalogHookInstalled;
    private static bool _rebuildingForCatalog;

    private static void InstallThemeHook()
    {
        if (_themeHookInstalled) return;
        _themeHookInstalled = true;
        // A static subscription cannot outlive the assembly. Hidden shells rebuild only for a new preset.
        UiTheme.ThemeChanged += OnUiThemeChanged;
    }

    private static void InstallCatalogHook()
    {
        if (_catalogHookInstalled) return;
        _catalogHookInstalled = true;
        // Hidden shells retain the pending redraw until reveal; a static subscription has assembly lifetime.
        Y4NGZUpgradeManager.UpgradesChanged += OnUpgradeCatalogChanged;
    }

    // Which rows exist, what they are called, how many ranks they sell and what they cost are all
    // re-derived when the resolved family policy or the Late Game Upgrades provider changes
    // (#435). Everything on screen - the rail's Augments availability, the visible tree or
    // catalog, the selection, the keyboard focus and the inspector - is a view of that catalog,
    // so re-enter the active view rather than leaving a stale quote on a row that may no longer
    // exist. A purchase raises this event from inside its own click handler, which repaints for
    // itself; rebuilding there would destroy the button mid-click.
    // #806 P2: a host snapshot can raise the event several times in one frame, so the event only
    // marks the menu dirty and MenuController.LateUpdate repaints once (FlushCatalogRedraw).
    private static bool _catalogRedrawPending;
    // True during that repaint: a selected or focused node the snapshot removed falls back to the
    // first node instead of leaving nothing selected (RenderClassTrees, RenderUpgradesGrid).
    private static bool _catalogRedrawFallback;

    private static void OnUpgradeCatalogChanged()
    {
        if (_root == null || _purchasing || _rebuildingForTheme || _rebuildingForCatalog) return;
        _catalogRedrawPending = true;
    }

    /// <summary>Repaints once for every catalog change raised since the last frame. MenuController.LateUpdate.</summary>
    internal static void FlushCatalogRedraw()
    {
        // An award can change a disabled action into a purchase without touching the catalog.
        if (!_catalogRedrawPending && (!_inspectorWallet.HasValue || _inspectorWallet.Value == SafeCurrency())) return;
        _inspectorWallet = null;
        _catalogRedrawPending = false;
        if (_root == null || _purchasing || _rebuildingForTheme || _rebuildingForCatalog) return;

        _rebuildingForCatalog = true;
        _catalogRedrawFallback = true;
        // Rows, names, tiers or requirements may have moved: every tree lays out again on its next draw.
        try
        {
            RebuildModeRail();
            Action restore = _activeView;
            if (restore != null) restore();
        }
        catch (Exception e)
        {
            Plugin.CustomLogger?.LogError($"[PMenu] Upgrade catalog refresh failed: {e}");
        }
        finally
        {
            _rebuildingForCatalog = false;
            _catalogRedrawFallback = false;
        }
    }

    // -
    //  MENU SCALE
    // -

    /// <summary>
    /// Player-configured size multiplier for the whole menu, applied (fitted to the
    /// screen) to the shell Panel's localScale; see the config binding in
    /// <see cref="Plugin"/> for why the panel scales instead of resizing.
    /// The acceptable range lives on that binding alone - BepInEx clamps the
    /// entry to its <c>AcceptableValueRange</c>, so re-declaring the bounds
    /// here would only give the range a second place to go stale.
    /// </summary>
    internal static float MenuScale
    {
        get
        {
            ConfigEntry<float> entry = Plugin.MenuScale;
            return entry == null ? 1f : entry.Value;
        }
    }

    // - Y4NGZ reflection for rank display -

    // Cached Y4NGZ state - RefreshRankDisplay is the single source of
    // truth, the player-level view reads these instead of duplicating the
    // reflection path.
    public static bool   BxpAvailable     { get; private set; }
    public static int    BxpCurrentLevel  { get; private set; }
    public static int    BxpTotalLevels   { get; private set; }
    public static string BxpCurrentName   { get; private set; }
    public static int    BxpTotal         { get; private set; }

    // Bumped each time the cached Y4NGZ rank state is refreshed; the
    // suit list reads it on rebuild to avoid stale lock state.
    private static int _rankRefreshTick;
    private static void NotifyRankChanged() { _rankRefreshTick++; }

    // -
    //  FOOTER HINT COMPOSER (#2226 D11)
    // -
    // Driven by PlayerMenuFooterHints from live IngameKeybinds labels, active input device
    // (mouse-first on open/cursor activity, keyboard on navigation keypresses), active tab, and
    // focused target state. ASCII only - the 3270 SDF atlas is not guaranteed to carry arrows.
    private static PlayerMenuInputDevice _activeInputDevice = PlayerMenuInputDevice.Mouse;
    private static PlayerMenuFooterPage _footerPage = PlayerMenuFooterPage.EmployeeFile;
    private static ScrollRect _footerScroll;
    private static bool _footerScrolls;
    // Set by the tile-grid overload: the view decided whether its primary pane scrolls without a ScrollRect.
    private static bool _footerScrollFixed;
    private static string _lastFooterText;

    internal static void ResetInputDeviceForOpen()
    {
        _activeInputDevice = PlayerMenuInputDevice.Mouse;
        _lastFooterText = null;
    }

    internal static void SetActiveInputDevice(PlayerMenuInputDevice device)
    {
        if (_activeInputDevice == device)
            return;
        _activeInputDevice = device;
        WriteFooterHint();
    }

    internal static void ObserveMouseActivity()
    {
        var mouse = UnityEngine.InputSystem.Mouse.current;
        if (mouse == null)
            return;
        if (mouse.delta.ReadValue().sqrMagnitude > 2f
            || mouse.leftButton.wasPressedThisFrame
            || mouse.rightButton.wasPressedThisFrame
            || mouse.middleButton.wasPressedThisFrame
            || mouse.scroll.ReadValue().sqrMagnitude > 0.01f)
        {
            SetActiveInputDevice(PlayerMenuInputDevice.Mouse);
        }
    }

    private static void SetFooterPage(PlayerMenuFooterPage page, ScrollRect scroll = null)
    {
        _footerPage = page;
        _footerScroll = scroll;
        _footerScrollFixed = false;
        _footerScrolls = ComputeAnyVisibleScrolls(ContentOverflows(scroll));
        WriteFooterHint();
    }

    private static void SetFooterPage(PlayerMenuFooterPage page, bool primaryScrolls)
    {
        _footerPage = page;
        _footerScroll = null;
        _footerScrollFixed = true;
        _footerScrolls = ComputeAnyVisibleScrolls(primaryScrolls);
        WriteFooterHint();
    }

    /// <summary>
    /// Called from MenuController.LateUpdate. A view sets its legend before its
    /// list is laid out, and an expanded record or a filter change resizes the
    /// list later, so the scroll hint follows the laid-out content.
    /// </summary>
    internal static void RefreshFooterScroll()
    {
        bool primary = _footerScrollFixed ? _footerScrollsPrimary : ContentOverflows(_footerScroll);
        bool scrolls = ComputeAnyVisibleScrolls(primary);
        if (scrolls == _footerScrolls)
            return;
        _footerScrolls = scrolls;
        WriteFooterHint();
    }

    private static bool _footerScrollsPrimary;

    private static bool ComputeAnyVisibleScrolls(bool primaryScrolls)
    {
        _footerScrollsPrimary = primaryScrolls;
        if (primaryScrolls)
            return true;
        if (_inspector == null)
            return false;
        if (_inspector.DescScroll != null
            && _inspector.DescScroll.gameObject.activeInHierarchy
            && ContentOverflows(_inspector.DescScroll))
            return true;
        if (_inspector.EmployeeFileScroll != null
            && _inspector.EmployeeFileScroll.gameObject.activeInHierarchy
            && ContentOverflows(_inspector.EmployeeFileScroll))
            return true;
        return false;
    }

    private static PlayerMenuKeyLabels CurrentKeyLabels()
    {
        IngameKeybinds keybinds = Plugin.Keybinds;
        return new PlayerMenuKeyLabels(
            UpgradeInput.DisplayLabel(keybinds?.PlayerMenuUp, "W"),
            UpgradeInput.DisplayLabel(keybinds?.PlayerMenuDown, "S"),
            UpgradeInput.DisplayLabel(keybinds?.PlayerMenuLeft, "A"),
            UpgradeInput.DisplayLabel(keybinds?.PlayerMenuRight, "D"),
            UpgradeInput.DisplayLabel(keybinds?.PlayerMenuPreviousSection, "Q"),
            UpgradeInput.DisplayLabel(keybinds?.PlayerMenuNextSection, "E"),
            UpgradeInput.DisplayLabel(keybinds?.PlayerMenuSelect, "ENTER"),
            UpgradeInput.DisplayLabel(keybinds?.PlayerMenuInspector, "TAB"),
            UpgradeInput.DisplayLabel(keybinds?.PlayerMenuClose, "ESC"));
    }

    private static void WriteFooterHint()
    {
        if (_footerHint == null)
            return;

        PlayerMenuFooterState state = BuildCurrentFooterState();
        PlayerMenuKeyLabels keys = CurrentKeyLabels();
        string resolved = PlayerMenuFooterHints.Compose(in state, in keys);
        string keyHex = "#" + ColorUtility.ToHtmlStringRGBA(Palette.Accent);
        string formatted = FooterKeyPattern.Replace(resolved, "<color=" + keyHex + ">$0</color>");
        if (string.Equals(_lastFooterText, formatted, StringComparison.Ordinal))
            return;
        _lastFooterText = formatted;
        _footerHint.text = formatted;
        MarkHudSurfaceDirty();
    }

    private static readonly Regex FooterKeyPattern = new Regex(@"\[[^\]]*\]", RegexOptions.CultureInvariant);

    // -
    //  SECTION REGISTRY
    // -
    // One ordered list of the sections the left rail offers. The rail builder,
    // the active-tab highlight and section cycling all read it, so adding a
    // fifth section means adding a row here and nothing else: the rail's
    // layout group shares its height between however many RailItems there are.
    //
    // The Employee File hub is deliberately NOT a row. It is the menu's home
    // screen, reached from the header cell rather than the rail, and cycling
    // moves between the rail sections only.
    internal sealed class SectionDef
    {
        /// <summary>Stable identifier. Not shown to the player.</summary>
        public string Id;
        /// <summary>Rail button caption.</summary>
        public string Label;
        /// <summary>Rail icon: a sprite address in <see cref="PlayerMenuPaths.Assets"/>.</summary>
        public string IconSprite;
        /// <summary>Enter this section. Owns any sub-state the section needs set first.</summary>
        public Action Show;
        /// <summary>Is <paramref name="view"/> plus the current sub-state this section?</summary>
        public Func<GameObject, bool> IsActive;
        /// <summary>Whether the provider has any content worth exposing in this session.</summary>
        public Func<bool> IsAvailable;
    }

    private static readonly SectionDef[] Sections =
    {
        new SectionDef
        {
            Id = "upgrades",
            Label = "PERKS",
            IconSprite = PlayerMenuPaths.Assets.IconUpgrades,
            Show = () =>
            {
                _selectedCosmeticForPurchase = null;
                _selectedEmoteForPurchase = null;
                _previewingEmote = null;
                _selectedSkillTreeNodeId = null;
                currentSelection = null;
                showUpgrades(false, resetScroll: true);
            },
            IsActive = view => view != null && view == _listView && !_augmentsActive,
            // #435: LGU-only mode with Late Game Upgrades integrated hides every native row, so
            // the PERKS page would open empty; Augments carries the whole catalog instead.
            IsAvailable = () => LguCatalogLayout.ClassTreesAvailable(
                Y4NGZUpgradeManager.CurrentPolicy.NativeCatalogHidden,
                UpgradeTreeSettingsSource.Active?.Layout ?? LguCatalogLayout.DefaultLayout)
        },
        // #435: only while the registered catalog holds flat rows - the SeparateCatalog layout,
        // or LGU-only mode with Late Game Upgrades integrated. No provider, an integration
        // switched off (#493), a provider still loading, every imported row switched off, or
        // ClassTrees in another mode means no tab at all. Its rail mark is the implant chip
        // (#1614), so it no longer reads as a second UPGRADES entry.
        new SectionDef
        {
            Id = "augments",
            Label = "UPGRADES",
            IconSprite = PlayerMenuPaths.Assets.IconAugments,
            Show = () =>
            {
                _selectedCosmeticForPurchase = null;
                _selectedEmoteForPurchase = null;
                _previewingEmote = null;
                _selectedSkillTreeNodeId = null;
                currentSelection = null;
                showAugments(resetScroll: true);
            },
            IsActive = view => view != null && view == _listView && _augmentsActive,
            IsAvailable = () => LguCatalogLayout.AugmentsAvailable(
                Y4NGZUpgradeManager.GetFlatCatalogNodes().Count)
        },
        new SectionDef
        {
            Id = "suits",
            Label = "SUITS",
            IconSprite = PlayerMenuPaths.Assets.IconSuits,
            Show = () =>
            {
                _activeCosCategory = CosCatSuits;
                _selectedCosmeticForPurchase = null;
                _selectedEmoteForPurchase = null;
                _previewingEmote = null;
                showPlayerLevel(resetScroll: true);
            },
            IsActive = view => view != null && view == _playerLevelView
                && _activeCosCategory == CosCatSuits
        },
        new SectionDef
        {
            Id = "cosmetics",
            Label = "COSMETICS",
            IconSprite = PlayerMenuPaths.Assets.IconCosmetics,
            Show = () =>
            {
                _activeCosCategory = CosCatCosmetics;
                _selectedEmoteForPurchase = null;
                _previewingEmote = null;
                StopEmotePreview();
                showPlayerLevel(resetScroll: true);
            },
            IsActive = view => view != null && view == _playerLevelView
                && _activeCosCategory == CosCatCosmetics,
            IsAvailable = () => GetCosmeticCollectionCount().total > 0
        },
        new SectionDef
        {
            Id = "emotes",
            Label = "EMOTES",
            IconSprite = PlayerMenuPaths.Assets.IconEmotes,
            Show = () =>
            {
                _activeCosCategory = CosCatEmotes;
                _expandedEmoteTiers.Clear();
                _selectedCosmeticForPurchase = null;
                _selectedEmoteForPurchase = null;
                _previewingEmote = null;
                StopEmotePreview();
                showPlayerLevel(resetScroll: true);
            },
            IsActive = view => view != null && view == _playerLevelView
                && _activeCosCategory == CosCatEmotes,
            IsAvailable = () => GetEmoteCollectionCount().total > 0
        }
    };

    // The visible section snapshot, refilled by BuildModeRail on every menu build, with the
    // RailItems in _railItems parallel to it. It is readonly so MenuController's reflective
    // teardown leaves it alone; nothing in it points at the destroyed root.
    private static readonly List<SectionDef> _visibleSections = new List<SectionDef>();

    /// <summary>The rail sections in display order. Consumed by keyboard cycling.</summary>
    internal static IReadOnlyList<SectionDef> SectionOrder => _visibleSections;

    private static void RefreshVisibleSections()
    {
        _visibleSections.Clear();
        for (int i = 0; i < Sections.Length; i++)
        {
            SectionDef section = Sections[i];
            bool available = section.IsAvailable == null;
            if (!available)
            {
                try { available = section.IsAvailable(); }
                catch { available = false; }
            }
            if (available)
                _visibleSections.Add(section);
        }
    }

    /// <summary>
    /// Index into <see cref="SectionOrder"/> of the section on screen, or -1 on
    /// the Employee File hub / trade view, which are not rail sections.
    /// </summary>
    internal static int ActiveSectionIndex
    {
        get
        {
            GameObject view = _activeSectionView;
            if (view == null) return -1;
            for (int i = 0; i < _visibleSections.Count; i++)
            {
                if (_visibleSections[i].IsActive != null && _visibleSections[i].IsActive(view))
                    return i;
            }
            return -1;
        }
    }

    /// <summary>
    /// Move <paramref name="direction"/> steps through the rail (wrapping) and
    /// enter that section. From a non-rail view, a forward step lands on the
    /// first section and a backward step on the last. Driven by Q/E in
    /// <see cref="HandleKeyboardNavigation"/>.
    /// </summary>
    internal static void CycleSection(int direction)
    {
        if (_visibleSections.Count == 0)
            RefreshVisibleSections();
        if (_visibleSections.Count == 0 || direction == 0) return;

        int current = ActiveSectionIndex;
        int next;
        if (current < 0)
            next = direction > 0 ? 0 : _visibleSections.Count - 1;
        else
            next = ((current + direction) % _visibleSections.Count + _visibleSections.Count) % _visibleSections.Count;

        ShowSection(next);
    }

    /// <summary>Enter the section at <paramref name="index"/>, with the nav sound.</summary>
    internal static void ShowSection(int index)
    {
        if (index < 0 || index >= _visibleSections.Count) return;
        MenuAudio.PlayNav();
        _visibleSections[index].Show?.Invoke();
    }

    /// <summary>
    /// Pin a rebuilt scroll view back to the top without fighting the keyboard
    /// layer. <see cref="UI.ResetScrollToTop"/> re-clamps two frames later, so
    /// when this rebuild is about to restore focus (a pending key is waiting
    /// for <see cref="CommitFocusTargets"/>) that deferred clamp would land
    /// after <c>ScrollFocusIntoView</c> and throw the focused row back off
    /// screen. In that case the immediate pin is applied alone and the commit
    /// wins; otherwise the deferred re-clamp is kept for the layout cases it
    /// exists for.
    /// </summary>
    private static void ResetScrollForRebuild(ScrollRect sr, RectTransform contentRt)
    {
        if (sr == null || contentRt == null) return;

        if (string.IsNullOrEmpty(_pendingFocusKey))
        {
            UI.ResetScrollToTop(sr, contentRt);
            return;
        }

        contentRt.anchoredPosition = Vector2.zero;
        sr.verticalNormalizedPosition = 1f;
    }

    /// <summary>
    /// True while a keypress belongs to a text field rather than to the menu.
    /// Covers both input stacks: uGUI/TMP fields reached through the
    /// EventSystem, and IMGUI text boxes - BepInEx's F1 ConfigurationManager
    /// overlay is one - which never touch the EventSystem and instead park the
    /// caret in <c>GUIUtility.keyboardControl</c>. Without the IMGUI half,
    /// typing a config value walked the focus ring and ENTER could fire the
    /// focused purchase button.
    /// </summary>
    internal static bool IsTextInputFocused()
    {
        // Non-zero means some IMGUI control holds the keyboard this frame.
        if (GUIUtility.keyboardControl != 0) return true;

        EventSystem events = EventSystem.current;
        GameObject selected = events != null ? events.currentSelectedGameObject : null;
        if (selected == null) return false;

        var field = selected.GetComponent<TMP_InputField>();
        return field != null && field.isFocused;
    }

    private static (int owned, int total) GetSkillTreeCollectionCount(UpgradeTree tree)
    {
        bool single = UpgradeTreeSettingsSource.Active?.Layout == LguUpgradeLayout.SingleTree;
        IReadOnlyList<Y4NGZSkillTreeNodeDefinition> nodes = Y4NGZUpgradeManager.GetSkillTreeNodes(single ? UpgradeTree.Single : tree);
        int total = 0;
        int owned = 0;
        if (nodes != null)
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                if (nodes[i] == null || (single && (!UpgradeCatalogTable.TryGet(nodes[i].UpgradeId, out var entry)
                    || (UpgradeTree)entry.TreeClass != tree)))
                    continue;
                total++;
                if (Y4NGZUpgradeManager.GetLevel(nodes[i].UpgradeId) > 0)
                    owned++;
            }
        }
        return (owned, total);
    }

    private static (int owned, int total) GetSuitCollectionCount()
    {
        var unlockables = StartOfRound.Instance?.unlockablesList?.unlockables;
        if (unlockables == null)
            return (0, 0);

        PlayerLevelData data = PlayerLevelStore.Get();
        int owned = 0;
        int total = 0;
        for (int i = 0; i < unlockables.Count; i++)
        {
            var unlockable = unlockables[i];
            if (unlockable == null || unlockable.unlockableType != 0 || unlockable.suitMaterial == null)
                continue;

            total++;
            string name = SuitCatalogEntry.FormatSuitName(unlockable.unlockableName, i);
            if (ProgressionSuitRules.IsSuitOwned(
                    unlockable.alreadyUnlocked, unlockable.hasBeenUnlockedByPlayer, data.suits, name))
                owned++;
        }
        return (owned, total);
    }

    private static (int owned, int total) GetCosmeticCollectionCount()
    {
        ResolveMCReflection();
        IDictionary dictionary = _mcInstancesField?.GetValue(null) as IDictionary;
        if (dictionary == null)
            return (0, 0);

        var available = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in dictionary)
        {
            string id = entry.Key as string;
            if (!string.IsNullOrEmpty(id) && entry.Value != null)
                available.Add(id);
        }

        _cosmeticState ??= CosmeticStateService.Capture();
        int owned = available.Count(id => _cosmeticState.IsOwned(id));
        return (owned, available.Count);
    }

    private static (int owned, int total) GetEmoteCollectionCount()
    {
        EnsureEmotesReflection();
        var emotes = GetAllPurchasableEmotes();
        if (emotes == null)
            return (0, 0);

        int owned = 0;
        for (int i = 0; i < emotes.Count; i++)
        {
            if (TmeIsEmoteUnlocked(emotes[i].obj))
                owned++;
        }
        return (owned, emotes.Count);
    }

    // - Upgrade catalogs -
    // Every way into the PERKS page (the class trees) or the Augments catalog - the rail,
    // a class tab, the repaint after a purchase, the menu refresh and the
    // restore after a catalog change - enters through these two, so none can open a screen the rail
    // no longer offers (#435).
    // resetScroll: when true, snap content back to the top after rebuild.
    // Default false so back-button returns from the detail view preserve
    // the user's scroll position. Tab/category switches pass true.
    public static void showUpgrades(bool shared, bool resetScroll = false)
    {
        ShowUpgradeCatalog(UpgradeCatalogView.ClassTrees, shared, resetScroll);
    }

    public static void showAugments(bool resetScroll = false)
    {
        ShowUpgradeCatalog(UpgradeCatalogView.Augments, false, resetScroll);
    }

    /// <summary>
    /// Opens the screen <see cref="LguCatalogLayout.Resolve"/> allows for
    /// <paramref name="requested"/> against the registered catalog: LGU-only mode never reopens
    /// the emptied class trees, and an emptied Augments catalog falls back once. The renderers
    /// (PurchaseMenu.SkillTree.cs) never route, so the two catalogs cannot bounce between each other.
    /// </summary>
    private static void ShowUpgradeCatalog(UpgradeCatalogView requested, bool shared, bool resetScroll)
    {
        IReadOnlyList<Y4NGZSkillTreeNodeDefinition> flatNodes = Y4NGZUpgradeManager.GetFlatCatalogNodes();
        UpgradeCatalogView view = LguCatalogLayout.Resolve(
            requested, Y4NGZUpgradeManager.CurrentPolicy.NativeCatalogHidden, flatNodes.Count,
            UpgradeTreeSettingsSource.Active?.Layout ?? LguCatalogLayout.DefaultLayout);
        // A fallback is a different screen from the one asked for, so it opens at the top.
        if (view != requested)
            resetScroll = true;

        switch (view)
        {
            case UpgradeCatalogView.ClassTrees:
                // The PERKS page is the class trees in both layouts (#806): the layout only decides
                // whether the imported rows sit in them or on the UPGRADES page.
                RenderClassTrees(shared, resetScroll);
                break;
            case UpgradeCatalogView.Augments:
                RenderUpgradesGrid(flatNodes.ToList(), resetScroll);
                break;
            default:
                showEmployeeFile();
                break;
        }
    }

    // Opens the tab of the node last selected (GENERAL's included) when it is on a tree page; else keeps
    // the remembered tab, and falls back to the first one when that tab no longer exists (a host snapshot
    // can empty GENERAL). SkillTreeTierPresentation.ActiveTab is the rule. Pin rule: while
    // _tabPinnedForSelectionId matches the selection, ordinary repaints keep the tab a catalog redraw moved
    // focus to; a vanished or emptied pinned tab falls back to the selection's tab, then the first, and ends the pin.
    private static void EnsureActiveSkillTree(List<Y4NGZSkillTreeDefinition> trees, string previousNodeId)
    {
        if (trees == null || trees.Count == 0)
            return;

        UpgradeTree? previousTree = null;
        if (!string.IsNullOrEmpty(previousNodeId))
        {
            Y4NGZSkillTreeNodeDefinition previousNode = Y4NGZUpgradeManager.GetSkillTreeNode(previousNodeId);
            if (previousNode != null && !previousNode.FlatCatalog)
                previousTree = previousNode.Tree;
        }

        // A pinned selection (RenderClassTrees) keeps the remembered tab while it still holds nodes; a pinned tab
        // that is gone or empty falls back to the selection's tab and ends the pin.
        bool pinned = _tabPinnedForSelectionId != null
            && string.Equals(_tabPinnedForSelectionId, previousNodeId, StringComparison.OrdinalIgnoreCase);
        UpgradeTree remembered = _activeSkillTreeClass;
        _activeSkillTreeClass = SkillTreeTierPresentation.ActiveTab(
            trees.Select(x => x.Tree).ToList(), remembered, previousTree, keepRemembered: pinned,
            hasNodes: tree => Y4NGZUpgradeManager.GetSkillTreeNodes(tree).Count > 0);
        if (pinned && _activeSkillTreeClass != remembered)
            _tabPinnedForSelectionId = null;
    }

    private static Y4NGZSkillTreeNodeDefinition SelectSkillTreeNodeForRender(
        List<Y4NGZSkillTreeNodeDefinition> nodes,
        string previousNodeId)
    {
        if (nodes == null || nodes.Count == 0)
            return null;

        if (!string.IsNullOrEmpty(previousNodeId))
        {
            Y4NGZSkillTreeNodeDefinition previous = nodes.FirstOrDefault(x =>
                string.Equals(x.UpgradeId, previousNodeId, StringComparison.OrdinalIgnoreCase));
            if (previous != null)
                return previous;
        }

        return null;
    }

    private static void RenderSkillTreeSelection(
        Y4NGZSkillTreeNodeDefinition node,
        Y4NGZUpgradeNode upgrade)
    {
        if (node == null)
            return;

        _selectedSkillTreeNodeId = node.UpgradeId;
        if (upgrade != null)
        {
            showUpgradeGui(upgrade, node);
            return;
        }

        currentSelection = null;
        RenderPlannedSkillTreeNode(node);
    }

    // What a node's lock is and what it says (#806). The decision is the manager's one rule
    // (GetUpgradeLock); this only reads it, so a tree node, a grid tile, the inspector and the purchase button
    // cannot disagree. RanksNeeded is the class ranks a shut gate still wants, 0 when the gate is open.
    private struct SkillTreeLockState
    {
        internal bool GateLocked;
        internal bool PrerequisiteLocked;
        internal int RanksNeeded;
        internal int GateInvestment;
        internal int GateRequirement;
    }

    private static SkillTreeLockState GetSkillTreeLockState(
        Y4NGZSkillTreeNodeDefinition node,
        int currentLevel)
    {
        SkillTreeLockState state = new SkillTreeLockState();
        // The public inspector can also show an upgrade outside the active tree.
        if (node == null) return state;
        UpgradeLock locks = Y4NGZUpgradeManager.GetUpgradeLock(node, currentLevel);
        state.GateLocked = (locks & UpgradeLock.Gate) != 0;
        state.PrerequisiteLocked = (locks & UpgradeLock.Requires) != 0;
        state.GateInvestment = Y4NGZUpgradeManager.GetTreeGateInvestment(node);
        state.GateRequirement = node.GateRequirement;
        if (state.GateLocked)
            state.RanksNeeded = Math.Max(1, state.GateRequirement - state.GateInvestment);
        return state;
    }

    // The button and state label of a locked node: the gate's class ranks when the gate is shut (even
    // if requirements are open too), else the requirements it still lacks; null when nothing is shut.
    private static string DescribeSkillTreeLock(Y4NGZSkillTreeNodeDefinition node, SkillTreeLockState state)
    {
        if (node == null || !(state.GateLocked || state.PrerequisiteLocked))
            return null;

        UpgradeLock locks = (state.GateLocked ? UpgradeLock.Gate : UpgradeLock.None)
            | (state.PrerequisiteLocked ? UpgradeLock.Requires : UpgradeLock.None);
        List<string> missing = null;
        if (!state.GateLocked)
        {
            missing = new List<string>();
            for (int i = 0; i < node.PrerequisiteUpgradeIds.Count; i++)
            {
                string id = node.PrerequisiteUpgradeIds[i];
                if (Y4NGZUpgradeManager.GetLevel(id) <= 0)
                    missing.Add(Y4NGZUpgradeManager.GetUpgradeDisplayName(id));
            }
        }

        string rankSource = node.Tree == UpgradeTree.Single ? "LOWER-TIER" : SkillTreeDisplayName(node.Tree);
        return SkillTreeTierPresentation.LockText(locks, rankSource, state.RanksNeeded, missing);
    }

    private static Texture2D LoadUpgradeIconTexture(string iconKey)
    {
        return UpgradeIconLoader.LoadUpgradeIconTexture(iconKey);
    }

    private static void OpenCursor()
    {
        Cursor.visible   = true;
        Cursor.lockState = CursorLockMode.None;
        var player = StartOfRound.Instance?.localPlayerController;
        if (player != null) player.quickMenuManager.isMenuOpen = true;
        // #1523 (S2): with Y4NGZUI's Hide HUD at stations on, the menu holds the stock HUD while open
        // (MenuController re-asserts and releases it); a no-op without Y4NGZUI or Core.
        OptionalStationHudHold.Observe(true);
    }
}
