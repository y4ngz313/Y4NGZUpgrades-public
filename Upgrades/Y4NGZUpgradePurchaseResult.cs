namespace Y4NGZUpgrades.Upgrades
{
    public enum Y4NGZUpgradePurchaseResult
    {
        Success,
        UnknownUpgrade,
        Maxed,
        GateLocked,
        PrerequisiteLocked,
        NotEnoughCurrency,
        /// <summary>No save key resolves yet, so the purchase could not be persisted. #213.</summary>
        SaveUnavailable,
        /// <summary>The live price no longer matches the price the caller quoted. #213.</summary>
        PriceChanged,
        ProviderUnavailable,
        /// <summary>A client in a lobby has not received the host's skill-tree settings yet (#806).</summary>
        RulesPending
    }
}
