using System;

namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>The timing every <see cref="HostRulesClient{TSnapshot}"/> shares.</summary>
    internal static class HostRulesClient
    {
        internal const float RequestRetrySeconds = 1.5f;
        internal const float NoSnapshotGraceSeconds = 12f;
    }

    /// <summary>
    /// A lobby client's wait for one kind of host settings, over one <see cref="IHostRules{TSnapshot}"/>.
    /// Unity-free so the checks drive the same timing the plugin runs: ask at once and again every
    /// 1.5 s, fall back to this player's own settings once when 12 s pass with no answer; a snapshot
    /// that arrives after that still wins. A host never waits.
    ///
    /// The plugin's network class for those settings passes in the clock and the network send, and
    /// calls these members from its lobby registration, its per-frame tick, its snapshot handler
    /// and its Disconnect subscriber. Every member runs on the main thread.
    /// </summary>
    internal sealed class HostRulesClient<TSnapshot>
    {
        private readonly IHostRules<TSnapshot> _rules;
        private readonly Func<float> _clock;
        private readonly Action _sendRequest;
        private readonly string _noSnapshotReason;
        private float _nextRequestAt;
        private float _fallbackAt;

        /// <param name="rules">The settings this client moves between states.</param>
        /// <param name="clock">Seconds, unscaled by the game's time scale.</param>
        /// <param name="sendRequest">Asks the host for its settings once.</param>
        /// <param name="noSnapshotReason">The fallback's reason when the host never answers.</param>
        internal HostRulesClient(
            IHostRules<TSnapshot> rules, Func<float> clock, Action sendRequest, string noSnapshotReason)
        {
            _rules = rules ?? throw new ArgumentNullException(nameof(rules));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _sendRequest = sendRequest ?? throw new ArgumentNullException(nameof(sendRequest));
            _noSnapshotReason = noSnapshotReason ?? throw new ArgumentNullException(nameof(noSnapshotReason));
        }

        /// <summary>True while a client waits for the host's first answer.</summary>
        internal bool Waiting { get; private set; }

        /// <summary>
        /// A lobby starts. Every lobby starts on this player's own settings, so a missed Disconnect
        /// carries no host settings or wait into the next one; a client then waits for the host's
        /// settings and asks at once.
        /// </summary>
        internal void StartLobby(bool host)
        {
            Waiting = false;
            _rules.ResetToLocal();
            if (host)
                return;

            Waiting = true;
            _fallbackAt = _clock() + HostRulesClient.NoSnapshotGraceSeconds;
            _nextRequestAt = 0f;
            _rules.BeginWaitingForHost();
            RequestIfDue();
        }

        /// <summary>Per frame: resends the request while waiting, and ends a wait the host never answered.</summary>
        internal void Tick()
        {
            if (!Waiting)
                return;

            if (_clock() < _fallbackAt)
            {
                RequestIfDue();
                return;
            }

            FallBack(_noSnapshotReason);
        }

        /// <summary>
        /// The host's settings arrived and decoded. Ends the wait; returns true when the settings in
        /// use changed, false when they equal the settings already in use.
        /// </summary>
        internal bool SnapshotArrived(TSnapshot snapshot)
        {
            Waiting = false;
            return _rules.ApplyHostSnapshot(snapshot);
        }

        /// <summary>The host sent settings that could not be read: this player's own settings apply.</summary>
        internal void SnapshotUnreadable(string reason)
        {
            FallBack(reason);
        }

        /// <summary>The lobby was left: no wait, back to this player's own settings.</summary>
        internal void Leave()
        {
            Waiting = false;
            _nextRequestAt = 0f;
            _fallbackAt = 0f;
            _rules.ResetToLocal();
        }

        private void FallBack(string reason)
        {
            Waiting = false;
            _rules.FallBackToLocal(reason);
        }

        private void RequestIfDue()
        {
            float now = _clock();
            if (now < _nextRequestAt)
                return;

            _nextRequestAt = now + HostRulesClient.RequestRetrySeconds;
            _sendRequest();
        }
    }
}
