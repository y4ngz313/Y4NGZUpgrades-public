using System;
using System.Collections.Generic;
using System.Globalization;

namespace Y4NGZUpgrades.Patches
{
    internal struct FieldTabletCrewMember
    {
        public int Slot;
        public string Name;
        public bool IsLocal;
        public bool Dead;
        public bool Inside;
        public int Health;
    }

    internal struct FieldTabletCrewRowSpec
    {
        public int Slot;
        public string Name;
        public FieldTabletColorRole NameRole;
        public bool ShowYou;
        public string Place;
        public FieldTabletColorRole PlaceRole;
        public string Health;
        public FieldTabletColorRole HealthRole;
        public bool CanLocate;
    }

    internal static class FieldTabletCrewPlan
    {
        internal const string YouTag = "YOU";
        private static readonly string[] HealthDetails = new string[1000];
        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<int, string> FallbackNames = new Dictionary<int, string>();
        private static int _alive, _total;
        private static string _aliveDetail;

        internal static void Build(FieldTabletCrewMember[] members, int count, List<FieldTabletCrewRowSpec> rows)
        {
            rows.Clear();
            for (int i = 0; i < count; i++)
            {
                FieldTabletCrewMember member = members[i];
                int health = Math.Max(0, Math.Min(999, member.Health));
                rows.Add(new FieldTabletCrewRowSpec
                {
                    Slot = member.Slot,
                    Name = NameFor(member),
                    NameRole = member.Dead ? FieldTabletColorRole.Dim : FieldTabletColorRole.Green,
                    ShowYou = member.IsLocal,
                    Place = member.Dead ? "DEAD" : member.Inside ? "INSIDE" : "OUTSIDE",
                    PlaceRole = member.Dead ? FieldTabletColorRole.Red : FieldTabletColorRole.Green,
                    Health = member.Dead ? string.Empty : HealthDetails[health] ?? (HealthDetails[health] = "HP " + health.ToString(CultureInfo.InvariantCulture)),
                    HealthRole = health < 50 ? FieldTabletColorRole.Amber : FieldTabletColorRole.Green,
                    CanLocate = !member.Dead && !member.IsLocal
                });
            }
        }

        internal static string AliveDetail(int alive, int total)
        {
            if (_aliveDetail == null || alive != _alive || total != _total)
            {
                _alive = alive;
                _total = total;
                _aliveDetail = alive.ToString(CultureInfo.InvariantCulture) + "/" + total.ToString(CultureInfo.InvariantCulture) + " ALIVE";
            }
            return _aliveDetail;
        }

        private static string NameFor(in FieldTabletCrewMember member)
        {
            if (string.IsNullOrEmpty(member.Name))
            {
                if (!FallbackNames.TryGetValue(member.Slot, out string fallback))
                {
                    fallback = "PLAYER " + ((long)member.Slot + 1).ToString(CultureInfo.InvariantCulture);
                    FallbackNames.Add(member.Slot, fallback);
                }
                return fallback;
            }
            if (!Names.TryGetValue(member.Name, out string name))
            {
                // The pure plan caps untrusted names at the common 32-character line budget.
                name = FieldTabletLayout.FitChars(member.Name.ToUpperInvariant(), 32);
                Names.Add(member.Name, name);
            }
            return name;
        }
    }
}
