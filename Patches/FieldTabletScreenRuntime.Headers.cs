using System;
using System.Text;
using GameNetcodeStuff;
using UnityEngine;
using static Y4NGZUpgrades.Patches.TerminalUiKit;

namespace Y4NGZUpgrades.Patches
{
    internal static partial class FieldTabletScreenRuntime
    {
        private static readonly StringBuilder HeaderText = new StringBuilder(192);
        private static readonly string[] HeaderRoleTags = new string[6];
        // The info line last composed into Header/Info; cleared with the write caches.
        private static FieldTabletInfoLine _appliedInfoLine;
        private static bool _infoLineApplied;

        // The existing text tick owns all live observations; ordinary frames only paint cached rows.
        // Explicit input invalidation also reaches this before rendering the changed view.
        private static void RefreshDynamicScreenData(PlayerControllerB player)
        {
            if (_mode == TabletScreenMode.Boot || !ShouldRefreshDynamicText(Time.unscaledTime))
                return;

            TimeOfDay day = TimeOfDay.Instance;
            string clock = FieldTabletHeaderPlan.Clock(day != null && day.currentDayTimeStarted,
                day != null ? day.normalizedTimeOfDay : 0f, day != null ? day.numberOfHours : 0);
            FieldTabletInfoLine info;
            // The target screen overlays every tab and owns the header while it shows.
            if (AimMachine.ShowsTarget)
                info = FieldTabletHeaderPlan.Target(AimMachine.Target.Distance);
            else
            {
                switch (_mode)
                {
                    case TabletScreenMode.Radar:
                        info = FieldTabletHeaderPlan.Map(_radarZoom);
                        break;
                    case TabletScreenMode.Ops:
                        RefreshListRows(player);
                        info = FieldTabletHeaderPlan.Ops(_mainframeSelection, MainframeRows.Count, FieldTabletLayout.VisibleRows);
                        break;
                    case TabletScreenMode.Crew:
                        RefreshListRows(player);
                        info = FieldTabletHeaderPlan.Crew(_mainframeSelection, CrewRows.Count, FieldTabletLayout.VisibleRows);
                        break;
                    case TabletScreenMode.Facility:
                        RefreshListRows(player);
                        info = FieldTabletHeaderPlan.Facility(_facilityInputs.Uplink, _mainframeSelection, MainframeRows.Count, FieldTabletLayout.VisibleRows);
                        break;
                    case TabletScreenMode.Drone:
                        RefreshCommandRows();
                        info = FieldTabletHeaderPlan.Drone(CourierDroneApi.Status().StatusText);
                        break;
                    default:
                        return;
                }
            }
            RenderHeaderLine(info, clock);
        }

        // Header/Info carries the label and value as rich-text spans that keep the plan's roles; the
        // counter is its own node (Header/Counter), shown only while the plan gives one. Only changed
        // plan fields compose a new string; time-only ticks reuse the prior text.
        private static void RenderHeaderLine(in FieldTabletInfoLine info, string clock)
        {
            if (_view == null)
                return;

            Gui.HeaderView header = _view.Header;
            if (!_infoLineApplied
                || _appliedInfoLine.LabelRole != info.LabelRole || _appliedInfoLine.ValueRole != info.ValueRole
                || !string.Equals(_appliedInfoLine.Label, info.Label, StringComparison.Ordinal)
                || !string.Equals(_appliedInfoLine.ValueGap, info.ValueGap, StringComparison.Ordinal)
                || !string.Equals(_appliedInfoLine.Value, info.Value, StringComparison.Ordinal))
            {
                _infoLineApplied = true;
                _appliedInfoLine = info;
                HeaderText.Clear();
                AppendHeaderPart(info.Label, info.LabelRole);
                HeaderText.Append(info.ValueGap);
                AppendHeaderPart(info.Value, info.ValueRole);
                SetTextIfChanged(header.Info, HeaderText.ToString());
            }

            bool hasCounter = !string.IsNullOrEmpty(info.Counter);
            SetActiveIfChanged(header.Counter.gameObject, hasCounter);
            if (hasCounter)
            {
                SetTextIfChanged(header.Counter, info.Counter);
                SetColorIfChanged(header.Counter, ResolveColor(info.CounterRole));
            }
            SetTextIfChanged(header.Clock, clock);
        }

        private static void AppendHeaderPart(string text, FieldTabletColorRole role)
        {
            if (string.IsNullOrEmpty(text))
                return;
            int index = (int)role;
            string tag = HeaderRoleTags[index];
            if (tag == null)
            {
                tag = "<color=#" + ColorUtility.ToHtmlStringRGBA(ResolveColor(role)) + ">";
                HeaderRoleTags[index] = tag;
            }
            HeaderText.Append(tag).Append(text).Append("</color>");
        }
    }
}
