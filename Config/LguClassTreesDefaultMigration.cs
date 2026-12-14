using Y4NGZUpgrades.Gui;

namespace Y4NGZUpgrades.Config
{
    /// <summary>One-time class-integrated layout default. Every profile stamps after saving,
    /// including custom layouts, so subsequent player choices persist.</summary>
    internal static class LguClassTreesDefaultMigration
    {
        /// <summary>The persisted layout moved by this migration.</summary>
        internal const LguUpgradeLayout OldDefault = LguUpgradeLayout.SeparateCatalog;

        /// <summary>One profile's result of the pass.</summary>
        internal readonly struct Outcome
        {
            internal Outcome(LguUpgradeLayout layout, bool changed, bool stamps)
            {
                Layout = layout;
                Changed = changed;
                Stamps = stamps;
            }

            /// <summary>The layout the profile holds after the pass.</summary>
            internal LguUpgradeLayout Layout { get; }

            /// <summary>True when the caller has to write <see cref="Layout"/> back.</summary>
            internal bool Changed { get; }

            /// <summary>True when the caller stamps the profile once its save holds the result.</summary>
            internal bool Stamps { get; }
        }

        /// <summary>
        /// The whole decision for one profile: <paramref name="stamped"/> is whether its marker
        /// exists, <paramref name="stored"/> the value bound for the key (the default when the key
        /// was absent). A stamped profile is never judged again.
        /// </summary>
        internal static Outcome Decide(bool stamped, LguUpgradeLayout stored)
        {
            if (stamped)
                return new Outcome(stored, false, false);

            return stored == OldDefault
                ? new Outcome(LguCatalogLayout.DefaultLayout, true, true)
                : new Outcome(stored, false, true);
        }
    }
}
