using System;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// One Employee File's counters, saved per save key with Unity's JsonUtility. Unity-free so
    /// the checks project can load an older file's JSON into it.
    /// </summary>
    [Serializable]
    internal sealed class EmployeeStatisticsData
    {
        public int monstersKilled;
        public int stepsTaken;
        public int scrapValueDelivered;
        public int timesDied;
        public float payloadDistancePushedMeters;
        public int surveyBeaconsPlaced;
        public int itemsIncinerated;
        public int whistleblowerDamageDealt;
        public int pestsTrapped;
        public int containmentWavesSurvived;
        public int drillsPlaced;
        public int breakersRestored;
        public float timeSpentOnCctvSeconds;
        // Kept separate from the legacy all-source devicesHacked aggregate. Old saves cannot
        // safely split historical turret/door/tablet work into CCTV, so this begins at zero.
        public int cctvAlarmsSetOff;
        public int cctvDevicesHacked;
        public int devicesHacked;
        public int quotasCompleted;

        internal static string FormatDuration(float seconds)
        {
            int total = Math.Max(0, (int)Math.Floor(seconds));
            int hours = total / 3600;
            int minutes = (total % 3600) / 60;
            int remainingSeconds = total % 60;
            return hours > 0
                ? $"{hours}:{minutes:00}:{remainingSeconds:00}"
                : $"{minutes:00}:{remainingSeconds:00}";
        }

        internal EmployeeStatisticsData Clone()
        {
            return new EmployeeStatisticsData
            {
                monstersKilled = monstersKilled,
                stepsTaken = stepsTaken,
                scrapValueDelivered = scrapValueDelivered,
                timesDied = timesDied,
                payloadDistancePushedMeters = payloadDistancePushedMeters,
                surveyBeaconsPlaced = surveyBeaconsPlaced,
                itemsIncinerated = itemsIncinerated,
                whistleblowerDamageDealt = whistleblowerDamageDealt,
                pestsTrapped = pestsTrapped,
                containmentWavesSurvived = containmentWavesSurvived,
                drillsPlaced = drillsPlaced,
                breakersRestored = breakersRestored,
                timeSpentOnCctvSeconds = timeSpentOnCctvSeconds,
                cctvAlarmsSetOff = cctvAlarmsSetOff,
                cctvDevicesHacked = cctvDevicesHacked,
                devicesHacked = devicesHacked,
                quotasCompleted = quotasCompleted
            };
        }

        internal void Add(EmployeeStatisticsData other)
        {
            if (other == null)
                return;

            monstersKilled = AddClamped(monstersKilled, other.monstersKilled);
            stepsTaken = AddClamped(stepsTaken, other.stepsTaken);
            scrapValueDelivered = AddClamped(scrapValueDelivered, other.scrapValueDelivered);
            timesDied = AddClamped(timesDied, other.timesDied);
            payloadDistancePushedMeters = AddClamped(payloadDistancePushedMeters, other.payloadDistancePushedMeters);
            surveyBeaconsPlaced = AddClamped(surveyBeaconsPlaced, other.surveyBeaconsPlaced);
            itemsIncinerated = AddClamped(itemsIncinerated, other.itemsIncinerated);
            whistleblowerDamageDealt = AddClamped(whistleblowerDamageDealt, other.whistleblowerDamageDealt);
            pestsTrapped = AddClamped(pestsTrapped, other.pestsTrapped);
            containmentWavesSurvived = AddClamped(containmentWavesSurvived, other.containmentWavesSurvived);
            drillsPlaced = AddClamped(drillsPlaced, other.drillsPlaced);
            breakersRestored = AddClamped(breakersRestored, other.breakersRestored);
            timeSpentOnCctvSeconds = AddClamped(timeSpentOnCctvSeconds, other.timeSpentOnCctvSeconds);
            cctvAlarmsSetOff = AddClamped(cctvAlarmsSetOff, other.cctvAlarmsSetOff);
            cctvDevicesHacked = AddClamped(cctvDevicesHacked, other.cctvDevicesHacked);
            devicesHacked = AddClamped(devicesHacked, other.devicesHacked);
            quotasCompleted = AddClamped(quotasCompleted, other.quotasCompleted);
        }

        private static int AddClamped(int left, int right)
        {
            long value = (long)Math.Max(0, left) + Math.Max(0, right);
            return (int)Math.Min(int.MaxValue, value);
        }

        private static float AddClamped(float left, float right)
        {
            if (float.IsNaN(left) || float.IsInfinity(left)) left = 0f;
            if (float.IsNaN(right) || float.IsInfinity(right)) right = 0f;
            return Math.Min(Math.Max(0f, left) + Math.Max(0f, right), 1000000000f);
        }
    }
}
