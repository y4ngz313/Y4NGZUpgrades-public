namespace Y4NGZUpgrades.Patches
{
    internal enum InspireGestureVerdict
    {
        Relay,
        UnknownSender,
        SenderNotAlive,
        PlayerMismatch,
        NoInspire
    }

    internal enum GestureCancelVerdict
    {
        Relay,
        UnknownSender,
        PlayerMismatch
    }

    /// <summary>
    /// Host checks for a client's gesture messages before they are applied and relayed. The sender
    /// is the transport connection, never the payload: the payload player id must be the sender's
    /// own player. An Inspire gesture also needs that player alive, controlled, and owning the
    /// Inspire perk.
    /// </summary>
    internal static class ForemanGestureRelayRules
    {
        // Checked in this order; first failure wins.
        internal static InspireGestureVerdict EvaluateHostInspireGesture(
            bool senderFound, bool senderAliveAndControlled, int senderPlayerId, int gesturePlayerId, int senderInspireTier)
        {
            if (!senderFound)
                return InspireGestureVerdict.UnknownSender;
            if (!senderAliveAndControlled)
                return InspireGestureVerdict.SenderNotAlive;
            if (senderPlayerId != gesturePlayerId)
                return InspireGestureVerdict.PlayerMismatch;
            if (senderInspireTier < 1)
                return InspireGestureVerdict.NoInspire;
            return InspireGestureVerdict.Relay;
        }

        // Host check for a client's gesture cancel before it is applied and relayed: the payload
        // player must be the transport sender's own player. No alive or perk requirement, because
        // a cancel only ends a presentation. Checked in this order; first failure wins.
        internal static GestureCancelVerdict EvaluateHostGestureCancel(
            bool senderFound, int senderPlayerId, int gesturePlayerId)
        {
            if (!senderFound)
                return GestureCancelVerdict.UnknownSender;
            if (senderPlayerId != gesturePlayerId)
                return GestureCancelVerdict.PlayerMismatch;
            return GestureCancelVerdict.Relay;
        }
    }
}
