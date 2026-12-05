using System;
using System.Collections.Generic;

namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>
    /// The decision order <c>Y4NGZUpgradeManager</c> uses to turn an id or a display name
    /// into a registered upgrade id. Unity-free so the deterministic checks run the shipped order.
    /// </summary>
    internal static class UpgradeIdLookup
    {
        /// <summary>
        /// Resolves <paramref name="idOrName"/>, in this order:
        /// 1. empty: null;
        /// 2. the normalized id is a registered definition: that id;
        /// 3. the input is not already in id form and is not a catalog-stable id: a display-name
        ///    match, exact (ignore-case) first, then by normalized name. A row's current title wins
        ///    over a legacy save key that normalizes to the same text ("Deeper Pockets" is the
        ///    imported row while it is registered, not the native row's old name);
        /// 4. a migration rule for the normalized id: its target;
        /// 5. not a catalog-stable id: the display-name scan;
        /// 6. otherwise the normalized string.
        /// </summary>
        /// <param name="definitions">Registered definitions keyed by id (ignore-case), in registration order.</param>
        /// <param name="migrationTargetOf">The target id of a migration rule for a normalized id, or null.</param>
        /// <param name="isCatalogStableId">A catalog or removed id passed verbatim (ordinal).</param>
        internal static string Resolve(
            string idOrName,
            IReadOnlyDictionary<string, Y4NGZUpgradeDefinition> definitions,
            Func<string, string> migrationTargetOf,
            Func<string, bool> isCatalogStableId)
        {
            if (string.IsNullOrWhiteSpace(idOrName))
                return null;

            string normalized = Y4NGZUpgradeDefinition.NormalizeId(idOrName);
            if (definitions != null && definitions.ContainsKey(normalized))
                return normalized;

            bool stable = isCatalogStableId != null && isCatalogStableId(idOrName);
            if (!stable && !string.Equals(idOrName, normalized, StringComparison.Ordinal))
            {
                string byName = MatchDisplayName(idOrName, normalized, definitions);
                if (byName != null)
                    return byName;
            }

            string migrated = migrationTargetOf?.Invoke(normalized);
            if (!string.IsNullOrWhiteSpace(migrated))
                return migrated;

            // A stable id passed verbatim never binds another row through its display name,
            // registered or not (#435).
            if (!stable && definitions != null)
            {
                foreach (Y4NGZUpgradeDefinition definition in definitions.Values)
                {
                    if (string.Equals(definition.Name, idOrName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(Y4NGZUpgradeDefinition.NormalizeId(definition.Name), normalized, StringComparison.OrdinalIgnoreCase))
                    {
                        return definition.Id;
                    }
                }
            }

            return normalized;
        }

        private static string MatchDisplayName(
            string idOrName,
            string normalized,
            IReadOnlyDictionary<string, Y4NGZUpgradeDefinition> definitions)
        {
            if (definitions == null)
                return null;

            foreach (Y4NGZUpgradeDefinition definition in definitions.Values)
            {
                if (string.Equals(definition.Name, idOrName, StringComparison.OrdinalIgnoreCase))
                    return definition.Id;
            }

            foreach (Y4NGZUpgradeDefinition definition in definitions.Values)
            {
                if (string.Equals(Y4NGZUpgradeDefinition.NormalizeId(definition.Name), normalized, StringComparison.OrdinalIgnoreCase))
                    return definition.Id;
            }

            return null;
        }
    }
}
