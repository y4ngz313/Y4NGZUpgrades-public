using System;

namespace Y4NGZUpgrades.Gui;

/// <summary>
/// Whether the player menu offers its header theme picker (the paintbrush <c>ThemeButton</c> and
/// its dropdown). Y4NGZUI picks the theme on its own settings page, so the menu offers the picker
/// only when a preset can be committed and the owner is not Y4NGZUI (#1523). Unity-free so the
/// checks pin the rule.
/// </summary>
internal static class ThemePickerPolicy
{
    internal const string Y4ngzUiAssemblyName = "Y4NGZUI";

    /// <param name="canPickPreset"><c>UiTheme.CanPickPreset</c>.</param>
    /// <param name="presetOwnerAssemblyName"><c>UiTheme.PresetOwnerAssemblyName</c>; null when unknown.</param>
    internal static bool Offered(bool canPickPreset, string presetOwnerAssemblyName)
    {
        return canPickPreset
            && !string.Equals(presetOwnerAssemblyName, Y4ngzUiAssemblyName, StringComparison.Ordinal);
    }
}
