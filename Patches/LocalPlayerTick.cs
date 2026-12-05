using System;
using GameNetcodeStuff;
using HarmonyLib;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// This plugin's one <c>PlayerControllerB.Update</c> postfix for local-player ticks. The gate
    /// passes either singleton's local player, or the player this peer owns and controls while
    /// GameNetworkManager has none: a superset of every tick's own guard, so a remote player costs
    /// one check. Each tick keeps its guard and runs in its own try/catch, in the order of the list
    /// in LocalPlayerTick.List.cs. The patch class's place in the assembly sets where this postfix
    /// runs among the plugin's other Update postfixes, so the file stays in this folder and
    /// namespace. verification/RoundHubChecks compiles this file against stubs.
    /// </summary>
    [HarmonyPatch]
    internal static partial class LocalPlayerTick
    {
        private static bool[] _reported;

        [HarmonyPatch(typeof(PlayerControllerB), "Update")]
        [HarmonyPostfix]
        private static void PostPlayerUpdate(PlayerControllerB __instance)
        {
            PlayerControllerB gnmLocal = GameNetworkManager.Instance?.localPlayerController;
            bool local = __instance == gnmLocal
                || __instance == StartOfRound.Instance?.localPlayerController
                || (gnmLocal == null && __instance.IsOwner && __instance.isPlayerControlled);
            if (!local)
                return;

            Action<PlayerControllerB>[] ticks = Ticks;
            for (int i = 0; i < ticks.Length; i++)
            {
                try
                {
                    ticks[i](__instance);
                }
                catch (Exception ex)
                {
                    ReportOnce(i, ex);
                }
            }
        }

        private static void ReportOnce(int index, Exception ex)
        {
            _reported ??= new bool[Ticks.Length];
            if (_reported[index])
                return;
            _reported[index] = true;

            Delegate tick = Ticks[index];
            Plugin.Log?.LogError(
                $"[Y4NGZUpgrades.LocalTick] {tick.Method.DeclaringType?.Name}.{tick.Method.Name} threw; " +
                $"the other local ticks still ran and its later throws are not logged this session; check its exception: {ex}");
        }
    }
}
