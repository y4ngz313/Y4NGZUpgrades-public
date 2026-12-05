using System.Collections.Generic;
using Y4NGZUpgrades;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Gui
{
    internal sealed class CurrencyManager
    {
        internal static readonly CurrencyManager Instance = new CurrencyManager();

        // The SPENDABLE balance (banked minus outstanding reservations), so affordability reads
        // the same number TrySpend subtracts from. Spend through TrySpend; set an absolute banked
        // value through ProgressionApi.SetUpgradeCurrency.
        public int CurrencyAmount => ProgressionApi.AvailableTokens;

        /// <summary>
        /// Spends against the same spendable balance the affordability check reads, and subtracts
        /// from the banked total so an outstanding reservation is not erased. #213.
        /// </summary>
        public bool TrySpend(int amount)
        {
            if (amount <= 0)
                return true;
            if (ProgressionApi.AvailableTokens < amount)
                return false;

            ProgressionApi.AddTokens(-amount);
            return true;
        }
    }

    internal static class UpgradeApi
    {
        public static IReadOnlyList<Y4NGZUpgradeNode> GetUpgradeNodes()
        {
            return Y4NGZUpgradeManager.GetUpgradeNodes();
        }

        /// <param name="quotedPrice">
        /// Exact price the button label showed. The manager refuses the transaction if the live
        /// price disagrees, so the caller must surface the result rather than assume success. #213.
        /// </param>
        public static Y4NGZUpgradePurchaseResult TriggerUpgradeRankup(
            Y4NGZUpgradeNode node,
            int quotedPrice = UpgradePurchaseFlow.NoQuotedPrice)
        {
            if (node == null)
                return Y4NGZUpgradePurchaseResult.UnknownUpgrade;

            Y4NGZUpgradePurchaseResult result = Y4NGZUpgradeManager.Purchase(node.Id, quotedPrice);
            if (result != Y4NGZUpgradePurchaseResult.Success)
                Plugin.CustomLogger?.LogWarning($"[Y4NGZMenu] Purchase of '{node.Name}' returned {result}.");
            return result;
        }
    }
}
