using System;
using System.Collections.Generic;

namespace Y4NGZUpgrades.Gui;

internal enum PlayerMenuInputDevice
{
    Mouse,
    Keyboard,
}

internal enum PlayerMenuFooterPage
{
    Minimal,
    EmployeeFile,
    Perks,
    Upgrades,
    Suits,
    Cosmetics,
    Emotes,
}

internal readonly struct PlayerMenuKeyLabels
{
    internal static readonly PlayerMenuKeyLabels Default =
        new PlayerMenuKeyLabels("W", "S", "A", "D", "Q", "E", "ENTER", "TAB", "ESC");

    internal readonly string Up;
    internal readonly string Down;
    internal readonly string Left;
    internal readonly string Right;
    internal readonly string PreviousSection;
    internal readonly string NextSection;
    internal readonly string Select;
    internal readonly string Inspector;
    internal readonly string Close;

    internal PlayerMenuKeyLabels(
        string up,
        string down,
        string left,
        string right,
        string previousSection,
        string nextSection,
        string select,
        string inspector,
        string close)
    {
        Up = Normalize(up, "W");
        Down = Normalize(down, "S");
        Left = Normalize(left, "A");
        Right = Normalize(right, "D");
        PreviousSection = Normalize(previousSection, "Q");
        NextSection = Normalize(nextSection, "E");
        Select = Normalize(select, "ENTER");
        Inspector = Normalize(inspector, "TAB");
        Close = Normalize(close, "ESC");
    }

    internal string VerticalMove => Pair(Up, "W", Down, "S");

    internal string FourWayMove =>
        Normalize(Up, "W") + "/" + Normalize(Left, "A") + "/" + Normalize(Down, "S") + "/" + Normalize(Right, "D");

    internal string SectionPair => Pair(PreviousSection, "Q", NextSection, "E");

    internal string SelectKey => Normalize(Select, "ENTER");

    internal string InspectorKey => Normalize(Inspector, "TAB");

    internal string CloseKey => Normalize(Close, "ESC");

    private static string Normalize(string raw, string fallback) =>
        string.IsNullOrWhiteSpace(raw) ? fallback : raw.Trim();

    private static string Pair(string first, string firstFallback, string second, string secondFallback)
    {
        string a = Normalize(first, firstFallback);
        string b = Normalize(second, secondFallback);
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ? a : a + "/" + b;
    }
}

internal readonly struct PlayerMenuFooterState
{
    internal readonly PlayerMenuInputDevice Device;
    internal readonly PlayerMenuFooterPage Page;
    internal readonly bool Scrolls;
    internal readonly bool HasTargets;
    internal readonly bool FocusedTargetActionable;
    internal readonly bool FocusInInspector;
    internal readonly bool HasInspectorTarget;

    internal PlayerMenuFooterState(
        PlayerMenuInputDevice device,
        PlayerMenuFooterPage page,
        bool scrolls = false,
        bool hasTargets = true,
        bool focusedTargetActionable = true,
        bool focusInInspector = false,
        bool hasInspectorTarget = false)
    {
        Device = device;
        Page = page;
        Scrolls = scrolls;
        HasTargets = hasTargets;
        FocusedTargetActionable = focusedTargetActionable;
        FocusInInspector = focusInInspector;
        HasInspectorTarget = hasInspectorTarget;
    }
}

/// <summary>
/// Pure, Unity-free composer for the Player Menu bottom controls bar (#2226 D11).
/// Always includes live <c>[Q/E] SECTION</c> switching, defaults to mouse-first hints when the cursor
/// is active, and switches to page-accurate keyboard legends when keyboard navigation is used.
/// </summary>
internal static class PlayerMenuFooterHints
{
    private const string Separator = "   ";

    internal static string Compose(in PlayerMenuFooterState state) =>
        Compose(in state, in PlayerMenuKeyLabels.Default);

    internal static string Compose(in PlayerMenuFooterState state, in PlayerMenuKeyLabels keys)
    {
        var parts = new List<string>(6);
        string section = "[" + keys.SectionPair + "] SECTION";
        string close = "[" + keys.CloseKey + "] CLOSE";

        if (state.Page == PlayerMenuFooterPage.Minimal || !state.HasTargets)
        {
            if (state.Device == PlayerMenuInputDevice.Mouse)
                parts.Add("[LMB] SELECT");
            parts.Add(section);
            if (state.Device == PlayerMenuInputDevice.Mouse && state.Scrolls)
                parts.Add("[WHEEL] SCROLL");
            parts.Add(close);
            return string.Join(Separator, parts);
        }

        if (state.Device == PlayerMenuInputDevice.Mouse)
        {
            parts.Add("[LMB] SELECT");
            parts.Add(section);
            if (state.Scrolls)
                parts.Add("[WHEEL] SCROLL");
            parts.Add(close);
            return string.Join(Separator, parts);
        }

        // Keyboard navigation mode.
        bool isPerkOrUpgrade = state.Page == PlayerMenuFooterPage.Perks
            || state.Page == PlayerMenuFooterPage.Upgrades;
        bool isOneColumnList = state.Page == PlayerMenuFooterPage.EmployeeFile
            || state.Page == PlayerMenuFooterPage.Emotes;

        if (state.FocusInInspector)
        {
            if (state.Page == PlayerMenuFooterPage.EmployeeFile)
            {
                parts.Add("[" + keys.VerticalMove + "] MOVE");
                parts.Add(section);
                if (state.FocusedTargetActionable)
                    parts.Add("[" + keys.SelectKey + "] SELECT");
                parts.Add("[" + keys.InspectorKey + "] BACK");
                parts.Add(close);
                return string.Join(Separator, parts);
            }

            parts.Add(section);
            if (state.FocusedTargetActionable)
                parts.Add("[" + keys.SelectKey + "] " + (isPerkOrUpgrade ? "BUY" : "SELECT"));
            parts.Add("[" + keys.InspectorKey + "] BACK");
            parts.Add(close);
            return string.Join(Separator, parts);
        }

        parts.Add("[" + (isOneColumnList ? keys.VerticalMove : keys.FourWayMove) + "] MOVE");
        parts.Add(section);

        if (isPerkOrUpgrade)
        {
            if (state.FocusedTargetActionable)
                parts.Add("[" + keys.SelectKey + "] INSPECT");
            if (state.HasInspectorTarget)
                parts.Add("[" + keys.InspectorKey + "] ACTION");
        }
        else if (state.Page == PlayerMenuFooterPage.EmployeeFile)
        {
            if (state.FocusedTargetActionable)
                parts.Add("[" + keys.SelectKey + "] SELECT");
            if (state.HasInspectorTarget)
                parts.Add("[" + keys.InspectorKey + "] COLLECTION");
        }
        else
        {
            if (state.FocusedTargetActionable)
                parts.Add("[" + keys.SelectKey + "] SELECT");
            if (state.HasInspectorTarget)
                parts.Add("[" + keys.InspectorKey + "] DETAILS");
        }

        parts.Add(close);
        return string.Join(Separator, parts);
    }
}
