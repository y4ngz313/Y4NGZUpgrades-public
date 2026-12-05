using System;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Unity-free rules for Contracted's contract reward XP: a reward package the host configured
    /// with <c>xp:N</c> pays every player N XP once when the contract succeeds.
    ///
    /// The host publishes one copy per participant, each naming its player
    /// (<c>contract.reward.xp.{roundId}.{actionId}.crew.{player}</c>) with the amount in
    /// <c>Count</c>, and every peer sees every copy. Each peer pays its own player once per award
    /// whichever copy it sees, so the award key drops the player segment; two <c>xp</c> entries in
    /// one package carry two action ids and pay twice. The amount is flat, never risk-scaled. The
    /// award reaches every player, ship-sitters included, so it proves no participation in the
    /// contract (<see cref="ContractActCatalog.CountsAsParticipation"/>) and decorates no Company
    /// report line.
    /// </summary>
    internal static class ContractRewardXpPolicy
    {
        /// <summary>Contracted's <c>ContractProgressionEventKind</c> member name for the award.</summary>
        internal const string Kind = "ContractRewardXp";

        /// <summary>The most one award pays; Contracted caps each <c>xp</c> entry at the same amount.</summary>
        internal const int MaxAmount = 2000;

        internal static bool IsKind(string kind)
        {
            return string.Equals(kind, Kind, StringComparison.Ordinal);
        }

        /// <summary>The once-per-round key every player's copy of one award shares.</summary>
        internal static string AwardKey(string eventId)
        {
            return ContractEventAttribution.WithoutPlayerTail(eventId);
        }

        /// <summary>The XP one copy pays: its <c>Count</c> clamped to 0..<see cref="MaxAmount"/>.</summary>
        internal static int Amount(int count)
        {
            return count <= 0 ? 0 : Math.Min(count, MaxAmount);
        }
    }
}
