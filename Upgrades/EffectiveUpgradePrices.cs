using System;

namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>
    /// The resolved unlock price and subsequent rank prices for one catalog row.
    /// </summary>
    internal readonly struct EffectiveUpgradePrices
    {
        internal EffectiveUpgradePrices(int unlockPrice, int[] tierPrices)
        {
            UnlockPrice = Math.Max(0, unlockPrice);
            TierPrices = tierPrices ?? Array.Empty<int>();
        }

        internal int UnlockPrice { get; }
        internal int[] TierPrices { get; }
    }

}
