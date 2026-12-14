using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Y4NGZUpgrades.Upgrades;
using Object = UnityEngine.Object;

namespace Y4NGZUpgrades.Gui;

// Single source of truth for on-disk UI icon loading.
//
// The purchase menu, the upgrade HUD, the Foreman aura HUD and the left rail all
// draw the same PNGs. They used to each own a loader, which meant they disagreed
// about key normalisation and about whether the glyph gets whitened, so the same
// upgrade could read orange on the HUD and theme-neutral in the menu. Everything
// now resolves paths, normalises keys and whitens through this class; each
// surface still applies its own tint on top of the neutral white glyph.
internal static partial class UpgradeIconLoader
{
    private static readonly Dictionary<string, Texture2D> _upgradeIconTextures =
        new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, Sprite> _upgradeIconSprites =
        new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<Texture2D, Rect> _visibleUvRects =
        new Dictionary<Texture2D, Rect>();

    internal static Sprite LoadTierBarrierSprite(string name)
    {
        string key = "TierBarrier/" + name;
        if (_upgradeIconSprites.TryGetValue(key, out Sprite cached)) return cached;
        Texture2D texture = LoadTexture(FindAssetPath(name + ".png", "UI", "TierBarrier"), key);
        if (texture == null)
        {
            _upgradeIconSprites[key] = null;
            global::Y4NGZUpgrades.Plugin.Log?.LogWarning($"[UpgradeIconLoader] Missing or unreadable {key}.png; hiding its image.");
            return null;
        }
        Sprite sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f), 400);
        _upgradeIconSprites[key] = sprite;
        return sprite;
    }

    // Tree cards fit the drawing, not the PNG's transparent canvas. This is a
    // cached UV window; the shared texture and its HUD/inspector users keep
    // their authored pixels and framing.
    internal static Rect VisibleUvRect(Texture2D texture)
    {
        if (texture == null) return new Rect(0f, 0f, 1f, 1f);
        if (_visibleUvRects.TryGetValue(texture, out Rect cached)) return cached;

        Color32[] pixels = texture.GetPixels32();
        TagRect bounds = VisibleUvRect(texture.width, texture.height, index => pixels[index].a);
        var uv = new Rect((float)bounds.Left, (float)bounds.Top, (float)bounds.Width, (float)bounds.Height);
        _visibleUvRects[texture] = uv;
        return uv;
    }

    internal static string NormalizeKey(string iconKey)
    {
        return Y4NGZUpgradeDefinition.NormalizeId(iconKey);
    }

    internal static Texture2D LoadUpgradeIconTexture(string iconKey)
    {
        if (string.IsNullOrWhiteSpace(iconKey))
            return null;

        string safeKey = NormalizeKey(iconKey);
        if (string.IsNullOrEmpty(safeKey))
            return null;

        if (_upgradeIconTextures.TryGetValue(safeKey, out Texture2D cached) && cached != null)
            return cached;

        using var timing = PlayerMenuTiming.Step("icon " + safeKey);

        string path = FindUpgradeIconPath(safeKey);
        Texture2D texture = LoadTexture(path, $"upgrade icon '{safeKey}'");
        if (texture == null)
            return null;

        NormalizeToWhite(texture);
        _upgradeIconTextures[safeKey] = texture;
        return texture;
    }

    internal static Sprite LoadUpgradeIconSprite(string iconKey)
    {
        if (string.IsNullOrWhiteSpace(iconKey))
            return null;

        string safeKey = NormalizeKey(iconKey);
        if (string.IsNullOrEmpty(safeKey))
            return null;

        if (_upgradeIconSprites.TryGetValue(safeKey, out Sprite cached) && cached != null)
            return cached;

        Texture2D texture = LoadUpgradeIconTexture(safeKey);
        if (texture == null)
            return null;

        Sprite sprite = Sprite.Create(
            texture,
            new Rect(0f, 0f, texture.width, texture.height),
            new Vector2(0.5f, 0.5f),
            100f);
        _upgradeIconSprites[safeKey] = sprite;
        return sprite;
    }

    // Upgrade glyph PNGs historically baked their original orange into the
    // pixels. A RawImage/Image tint can only multiply that color, so blue and
    // green HUD themes could never produce a neutral icon. Preserve the authored
    // antialiasing/alpha while making every visible glyph pixel white once at
    // load time; per-surface tinting still works through the graphic color.
    internal static void NormalizeToWhite(Texture2D texture)
    {
        if (texture == null)
            return;

        Color32[] pixels = texture.GetPixels32();
        for (int i = 0; i < pixels.Length; i++)
        {
            Color32 pixel = pixels[i];
            pixel.r = byte.MaxValue;
            pixel.g = byte.MaxValue;
            pixel.b = byte.MaxValue;
            pixels[i] = pixel;
        }

        texture.SetPixels32(pixels);
        texture.Apply(updateMipmaps: false, makeNoLongerReadable: false);
    }

    internal static string FindUpgradeIconPath(string iconKey)
    {
        string safeKey = NormalizeKey(iconKey);
        if (string.IsNullOrEmpty(safeKey))
            return null;

        return FindAssetPath(safeKey + ".png", "UI", "UpgradeIcons");
    }

    internal static string FindAssetPath(string fileName, params string[] subFolders)
    {
        string assemblyDir = Path.GetDirectoryName(typeof(global::Y4NGZUpgrades.Plugin).Assembly.Location) ?? "";
        string rootDir = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        string[] roots =
        {
            Path.Combine(assemblyDir, "Assets"),
            Path.Combine(assemblyDir, "InteractiveAssets"),
            Path.Combine(rootDir, "BepInEx", "plugins", "y4ngz-Y4NGZUpgrades", "Assets"),
            Path.Combine(rootDir, "BepInEx", "plugins", "Y4NGZUpgrades", "Assets")
        };

        for (int i = 0; i < roots.Length; i++)
        {
            string candidate = roots[i];
            if (string.IsNullOrWhiteSpace(candidate))
                continue;

            for (int f = 0; f < subFolders.Length; f++)
                candidate = Path.Combine(candidate, subFolders[f]);

            candidate = Path.Combine(candidate, fileName);
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    private static Texture2D LoadTexture(string path, string description)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return null;

        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!texture.LoadImage(bytes))
            {
                Object.Destroy(texture);
                return null;
            }

            texture.name = Path.GetFileNameWithoutExtension(path);
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;
            return texture;
        }
        catch (Exception e)
        {
            global::Y4NGZUpgrades.Plugin.Log?.LogWarning(
                $"[UpgradeIconLoader] Failed to load {description}: {e.Message}");
            return null;
        }
    }
}
