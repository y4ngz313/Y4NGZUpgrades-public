namespace Y4NGZUpgrades
{
    /// <summary>
    /// Unity-free retry schedule for a failed progression save. A failure opens an episode and
    /// makes a retry due <see cref="IntervalSeconds"/> later; every further failure in a row pushes
    /// the next retry out again, and the <see cref="MaxAttempts"/>th gives up and ends the episode.
    /// A success ends it too. A failure after a give-up opens a new episode.
    /// </summary>
    internal sealed class SaveRetrySchedule
    {
        internal const float IntervalSeconds = 5f;
        internal const int MaxAttempts = 12;

        internal enum Outcome
        {
            None,
            FirstFailure,
            Retrying,
            GaveUp,
        }

        private float _dueAt;

        /// <summary>A failure episode is open and a retry will come due.</summary>
        internal bool Pending { get; private set; }

        /// <summary>Failed attempts in a row in the current or last episode.</summary>
        internal int Failures { get; private set; }

        internal bool IsDue(float now)
        {
            return Pending && now >= _dueAt;
        }

        internal Outcome RecordFailure(float now)
        {
            if (!Pending)
            {
                Pending = true;
                Failures = 0;
            }

            Failures++;
            if (Failures >= MaxAttempts)
            {
                Pending = false;
                return Outcome.GaveUp;
            }

            _dueAt = now + IntervalSeconds;
            return Failures == 1 ? Outcome.FirstFailure : Outcome.Retrying;
        }

        /// <summary>
        /// At a due retry: true when the caller should save now. With the save key unresolved a
        /// save would install a blank state, so the attempt counts as failed without one and
        /// <paramref name="failure"/> carries that failure's outcome.
        /// </summary>
        internal bool BeginDueRetry(bool saveKeyResolved, float now, out Outcome failure)
        {
            failure = saveKeyResolved ? Outcome.None : RecordFailure(now);
            return saveKeyResolved;
        }

        /// <summary>Ends the episode; true when one was open.</summary>
        internal bool RecordSuccess()
        {
            bool wasPending = Pending;
            Reset();
            return wasPending;
        }

        internal void Reset()
        {
            Pending = false;
            Failures = 0;
            _dueAt = 0f;
        }
    }
}
