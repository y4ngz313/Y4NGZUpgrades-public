using System;

namespace Y4NGZUpgrades.Gui;

// The class tabs above the skill tree (#806 P2, A9). Pure arithmetic in the 1920x1080 reference space,
// Unity-free so MenuInteractionChecks holds it to the M0 numbers.
//   tabs sit at y 240-288 from x 434, 6 apart; n tabs are (772 - 8 - 6 * (n - 1)) / n wide
//   (186.5 with four, 148 with five), and k times that in a Panel k times its authored width (PlayerMenuReflow.K);
//   the label is 26 px when its width measured at 26 is less than the tab width - 10, else 24 px
//   (TECHNICIAN is 140 px at 26: 24 in the five-tab bar, 26 in the four-tab bar).
internal static class SkillTreeTabFit
{
    internal const float ListWidth = (float)SkillTreeLayout.TreeWidth;
    internal const float RowPadding = 8f;
    internal const float TabSpacing = 6f;
    internal const float FirstTabLeft = 434f;
    internal const float TabTop = 240f;
    internal const float TabBottom = 288f;

    internal const float LargeLabelSize = 26f;
    internal const float SmallLabelSize = 24f;

    /// <summary>The room a label must leave inside its tab: it has to be narrower than the tab width less this.</summary>
    internal const float LabelMargin = 10f;

    /// <summary>Width of one tab when <paramref name="tabCount"/> tabs share the row, in a Panel k times its authored width.</summary>
    internal static float TabWidth(int tabCount, float k = 1f)
    {
        int tabs = Math.Max(1, tabCount);
        return k * (ListWidth - RowPadding - TabSpacing * (tabs - 1)) / tabs;
    }

    /// <summary>Left edge of tab <paramref name="index"/> of <paramref name="tabCount"/> at the authored width, where the editor's preview render draws it.</summary>
    internal static float TabLeft(int tabCount, int index)
    {
        return FirstTabLeft + index * (TabWidth(tabCount) + TabSpacing);
    }

    /// <summary>
    /// The label size for a tab of <paramref name="tabCount"/> at k: 26 when <paramref name="widthAt26"/> (the
    /// label's measured width at 26 px) is less than the tab width - 10, else 24.
    /// </summary>
    internal static float LabelSize(int tabCount, float widthAt26, float k = 1f)
    {
        return widthAt26 < TabWidth(tabCount, k) - LabelMargin ? LargeLabelSize : SmallLabelSize;
    }
}
