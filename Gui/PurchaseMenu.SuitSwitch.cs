using System;
using System.Reflection;
using HarmonyLib;

namespace Y4NGZUpgrades.Gui;

public partial class PurchaseMenu
{
    // - Suit switching (reflection - defensive across game versions) -
    private static bool        _suitReflResolved;
    private static MethodInfo  _switchSuitMethod;  // UnlockableSuit.SwitchSuitForPlayer

    private static void ResolveSuitReflection()
    {
        if (_suitReflResolved) return;
        _suitReflResolved = true;
        try
        {
            var t = AccessTools.TypeByName("UnlockableSuit");
            if (t != null)
            {
                _switchSuitMethod = t.GetMethod("SwitchSuitForPlayer",
                    BindingFlags.Public | BindingFlags.Static);
            }
        }
        catch { }
    }

    private static void TrySwitchSuit(int unlockableId)
    {
        var player = StartOfRound.Instance?.localPlayerController;
        if (player == null) return;

        ResolveSuitReflection();
        try
        {
            if (_switchSuitMethod != null)
            {
                var pars = _switchSuitMethod.GetParameters();
                // Common signatures: (PlayerControllerB, int) or (PlayerControllerB, int, bool)
                if (pars.Length == 2)
                {
                    _switchSuitMethod.Invoke(null, new object[] { player, unlockableId });
                    InvalidateEmployeePreviewModel();
                }
                else if (pars.Length == 3)
                {
                    _switchSuitMethod.Invoke(null, new object[] { player, unlockableId, true });
                    InvalidateEmployeePreviewModel();
                }
                return;
            }
        }
        catch (Exception e)
        {
            Plugin.ExtendedLogging($"SwitchSuitForPlayer failed: {e.Message}");
        }

        // Fallback: direct material assignment so the local player visibly changes.
        try
        {
            var sor = StartOfRound.Instance;
            if (sor?.unlockablesList?.unlockables != null
                && unlockableId >= 0 && unlockableId < sor.unlockablesList.unlockables.Count)
            {
                var u = sor.unlockablesList.unlockables[unlockableId];
                if (u?.suitMaterial != null && player.thisPlayerModel != null)
                {
                    player.thisPlayerModel.material = u.suitMaterial;
                    InvalidateEmployeePreviewModel();
                }
            }
        }
        catch { }
    }
}
