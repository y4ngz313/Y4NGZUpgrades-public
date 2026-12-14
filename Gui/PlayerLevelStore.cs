using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using UnityEngine;

namespace Y4NGZUpgrades.Gui;

// Per-save, on-disk unlock store for the PLAYER LEVEL tab.
// File: BepInEx/config/Y4NGZPlayerLevel/<saveFileName>.json
//
// Local to each player and not synced across the net, but scoped by save:
// hosting or solo uses your own save identity, while joining a lobby uses the
// HOST's identity (see HostSaveIdentity), so a fresh host save starts fresh.
internal static class PlayerLevelStore
{
    private static PlayerLevelData _data;
    private static string          _key;

    private static string SaveDir => Path.Combine(Paths.ConfigPath, "Y4NGZPlayerLevel");

    private static bool TryGetCurrentKey(out string key)
    {
        return SaveKey.TryGetCurrent(out key);
    }

    private static string GetPath(string key)
        => Path.Combine(SaveDir, SanitizeFileName(key) + ".json");

    private static string SanitizeFileName(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = raw.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
            if (Array.IndexOf(invalid, chars[i]) >= 0) chars[i] = '_';
        return new string(chars);
    }

    public static PlayerLevelData Get()
    {
        if (!TryGetCurrentKey(out string key))
        {
            _key = null;
            _data = new PlayerLevelData();
            return _data;
        }

        if (_data != null && _key == key) return _data;

        _key = key;
        var path = GetPath(key);
        AdoptLegacyBareSlotFile(key, path);
        if (File.Exists(path))
        {
            try
            {
                _data = JsonUtility.FromJson<PlayerLevelData>(File.ReadAllText(path))
                        ?? new PlayerLevelData();
            }
            catch (Exception e)
            {
                if (LogGate.Once("Y4NGZUpgrades.PlayerLevel.unreadable:" + path, LogScope.Session))
                {
                    Plugin.CustomLogger?.LogError(
                        $"[Y4NGZUpgrades.PlayerLevel] Unreadable player level file '{path}' ({e.GetType().Name}: {e.Message}); "
                        + "unlocks start fresh and the next save overwrites the file; restore a copy of the file before unlocking anything.");
                    Plugin.CustomLogger?.LogDebug($"[Y4NGZUpgrades.PlayerLevel] Unreadable player level file detail: {e}");
                }

                _data = new PlayerLevelData();
            }
        }
        else
        {
            _data = new PlayerLevelData();
        }
        // Defensive: JsonUtility leaves null lists when fields are missing.
        _data.suits            ??= new List<string>();
        _data.equippedSuitName ??= string.Empty;
        _data.cosmetics        ??= new List<string>();
        return _data;
    }

    // A bare-slot file ("LCSaveFile1.json") is renamed into the identity-keyed name on first load,
    // so its unlocks are kept and the file is prunable like every other managed store.
    //
    // Runs only for a local identity-keyed save; while joined, the key is "HOST#<hostGuid>" and
    // this client's bare-slot unlocks stay out of the host scope.
    private static void AdoptLegacyBareSlotFile(string key, string identityPath)
    {
        try
        {
            if (File.Exists(identityPath)
                || key.IndexOf('#') < 0
                || !SaveIdentityCleanupPolicy.TryGetManagedSlotName(key, out string slot))
            {
                return;
            }

            string legacyPath = GetPath(slot);
            if (!File.Exists(legacyPath))
                return;

            if (!Directory.Exists(SaveDir)) Directory.CreateDirectory(SaveDir);
            File.Move(legacyPath, identityPath);
            Plugin.CustomLogger?.LogInfo(
                $"[PlayerLevelStore] adopted legacy '{slot}.json' into '{Path.GetFileName(identityPath)}'.");
        }
        catch (Exception e)
        {
            if (LogGate.Once("Y4NGZUpgrades.PlayerLevel.adopt:" + key, LogScope.Round))
                Plugin.CustomLogger?.LogWarning($"[PlayerLevelStore] legacy adoption failed: {e.Message}");
        }
    }

    public static void Save()
    {
        if (_data == null || string.IsNullOrWhiteSpace(_key)) return;
        // A host identity can change between a menu action and this disk write. Never let a
        // stale in-memory row cross that boundary; the next Get() loads the new host/save scope.
        if (!TryGetCurrentKey(out string currentKey) ||
            !string.Equals(_key, currentKey, StringComparison.OrdinalIgnoreCase))
        {
            _key = null;
            _data = null;
            return;
        }
        try
        {
            if (!Directory.Exists(SaveDir)) Directory.CreateDirectory(SaveDir);
            File.WriteAllText(GetPath(_key), JsonUtility.ToJson(_data, true));
        }
        catch (Exception e)
        {
            if (LogGate.Once("Y4NGZUpgrades.PlayerLevel.save:" + _key, LogScope.Round))
                Plugin.CustomLogger?.LogWarning($"[PlayerLevelStore] save failed: {e.Message}");
        }
    }

    internal static bool DeleteForKey(string key)
    {
        bool deleted = false;
        try
        {
            string path = GetPath(key);
            if (File.Exists(path))
            {
                File.Delete(path);
                deleted = true;
            }
        }
        catch (Exception e)
        {
            if (LogGate.Once("Y4NGZUpgrades.PlayerLevel.reset:" + key, LogScope.Round))
                Plugin.CustomLogger?.LogWarning($"[PlayerLevelStore] reset failed: {e.Message}");
        }

        if (string.Equals(_key, key, StringComparison.OrdinalIgnoreCase))
        {
            _key = null;
            _data = new PlayerLevelData();
        }
        return deleted;
    }

    /// <summary>
    /// Writes <paramref name="record"/> as the level file of <paramref name="key"/> and makes it the
    /// cached data when that key is the live one. False, writing nothing, for a blank key or no
    /// record; a disk failure throws to the caller.
    /// </summary>
    internal static bool WriteRecord(string key, PlayerLevelData record)
    {
        if (string.IsNullOrWhiteSpace(key) || record == null)
            return false;

        if (!Directory.Exists(SaveDir)) Directory.CreateDirectory(SaveDir);
        SaveDataFile.WriteAllLinesAtomic(GetPath(key), new[] { JsonUtility.ToJson(record, true) });

        if (string.Equals(_key, key, StringComparison.OrdinalIgnoreCase))
            _data = record;
        return true;
    }

    // Re-evaluate the active save file (e.g. after StartOfRound.Start fires
    // with a different save loaded).
    public static void Reload() { _data = null; _key = null; }

    /// <summary>
    /// Imports worn recognized cosmetics exactly once for this resolved save identity. Existing
    /// unknown ids are intentionally retained: a missing pack can return later without erasing
    /// its entitlement. The caller must have already established that the provider's registry and
    /// selection list are live. This deliberately remains pending if there are no recognized
    /// worn ids: MoreCompany can expose its catalog before applying an outfit asynchronously.
    /// </summary>
    internal static bool TryImportInitialRecognizedCosmetics(
        IEnumerable<string> knownIds,
        IEnumerable<string> equippedIds)
    {
        if (!TryGetCurrentKey(out string currentKey))
            return false;

        PlayerLevelData data = Get();
        bool hasRecognizedWornId = CosmeticInitialImportPolicy.HasRecognizedWornId(
            knownIds,
            equippedIds);
        if (data == null || !string.Equals(_key, currentKey, StringComparison.OrdinalIgnoreCase) ||
            !CosmeticInitialImportPolicy.ShouldImport(
                providerAndSaveReady: true,
                alreadyImported: data.cosmeticInitialImportCompleted,
                hasRecognizedWornId: hasRecognizedWornId))
        {
            return false;
        }

        HashSet<string> merged = CosmeticInitialImportPolicy.MergeRecognizedWornIds(
            data.cosmetics,
            knownIds,
            equippedIds);
        bool changed = !CosmeticInitialImportPolicy.SetEquals(data.cosmetics, merged);
        data.cosmetics = new List<string>(merged);
        data.cosmeticInitialImportCompleted = true;
        Save();
        return changed;
    }
}
