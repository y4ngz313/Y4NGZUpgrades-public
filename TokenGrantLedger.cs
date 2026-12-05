using System;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// The token ledger's arithmetic over one save's state: a grant id pays once, and the balance
    /// adds without going below zero or past <see cref="int.MaxValue"/>. The grant ids are never
    /// trimmed, so an old grant can never pay again. Unity-free so the checks run it directly.
    /// </summary>
    internal static class TokenGrantLedger
    {
        /// <summary>Records <paramref name="grantId"/> and adds <paramref name="amount"/>; false,
        /// changing nothing, when the save already holds the id.</summary>
        internal static bool TryPay(ProgressionState state, string grantId, int amount)
        {
            if (!state.ExternalTokenGrantIds.Add(grantId))
                return false;

            state.UpgradeCurrency = AddClamped(state.UpgradeCurrency, amount);
            return true;
        }

        /// <summary>The sum of both values with negatives counted as zero, saturating at
        /// <see cref="int.MaxValue"/>. The progression balance and its XP counters all add through it.</summary>
        internal static int AddClamped(int current, int amount)
        {
            long updated = (long)Math.Max(0, current) + Math.Max(0, amount);
            return (int)Math.Min(int.MaxValue, updated);
        }
    }
}
