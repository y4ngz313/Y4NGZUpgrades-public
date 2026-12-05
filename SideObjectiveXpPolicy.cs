using System;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Unity-free rules for Contracted's side-objective awards (Y4NGZCompany#1684, Company #1195).
    ///
    /// The host publishes three kinds through the same progression seam as contract events, and
    /// every peer sees every copy. A step and a reward claim are paid like any contract act: only
    /// to the player the copy names, and Company already sends one copy per participant when it
    /// could name nobody. A completion is the crew's: Company names one player (the last step's
    /// actor or the case opener) or fans out one copy per participant, and every peer pays its
    /// own player once per objective whichever copies it sees.
    ///
    /// Side objectives are not contract work, so none of these kinds proves participation in the
    /// round's contract (see <see cref="ContractActCatalog.CountsAsParticipation"/>).
    /// </summary>
    internal static class SideObjectiveXpPolicy
    {
        internal const string SideObjectiveStepCompleted = "SideObjectiveStepCompleted";
        internal const string SideObjectiveCompleted = "SideObjectiveCompleted";
        internal const string SideObjectiveRewardClaimed = "SideObjectiveRewardClaimed";

        internal const int DefaultStepXp = 5;
        internal const int DefaultCompletedXp = 25;
        internal const int DefaultRewardClaimedXp = 10;

        internal const string StepLabel = "Side objective step";
        internal const string CompletedLabel = "Side objective done";
        internal const string RewardClaimedLabel = "Side reward claimed";

        // Company's ContractProgressionEventIds.UnknownPlayerClientId; its Publish drops such a copy.
        internal const ulong UnknownPlayerClientId = ulong.MaxValue;

        /// <summary>True for exactly the three side-objective kind names; anything else is not one.</summary>
        internal static bool IsSideObjectiveKind(string kind)
        {
            return string.Equals(kind, SideObjectiveStepCompleted, StringComparison.Ordinal)
                   || string.Equals(kind, SideObjectiveCompleted, StringComparison.Ordinal)
                   || string.Equals(kind, SideObjectiveRewardClaimed, StringComparison.Ordinal);
        }

        /// <summary>
        /// Whether this peer pays its own player for one copy. A completion pays every player
        /// whichever player the copy names; a step or reward claim pays only the named player.
        /// A copy naming the unknown-player sentinel pays nobody: Company drops it, but this
        /// postfix still sees it.
        /// </summary>
        internal static bool ShouldPayLocal(string kind, ulong eventPlayerClientId, ulong localClientId)
        {
            if (eventPlayerClientId == UnknownPlayerClientId)
                return false;

            return string.Equals(kind, SideObjectiveCompleted, StringComparison.Ordinal)
                   || eventPlayerClientId == localClientId;
        }

        /// <summary>
        /// The once-per-round dedupe key. A completion drops its trailing player segment
        /// (<see cref="ContractEventAttribution.WithoutPlayerTail"/>), so the attributed copy and
        /// every fan-out copy of one objective share a key and pay once. Steps and reward claims
        /// keep their own event id.
        /// </summary>
        internal static string AwardKey(string kind, string eventId)
        {
            return string.Equals(kind, SideObjectiveCompleted, StringComparison.Ordinal)
                ? ContractEventAttribution.WithoutPlayerTail(eventId)
                : eventId;
        }

        /// <summary>
        /// Whether the award goes to the hidden <c>crew.</c> report bucket (#1201): a crew award,
        /// or a completion credited to someone else, so no player's Notes claim an act that player
        /// did not do. The named player's own copy keeps its personal line.
        /// </summary>
        internal static bool ReportsAsCrew(bool eventCrewWide, ulong eventPlayerClientId, ulong localClientId)
        {
            return eventCrewWide || eventPlayerClientId != localClientId;
        }
    }
}
