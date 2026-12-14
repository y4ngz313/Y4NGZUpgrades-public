using System;
using System.Collections;
using Y4NGZUpgrades.UITheme;

namespace Y4NGZUpgrades.Gui;

/// <summary>
/// Open and close order of the player menu under an optional HUD theme. A cue's length
/// comes from the theme attachment: a positive finite length means the theme owns that motion and
/// the stock alpha fade is skipped; 0, negative, NaN or infinity means the menu runs its stock
/// fade. Reduce Motion skips cues and content motion. Close runs the theme's wait or the shell
/// fade/snap, then unbinds, tears down and destroys the root. Unity-free so checks drive the order.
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
    /// so the menu shows at full alpha instead of running its stock fade. Reduce Motion skips both
    /// the cue and the stock content callback.
    /// </summary>
    internal static bool PlayIntro(Func<int, float> playCue, bool reduceMotion = false, Action stockMotion = null)
    {
        if (reduceMotion) return false;
        stockMotion?.Invoke();
        return ThemeOwnsMotion(playCue(OptionalHudSurfaces.CueIntro));
    }

    /// <summary>
    /// Close, driven as a coroutine: plays the theme's hide, runs <paramref name="themeWait"/> for
    /// exactly its reported length or <paramref name="stockFade"/> when the theme has none, then
    /// calls <paramref name="unbind"/>, <paramref name="teardown"/> and <paramref name="destroy"/>
    /// in that order, in the frame the motion ends. Reduce Motion skips the cue and content callback;
    /// the shell's stockFade callback then snaps without waiting.
    /// </summary>
    internal static IEnumerator Close(
        Func<int, float> playCue,
        Func<IEnumerator> stockFade,
        Func<float, IEnumerator> themeWait,
        Action unbind,
        Action teardown,
        Action destroy,
        bool reduceMotion = false,
        Action stockMotion = null)
    {
        if (!reduceMotion) stockMotion?.Invoke();
        float hideSeconds = reduceMotion ? 0f : playCue(OptionalHudSurfaces.CueHide);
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
