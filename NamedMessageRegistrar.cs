using System;
using System.Collections;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Registers every owner's named-message handlers, in list order, once per
    /// CustomMessagingManager instance (keyed by <see cref="NamedMessageLatch"/>). Unity-free: the
    /// network type is a parameter, so verification/RoundHubChecks compiles this file;
    /// <c>NamedMessageSetup</c> wires it to Netcode.
    /// </summary>
    internal sealed class NamedMessageRegistrar<TNetwork> where TNetwork : class
    {
        /// <summary>Reads the live network, its messaging manager and whether a shutdown is pending.</summary>
        internal delegate TNetwork NetworkReader(out object messaging, out bool shutdownInProgress);

        private readonly (string Owner, Action<TNetwork> Register)[] _entries;
        private readonly NamedMessageLatch _latch = new NamedMessageLatch();

        internal NamedMessageRegistrar(params (string Owner, Action<TNetwork> Register)[] entries)
        {
            _entries = entries;
        }

        /// <summary>True while a <see cref="RetryEachFrame"/> routine waits; cleared when it registers or on <see cref="Disarm"/>.</summary>
        internal bool Retrying { get; private set; }

        /// <summary>
        /// False when the caller must retry: no network or messaging manager yet, or a shutdown is
        /// pending; nothing is registered then. True when the handlers are on this manager,
        /// registered now or already.
        /// </summary>
        internal bool TryRegister(TNetwork network, object messaging, bool shutdownInProgress)
        {
            if (network == null || messaging == null || shutdownInProgress)
                return false;
            if (!_latch.TryArm(messaging, shutdownInProgress))
                return true;

            for (int i = 0; i < _entries.Length; i++)
            {
                try
                {
                    _entries[i].Register(network);
                }
                catch (Exception ex)
                {
                    string owner = _entries[i].Owner;
                    Plugin.Log?.LogError(
                        $"[Y4NGZUpgrades.Messages] {owner} could not register its named-message handlers; " +
                        $"its messages are ignored until the next lobby and the other owners registered; " +
                        $"check {owner}.RegisterNetworkMessages: {ex}");
                }
            }
            return true;
        }

        /// <summary>Coroutine body: from the next frame, one <see cref="TryRegister"/> per frame until it returns true.</summary>
        internal IEnumerator RetryEachFrame(NetworkReader read)
        {
            Retrying = true;
            while (true)
            {
                yield return null;
                TNetwork network = read(out object messaging, out bool shutdownInProgress);
                if (TryRegister(network, messaging, shutdownInProgress))
                    break;
            }
            Retrying = false;
        }

        /// <summary>Forgets the manager and any retry; the next <see cref="TryRegister"/> registers again.</summary>
        internal void Disarm()
        {
            _latch.Disarm();
            Retrying = false;
        }
    }
}
