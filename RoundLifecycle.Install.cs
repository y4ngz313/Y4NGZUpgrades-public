using System;
using System.Reflection;
using HarmonyLib;

namespace Y4NGZUpgrades
{
    internal static partial class RoundLifecycle
    {
        private static bool _installed;

        /// <summary>
        /// Subscribes every round reaction, then hooks each round moment. A moment's subscribers
        /// run in the order they are subscribed below.
        /// </summary>
        internal static void Install(Harmony harmony)
        {
            if (_installed)
                return;
            _installed = true;

            // Progression / statistics ledgers first: the recorders below are gated on them.
            RoundStarted += ProgressionManager.BeginRound;
            RoundStarted += EmployeeStatistics.BeginRound;
            RoundStarted += ProgressionXpBarUi.ResetForRound;
            RoundStarted += ProgressionOrbitNameTags.OnRoundStarted;

            RoundStarted += Interactive.Patches.CombatFeedbackPatch.OnRoundStarted;
            RoundStarted += Interactive.Patches.WorldCuePatch.OnRoundStarted;
            RoundStarted += Patches.NineLivesPatch.OnRoundStarted;
            // The shared entrance list scanned while landing holds outside doors only; drop it now.
            RoundStarted += Patches.RoundEntrances.Forget;
            RoundStarted += Upgrades.LoneWolfUpgrade.Cleanup;
            RoundStarted += Patches.CommandNetPatch.OnRoundStarted;
            RoundStarted += Patches.CourierDronePatch.OnRoundStarted;
            RoundStarted += Patches.EscapeArtistDoubleJumpPatch.OnRoundStarted;
            RoundStarted += Patches.FieldTabletMainframeNet.OnRoundStarted;
            RoundStarted += Patches.ForemanPingPatch.OnRoundStarted;
            RoundStarted += Patches.ForemanSupportPatch.OnRoundStarted;
            RoundStarted += Patches.LedgeMantlePatch.OnRoundStarted;
            RoundStarted += Patches.NativeFistsPatch.OnRoundStarted;
            RoundStarted += Patches.PanicSlidePatch.OnRoundStarted;
            RoundStarted += Patches.ShadowStepPatch.OnRoundStarted;
            RoundStarted += Patches.SixthSensePatch.OnRoundStarted;
            // The host's battery-break latch; kept only while its break is unresolved.
            RoundStarted += Patches.ShipBatteryXpPatch.OnRoundStarted;
            // The host's per-attacker, per-enemy kill-credit debounce.
            RoundStarted += Patches.ProgressionHostCreditNetwork.OnRoundStarted;
            RoundStarted += Patches.SquadSightPatch.OnRoundStarted;
            // The per-turret Light Feet hold-fire timer table is keyed on Turret instances from
            // the previous scene, so it has to be cleared per round.
            RoundStarted += Patches.TurretPatch.OnRoundStarted;
            RoundStarted += Patches.TurretHackerPatch.OnRoundStarted;
            RoundStarted += Patches.WorklightBeaconPatch.OnRoundStarted;

            // Finalization is a lifecycle concern, not a HUD concern: the vanilla HUD path
            // (FillEndGameStats / SetPlayerLevel) only runs inside `if (planetHasTime)`, so a
            // no-clock moon finalizes from here alone.
            RoundEnded += FinalizeProgression;

            EndOfGameFirst += Patches.ForemanPingPatch.OnEndOfGame;

            EndOfGame += ProgressionOrbitNameTags.OnEndOfGame;
            EndOfGame += RaiseRoundEnded;
            EndOfGame += Patches.CommandNetPatch.OnEndOfGame;
            EndOfGame += Patches.CourierDronePatch.OnEndOfGame;
            EndOfGame += Patches.DeathboundPatch.OnEndOfGame;
            EndOfGame += Patches.EscapeArtistDoubleJumpPatch.OnEndOfGame;
            EndOfGame += Patches.FieldOperationsTabletPatch.OnEndOfGame;
            EndOfGame += Patches.FieldTabletMainframeNet.OnEndOfGame;
            EndOfGame += Patches.ForemanSupportPatch.OnEndOfGame;
            EndOfGame += Patches.LedgeMantlePatch.OnEndOfGame;
            EndOfGame += Patches.NineLivesPatch.OnEndOfGame;
            EndOfGame += Patches.PanicSlidePatch.OnEndOfGame;
            EndOfGame += Patches.PlayerControllerBPatch.OnEndOfGame;
            EndOfGame += Patches.ShadowStepPatch.OnEndOfGame;
            EndOfGame += Patches.SixthSensePatch.OnEndOfGame;
            EndOfGame += Patches.SquadSightPatch.OnEndOfGame;
            EndOfGame += Patches.TurretHackerPatch.OnEndOfGame;
            EndOfGame += Patches.WorklightBeaconPatch.OnEndOfGame;
            EndOfGame += Interactive.Patches.CombatFeedbackPatch.OnEndOfGame;
            EndOfGame += Interactive.Patches.HeldItemStowPatches.OnEndOfGame;
            EndOfGame += Interactive.Patches.LadderStowSequencePatches.OnEndOfGame;
            EndOfGame += Interactive.Patches.WorldCuePatch.OnEndOfGame;
            EndOfGame += TokenCoins.TokenCoinDropOff.Clear;

            DisconnectedFirst += LogGate.ClearRound;
            DisconnectedFirst += Patches.ForemanPingPatch.OnDisconnected;

            Disconnected += HostSaveIdentityPatch.OnDisconnected;
            Disconnected += ProgressionOrbitNameTags.OnDisconnected;
            Disconnected += ProgressionSuitSync.OnDisconnected;
            Disconnected += EndRoundOnDisconnect;
            Disconnected += Patches.CctvEmployeeStatisticsNetwork.OnDisconnected;
            Disconnected += Patches.CommandNetPatch.OnDisconnected;
            Disconnected += Patches.CourierDronePatch.OnDisconnected;
            Disconnected += Patches.DeathboundPatch.OnDisconnected;
            Disconnected += Patches.EnemyStatusEffectPatch.OnDisconnected;
            Disconnected += Patches.EscapeArtistDoubleJumpPatch.OnDisconnected;
            Disconnected += Patches.FieldOperationsTabletPatch.OnDisconnected;
            Disconnected += Patches.FieldTabletMainframeNet.OnDisconnected;
            Disconnected += Patches.ForemanSupportPatch.OnDisconnected;
            Disconnected += Patches.LedgeMantlePatch.OnDisconnected;
            Disconnected += Patches.MergedUpgradePatches.OnDisconnected;
            Disconnected += Patches.NativeFistsPatch.OnDisconnected;
            Disconnected += Patches.NineLivesPatch.OnDisconnected;
            Disconnected += Patches.PanicSlidePatch.OnDisconnected;
            Disconnected += Patches.PlayerControllerBPatch.OnDisconnected;
            Disconnected += Patches.ShadowStepPatch.OnDisconnected;
            Disconnected += Patches.TurretHackerPatch.OnDisconnected;
            Disconnected += Patches.TurretPatch.OnDisconnected;
            Disconnected += Patches.UpgradeTierSyncPatch.OnDisconnected;
            Disconnected += Patches.WorklightBeaconPatch.OnDisconnected;
            Disconnected += Interactive.Patches.HeldItemStowPatches.OnDisconnected;
            Disconnected += Interactive.Patches.LadderStowSequencePatches.OnDisconnected;
            Disconnected += Patches.ProgressionReportShareNetwork.OnDisconnected;
            Disconnected += Patches.ShipBatteryXpNetwork.OnDisconnected;
            Disconnected += Patches.ProgressionHostCreditNetwork.OnDisconnected;
            Disconnected += ProgressionManager.ResetSaveRetry;
            Disconnected += Patches.HostXpTableNetwork.OnDisconnected;
            Disconnected += Patches.CrewRunNetwork.OnDisconnected;
            Disconnected += TokenCoins.TokenCoinNet.OnDisconnected;
            Disconnected += TokenCoins.TokenCoinDropOff.Clear;
            Disconnected += NamedMessageSetup.OnDisconnected;
            Disconnected += Gui.PlayerMenuPrewarm.Cancel;

            ShipReadyToLand += LogGate.ClearRound;
            ShipReadyToLand += CloseRoundOnShipReadyToLand;
            ShipReadyToLand += Patches.EnemyStatusEffectPatch.OnShipReadyToLand;

            ShipLeft += Patches.EnemyStatusEffectPatch.OnShipLeft;
            ShipLeft += Patches.PlayerControllerBPatch.OnShipLeft;

            RunReset += HostSaveIdentityPatch.OnRunReset;
            RunReset += ProgressionOrbitNameTags.OnRunReset;
            RunReset += ProgressionSuitSync.OnRunReset;
            RunReset += Patches.MergedUpgradePatches.OnRunReset;
            RunReset += Patches.NativeFistsPatch.OnRunReset;
            RunReset += Patches.ShadowStepPatch.OnRunReset;
            RunReset += Patches.UpgradeTierSyncPatch.OnRunReset;

            Hook(harmony, nameof(RoundStarted), typeof(StartOfRound), "openingDoorsSequence", PostOpeningDoorsSequence);
            Hook(harmony, nameof(EndOfGameFirst), typeof(StartOfRound), "EndOfGame", PostEndOfGameFirst);
            Hook(harmony, nameof(EndOfGame), typeof(StartOfRound), "EndOfGame", PostEndOfGame);
            Hook(harmony, nameof(ShipReadyToLand), typeof(StartOfRound), "SetShipReadyToLand", PostSetShipReadyToLand);
            Hook(harmony, nameof(DisconnectedFirst), typeof(GameNetworkManager), "Disconnect", PostDisconnectFirst);
            Hook(harmony, nameof(Disconnected), typeof(GameNetworkManager), "Disconnect", PostDisconnect);
            Hook(harmony, nameof(ShipLeft), typeof(StartOfRound), "ShipLeave", PostShipLeave);
            Hook(harmony, nameof(RunReset), typeof(StartOfRound), "ResetShip", PostResetShip);
        }

        /// <summary>
        /// Postfixes <paramref name="postfix"/> on one vanilla method. A moment that cannot be
        /// hooked logs once and leaves every other moment hooked.
        /// </summary>
        private static void Hook(Harmony harmony, string moment, Type type, string methodName, Action postfix)
        {
            try
            {
                MethodInfo original = AccessTools.Method(type, methodName)
                    ?? throw new MissingMethodException(type.Name, methodName);
                // The one-argument HarmonyMethod constructor reads the postfix's own
                // [HarmonyPriority]; the overload taking a priority would overwrite it.
                harmony.Patch(original, postfix: new HarmonyMethod(postfix.Method));
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError(
                    $"[Y4NGZUpgrades.RoundLifecycle] Could not hook {moment} on {type.Name}.{methodName}; " +
                    $"no {moment} reaction runs this session; check that the game still has that method: {ex}");
            }
        }

        private static void FinalizeProgression()
        {
            int scrapCollected = StartOfRound.Instance != null
                ? StartOfRound.Instance.scrapCollectedLastRound
                : 0;
            ProgressionManager.FinalizeRound(scrapCollected);
            EmployeeStatistics.FinalizeRound(scrapCollected);
        }

        private static void EndRoundOnDisconnect()
        {
            ForceRoundOver("disconnect");
        }

        private static void CloseRoundOnShipReadyToLand()
        {
            ForceRoundOver("ship ready to land");
            // Company clears its report ledger here; a crewmate's late share from this round must
            // not re-populate it.
            Patches.ProgressionReportShareNetwork.CloseRound();
        }
    }
}
