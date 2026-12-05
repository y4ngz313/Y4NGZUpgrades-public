namespace Y4NGZUpgrades.Gui;

/// <summary>
/// Field Mechanic's summary and effect lines follow the ladder sold: locked doors, then ship
/// battery repair with Ship Systems (#806).
/// </summary>
internal static class FieldMechanicCopy
{
    internal const string Doors = "Unlock locked doors";
    internal const string BatteryRepair =
        "The ship battery can be repaired.";

    private static readonly string[] FullLevels = { Doors, BatteryRepair };
    private static readonly string[] WithoutBattery = { Doors };

    /// <summary>
    /// The summary sentence for the ladder sold; it names only the effects that ladder offers.
    /// </summary>
    internal static string SelectSummary(bool shipSystems)
    {
        return shipSystems
            ? "Unlock locked doors and repair the ship battery."
            : "Unlock locked doors.";
    }

    /// <summary>
    /// One effect line per level the row sells, in order.
    /// </summary>
    internal static string[] SelectLevels(bool shipSystems)
    {
        return shipSystems ? FullLevels : WithoutBattery;
    }
}
