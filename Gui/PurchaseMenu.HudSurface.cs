using UnityEngine;
using Y4NGZUpgrades.UITheme;

namespace Y4NGZUpgrades.Gui;

// The player menu's HUD theme slot (#1523). A theme package restyles the menu's chrome through
// it; unbound, or under Vanilla, the menu draws exactly its stock look. The slot is bound to each
// new root, refreshed at most once per frame after view rebuilds, and unbound before any root is
// destroyed.
public partial class PurchaseMenu
{
    // readonly, so MenuController's static sweep skips it and the handle outlives every close.
    private static readonly OptionalHudSurfaceSlot PlayerMenuSlot =
        OptionalHudSurfaces.CreateSlot(OptionalHudSurfaces.PlayerMenu);

    // The bound root: a stale root's teardown must not unbind its replacement.
    private static GameObject _hudSurfaceRoot;
    private static bool _hudSurfaceDirty;

    internal static bool IsHudSurfaceThemed => PlayerMenuSlot.IsThemed;

    private static void BindHudSurface(GameObject root)
    {
        using var timing = PlayerMenuTiming.Step("theme attach");
        _hudSurfaceRoot = root;
        _hudSurfaceDirty = false;
        PlayerMenuSlot.Bind(root.transform);
    }

    /// <summary>
    /// Restores the stock view when <paramref name="root"/> is the bound root; call it before the
    /// root is destroyed. Any other root, including an already unbound one, is ignored.
    /// </summary>
    internal static void UnbindHudSurface(GameObject root)
    {
        if (_hudSurfaceRoot is null || !ReferenceEquals(root, _hudSurfaceRoot))
            return;

        _hudSurfaceRoot = null;
        _hudSurfaceDirty = false;
        PlayerMenuSlot.Unbind();
    }

    /// <summary>The theme's length for <paramref name="cue"/> in seconds; 0 keeps the stock motion.</summary>
    internal static float PlayHudSurfaceCue(int cue)
    {
        return PlayerMenuSlot.Play(cue);
    }

    // A view, its content, a popup or a selection changed; the next flush tells the theme once.
    private static void MarkHudSurfaceDirty()
    {
        _hudSurfaceDirty = true;
    }

    /// <summary>Called once per frame by the open menu's controller.</summary>
    internal static void FlushHudSurface()
    {
        if (!_hudSurfaceDirty)
            return;

        _hudSurfaceDirty = false;
        PlayerMenuSlot.Refresh();
    }
}
