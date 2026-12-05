using GameNetcodeStuff;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    internal static class PlayerControllerBPatch
    {
        // -
        //  LONE WOLF - Activation poll + stamina bonus
        // -

        /// <summary>
        /// Drives Lone Wolf from the local player's Update: a throttled poll re-derives whether
        /// the local player is isolated. Recovery is applied around LateUpdate.
        ///
        /// The guard deliberately does not require <c>isPlayerControlled</c>: a local player who
        /// dies stops being controlled, and Evaluate must still run so its eligibility check
        /// clears the buff on the next frame instead of at round cleanup.
        ///
        /// Activation is a poll, not a death trigger: a death is only one of the ways the survivor
        /// count changes, and an edge trigger never sees a teammate walking back out of the ship or
        /// being revived.
        /// </summary>
        internal static void TickLocalPlayer(PlayerControllerB player)
        {
            if (!player.IsOwner || player != GameNetworkManager.Instance?.localPlayerController) return;

            LoneWolfUpgrade.Evaluate(player);

        }

        // -
        //  LONE WOLF - Round end / disconnect cleanup
        // -
        //
        // Teardown only. The per-round activation and deactivation transitions are handled by the
        // poll in TickLocalPlayer; a revived teammate is inside the ship and the poll sees it.
        // These reactions clear the isolation state and the homeward speed bonus at teardown.

        /// <summary>The ship leaving ends the run; drop the buff without waiting for the poll.</summary>
        internal static void OnShipLeft()
        {
            LoneWolfUpgrade.Cleanup();
        }

        internal static void OnEndOfGame()
        {
            LoneWolfUpgrade.Cleanup();
        }

        internal static void OnDisconnected()
        {
            LoneWolfUpgrade.Cleanup();
        }
    }
}
