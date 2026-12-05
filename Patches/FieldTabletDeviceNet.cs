using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// #806 S6a: the tablet's aim-to-act device control. A client never turns a device off by
    /// itself: it asks the host, the host decides with <see cref="FieldTabletDeviceRule.Decide"/>
    /// and uses the game's own toggle calls, which vanilla replicates to every peer.
    ///
    /// Wire (append-only, same <c>Y4NGZFieldTablet.</c> prefix as <see cref="FieldTabletMainframeNet"/>,
    /// which registers these handlers in its RegisterNetworkMessages and drives every lifecycle hook below):
    /// <list type="bullet">
    /// <item><c>DeviceActionServerRpc</c> client -> host: kind u8, networkObjectId u64,
    /// behaviourId u16, seq u8 (client-chosen, 1..255, wraps). Registered on the server only.</item>
    /// <item><c>DeviceStateClientRpc</c> host -> every other client: kind u8, networkObjectId u64,
    /// behaviourId u16, offlineSeconds f32. Display only (the BACK ONLINE readout); the device's
    /// real on/off state is vanilla's. Registered on every peer.</item>
    /// <item>The reply rides <c>ActionResultClientRpc</c> with action
    /// <see cref="FieldTabletMainframeNet.ActionDeviceDisable"/> or
    /// <see cref="FieldTabletMainframeNet.ActionDoorToggle"/>; <c>count</c> echoes the request's
    /// seq, so a reply applies only to the waiting request it answers (<see cref="FieldTabletRequestRing"/>)
    /// and a late, duplicate or post-reset reply changes nothing.</item>
    /// </list>
    /// Netcode drops a named message whose name has no registered handler without a log
    /// (<c>CustomMessagingManager.InvokeNamedMessage</c> is a <c>TryGetValue</c> and nothing else),
    /// so an older peer ignores both new names.
    ///
    /// Host and mirror clocks are <see cref="Time.unscaledTime"/> on the peer that holds them.
    /// </summary>
    internal static class FieldTabletDeviceNet
    {
        private const string MsgDeviceAction = "Y4NGZFieldTablet.DeviceActionServerRpc";
        private const string MsgDeviceState = "Y4NGZFieldTablet.DeviceStateClientRpc";
        // kind(1) + networkObjectId(8) + behaviourId(2)
        private const int DeviceRefBytes = sizeof(byte) + sizeof(ulong) + sizeof(ushort);
        // the device + seq(1)
        private const int ActionPayloadBytes = DeviceRefBytes + sizeof(byte);
        // the device + offlineSeconds(4)
        private const int StatePayloadBytes = DeviceRefBytes + sizeof(float);

        private readonly struct DeviceKey : IEquatable<DeviceKey>
        {
            internal readonly ulong ObjectId;
            internal readonly ushort BehaviourId;

            internal DeviceKey(ulong objectId, ushort behaviourId)
            {
                ObjectId = objectId;
                BehaviourId = behaviourId;
            }

            public bool Equals(DeviceKey other)
            {
                return ObjectId == other.ObjectId && BehaviourId == other.BehaviourId;
            }

            public override bool Equals(object obj)
            {
                return obj is DeviceKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    return (ObjectId.GetHashCode() * 397) ^ BehaviourId;
                }
            }
        }

        private struct HostOfflineRecord
        {
            internal NetworkBehaviour Device;
            internal float Until;
        }

        // Host: the single re-enable queue, one entry per device the tablet holds off. Replaces the
        // retired DISABLE TRAPS fallback queue.
        private static readonly Dictionary<DeviceKey, HostOfflineRecord> HostOffline =
            new Dictionary<DeviceKey, HostOfflineRecord>();
        private static readonly List<DeviceKey> HostExpired = new List<DeviceKey>(8);
        private static float _hostNextExpiry = float.MaxValue;
        // Host: per-sender (Netcode client id) disable cooldown end.
        private static readonly Dictionary<ulong, float> HostCooldownUntil = new Dictionary<ulong, float>();

        // Every peer: offline-until per device, from DeviceStateClientRpc (the host writes its own).
        private static readonly Dictionary<DeviceKey, float> OfflineMirror = new Dictionary<DeviceKey, float>();
        // This player's cooldown mirror, set only from host replies.
        private static float _cooldownUntil;
        private static int _resultSerial;

        // This client's requests still waiting for the host (seq, action, sent time); the device
        // each one is about sits at the same index in RequestDevices.
        private static readonly FieldTabletRequestRing Requests = new FieldTabletRequestRing();
        private static readonly NetworkBehaviour[] RequestDevices = new NetworkBehaviour[FieldTabletRequestRing.Slots];
        // The request the aim machine is waiting on; 0 = none.
        private static byte _latestSeq;

        /// <summary>This player's disable cooldown, from the host's replies; 0 when none.</summary>
        internal static float CooldownSecondsLeft
        {
            get
            {
                float left = _cooldownUntil - Time.unscaledTime;
                return left > 0f ? left : 0f;
            }
        }

        /// <summary>Increments when the host answers this client's latest device-disable or
        /// door-toggle request (the one the aim machine waits on); an older request's reply does not
        /// move it.</summary>
        internal static int ResultSerial => _resultSerial;

        // - Registration (called from FieldTabletMainframeNet.RegisterNetworkMessages) -

        internal static void RegisterHandlers(CustomMessagingManager messaging, bool isServer)
        {
            messaging.RegisterNamedMessageHandler(MsgDeviceState, OnDeviceStateMessage);
            if (isServer)
                messaging.RegisterNamedMessageHandler(MsgDeviceAction, OnDeviceActionRequest);
        }

        // - Client entry points (a host handles its own request locally) -

        /// <summary>Asks the host to take a turret, landmine or spike trap offline. False when there is
        /// no network, the device is not spawned, the kind is not a device kind, or every request slot
        /// is still waiting for the host.</summary>
        internal static bool RequestDisable(FieldTabletDeviceKind kind, NetworkBehaviour device)
        {
            return IsDeviceKind(kind) && SendRequest(kind, device);
        }

        /// <summary>Asks the host to toggle a big door the way its terminal code does. False on the same
        /// conditions as <see cref="RequestDisable"/>.</summary>
        internal static bool RequestDoorToggle(TerminalAccessibleObject door)
        {
            return SendRequest(FieldTabletDeviceKind.BigDoor, door);
        }

        /// <summary>Seconds until a tablet-disabled device comes back, from the host broadcast; 0 when
        /// none or expired.</summary>
        internal static float OfflineSecondsLeft(NetworkBehaviour device)
        {
            if (OfflineMirror.Count == 0 || device == null || !device.IsSpawned)
                return 0f;

            DeviceKey key = new DeviceKey(device.NetworkObjectId, device.NetworkBehaviourId);
            if (!OfflineMirror.TryGetValue(key, out float until))
                return 0f;

            float left = until - Time.unscaledTime;
            if (left > 0f)
                return left;

            OfflineMirror.Remove(key);
            return 0f;
        }

        private static bool SendRequest(FieldTabletDeviceKind kind, NetworkBehaviour device)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsListening || device == null || !device.IsSpawned)
                return false;

            ulong objectId = device.NetworkObjectId;
            ushort behaviourId = device.NetworkBehaviourId;
            float now = Time.unscaledTime;
            int slot = Requests.FindFreeSlot(now);
            if (slot < 0)
                return false;
            byte seq = Requests.NextSeq();
            if (network.IsServer)
            {
                // Tracked first: the host's reply arrives synchronously, inside the handler.
                TrackRequest(slot, seq, kind, device, now);
                HostHandleDeviceAction(network.LocalClientId, (byte)kind, objectId, behaviourId, seq);
                return true;
            }

            CustomMessagingManager messaging = network.CustomMessagingManager;
            if (messaging == null)
                return false;
            try
            {
                using (var writer = new FastBufferWriter(ActionPayloadBytes, Allocator.Temp))
                {
                    writer.WriteValueSafe((byte)kind);
                    writer.WriteValueSafe(objectId);
                    writer.WriteValueSafe(behaviourId);
                    writer.WriteValueSafe(seq);
                    messaging.SendNamedMessage(MsgDeviceAction, NetworkManager.ServerClientId, writer);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[Field Tablet] device request send failed: " + ex.Message);
                return false;
            }

            // The slot reserved above is still free: a client's reply arrives in a later network
            // tick, never inside SendNamedMessage, and nothing else fills a slot in between.
            TrackRequest(slot, seq, kind, device, now);
            return true;
        }

        private static void TrackRequest(int slot, byte seq, FieldTabletDeviceKind kind, NetworkBehaviour device, float now)
        {
            Requests.Track(slot, seq, ActionFor(kind), now);
            RequestDevices[slot] = device;
            _latestSeq = seq;
        }

        // - Host -

        private static void OnDeviceActionRequest(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer)
                return;
            byte kind;
            ulong objectId;
            ushort behaviourId;
            byte seq;
            try
            {
                reader.ReadValueSafe(out kind);
                reader.ReadValueSafe(out objectId);
                reader.ReadValueSafe(out behaviourId);
                reader.ReadValueSafe(out seq);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[Field Tablet] malformed device request: " + ex.Message);
                return;
            }
            HostHandleDeviceAction(senderClientId, kind, objectId, behaviourId, seq);
        }

        private static void HostHandleDeviceAction(ulong senderClientId, byte rawKind, ulong objectId, ushort behaviourId, byte seq)
        {
            FieldTabletDeviceKind kind = rawKind <= (byte)FieldTabletDeviceKind.BigDoor
                ? (FieldTabletDeviceKind)rawKind
                : FieldTabletDeviceKind.None;
            byte action = ActionFor(kind);
            float now = Time.unscaledTime;
            DeviceKey key = new DeviceKey(objectId, behaviourId);
            PlayerControllerB sender = FieldOperationsTabletPatch.ResolvePlayerByActualClientId(senderClientId);
            NetworkBehaviour device = ResolveDevice(kind, objectId, behaviourId);

            FieldTabletDeviceRequest request = default;
            request.SenderFound = sender != null;
            request.SenderAlive = sender != null && sender.isPlayerControlled && !sender.isPlayerDead;
            request.SenderTier = UpgradeTierSync.GetTier(senderClientId, FieldOperationsUpgrade.UPGRADE_ID);
            request.Now = now;
            request.SenderCooldownUntil = HostCooldownUntil.TryGetValue(senderClientId, out float cooldownUntil)
                ? cooldownUntil
                : 0f;
            request.DeviceFound = device != null;
            request.Kind = kind;
            // #622: a Portal Gun sentry is never a target.
            request.IsSentry = device is Turret turret && PortalSentryBridge.IsSentry(turret);
            request.DeviceArmed = device != null && IsArmed(device);
            request.DeviceOfflineUntil = HostOffline.TryGetValue(key, out HostOfflineRecord record) ? record.Until : 0f;
            request.DoorPowered = device is TerminalAccessibleObject door && door.isPoweredOn;
            request.Distance = sender != null && device != null
                ? Vector3.Distance(sender.transform.position, device.transform.position)
                : float.PositiveInfinity;

            byte reason = FieldTabletDeviceRule.Decide(in request);
            float value = 0f;
            if (reason == FieldTabletDeviceRule.ReasonCooldown)
            {
                value = request.SenderCooldownUntil - now;
            }
            else if (reason == FieldTabletDeviceRule.ReasonNone)
            {
                if (kind == FieldTabletDeviceKind.BigDoor)
                {
                    // Doors have no cooldown and no statistics: this is the terminal code's toggle.
                    if (!HostToggleDoor((TerminalAccessibleObject)device))
                        reason = FieldTabletDeviceRule.ReasonRefused;
                }
                else if (HostSetDeviceEnabled(device, enabled: false))
                {
                    float until = now + FieldTabletDeviceRule.OfflineSeconds;
                    HostOffline[key] = new HostOfflineRecord { Device = device, Until = until };
                    if (until < _hostNextExpiry)
                        _hostNextExpiry = until;
                    HostCooldownUntil[senderClientId] = now + FieldTabletDeviceRule.CooldownSeconds;
                    // Before the reply: both are ReliableSequenced to the sender, so its offline
                    // mirror is already set when its pending request ends.
                    BroadcastDeviceState(kind, key, FieldTabletDeviceRule.OfflineSeconds);
                    value = FieldTabletDeviceRule.CooldownSeconds;
                    Plugin.Log?.LogInfo(
                        "[Field Tablet] " + kind + " " + objectId + "/" + behaviourId + " offline for "
                        + FieldTabletDeviceRule.OfflineSeconds + "s (client " + senderClientId + ")");
                }
                else
                {
                    reason = FieldTabletDeviceRule.ReasonRefused;
                }
            }

            // count echoes the request's seq: the sender matches the reply to its own request.
            FieldTabletMainframeNet.SendActionResult(senderClientId, action,
                reason == FieldTabletDeviceRule.ReasonNone, value, seq, reason);
        }

        private static NetworkBehaviour ResolveDevice(FieldTabletDeviceKind kind, ulong objectId, ushort behaviourId)
        {
            if (kind == FieldTabletDeviceKind.None)
                return null;
            NetworkSpawnManager spawnManager = NetworkManager.Singleton?.SpawnManager;
            if (spawnManager == null
                || !spawnManager.SpawnedObjects.TryGetValue(objectId, out NetworkObject networkObject)
                || networkObject == null)
            {
                return null;
            }
            // GetNetworkBehaviourAtOrderIndex logs a Netcode error for an index out of range; a
            // forged or stale request must not write that into the host's log.
            if (behaviourId >= networkObject.ChildNetworkBehaviours.Count)
                return null;

            NetworkBehaviour behaviour = networkObject.GetNetworkBehaviourAtOrderIndex(behaviourId);
            if (behaviour == null)
                return null;
            switch (kind)
            {
                case FieldTabletDeviceKind.Turret:
                    return behaviour is Turret ? behaviour : null;
                case FieldTabletDeviceKind.Landmine:
                    return behaviour is Landmine ? behaviour : null;
                case FieldTabletDeviceKind.SpikeTrap:
                    return behaviour is SpikeRoofTrap ? behaviour : null;
                case FieldTabletDeviceKind.BigDoor:
                    return behaviour is TerminalAccessibleObject accessible && accessible.isBigDoor ? behaviour : null;
                default:
                    return null;
            }
        }

        private static bool IsArmed(NetworkBehaviour device)
        {
            switch (device)
            {
                case Turret turret:
                    return turret.turretActive;
                case Landmine mine:
                    return mine.mineActivated && !mine.hasExploded;
                case SpikeRoofTrap spikes:
                    return spikes.trapActive;
                default:
                    return false;
            }
        }

        // Vanilla's own toggles: each sets the local state and sends its RequireOwnership=false
        // ServerRpc, whose ClientRpc applies the same state on every peer.
        private static void SetDeviceEnabled(NetworkBehaviour device, bool enabled)
        {
            switch (device)
            {
                case Turret turret:
                    turret.ToggleTurretEnabled(enabled);
                    break;
                case Landmine mine:
                    mine.ToggleMine(enabled);
                    break;
                case SpikeRoofTrap spikes:
                    spikes.ToggleSpikesEnabled(enabled);
                    break;
            }
        }

        private static bool HostSetDeviceEnabled(NetworkBehaviour device, bool enabled)
        {
            try
            {
                SetDeviceEnabled(device, enabled);
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[Field Tablet] device toggle failed: " + ex.Message);
                return false;
            }
        }

        private static bool HostToggleDoor(TerminalAccessibleObject door)
        {
            try
            {
                // Vanilla: local toggle, then SetDoorOpenServerRpc -> SetDoorOpenClientRpc on every peer.
                door.SetDoorToggleLocalClient();
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("[Field Tablet] door toggle failed: " + ex.Message);
                return false;
            }
        }

        private static void BroadcastDeviceState(FieldTabletDeviceKind kind, DeviceKey key, float offlineSeconds)
        {
            // The host's own mirror; it never sends the message to itself.
            ApplyDeviceState(key, offlineSeconds);

            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messaging = network?.CustomMessagingManager;
            if (network == null || messaging == null || !network.IsServer)
                return;

            IReadOnlyList<ulong> clients = network.ConnectedClientsIds;
            using (var writer = new FastBufferWriter(StatePayloadBytes, Allocator.Temp))
            {
                writer.WriteValueSafe((byte)kind);
                writer.WriteValueSafe(key.ObjectId);
                writer.WriteValueSafe(key.BehaviourId);
                writer.WriteValueSafe(offlineSeconds);
                for (int i = 0; i < clients.Count; i++)
                {
                    ulong clientId = clients[i];
                    if (clientId == network.LocalClientId)
                        continue;
                    try
                    {
                        messaging.SendNamedMessage(MsgDeviceState, clientId, writer);
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log?.LogWarning("[Field Tablet] device state send to " + clientId + " failed: " + ex.Message);
                    }
                }
            }
        }

        /// <summary>
        /// Host tick from <see cref="FieldTabletMainframeNet"/>'s <c>StartOfRound.Update</c> postfix.
        /// Returns at once while nothing is due; at a window's end it turns the device back on
        /// (a destroyed or despawned device is dropped untouched). The window never depends on the sender.
        /// </summary>
        internal static void HostTick()
        {
            if (HostOffline.Count == 0)
                return;
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer)
            {
                HostOffline.Clear();
                _hostNextExpiry = float.MaxValue;
                return;
            }

            float now = Time.unscaledTime;
            if (now < _hostNextExpiry)
                return;

            HostExpired.Clear();
            float next = float.MaxValue;
            foreach (KeyValuePair<DeviceKey, HostOfflineRecord> pair in HostOffline)
            {
                if (pair.Value.Until <= now)
                    HostExpired.Add(pair.Key);
                else if (pair.Value.Until < next)
                    next = pair.Value.Until;
            }
            _hostNextExpiry = next;

            for (int i = 0; i < HostExpired.Count; i++)
            {
                if (!HostOffline.Remove(HostExpired[i], out HostOfflineRecord record) || !IsLiveDevice(record.Device))
                    continue;
                HostSetDeviceEnabled(record.Device, enabled: true);
            }
            HostExpired.Clear();
        }

        // - Every peer -

        private static void OnDeviceStateMessage(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            // Only the host speaks this; it records its own state directly.
            if (network == null || network.IsServer || senderClientId != NetworkManager.ServerClientId)
                return;
            try
            {
                reader.ReadValueSafe(out byte kind);
                reader.ReadValueSafe(out ulong objectId);
                reader.ReadValueSafe(out ushort behaviourId);
                reader.ReadValueSafe(out float offlineSeconds);
                if (!IsDeviceKind((FieldTabletDeviceKind)kind)
                    || float.IsNaN(offlineSeconds)
                    || float.IsInfinity(offlineSeconds))
                {
                    return;
                }
                ApplyDeviceState(new DeviceKey(objectId, behaviourId), offlineSeconds);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug("[Field Tablet] malformed device state: " + ex.Message);
            }
        }

        private static void ApplyDeviceState(DeviceKey key, float offlineSeconds)
        {
            if (offlineSeconds > 0f)
                OfflineMirror[key] = Time.unscaledTime + offlineSeconds;
            else
                OfflineMirror.Remove(key);
        }

        /// <summary>
        /// Result for <see cref="FieldTabletMainframeNet.ActionDeviceDisable"/> or
        /// <see cref="FieldTabletMainframeNet.ActionDoorToggle"/> addressed to this client.
        /// </summary>
        internal static void OnActionResult(byte action, bool success, float value, int count, byte reason)
        {
            // count echoes the seq of the request this reply answers (1..255; 0 never matches). A
            // reply that matches no live waiting request (unknown, duplicate, older than the stale
            // window, or its request cleared by a reset) changes nothing: no cooldown mirror, no
            // statistic, no ResultSerial.
            byte seq = count > 0 && count <= byte.MaxValue ? (byte)count : (byte)0;
            if (!Requests.TryMatch(seq, action, Time.unscaledTime, out int slot))
                return;
            NetworkBehaviour device = RequestDevices[slot];
            RequestDevices[slot] = null;

            if (action == FieldTabletMainframeNet.ActionDeviceDisable)
            {
                float seconds = value > 0f ? value : 0f;
                if (success)
                {
                    _cooldownUntil = Time.unscaledTime + seconds;
                    // A9: the tablet's device-hacked counter (once per device per round, no XP), only on the
                    // host's success, for the device of the request this reply answers (an action 6
                    // request is always a device kind), and only while that device still exists.
                    if (device != null)
                        EmployeeStatistics.RecordDeviceHacked(device);
                }
                else if (reason == FieldTabletDeviceRule.ReasonCooldown)
                {
                    _cooldownUntil = Time.unscaledTime + seconds;
                }
            }

            // Only the answer to the request the aim machine waits on ends its Pending.
            if (seq == _latestSeq)
            {
                unchecked
                {
                    _resultSerial++;
                }
            }
        }

        // - Lifecycle (driven by FieldTabletMainframeNet) -

        /// <summary>
        /// Round start, every peer. The host first turns back on every device it still holds off
        /// (one from the previous level is destroyed or despawned and skipped), then everything is forgotten.
        /// </summary>
        internal static void OnRoundStarted()
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network != null && network.IsServer && HostOffline.Count > 0)
            {
                int failures = 0;
                string firstError = null;
                foreach (KeyValuePair<DeviceKey, HostOfflineRecord> pair in HostOffline)
                {
                    NetworkBehaviour device = pair.Value.Device;
                    if (!IsLiveDevice(device))
                        continue;
                    try
                    {
                        SetDeviceEnabled(device, enabled: true);
                    }
                    catch (Exception ex)
                    {
                        failures++;
                        firstError ??= ex.Message;
                    }
                }
                if (failures > 0)
                {
                    if (LogGate.Once("Y4NGZUpgrades.FieldTablet.reEnable"))
                        Plugin.Log?.LogWarning(
                            $"[Y4NGZUpgrades.FieldTablet] Round-start re-enable failed for {failures} hacked device(s); they stay off this round; check the Debug line for the first error.");
                    Plugin.Log?.LogDebug("[Field Tablet] round-start device re-enable failed for " + failures + " device(s): " + firstError);
                }
            }

            ClearAll();
        }

        /// <summary>EndOfGame and disconnect, every peer: host records, cooldowns, mirrors and the
        /// outstanding requests.</summary>
        internal static void ClearAll()
        {
            HostOffline.Clear();
            HostExpired.Clear();
            _hostNextExpiry = float.MaxValue;
            HostCooldownUntil.Clear();
            OfflineMirror.Clear();
            _cooldownUntil = 0f;
            Requests.Clear();
            Array.Clear(RequestDevices, 0, RequestDevices.Length);
            _latestSeq = 0;
        }

        private static bool IsDeviceKind(FieldTabletDeviceKind kind)
        {
            return kind == FieldTabletDeviceKind.Turret
                || kind == FieldTabletDeviceKind.Landmine
                || kind == FieldTabletDeviceKind.SpikeTrap;
        }

        // A device the host may still toggle: not destroyed, and its NetworkObject still spawned.
        // Vanilla's toggles send RPCs, which a despawned object must not.
        private static bool IsLiveDevice(NetworkBehaviour device)
        {
            if (device == null)
                return false;
            NetworkObject networkObject = device.NetworkObject;
            return networkObject != null && networkObject.IsSpawned;
        }

        private static byte ActionFor(FieldTabletDeviceKind kind)
        {
            return kind == FieldTabletDeviceKind.BigDoor
                ? FieldTabletMainframeNet.ActionDoorToggle
                : FieldTabletMainframeNet.ActionDeviceDisable;
        }
    }
}
