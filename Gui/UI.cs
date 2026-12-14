using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Y4NGZUpgrades.Gui;

// -
//  UI HELPERS  - terminal font, scroll reset and the vanilla UI sounds
// -
internal static partial class UI
{

    // Bug 3 history: this used to call LayoutRebuilder.ForceRebuildLayoutImmediate
    // inline, but if the content tree contains a TMP_InputField Unity logs
    // "Trying to add Caret (TMP_SelectionCaret) for graphic rebuild while we
    // are already inside a graphic rebuild loop. This is not supported." -
    // the caret's rebuild request is silently dropped, the ScrollRect ends
    // up with stale viewport/content metrics, and the next scroll input
    // jumps the view to the bottom.
    //
    // The fix is temporal, not structural: skip the inline rebuild, set the
    // anchored position directly, and re-clamp the normalized position on
    // the next two frames once Unity has finished its own pending rebuilds.
    public static void ResetScrollToTop(ScrollRect sr, RectTransform contentRt)
    {
        if (sr == null || contentRt == null) return;
        contentRt.anchoredPosition = Vector2.zero;
        if (sr is MenuScrollRect menuScroll) menuScroll.RestorePosition(1f);
        else sr.verticalNormalizedPosition = 1f;
    }


    // - Game font helper -
    // Prefers the vanilla 3270 asset that has a real distance-field atlas. The other 3270
    // assets (3270-Regular, the HUD clock font) are RASTER bitmap atlases whose strokes drop
    // when scaled down at 1080p (SUITS renders as SLITS). When no such asset is loaded it
    // falls back to the older lookup below.
    public static TMP_FontAsset GetTerminalFont()
    {
        using var timing = PlayerMenuTiming.Step("runtime font resolve");
        TMP_FontAsset distanceField = TerminalFontLookup.ResolveDistanceField();
        if (distanceField != null) return distanceField;

        return LegacyTerminalFont();
    }

    // Searches multiple sources for the Lethal Company monospace font
    // (3270-Regular SDF). Terminal may not be loaded when the menu opens,
    // so we also check HUDManager and all loaded TMP_FontAssets as fallbacks.
    private static TMP_FontAsset _terminalFont;
    private static TMP_FontAsset LegacyTerminalFont()
    {
        if (_terminalFont != null) return _terminalFont;

        TMP_FontAsset found = null;

        // 1. Try Terminal (original approach)
        var terminal = Object.FindObjectOfType<Terminal>();
        if (terminal != null)
        {
            var src = terminal.GetComponentInChildren<TMP_Text>();
            if (src?.font != null) found = src.font;
        }

        // 2. Try HUDManager - its text elements use the same game font
        if (found == null && HUDManager.Instance != null)
        {
            var src = HUDManager.Instance.GetComponentInChildren<TMP_Text>();
            if (src?.font != null) found = src.font;
        }

        // 3. Search all loaded TMP_FontAssets for the game's "3270" font by name
        if (found == null)
        {
            foreach (var f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
            {
                if (f.name.Contains("3270"))
                {
                    found = f;
                    break;
                }
            }
        }

        // 4. Last resort: grab any TMP_Text font from the scene
        if (found == null)
        {
            var anyTmp = Object.FindObjectOfType<TMP_Text>();
            if (anyTmp?.font != null) found = anyTmp.font;
        }

        if (found == null) return null;

        // Use the original font directly - cloning corrupts the glyph atlas
        // and causes missing characters (U, D, d, etc.). The "atlas not readable"
        // console warnings from TMP are harmless.
        _terminalFont = found;
        return _terminalFont;
    }
}
