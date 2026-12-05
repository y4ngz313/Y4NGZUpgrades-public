using GameNetcodeStuff;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// The canonical local-player test. Both parameters are typed <see cref="PlayerControllerB"/>
    /// so every comparison uses Unity's <c>==</c> (a destroyed player equals null).
    /// verification/RoundHubChecks compiles this file against stubs.
    /// </summary>
    internal static class LocalPlayerCheck
    {
        /// <summary>
        /// True for GameNetworkManager's local player, or, while it has none, for the player this
        /// peer owns and controls.
        /// </summary>
        internal static bool IsLocal(PlayerControllerB player)
        {
            return IsLocal(player, GameNetworkManager.Instance?.localPlayerController);
        }

        /// <summary>True for <paramref name="local"/>, or, while it is null, for the player this peer owns and controls.</summary>
        internal static bool IsLocal(PlayerControllerB player, PlayerControllerB local)
        {
            if (player == null)
                return false;
            return player == local || (local == null && player.IsOwner && player.isPlayerControlled);
        }
    }
}
