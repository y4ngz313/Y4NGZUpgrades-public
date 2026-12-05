using System;
using UnityEngine;
using UnityEngine.UI;

namespace Y4NGZUpgrades.Gui;

// The shell lays its columns out for its Panel's live width (PlayerMenuReflow). A HUD theme may widen the Panel of a
// shell carrying the WidthReflow marker; only the menu moves what sits inside it, and the Panel's own size and place
// are never written here.
public partial class PurchaseMenu
{
    // The Panel width the shell on screen is laid out for (PlayerMenuReflow.LayoutWidth); a new shell starts at 1500.
    private static float _reflowWidth = PlayerMenuReflow.AuthoredWidth;

    // k of the shell on screen: the tree, the tile grids and the class tab labels are laid out with it.
    private static float ReflowK => PlayerMenuReflow.K(_reflowWidth);

    /// <summary>
    /// Lays the shell out again when its Panel's width moved, then redraws the view on screen at the new width.
    /// MenuController.LateUpdate.
    /// </summary>
    internal static void ReflowToPanelWidth()
    {
        if (_shell == null || !ApplyPanelWidth())
            return;

        try
        {
            _activeView?.Invoke();
        }
        catch (Exception e)
        {
            Plugin.CustomLogger?.LogError($"[PMenu] Redraw at the new menu width failed: {e}");
        }
    }

    // Writes the shell's horizontal offsets, pads and spacings for the Panel's width when it moved by half a unit or
    // more, and marks the HUD theme for a refresh; true when it wrote. Views already drawn keep their layout until
    // they are drawn again.
    private static bool ApplyPanelWidth()
    {
        ShellView s = _shell;
        float width = PlayerMenuReflow.LayoutWidth(s.Panel.rect.width);
        if (Math.Abs(width - _reflowWidth) < 0.5f)
            return false;

        _reflowWidth = width;
        float k = ReflowK;
        float pad = PlayerMenuReflow.Pad(k);
        float railRight = PlayerMenuReflow.RailRight(k);
        float centreLeft = PlayerMenuReflow.CentreLeft(k);
        float centreRight = PlayerMenuReflow.CentreRight(k);
        float inspectorLeft = PlayerMenuReflow.InspectorLeft(k);

        SetLeftRight(s.ModeRail, pad, railRight);
        SetLeftRight(s.EmployeeFileView, centreLeft, centreRight);
        SetLeftRight(s.ListView.rectTransform, centreLeft, centreRight);
        SetLeftRight(s.TradeView.rectTransform, centreLeft, centreRight);
        SetLeftRight(s.PlayerLevelView.rectTransform, centreLeft, centreRight);
        SetLeftRight(s.DetailView, inspectorLeft, -pad);
        SetLeftRight(s.FooterBand.rectTransform, pad, -pad);
        SetLeftRight(s.GutterLeft.rectTransform, 0f, pad);
        SetLeftRight(s.GutterRight.rectTransform, -pad, 0f);
        SetLeftRight(s.GutterTop.rectTransform, pad, -pad);
        SetLeftRight(s.GutterBottom.rectTransform, pad, -pad);
        SetLeftRight(s.GutterFooter.rectTransform, pad, -pad);
        SetLeftRight(s.GutterRail.rectTransform, railRight, centreLeft);
        SetLeftRight(s.GutterInspector.rectTransform, centreRight, inspectorLeft);

        // RectOffset's fields do not mark the layout dirty; the padding setter does.
        RectOffset padding = s.HeaderLayout.padding;
        s.HeaderLayout.padding = new RectOffset(PlayerMenuReflow.HeaderPadLeft(k), PlayerMenuReflow.HeaderPadRight(k),
            padding.top, padding.bottom);
        s.HeaderLayout.spacing = PlayerMenuReflow.HeaderSpacingAt(k);
        SetAnchoredX(s.ThemeButtonImage.rectTransform, PlayerMenuReflow.ThemeX(k));
        SetAnchoredX(s.CloseBtnImage.rectTransform, -pad);

        SetWidth(s.UpgradesContent, PlayerMenuReflow.CentreWidthAt(k));
        float headingX = PlayerMenuReflow.HeadingX(k), headingWidth = PlayerMenuReflow.HeadingWidth(k);
        SetAnchoredX(s.GeneralHeading.rectTransform, headingX);
        SetWidth(s.GeneralHeading.rectTransform, headingWidth);
        SetAnchoredX(s.UpgradesHeadingText.rectTransform, headingX);
        SetWidth(s.UpgradesHeadingText.rectTransform, headingWidth);
        float plateX = PlayerMenuReflow.RowPlateX(k);
        for (int i = 0; i < s.RowPlates.Length; i++)
            SetAnchoredX(s.RowPlates[i].Rect, plateX);

        GridLayoutGroup cards = s.CardGridLayout;
        cards.spacing = new Vector2(PlayerMenuReflow.CardSpacingAt(k), cards.spacing.y);
        cards.constraintCount = PlayerMenuReflow.CardColumnsAt(k);

        // The HUD theme's text guard measures again after this frame's canvas layout, so moved texts fit at their new width.
        MarkHudSurfaceDirty();
        return true;
    }

    private static void SetLeftRight(RectTransform rect, float left, float right)
    {
        rect.offsetMin = new Vector2(left, rect.offsetMin.y);
        rect.offsetMax = new Vector2(right, rect.offsetMax.y);
    }

    private static void SetAnchoredX(RectTransform rect, float x)
    {
        rect.anchoredPosition = new Vector2(x, rect.anchoredPosition.y);
    }

    private static void SetWidth(RectTransform rect, float width)
    {
        rect.sizeDelta = new Vector2(width, rect.sizeDelta.y);
    }
}
