using System;

namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>
    /// Chooses the skill-tree settings (Tree, Requires, prices, LGU layout) every catalog pass runs
    /// on (#806). In a lobby the host's settings count for everyone, so a client swaps in the
    /// host's snapshot here. The decisions live in <see cref="HostRulesState"/>; this holds the
    /// plugin's one instance and wires it to the catalog pass, UpgradesChanged and the log.
    /// <see cref="UpgradeTreeSettingsSync"/> moves it between states.
    ///
    /// Every member runs on the main thread: the catalog pass, the network handlers and the menu.
    /// </summary>
    internal static class UpgradeTreeSettingsSource
    {
        internal static readonly HostRulesState State = new HostRulesState(
            () => Y4NGZUpgradeCatalog.RegisterDefaults(),
            Y4NGZUpgradeManager.RaiseUpgradesChanged,
            message => Plugin.Log?.LogWarning(message));

        internal static UpgradeRulesSource Source => State.Source;

        /// <summary>The settings the last catalog pass ran on; null before the first pass.</summary>
        internal static UpgradeTreeSettings Active => State.Active;

        /// <summary>True while a lobby client waits for the host's settings: nothing is sold.</summary>
        internal static bool PurchasesWaitingForHost => State.PurchasesWaitingForHost;

        /// <summary>Raised at the end of a catalog pass whose settings differ from the previous pass's.</summary>
        internal static event Action ActiveSettingsChanged
        {
            add => State.ActiveSettingsChanged += value;
            remove => State.ActiveSettingsChanged -= value;
        }

        /// <summary>The settings a catalog pass runs on: the host's snapshot, or the local capture.</summary>
        internal static UpgradeTreeSettings Select(UpgradeTreeSettings localCapture)
        {
            return State.Select(localCapture);
        }

        /// <summary>
        /// Called by the catalog at the end of a pass. Returns true when the content differs from
        /// the previous pass's and raises <see cref="ActiveSettingsChanged"/>; the first pass has
        /// nothing to differ from and returns false.
        /// </summary>
        internal static bool Publish(UpgradeTreeSettings settings)
        {
            return State.Publish(settings);
        }
    }
}
