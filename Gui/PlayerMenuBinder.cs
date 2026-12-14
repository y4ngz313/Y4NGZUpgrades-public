using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Y4NGZUpgrades.Gui;

// #1614: instantiates the authored player menu prefabs (PlayerMenuBundle) and prepares every instance
// the same way: plain ScrollRects become MenuScrollRect, labels get the runtime terminal font, static
// graphics are re-tinted from the live Palette. Animators are driven only through the helpers here;
// their clips own the shell, view, focus-ring and purchase-flash alphas.
internal static class PlayerMenuBinder
{
    internal const string ShellName = "Y4NGZMenu";

    private static readonly int OpenHash = Animator.StringToHash("Open");
    private static readonly int CloseHash = Animator.StringToHash("Close");
    private static readonly int SectionSwitchHash = Animator.StringToHash("SectionSwitch");
    private static readonly int ReduceMotionHash = Animator.StringToHash("ReduceMotion");
    private static readonly int FocusHash = Animator.StringToHash("Focus");
    private static readonly int PurchasedHash = Animator.StringToHash("Purchased");

    private static readonly List<TMP_Text> TextBuffer = new List<TMP_Text>();
    private static readonly List<ScrollRect> ScrollBuffer = new List<ScrollRect>();
    private static bool _warnedNoFont;

    /// <summary>
    /// Instantiates <c>PlayerMenuShell</c> at the scene root as <c>Y4NGZMenu</c> with the menu's canvas trio
    /// (overlay canvas at sort order 200, 1920x1080 ScaleWithScreenSize scaler, raycaster). Call only after
    /// the bundle's load steps succeeded. The staging parent is inactive until the shell is bound.
    /// </summary>
    internal static ShellView InstantiateShell(Transform parent)
    {
        GameObject instance = Object.Instantiate(RequirePrefab(PlayerMenuPaths.Shell.Address), parent, false);
        instance.name = ShellName;
        Canvas canvas = instance.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 200;
        canvas.pixelPerfect = true;
        CanvasScaler scaler = instance.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 1f;
        scaler.referencePixelsPerUnit = 100f;
        scaler.dynamicPixelsPerUnit = 100f;
        instance.AddComponent<GraphicRaycaster>();
        Prepare(instance, PlayerMenuPaths.Shell.Address);
        return new ShellView(instance.transform);
    }

    /// <summary>Instantiates the prefab at <paramref name="address"/> under <paramref name="parent"/>, prepares it and builds its view.</summary>
    internal static T Instantiate<T>(string address, Transform parent, Func<Transform, T> view)
    {
        GameObject instance = Object.Instantiate(RequirePrefab(address), parent, false);
        Prepare(instance, address);
        return view(instance.transform);
    }

    /// <summary>
    /// Readies a fresh instance before its view is built: swaps ScrollRects (so the view resolves
    /// MenuScrollRect), applies the runtime font, then tints from the live Palette. A null
    /// <paramref name="address"/> skips the tint: template clones inherit it from their template.
    /// </summary>
    internal static void Prepare(GameObject instance, string address)
    {
        if (instance == null) return;
        SwapScrollRects(instance);
        ApplyRuntimeFont(instance);
        if (address != null) PlayerMenuTint.Apply(instance.transform, address);
    }

    /// <summary>
    /// Gives every label under <paramref name="root"/> (inactive included) the game's terminal font and
    /// its material. Sizes, auto-size and wrapping stay as authored.
    /// </summary>
    internal static void ApplyRuntimeFont(GameObject root)
    {
        if (root == null) return;
        TMP_FontAsset font = UI.GetTerminalFont();
        if (font == null)
        {
            if (!_warnedNoFont)
            {
                _warnedNoFont = true;
                Plugin.CustomLogger?.LogWarning("[PlayerMenu] No terminal font is loaded; labels keep the placeholder font.");
            }
            return;
        }
        Material material = font.material;
        root.GetComponentsInChildren(true, TextBuffer);
        for (int i = 0; i < TextBuffer.Count; i++)
        {
            TMP_Text text = TextBuffer[i];
            text.font = font;
            if (material != null) text.fontSharedMaterial = material;
        }
        TextBuffer.Clear();
    }

    internal static void SetFocus(Animator animator, bool focused)
    {
        if (CanDrive(animator)) animator.SetBool(FocusHash, focused);
    }

    internal static void FirePurchased(Animator animator)
    {
        if (CanDrive(animator)) animator.SetTrigger(PurchasedHash);
    }

    // Open and Close are a pair: a pending trigger of the other one is dropped so the last request wins.
    internal static void FireOpen(Animator animator)
    {
        if (!CanDrive(animator)) return;
        animator.ResetTrigger(CloseHash);
        animator.SetTrigger(OpenHash);
    }

    internal static void FireClose(Animator animator)
    {
        if (!CanDrive(animator)) return;
        animator.ResetTrigger(OpenHash);
        animator.SetTrigger(CloseHash);
    }

    internal static void FireSectionSwitch(Animator animator)
    {
        if (CanDrive(animator)) animator.SetTrigger(SectionSwitchHash);
    }

    internal static void SetReduceMotion(Animator animator, bool reduce)
    {
        if (CanDrive(animator)) animator.SetBool(ReduceMotionHash, reduce);
    }

    internal static bool CanDrive(Animator animator) =>
        animator != null && animator.isActiveAndEnabled && animator.runtimeAnimatorController != null;

    private static GameObject RequirePrefab(string address)
    {
        GameObject prefab = PlayerMenuBundle.Prefab(address);
        if (prefab == null)
            throw new InvalidOperationException(
                $"[PlayerMenu] Prefab '{address}' is not loaded; the bundle load steps must succeed first.");
        return prefab;
    }

    // The prefabs ship plain ScrollRects (no mod scripts in the bundle). The menu's wheel handling and
    // scroll restore live in MenuScrollRect, so each exact ScrollRect is replaced on the same GameObject.
    // ScrollRect is DisallowMultipleComponent: the old one goes with DestroyImmediate before the add.
    private static void SwapScrollRects(GameObject instance)
    {
        instance.GetComponentsInChildren(true, ScrollBuffer);
        for (int i = 0; i < ScrollBuffer.Count; i++)
        {
            ScrollRect authored = ScrollBuffer[i];
            if (authored == null || authored.GetType() != typeof(ScrollRect)) continue;

            GameObject host = authored.gameObject;
            RectTransform content = authored.content;
            RectTransform viewport = authored.viewport;
            bool horizontal = authored.horizontal;
            bool vertical = authored.vertical;
            ScrollRect.MovementType movementType = authored.movementType;
            float elasticity = authored.elasticity;
            bool inertia = authored.inertia;
            float decelerationRate = authored.decelerationRate;
            float scrollSensitivity = authored.scrollSensitivity;
            Scrollbar horizontalScrollbar = authored.horizontalScrollbar;
            Scrollbar verticalScrollbar = authored.verticalScrollbar;
            ScrollRect.ScrollbarVisibility horizontalVisibility = authored.horizontalScrollbarVisibility;
            ScrollRect.ScrollbarVisibility verticalVisibility = authored.verticalScrollbarVisibility;
            float horizontalSpacing = authored.horizontalScrollbarSpacing;
            float verticalSpacing = authored.verticalScrollbarSpacing;
            bool wasEnabled = authored.enabled;

            Object.DestroyImmediate(authored);
            MenuScrollRect swap = host.AddComponent<MenuScrollRect>();
            // Axis flags first: the scrollbar setters subscribe only for an enabled axis.
            swap.horizontal = horizontal;
            swap.vertical = vertical;
            swap.movementType = movementType;
            swap.elasticity = elasticity;
            swap.inertia = inertia;
            swap.decelerationRate = decelerationRate;
            swap.scrollSensitivity = scrollSensitivity;
            swap.viewport = viewport;
            swap.content = content;
            swap.horizontalScrollbar = horizontalScrollbar;
            swap.verticalScrollbar = verticalScrollbar;
            swap.horizontalScrollbarVisibility = horizontalVisibility;
            swap.verticalScrollbarVisibility = verticalVisibility;
            swap.horizontalScrollbarSpacing = horizontalSpacing;
            swap.verticalScrollbarSpacing = verticalSpacing;
            swap.enabled = wasEnabled;
            swap.ObserveScrollbar();
        }
        ScrollBuffer.Clear();
    }
}

/// <summary>
/// The clones of one inactive template row (e.g. <c>LevelRow_</c>), kept in place next to it. Clones are
/// made only when the count grows; extra clones are deactivated, never destroyed. The template stays inactive.
/// </summary>
internal sealed class TemplateList<TView> where TView : PlayerMenuView
{
    private readonly Transform _template;
    private readonly List<TView> _clones = new List<TView>();
    private readonly List<TView> _shown = new List<TView>();

    internal TemplateList(Transform template)
    {
        if (template == null) throw new ArgumentNullException(nameof(template));
        _template = template;
        if (_template.gameObject.activeSelf) _template.gameObject.SetActive(false);
    }

    internal Transform Template => _template;

    /// <summary>Activates and returns the first <paramref name="count"/> clones; the list is reused by the next call.</summary>
    internal IReadOnlyList<TView> Show(int count, Func<Transform, TView> view)
    {
        if (count < 0) count = 0;
        while (_clones.Count < count)
        {
            Transform previous = _clones.Count == 0 ? _template : _clones[_clones.Count - 1].Root.transform;
            GameObject clone = Object.Instantiate(_template.gameObject, _template.parent, false);
            clone.transform.SetSiblingIndex(previous.GetSiblingIndex() + 1);
            PlayerMenuBinder.Prepare(clone, null);
            _clones.Add(view(clone.transform));
        }

        _shown.Clear();
        for (int i = 0; i < _clones.Count; i++)
        {
            GameObject root = _clones[i].Root;
            bool visible = i < count;
            if (root.activeSelf != visible) root.SetActive(visible);
            if (visible) _shown.Add(_clones[i]);
        }
        return _shown;
    }

    /// <summary>Names clone <paramref name="index"/> <c>&lt;template name&gt;&lt;suffix&gt;</c> (e.g. <c>LevelRow_2</c>).</summary>
    internal void Name(int index, string suffix)
    {
        _clones[index].Root.name = _template.name + suffix;
    }
}

/// <summary>
/// A per-shell pool of one prefab (<c>TreeNodeLarge</c>, <c>ListRow</c>, <c>CosmeticCard</c>). Returned items are
/// deactivated and parked under the shell root's inactive <c>PoolHolder</c>; they die with the shell. Callers
/// fully re-bind a rented item (texts, colours, active states, <c>onClick.RemoveAllListeners()</c> then add).
/// </summary>
internal sealed class PlayerMenuPool<TView> where TView : PlayerMenuView
{
    internal const string HolderName = "PoolHolder";

    private readonly string _address;
    private readonly Func<Transform, TView> _view;
    private readonly Transform _holder;
    private readonly List<TView> _rented = new List<TView>();
    private readonly Stack<TView> _parked = new Stack<TView>();

    internal PlayerMenuPool(string address, Transform shellRoot, Func<Transform, TView> view)
    {
        if (shellRoot == null) throw new ArgumentNullException(nameof(shellRoot));
        _address = address ?? throw new ArgumentNullException(nameof(address));
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _holder = ResolveHolder(shellRoot);
    }

    /// <summary>Items this pool has instantiated over its lifetime.</summary>
    internal int Created { get; private set; }

    /// <summary>Items currently rented out (not parked).</summary>
    internal int Rented => _rented.Count;

    internal TView Rent(Transform parent)
    {
        while (_parked.Count > 0)
        {
            TView parked = _parked.Pop();
            if (parked.Root == null) continue;
            parked.Root.transform.SetParent(parent, false);
            parked.Root.SetActive(true);
            _rented.Add(parked);
            return parked;
        }

        TView created = PlayerMenuBinder.Instantiate(_address, parent, _view);
        Created++;
        _rented.Add(created);
        return created;
    }

    /// <summary>Parks only the rented items whose parent is <paramref name="container"/>.</summary>
    internal void ReturnUnder(Transform container)
    {
        for (int i = _rented.Count - 1; i >= 0; i--)
        {
            TView item = _rented[i];
            if (item.Root == null)
            {
                _rented.RemoveAt(i);
                continue;
            }
            if (item.Root.transform.parent != container) continue;
            Park(item);
            _rented.RemoveAt(i);
        }
    }

    internal void ReturnAll()
    {
        // Back to front, so the next render rents the same items in the same order.
        for (int i = _rented.Count - 1; i >= 0; i--)
        {
            if (_rented[i].Root != null) Park(_rented[i]);
        }
        _rented.Clear();
    }

    private void Park(TView item)
    {
        item.Root.SetActive(false);
        item.Root.transform.SetParent(_holder, false);
        _parked.Push(item);
    }

    // One holder per shell, shared by every pool of that shell.
    private static Transform ResolveHolder(Transform shellRoot)
    {
        Transform holder = shellRoot.Find(HolderName);
        if (holder != null) return holder;
        var go = new GameObject(HolderName, typeof(RectTransform));
        go.SetActive(false);
        go.transform.SetParent(shellRoot, false);
        return go.transform;
    }
}

/// <summary>Pointer hover callbacks for a menu item, added at runtime (the bundle carries no mod scripts).</summary>
internal sealed class PlayerMenuHoverRelay : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    internal Action Enter;
    internal Action Exit;

    public void OnPointerEnter(PointerEventData eventData) => Enter?.Invoke();

    public void OnPointerExit(PointerEventData eventData) => Exit?.Invoke();
}

/// <summary>
/// Mouse-wheel callback for an area that scrolls without a ScrollRect (the UPGRADES tile grid), added at
/// runtime. Delivers notches, positive when the wheel turns up.
/// </summary>
internal sealed class PlayerMenuWheelRelay : MonoBehaviour, IScrollHandler
{
    internal Action<float> Scrolled;

    public void OnScroll(PointerEventData eventData)
    {
        if (eventData == null || eventData.used || Scrolled == null) return;
        float ticks = MenuScrollRect.WheelTicks(eventData.scrollDelta.y);
        eventData.Use();
        if (ticks != 0f) Scrolled(ticks);
    }
}
