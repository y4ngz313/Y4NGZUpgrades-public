using System;

namespace Y4NGZUpgrades.Config
{
    internal sealed class Y4NGZConfigScope
    {
        internal Y4NGZConfigScope(
            string groupName,
            string keyPrefix,
            string previousKeyPrefix = null,
            string previousGroupName = null)
        {
            GroupName = groupName ?? string.Empty;
            KeyPrefix = keyPrefix ?? string.Empty;
            PreviousKeyPrefix = previousKeyPrefix ?? KeyPrefix;
            PreviousGroupName = string.IsNullOrEmpty(previousGroupName) ? GroupName : previousGroupName;
        }

        internal string GroupName { get; }
        internal string KeyPrefix { get; }
        internal string PreviousKeyPrefix { get; }

        /// <summary>
        /// The group these keys lived in before they moved; <see cref="GroupName"/> when they
        /// never moved. Key names do not change with the move.
        /// </summary>
        internal string PreviousGroupName { get; }

        internal bool HasPreviousGroup =>
            !string.Equals(PreviousGroupName, GroupName, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// This group's scope as seen by keys that moved here from <paramref name="previous"/>:
        /// the live group and prefix are this scope's, the older copy is the old one's.
        /// </summary>
        internal Y4NGZConfigScope MovedFrom(Y4NGZConfigScope previous)
        {
            if (previous == null)
                throw new ArgumentNullException(nameof(previous));
            return new Y4NGZConfigScope(
                GroupName,
                KeyPrefix,
                previous.KeyPrefix,
                previous.GroupName);
        }

        /// <summary>
        /// Resolves one key against its live group and its previous group's copy. The live copy
        /// wins; a previous-group copy carries verbatim.
        /// </summary>
        internal Y4NGZGroupMove ResolveGroupMove<T>(
            LegacyConfigDocument document,
            string section,
            string key,
            T currentDefault,
            out T value)
        {
            return Y4NGZConfigMigration.ResolveGroupMove(
                document,
                GroupName,
                Key(section, key),
                PreviousGroupName,
                PreviousKey(section, key),
                currentDefault,
                out value);
        }

        internal string PreviousKey(string subsection, string key) =>
            Y4NGZConfigLayout.GroupedKey(PreviousKeyPrefix, subsection, key);

        internal string Key(string subsection, string key)
        {
            return Y4NGZConfigLayout.GroupedKey(KeyPrefix, subsection, key);
        }
    }
}
