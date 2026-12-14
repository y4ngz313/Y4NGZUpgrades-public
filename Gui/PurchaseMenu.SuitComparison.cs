using UnityEngine;
using UnityEngine.EventSystems;

namespace Y4NGZUpgrades.Gui;

public partial class PurchaseMenu
{
    private static SuitCompareHint _suitCompare;

    internal static void CancelSuitComparison()
    {
        if (_suitCompare != null) _suitCompare.Cancel();
    }

    // The authored message is a hold target as well as a rebind-aware hint. The portrait stays
    // draggable. ResetInspector hides the message before another inspector reuses the same nodes.
    private sealed class SuitCompareHint : MonoBehaviour, IPointerDownHandler, IPointerUpHandler
    {
        private InspectorView _view;
        private SuitComparison _comparison;
        private int? _quotedWallet;
        private bool _pointerDown, _actionEnabled, _raycast;
        private string _hint, _action;
        private TMPro.FontStyles _style;

        private static bool KeyDown => UpgradeInput.IsPressed(Plugin.Keybinds?.PlayerMenuCompareSuit);
        internal bool ShowWorn => _comparison.ShowWorn;
        internal bool BlockAction => ShowWorn || KeyDown || _pointerDown;

        internal void Bind(InspectorView view)
        {
            _view = view;
            _quotedWallet = _inspectorWallet;
            _actionEnabled = view.PurchaseBtn.interactable;
            _action = view.PurchaseBtnLabel.text;
            _style = view.PurchaseBtnLabel.fontStyle;
            _raycast = view.InspectorMessage.raycastTarget;
            view.InspectorMessage.raycastTarget = true;
            string key = UpgradeInput.DisplayLabel(Plugin.Keybinds?.PlayerMenuCompareSuit, string.Empty);
            _hint = key.Length > 0 ? $"HOLD [{key}] OR HERE TO COMPARE" : "HOLD HERE TO COMPARE";
            view.InspectorMessage.text = _hint;
            _comparison = default;
            _comparison.Update(false, KeyDown, false);
        }

        internal void Tick()
        {
            bool pressed = KeyDown;
            if (!pressed && !_pointerDown && !ShowWorn)
            {
                _comparison.Update(true, false, false);
                return;
            }

            bool available = Application.isFocused && !ModalPopupOpen && !IsTextInputFocused()
                && !(_themePicker?.Root != null && _themePicker.Root.activeSelf)
                && _activeCosCategory == CosCatSuits && location == nameof(showPlayerLevel);
            if (!available) _pointerDown = false;
            if (_comparison.Update(available, pressed, _pointerDown)) Apply();
        }

        internal void Cancel()
        {
            _pointerDown = false;
            if (_comparison.Update(false, KeyDown, false)) Apply();
        }

        private void Apply()
        {
            // A wallet-only redraw would unbind the hold target. Defer it until release,
            // then rebind before any click can reach an action with outdated affordability.
            _inspectorWallet = _comparison.WatchedWallet(_quotedWallet);
            InvalidateEmployeePreviewModel();
            if (_inspectorWallet.HasValue && _inspectorWallet.Value != SafeCurrency())
            {
                showPlayerLevel();
                return;
            }

            // Only the preview resolver changes. The selected card, camera yaw, action's quote,
            // focus target and the player's actual equipped suit all remain untouched.
            _view.InspectorMessage.text = _comparison.Hint(_hint);
            _view.PurchaseBtnLabel.text = ShowWorn ? "COMPARING" : _action;
            SetPurchaseButtonInteractable(_view.PurchaseBtn, _view.PurchaseBtnLabel, _comparison.CanAct(_actionEnabled));
            if (!ShowWorn) _view.PurchaseBtnLabel.fontStyle = _style;
            WriteFooterHint();
            MarkHudSurfaceDirty();
            BindPlayerPreview();
        }

        public void OnPointerDown(PointerEventData e)
        {
            if (_suitCompare != this || e.button != PointerEventData.InputButton.Left) return;
            _pointerDown = true;
            Tick();
        }

        public void OnPointerUp(PointerEventData e)
        {
            if (!_pointerDown || e.button != PointerEventData.InputButton.Left) return;
            _pointerDown = false;
            Tick();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused && _suitCompare == this) Cancel();
        }

        private void OnDisable()
        {
            if (_suitCompare != this) return;
            _suitCompare = null;
            if (_view?.InspectorMessage != null) _view.InspectorMessage.raycastTarget = _raycast;
            if (ShowWorn) InvalidateEmployeePreviewModel();
            _pointerDown = false;
            _view = null;
        }
    }
}
