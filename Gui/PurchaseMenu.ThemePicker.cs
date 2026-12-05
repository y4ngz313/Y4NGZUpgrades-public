using System;
using System.Collections.Generic;
using UnityEngine;
using Y4NGZUpgrades.UITheme;

namespace Y4NGZUpgrades.Gui;

// Header theme picker (#254). Y4NGZUI owns the presets and their persistence; this
// menu only lists UiTheme.PresetNames and commits one through the reflection bridge.
// A committed preset raises ThemeChanged, and OnUiThemeChanged's full rebuild drops
// the dropdown with the old root: that rebuild is the dropdown's normal close.
// #1614: the dropdown is the authored ThemePicker prefab, made in Panel/PopupLayer on
// first open and shown or hidden after that; one ThemeRow_<preset> clone per preset.
public partial class PurchaseMenu
{
    private static ThemePickerView _themePicker;
    private static TemplateList<ThemeRowView> _themeRows;

    // Y4NGZUI picks the theme on its own settings page, so the header offers the picker only
    // for another preset owner (#1523); without one nothing is offered, as before.
    private static bool ThemePickerOffered =>
        ThemePickerPolicy.Offered(UiTheme.CanPickPreset, UiTheme.PresetOwnerAssemblyName);

    private static void ToggleThemeDropdown()
    {
        if (!DismissThemeDropdown())
            OpenThemeDropdown();
    }

    private static void OpenThemeDropdown()
    {
        IReadOnlyList<string> presets = UiTheme.PresetNames;
        if (_shell == null || _shell.PopupLayer == null || presets.Count == 0) return;
        MenuAudio.PlayClick();
        MarkHudSurfaceDirty();
        HideTooltip();

        if (_themePicker == null)
        {
            _themePicker = PlayerMenuBinder.Instantiate(PlayerMenuPaths.ThemePicker.Address, _shell.PopupLayer,
                t => new ThemePickerView(t));
            // The click catcher spans the whole canvas behind the list, so a click anywhere
            // else - the dimmed backdrop included - closes it.
            _themePicker.ThemeDismiss.onClick.AddListener(() => DismissThemeDropdown());
            _themeRows = new TemplateList<ThemeRowView>(_themePicker.ThemeRowTemplate);
        }

        _themePicker.ThemeCaption.text = "THEME";
        _themePicker.ThemeCaption.color = Palette.Dim;

        string current = UiTheme.CurrentPresetName;
        IReadOnlyList<ThemeRowView> rows = _themeRows.Show(presets.Count, t => new ThemeRowView(t));
        for (int i = 0; i < rows.Count; i++)
        {
            _themeRows.Name(i, presets[i]);
            BindThemePresetRow(rows[i], presets[i], string.Equals(presets[i], current, StringComparison.Ordinal));
        }

        _themePicker.Root.transform.SetAsLastSibling();
        _themePicker.Root.SetActive(true);
    }

    private static void BindThemePresetRow(ThemeRowView row, string preset, bool current)
    {
        row.RootImage.color = Palette.Alpha(Palette.BgInput, current ? FillPlate : FillBand);
        row.BorderFrame.color = current ? Palette.BorderHot : Palette.BorderDim;
        row.Swatch.color = PresetSwatchColor(preset);
        row.Label.text = preset.ToUpperInvariant();
        row.Label.color = Palette.Primary;
        row.ThemeCurrent.color = Palette.Gold;
        row.ThemeCurrent.gameObject.SetActive(current);

        row.RootButton.onClick.RemoveAllListeners();
        row.RootButton.onClick.AddListener(() => SelectThemePreset(preset));
    }

    // Each preset's accent from Y4NGZCompany's authored UiPalette tables (Default is the Vanilla
    // table). These are the menu's only literal hues: a swatch has to show a preset that is not
    // active yet. A preset this list does not know reads as unavailable rather than guessed.
    private static Color PresetSwatchColor(string preset)
    {
        switch (preset)
        {
            case "Default":
                return new Color32(0xFF, 0x76, 0x00, 0xFF); // UiPalette.Vanilla.Accent
            case "Green":
                return new Color32(0x0F, 0xFF, 0x36, 0xFF); // UiPalette.Green.Accent
            case "Blue":
                return new Color32(0x0F, 0xB7, 0xFF, 0xFF); // UiPalette.Blue.Accent
            default:
                return Palette.Muted;
        }
    }

    private static void SelectThemePreset(string preset)
    {
        MenuAudio.PlayClick();
        UiTheme.TryCommitPreset(preset);
        // A committed preset normally rebuilds the menu inside that call, which has
        // already dropped this dropdown with the old root. Close it for the paths that
        // do not: a refused commit, or a provider that ignores an unchanged preset.
        CloseThemeDropdown();
    }

    /// <summary>
    /// Closes the theme dropdown with the menu click sound. True when one was open,
    /// which is how the first ESC closes only the dropdown and the next one the menu.
    /// </summary>
    internal static bool DismissThemeDropdown()
    {
        if (!CloseThemeDropdown()) return false;
        MenuAudio.PlayClick();
        return true;
    }

    // Silent teardown: a section change plays its own sound.
    private static bool CloseThemeDropdown()
    {
        bool open = _themePicker != null && _themePicker.Root != null && _themePicker.Root.activeSelf;
        if (!open) return false;
        _themePicker.Root.SetActive(false);
        MarkHudSurfaceDirty();
        return true;
    }
}
