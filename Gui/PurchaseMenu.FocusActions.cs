using System;
using UnityEngine.UI;

namespace Y4NGZUpgrades.Gui;

// Keyboard actions and the footer share the current focus target across view rebuilds.
public partial class PurchaseMenu
{
    private static int FindFocusTarget(string key)
    {
        for (int i = 0; i < _focusTargets.Count; i++)
        {
            if (string.Equals(_focusTargets[i].Key, key, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }

    /// <summary>
    /// Plays the purchase flash on the target registered under <paramref name="focusKey"/>. Called
    /// after the purchase's rebuild has registered its targets again.
    /// </summary>
    private static void FlashPurchased(string focusKey)
    {
        if (string.IsNullOrEmpty(focusKey) || (Plugin.ReduceMenuMotion?.Value ?? false)) return;
        int index = FindFocusTarget(focusKey);
        if (index >= 0)
            PlayerMenuBinder.FirePurchased(_focusTargets[index].Animator);
    }

    private static bool CanActivate(Button button) =>
        button != null && button.interactable && button.isActiveAndEnabled;

    private static void ActivateFocusedTarget()
    {
        FocusTarget focused = FocusedTarget;
        if (focused == null) return;

        Button button = focused.Button;
        if (!CanActivate(button))
        {
            MenuAudio.PlayDeny();
            return;
        }

        // Reuse the button's normal handler while preserving keyboard input as
        // the only modality that displays the accessibility focus ring.
        _invokingFocusedButton = true;
        try
        {
            button.onClick.Invoke();
        }
        finally
        {
            _invokingFocusedButton = false;
        }
    }

    private static bool IsInspectorFocusKey(string key) =>
        key.StartsWith("inspector:", StringComparison.Ordinal);

    private static FocusTarget FocusedTarget =>
        _focusIndex >= 0 && _focusIndex < _focusTargets.Count ? _focusTargets[_focusIndex] : null;

    private static int InspectorIndex() => _focusTargets.FindIndex(x => IsInspectorFocusKey(x.Key));

    private static void ToggleInspectorFocus()
    {
        string key = FocusedTarget?.Key;
        if (key != null && IsInspectorFocusKey(key))
        {
            int index = FindFocusTarget(_contentFocusKey);
            if (index < 0) index = _focusTargets.FindIndex(x => !IsInspectorFocusKey(x.Key));
            if (index >= 0) SetFocusIndex(index, true);
            return;
        }

        // Moving the ring leaves the previous selection intact. Tab must inspect the
        // focused node before forwarding focus to the inspector's reused Buy button.
        int inspector = InspectorIndex();
        if (key != null && _nodeIdByFocusKey.TryGetValue(key, out string nodeId)
            && (inspector < 0 || !string.Equals(nodeId, _selectedSkillTreeNodeId, StringComparison.OrdinalIgnoreCase)))
        {
            ActivateFocusedTarget();
            // A refused activation must never fall through to the previous selection.
            if (!string.Equals(nodeId, _selectedSkillTreeNodeId, StringComparison.OrdinalIgnoreCase)) return;
            inspector = InspectorIndex();
        }

        if (inspector < 0) return;
        if ((_footerPage == PlayerMenuFooterPage.Perks || _footerPage == PlayerMenuFooterPage.Upgrades)
            && !CanActivate(_focusTargets[inspector].Button))
            return;
        if (key != null) _contentFocusKey = key;
        SetFocusIndex(inspector, scrollIntoView: true);
    }

    private static PlayerMenuFooterState BuildCurrentFooterState()
    {
        FocusTarget focused = FocusedTarget;
        int inspector = InspectorIndex();
        bool canTarget = inspector >= 0;
        if (canTarget && (_footerPage == PlayerMenuFooterPage.Perks || _footerPage == PlayerMenuFooterPage.Upgrades))
        {
            // A moved ring can still point at another node than the currently inspected one.
            canTarget = CanActivate(_focusTargets[inspector].Button) &&
                (focused == null || !_nodeIdByFocusKey.TryGetValue(focused.Key, out string nodeId)
                    || string.Equals(nodeId, _selectedSkillTreeNodeId, StringComparison.OrdinalIgnoreCase));
        }
        return new PlayerMenuFooterState(
            _activeInputDevice,
            _footerPage,
            _footerScrolls,
            _focusTargets.Count > 0,
            CanActivate(focused?.Button),
            focused != null && IsInspectorFocusKey(focused.Key),
            canTarget);
    }
}
