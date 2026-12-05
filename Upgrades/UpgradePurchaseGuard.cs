using System;

namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>
    /// The refusals <c>Y4NGZUpgradeManager.Purchase</c> checks before it reads a level, a lock or
    /// the wallet, in their fixed order: an unknown upgrade, a family whose identity Late Game
    /// Upgrades has not settled (#435), a lobby client still waiting for the host's skill-tree
    /// settings (#806), and a save key that does not resolve (#213). A check runs only when every
    /// earlier one passed, and the save check, which switches to the current save, runs last.
    /// Nothing is charged on any refusal.
    ///
    /// Unity-free on purpose: the deterministic checks run this exact order.
    /// </summary>
    internal static class UpgradePurchaseGuard
    {
        /// <param name="known">An upgrade matched the id or name.</param>
        /// <param name="upgradeId">The matched upgrade's id.</param>
        /// <param name="isFamilyPending">The upgrade's native family is still resolving.</param>
        /// <param name="waitingForHost">This client has not received the host's skill-tree settings.</param>
        /// <param name="switchToCurrentSave">Switches to the current save; false when no save key resolves.</param>
        /// <returns>The refusal, or null when the purchase may go on.</returns>
        internal static Y4NGZUpgradePurchaseResult? Refusal(
            bool known,
            string upgradeId,
            Func<string, bool> isFamilyPending,
            Func<bool> waitingForHost,
            Func<bool> switchToCurrentSave)
        {
            if (!known)
                return Y4NGZUpgradePurchaseResult.UnknownUpgrade;

            // The rank bought now would change meaning the moment Late Game Upgrades finishes
            // loading.
            if (isFamilyPending(upgradeId))
                return Y4NGZUpgradePurchaseResult.ProviderUnavailable;

            // Until the host's settings arrive the gates and requirements here are only this
            // player's own, so nothing is sold.
            if (waitingForHost())
                return Y4NGZUpgradePurchaseResult.RulesPending;

            // The save key has to resolve before any token moves; otherwise the tokens are spent
            // for real while the level lands on state that is never written to disk.
            if (!switchToCurrentSave())
                return Y4NGZUpgradePurchaseResult.SaveUnavailable;

            return null;
        }
    }
}
