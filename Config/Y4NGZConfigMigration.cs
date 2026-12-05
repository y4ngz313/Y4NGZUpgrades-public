using System;
using System.IO;

namespace Y4NGZUpgrades.Config
{
    /// <summary>Which copy of a moved key supplied its value.</summary>
    internal enum Y4NGZGroupMoveSource
    {
        None = 0,
        LiveGroup = 1,
        PreviousGroup = 2
    }

    /// <summary>
    /// How one live key resolves against its older copy: which copy supplied the value, and
    /// whether an older copy exists. A binding adopts and retires the older copy whether or not
    /// it supplied the value, so no stale copy reappears on save.
    /// </summary>
    internal readonly struct Y4NGZGroupMove
    {
        internal Y4NGZGroupMove(Y4NGZGroupMoveSource source, bool retiresPreviousCopy)
        {
            Source = source;
            RetiresPreviousCopy = retiresPreviousCopy;
        }

        internal Y4NGZGroupMoveSource Source { get; }
        internal bool RetiresPreviousCopy { get; }

        /// <summary>The older copy supplied the value, so the live entry takes it.</summary>
        internal bool Carries => Source == Y4NGZGroupMoveSource.PreviousGroup;
    }

    /// <summary>
    /// Unity-free reads behind the grouped Gale layout: a key whose prefix was renamed or whose
    /// group moved takes its older copy's value while the live group lacks it, and the one-time
    /// default migrations keep their sidecar markers beside the config.
    /// </summary>
    internal static class Y4NGZConfigMigration
    {
        internal static bool TryGetRenamedGroupValue<T>(LegacyConfigDocument document,
            string group, string currentKey, string previousKey, out T value)
        {
            value = default;
            return document != null && (document.TryGet(group, currentKey, out value)
                || document.TryGet(group, previousKey, out value));
        }

        /// <summary>
        /// Where a key in a moved group takes its value, newest copy first. The live group wins;
        /// next is the group the key lived in before it moved, carried verbatim. A null or
        /// unchanged group is not an older copy.
        /// </summary>
        internal static Y4NGZGroupMove ResolveGroupMove<T>(
            LegacyConfigDocument document,
            string liveGroup,
            string liveKey,
            string previousGroup,
            string previousKey,
            T currentDefault,
            out T value)
        {
            value = default;
            if (document == null)
                return default;

            bool previousCopy = IsOlderGroup(previousGroup, liveGroup)
                                && document.Contains(previousGroup, previousKey);
            Y4NGZGroupMoveSource source;
            if (document.Contains(liveGroup, liveKey))
            {
                source = Y4NGZGroupMoveSource.LiveGroup;
                if (!document.TryGet(liveGroup, liveKey, out value))
                    value = currentDefault;
            }
            else if (previousCopy && TryGetMovedGroupValue(
                         document,
                         previousGroup,
                         liveGroup,
                         previousKey,
                         out value))
            {
                source = Y4NGZGroupMoveSource.PreviousGroup;
            }
            else
            {
                value = default;
                source = Y4NGZGroupMoveSource.None;
            }

            return new Y4NGZGroupMove(source, previousCopy);
        }

        private static bool IsOlderGroup(string group, string liveGroup) =>
            !string.IsNullOrEmpty(group)
            && !string.Equals(group, liveGroup, StringComparison.OrdinalIgnoreCase);

        /// <summary>The value a key held in the group it lived in before it moved.</summary>
        internal static bool TryGetMovedGroupValue<T>(
            LegacyConfigDocument document,
            string previousGroup,
            string currentGroup,
            string key,
            out T value)
        {
            value = default;
            return document != null
                   && IsOlderGroup(previousGroup, currentGroup)
                   && document.TryGet(previousGroup, key, out value);
        }

        /// <summary>
        /// The XP Sources default-migration stamp (#455), a versioned sidecar beside the config
        /// so Gale never lists it. An unreadable or absent marker reads as the legacy stamp, so
        /// the worst a damaged file costs is one more pass.
        /// </summary>
        internal static int ReadXpSourceDefaultsStamp(string supportDirectory, Action<Exception> onUnreadable = null)
        {
            if (string.IsNullOrEmpty(supportDirectory))
                return XpSourceDefaultsMigration.LegacySchemaVersion;

            try
            {
                string path = Path.Combine(supportDirectory, XpSourceDefaultsMigration.MarkerFileName);
                return File.Exists(path)
                    ? XpSourceDefaultsMigration.ParseStamp(File.ReadAllText(path))
                    : XpSourceDefaultsMigration.LegacySchemaVersion;
            }
            catch (Exception exception)
            {
                onUnreadable?.Invoke(exception);
                return XpSourceDefaultsMigration.LegacySchemaVersion;
            }
        }

        internal static void WriteXpSourceDefaultsStamp(string supportDirectory, int version)
        {
            Directory.CreateDirectory(supportDirectory);
            File.WriteAllText(
                Path.Combine(supportDirectory, XpSourceDefaultsMigration.MarkerFileName),
                XpSourceDefaultsMigration.FormatStamp(version));
        }

        /// <summary>
        /// The one-time marker for the LGU Upgrade Layout default migration (#493), a non-.cfg
        /// sidecar beside the config so Gale never lists it. Written after the save that holds the
        /// migrated layout; from then on the stored layout is always the player's own.
        /// </summary>
        internal const string LguLayoutDefaultMarkerFileName = "lgu-layout-default.migrated";

        internal static bool HasLguLayoutDefaultMarker(string supportDirectory) =>
            !string.IsNullOrEmpty(supportDirectory)
            && File.Exists(Path.Combine(supportDirectory, LguLayoutDefaultMarkerFileName));

        internal static void WriteLguLayoutDefaultMarker(string supportDirectory)
        {
            Directory.CreateDirectory(supportDirectory);
            File.WriteAllText(
                Path.Combine(supportDirectory, LguLayoutDefaultMarkerFileName),
                "LGU Upgrade Layout moved from the old ClassTrees default to SeparateCatalog once (#493).\n");
        }
    }
}
