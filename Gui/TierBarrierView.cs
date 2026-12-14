using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Y4NGZUpgrades.Gui;

/// <summary>Loose authored PNGs and neutral part names form the optional theme contract.</summary>
internal sealed class TierBarrierView
{
    internal readonly RectTransform Root, RailAnchor, LockAnchor, Shackle;
    internal readonly CanvasGroup RailGroup, LockGroup, GlowGroup;
    internal readonly TMP_Text Count;
    internal readonly Image Glow;
    internal readonly float Left, Width;

    internal TierBarrierView(RectTransform parent, Color ink, float spread)
    {
        Root = Rect("TierBarrier", parent, 0, 0, parent.rect.width, parent.rect.height);
        Root.SetSiblingIndex(parent.Find("Nodes").GetSiblingIndex());
        Left = (float)(SkillTreeLayout.SpreadX(520, spread) - SkillTreeLayout.TreeLeft);
        Width = (float)(SkillTreeLayout.AvailableWidth * spread);
        RailAnchor = Rect("TierBarrierRailAnchor", Root, Left, 0, Width, 1);
        RailGroup = RailAnchor.gameObject.AddComponent<CanvasGroup>();
        float halfRail = Width / 2 - 54;
        Image("TierBarrierRail", RailAnchor, 0, -1.5f, halfRail, 3, ink);
        Image("TierBarrierRail", RailAnchor, Width / 2 + 54, -1.5f, halfRail, 3, ink);
        RectTransform glowAnchor = Rect("TierBarrierGlowAnchor", RailAnchor, 0, 0, Width, 16);
        GlowGroup = glowAnchor.gameObject.AddComponent<CanvasGroup>();
        Glow = Image("TierBarrierGlow", glowAnchor, 0, -8, halfRail, 16, ink);
        Image rightGlow = Image("TierBarrierGlow", glowAnchor, Width / 2 + 54, -8, halfRail, 16, ink);
        Glow.sprite = rightGlow.sprite = UpgradeIconLoader.LoadTierBarrierSprite("glow");
        Glow.enabled = rightGlow.enabled = Glow.sprite != null;
        Glow.color = rightGlow.color = new Color(ink.r, ink.g, ink.b, 0);
        LockAnchor = Rect("TierBarrierLock", Root, Left + Width / 2, 0, 68, 86);
        LockAnchor.pivot = new Vector2(0.5f, 0.5f);
        LockGroup = LockAnchor.gameObject.AddComponent<CanvasGroup>();
        Image body = Image("TierBarrierBody", LockAnchor, -11, 22, 31, 39, ink);
        body.sprite = UpgradeIconLoader.LoadTierBarrierSprite("body");
        body.enabled = body.sprite != null;
        Image shackle = Image("TierBarrierShackle", LockAnchor, -11, 22, 31, 39, ink);
        shackle.sprite = UpgradeIconLoader.LoadTierBarrierSprite("shackle");
        shackle.enabled = shackle.sprite != null;
        Shackle = shackle.rectTransform;
        RectTransform text = Rect("TierBarrierCount", LockAnchor, 22, 31, 60, 26);
        Count = text.gameObject.AddComponent<TextMeshProUGUI>();
        Count.fontSize = 20;
        Count.alignment = TextAlignmentOptions.Center;
        Count.color = ink;
        Count.raycastTarget = false;
        Count.enableWordWrapping = false;
        PlayerMenuBinder.ApplyRuntimeFont(Root.gameObject);
    }

    internal void Place(double railY, float fall = 0, float tilt = 0, float shackle = 0)
    {
        float y = (float)(railY - SkillTreeLayout.TreeTop);
        RailAnchor.anchoredPosition = new Vector2(Left, -y);
        LockAnchor.anchoredPosition = new Vector2(Left + Width / 2, -(y + fall));
        LockAnchor.localRotation = Quaternion.Euler(0, 0, tilt);
        Shackle.anchoredPosition = new Vector2(-11 - 2 * shackle, -22 + 4 * shackle);
    }

    internal static RectTransform Rect(string name, Transform parent, float x, float y, float width, float height)
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition = new Vector2(x, -y);
        rect.sizeDelta = new Vector2(width, height);
        return rect;
    }

    private static Image Image(string name, Transform parent, float x, float y, float width, float height, Color color)
    {
        Image image = Rect(name, parent, x, y, width, height).gameObject.AddComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
        return image;
    }
}
