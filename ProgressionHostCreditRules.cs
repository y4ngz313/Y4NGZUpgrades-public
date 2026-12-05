using System.Collections.Generic;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Unity-free rules for the host credit message: the host applies some hits for a remote
    /// attacker (Better Armory drivers, firearms, fire and burn ticks) and completes a mainframe
    /// hack server-side, so only the host knows who earned it. It tells that one client, which
    /// then stamps or pays its own ledger exactly as for a hit or hack it made itself.
    /// </summary>
    internal static class ProgressionHostCreditRules
    {
        internal const byte EnemyHitKind = 1;
        internal const byte MainframeHackKind = 2;

        /// <summary><c>byte kind</c>, <c>ulong epoch</c>, <c>ulong levelToken</c>, <c>ulong networkObjectId</c>.</summary>
        internal const int PayloadBytes = 1 + 8 + 8 + 8;

        internal enum Receipt
        {
            Accept,
            NotFromServer,
            ReceiverIsServer,
            ShortPayload,
            UnknownKind,
            StaleRound,
            ObjectMissing,
        }

        internal enum MainframeRoute
        {
            Off,
            /// <summary>LethalCCTV's hacking overlay success callback pays the local hacker.</summary>
            Overlay,
            /// <summary>The host's <c>MainframeSupport.CompleteActionServer</c> pays the hacker.</summary>
            HostCompletion,
        }

        internal enum MainframeCredit
        {
            Nobody,
            HostInPlace,
            RemoteHacker,
        }

        /// <summary>
        /// True on the server when a hit it applied names a connected remote attacker. A client
        /// sees every remote hit as the host's and sends nothing; the host's own hits stamp its own
        /// ledger in the postfix; a hit with no attacker (ground fire left without a source)
        /// credits nobody.
        /// </summary>
        internal static bool ShouldCreditRemoteAttacker(
            bool isServer,
            bool attackerPresent,
            ulong attackerClientId,
            ulong hostClientId,
            bool attackerConnected)
        {
            return isServer && attackerPresent && attackerClientId != hostClientId && attackerConnected;
        }

        /// <summary>Host side: who a server-completed mainframe hack pays.</summary>
        internal static MainframeCredit PickMainframeCredit(ulong hackerClientId, ulong hostClientId, bool hackerConnected)
        {
            if (hackerClientId == hostClientId)
                return MainframeCredit.HostInPlace;

            return ShouldCreditRemoteAttacker(true, true, hackerClientId, hostClientId, hackerConnected)
                ? MainframeCredit.RemoteHacker
                : MainframeCredit.Nobody;
        }

        internal static bool IsKnownKind(byte kind)
        {
            return kind == EnemyHitKind || kind == MainframeHackKind;
        }

        /// <summary>Client side: the first reason a received credit is dropped, or Accept.</summary>
        internal static Receipt ClassifyReceipt(
            ulong senderClientId,
            ulong serverClientId,
            bool receiverIsServer,
            bool payloadComplete,
            byte kind,
            bool currentRound,
            bool objectFound)
        {
            if (senderClientId != serverClientId)
                return Receipt.NotFromServer;
            if (receiverIsServer)
                return Receipt.ReceiverIsServer;
            if (!payloadComplete)
                return Receipt.ShortPayload;
            if (!IsKnownKind(kind))
                return Receipt.UnknownKind;
            if (!currentRound)
                return Receipt.StaleRound;
            return objectFound ? Receipt.Accept : Receipt.ObjectMissing;
        }

        /// <summary>
        /// LethalCCTV 1.3.2 has the hacking overlay and no <c>CompleteActionServer</c>; later
        /// builds have no overlay. When both are found the overlay wins, so one hack is never paid
        /// through both.
        /// </summary>
        internal static MainframeRoute PickMainframeRoute(bool lethalCctvLoaded, bool overlayFound, bool hostCompletionFound)
        {
            if (!lethalCctvLoaded)
                return MainframeRoute.Off;
            if (overlayFound)
                return MainframeRoute.Overlay;
            return hostCompletionFound ? MainframeRoute.HostCompletion : MainframeRoute.Off;
        }

        /// <summary>
        /// Host side: at most one enemy-hit credit per attacker and enemy every
        /// <see cref="IntervalSeconds"/> of game time (<c>Time.time</c>, the clock the kill ledger
        /// stamps with). A blocked hit does not move the stamp, so the first hit of every interval
        /// is sent and the newest credit is at most 0.5 s older than the killing hit, inside the
        /// kill window, which is clamped to at least 1 s.
        /// </summary>
        internal sealed class HitDebounce
        {
            internal const float IntervalSeconds = 0.5f;

            private readonly Dictionary<(ulong Attacker, ulong Enemy), float> _lastSent =
                new Dictionary<(ulong Attacker, ulong Enemy), float>();

            internal bool TryPass(ulong attackerClientId, ulong enemyObjectId, float now)
            {
                var key = (attackerClientId, enemyObjectId);
                if (_lastSent.TryGetValue(key, out float last) && now - last < IntervalSeconds)
                    return false;

                _lastSent[key] = now;
                return true;
            }

            internal void Clear()
            {
                _lastSent.Clear();
            }
        }
    }
}
