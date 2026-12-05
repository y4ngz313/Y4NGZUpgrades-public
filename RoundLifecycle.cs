using System;
using HarmonyLib;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// The one place this plugin learns about a round moment. Each moment is a postfix the hub
    /// hooks itself (<c>Install</c>, in RoundLifecycle.Install.cs, which also holds every
    /// subscription list) and an event whose subscribers run in subscription order, each in its
    /// own try/catch.
    /// <list type="bullet">
    /// <item><c>RoundStarted</c>, once per round: <c>StartOfRound.openingDoorsSequence</c>,
    /// started from <c>RoundManager.FinishGeneratingNewLevelClientRpc</c>'s Execute branch on
    /// every peer (<c>StartOfRound.StartGame</c> never runs on a client). A plain postfix on an
    /// iterator method runs at enumerator creation, i.e. exactly when StartCoroutine is called,
    /// with the level scene loaded and ship items present (which SnapshotPreexistingShipScrap
    /// requires).</item>
    /// <item><c>RoundEnded</c>, once per round: an <c>EndOfGame</c> subscriber.
    /// <c>StartOfRound.EndOfGame</c> is started unconditionally from <c>EndOfGameClientRpc</c>'s
    /// Execute branch, outside its <c>planetHasTime</c> guard, so it runs on a no-clock moon
    /// too.</item>
    /// <item><c>EndOfGame</c>, <c>Disconnected</c>, <c>ShipLeft</c>, <c>ShipReadyToLand</c>,
    /// <c>RunReset</c>, every time the method runs: <c>StartOfRound.EndOfGame</c>,
    /// <c>GameNetworkManager.Disconnect</c>, <c>StartOfRound.ShipLeave</c>,
    /// <c>StartOfRound.SetShipReadyToLand</c>, <c>StartOfRound.ResetShip</c>.</item>
    /// <item><c>EndOfGameFirst</c>, <c>DisconnectedFirst</c>: the same two methods from a
    /// <c>Priority.First</c> postfix, only for reactions that must run at that priority.</item>
    /// </list>
    /// The ClientRpc methods themselves are not patched: their bodies execute twice on the host
    /// (send stage, then execute stage). verification/RoundHubChecks compiles this file against
    /// stubs.
    /// </summary>
    internal static partial class RoundLifecycle
    {
        private static bool _startedThisRound;
        private static bool _endedThisRound;

        /// <summary>Fires once per round on every peer, at ship-doors-opening time.</summary>
        internal static event Action RoundStarted;

        /// <summary>Fires once per round on every peer, when the end-of-game sequence starts.</summary>
        internal static event Action RoundEnded;

        /// <summary><c>StartOfRound.EndOfGame</c>, from a <c>Priority.First</c> postfix.</summary>
        internal static event Action EndOfGameFirst;

        /// <summary><c>StartOfRound.EndOfGame</c>, every peer, every call.</summary>
        internal static event Action EndOfGame;

        /// <summary><c>GameNetworkManager.Disconnect</c>, from a <c>Priority.First</c> postfix.</summary>
        internal static event Action DisconnectedFirst;

        /// <summary><c>GameNetworkManager.Disconnect</c>, every call.</summary>
        internal static event Action Disconnected;

        /// <summary><c>StartOfRound.ShipLeave</c>, every call.</summary>
        internal static event Action ShipLeft;

        /// <summary><c>StartOfRound.SetShipReadyToLand</c>, every call.</summary>
        internal static event Action ShipReadyToLand;

        /// <summary><c>StartOfRound.ResetShip</c>, every call.</summary>
        internal static event Action RunReset;

        private static void RaiseRoundStarted()
        {
            if (_startedThisRound)
                return;

            _startedThisRound = true;
            _endedThisRound = false;
            Dispatch(RoundStarted, "RoundStarted");
        }

        private static void RaiseRoundEnded()
        {
            if (_endedThisRound)
                return;

            _endedThisRound = true;
            _startedThisRound = false;
            Dispatch(RoundEnded, "RoundEnded");
        }

        /// <summary>
        /// "The round is definitely over" latch for paths that pay nothing: a mid-round
        /// disconnect, or the orbit transition itself. Clears the lifecycle flags and the
        /// ledger latches so an unfinalized round can never wedge the next one. It never
        /// dispatches RoundEnded — a round abandoned this way has no payout.
        /// </summary>
        private static void ForceRoundOver(string reason)
        {
            _startedThisRound = false;
            _endedThisRound = true;

            // Both helpers are no-ops once the round finalized, so the normal
            // EndOfGame -> SetShipReadyToLand ordering never discards a real payout or the
            // breakdown the XP bar is still presenting.
            ProgressionManager.AbandonUnfinalizedRound(reason);
            EmployeeStatistics.AbandonUnfinalizedRound();
        }

        private static void Dispatch(Action handlers, string label)
        {
            if (handlers == null)
                return;

            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action)list[i])();
                }
                catch (Exception ex)
                {
                    // One misbehaving subscriber must not strand the rest of the round.
                    Plugin.Log?.LogError(
                        $"[RoundLifecycle] {label} subscriber {list[i].Method?.DeclaringType?.Name}.{list[i].Method?.Name} threw: {ex}");
                }
            }
        }

        private static void PostOpeningDoorsSequence()
        {
            RaiseRoundStarted();
        }

        [HarmonyPriority(Priority.First)]
        private static void PostEndOfGameFirst()
        {
            Dispatch(EndOfGameFirst, nameof(EndOfGameFirst));
        }

        private static void PostEndOfGame()
        {
            Dispatch(EndOfGame, nameof(EndOfGame));
        }

        [HarmonyPriority(Priority.First)]
        private static void PostDisconnectFirst()
        {
            Dispatch(DisconnectedFirst, nameof(DisconnectedFirst));
        }

        private static void PostDisconnect()
        {
            Dispatch(Disconnected, nameof(Disconnected));
        }

        private static void PostShipLeave()
        {
            Dispatch(ShipLeft, nameof(ShipLeft));
        }

        private static void PostSetShipReadyToLand()
        {
            Dispatch(ShipReadyToLand, nameof(ShipReadyToLand));
        }

        private static void PostResetShip()
        {
            Dispatch(RunReset, nameof(RunReset));
        }
    }
}
