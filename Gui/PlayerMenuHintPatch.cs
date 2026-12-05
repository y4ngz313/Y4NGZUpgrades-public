using HarmonyLib;

namespace Y4NGZUpgrades.Gui;

[HarmonyPatch]
internal static class PlayerMenuHintPatch
{
    [HarmonyPatch(typeof(HUDManager), nameof(HUDManager.ChangeControlTip),
        new[] { typeof(int), typeof(string), typeof(bool) })]
    [HarmonyPostfix]
    private static void ChangeControlTipPostfix(HUDManager __instance)
    {
        PlayerMenuHint.AfterVanillaWrite(__instance);
    }

    [HarmonyPatch(typeof(HUDManager), nameof(HUDManager.ClearControlTips))]
    [HarmonyPostfix]
    private static void ClearControlTipsPostfix(HUDManager __instance)
    {
        PlayerMenuHint.AfterVanillaWrite(__instance);
    }

    [HarmonyPatch(typeof(HUDManager), nameof(HUDManager.ChangeControlTipMultiple),
        new[] { typeof(string[]), typeof(bool), typeof(Item) })]
    [HarmonyPostfix]
    private static void ChangeControlTipMultiplePostfix(HUDManager __instance)
    {
        PlayerMenuHint.AfterVanillaWrite(__instance);
    }
}
