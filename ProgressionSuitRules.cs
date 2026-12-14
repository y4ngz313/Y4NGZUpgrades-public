using System;
using System.Collections.Generic;

namespace Y4NGZUpgrades
{
    internal readonly struct SuitCatalogEntry
    {
        internal SuitCatalogEntry(
            int unlockableId,
            string name,
            bool isSuit,
            bool hasMaterial,
            bool alreadyUnlocked,
            bool hasBeenUnlockedByPlayer)
        {
            UnlockableId = unlockableId;
            Name = FormatSuitName(name, unlockableId);
            IsSuit = isSuit;
            HasMaterial = hasMaterial;
            AlreadyUnlocked = alreadyUnlocked;
            HasBeenUnlockedByPlayer = hasBeenUnlockedByPlayer;
        }

        internal int UnlockableId { get; }
        internal string Name { get; }
        internal bool IsSuit { get; }
        internal bool HasMaterial { get; }
        internal bool AlreadyUnlocked { get; }
        internal bool HasBeenUnlockedByPlayer { get; }

        internal static string FormatSuitName(string unlockableName, int unlockableId)
        {
            return !string.IsNullOrEmpty(unlockableName)
                ? unlockableName
                : "Suit " + unlockableId;
        }
    }

    /// <summary>
    /// Unity-free rules for personal token suit ownership, auto-restore on lobby join / save reopen,
    /// and server-authoritative <see cref="ProgressionSuitSync"/> slot and suit-id validation.
    /// </summary>
    internal static class ProgressionSuitRules
    {
        internal static bool IsSuitOwned(
            bool alreadyUnlocked,
            bool hasBeenUnlockedByPlayer,
            IEnumerable<string> personalOwnedSuits,
            string suitName)
        {
            if (alreadyUnlocked || hasBeenUnlockedByPlayer)
                return true;

            if (personalOwnedSuits == null || string.IsNullOrWhiteSpace(suitName))
                return false;

            string target = suitName.Trim();
            foreach (string owned in personalOwnedSuits)
            {
                if (!string.IsNullOrWhiteSpace(owned)
                    && string.Equals(owned.Trim(), target, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool IsValidSuitId(IReadOnlyList<SuitCatalogEntry> catalog, int suitId)
        {
            if (catalog == null || suitId < 0 || suitId >= catalog.Count)
                return false;

            SuitCatalogEntry entry = catalog[suitId];
            return entry.IsSuit && entry.HasMaterial;
        }

        internal static int ResolveDefaultSuitId(IReadOnlyList<SuitCatalogEntry> catalog)
        {
            if (catalog == null || catalog.Count == 0)
                return 0;

            int firstValidSuit = -1;
            for (int i = 0; i < catalog.Count; i++)
            {
                SuitCatalogEntry entry = catalog[i];
                if (!entry.IsSuit || !entry.HasMaterial)
                    continue;

                if (entry.AlreadyUnlocked)
                    return entry.UnlockableId;

                if (firstValidSuit < 0)
                    firstValidSuit = entry.UnlockableId;
            }

            return firstValidSuit >= 0 ? firstValidSuit : 0;
        }

        internal static int ResolveAutoRestoreSuitId(
            IReadOnlyList<SuitCatalogEntry> catalog,
            IEnumerable<string> personalOwnedSuits,
            string savedEquippedSuitName,
            int currentSuitId)
        {
            int defaultSuitId = ResolveDefaultSuitId(catalog);
            if (catalog == null || catalog.Count == 0)
                return defaultSuitId;

            if (!string.IsNullOrWhiteSpace(savedEquippedSuitName))
            {
                string desired = savedEquippedSuitName.Trim();
                for (int i = 0; i < catalog.Count; i++)
                {
                    SuitCatalogEntry entry = catalog[i];
                    if (!entry.IsSuit || !entry.HasMaterial)
                        continue;

                    if (!string.Equals(entry.Name, desired, StringComparison.OrdinalIgnoreCase))
                        continue;

                    return IsSuitOwned(
                        entry.AlreadyUnlocked,
                        entry.HasBeenUnlockedByPlayer,
                        personalOwnedSuits,
                        entry.Name)
                        ? entry.UnlockableId
                        : defaultSuitId;
                }

                return defaultSuitId;
            }

            if (IsValidSuitId(catalog, currentSuitId))
            {
                SuitCatalogEntry current = catalog[currentSuitId];
                if (IsSuitOwned(
                        current.AlreadyUnlocked,
                        current.HasBeenUnlockedByPlayer,
                        personalOwnedSuits,
                        current.Name))
                {
                    return currentSuitId;
                }
            }

            return defaultSuitId;
        }

        internal static bool TryMapSenderToPlayerSlot(
            IReadOnlyDictionary<ulong, int> clientPlayerList,
            int playerScriptCount,
            ulong senderClientId,
            out int playerSlot)
        {
            playerSlot = -1;
            if (clientPlayerList == null
                || playerScriptCount <= 0
                || !clientPlayerList.TryGetValue(senderClientId, out int resolved)
                || resolved < 0
                || resolved >= playerScriptCount)
            {
                return false;
            }

            playerSlot = resolved;
            return true;
        }

        internal static bool IsOccupiedSlot(IReadOnlyDictionary<ulong, int> clientPlayerList, int playerSlot)
        {
            if (clientPlayerList == null || playerSlot < 0)
                return false;

            foreach (KeyValuePair<ulong, int> pair in clientPlayerList)
            {
                if (pair.Value == playerSlot)
                    return true;
            }

            return false;
        }
    }
}
