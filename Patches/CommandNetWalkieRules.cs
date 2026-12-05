namespace Y4NGZUpgrades.Patches
{
    internal enum WalkieHostDecision
    {
        OwnBroadcast,
        Accept,
        DropUnknownPlayer,
        DropForgedPlayer,
        DropNotAlive,
        DropNoSupervisor
    }

    /// <summary>
    /// Supervisor walkie rules: which CommandNet_Walkie_v2 messages the host applies and relays, which
    /// relays a client applies, and which real and virtual walkies play the transmit start and stop
    /// clicks. The sender is the transport connection, never the payload.
    /// </summary>
    internal static class CommandNetWalkieRules
    {
        // Checked in this order; first match wins. A stop needs identity only: it only clears state,
        // and requiring the tier would leave a voice on the radio when the tier record drops
        // mid-transmission.
        internal static WalkieHostDecision EvaluateHost(
            ulong senderClientId,
            ulong hostClientId,
            bool playerExists,
            ulong playerActualClientId,
            bool playerControlled,
            bool playerDead,
            int supervisorTier,
            bool speaking)
        {
            if (senderClientId == hostClientId)
                return WalkieHostDecision.OwnBroadcast;
            if (!playerExists)
                return WalkieHostDecision.DropUnknownPlayer;
            if (playerActualClientId != senderClientId)
                return WalkieHostDecision.DropForgedPlayer;
            if (!speaking)
                return WalkieHostDecision.Accept;
            if (!playerControlled || playerDead)
                return WalkieHostDecision.DropNotAlive;
            if (supervisorTier < 1)
                return WalkieHostDecision.DropNoSupervisor;
            return WalkieHostDecision.Accept;
        }

        // A client applies only the host's relays, and never one about itself: the local player's
        // own state is applied when the key changes.
        internal static bool ClientAccepts(ulong senderClientId, ulong serverClientId, int playerId, int localPlayerId)
        {
            return senderClientId == serverClientId && playerId != localPlayerId;
        }

        // Vanilla's transmit click set: every switched-on walkie, except a pocketed one whose holder
        // holds another walkie; on a stop, also except the speaker's own.
        internal static bool RealWalkieClicks(
            bool start, bool switchedOn, bool heldBySpeaker, bool pocketedWhileHolderHoldsAnotherWalkie)
        {
            return switchedOn && !pocketedWhileHolderHoldsAnotherWalkie && (start || !heldBySpeaker);
        }

        // The virtual walkie clicks like a vanilla walkie in a living Supervisor's hand, and stays
        // silent only when that Supervisor's own walkie plays the real click for this transition.
        internal static bool VirtualWalkieClicks(
            bool start, bool isSpeaker, bool hasVirtualWalkie, bool aliveAndControlled, bool ownRealWalkieClicks)
        {
            return hasVirtualWalkie && aliveAndControlled && !ownRealWalkieClicks && (start || !isSpeaker);
        }
    }
}
