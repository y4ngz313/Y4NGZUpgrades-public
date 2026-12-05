using System.Collections.Generic;
using System.Globalization;

namespace Y4NGZUpgrades.Patches
{
    internal enum FieldTabletColorRole : byte { Green, Dim, Amber, Red, Cyan, Panel }

    internal enum FieldTabletRowAction : byte
    {
        None, ScrapCheck, OpenCrew, Locate, EstablishUplink, OpenStashCodes, OpenCameras,
        DisableCamera, AlarmToggle, AlarmSilence, Lockdown
    }

    internal struct FieldTabletRowSpec
    {
        public string Label;
        public FieldTabletColorRole LabelRole;
        public string Detail;
        public FieldTabletColorRole DetailRole;
        public bool Enabled;
        public bool OpensPage;
        public FieldTabletRowAction Action;
        public int Payload;
        public bool Locked;            // lock glyph on the row; only FieldTabletDronePlan sets it
    }

    internal static class FieldTabletListWindow
    {
        // Counts are provider-owned, so cache pairs rather than imposing a lobby-size limit.
        private static readonly Dictionary<long, string> Counters = new Dictionary<long, string>();

        internal static int Wrap(int selected, int delta, int count)
        {
            if (count <= 0)
                return 0;
            long wrapped = ((long)selected + delta) % count;
            return (int)(wrapped < 0 ? wrapped + count : wrapped);
        }

        internal static int Resolve(int start, int selected, int count, int visibleRows)
        {
            if (visibleRows <= 0 || count <= visibleRows)
                return 0;
            if (selected < start)
                start = selected;
            else if (selected >= (long)start + visibleRows)
                start = selected - visibleRows + 1;
            if (start < 0)
                return 0;
            return start > count - visibleRows ? count - visibleRows : start;
        }

        internal static string Counter(int selected, int count, int visibleRows)
        {
            if (count <= visibleRows || count <= 0)
                return string.Empty;
            selected = Wrap(selected, 0, count);
            long key = ((long)count << 32) | (uint)selected;
            if (!Counters.TryGetValue(key, out string value))
            {
                value = (selected + 1).ToString(CultureInfo.InvariantCulture) + "/" + count.ToString(CultureInfo.InvariantCulture);
                Counters.Add(key, value);
            }
            return value;
        }
    }
}
