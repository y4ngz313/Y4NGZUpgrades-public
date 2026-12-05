using System;
using System.Collections;
using Y4NGZUpgrades.UITheme;

namespace Y4NGZUpgrades.Gui;

/// <summary>
/// Open and close order of the player menu under an optional HUD theme (#1523). A cue's length
/// comes from the theme attachment: a positive finite length means the theme owns that motion and
/// the stock alpha fade is skipped; 0, negative, NaN or infinity means the menu runs its stock
/// fade. Close is always Hide cue, then the theme's wait for the full reported length or the stock
/// fade, then unbind, teardown and destroy, so the theme restores the stock view while the root
/// still exists. Unity-free so the checks drive the order with fakes.
/// </summary>
internal static class PlayerMenuThemeMotion
{
    /// <summary>
    /// True when the theme runs the motion of a cue that reported <paramref name="cueSeconds"/>:
    /// only a positive finite length. The vanilla menu latch stays held until the close ends, so
    /// an infinite hide would leave the player unable to move; it runs the stock fade instead.
    /// </summary>
    internal static bool ThemeOwnsMotion(float cueSeconds)
    {
        return float.IsFinite(cueSeconds) && cueSeconds > 0f;
    }

    /// <summary>
    /// Open, once the root is bound: plays the theme's intro. True when the theme owns the fade-in,
    /// so the menu shows at full alpha instead of running its stock fade.
    /// </summary>
    internal static bool PlayIntro(Func<int, float> playCue)
    {
        return ThemeOwnsMotion(playCue(OptionalHudSurfaces.CueIntro));
    }

    /// <summary>
    /// Close, driven as a coroutine: plays the theme's hide, runs <paramref name="themeWait"/> for
    /// exactly its reported length or <paramref name="stockFade"/> when the theme has none, then
    /// calls <paramref name="unbind"/>, <paramref name="teardown"/> and <paramref name="destroy"/>
    /// in that order, in the frame the motion ends.
    /// </summary>
    internal static IEnumerator Close(
        Func<int, float> playCue,
        Func<IEnumerator> stockFade,
        Func<float, IEnumerator> themeWait,
        Action unbind,
        Action teardown,
        Action destroy)
    {
        float hideSeconds = playCue(OptionalHudSurfaces.CueHide);
        IEnumerator motion = ThemeOwnsMotion(hideSeconds)
            ? themeWait(hideSeconds)
            : stockFade();
        while (motion.MoveNext())
            yield return motion.Current;

        unbind();
        teardown();
        destroy();
    }
}
