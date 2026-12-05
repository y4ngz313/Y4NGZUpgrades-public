using System.Collections.Generic;
using System.Globalization;

namespace Y4NGZUpgrades.Patches
{
    internal struct FieldTabletOpsInputs
    {
        public bool ScrapSwept;
        public int ScrapValue;
        public int ScrapCount;
        public int CrewAlive;
        public int CrewTotal;
        public int ThreatsInside;
        public bool QuotaKnown;
        public int QuotaFulfilled;
        public int ProfitQuota;
        public int ShipScrapValue;
    }

    internal static class FieldTabletOpsPlan
    {
        private static int _scrapValue, _scrapCount, _threats, _fulfilled, _quota, _shipValue;
        private static string _scrapDetail, _threatDetail, _quotaDetail;

        internal static void Build(in FieldTabletOpsInputs inputs, List<FieldTabletRowSpec> rows)
        {
            rows.Clear();
            if (inputs.ScrapSwept && (_scrapDetail == null || inputs.ScrapValue != _scrapValue || inputs.ScrapCount != _scrapCount))
            {
                _scrapValue = inputs.ScrapValue;
                _scrapCount = inputs.ScrapCount;
                _scrapDetail = "$" + Number(_scrapValue) + " / " + Number(_scrapCount);
            }
            if (_threatDetail == null || inputs.ThreatsInside != _threats)
            {
                _threats = inputs.ThreatsInside;
                _threatDetail = Number(_threats) + " INSIDE";
            }
            if (inputs.QuotaKnown && (_quotaDetail == null || inputs.QuotaFulfilled != _fulfilled || inputs.ProfitQuota != _quota || inputs.ShipScrapValue != _shipValue))
            {
                _fulfilled = inputs.QuotaFulfilled;
                _quota = inputs.ProfitQuota;
                _shipValue = inputs.ShipScrapValue;
                // Exceptional totals still obey the shared line budget; normal totals are exact.
                _quotaDetail = FieldTabletLayout.FitChars("$" + Number(_fulfilled) + "/" + Number(_quota) + "  SHIP $" + Number(_shipValue), 32);
            }
            rows.Add(Row("SCRAP CHECK", inputs.ScrapSwept ? _scrapDetail : "--",
                inputs.ScrapSwept ? FieldTabletColorRole.Green : FieldTabletColorRole.Dim, true, false, FieldTabletRowAction.ScrapCheck));
            rows.Add(Row("CREW", FieldTabletCrewPlan.AliveDetail(inputs.CrewAlive, inputs.CrewTotal),
                FieldTabletColorRole.Green, true, true, FieldTabletRowAction.OpenCrew));
            rows.Add(Row("THREATS", _threatDetail, inputs.ThreatsInside > 0 ? FieldTabletColorRole.Red : FieldTabletColorRole.Green,
                false, false, FieldTabletRowAction.None));
            rows.Add(Row("QUOTA", inputs.QuotaKnown ? _quotaDetail : "--",
                inputs.QuotaKnown ? FieldTabletColorRole.Green : FieldTabletColorRole.Dim, false, false, FieldTabletRowAction.None));
        }

        private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

        private static FieldTabletRowSpec Row(string label, string detail, FieldTabletColorRole role, bool enabled, bool opensPage, FieldTabletRowAction action)
            => new FieldTabletRowSpec
            {
                Label = label, LabelRole = FieldTabletColorRole.Green, Detail = detail, DetailRole = role,
                Enabled = enabled, OpensPage = opensPage, Action = action
            };
    }
}
