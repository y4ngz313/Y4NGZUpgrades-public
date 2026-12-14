using System.Collections;
using System.Reflection;
using UnityEngine;
using Y4NGZUpgrades.UITheme;
using Object = UnityEngine.Object;

namespace Y4NGZUpgrades.Gui;

// Owns root fade, cursor restoration and teardown. The Animator owns section fades; stock content
// settles only when no theme attachment is bound.
public partial class MenuController : MonoBehaviour
{
    private GameObject    _root;
    private RectTransform _rootRt;
    private RectTransform _panelRt;
    private Animator      _shellAnimator;
    private CanvasGroup   _rootGroup;
    // Panel/BodyShell's five view groups (EmployeeFile, List, Detail, Trade, PlayerLevel), keyed by SectionSwitch.
    private CanvasGroup[] _viewGroups;
    private bool          _closing;
    private bool          _tearingDown;
    private bool          _hudSurfaceThemed;
    private Coroutine     _closeCoroutine;
    private readonly PlayerMenuRootFade _rootFade = new PlayerMenuRootFade();
    private int           _frameOpenedOn = -1;
    // The local player's isPlayerDead as last seen; the menu closes only when it turns true.
    private bool          _playerWasDead;

    // Set while our menu is open so QuickMenuManager.OpenQuickMenu patch can
    // suppress the vanilla pause menu without affecting other callers.
    public static bool IsOpen;
    private static TMPro.TextMeshProUGUI _heldCursorTip;
    private static bool _cursorTipWasEnabled;

    private static void HoldCursorTip()
    {
        var player = StartOfRound.Instance?.localPlayerController;
        var tip = player != null ? player.cursorTip : null;
        if (tip == null) return;
        if (!ReferenceEquals(_heldCursorTip, tip))
        {
            _heldCursorTip = tip;
            _cursorTipWasEnabled = tip.enabled;
        }
        tip.enabled = false;
    }

    // PlayerMenuShell's section layer remains independent of the code-driven root alpha.
    private const int SectionLayer = 1;
    private static readonly int SectionIdleHash = Animator.StringToHash("SectionIdle");

    public void Init(GameObject root, Animator shellAnimator, RectTransform panel, CanvasGroup[] viewGroups)
    {
        _root          = root;
        _rootRt        = root.GetComponent<RectTransform>();
        _rootGroup     = root.GetComponent<CanvasGroup>();
        if (_rootGroup != null) _rootGroup.alpha = 0f;
        _panelRt       = panel;
        _shellAnimator = shellAnimator;
        _viewGroups    = viewGroups;
        _hudSurfaceThemed = PurchaseMenu.IsHudSurfaceThemed;

        IsOpen         = true;
        _frameOpenedOn = Time.frameCount;
        var player     = StartOfRound.Instance?.localPlayerController;
        _playerWasDead = player != null && player.isPlayerDead;
        HoldCursorTip();
    }

    /// <summary>
    /// Starts the root fade and content cue after the first section is built. The shell still takes
    /// its Open trigger; LateUpdate owns alpha regardless of which Visibility key it samples.
    /// </summary>
    internal void PlayOpen()
    {
        if (_closing || _superseded) return;
        bool reduce = Plugin.ReduceMenuMotion?.Value ?? false;
        _rootFade.Begin(true, _rootGroup != null ? _rootGroup.alpha : 0f, reduce, Time.frameCount);
        if (_rootGroup != null) _rootGroup.alpha = _rootFade.Alpha;
        PlayerMenuBinder.SetReduceMotion(_shellAnimator, reduce);
        PlayerMenuThemeMotion.PlayIntro(PurchaseMenu.PlayHudSurfaceCue, reduce, () => BeginStockMotion(true));
        PlayerMenuBinder.FireOpen(_shellAnimator);
        ApplyMenuScale();
    }

    // ESC closes the menu and suppresses the vanilla pause menu for the same
    // press (via the QuickMenuManager.OpenQuickMenu Harmony prefix).
    // P also closes - so pressing P twice toggles the menu, matching how
    // inventory-style menus usually work. Bug #7.
    private void Update()
    {
        if (_superseded || _tearingDown) return;
        if (_closing)
        {
            if (UpgradeInput.WasPressed(Plugin.Keybinds?.PurchaseMenu) && !SafeIsTextInputFocused())
                CancelClose();
            return;
        }

        // Dying closes the menu at once, the same way ESC does. A menu opened while already dead
        // (spectating) stays usable, as it always was.
        var player = StartOfRound.Instance?.localPlayerController;
        bool playerDead = player != null && player.isPlayerDead;
        bool justDied = playerDead && !_playerWasDead;
        _playerWasDead = playerDead;
        if (justDied)
        {
            CloseMenu();
            return;
        }

        // Guard: Keybinds.PurchaseMenu.performed fires and creates this
        // MonoBehaviour in the same frame as the first Update call.
        // wasPressedThisFrame for P is still true that frame, so without this
        // guard the menu would open and immediately close on the same press.
        if (Time.frameCount == _frameOpenedOn) return;

        // Close is a dedicated InputUtils action. The player-menu toggle only closes when a text
        // field does not own the press, matching the old P behavior while allowing both controls
        // to be rebound from the normal controls screen.
        bool typing = SafeIsTextInputFocused();

        IngameKeybinds keybinds = Plugin.Keybinds;
        ApplyMenuScale();
        PlayerMenuBinder.SetReduceMotion(_shellAnimator, Plugin.ReduceMenuMotion?.Value ?? false);
        PurchaseMenu.TickAppearanceState();
        // A perk-unlock notice leaves with any menu key; that key still does its job below.
        PurchaseMenu.TickNoticePopup();
        bool closePressed = UpgradeInput.WasPressed(keybinds?.PlayerMenuClose);
        // ESC order: an open theme dropdown, then a modal notice, then the menu itself.
        if (closePressed && PurchaseMenu.DismissThemeDropdown())
            return;
        if (closePressed && PurchaseMenu.DismissModalPopup())
            return;

        // A modal notice holds the menu toggle too; HandleKeyboardNavigation gives it ENTER.
        if (!PurchaseMenu.ModalPopupOpen
            && (closePressed || (!typing && UpgradeInput.WasPressed(keybinds?.PurchaseMenu))))
        {
            CloseMenu();
            return;
        }

        // Everything else the controls do inside the menu (#255). Gated on this component
        // existing at all, which is exactly "the menu is open", so chat and terminal input never
        // share a press with it. A persistent fault is logged once instead of flooding Update.
        try
        {
            PurchaseMenu.ObserveMouseActivity();
            PurchaseMenu.HandleKeyboardNavigation();
        }
        catch (System.Exception e) { LogKeyboardFaultOnce(e); }
    }

    // One HUD theme refresh per frame at most, after every view rebuild of the frame (#1523); the
    // footer's [WHEEL] SCROLL follows the laid-out list (#655); host catalog changes repaint once (#806).
    // The shell follows its Panel's width after the catalog repaint, before the footer and the theme read it.
    private void LateUpdate()
    {
        if (_superseded || _tearingDown) return;
        HoldCursorTip();
        _rootFade.Advance(Time.unscaledDeltaTime, Time.frameCount, Plugin.ReduceMenuMotion?.Value ?? false);
        if (_rootGroup != null) _rootGroup.alpha = _rootFade.Alpha;
        TickStockMotion();
        if (_closing) return;
        RestAtAuthoredAlpha();
        // #1523 (S2): re-asserted every frame, after vanilla's HUDManager lerp in Update, so it wins the
        // frame; also follows Y4NGZUI's setting turning off while the menu is open.
        OptionalStationHudHold.Observe(true);
        PurchaseMenu.FlushCatalogRedraw();
        PurchaseMenu.TickTierBarrier();
        PurchaseMenu.ReflowToPanelWidth();
        PurchaseMenu.RefreshFooterScroll();
        PurchaseMenu.FlushHudSurface();
    }

    // SectionIdle's constant alpha may not land after a transition; restore the active views at rest.
    private void RestAtAuthoredAlpha()
    {
        bool viewBelow = AnyViewBelowOpaque();
        if (!viewBelow || !PlayerMenuBinder.CanDrive(_shellAnimator)) return;
        if (!viewBelow || !RestsIn(SectionLayer, SectionIdleHash)) return;
        for (int i = 0; i < _viewGroups.Length; i++)
        {
            CanvasGroup group = _viewGroups[i];
            if (group != null && group.alpha < 1f) group.alpha = 1f;
        }
    }

    private bool AnyViewBelowOpaque()
    {
        if (_viewGroups == null) return false;
        for (int i = 0; i < _viewGroups.Length; i++)
        {
            CanvasGroup group = _viewGroups[i];
            if (group != null && group.alpha < 1f) return true;
        }
        return false;
    }

    private bool RestsIn(int layer, int stateHash) =>
        !_shellAnimator.IsInTransition(layer)
        && _shellAnimator.GetCurrentAnimatorStateInfo(layer).shortNameHash == stateHash;

    // Keyed by exception text rather than count so a second, different fault is
    // still reported. Static: the set outlives any single menu instance.
    private static readonly System.Collections.Generic.HashSet<string> _loggedKeyboardFaults =
        new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);

    private static bool SafeIsTextInputFocused()
    {
        try { return PurchaseMenu.IsTextInputFocused(); }
        catch (System.Exception e) { LogKeyboardFaultOnce(e); return false; }
    }

    private static void LogKeyboardFaultOnce(System.Exception e)
    {
        if (e == null) return;
        string signature = e.GetType().FullName + "|" + e.Message + "|" + e.StackTrace;
        if (!_loggedKeyboardFaults.Add(signature)) return;
        Plugin.CustomLogger?.LogError($"[PMenu] Keyboard navigation failed: {e}");
    }

    // Safety net for #237: AnimateClose clears the vanilla latch only after the
    // Close clip, so a close interrupted before then (teleport, scene unload
    // destroying the root) would strand quickMenuManager.isMenuOpen and leave
    // vanilla input blocked. This runs on every teardown route; the in-coroutine
    // clear stays, and clearing an already-clear flag is a no-op.
    private void OnDisable()
    {
        _tearingDown = true;
        StopAllCoroutines();
        _closeCoroutine = null;
        RestoreContent();
        if (_superseded) return;
        // A root destroyed without the close (teleport, scene unload) restores the
        // stock view first too; a root already unbound by the close is ignored.
        PurchaseMenu.UnbindHudSurface(_root);
        try { ReleaseVanillaMenuLatch(); } catch { }
        IsOpen = false;
        // Only this root's views: a newer menu may already own the statics.
        if (PurchaseMenu.IsShellRoot(_root))
        {
            PlayerMenuPrewarm.Forget();
            PurchaseMenu.HideEmployeePreview();
            PurchaseMenu.ReleaseViews();
        }
    }

    // A theme rebuild replaces this controller while the menu stays open, so the
    // replacement owns the vanilla latch and IsOpen; this teardown must not clear them.
    private bool _superseded;

    internal void Supersede() { StopAllCoroutines(); _closeCoroutine = null; RestoreContent(); _superseded = true; }

    private void ReleaseVanillaMenuLatch()
    {
        // #1523 (S2): the instant release of the station HUD hold rides the latch release, so every
        // teardown route (finished close, death, interrupted close, destroyed root) ends it; a no-op
        // unless the bridge holds. The superseded OnDisable never gets here: its replacement
        // re-claims the same holder in OpenCursor.
        OptionalStationHudHold.ReleaseNow();
        if (_heldCursorTip != null) _heldCursorTip.enabled = _cursorTipWasEnabled && !_hudSurfaceThemed;
        _heldCursorTip = null;
        var player = StartOfRound.Instance?.localPlayerController;
        if (player != null && player.quickMenuManager != null)
            player.quickMenuManager.isMenuOpen = false;
    }

    // The scale is set on the shell's Panel when the menu is built; this keeps it
    // correct if the Menu Scale setting or the screen size changed since.
    private void ApplyMenuScale()
    {
        if (_panelRt != null)
            _panelRt.localScale = Vector3.one * PurchaseMenu.FittedMenuScale(_rootRt, _panelRt);
    }

    public void CloseMenu()
    {
        if (_closing || _superseded || _tearingDown) return;
        _closing = true;
        PurchaseMenu.CancelSuitComparison();
        PurchaseMenu.SnapTierBarrier();
        _rootFade.Begin(false, _rootGroup != null ? _rootGroup.alpha : 1f,
            Plugin.ReduceMenuMotion?.Value ?? false, Time.frameCount);
        if (_rootGroup != null) _rootGroup.alpha = _rootFade.Alpha;
        // Owned here rather than on the X button so ESC and P close with the
        // same sound, and so no path can play it twice.
        MenuAudio.PlayExit();
        // #1523 (S2): the close begins, so the HUD fades back with the close animation.
        OptionalStationHudHold.Observe(false);
        PurchaseMenu.HideTooltip();
        _closeCoroutine = StartCoroutine(AnimateClose());
    }

    internal void CancelClose()
    {
        if (!_closing || _tearingDown || _superseded) return;
        if (_closeCoroutine != null) StopCoroutine(_closeCoroutine);
        _closeCoroutine = null;
        _closing = false;
        _frameOpenedOn = Time.frameCount;
        OptionalStationHudHold.Observe(true);
        PlayOpen();
    }

    // Hide cue, then the theme's wait or the shell's Close clip, then the theme restores the stock
    // view before teardown. Reduce Motion skips the cue and snaps the shell.
    private IEnumerator AnimateClose()
    {
        return PlayerMenuThemeMotion.Close(
            PurchaseMenu.PlayHudSurfaceCue,
            PlayCloseClip,
            WaitRealtime,
            () => { _tearingDown = true; RestoreContent(); PurchaseMenu.UnbindHudSurface(_root); },
            FinishClose,
            () =>
            {
                if (_root != null) Object.Destroy(_root);
                PlayerMenuPrewarm.AfterClose();
            },
            Plugin.ReduceMenuMotion?.Value ?? false,
            () => BeginStockMotion(false));
    }

    // The Animator still takes its close trigger, but teardown waits for the code-driven alpha.
    private IEnumerator PlayCloseClip()
    {
        bool reduce = Plugin.ReduceMenuMotion?.Value ?? false;
        PlayerMenuBinder.SetReduceMotion(_shellAnimator, reduce);
        PlayerMenuBinder.FireClose(_shellAnimator);
        while (_rootFade.Running) yield return null;
    }

    private IEnumerator WaitRealtime(float seconds)
    {
        for (float t = 0f; t < seconds || _rootFade.Running; t += Mathf.Min(Time.unscaledDeltaTime, PlayerMenuRootFade.MaxStepSeconds))
            yield return null;
    }

    private void FinishClose()
    {
        PlayerMenuPrewarm.Forget();
        try
        {
            ReleaseVanillaMenuLatch();
            Cursor.visible   = false;
            Cursor.lockState = CursorLockMode.Locked;
        }
        catch { }

        IsOpen = false;
        // If TooManyEmotes' preview rig was running for our PLAYER COSMETICS
        // emote tab, halt it so the camera doesn't keep rendering after close.
        InvokePurchaseMenuStatic("StopEmotePreview");
        // Hide the persistent employee preview rig and release its render texture and the suit card
        // pictures; the next open reuses the rig and its figure.
        InvokePurchaseMenuStatic("HideEmployeePreview");
        // The keyboard focus list is `readonly` and so invisible to the
        // reflective sweep below; it holds Buttons on the root about to be
        // destroyed, so it has to be emptied explicitly.
        try { PurchaseMenu.ClearKeyboardFocus(); } catch { }
        // The prefab views are plain C# objects, also invisible to the sweep.
        try { PurchaseMenu.ReleaseViews(); } catch { }
        ClearPurchaseMenuStatics();
    }

    internal void ReleaseForLobby()
    {
        _tearingDown = true;
        StopAllCoroutines();
        _closeCoroutine = null;
        RestoreContent();
        FinishClose();
    }

    private static readonly System.Collections.Generic.HashSet<string> _warnedPurchaseMenuCalls =
        new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);

    // Calls a static PurchaseMenu method by name. The lookup is by string, so a rename or a move
    // to another type must not pass silently: the preview camera and emote audio would keep
    // running after close. One warning per method per session; the exception goes to debug.
    private static void InvokePurchaseMenuStatic(string methodName)
    {
        System.Exception failure = null;
        try
        {
            MethodInfo method = typeof(PurchaseMenu)
                .GetMethod(methodName, BindingFlags.Static | BindingFlags.NonPublic);
            if (method != null)
            {
                method.Invoke(null, null);
                return;
            }
        }
        catch (System.Exception e)
        {
            failure = e;
        }

        if (_warnedPurchaseMenuCalls.Add(methodName))
            Plugin.CustomLogger?.LogWarning(
                $"[Y4NGZMenu] PurchaseMenu.{methodName} did not run on close; the preview may keep running.");
        if (failure != null)
            Plugin.CustomLogger?.LogDebug($"[Y4NGZMenu] PurchaseMenu.{methodName} failed: {failure}");
    }

    // Null out static UnityObject fields AND the object-typed selection
    // trackers on PurchaseMenu so the next open rebuilds from scratch
    // rather than pointing at destroyed GOs or stale emote selections.
    private static readonly string[] _objectFieldsToClear = new[]
    {
        "_selectedEmoteForPurchase",
        "_previewingEmote",
        "_selectedCosmeticForPurchase",
        "_selectedCosmeticLabel",
        "_selectedCosmeticTypeLabel",
    };

    // The preview rig survives a close for the next open. Its figure lives in a readonly field, which
    // the sweep below skips.
    private static readonly string[] _previewFieldsToPreserve = new[]
    {
        "_employeePreviewTexture",
        "_employeePreviewRoot",
        "_employeePreviewCamera",
        "_employeePreviewSpotlight",
        "_employeePreviewTicker",
        "_employeePreviewBakeMesh",
    };

    private static bool ShouldPreservePurchaseMenuStatic(string fieldName)
    {
        for (int i = 0; i < _previewFieldsToPreserve.Length; i++)
        {
            if (fieldName == _previewFieldsToPreserve[i])
                return true;
        }

        return false;
    }

    // Reflective, by field type and name, so a static field added to
    // PurchaseMenu is covered without touching this file - but only if it is
    // writable. `readonly` collections are skipped: PurchaseMenu's section
    // registry (`Sections`) is immutable and must survive, and its parallel
    // `_railItems` views are dropped by ReleaseViews and refilled by
    // BuildModeRail on the next build.
    internal static void ClearPurchaseMenuStatics()
    {
        var fields = typeof(PurchaseMenu).GetFields(
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

        foreach (var f in fields)
        {
            if (f.IsLiteral || f.IsInitOnly) continue;
            if (ShouldPreservePurchaseMenuStatic(f.Name)) continue;
            if (typeof(Object).IsAssignableFrom(f.FieldType))
            {
                f.SetValue(null, null);
                continue;
            }
            for (int i = 0; i < _objectFieldsToClear.Length; i++)
            {
                if (f.Name == _objectFieldsToClear[i])
                {
                    f.SetValue(null, null);
                    break;
                }
            }
        }
    }
}
