using GameNetcodeStuff;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Registers this plugin's named-message handlers on every new CustomMessagingManager. Netcode
    /// builds one per StartHost/StartClient and drops it at shutdown, so the registrar keys on the
    /// manager instance. The ConnectClientToPlayerObject postfix runs at <c>Priority.First</c>, so
    /// every handler exists before any plugin's other ConnectClientToPlayerObject postfix sends or
    /// expects a message. While there is nothing to register on yet, it retries once per frame on
    /// the persistent runner; the <c>RoundLifecycle.Disconnected</c> subscriber stops the retry and
    /// disarms.
    /// </summary>
    [HarmonyPatch]
    internal static class NamedMessageSetup
    {
        // One (owner, RegisterNetworkMessages) entry per class; handlers register in list order.
        private static readonly NamedMessageRegistrar<NetworkManager> Registrar = new NamedMessageRegistrar<NetworkManager>(
            (nameof(HostSaveIdentity), HostSaveIdentity.RegisterNetworkMessages),
            (nameof(ProgressionRankSync), ProgressionRankSync.RegisterNetworkMessages),
            (nameof(ProgressionSuitSync), ProgressionSuitSync.RegisterNetworkMessages),
            (nameof(Patches.CommandNetPatch), Patches.CommandNetPatch.RegisterNetworkMessages),
            (nameof(Patches.CourierDronePatch), Patches.CourierDronePatch.RegisterNetworkMessages),
            (nameof(Patches.DeathboundPatch), Patches.DeathboundPatch.RegisterNetworkMessages),
            (nameof(Effects.EnemyStatusEffects), Effects.EnemyStatusEffects.RegisterNetworkMessages),
            (nameof(Patches.FieldOperationsTabletPatch), Patches.FieldOperationsTabletPatch.RegisterNetworkMessages),
            (nameof(Patches.FieldTabletMainframeNet), Patches.FieldTabletMainframeNet.RegisterNetworkMessages),
            (nameof(Patches.ForemanPingPatch), Patches.ForemanPingPatch.RegisterNetworkMessages),
            (nameof(Patches.ForemanSupportPatch), Patches.ForemanSupportPatch.RegisterNetworkMessages),
            (nameof(Patches.LedgeMantlePatch), Patches.LedgeMantlePatch.RegisterNetworkMessages),
            (nameof(Patches.NativeFistsPatch), Patches.NativeFistsPatch.RegisterNetworkMessages),
            (nameof(Patches.NineLivesPatch), Patches.NineLivesPatch.RegisterNetworkMessages),
            (nameof(Patches.PanicSlidePatch), Patches.PanicSlidePatch.RegisterNetworkMessages),
            (nameof(Patches.ShadowStepNetState), Patches.ShadowStepNetState.RegisterNetworkMessages),
            (nameof(Patches.UpgradeTierSync), Patches.UpgradeTierSync.RegisterNetworkMessages),
            (nameof(Patches.WorklightBeaconPatch), Patches.WorklightBeaconPatch.RegisterNetworkMessages),
            (nameof(Patches.ProgressionReportShareNetwork), Patches.ProgressionReportShareNetwork.RegisterNetworkMessages),
            (nameof(Patches.ShipBatteryXpNetwork), Patches.ShipBatteryXpNetwork.RegisterNetworkMessages),
            (nameof(Patches.ProgressionHostCreditNetwork), Patches.ProgressionHostCreditNetwork.RegisterNetworkMessages),
            (nameof(Patches.HostXpTableNetwork), Patches.HostXpTableNetwork.RegisterNetworkMessages),
            (nameof(Patches.CrewRunNetwork), Patches.CrewRunNetwork.RegisterNetworkMessages),
            (nameof(TokenCoins.TokenCoinNet), TokenCoins.TokenCoinNet.RegisterNetworkMessages));

        private static Coroutine _retry;

        /// <summary>
        /// Ensures named-message handlers are registered on the active lobby's
        /// <see cref="CustomMessagingManager"/> as soon as <see cref="NetworkManager"/> is listening.
        /// Safe and allocation-free to call repeatedly; returns true once registered on the current
        /// manager instance.
        /// </summary>
        internal static bool EnsureRegistered()
        {
            NetworkManager network = ReadNetwork(out object messaging, out bool shutdownInProgress);
            return Registrar.TryRegister(network, messaging, shutdownInProgress);
        }

        [HarmonyPatch(typeof(StartOfRound), "Awake")]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.First)]
        private static void PostStartOfRoundAwake()
        {
            EnsureRegistered();
        }

        [HarmonyPatch(typeof(StartOfRound), "Update")]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.First)]
        private static void PostStartOfRoundUpdate()
        {
            EnsureRegistered();
        }

        [HarmonyPatch(typeof(PlayerControllerB), "ConnectClientToPlayerObject")]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.First)]
        private static void PostConnectClientToPlayerObject()
        {
            if (EnsureRegistered() || Registrar.Retrying)
                return;
            _retry = Y4NGZPersistentRunner.Run(Registrar.RetryEachFrame(ReadNetwork));
        }

        /// <summary>Stops a pending retry and forgets the manager, so the next lobby registers again.</summary>
        internal static void OnDisconnected()
        {
            Y4NGZPersistentRunner.Stop(_retry);
            _retry = null;
            Registrar.Disarm();
        }

        private static NetworkManager ReadNetwork(out object messaging, out bool shutdownInProgress)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsListening)
            {
                messaging = null;
                shutdownInProgress = false;
                return null;
            }

            messaging = network.CustomMessagingManager;
            shutdownInProgress = network.ShutdownInProgress;
            return network;
        }
    }
}
