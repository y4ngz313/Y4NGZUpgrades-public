using System;

namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>Where a kind of host-synced settings comes from.</summary>
    internal enum UpgradeRulesSource
    {
        /// <summary>This player's own config: solo, hosting, or not in a lobby.</summary>
        Local,

        /// <summary>A lobby client before the host's snapshot arrived.</summary>
        WaitingForHost,

        /// <summary>A lobby client running on the host's snapshot.</summary>
        Host,

        /// <summary>A lobby client whose host sent no usable snapshot: its own config.</summary>
        LocalFallback
    }

    /// <summary>
    /// Which skill-tree settings (Tree, Requires, prices, LGU layout) the catalog runs on.
    /// Unity-free so the checks drive the same state machine the plugin runs; the plugin holds one
    /// instance behind <c>UpgradeTreeSettingsSource</c> and passes in the catalog pass, the
    /// UpgradesChanged event and its log.
    ///
    /// A host snapshot lives only here, in memory. It is never assigned to a ConfigEntry, because
    /// after <c>CompleteMigration</c> any assignment would write the host's values into this
    /// player's own file. Every member runs on the main thread.
    /// </summary>
    internal sealed class HostRulesState : IHostRules<UpgradeTreeSettings>
    {
        private readonly Func<bool> _registerCatalog;
        private readonly Action _raiseUpgradesChanged;
        private readonly Action<string> _logWarning;
        private UpgradeTreeSettings _hostSnapshot;

        /// <param name="registerCatalog">
        /// Runs one catalog pass on <see cref="Select"/>. Returns true when that pass raised
        /// UpgradesChanged itself.
        /// </param>
        /// <param name="raiseUpgradesChanged">Raises UpgradesChanged.</param>
        /// <param name="logWarning">Writes one warning line.</param>
        internal HostRulesState(
            Func<bool> registerCatalog, Action raiseUpgradesChanged, Action<string> logWarning)
        {
            _registerCatalog = registerCatalog ?? throw new ArgumentNullException(nameof(registerCatalog));
            _raiseUpgradesChanged = raiseUpgradesChanged
                ?? throw new ArgumentNullException(nameof(raiseUpgradesChanged));
            _logWarning = logWarning ?? throw new ArgumentNullException(nameof(logWarning));
        }

        internal UpgradeRulesSource Source { get; private set; } = UpgradeRulesSource.Local;

        /// <summary>The settings the last catalog pass ran on; null before the first pass.</summary>
        internal UpgradeTreeSettings Active { get; private set; }

        /// <summary>True while a lobby client waits for the host's skill-tree settings: purchases are refused and nothing is sold.</summary>
        internal bool PurchasesWaitingForHost => Source == UpgradeRulesSource.WaitingForHost;

        /// <summary>Raised at the end of a catalog pass whose settings differ from the previous pass's.</summary>
        internal event Action ActiveSettingsChanged;

        /// <summary>
        /// A client joined a lobby. The current registration stays, so the menu keeps drawing,
        /// but purchases wait for the host's settings.
        /// </summary>
        public void BeginWaitingForHost()
        {
            if (Source == UpgradeRulesSource.WaitingForHost)
                return;

            Source = UpgradeRulesSource.WaitingForHost;
            _raiseUpgradesChanged();
        }

        /// <summary>
        /// The host's settings arrived: re-register the catalog on them. Also after a fallback, so
        /// a late snapshot still wins. Returns false, and does nothing, for null or for the same
        /// settings the catalog already runs on.
        /// </summary>
        public bool ApplyHostSnapshot(UpgradeTreeSettings settings)
        {
            if (settings == null)
                return false;
            if (Source == UpgradeRulesSource.Host
                && _hostSnapshot != null
                && _hostSnapshot.ContentEquals(settings))
            {
                return false;
            }

            _hostSnapshot = settings;
            Source = UpgradeRulesSource.Host;
            Reregister();
            return true;
        }

        /// <summary>
        /// The host sent nothing usable (an older build, or a snapshot that would not decode):
        /// this client runs on its own settings and may buy again. Logs once per fallback.
        /// </summary>
        public void FallBackToLocal(string reason)
        {
            if (Source == UpgradeRulesSource.LocalFallback)
                return;

            bool snapshotInUse = Source == UpgradeRulesSource.Host;
            _hostSnapshot = null;
            Source = UpgradeRulesSource.LocalFallback;
            _logWarning($"[UpgradeTree] Using this player's own skill-tree settings in this lobby: {reason}");
            if (snapshotInUse)
                Reregister();
            else
                _raiseUpgradesChanged();
        }

        /// <summary>
        /// The lobby is left, or a new one starts: back to this player's own settings. The catalog
        /// is registered again only when it ran on the host's snapshot.
        /// </summary>
        public void ResetToLocal()
        {
            if (Source == UpgradeRulesSource.Local)
                return;

            bool snapshotInUse = Source == UpgradeRulesSource.Host;
            _hostSnapshot = null;
            Source = UpgradeRulesSource.Local;
            if (snapshotInUse)
                Reregister();
            else
                _raiseUpgradesChanged();
        }

        /// <summary>The settings a catalog pass runs on: the host's snapshot, or the local capture.</summary>
        internal UpgradeTreeSettings Select(UpgradeTreeSettings localCapture)
        {
            return Source == UpgradeRulesSource.Host && _hostSnapshot != null
                ? _hostSnapshot
                : localCapture;
        }

        /// <summary>
        /// Called by the catalog at the end of a pass. Returns true when the content differs from
        /// the previous pass's and raises <see cref="ActiveSettingsChanged"/>; the first pass has
        /// nothing to differ from and returns false.
        /// </summary>
        internal bool Publish(UpgradeTreeSettings settings)
        {
            UpgradeTreeSettings previous = Active;
            Active = settings;
            if (previous == null || settings == null || previous.ContentEquals(settings))
                return false;

            ActiveSettingsChanged?.Invoke();
            return true;
        }

        // The source changed what the purchases may do even when the content is the same, so a
        // pass that raised nothing still owes the menu one UpgradesChanged.
        private void Reregister()
        {
            if (!_registerCatalog())
                _raiseUpgradesChanged();
        }
    }
}
