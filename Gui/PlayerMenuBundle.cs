using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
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
    private static bool _loaded;
    private static Exception _failure;
    internal static bool Failed => _failure != null;
    private static AssetBundle _bundle;
    private static bool _ownsBundle;
    private static readonly List<string> Missing = new List<string>();

    /// <summary>The bundle's placeholder label font. Addressed only so it can be recognised; never displayed.</summary>
    internal static TMP_FontAsset PlaceholderFont { get; private set; }

    internal static void AddLoadSteps(List<PlayerMenuBuildStep> steps)
    {
        if (_failure != null) throw _failure;
        if (_loaded) return;
        steps.Add(LoadStep("bundle", Open));
        foreach (string address in PrefabAddresses)
        {
            steps.Add(LoadStep(address, () =>
            {
                GameObject prefab = _bundle.LoadAsset<GameObject>(address);
                if (prefab != null) Prefabs[address] = prefab;
            }));
        }
        foreach (string address in SpriteAddresses)
        {
            steps.Add(LoadStep(address, () =>
            {
                Sprite sprite = _bundle.LoadAsset<Sprite>(address);
                if (sprite != null) Sprites[address] = sprite;
                else Missing.Add(address + ": missing Sprite");
            }));
        }
        steps.Add(LoadStep("placeholder font and validation", Validate));
    }

    // Only asset load/validation faults are permanent. The receipt and failure survive lobby changes.
    private static PlayerMenuBuildStep LoadStep(string name, Action load) => new PlayerMenuBuildStep(name, () =>
    {
        try { load(); }
        catch (Exception ex)
        {
            _failure = ex;
            Plugin.CustomLogger?.LogError($"[PlayerMenu] {BundleName} is unavailable; the menu stays closed for this session: {ex}");
            throw;
        }
    });

    internal static GameObject Prefab(string address) =>
        address != null && Prefabs.TryGetValue(address, out GameObject prefab) ? prefab : null;

    internal static Sprite Sprite(string address) =>
        address != null && Sprites.TryGetValue(address, out Sprite sprite) ? sprite : null;

    private static void Open()
    {
        using var timing = PlayerMenuTiming.Step("bundle open");
        string directory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        string path = Path.GetFullPath(Path.Combine(directory ?? "", BundleName));
        BundleSource source = BundleFiles.FindOrLoad(path, out _bundle);
        if (source == BundleSource.NoFile || source == BundleSource.OpenFailed)
            throw new InvalidOperationException($"[PlayerMenu] Cannot load {path}: {source}");
        _ownsBundle = source == BundleSource.LoadedFromFile;
        Plugin.CustomLogger?.LogInfo($"[PlayerMenu] Loaded {path}");
    }

    private static void Validate()
    {
        PlaceholderFont = _bundle.LoadAsset<TMP_FontAsset>(PlayerMenuPaths.Assets.PlaceholderFont);
        if (PlaceholderFont == null) Missing.Add(PlayerMenuPaths.Assets.PlaceholderFont + ": missing TMP_FontAsset");
        PlayerMenuViews.ValidateAll(Prefab, Missing);
        if (Missing.Count > 0)
            throw new InvalidOperationException($"[PlayerMenu] {BundleName} is incomplete: {string.Join("; ", Missing)}");
        _loaded = true;
    }

    // Completed assets are shared across menus. Only an interrupted load is discarded.
    internal static void CancelLoad()
    {
        if (_loaded) return;
        Prefabs.Clear();
        Sprites.Clear();
        Missing.Clear();
        PlaceholderFont = null;
        if (_ownsBundle && _bundle != null) _bundle.Unload(true);
        _bundle = null;
        _ownsBundle = false;
    }
}
