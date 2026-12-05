using System;
using System.Collections.Generic;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Unity-free per-round kill attribution for the local player. A hit stamps the enemy's key
    /// with the hit time; the first kill event for a key claims it, so a second kill event never
    /// pays, and the kill pays only when the local player's newest stamp is inside the attribution
    /// window. The key is claimed before the window test: a kill that arrives before any stamp is
    /// spent for good.
    /// </summary>
    internal sealed class EnemyKillLedger
    {
        private readonly Dictionary<ulong, float> _lastLocalHit = new Dictionary<ulong, float>();
        private readonly HashSet<ulong> _killed = new HashSet<ulong>();

        internal void RecordLocalHit(ulong enemyKey, float now)
        {
            _lastLocalHit[enemyKey] = now;
        }

        /// <summary>The window is clamped to at least one second.</summary>
        internal bool TryClaimKill(ulong enemyKey, float now, float windowSeconds)
        {
            if (!_killed.Add(enemyKey))
                return false;

            return _lastLocalHit.TryGetValue(enemyKey, out float lastHit)
                   && now - lastHit <= Math.Max(1f, windowSeconds);
        }
    }
}
