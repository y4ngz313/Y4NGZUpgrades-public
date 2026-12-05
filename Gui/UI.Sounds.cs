using System;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Y4NGZUpgrades.Gui;

internal static partial class UI
{
    // - Sound effects -
    //
    // Every clip here is resolved from a *typed field on a known vanilla
    // component*. Nothing is ever picked by scanning the loaded AudioClip set
    // by name: Resources.FindObjectsOfTypeAll<AudioClip>() reaches every clip
    // every other installed mod has loaded, and matching on generic substrings
    // hands our UI whatever they happened to name their assets.
    // loaforc-FacilityMeltdown names its announcement lines warning1..warning4,
    // which matched the old "warning" deny substring - so a cannot-afford press
    // played the meltdown voice line instead of a blip (#216).
    //
    // Every clip reference below is a UnityEngine.Object, so it can be
    // *fake-null*: alive to C#, destroyed to Unity. `??`, `?.` and `!= null`
    // patterns that bypass or invert Unity's overloaded operator are avoided
    // throughout - go through Live() instead.
    private static AudioClip _hoverClip;
    private static AudioClip _confirmClip;
    private static AudioClip _denyClip;
    private static AudioClip _closeClip;

    // Set once every slot is filled *and* the confirm slot holds the terminal's
    // own buy clip, which is the best available confirmation and may not exist
    // yet on the first attempt.
    private static bool  _soundResolved;
    private static bool  _confirmFromTerminal;
    private static float _nextSoundResolveTime;

    // Resolving touches FindObjectOfType and reflection, and the deny path is
    // the one players mash. Until everything resolves, retry at most this often
    // rather than on every click.
    private const float SoundResolveInterval = 5f;

    private static Terminal  _terminal;
    private static FieldInfo _terminalBuyField;
    private static bool      _terminalBuyFieldSearched;

    /// <summary>
    /// Unity-lifetime-aware liveness test. A destroyed <c>AudioClip</c> is
    /// non-null to C# but null to Unity; this goes through Unity's overloaded
    /// operator so both cases read as dead.
    /// </summary>
    private static bool Live(AudioClip clip) => !(clip == null);

    private static AudioClip FirstLive(AudioClip a, AudioClip b, AudioClip c)
    {
        if (Live(a)) return a;
        if (Live(b)) return b;
        if (Live(c)) return c;
        return null;
    }

    private static void ResolveSounds()
    {
        // A latched set can still go stale: the clips are owned by scene
        // objects, so a scene transition can destroy them out from under the
        // cache. Re-resolve rather than playing nothing forever.
        if (_soundResolved)
        {
            if (Live(_denyClip) && Live(_closeClip) && Live(_hoverClip) && Live(_confirmClip))
                return;

            _soundResolved = false;
            _confirmFromTerminal = false;
            _nextSoundResolveTime = 0f;
        }

        if (!Live(_denyClip))    _denyClip    = null;
        if (!Live(_closeClip))   _closeClip   = null;
        if (!Live(_hoverClip))   _hoverClip   = null;
        if (!Live(_confirmClip)) _confirmClip = null;

        float now = Time.unscaledTime;
        if (now < _nextSoundResolveTime) return;
        _nextSoundResolveTime = now + SoundResolveInterval;

        // ShipBuildModeManager owns the vanilla UI blip bank: denyPlacementSFX
        // is the refusal buzz the game itself plays when a placement is
        // rejected, which is exactly the semantics of a refused purchase.
        var build = ShipBuildModeManager.Instance;
        if (!(build == null))
        {
            if (!Live(_denyClip))    _denyClip    = build.denyPlacementSFX;
            if (!Live(_closeClip))   _closeClip   = build.cancelPlacementSFX;
            if (!Live(_hoverClip))   _hoverClip   = build.beginPlacementSFX;
            if (!Live(_confirmClip)) _confirmClip = build.storeItemSFX;
        }

        // The terminal's own buy sound is the better confirmation, so it keeps
        // being attempted until it lands - otherwise the placement blip that
        // filled the slot above would latch it shut forever.
        if (!_confirmFromTerminal)
        {
            AudioClip terminalBuy = FindTerminalBuyClip();
            if (Live(terminalBuy))
            {
                _confirmClip = terminalBuy;
                _confirmFromTerminal = true;
            }
        }

        // Whatever did resolve covers the slots that did not. A refused click
        // must never be silent - the wrong blip is a papercut, no feedback at
        // all reads as the button being broken.
        if (!Live(_denyClip))    _denyClip    = FirstLive(_closeClip, _hoverClip, _confirmClip);
        if (!Live(_closeClip))   _closeClip   = FirstLive(_hoverClip, _denyClip, _confirmClip);
        if (!Live(_hoverClip))   _hoverClip   = FirstLive(_closeClip, _denyClip, _confirmClip);
        if (!Live(_confirmClip)) _confirmClip = FirstLive(_hoverClip, _closeClip, _denyClip);

        _soundResolved = _confirmFromTerminal
            && Live(_denyClip) && Live(_closeClip) && Live(_hoverClip);
    }

    /// <summary>
    /// One shared Terminal reference; re-found only once the cached one has
    /// been destroyed.
    /// </summary>
    private static Terminal GetTerminal()
    {
        if (_terminal == null)
            _terminal = Object.FindObjectOfType<Terminal>();
        return _terminal;
    }

    /// <summary>
    /// Terminal-owned lookup for the purchase "ka-ching": a typed AudioClip
    /// field named buy/purchase first, then the Terminal's own
    /// <c>syncedAudios</c> array. Name matching inside <c>syncedAudios</c> is
    /// safe because that array only ever holds the Terminal prefab's own
    /// clips - it is not a global search. The reflection lookup runs once per
    /// process; the array walk runs at most once per throttled resolve pass.
    /// </summary>
    private static AudioClip FindTerminalBuyClip()
    {
        Terminal terminal = GetTerminal();
        if (terminal == null) return null;

        if (!_terminalBuyFieldSearched)
        {
            _terminalBuyFieldSearched = true;
            foreach (var f in typeof(Terminal).GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (f.FieldType != typeof(AudioClip)) continue;
                string fieldName = f.Name;
                if (fieldName.IndexOf("buy", StringComparison.OrdinalIgnoreCase) >= 0
                    || fieldName.IndexOf("purchase", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _terminalBuyField = f;
                    break;
                }
            }
        }

        if (_terminalBuyField != null
            && _terminalBuyField.GetValue(terminal) is AudioClip fieldClip
            && Live(fieldClip))
            return fieldClip;

        AudioClip[] synced = terminal.syncedAudios;
        if (synced != null)
        {
            foreach (AudioClip c in synced)
            {
                if (!Live(c)) continue;
                string clipName = c.name;
                if (clipName.IndexOf("purchase", StringComparison.OrdinalIgnoreCase) >= 0
                    || clipName.IndexOf("buy", StringComparison.OrdinalIgnoreCase) >= 0
                    || clipName.IndexOf("cash", StringComparison.OrdinalIgnoreCase) >= 0)
                    return c;
            }
        }

        return null;
    }

    public static void PlayHover()   { ResolveSounds(); PlayClip(_hoverClip, 0.55f, _closeClip); }
    public static void PlayConfirm() { ResolveSounds(); PlayClip(_confirmClip, 0.7f, _hoverClip); }

    /// <summary>
    /// The refusal buzz. <see cref="MenuAudio.PlayDeny"/> is the call every
    /// purchase-refusal path should use; this is its vanilla-derived fallback.
    /// Returns false when nothing vanilla-owned had resolved yet, so the
    /// caller can cover the gap rather than leave the click silent.
    /// </summary>
    public static bool PlayDeny()    { ResolveSounds(); return PlayClip(_denyClip, 0.6f, _closeClip); }

    /// <summary>Closing/backing out - not a refusal.</summary>
    public static void PlayClose()   { ResolveSounds(); PlayClip(_closeClip, 0.6f, _hoverClip); }

    /// <summary>
    /// The confirmation "ka-ching". Same clip and resolution path as
    /// <see cref="PlayConfirm"/> - kept as its own name because the authored
    /// bank in <see cref="MenuAudio"/> distinguishes the two.
    /// </summary>
    public static void PlayPurchase() => PlayConfirm();

    // Callers resolve first, then pass the field - resolving here would be too
    // late, since the arguments are already evaluated.
    private static bool PlayClip(AudioClip clip, float volume, AudioClip fallback = null)
    {
        AudioClip chosen = Live(clip) ? clip : fallback;
        if (!Live(chosen)) return false;

        HUDManager hud = HUDManager.Instance;
        if (hud == null || hud.UIAudio == null) return false;

        hud.UIAudio.PlayOneShot(chosen, volume);
        return true;
    }
}
