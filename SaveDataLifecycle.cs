using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using Y4NGZUpgrades.Gui;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades
{
    internal static class SaveDataLifecycle
    {
        private enum SaveResetMode
        {
            /// <summary>The save is gone: its level file is deleted.</summary>
            Delete,

            /// <summary>The crew was fired: its level file becomes the fired-crew record, so worn cosmetics are not handed back.</summary>
            FiredCrew
        }

        private static readonly string[] SidecarDirectoryNames =
        {
            "Y4NGZAmmoReserve",
            "Y4NGZPlayerLevel",
            "Y4NGZEmployeeFile"
        };

        internal static void DeleteSave(string key, string reason)
        {
            DeleteSaves(new[] { key }, reason);
        }

        /// <summary>
        /// The crew was fired on this host: resets this save's progress in every store and re-points
        /// the live stores at the blank state.
        /// </summary>
        internal static void ResetFiredCrewHostSave(string key)
        {
            string[] keys = ManagedKeys(new[] { key });
            if (keys.Length == 0)
                return;

            ResetSaves(keys, "vanilla save-value reset", SaveResetMode.FiredCrew, summaryAsDebug: false);
            HostSaveIdentity.ReloadLiveStores();
        }

        /// <summary>
        /// The crew was fired on the host this client joined: resets this client's progress for that
        /// host save. False, resetting nothing, unless the key is <c>HOST#</c> and 32 hex digits.
        /// </summary>
        internal static bool ResetFiredCrewJoinedSave(string hostKey)
        {
            if (!FiredCrewResetPolicy.IsJoinedHostKey(hostKey))
                return false;

            ResetSaves(new[] { hostKey }, "crew fired on the host", SaveResetMode.FiredCrew, summaryAsDebug: true);
            return true;
        }

        internal static void ReconcileOrphans()
        {
            try
            {
                var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                candidates.UnionWith(ProgressionManager.GetKnownSaveKeys());
                candidates.UnionWith(Y4NGZUpgradeManager.GetKnownSaveKeys());
                CollectSidecarKeys(candidates);

                SaveSlotSnapshot[] snapshots = SaveKey.ReadManagedSlotSnapshots();
                IReadOnlyList<string> orphans =
                    SaveIdentityCleanupPolicy.FindOrphans(candidates, snapshots);
                if (orphans.Count == 0)
                    return;

                DeleteSaves(orphans, "startup orphan reconciliation");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning(
                    $"[Y4NGZUpgrades] Save-data orphan reconciliation skipped safely: {ex.Message}");
            }
        }

        private static void DeleteSaves(IEnumerable<string> keys, string reason)
        {
            ResetSaves(ManagedKeys(keys), reason, SaveResetMode.Delete, summaryAsDebug: false);
        }

        private static string[] ManagedKeys(IEnumerable<string> keys)
        {
            return (keys ?? Enumerable.Empty<string>())
                .Where(key => SaveIdentityCleanupPolicy.TryGetManagedSlotName(key, out _))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        /// <summary>
        /// Clears every store of each key. Each store runs on its own: one that fails logs once and
        /// the rest still run. The summary line is Info, or Debug when the caller logs its own Warning.
        /// </summary>
        private static void ResetSaves(string[] keys, string reason, SaveResetMode mode, bool summaryAsDebug)
        {
            if (keys.Length == 0)
                return;

            int sidecarsRemoved = 0;
            for (int i = 0; i < keys.Length; i++)
            {
                string key = keys[i];
                sidecarsRemoved += ResetSidecars(key, mode);

                // A save that was never loaded under an identity key keeps its sidecar under the bare
                // slot name; resetting the save takes that file too.
                if (!SaveIdentityCleanupPolicy.IsLegacyBareSlotKey(key)
                    && SaveIdentityCleanupPolicy.TryGetManagedSlotName(key, out string slot))
                {
                    sidecarsRemoved += ResetSidecars(slot, SaveResetMode.Delete);
                }
            }

            int progressionRowsRemoved = 0;
            int upgradeRowsRemoved = 0;
            try
            {
                progressionRowsRemoved = ProgressionManager.DeleteForKeys(keys);
            }
            catch (Exception ex)
            {
                if (LogGate.Once("Y4NGZUpgrades.SaveData.store:progression", LogScope.Session))
                {
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades] Failed pruning progression rows: {ex.Message}");
                }
            }

            try
            {
                upgradeRowsRemoved = Y4NGZUpgradeManager.DeleteForKeys(keys);
            }
            catch (Exception ex)
            {
                if (LogGate.Once("Y4NGZUpgrades.SaveData.store:upgrades", LogScope.Session))
                {
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades] Failed pruning upgrade rows: {ex.Message}");
                }
            }

            if (summaryAsDebug && Plugin.ProgressionConfig?.DebugLogging?.Value != true)
                return;

            string summary =
                $"[Y4NGZUpgrades] Cleaned {keys.Length} save identity(s) after {reason}; " +
                $"removed {sidecarsRemoved} sidecar file(s), " +
                $"{progressionRowsRemoved} progression row(s), and " +
                $"{upgradeRowsRemoved} upgrade row(s).";
            if (summaryAsDebug)
                Plugin.Log?.LogDebug(summary);
            else
                Plugin.Log?.LogInfo(summary);
        }

        /// <summary>The per-key stores; the number of files deleted.</summary>
        private static int ResetSidecars(string key, SaveResetMode mode)
        {
            int removed = 0;

            // Better Armory owns the Y4NGZAmmoReserve sidecar and resets it off this event.
            TryStore("Better Armory ammo reserve", key, () =>
            {
                SaveIdentityApi.RaiseSaveKeyDeleted(key);
                return false;
            });

            if (mode == SaveResetMode.FiredCrew)
            {
                TryStore("level unlocks", key,
                    () => PlayerLevelStore.WriteRecord(key, CosmeticInitialImportPolicy.FiredCrewResetRecord()));
            }
            else if (TryStore("level unlocks", key, () => PlayerLevelStore.DeleteForKey(key)))
            {
                removed++;
            }

            if (TryStore("Employee File statistics", key, () => EmployeeStatistics.DeleteForKey(key)))
                removed++;

            return removed;
        }

        private static bool TryStore(string store, string key, Func<bool> reset)
        {
            try
            {
                return reset();
            }
            catch (Exception ex)
            {
                if (LogGate.Once("Y4NGZUpgrades.SaveData.store:" + store, LogScope.Session))
                {
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades.SaveData] Resetting the {store} of save {key} threw {ex.GetType().Name}: {ex.Message}; " +
                        "that store keeps its data for this save while the other stores are reset; check the log above for that store's own error.");
                }

                return false;
            }
        }

        private static void CollectSidecarKeys(ISet<string> candidates)
        {
            for (int i = 0; i < SidecarDirectoryNames.Length; i++)
            {
                string directory = Path.Combine(Paths.ConfigPath, SidecarDirectoryNames[i]);
                if (!Directory.Exists(directory))
                    continue;

                foreach (string path in Directory.GetFiles(directory, "*.json", SearchOption.TopDirectoryOnly))
                {
                    string key = Path.GetFileNameWithoutExtension(path);
                    if (!string.IsNullOrWhiteSpace(key))
                        candidates.Add(key);
                }
            }
        }
    }
}
