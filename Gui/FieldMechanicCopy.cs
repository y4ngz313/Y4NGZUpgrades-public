namespace Y4NGZUpgrades.Gui;

/// <summary>
/// Field Mechanic's summary and effect lines follow the ladder sold: locked doors, then ship
/// battery repair with Ship Systems.
/// </summary>
internal static class FieldMechanicCopy
{
    internal const string Doors = "Unlock locked doors";
    internal const string BatteryRepair = "Repair the ship battery";

    private static readonly string[] FullLevels = { Doors, BatteryRepair };
    private static readonly string[] WithoutBattery = { "" };

    /// <summary>
    /// The summary sentence for the ladder sold; it names only the effects that ladder offers.
    /// </summary>
    internal static string SelectSummary(bool shipSystems)
    {
        return shipSystems
            ? "Unlock locked doors by hand and repair the ship battery."
            : "Unlock locked doors by hand without a key.";
    }

    /// <summary>
    /// One effect slot per level the row sells, in order. The single-rank ladder leaves its sole
    /// slot empty because the summary already states the whole effect.
    /// </summary>
    internal static string[] SelectLevels(bool shipSystems)
    {
        return shipSystems ? FullLevels : WithoutBattery;
    }
}
