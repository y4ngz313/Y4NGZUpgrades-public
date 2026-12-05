using System.Collections.Generic;
using GameNetcodeStuff;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Y4NGZUpgrades.Gui;
using static Y4NGZUpgrades.Patches.TerminalUiKit;

namespace Y4NGZUpgrades.Patches
{
    internal static partial class FieldTabletScreenRuntime
    {
        private static void RenderTabletBootView(PlayerControllerB player)
        {
            ShowBody(ScreenBody.Boot);
            BootView boot = _view.Boot;

            float elapsed = Mathf.Max(0f, Time.unscaledTime - _openedAt);
            float progress = Mathf.Clamp01(elapsed / BootSeconds);
            float transition = Mathf.Clamp01((elapsed - BootSeconds) / BootTransitionSeconds);
            SetTextIfChanged(boot.Title, BootTitleText);
            float pulse = Mathf.Lerp(0.78f, 1f, Mathf.PingPong(Time.unscaledTime * 2.4f, 1f));
            if (boot.Title.alpha != pulse)
                boot.Title.alpha = pulse;
            if (boot.BarFill.fillAmount != progress)
                boot.BarFill.fillAmount = progress;
            float fade = transition > 0f ? Mathf.Lerp(1f, 0.15f, transition) : 1f;
            if (boot.Boot.alpha != fade)
                boot.Boot.alpha = fade;
            // MAP stays hidden under the boot screen, but its texture renders through the fade so
            // the landing screen is live the moment the boot ends.
            if (transition > 0f)
                RefreshTabletRadarContent(player);
        }

        private static void RenderTabletRadarView(PlayerControllerB player)
        {
            ShowBody(ScreenBody.Map);
            RefreshTabletRadarContent(player);
        }

        private static void RefreshTabletRadarContent(PlayerControllerB player)
        {
            // The focus raycast runs inside the throttle, only when a radar render is due.
            _radarRendered = TryRenderRadarTextureThrottled(player, null, player.isInsideFactory, player.isInHangarShipRoom, updateMarkers: true);
            ShowRadarPicture(_view.Map.Picture, _radarRendered);
        }

        // The radar render texture, drawn only once rendered. Writes only the texture and the enabled state;
        // the pictures' tint is written once at build (MapPictureTint, FeedPictureTint).
        private static void ShowRadarPicture(RawImage picture, bool rendered)
        {
            if (_radarTexture != null && !ReferenceEquals(picture.texture, _radarTexture))
                picture.texture = _radarTexture;
            SetEnabledIfChanged(picture, rendered);
        }

        private static void RenderTabletDroneView(PlayerControllerB player)
        {
            ShowBody(ScreenBody.Drone);
            DroneView view = _view.Drone;

            CourierDroneStatus drone = CourierDroneApi.Status();
            bool hasDrone = drone.Deployed;
            float healthNormalized = drone.HealthNormalized;
            RenderSegmentBar(_view.HpSegments, hasDrone ? healthNormalized : 0f, healthNormalized <= 0.3f ? ScreenRed : ScreenGreen);
            RenderSegmentBar(_view.CargoSegments, hasDrone ? drone.CargoNormalized : 0f, ScreenGreen);
            RefreshDroneCargoValue(view.Cargo, drone, hasDrone);

            if (hasDrone)
                _radarRendered = TryRenderRadarTextureThrottled(player, drone.Position + Vector3.up * 0.06f, drone.Inside, inShipRoom: false, updateMarkers: false);
            bool feedRendered = hasDrone && _radarRendered;
            ShowRadarPicture(view.FeedPicture, feedRendered);
            SetActiveIfChanged(view.FeedDroneMarker.gameObject, feedRendered);

            RenderRows(_view.DroneRows, CommandRows, _commandSelection, ref _commandWindowStart);
        }

        // Ten segments: the lit share in the bar's colour, the rest in the empty tint.
        private static void RenderSegmentBar(FieldTabletUiList<SegmentView> bar, float normalized, Color litColor)
        {
            IReadOnlyList<SegmentView> segments = ShowList(bar, DroneTelemetrySegments);
            int lit = Mathf.RoundToInt(Mathf.Clamp01(normalized) * segments.Count);
            for (int i = 0; i < segments.Count; i++)
                SetColorIfChanged(segments[i].RootImage, i < lit ? litColor : EmptyTint);
        }

        // "12/25 LB" under the cargo bar; "0/<cap> LB" dim with no drone out. Composed only when
        // a rounded figure moves.
        private static void RefreshDroneCargoValue(TMP_Text target, in CourierDroneStatus drone, bool hasDrone)
        {
            int cargoLb = hasDrone ? Mathf.RoundToInt(Mathf.Max(0f, drone.CargoLb)) : 0;
            int capLb = Mathf.RoundToInt(Mathf.Max(0f, drone.CargoCapLb));
            if (cargoLb != _droneCargoShownLb || capLb != _droneCargoShownCapLb)
            {
                _droneCargoShownLb = cargoLb;
                _droneCargoShownCapLb = capLb;
                _droneCargoText = cargoLb + "/" + capLb + " LB";
            }
            SetTextIfChanged(target, _droneCargoText);
            SetColorIfChanged(target, hasDrone ? ScreenGreen : ScreenDim);
        }

        // OPS, and FACILITY with its uplink part over the same list.
        private static void RenderTabletListView()
        {
            bool facility = _mode == TabletScreenMode.Facility;
            ShowBody(facility ? ScreenBody.Facility : ScreenBody.List);
            RenderRows(_view.ListRows, MainframeRows, _mainframeSelection, ref _mainframeWindowStart);
            if (!facility)
                return;

            FacilityView view = _view.Facility;
            FieldTabletUplinkScreen uplink = FieldTabletFacilityPlan.Uplink(_facilityInputs);
            SetActiveIfChanged(view.Linking, uplink.ShowBar);
            SetActiveIfChanged(view.Note.gameObject, !uplink.ShowBar && !string.IsNullOrEmpty(uplink.Note));
            // While linking the note is the time left under the bar; otherwise it is the facility note.
            TMP_Text note = uplink.ShowBar ? view.TimeLeft : view.Note;
            SetTextIfChanged(note, uplink.Note);
            SetColorIfChanged(note, ResolveColor(uplink.NoteRole));
            if (!uplink.ShowBar)
                return;

            SetTextIfChanged(view.LinkingTitle, uplink.Title);
            SetColorIfChanged(view.LinkingTitle, ResolveColor(uplink.TitleRole));
            Image fill = view.Bar.Fill;
            if (fill.fillAmount != uplink.BarFill)
                fill.fillAmount = uplink.BarFill;
        }

        // One list window of plan rows (OPS, FACILITY, DRONE): the visible rows of the window, each
        // with its selection parts, text and role colours, open arrow and lock glyph.
        private static void RenderRows(FieldTabletUiList<FieldTabletListRowView> list, List<FieldTabletRowSpec> rows, int selection, ref int windowStart)
        {
            int count = rows.Count;
            windowStart = FieldTabletListWindow.Resolve(windowStart, selection, count, FieldTabletLayout.VisibleRows);
            IReadOnlyList<FieldTabletListRowView> slots = ShowList(list, Mathf.Clamp(count - windowStart, 0, FieldTabletLayout.VisibleRows));
            for (int slot = 0; slot < slots.Count; slot++)
            {
                int index = windowStart + slot;
                FieldTabletRowSpec row = rows[index];
                FieldTabletListRowView view = slots[slot];
                bool selected = index == selection;
                SetActiveIfChanged(view.Highlight, selected);
                SetActiveIfChanged(view.Accent, selected);
                SetActiveIfChanged(view.Marker, selected);
                SetTextIfChanged(view.Label, row.Label);
                SetColorIfChanged(view.Label, ResolveColor(row.LabelRole));
                SetTextIfChanged(view.Detail, row.Detail);
                SetColorIfChanged(view.Detail, ResolveColor(row.DetailRole));
                SetActiveIfChanged(view.Open, row.OpensPage);
                SetActiveIfChanged(view.Lock, row.Locked);
            }
        }

        private static void RenderTabletCrewView()
        {
            ShowBody(ScreenBody.Crew);
            int count = CrewRows.Count;
            _mainframeWindowStart = FieldTabletListWindow.Resolve(_mainframeWindowStart, _mainframeSelection, count, FieldTabletLayout.VisibleRows);
            IReadOnlyList<CrewRowView> slots = ShowList(_view.CrewRows, Mathf.Clamp(count - _mainframeWindowStart, 0, FieldTabletLayout.VisibleRows));
            for (int slot = 0; slot < slots.Count; slot++)
            {
                int index = _mainframeWindowStart + slot;
                FieldTabletCrewRowSpec row = CrewRows[index];
                CrewRowView view = slots[slot];
                bool selected = index == _mainframeSelection;
                SetActiveIfChanged(view.Highlight, selected);
                SetActiveIfChanged(view.Accent, selected);
                SetActiveIfChanged(view.Marker, selected);
                SetTextIfChanged(view.Name, row.Name);
                SetColorIfChanged(view.Name, ResolveColor(row.NameRole));
                SetActiveIfChanged(view.You.gameObject, row.ShowYou);
                SetTextIfChanged(view.You, FieldTabletCrewPlan.YouTag);
                SetTextIfChanged(view.Place, row.Place);
                SetColorIfChanged(view.Place, ResolveColor(row.PlaceRole));
                SetTextIfChanged(view.Hp, row.Health);
                SetColorIfChanged(view.Hp, ResolveColor(row.HealthRole));
            }
        }

        // The plates are filled only when the tab set changes; selection (fill, underline, line and
        // name colour, weight) is written only when the lit tab moves. Under a target screen the lit
        // tab stays the one the target was raised from.
        private static void RenderTabBar()
        {
            if (_mode == TabletScreenMode.Boot)
                return;

            FieldTabletTab[] tabs = Tabs;
            if (!ReferenceEquals(tabs, _appliedTabs))
            {
                _appliedTabs = tabs;
                _appliedLitTab = -2;
                _tabPlates = ShowList(_view.Tabs, tabs.Length);
                for (int i = 0; i < _tabPlates.Count; i++)
                {
                    string name = FieldTabletLayout.TabName(tabs[i]);
                    SetTextIfChanged(_tabPlates[i].Sizer, name);
                    SetTextIfChanged(_tabPlates[i].Name, name);
                }
            }

            int litTab = TabIndexForMode(_mode);
            if (litTab == _appliedLitTab)
                return;
            _appliedLitTab = litTab;
            for (int i = 0; i < _tabPlates.Count; i++)
            {
                TabPlateView plate = _tabPlates[i];
                bool lit = i == litTab;
                SetActiveIfChanged(plate.Fill, lit);
                SetActiveIfChanged(plate.Underline, lit);
                SetColorIfChanged(plate.Line, lit ? ScreenGreen : IdleTint);
                SetColorIfChanged(plate.Name, ResolveColor(FieldTabletLayout.TabRole(lit)));
                SetFontStyleIfChanged(plate.Name, lit ? FontStyles.Bold : FontStyles.Normal);
            }
        }
    }
}
