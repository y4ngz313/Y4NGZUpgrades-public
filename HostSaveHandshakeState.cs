namespace Y4NGZUpgrades
{
    internal enum HostSaveScope
    {
        /// <summary>Hosting or solo: the local save identity is authoritative.</summary>
        UseLocalSave = 0,

        /// <summary>Joined a remote host whose save identity is known.</summary>
        UseHostKey = 1,

        /// <summary>Joined a remote host, identity not yet delivered: persist nothing.</summary>
        Pending = 2
    }

    /// <summary>
    /// Unity-free client handshake timing and lobby-boundary rules for <see cref="HostSaveIdentity"/>.
    ///
    /// Two invariants prevent false timeouts on modded lobby connects and reconnects:
    /// <list type="number">
    /// <item><see cref="IsJoinedRemoteClient"/> excludes <c>shutdownInProgress</c>, so a
    /// <see cref="SaveKey"/> resolution during <c>GameNetworkManager.Disconnect</c> (before Netcode's
    /// end-of-frame <c>ShutdownInternal</c> clears <c>IsListening</c>) never re-arms the grace timer
    /// into the next lobby.</item>
    /// <item>Neither the retry backoff nor the 12 s no-reply grace timer starts until this client is
    /// connected AND its named-message reply handlers are registered on the current
    /// <c>CustomMessagingManager</c>, and fallback requires at least
    /// <see cref="MinRequestsBeforeFallback"/> distinct retry attempts so a single multi-second scene
    /// or bundle load stall cannot time out after one frame.</item>
    /// </list>
    /// </summary>
    internal sealed class HostSaveHandshakeState
    {
        internal const float RequestRetrySeconds = 1.5f;
        internal const float NoReplyGraceSeconds = 12f;
        internal const int MinRequestsBeforeFallback = 4;

        internal bool HostSpeaksProtocol { get; private set; }
        internal float NextRequestAt { get; private set; }
        internal float GraceExpiresAt { get; private set; }
        internal int RequestAttempts { get; private set; }
        internal bool FallbackLogged { get; private set; }
        internal bool ReverifyRequested { get; private set; }

        internal static bool IsJoinedRemoteClient(
            bool hasNetwork,
            bool isListening,
            bool shutdownInProgress,
            bool isClient,
            bool isServer)
        {
            return hasNetwork
                   && isListening
                   && !shutdownInProgress
                   && isClient
                   && !isServer;
        }

        internal void Reset()
        {
            HostSpeaksProtocol = false;
            NextRequestAt = 0f;
            GraceExpiresAt = 0f;
            RequestAttempts = 0;
            FallbackLogged = false;
            ReverifyRequested = false;
        }

        internal void ForceNextRequestDue()
        {
            NextRequestAt = 0f;
        }

        internal void RequestReverify()
        {
            NextRequestAt = 0f;
            ReverifyRequested = true;
        }

        internal bool ConsumeReverifyIfReady(bool readyToExchange)
        {
            if (!ReverifyRequested || !readyToExchange)
                return false;

            ReverifyRequested = false;
            return true;
        }

        internal void MarkHostSpokeProtocol()
        {
            HostSpeaksProtocol = true;
        }

        internal void MarkIdentityApplied()
        {
            HostSpeaksProtocol = true;
            FallbackLogged = false;
            ReverifyRequested = false;
        }

        internal HostSaveScope EvaluatePending(
            float now,
            bool readyToExchange,
            out bool shouldSendRequest,
            out bool shouldTriggerFallback)
        {
            shouldSendRequest = false;
            shouldTriggerFallback = false;

            if (readyToExchange && now >= NextRequestAt)
            {
                shouldSendRequest = true;
                ReverifyRequested = false;
                NextRequestAt = now + RequestRetrySeconds;
                RequestAttempts++;
                if (GraceExpiresAt <= 0f)
                    GraceExpiresAt = now + NoReplyGraceSeconds;
            }

            if (!HostSpeaksProtocol
                && GraceExpiresAt > 0f
                && RequestAttempts >= MinRequestsBeforeFallback
                && now >= GraceExpiresAt)
            {
                if (!FallbackLogged)
                {
                    FallbackLogged = true;
                    shouldTriggerFallback = true;
                }

                return HostSaveScope.UseLocalSave;
            }

            return HostSaveScope.Pending;
        }
    }
}
