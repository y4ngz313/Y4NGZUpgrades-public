using UnityEngine;
using Y4NGZUpgrades.UITheme;

namespace Y4NGZUpgrades.Gui;

// -
//  COLOUR PALETTE
// -
internal static class Palette
{
    // Every variable menu ink derives from these six live slots, including standalone Vanilla.
    internal static string Fingerprint => PlayerMenuPaletteFingerprint.Create(
        Rgba(UiTheme.Panel), Rgba(UiTheme.Accent), Rgba(UiTheme.Dim),
        Rgba(UiTheme.Danger), Rgba(UiTheme.Warning), Rgba(UiTheme.Muted));

    private static (float r, float g, float b, float a) Rgba(Color color) =>
        (color.r, color.g, color.b, color.a);

    public static readonly Color Transparent = Color.clear;
    public static Color BgOverlay => Tone(0.42f, 0.60f);
    public static Color Backframe => Tone(0.50f, 0.86f);
    public static Color BgPanel => Tone(0.74f, 0.72f);
    public static Color BgHeader => Tone(0.92f, 0.78f);
    public static Color BgRow => Tone(0.62f, 0.64f);
    public static Color BgRowHover => Tone(0.86f, 0.78f);
    public static Color BgInput => Tone(0.70f, 0.66f);
    public static Color BorderHot => WithAlpha(UiTheme.Accent, 0.88f);
    public static Color BorderDim => WithAlpha(UiTheme.Accent, 0.38f);

    // - Text and accent -
    // Every name here says what the color MEANS. Nothing is named after the hue
    // it happens to be under the default theme: this menu used to have `Green`,
    // `White`, `Cyan` and `Gold` that all resolved to warm accents, which is how
    // literals kept creeping back in.
    public static Color Accent => UiTheme.Accent;
    public static Color Primary => UiTheme.Accent;
    public static Color Body => Color.Lerp(UiTheme.Dim, Color.white, 0.38f);
    public static Color Dim => UiTheme.Dim;
    public static Color RowButtonText => Color.Lerp(UiTheme.Accent, Color.white, 0.72f);
    public static Color NavText => WithAlpha(UiTheme.Accent, 0.92f);
    /// <summary>Neutral multiplier: an Image colour that leaves its Button ColorBlock tint unchanged.</summary>
    public static Color Neutral => Color.white;

    // - Semantic states -
    // Danger is red in every theme on purpose (destructive actions and hard
    // failures); Warning is the theme's own caution color; merely-unavailable
    // states use Muted so they read as disabled rather than as an error in an
    // unrelated hue.
    public static Color Danger => UiTheme.Danger;
    public static Color Warning => UiTheme.Warning;
    public static Color Muted => UiTheme.Muted;

    // Locked skill-tree nodes read the theme's unavailable slot (Muted), never the accent.
    public static Color Locked => UiTheme.Muted;

    // - Positive states -
    // Owned/maxed and on-sale used to be the same value under three names, so a
    // maxed upgrade and a discounted one were indistinguishable. Sale is now a
    // small hue rotation off the accent; both stay inside the active theme.
    public static Color Gold => Highlight;
    public static Color Sale => SaleTint();

    // Scrollbars follow the palette instead of the old baked orange handle.
    public static Color ScrollTrack => WithAlpha(Color.Lerp(UiTheme.Panel, Color.black, 0.45f), 0.85f);
    public static Color ScrollHandle => WithAlpha(UiTheme.Accent, 0.88f);

    // Backdrop for render-texture surfaces (player preview). Near-black with a
    // trace of the theme hue so it never reads as a leftover maroon plate.
    public static Color Shell => WithAlpha(Color.Lerp(Color.black, UiTheme.Panel, 0.22f), 0.98f);

    public static Color BtnNormal => Tone(0.72f, 0.62f);
    public static Color BtnActive => WithAlpha(Color.Lerp(UiTheme.Panel, UiTheme.Accent, 0.30f), 0.94f);
    public static Color BtnDisabled => Tone(0.38f, 0.46f);

    private static Color Highlight => Color.Lerp(UiTheme.Accent, Color.white, 0.44f);

    private static Color SaleTint()
    {
        Color.RGBToHSV(UiTheme.Accent, out float hue, out float saturation, out float value);
        Color tint = Color.HSVToRGB(Mathf.Repeat(hue + 0.11f, 1f), saturation, value);
        tint.a = UiTheme.Accent.a;
        return Color.Lerp(tint, Color.white, 0.30f);
    }

    private static Color Tone(float intensity, float alpha)
    {
        Color panel = UiTheme.Panel;
        Color accent = UiTheme.Accent;
        Color color = Color.Lerp(panel, accent, Mathf.Clamp01(intensity) * 0.22f);
        return WithAlpha(color, alpha);
    }

    private static Color WithAlpha(Color color, float alpha)
    {
        color.a = alpha;
        return color;
    }

    /// <summary>
    /// A darkened plate of <paramref name="tint"/>. Replaces the per-channel
    /// multiplies this menu used to darken with (<c>g * 0.35f, b * 0.25f</c> and
    /// friends), which only produced a sensible color when the accent was warm —
    /// under Blue or Green they collapsed to muddy grey.
    /// </summary>
    public static Color Shade(Color tint, float strength, float alpha)
    {
        return WithAlpha(Color.Lerp(Color.black, tint, Mathf.Clamp01(strength)), alpha);
    }

    /// <summary>
    /// The same slot at a different opacity. Replaces the
    /// <c>new Color(Palette.X.r, Palette.X.g, Palette.X.b, a)</c> spelling that
    /// was repeated at dozens of call sites; the alpha argument should come from
    /// one of the named alpha tokens on <see cref="PurchaseMenu"/> rather than
    /// being an ad-hoc literal.
    /// </summary>
    public static Color Alpha(Color color, float alpha) => WithAlpha(color, alpha);
}
