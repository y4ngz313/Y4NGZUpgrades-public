using System;
using System.Collections.Generic;

namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>
    /// A host's sends of one kind of settings to the clients that asked for them: at most one send per
    /// asker per <see cref="MinSendIntervalSeconds"/>, answer or resend, and each send carries the
    /// newest settings. A request the limit denies still records its asker, so the next resend reaches
    /// it. Unity-free; every member runs on the main thread.
    /// </summary>
    internal sealed class HostRulesAnswers
    {
        internal const float MinSendIntervalSeconds = 1f;

        private readonly Func<float> _clock;
        private readonly List<ulong> _ids = new List<ulong>();
        private readonly List<float> _sentAt = new List<float>();
        private readonly List<bool> _owed = new List<bool>();
        private int _owedCount;

        /// <param name="clock">Seconds, unscaled by the game's time scale.</param>
        internal HostRulesAnswers(Func<float> clock)
        {
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        }

        /// <summary>How many askers are recorded.</summary>
        internal int Count => _ids.Count;

        /// <summary>True while a recorded asker has not yet been sent the newest settings.</summary>
        internal bool AnyOwed => _owedCount > 0;

        /// <summary>
        /// A request from <paramref name="id"/> arrived; the asker is recorded either way. True, and the
        /// send is stamped, when it is to be answered now: its first request, or one at least
        /// <see cref="MinSendIntervalSeconds"/> after the last send to it. The answer carries the newest
        /// settings, so the asker is owed nothing after it.
        /// </summary>
        internal bool TryAnswer(ulong id)
        {
            float now = _clock();
            int index = _ids.IndexOf(id);
            if (index < 0)
            {
                _ids.Add(id);
                _sentAt.Add(now);
                _owed.Add(false);
                return true;
            }

            if (now - _sentAt[index] < MinSendIntervalSeconds)
                return false;

            _sentAt[index] = now;
            SetOwed(index, false);
            return true;
        }

        /// <summary>The settings changed: every recorded asker is owed the newest.</summary>
        internal void OweAll()
        {
            for (int i = 0; i < _owed.Count; i++)
                SetOwed(i, true);
        }

        /// <summary>
        /// Appends to <paramref name="due"/> each owed asker whose last send is at least
        /// <see cref="MinSendIntervalSeconds"/> old, and counts it as sent now.
        /// </summary>
        internal void TakeDue(List<ulong> due)
        {
            if (_owedCount == 0)
                return;

            float now = _clock();
            for (int i = 0; i < _ids.Count; i++)
            {
                if (!_owed[i] || now - _sentAt[i] < MinSendIntervalSeconds)
                    continue;

                due.Add(_ids[i]);
                _sentAt[i] = now;
                SetOwed(i, false);
            }
        }

        /// <summary>The asker left: it is no longer recorded or owed anything.</summary>
        internal void Forget(ulong id)
        {
            int index = _ids.IndexOf(id);
            if (index < 0)
                return;

            SetOwed(index, false);
            _ids.RemoveAt(index);
            _sentAt.RemoveAt(index);
            _owed.RemoveAt(index);
        }

        /// <summary>A lobby starts or ends: nobody is recorded.</summary>
        internal void Clear()
        {
            _ids.Clear();
            _sentAt.Clear();
            _owed.Clear();
            _owedCount = 0;
        }

        private void SetOwed(int index, bool owed)
        {
            if (_owed[index] == owed)
                return;

            _owed[index] = owed;
            _owedCount += owed ? 1 : -1;
        }
    }
}
