using System;
using System.Collections.Generic;

namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>
    /// Turns the raw `Skill Tree - Tree` and `Skill Tree - Requires` config values into settings
    /// (#806). A value that does not parse falls back to the row's shipped default, with one
    /// warning per distinct (section, key, value) for the life of this object: every catalog pass
    /// re-reads the keys, so a bad value would otherwise warn on every pass.
    ///
    /// Unity-free on purpose: the deterministic checks drive this exact fallback.
    /// </summary>
    internal sealed class TreeSettingValues
    {
        private readonly HashSet<string> _warned = new HashSet<string>(StringComparer.Ordinal);
        private readonly Action<string> _warn;

        /// <param name="warn">Receives each warning line once.</param>
        internal TreeSettingValues(Action<string> warn)
        {
            _warn = warn;
        }

        /// <summary>The Tree setting, or <paramref name="shipped"/> when the value is not a tree.</summary>
        internal UpgradeTree ResolveTree(string section, string key, string value, UpgradeTree shipped)
        {
            if (UpgradeTreeRules.TryParseTree(value, out UpgradeTree tree) && tree != UpgradeTree.Single)
                return tree;

            Warn(section, key, value, UpgradeTreeRules.FormatTree(shipped));
            return shipped;
        }

        /// <summary>The Requires setting, or a copy of <paramref name="shipped"/> when the value does not parse.</summary>
        internal string[] ResolveRequires(string section, string key, string value, IReadOnlyList<string> shipped)
        {
            if (UpgradeTreeRules.TryParseRequires(value, out string[] ids))
                return ids;

            Warn(section, key, value, UpgradeTreeRules.FormatRequires(shipped));
            var fallback = new string[shipped?.Count ?? 0];
            for (int i = 0; i < fallback.Length; i++)
                fallback[i] = shipped[i];
            return fallback;
        }

        private void Warn(string section, string key, string value, string defaultValue)
        {
            if (!_warned.Add(section + "\n" + key + "\n" + value))
                return;

            _warn?.Invoke($"[Config] [{section}] {key} = '{value}' is not valid; using the default '{defaultValue}'.");
        }
    }
}
