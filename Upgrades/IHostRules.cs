namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>
    /// Settings a lobby client takes from its host, moved between this player's own and the host's
    /// by <see cref="HostRulesClient{TSnapshot}"/>. Unity-free; every member runs on the main thread.
    /// </summary>
    internal interface IHostRules<in TSnapshot>
    {
        /// <summary>The lobby was left, or a new one starts: back to this player's own settings.</summary>
        void ResetToLocal();

        /// <summary>A client joined a lobby and waits for the host's settings.</summary>
        void BeginWaitingForHost();

        /// <summary>The host's settings arrived and decoded. True when the settings in use changed.</summary>
        bool ApplyHostSnapshot(TSnapshot snapshot);

        /// <summary>The host sent nothing usable: this player's own settings until a later snapshot arrives.</summary>
        void FallBackToLocal(string reason);
    }
}
