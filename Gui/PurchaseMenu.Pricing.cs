using System;
using System.Collections;
using TMPro;
using UnityEngine;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Gui;

public partial class PurchaseMenu
{
    private const float PurchaseNoticeDuration = 5f;
    private const string CurrencySingular = "TOKEN";
    private const string CurrencyPlural   = "TOKENS";

    // - Currency helpers (single source of truth for BXP spend) -
    private static int SafeCurrency()
    {
        try { return CurrencyManager.Instance != null ? CurrencyManager.Instance.CurrencyAmount : 0; }
        catch { return 0; }
    }

    private static bool TryDeductCurrency(int amount)
    {
        if (amount <= 0) return true;
        try
        {
            if (CurrencyManager.Instance == null) return false;
            if (!CurrencyManager.Instance.TrySpend(amount)) return false;
            RefreshCurrencyDisplay();
            return true;
        }
        catch { return false; }
    }

    // -
    //  HELPERS  (restored from decompiled Y4NGZMenu.dll)
    // -

    // - Price computation -
    // Single source of truth for both the list/detail price labels and the
    // amount deducted on purchase. Bugs #4 and #5 were caused by three
    // independent copies of this computation drifting out of sync (one in
    // the list view, one in the detail view, and a stale closure value in
    // the purchase click handler). All three now route through this.
    private static int ComputeEffectivePrice(Y4NGZUpgradeNode node)
    {
        if (node == null) return 0;
        int raw = node.GetCurrentPrice();
        if (raw == int.MaxValue) return raw;  // maxed out
        return ConvertPriceToBxp(node, raw);
    }

    // Every upgrade price is authored in BXP directly, so converting it is only the
    // purchase-price policy in ResolvePurchasePrice; there is no credits-to-BXP division.
    private static int ConvertPriceToBxp(Y4NGZUpgradeNode node, int rawPrice)
    {
        return ResolvePurchasePrice(rawPrice);
    }

    /// <summary>
    /// Price to buy the rank above <paramref name="zeroBasedTier"/>, straight off the registered
    /// node. A unique-only native variant aggregates the full-native steps it skips and credits
    /// the full ranks this save already owns (#435), so reading the node's authored
    /// <c>UnlockPrice</c>/<c>Prices</c> here would quote a fresh-save number to a part-progressed
    /// player. The node already applies the token-cost policy; resolving again is idempotent.
    /// </summary>
    private static int GetTierPriceBxp(Y4NGZUpgradeNode node, int zeroBasedTier)
    {
        if (node == null) return 0;
        return ConvertPriceToBxp(node, node.GetPriceForLevel(Mathf.Max(0, zeroBasedTier)));
    }

    private static string FormatBxpPrice(int price)
    {
        return price == int.MaxValue ? "MAXED" : FormatPurchasePrice(price);
    }

    private static int ResolvePurchasePrice(int configuredPrice)
    {
        return global::Y4NGZUpgrades.PurchaseTokenCostPolicy.Resolve(
            configuredPrice,
            global::Y4NGZUpgrades.Plugin.PurchasesCostTokens);
    }

    private static string FormatPurchasePrice(int amount)
    {
        return amount <= 0 ? "FREE" : FormatMarks(amount);
    }

    private static string FormatMarks(int amount)
    {
        return amount + " " + (amount == 1 ? CurrencySingular : CurrencyPlural);
    }

    private static Color PurchaseButtonBg(bool enabled)
    {
        return enabled
            ? Palette.Alpha(Palette.BgHeader, 0.74f)
            : Palette.Alpha(Palette.BgRow, FillPlate);
    }

    // - Purchase refusal notice -
    // A refused purchase has to be visible in the menu, not only in the log: the player otherwise
    // sees a click that did nothing. #213.
    private static string _purchaseNotice;
    private static string _purchaseNoticeUpgradeId;
    private static Color _purchaseNoticeColor = Palette.Danger;
    private static float _purchaseNoticeUntil;

    private static void SetPurchaseNotice(string upgradeId, string text, Color color)
    {
        _purchaseNotice = text;
        _purchaseNoticeUpgradeId = upgradeId;
        _purchaseNoticeColor = color;
        _purchaseNoticeUntil = Time.unscaledTime + PurchaseNoticeDuration;
        SchedulePurchaseNoticeExpiry(_purchaseNoticeUntil);
    }

    private static void ClearPurchaseNotice()
    {
        _purchaseNotice = null;
        _purchaseNoticeUpgradeId = null;
        _purchaseNoticeUntil = 0f;
    }

    // The notice belongs to the upgrade it refused: another upgrade's panel must not inherit it.
    private static bool TryGetPurchaseNotice(string upgradeId, out string text, out Color color)
    {
        text = null;
        color = _purchaseNoticeColor;
        if (string.IsNullOrEmpty(_purchaseNotice)
            || !string.Equals(upgradeId, _purchaseNoticeUpgradeId, StringComparison.OrdinalIgnoreCase))
            return false;

        if (Time.unscaledTime > _purchaseNoticeUntil)
        {
            ClearPurchaseNotice();
            return false;
        }

        text = _purchaseNotice;
        return true;
    }

    // Nothing repaints the panel on its own, so the notice needs a timer to take itself off screen.
    private static void SchedulePurchaseNoticeExpiry(float until)
    {
        if (_root == null) return;
        var host = _root.GetComponent<MenuController>();
        if (host != null && host.isActiveAndEnabled)
            host.StartCoroutine(PurchaseNoticeExpiryRoutine(until));
    }

    private static IEnumerator PurchaseNoticeExpiryRoutine(float until)
    {
        while (Time.unscaledTime <= until)
            yield return null;

        // A newer notice replaced this one and scheduled its own expiry.
        if (_purchaseNoticeUntil != until)
            yield break;

        Y4NGZUpgradeNode selection = currentSelection;
        bool wasVisible = selection != null
            && string.Equals(selection.Id, _purchaseNoticeUpgradeId, StringComparison.OrdinalIgnoreCase);
        ClearPurchaseNotice();

        if (wasVisible && _root != null && _root.activeInHierarchy && _detailView != null)
            ShowActiveUpgradeCatalog(selection.SharedUpgrade);
    }

    /// <summary>
    /// Why the manager refused, in the player's terms. A family whose identity is still
    /// unsettled reports the wait rather than a missing mod (#435): Late Game Upgrades is
    /// installed and loading, and the rank on offer would change meaning the moment it finishes.
    /// </summary>
    private static string DescribePurchaseFailure(Y4NGZUpgradePurchaseResult result, string upgradeId)
    {
        switch (result)
        {
            case Y4NGZUpgradePurchaseResult.PriceChanged:
                return "PRICE CHANGED - NOTHING CHARGED - BUY AGAIN AT THE NEW QUOTE";
            case Y4NGZUpgradePurchaseResult.SaveUnavailable:
                return "SAVE NOT READY - NOTHING CHARGED";
            case Y4NGZUpgradePurchaseResult.ProviderUnavailable:
                return Y4NGZUpgradeManager.IsFamilyPending(upgradeId)
                    ? "LATE GAME UPGRADES IS STILL LOADING - NOTHING CHARGED"
                    : "PROVIDER NOT READY - NOTHING CHARGED";
            case Y4NGZUpgradePurchaseResult.NotEnoughCurrency:
                return "NOT ENOUGH TOKENS";
            case Y4NGZUpgradePurchaseResult.Maxed:
                return "ALREADY AT MAX TIER";
            case Y4NGZUpgradePurchaseResult.GateLocked:
                return "TREE REQUIREMENT NOT MET";
            case Y4NGZUpgradePurchaseResult.PrerequisiteLocked:
                return "PREREQUISITE NOT MET";
            case Y4NGZUpgradePurchaseResult.RulesPending:
                return "HOST SETTINGS NOT READY - NOTHING CHARGED";
            default:
                return "PURCHASE REFUSED - NOTHING CHARGED";
        }
    }

    private static void RefreshCurrencyDisplay()
    {
        if (_currencyText == null) return;

        int amount = 0;
        try { amount = CurrencyManager.Instance.CurrencyAmount; } catch { }

        // Always the positive wallet slot: in a one-to-five token economy a
        // low-balance warning would be red almost all the time. A refused
        // purchase still flashes Danger through PulseCurrency.
        _currencyText.color = Palette.Gold;
        _currencyText.text  = FormatMarks(amount);
    }

    private static void PulseCurrency(Color flashColor)
    {
        if (_currencyText == null || _root == null || (Plugin.ReduceMenuMotion?.Value ?? false)) return;
        var host = _root.GetComponent<MenuController>();
        if (host != null && host.isActiveAndEnabled)
            host.StartCoroutine(PulseCurrencyRoutine(_currencyText, flashColor));
    }

    // Colour only: the label's scale belongs to the prefab.
    private static IEnumerator PulseCurrencyRoutine(TMP_Text target, Color flashColor)
    {
        if (target == null) yield break;

        Color baseColor = target.color;
        const float duration = 0.18f;

        for (float t = 0f; t < duration; t += Time.unscaledDeltaTime)
        {
            if (target == null) yield break;
            target.color = Color.Lerp(flashColor, baseColor, Mathf.Clamp01(t / duration));
            yield return null;
        }

        if (target != null) target.color = baseColor;
    }
}
