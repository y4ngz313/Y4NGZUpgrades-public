using System;
using System.Collections.Generic;
using System.Globalization;

namespace Y4NGZUpgrades.Patches
{
    internal enum FieldTabletUplinkPhase : byte { None, Linking, Linked }

    internal struct FieldTabletFacilityInputs
    {
        public int Tier;
        public bool InFacility;
        public FieldTabletUplinkPhase Uplink;
        public float UplinkProgress;
        public float UplinkSecondsLeft;
        public int StashCodeCount;
        public int CamerasOnline;
        public bool AlarmOn;
        public bool MainframeHacked;
        public bool SecurityAlarmActive;
        public bool LockdownActive;
        public float AlarmCooldownSeconds;
        public float LockdownCooldownSeconds;
    }

    internal struct FieldTabletUplinkScreen
    {
        public string Title;
        public FieldTabletColorRole TitleRole;
        public float BarFill;
        public bool ShowBar;
        public string Note;
        public FieldTabletColorRole NoteRole;
    }

    internal struct FieldTabletCameraEntry
    {
        public int Id;
        public string Label;
        public bool Offline;
    }

    internal static class FieldTabletFacilityPlan
    {
        internal const int RequiredTier = 1;
        // The one source of the uplink channel duration; the runtime ticks against it and the row text is built from it.
        internal const float UplinkSeconds = 10f;
        internal static readonly string UplinkRowDetail = CeilSeconds(UplinkSeconds).ToString(CultureInfo.InvariantCulture) + "S";
        private static readonly Dictionary<int, string> Cooldowns = new Dictionary<int, string>();
        private static readonly Dictionary<int, string> SecondsLeft = new Dictionary<int, string>();
        private static readonly Dictionary<int, string> CodeCounts = new Dictionary<int, string>();
        private static readonly Dictionary<int, string> CameraCounts = new Dictionary<int, string>();
        private static readonly Dictionary<int, string> CameraFallbacks = new Dictionary<int, string>();
        private static readonly Dictionary<string, string> CameraLabels = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> CodeLabels = new Dictionary<string, string>(StringComparer.Ordinal);

        internal static void BuildRoot(in FieldTabletFacilityInputs inputs, List<FieldTabletRowSpec> rows)
        {
            rows.Clear();
            if (inputs.Uplink == FieldTabletUplinkPhase.Linking)
                return;
            if (inputs.Uplink == FieldTabletUplinkPhase.None)
            {
                rows.Add(Row("ESTABLISH UPLINK", UplinkRowDetail, inputs.InFacility && inputs.Tier >= RequiredTier,
                    false, FieldTabletRowAction.EstablishUplink));
                return;
            }

            bool tier = inputs.Tier >= RequiredTier;
            bool alarmCooling = inputs.AlarmCooldownSeconds > 0f;
            bool lockdownCooling = inputs.LockdownCooldownSeconds > 0f;
            rows.Add(Gated("LOCKER CODES", Number(CodeCounts, inputs.StashCodeCount, "", " CODES"), tier,
                true, true, FieldTabletRowAction.OpenStashCodes));
            rows.Add(Gated("CAMERAS", Number(CameraCounts, inputs.CamerasOnline, "", " ONLINE"), tier,
                true, true, FieldTabletRowAction.OpenCameras));
            rows.Add(Gated(inputs.AlarmOn ? "ALARM OFF" : "ALARM ON",
                !inputs.MainframeHacked ? "NEEDS HACK" : alarmCooling ? "BUSY" : inputs.AlarmOn ? "ACTIVE" : "QUIET",
                tier, inputs.MainframeHacked && !alarmCooling, false, FieldTabletRowAction.AlarmToggle));
            rows.Add(Gated("SILENCE ALARM", alarmCooling ? "BUSY" : inputs.SecurityAlarmActive ? "SEC ACTIVE" : "SEC QUIET",
                tier, !alarmCooling, false, FieldTabletRowAction.AlarmSilence));
            rows.Add(Gated(inputs.LockdownActive ? "LOCKDOWN END" : "LOCKDOWN BEGIN",
                lockdownCooling ? FormatCooldown(inputs.LockdownCooldownSeconds) : inputs.LockdownActive ? "GATES DOWN" : "READY",
                tier, !lockdownCooling, false, FieldTabletRowAction.Lockdown,
                lockdownCooling ? FieldTabletColorRole.Amber : FieldTabletColorRole.Green));
        }

        internal static FieldTabletUplinkScreen Uplink(in FieldTabletFacilityInputs inputs)
        {
            bool linking = inputs.Uplink == FieldTabletUplinkPhase.Linking;
            return new FieldTabletUplinkScreen
            {
                Title = linking ? "ESTABLISHING UPLINK" : string.Empty,
                TitleRole = FieldTabletColorRole.Green,
                ShowBar = linking,
                BarFill = linking ? Math.Max(0f, Math.Min(1f, inputs.UplinkProgress)) : 0f,
                Note = linking ? Number(SecondsLeft, CeilSeconds(inputs.UplinkSecondsLeft), "", "S LEFT")
                    : inputs.Uplink == FieldTabletUplinkPhase.None ? "INSIDE A FACILITY ONLY" : string.Empty,
                NoteRole = linking ? FieldTabletColorRole.Amber : FieldTabletColorRole.Dim
            };
        }

        internal static void BuildCameras(FieldTabletCameraEntry[] cameras, int count, float cameraCooldownSeconds, List<FieldTabletRowSpec> rows)
        {
            rows.Clear();
            if (count == 0)
            {
                rows.Add(Row("NO CAMERAS FOUND", string.Empty, false, false, FieldTabletRowAction.None));
                return;
            }
            bool cooling = cameraCooldownSeconds > 0f;
            for (int i = 0; i < count; i++)
            {
                FieldTabletCameraEntry camera = cameras[i];
                string label;
                if (string.IsNullOrWhiteSpace(camera.Label))
                    label = Number(CameraFallbacks, camera.Id, "CAM_", "");
                else if (!CameraLabels.TryGetValue(camera.Label, out label))
                {
                    label = FieldTabletLayout.FitChars(camera.Label.ToUpperInvariant(), FieldTabletLayout.MaxChars(FieldTabletLayout.RowLabel));
                    CameraLabels.Add(camera.Label, label);
                }
                FieldTabletRowSpec row = Row(label, camera.Offline ? "OFFLINE" : cooling ? FormatCooldown(cameraCooldownSeconds) : "OFF",
                    !camera.Offline && !cooling, false, FieldTabletRowAction.DisableCamera);
                row.DetailRole = camera.Offline ? FieldTabletColorRole.Dim : cooling ? FieldTabletColorRole.Amber : FieldTabletColorRole.Green;
                row.Payload = camera.Id;
                rows.Add(row);
            }
        }

        internal static void BuildStashCodes(IReadOnlyList<string> formattedCodes, List<FieldTabletRowSpec> rows)
        {
            rows.Clear();
            if (formattedCodes == null || formattedCodes.Count == 0)
            {
                rows.Add(Row("NO CODES ON FILE", string.Empty, false, false, FieldTabletRowAction.None));
                return;
            }
            for (int i = 0; i < formattedCodes.Count; i++)
            {
                string code = formattedCodes[i] ?? string.Empty;
                if (!CodeLabels.TryGetValue(code, out string label))
                {
                    label = FieldTabletLayout.FitChars("CODE " + code.ToUpperInvariant(), 32);
                    CodeLabels.Add(code, label);
                }
                rows.Add(Row(label, string.Empty, false, false, FieldTabletRowAction.None));
            }
        }

        internal static string FormatCooldown(float remainingSeconds)
            => Number(Cooldowns, CeilSeconds(remainingSeconds), "CD ", "S");

        private static int CeilSeconds(float seconds) => (int)Math.Ceiling(Math.Max(0f, seconds));

        private static string Number(Dictionary<int, string> cache, int value, string prefix, string suffix)
        {
            if (!cache.TryGetValue(value, out string text))
            {
                text = prefix + value.ToString(CultureInfo.InvariantCulture) + suffix;
                cache.Add(value, text);
            }
            return text;
        }

        private static FieldTabletRowSpec Gated(string label, string detail, bool tier, bool available, bool opens,
            FieldTabletRowAction action, FieldTabletColorRole detailRole = FieldTabletColorRole.Green)
        {
            FieldTabletRowSpec row = Row(label, tier ? detail : "TIER 1", tier && available, opens, action);
            // Only numerical cooldowns are amber; other lock reasons stay dim.
            row.DetailRole = !tier ? FieldTabletColorRole.Dim : detailRole == FieldTabletColorRole.Amber ? detailRole
                : available ? FieldTabletColorRole.Green : FieldTabletColorRole.Dim;
            return row;
        }

        private static FieldTabletRowSpec Row(string label, string detail, bool enabled, bool opens, FieldTabletRowAction action)
            => new FieldTabletRowSpec
            {
                Label = label,
                LabelRole = enabled ? FieldTabletColorRole.Green : FieldTabletColorRole.Dim,
                Detail = detail,
                DetailRole = enabled ? FieldTabletColorRole.Green : FieldTabletColorRole.Dim,
                Enabled = enabled,
                OpensPage = opens,
                Action = action
            };
    }
}
