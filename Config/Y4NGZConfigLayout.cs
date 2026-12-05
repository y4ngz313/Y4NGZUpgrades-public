using System.Collections.Generic;

namespace Y4NGZUpgrades.Config
{
    /// <summary>
    /// Human-facing names for the single Gale-visible Y4NGZUpgrades configuration file. Gale
    /// renders BepInEx sections as expandable rows, so the live layout deliberately exposes only
    /// nine broad groups.
    /// </summary>
    internal static class Y4NGZConfigLayout
    {
        internal const string UnifiedFileName = "Y4NGZUpgrades.cfg";
        internal const string SupportDirectoryName = "Y4NGZUpgrades";

        internal const string PlayerMenuScopeName = "Player Menu";
        internal const string ProgressionScopeName = "Progression";
        internal const string XpSourcesScopeName = "XP Sources";

        /// <summary>Burn panic and burn diagnostics (#608). New in #608; nothing migrates into it.</summary>
        internal const string FireScopeName = "Fire";

        /// <summary>
        /// Every imported Late Game Upgrades row plus the three LGU switches (mode, layout and
        /// player-menu integration). Their keys keep their names, so a row reads
        /// <c>[LGU] LGU Beekeeper - General - Enabled</c>, and a later class or tier move of an
        /// imported row needs no config migration.
        /// </summary>
        internal const string LguScopeName = "LGU";

        internal static IReadOnlyList<string> AllGroupNames()
        {
            return new[]
            {
                "Enforcer",
                FireScopeName,
                "Foreman",
                "Ghost",
                LguScopeName,
                PlayerMenuScopeName,
                ProgressionScopeName,
                "Technician",
                XpSourcesScopeName
            };
        }

        internal static string GroupedKey(string prefix, string subsection, string key)
        {
            var parts = new List<string>(3);
            AddPart(parts, prefix);
            AddPart(parts, subsection);
            AddPart(parts, key);
            return string.Join(" - ", parts);
        }

        /// <summary>The group an upgrade row's settings live in: its class, or LGU for imported rows.</summary>
        internal static string UpgradeGroupName(UpgradeCatalogTable.Entry entry)
        {
            return entry.RequiredProviders == OptionalUpgradeProvider.LateGameUpgrades
                ? LguScopeName
                : entry.TreeClass.ToString();
        }

        private static void AddPart(List<string> parts, string value)
        {
            string sanitized = SanitizePart(value);
            if (sanitized.Length > 0)
                parts.Add(sanitized);
        }

        private static string SanitizePart(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            return value.Trim()
                .Replace('[', '(')
                .Replace(']', ')')
                .Replace('=', '-')
                .Replace('\r', ' ')
                .Replace('\n', ' ');
        }
    }
}
