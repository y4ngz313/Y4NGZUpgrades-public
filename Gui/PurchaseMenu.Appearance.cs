using System;
using System.Linq;
using UnityEngine;

namespace Y4NGZUpgrades.Gui;

public partial class PurchaseMenu
{
    private static CosmeticStateSnapshot _cosmeticState;
    private static string _cosmeticFilter = "ALL";
    private static string _renderedCosCategory;
    private static int _selectedSuitId = -1;
    private static float _nextProviderRefresh;
    private static GameObject _modeRail;

    internal static void TickAppearanceState()
    {
        if (_suitCompare != null) _suitCompare.Tick();
        if (_root == null || Time.unscaledTime < _nextProviderRefresh) return;
        _nextProviderRefresh = Time.unscaledTime + 0.5f;
        CosmeticStateSnapshot next = CosmeticStateService.Capture();
        bool changed = _cosmeticState == null || _cosmeticState.Signature != next.Signature;
        _cosmeticState = next;
        if (!changed) return;
        InvalidateEmployeePreviewModel();
        // A provider may finish loading after the menu opens. Rebuild the rail
        // from the same availability snapshot instead of requiring a reopen.
        RebuildModeRail();
        if (location == nameof(showPlayerLevel)) showPlayerLevel();
        else if (location == nameof(showEmployeeFile)) showEmployeeFile();
    }

    private static readonly string[] CosmeticFilterNames = { "ALL", "OWNED", "EQUIPPED" };

    // Three TreeTab filters in the shell's PlayerLevelView/CosmeticFilters band (#1614).
    private static void BindCosmeticFilters()
    {
        for (int i = 0; i < CosmeticFilterNames.Length; i++)
        {
            string filter = CosmeticFilterNames[i];
            bool selected = _cosmeticFilter == filter;
            TreeTabView tab = BindSegmentTab(_shell.CosmeticFilters, "CosmeticFilter_" + filter, filter, selected, () =>
            {
                _cosmeticFilter = filter;
                MenuAudio.PlayClick();
                showPlayerLevel(resetScroll: true);
            });
            RegisterFocusTarget("cosmeticFilter:" + filter, tab.Rect, tab.RootButton, -1, i, null);
        }
    }

    private static void SelectSuitForInspection(int id)
    {
        if (_selectedSuitId != id)
        {
            _selectedSuitId = id;
            InvalidateEmployeePreviewModel();
        }
        MenuAudio.PlayClick();
        showPlayerLevel();
    }

    private static void RenderSuitInspector()
    {
        RefreshCurrencyDisplay();
        var suits = StartOfRound.Instance?.unlockablesList?.unlockables;
        if (suits == null || _selectedSuitId < 0 || _selectedSuitId >= suits.Count || suits[_selectedSuitId]?.suitMaterial == null)
        {
            RenderInspectorPlaceholder("SUITS", "Select a suit to inspect it.");
            return;
        }
        ResetInspector();
        var suit = suits[_selectedSuitId];
        string name = SuitCatalogEntry.FormatSuitName(suit.unlockableName, _selectedSuitId);
        var player = StartOfRound.Instance?.localPlayerController;
        var data = PlayerLevelStore.Get();
        bool equipped = player != null && player.currentSuitID == _selectedSuitId;
        bool owned = equipped || ProgressionSuitRules.IsSuitOwned(
            suit.alreadyUnlocked, suit.hasBeenUnlockedByPlayer, data.suits, name);
        bool ready = SaveKey.TryGetCurrent(out string scope);
        int price = ResolvePurchasePrice(Plugin.SuitPrice.Value);
        int wallet = SafeCurrency();
        int missing = SuitComparison.MissingTokens(owned, price, wallet);
        if (!owned && price > 0) _inspectorWallet = wallet;
        bool canAct = ready && !equipped && missing == 0;
        BindPlayerPreview();
        SetInspectorName(name);
        BeginInspectorMetrics("SuitStatusBand");
        AddInspectorMetric("TYPE", "SUIT", Palette.Body);
        AddInspectorMetric("STATUS",
            equipped ? "EQUIPPED" : owned ? "OWNED" : "LOCKED",
            equipped || owned ? Palette.Gold : Palette.Body, showLabel: false);
        AddInspectorMetric("COST",
            owned ? "COMPLETE" : FormatInspectorCost(price),
            missing == 0 ? Palette.Gold : Palette.Warning);
        SetInspectorMessage("SuitInspectorMessage",
            equipped ? "EQUIPPED" : owned ? "OWNED" : "AVAILABLE TO PURCHASE",
            equipped || owned ? Palette.Gold : Palette.Body);

        string action = SuitComparison.ActionLabel(equipped, owned, missing, FormatPurchasePrice(price));
        int capturedId = _selectedSuitId;
        BindInspectorAction("SuitAction", action, missing == 0 ? Palette.Accent : Palette.Warning,
            PurchaseButtonBg(canAct), canAct, "suit", () =>
            {
                // EventSystem can dispatch a click before the menu's first poll of the hold.
                if (!canAct || _selectedSuitId != capturedId || (_suitCompare != null && _suitCompare.BlockAction)) return;
                if (!SaveKey.TryGetCurrent(out string now) || now != scope) { MenuAudio.PlayDeny(); showPlayerLevel(); return; }
                var liveData = PlayerLevelStore.Get();
                bool liveOwned = ProgressionSuitRules.IsSuitOwned(
                    suit.alreadyUnlocked, suit.hasBeenUnlockedByPlayer, liveData.suits, name);
                if (liveOwned) { TrySwitchSuit(capturedId); MenuAudio.PlayClick(); }
                else
                {
                    if (ResolvePurchasePrice(Plugin.SuitPrice.Value) != price || !TryDeductCurrency(price))
                    { MenuAudio.PlayDeny(); return; }
                    if (!liveData.suits.Contains(name, StringComparer.OrdinalIgnoreCase))
                        liveData.suits.Add(name);
                    PlayerLevelStore.Save();
                    MenuAudio.PlayPurchase();
                }
                RefreshPlayerLevelAfterCosmeticChange();
            });
        if (!equipped && player != null && _inspector.PlayerPreviewTexture.gameObject.activeSelf)
        {
            var message = _inspector.InspectorMessage;
            _suitCompare = message.GetComponent<SuitCompareHint>() ?? message.gameObject.AddComponent<SuitCompareHint>();
            _suitCompare.Bind(_inspector);
        }
        FinalizeInspectorLayout(InspectorLayoutMode.ExpandPreview);
    }
}
