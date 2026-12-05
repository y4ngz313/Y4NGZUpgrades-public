using TMPro;
using UnityEngine;

namespace Y4NGZUpgrades.Gui;

public partial class PurchaseMenu
{
    // The upgrade inspector's ability lines in DescScroll: the activation tip (AbilityControls) and the
    // live readout (AbilityStatus), which refreshes in place. The dormant-ownership note (#435) is a
    // separate footnote under the description.
    private static void BindAbilityInspectorText(string id)
    {
        InspectorView inspector = _inspector;
        if (inspector == null) return;

        string activationTip = AbilityControlTips.Instruction(id);
        if (!string.IsNullOrEmpty(activationTip))
            ShowInspectorLabel(inspector.AbilityControls, activationTip);

        string status = AbilityInspectorStatus.Describe(id);
        if (string.IsNullOrEmpty(status)) return;
        TextMeshProUGUI label = inspector.AbilityStatus;
        ShowInspectorLabel(label, status);
        AbilityStatusText readout = label.GetComponent<AbilityStatusText>();
        if (readout == null) readout = label.gameObject.AddComponent<AbilityStatusText>();
        readout.Bind(label, id);
    }

    // Sits on the inspector's AbilityStatus label and runs only while that label is shown. A countdown
    // updates in place, without rebuilding the list or moving its scroll/focus position.
    private sealed class AbilityStatusText : MonoBehaviour
    {
        private TMP_Text _label;
        private string _id;
        private float _nextRefresh;

        internal void Bind(TMP_Text label, string id) { _label = label; _id = id; _nextRefresh = 0f; }

        private void Update()
        {
            if (_label == null || Time.unscaledTime < _nextRefresh) return;
            _nextRefresh = Time.unscaledTime + 0.25f;
            string status = AbilityInspectorStatus.Describe(_id) ?? string.Empty;
            if (_label.text != status) _label.text = status;
        }
    }
}
