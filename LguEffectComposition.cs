namespace Y4NGZUpgrades
{
    /// <summary>
    /// Pure movement-base reconciliation and LGU live-state readiness rules. Reflection and
    /// provider gating live in <see cref="LguEffectCompatibility"/>; keeping these decisions
    /// independent of Unity lets <c>verification/LguCoexistenceChecks</c> exercise them directly.
    /// </summary>
    internal static class LguEffectComposition
    {
        /// <summary>
        /// Resolves the un-bonused base of a stat this mod writes absolutely every frame.
        ///
        /// Without an external writer (<paramref name="reconcileExternalWrites"/> false) this is the
        /// original F-GHOST-6 / F-GHOST-16 rule: the base is a snapshot that is only refreshed while
        /// we are applying nothing, so neither our own <c>Mathf.Max</c> floors nor another mod's
        /// absolute write can be folded into the stored bonus and stick there.
        ///
        /// With one (LGU's Sick Beats does <c>player.movementSpeed += boost</c> from an
        /// <c>Update</c> postfix and <c>-= boost</c> when the music stops) that rule is wrong in
        /// both directions: while we hold any bonus the snapshot is stale, so our write erases the
        /// boost, and a boost that is added and later removed across a purchase leaves its value
        /// latched into our base forever. The fix is to compare the live value against what we
        /// ourselves last wrote. The difference is by definition someone else's, so folding it into
        /// the base carries it instead of fighting it, and our own writes - floors included - always
        /// produce a difference of zero and can never poison the base.
        /// </summary>
        /// <param name="storedBase">Base carried from the previous frame.</param>
        /// <param name="lastWritten">Exact value this mod last assigned to the stat.</param>
        /// <param name="currentValue">Live value of the stat right now.</param>
        /// <param name="appliedBonus">Bonus this mod had applied when it last wrote.</param>
        /// <param name="reconcileExternalWrites">True when an additive external writer is present.</param>
        internal static float ReconcileBase(
            float storedBase,
            float lastWritten,
            float currentValue,
            float appliedBonus,
            bool reconcileExternalWrites)
        {
            // Applying nothing means the live value IS the base, whoever wrote it last.
            if (appliedBonus == 0f)
                return currentValue;

            if (!reconcileExternalWrites)
                return storedBase;

            float external = currentValue - lastWritten;
            return external == 0f ? storedBase : storedBase + external;
        }

        // LGU grants health locally before its owner-rank RPC comes back. The old
        // published rank is not a valid ceiling during either a purchase or removal.
        internal static bool IsHealthRankSynchronized(
            bool active, int localLevel, bool published, int publishedLevel)
        {
            return active ? published && localLevel == publishedLevel : !published;
        }

        /// <summary>
        /// Whether LGU's live effect state may be read right now (#493). Integrated into the
        /// player menu, the bridge's readiness decides: its load reconciliation has to settle the
        /// token-owned ranks first. Not integrated, LGU owns and sells every rank itself, so its
        /// own runtime being live is enough - the same state LGU's rewritten game reads use.
        /// Absent, nothing is read.
        /// </summary>
        internal static bool CanReadLiveEffects(bool lguPresent, bool integrated, bool bridgeReady, bool lguRuntimeLive)
        {
            if (!lguPresent)
                return false;
            return integrated ? bridgeReady : lguRuntimeLive;
        }
    }
}
