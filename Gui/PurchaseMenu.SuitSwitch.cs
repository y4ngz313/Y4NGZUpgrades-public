using System;

namespace Y4NGZUpgrades.Gui;

public partial class PurchaseMenu
{
    private static void TrySwitchSuit(int unlockableId)
    {
        try
        {
            ProgressionSuitSync.EquipLocalSuit(unlockableId, playAudio: true, persistPreference: true);
        }
        catch (Exception e)
        {
            Plugin.ExtendedLogging($"SwitchSuitForPlayer failed: {e.Message}");
        }
    }
}
