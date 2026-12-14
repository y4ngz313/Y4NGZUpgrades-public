using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Y4NGZUpgrades.Gui;

public partial class PurchaseMenu
{
    private static string _contentFocusKey;
    private static string _detailScrollOwner;
    private static float _detailScrollPosition = 1f;

    // -
    //  KEYBOARD FOCUS
    // -
    // The menu is built from raw Buttons wired to onClick and read by a
    // GraphicRaycaster; there is no uGUI Navigation graph and no EventSystem
    // selection, and turning either on would fight every custom hover/selected
    // visual in the menu. So the keyboard layer is its own thing: each view
    // registers the things it considers reachable, in reading order, tagged
    // with a (Row, Col) cell. W/S walks rows, A/D walks the cells inside one
    // row, ENTER invokes the same onClick a mouse click would.
    //
    // A view that is a plain list registers every item as its own row with
    // Col 0, so A/D are simply inert there. A view laid out as a grid (the
    // cosmetics cards) registers real cells. The PERKS and UPGRADES pages answer
    // W/A/S/D themselves first (TryMoveTreeFocus: the A9 cone rule on the drawn
    // tree, grid steps on the tile grids); their cells serve the inspector's walk.
    //
    // Focus is deliberately NOT selection. Clicking a skill node selects it and
    // repaints the inspector; focusing one only shows its ring. Because a click
    // usually rebuilds the whole view, the click handler re-focuses by key
    // rather than by index, which survives the list being replaced underneath.
    //
    // #1614: each focusable prefab carries its own KeyboardFocusRing, faded by
    // its Animator's Focus parameter; a target without one (PerformanceRow_)
    // shows focus through its onFocusChanged callback instead.
    private sealed class FocusTarget
    {
        /// <summary>Stable across rebuilds, so focus survives a purchase.</summary>
        public string Key;
        public RectTransform Rect;
        /// <summary>Null for a row that is readable but not actionable.</summary>
        public Button Button;
        public int Row;
        public int Col;
        /// <summary>Scroller to bring this target into view, or null.</summary>
        public ScrollRect Scroller;
        /// <summary>The target's own Animator (Focus, Purchased), or null.</summary>
        public Animator Animator;
        /// <summary>Told when the ring shows (true) or leaves (false), or null.</summary>
        public Action<bool> OnFocusChanged;
    }

    // Rebuilt wholesale by every view. `readonly` so MenuController's reflective
    // teardown leaves it alone; ClearFocusTargets owns emptying it, and
    // MenuController calls ClearKeyboardFocus() on close so nothing here
    // outlives the GameObjects it points at.
    private static readonly List<FocusTarget> _focusTargets = new List<FocusTarget>();
    private static int _focusIndex = -1;
    private static string _pendingFocusKey;
    // The target whose ring is showing, or null. Kept apart from _focusIndex: a click moves the
    // logical cursor but only keyboard activation may leave the ring visible.
    private static FocusTarget _ringTarget;
    private static bool _invokingFocusedButton;

    /// <summary>Drop every registered target and hide the ring. Called by each view before it rebuilds.</summary>
    private static void ClearFocusTargets()
    {
        if (_focusIndex >= 0 && _focusIndex < _focusTargets.Count)
            _pendingFocusKey = _focusTargets[_focusIndex].Key;

        HideFocusRing();
        HideTooltip();
        _focusTargets.Clear();
        _focusIndex = -1;
        _treeKeyRule = TreeKeyRule.None;
    }

    /// <summary>Teardown hook: every target belongs to a destroyed root.</summary>
    internal static void ClearKeyboardFocus()
    {
        _focusTargets.Clear();
        _focusIndex = -1;
        _pendingFocusKey = null;
        _ringTarget = null;
        _invokingFocusedButton = false;
    }

    private static void RegisterFocusTarget(
        string key, RectTransform rect, Button button, int row, int col, ScrollRect scroller,
        Action<bool> onFocusChanged = null)
    {
        if (rect == null) return;

        _focusTargets.Add(new FocusTarget
        {
            Key = key,
            Rect = rect,
            Button = button,
            Row = row,
            Col = col,
            Scroller = scroller,
            Animator = rect.GetComponent<Animator>(),
            OnFocusChanged = onFocusChanged
        });

        // Mouse and keyboard share one cursor: clicking an item moves focus to
        // it. Captured by key, not index, because the click frequently rebuilds
        // the view and replaces _focusTargets before this listener runs.
        if (button != null)
        {
            string capturedKey = key;
            button.onClick.AddListener(() =>
            {
                if (!_invokingFocusedButton)
                    SetActiveInputDevice(PlayerMenuInputDevice.Mouse);
                FocusByKey(capturedKey, scrollIntoView: false);
                if (!_invokingFocusedButton)
                    HideFocusRing();
            });
        }
    }

    /// <summary>Restore focus onto the same item after a view rebuilt itself.</summary>
    private static void CommitFocusTargets()
    {
        if (string.IsNullOrEmpty(_pendingFocusKey))
            return;

        string key = _pendingFocusKey;
        _pendingFocusKey = null;
        FocusByKey(key, scrollIntoView: _invokingFocusedButton);
        // A catalog redraw can re-sort the focused tile out of the grid's viewport (the host raised its Cost),
        // and LateUpdate is never inside a key press: show the restored focus whatever the flag says. The
        // offset moves only when the tile is outside the viewport; the wheel never reaches this path.
        if (_catalogRedrawFallback)
            ScrollTileIntoView(key);
    }

    private static void FocusByKey(string key, bool scrollIntoView)
    {
        if (string.IsNullOrEmpty(key))
            return;

        int index = FindFocusTarget(key);
        if (index >= 0)
        {
            SetFocusIndex(index, scrollIntoView);
            return;
        }

        // The item is not on screen (yet). Remember it so the next rebuild lands
        // focus back where the player left it.
        _pendingFocusKey = key;
    }

    private static void SetFocusIndex(int index, bool scrollIntoView)
    {
        if (index < 0 || index >= _focusTargets.Count)
        {
            _focusIndex = -1;
            HideFocusRing();
            WriteFooterHint();
            return;
        }

        _focusIndex = index;
        FocusTarget target = _focusTargets[index];
        if (_activeInputDevice == PlayerMenuInputDevice.Keyboard || _invokingFocusedButton)
            ShowFocusRing(target);
        if (scrollIntoView)
            ScrollFocusIntoView(target);
        WriteFooterHint();
    }

    private static void ShowFocusRing(FocusTarget target)
    {
        if (!ReferenceEquals(_ringTarget, target))
            HideFocusRing();
        _ringTarget = target;
        SetTargetFocus(target, true);
    }

    private static void HideFocusRing()
    {
        FocusTarget shown = _ringTarget;
        if (shown == null) return;
        _ringTarget = null;
        SetTargetFocus(shown, false);
    }

    // Hover is the Button's ColorTint; focus is the item's ring, driven only through its Animator.
    private static void SetTargetFocus(FocusTarget target, bool focused)
    {
        if (target.Rect == null) return;
        PlayerMenuBinder.SetFocus(target.Animator, focused);
        target.OnFocusChanged?.Invoke(focused);
    }

    private static void ScrollFocusIntoView(FocusTarget target)
    {
        if (ScrollTileIntoView(target?.Key)) return;
        ScrollRect sr = target?.Scroller;
        if (sr == null || target.Rect == null) return;
        if (sr is MenuScrollRect menuScroll) menuScroll.CancelPendingRestore();

        RectTransform content = sr.content;
        RectTransform viewport = sr.viewport;
        if (content == null || viewport == null) return;

        float contentHeight = content.rect.height;
        float viewHeight = viewport.rect.height;
        float scrollable = contentHeight - viewHeight;
        if (scrollable <= 1f) return;

        Vector3 worldCenter = target.Rect.TransformPoint(target.Rect.rect.center);
        Vector2 localCenter = content.InverseTransformPoint(worldCenter);
        float fromTop = content.rect.yMax - localCenter.y;
        float desiredTop = Mathf.Clamp(fromTop - viewHeight * 0.5f, 0f, scrollable);
        sr.verticalNormalizedPosition = 1f - desiredTop / scrollable;
    }

    /// <summary>
    /// Polled once per frame by <see cref="MenuController"/> while the menu is
    /// open. Nothing here runs when the menu is closed, so it cannot race the
    /// vanilla chat box or the terminal for a keypress.
    /// </summary>
    internal static void HandleKeyboardNavigation()
    {
        if (_root == null) return;
        // BepInEx's F1 ConfigurationManager draws its own text boxes over us. While one has the
        // caret, character keys are text, not commands.
        if (IsTextInputFocused()) return;

        IngameKeybinds keybinds = Plugin.Keybinds;
        // A modal notice holds every menu key; ENTER dismisses it as its OK button would.
        // MenuController has already given it ESC.
        if (ModalPopupOpen)
        {
            if (UpgradeInput.WasPressed(keybinds?.PlayerMenuSelect))
                DismissModalPopup();
            return;
        }

        if (UpgradeInput.WasPressed(keybinds?.PlayerMenuInspector))
        {
            SetActiveInputDevice(PlayerMenuInputDevice.Keyboard);
            ToggleInspectorFocus();
            return;
        }
        if (UpgradeInput.WasPressed(keybinds?.PlayerMenuPreviousSection))
        {
            SetActiveInputDevice(PlayerMenuInputDevice.Keyboard);
            CycleSection(-1);
            return;
        }
        if (UpgradeInput.WasPressed(keybinds?.PlayerMenuNextSection))
        {
            SetActiveInputDevice(PlayerMenuInputDevice.Keyboard);
            CycleSection(1);
            return;
        }
        if (UpgradeInput.WasPressed(keybinds?.PlayerMenuUp))
        {
            SetActiveInputDevice(PlayerMenuInputDevice.Keyboard);
            MoveFocus(0, -1);
            return;
        }
        if (UpgradeInput.WasPressed(keybinds?.PlayerMenuDown))
        {
            SetActiveInputDevice(PlayerMenuInputDevice.Keyboard);
            MoveFocus(0, 1);
            return;
        }
        if (UpgradeInput.WasPressed(keybinds?.PlayerMenuLeft))
        {
            SetActiveInputDevice(PlayerMenuInputDevice.Keyboard);
            MoveFocus(-1, 0);
            return;
        }
        if (UpgradeInput.WasPressed(keybinds?.PlayerMenuRight))
        {
            SetActiveInputDevice(PlayerMenuInputDevice.Keyboard);
            MoveFocus(1, 0);
            return;
        }
        if (UpgradeInput.WasPressed(keybinds?.PlayerMenuSelect))
        {
            SetActiveInputDevice(PlayerMenuInputDevice.Keyboard);
            ActivateFocusedTarget();
        }
    }

    /// <summary>
    /// <paramref name="dx"/> walks cells inside the focused row;
    /// <paramref name="dy"/> walks rows, keeping the column as close as the
    /// destination row allows. Both wrap.
    /// </summary>
    private static void MoveFocus(int dx, int dy)
    {
        if (_focusTargets.Count == 0) return;
        if (TryMoveTreeFocus(dx, dy)) return;

        if (_focusIndex < 0 || _focusIndex >= _focusTargets.Count)
        {
            MenuAudio.PlayNav();
            SetFocusIndex(FindFirstTargetOfEdgeRow(last: dy < 0), scrollIntoView: true);
            return;
        }

        FocusTarget current = _focusTargets[_focusIndex];
        int next = dy != 0
            ? FindTargetInAdjacentRow(current, dy)
            : FindTargetInSameRow(current, dx);

        if (next < 0 || next == _focusIndex) return;

        MenuAudio.PlayNav();
        SetFocusIndex(next, scrollIntoView: true);
    }

    // The first registered target of the top row, or of the bottom row when <paramref name="last"/>.
    private static int FindFirstTargetOfEdgeRow(bool last)
    {
        bool restrictPane = string.Equals(location, nameof(showEmployeeFile), StringComparison.Ordinal);
        int start = -1;
        for (int i = 0; i < _focusTargets.Count; i++)
        {
            if (restrictPane && IsInspectorFocusKey(_focusTargets[i].Key))
                continue;
            start = i;
            break;
        }
        if (start < 0)
            start = 0;

        int edgeRow = _focusTargets[start].Row;
        for (int i = start + 1; i < _focusTargets.Count; i++)
        {
            if (restrictPane && IsInspectorFocusKey(_focusTargets[i].Key))
                continue;
            int row = _focusTargets[i].Row;
            if (last ? row > edgeRow : row < edgeRow)
                edgeRow = row;
        }
        for (int i = 0; i < _focusTargets.Count; i++)
        {
            if (restrictPane && IsInspectorFocusKey(_focusTargets[i].Key))
                continue;
            if (_focusTargets[i].Row == edgeRow)
                return i;
        }
        return -1;
    }

    private static int FindTargetInSameRow(FocusTarget current, int dx)
    {
        if (dx == 0) return -1;

        int best = -1;
        int bestCol = 0;
        int wrap = -1;
        int wrapCol = 0;
        for (int i = 0; i < _focusTargets.Count; i++)
        {
            FocusTarget candidate = _focusTargets[i];
            if (candidate.Row != current.Row || candidate.Col == current.Col) continue;

            bool forward = candidate.Col > current.Col;
            if (forward == (dx > 0))
            {
                // Nearest cell in the travel direction.
                if (best < 0 || Mathf.Abs(candidate.Col - current.Col) < Mathf.Abs(bestCol - current.Col))
                {
                    best = i;
                    bestCol = candidate.Col;
                }
            }
            else if (wrap < 0
                || (dx > 0 ? candidate.Col < wrapCol : candidate.Col > wrapCol))
            {
                // Furthest cell the other way, for the wrap.
                wrap = i;
                wrapCol = candidate.Col;
            }
        }

        return best >= 0 ? best : wrap;
    }

    private static int FindTargetInAdjacentRow(FocusTarget current, int dy)
    {
        int targetRow = int.MinValue;
        int wrapRow = int.MinValue;
        bool hasTarget = false;
        bool hasWrap = false;
        bool restrictPane = string.Equals(location, nameof(showEmployeeFile), StringComparison.Ordinal);
        bool currentInInspector = IsInspectorFocusKey(current.Key);

        for (int i = 0; i < _focusTargets.Count; i++)
        {
            if (restrictPane && IsInspectorFocusKey(_focusTargets[i].Key) != currentInInspector)
                continue;
            int row = _focusTargets[i].Row;
            if (row == current.Row) continue;

            bool forward = row > current.Row;
            if (forward == (dy > 0))
            {
                if (!hasTarget
                    || Mathf.Abs(row - current.Row) < Mathf.Abs(targetRow - current.Row))
                {
                    targetRow = row;
                    hasTarget = true;
                }
            }
            else if (!hasWrap || (dy > 0 ? row < wrapRow : row > wrapRow))
            {
                wrapRow = row;
                hasWrap = true;
            }
        }

        if (!hasTarget)
        {
            if (!hasWrap) return -1;
            targetRow = wrapRow;
        }

        int best = -1;
        int bestDistance = int.MaxValue;
        for (int i = 0; i < _focusTargets.Count; i++)
        {
            if (restrictPane && IsInspectorFocusKey(_focusTargets[i].Key) != currentInInspector)
                continue;
            if (_focusTargets[i].Row != targetRow) continue;

            int distance = Mathf.Abs(_focusTargets[i].Col - current.Col);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }

        return best;
    }

    private static void RegisterInspectorAction(Button button, string id)
    {
        RegisterFocusTarget("inspector:" + id, button.GetComponent<RectTransform>(), button,
            10000, 0, null);
    }

    private static void ClearInspectorFocusTargets()
    {
        string key = _focusIndex >= 0 && _focusIndex < _focusTargets.Count ? _focusTargets[_focusIndex].Key : null;
        // The inspector's buttons are reused, so a ring left on one would stay lit.
        if (_ringTarget != null && IsInspectorFocusKey(_ringTarget.Key))
            HideFocusRing();
        _focusTargets.RemoveAll(x => IsInspectorFocusKey(x.Key));
        _focusIndex = key == null ? -1 : FindFocusTarget(key);
    }

    /// <summary>
    /// The selected menu size times Menu Scale, fitted to the live width with 20 canvas units of margin.
    /// Immersive already applies the size through its constant-pixel canvas scaler.
    /// </summary>
    internal static float FittedMenuScale(RectTransform canvasRect, RectTransform panel)
    {
        float factor = Y4NGZUpgrades.UITheme.OptionalPlayerMenuSizing.Instance.Factor;
        if (canvasRect == null || panel == null) return factor * MenuScale;
        Y4NGZUpgrades.UITheme.OptionalPlayerMenuSizing.Instance.ApplyWidth(panel);
        Vector2 canvas = canvasRect.rect.size;
        Vector2 size = panel.rect.size;
        CanvasScaler scaler = canvasRect.GetComponent<CanvasScaler>();
        return PlayerMenuScale.Fit(canvas.x, canvas.y, size.x, size.y, MenuScale, factor,
            scaler != null && scaler.uiScaleMode == CanvasScaler.ScaleMode.ConstantPixelSize);
    }

    private static float ScrollPosition(ScrollRect scroll)
        => ContentOverflows(scroll) ? scroll.verticalNormalizedPosition : 1f;

    // True when the scroll rect's content is taller than its viewport, i.e. the list really scrolls.
    private static bool ContentOverflows(ScrollRect scroll)
        => scroll != null && scroll.content != null && scroll.viewport != null &&
           scroll.content.rect.height > scroll.viewport.rect.height + 1f;

    private static void RestoreScroll(ScrollRect scroll, float position)
    {
        if (scroll is MenuScrollRect menuScroll) menuScroll.RestorePosition(position);
        else if (scroll != null) scroll.verticalNormalizedPosition = position;
    }
}
