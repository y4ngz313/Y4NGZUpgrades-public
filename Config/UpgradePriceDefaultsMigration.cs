using System;
using System.Collections.Generic;
using System.Globalization;

namespace Y4NGZUpgrades.Config
{
    /// <summary>
    /// One-time repair of per-row price keys whose row moved to another tree tier (#701). Prices
    /// derive from the tier (#217: unlocking costs the tier, level N costs tier + N - 1), but each
    /// one is a persisted config key that BindMigrated hands back untouched once it exists, so a
    /// re-tiered row would keep charging its old tier's prices on every existing profile.
    ///
    /// The decision per key: the profile's stamp is at or above the row's schema version -> keep;
    /// the stored value already equals the new default -> keep; the stored value equals the old
    /// tier's derived default for that key -> take the new default; anything else is a player's
    /// own price and is kept. A key that did not exist binds to the new default and needs nothing.
    ///
    /// Adding a re-tier later: bump <see cref="CurrentSchemaVersion"/> and append a
    /// <see cref="Row"/> with the bumped version, so rows an earlier pass settled are never judged
    /// again.
    ///
    /// Unity-free and free of BepInEx types so a check can exercise the decision directly; the
    /// caller owns the ConfigEntry reads and writes, the save and the marker.
    /// </summary>
    internal static class UpgradePriceDefaultsMigration
    {
        /// <summary>
        /// 1 = four rows re-tiered (#701): Lethal Hands 3 -> 2, Field Mechanic 2 -> 1, Field
        ///     Operations 3 -> 2, Deathbound 4 -> 3.
        /// </summary>
        internal const int CurrentSchemaVersion = 1;

        /// <summary>
        /// The stamp a profile carries before the marker exists. A missing or unreadable marker
        /// reads as this, which is what makes the pass run once on the next boot.
        /// </summary>
        internal const int LegacySchemaVersion = 0;

        /// <summary>The marker's file name, kept beside the config so Gale never lists it.</summary>
        internal const string MarkerFileName = "upgrade-price-defaults.migrated";

        internal sealed class Row
        {
            internal Row(string id, int oldTier, int schemaVersion)
            {
                Id = id;
                OldTier = oldTier;
                SchemaVersion = schemaVersion;
            }

            /// <summary>The catalog row's stable id.</summary>
            internal string Id { get; }

            /// <summary>The tree tier the row's stored defaults were derived from.</summary>
            internal int OldTier { get; }

            /// <summary>The stamp that settles this row; a profile below it still has to be judged.</summary>
            internal int SchemaVersion { get; }
        }

        private static readonly Row[] Rows =
        {
            new Row("lethal_hands_training", 3, 1),
            new Row("turret_hacker", 2, 1),
            new Row("field_operations", 3, 1),
            new Row("deathbound", 4, 1)
        };

        internal static IReadOnlyList<Row> All => Rows;

        internal static bool IsStale(int storedStamp) => storedStamp < CurrentSchemaVersion;

        /// <summary>The stamp a profile carries once the pass has run.</summary>
        internal static int NextStamp(int storedStamp) =>
            storedStamp < CurrentSchemaVersion ? CurrentSchemaVersion : storedStamp;

        /// <summary>
        /// The whole decision for one stored price. <paramref name="priceIndex"/> is 0 for
        /// `Unlock Cost` and N - 1 for `Level N Cost`; <paramref name="newDefault"/> is the value
        /// the live catalog row binds that key to. True means the caller has to write
        /// <paramref name="migrated"/> back; false means the stored value stands.
        /// </summary>
        internal static bool TryMigrate(
            int storedStamp,
            string rowId,
            int priceIndex,
            int storedValue,
            int newDefault,
            out int migrated)
        {
            migrated = storedValue;
            Row row = Find(rowId);
            if (row == null || priceIndex < 0 || storedStamp >= row.SchemaVersion)
                return false;

            // Already current (fresh profile, a customised value that happens to match, or a
            // second pass): nothing to do. Anything but the old tier's default is the player's.
            if (storedValue == newDefault || storedValue != row.OldTier + priceIndex)
                return false;

            migrated = newDefault;
            return true;
        }

        /// <summary>
        /// Whether every row has been judged this boot, so the stamp may advance. A row that was
        /// not resolved keeps the profile below its version until a boot that resolves it.
        /// </summary>
        internal static bool AllJudged(Func<string, bool> judged)
        {
            if (judged == null)
                return false;

            for (int i = 0; i < Rows.Length; i++)
            {
                if (!judged(Rows[i].Id))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// The stamp held by a marker file's contents. Anything unreadable reads as the legacy
        /// stamp, so a damaged marker costs one extra pass instead of throwing.
        /// </summary>
        internal static int ParseStamp(string markerText)
        {
            if (string.IsNullOrWhiteSpace(markerText))
                return LegacySchemaVersion;

            string firstLine = markerText.Split('\n')[0].Trim();
            return int.TryParse(firstLine, NumberStyles.Integer, CultureInfo.InvariantCulture, out int stamp)
                   && stamp >= LegacySchemaVersion
                ? stamp
                : LegacySchemaVersion;
        }

        internal static string FormatStamp(int version)
        {
            return version.ToString(CultureInfo.InvariantCulture)
                   + "\nRe-tiered upgrade price defaults migrated through this schema version (#701).\n";
        }

        private static Row Find(string rowId)
        {
            if (string.IsNullOrEmpty(rowId))
                return null;

            for (int i = 0; i < Rows.Length; i++)
            {
                if (string.Equals(Rows[i].Id, rowId, StringComparison.Ordinal))
                    return Rows[i];
            }

            return null;
        }
    }
}
