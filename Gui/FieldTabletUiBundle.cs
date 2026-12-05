using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using TMPro;
using UnityEngine;

namespace Y4NGZUpgrades.Gui;

// The authored Field Operations tablet screen (y4ngz-field-tablet-ui.bundle). The handles live
// here, not in the tablet runtime, so they survive a screen teardown. The bundle loads once per session.
// A missing or incomplete bundle is logged once and reported through TryEnsureLoaded; FieldTabletScreenRuntime
// gates the tablet screen on it. A cached prefab that Unity destroyed later (another mod unloading every
// bundle) counts as a failed load: the gate closes for good, with one error line and no reload.
internal static class FieldTabletUiBundle
{
    internal const string BundleName = "y4ngz-field-tablet-ui.bundle";

    private static readonly string[] PrefabAddresses =
    {
        FieldTabletUiPaths.Screen.Address,
    };

    private static readonly string[] SpriteAddresses =
    {
        FieldTabletUiPaths.Assets.Solid,
        FieldTabletUiPaths.Assets.ScreenFrame,
        FieldTabletUiPaths.Assets.PlateFill,
        FieldTabletUiPaths.Assets.PlateLine,
        FieldTabletUiPaths.Assets.Accent,
        FieldTabletUiPaths.Assets.MapFrame,
        FieldTabletUiPaths.Assets.BarFrame,
        FieldTabletUiPaths.Assets.KeyCap,
        FieldTabletUiPaths.Assets.Triangle,
        FieldTabletUiPaths.Assets.Lock,
        FieldTabletUiPaths.Assets.Disc,
        FieldTabletUiPaths.Assets.Diamond,
        FieldTabletUiPaths.Assets.PlayerArrow,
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
    /// A prefab destroyed after a successful load closes the gate the same way, once.
    /// </summary>
    internal static bool TryEnsureLoaded(out string error)
    {
        if (!_attempted)
        {
            _attempted = true;
            _loaded = Load(out string reason);
            if (!_loaded)
            {
                _error = $"[FieldTablet] {BundleName} is missing or incomplete: {reason}.";
                Plugin.CustomLogger?.LogError(_error);
            }
        }
        else if (_loaded && !PrefabsAlive())
        {
            _loaded = false;
            Prefabs.Clear();
            Sprites.Clear();
            PlaceholderFont = null;
            _error = $"[FieldTablet] {BundleName} was unloaded while in use: the screen prefab no longer exists.";
            Plugin.CustomLogger?.LogError(_error);
        }
        error = _error;
        return _loaded;
    }

    // A destroyed prefab still sits in the dictionary as a Unity-null reference.
    private static bool PrefabsAlive()
    {
        foreach (string address in PrefabAddresses)
        {
            if (Prefab(address) == null)
                return false;
        }
        return true;
    }

    internal static GameObject Prefab(string address) =>
        address != null && Prefabs.TryGetValue(address, out GameObject prefab) ? prefab : null;

    internal static Sprite Sprite(string address) =>
        address != null && Sprites.TryGetValue(address, out Sprite sprite) ? sprite : null;

    private static bool Load(out string reason)
    {
        AssetBundle bundle = null;
        bool ownsBundle = false;
        bool loaded = false;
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
            PlaceholderFont = bundle.LoadAsset<TMP_FontAsset>(FieldTabletUiPaths.Assets.Font);
            if (PlaceholderFont == null)
                missing.Add(FieldTabletUiPaths.Assets.Font + ": missing TMP_FontAsset");

            FieldTabletUiViews.ValidateAll(Prefab, missing);
            if (missing.Count > 0)
            {
                reason = string.Join("; ", missing);
                if (ownsBundle) bundle.Unload(true);
                return false;
            }

            // Logged only for a bundle that passed every check, so a failure never follows a success line.
            LogLoaded(path);
            loaded = true;
            reason = null;
            return true;
        }
        catch (Exception ex)
        {
            reason = ex.GetType().Name + ": " + ex.Message;
            if (ownsBundle && bundle != null) bundle.Unload(true);
            return false;
        }
        finally
        {
            // Nothing from a failed attempt may outlive it: no reference into an unloaded bundle.
            if (!loaded)
            {
                Prefabs.Clear();
                Sprites.Clear();
                PlaceholderFont = null;
            }
        }
    }

    private static void LogLoaded(string path)
    {
        if (!File.Exists(path))
        {
            Plugin.CustomLogger?.LogInfo($"[FieldTablet] Loaded {BundleName} (already open; no file at {path})");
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
        Plugin.CustomLogger?.LogInfo($"[FieldTablet] Loaded {path} ({bytes} B, sha256 {prefix})");
    }
}
