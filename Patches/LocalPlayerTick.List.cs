using System;
using GameNetcodeStuff;

namespace Y4NGZUpgrades.Patches
{
    internal static partial class LocalPlayerTick
    {
        // The local-player ticks, in the order their Update postfixes ran before. Each tick keeps
        // its own local-player guard.
        private static readonly Action<PlayerControllerB>[] Ticks =
        {
            CommandNetPatch.TickLocalPlayer,
            EscapeArtistDoubleJumpPatch.TickLocalPlayer,
            FieldOperationsTabletPatch.TickLocalPlayer,
            ForemanSupportPatch.TickLocalPlayer,
            LedgeMantlePatch.TickLocalPlayer,
            PanicSlidePatch.TickLocalPlayer,
            PlayerControllerBPatch.TickLocalPlayer,
            ShadowStepPatch.TickLocalPlayer,
            TurretHackerPatch.TickLocalPlayer,
            WorklightBeaconPatch.TickLocalPlayer,
            ProgressionPatches.TickLocalPlayer,
            ProgressionPatches.TickLateJoinRound,
            ProgressionPatches.TickSaveRetry,
        };
    }
}
