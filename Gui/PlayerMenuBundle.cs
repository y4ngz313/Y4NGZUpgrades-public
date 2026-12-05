using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using TMPro;
using UnityEngine;

namespace Y4NGZUpgrades.Gui;

// The authored player menu (y4ngz-player-menu.bundle). The handles live here, not in
// PurchaseMenu, because MenuController.ClearPurchaseMenuStatics nulls every UnityEngine.Object static
// of PurchaseMenu on close. The bundle loads once per session. A missing or incomplete bundle keeps
// the player menu closed: there is no code-drawn fallback.
internal static class PlayerMenuBundle
{
    internal const string BundleName = "y4ngz-player-menu.bundle";

    private static readonly string[] PrefabAddresses =
    {
        PlayerMenuPaths.Shell.Address,
        PlayerMenuPaths.RailItem.Address,
        PlayerMenuPaths.TreeTab.Address,
        PlayerMenuPaths.TreeNodeLarge.Address,
        PlayerMenuPaths.TreeNodeSmall.Address,
        PlayerMenuPaths.RowPlate.Address,
        PlayerMenuPaths.ListRow.Address,
        PlayerMenuPaths.GroupHeader.Address,
        PlayerMenuPaths.CosmeticCard.Address,
        PlayerMenuPaths.Inspector.Address,
        PlayerMenuPaths.EmployeeFile.Address,
        PlayerMenuPaths.Popup.Address,
        PlayerMenuPaths.Tooltip.Address,
        PlayerMenuPaths.ThemePicker.Address,
    };

    private static readonly string[] SpriteAddresses =
    {
        PlayerMenuPaths.Assets.IconUpgrades,
        PlayerMenuPaths.Assets.IconAugments,
        PlayerMenuPaths.Assets.IconSuits,
        PlayerMenuPaths.Assets.IconCosmetics,
        PlayerMenuPaths.Assets.IconEmotes,
        PlayerMenuPaths.Assets.PipFilled,
        PlayerMenuPaths.Assets.PipHollow,
    };

    private static readonly Dictionary<string, GameObject> Prefabs = new Dictionary<string, GameObject>(StringComparer.Ordinal);
    private static readonly Dictionary<string, Sprite> Sprites = new Dictionary<string, Sprite>(StringComparer.Ordinal);
    private static bool _attempted;
    private static bool _loaded;
    private static string _error;

    /// <summary>The bundle's placeholder label font. Addressed only so it can be recognised; never displayed.</summary>
    internal static TMP_FontAsset PlaceholderFont { get; private set; }

    /// <summary>
    /// Loads and validates the bundle on the first call. Every later call returns the cached result:
    /// a failure is logged once and <paramref name="error"/> repeats the same message without a new log.
    /// </summary>
    internal static bool TryEnsureLoaded(out string error)
    {
        if (!_attempted)
        {
            _attempted = true;
            _loaded = Load(out string reason);
            if (!_loaded)
            {
                Prefabs.Clear();
                Sprites.Clear();
                PlaceholderFont = null;
                _error = $"[PlayerMenu] {BundleName} is missing or incomplete: {reason}. The player menu stays closed.";
                Plugin.CustomLogger?.LogError(_error);
            }
        }
        error = _error;
        return _loaded;
    }

    internal static GameObject Prefab(string address) =>
        address != null && Prefabs.TryGetValue(address, out GameObject prefab) ? prefab : null;

    internal static Sprite Sprite(string address) =>
        address != null && Sprites.TryGetValue(address, out Sprite sprite) ? sprite : null;

    private static bool Load(out string reason)
    {
        AssetBundle bundle = null;
        bool ownsBundle = false;
        try
        {
            string directory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string path = Path.GetFullPath(Path.Combine(directory ?? "", BundleName));

            BundleSource source = BundleFiles.FindOrLoad(path, out bundle);
            if (source == BundleSource.NoFile)
            {
                reason = "no file at " + path;
                return false;
            }
            if (source == BundleSource.OpenFailed)
            {
                reason = "Unity could not open " + path;
                return false;
            }
            ownsBundle = source == BundleSource.LoadedFromFile;
            LogLoaded(path);

            var missing = new List<string>();
            foreach (string address in PrefabAddresses)
            {
                // A null prefab is reported by ValidateAll as "<address>: prefab missing".
                GameObject prefab = bundle.LoadAsset<GameObject>(address);
                if (prefab != null) Prefabs[address] = prefab;
            }
            foreach (string address in SpriteAddresses)
            {
                Sprite sprite = bundle.LoadAsset<Sprite>(address);
                if (sprite != null)
                    Sprites[address] = sprite;
                else if (bundle.LoadAsset<Texture2D>(address) != null)
                    missing.Add(address + ": loads as Texture2D only, missing Sprite");
                else
                    missing.Add(address + ": missing Sprite");
            }
            PlaceholderFont = bundle.LoadAsset<TMP_FontAsset>(PlayerMenuPaths.Assets.PlaceholderFont);
            if (PlaceholderFont == null)
                missing.Add(PlayerMenuPaths.Assets.PlaceholderFont + ": missing TMP_FontAsset");

            PlayerMenuViews.ValidateAll(Prefab, missing);
            if (missing.Count > 0)
            {
                reason = string.Join("; ", missing);
                if (ownsBundle) bundle.Unload(true);
                return false;
            }
            reason = null;
            return true;
        }
        catch (Exception ex)
        {
            reason = ex.GetType().Name + ": " + ex.Message;
            if (ownsBundle && bundle != null) bundle.Unload(true);
            return false;
        }
    }

    private static void LogLoaded(string path)
    {
        if (!File.Exists(path))
        {
            Plugin.CustomLogger?.LogInfo($"[PlayerMenu] Loaded {BundleName} (already open; no file at {path})");
            return;
        }
        long bytes;
        byte[] hash;
        using (FileStream stream = File.OpenRead(path))
        using (SHA256 sha = SHA256.Create())
        {
            bytes = stream.Length;
            hash = sha.ComputeHash(stream);
        }
        string prefix = BitConverter.ToString(hash, 0, 8).Replace("-", "");
        Plugin.CustomLogger?.LogInfo($"[PlayerMenu] Loaded {path} ({bytes} B, sha256 {prefix})");
    }
}
