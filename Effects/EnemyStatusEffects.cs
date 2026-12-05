using GameNetcodeStuff;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Y4NGZUpgrades.Effects
{
    internal static class EnemyStatusEffects
    {
        private const string MSG_BURN_START = "Y4NGZ_Status_BurnStart";
        private const float DefaultDuration = 3f;
        private const int DefaultDamagePerTick = 1;
        private const float DefaultTickInterval = 1f;

        // #608: the burn panic extension's wire bytes. One send or one receive at a time on the
        // main thread, so one buffer each suffices and nothing allocates per message.
        private static readonly byte[] ExtensionWriteBuffer = new byte[BurnPanicExtension.V1Size];
        private static readonly byte[] ExtensionReadBuffer = new byte[BurnPanicExtension.V1Size];

        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            network.CustomMessagingManager.RegisterNamedMessageHandler(
                MSG_BURN_START, OnReceiveBurnStart);
            LogBurnDebug("Registered burn sync network handler.");
        }

        internal static void ApplyBurning(
            EnemyAI enemy,
            PlayerControllerB sourcePlayer = null,
            float duration = -1f,
            int damagePerTick = -1,
            float tickInterval = -1f)
        {
            if (enemy == null || enemy.isEnemyDead) return;

            float resolvedDuration = duration > 0f
                ? duration
                : DefaultDuration;
            int resolvedDamage = damagePerTick >= 0
                ? damagePerTick
                : DefaultDamagePerTick;
            float resolvedTickInterval = tickInterval > 0f
                ? tickInterval
                : DefaultTickInterval;
            int sourcePlayerId = sourcePlayer != null ? (int)sourcePlayer.playerClientId : -1;

            LogBurnDebug(
                $"ApplyBurning enemy='{enemy.gameObject.name}' netId={enemy.NetworkObjectId} sourcePlayerId={sourcePlayerId} " +
                $"duration={resolvedDuration:0.00} damagePerTick={resolvedDamage} tickInterval={resolvedTickInterval:0.00}.");

            StartBurnLocal(enemy, sourcePlayerId, resolvedDuration, resolvedDamage, resolvedTickInterval);

            // #608: only the server decides a burn panic; a client's own burn waits for the host's
            // answer. The host applies its decision here rather than through a loopback message.
            NetworkManager network = NetworkManager.Singleton;
            bool isServer = network != null && network.IsServer;
            BurnPanicExtension panic = default;
            if (isServer)
            {
                panic = BurnReaction.HostOnBurn(enemy, sourcePlayer, resolvedDuration);
                BurnReaction.ApplyLocal(enemy, in panic);
            }

            BroadcastBurnStart(
                enemy.NetworkObjectId, sourcePlayerId, resolvedDuration, resolvedDamage, resolvedTickInterval, in panic);
        }

        /// <summary>
        /// #701: a burn refresh never lowers a burn. The damage values are resolved (a -1 request has
        /// already become <see cref="DefaultDamagePerTick"/>). True when the incoming damage per tick
        /// is lower than the current one: the burn keeps its damage and its source. Otherwise the
        /// burn takes the incoming damage and source. So a 0-per-tick flame (the drone burst, Better
        /// Armory's cosmetic burn) on a 1-per-tick burn leaves it ticking at 1 for the original
        /// player. Unity-free, so console checks call this same decision.
        /// </summary>
        internal static bool ShouldKeepCurrentBurn(int currentDamagePerTick, int newDamagePerTick)
        {
            return newDamagePerTick < currentDamagePerTick;
        }

        private static void StartBurnLocal(
            EnemyAI enemy,
            int sourcePlayerId,
            float duration,
            int damagePerTick,
            float tickInterval)
        {
            if (enemy == null || enemy.isEnemyDead) return;

            BurningEnemyEffect effect = FindActiveBurningEffect(enemy);
            if (effect == null)
            {
                GameObject go = new GameObject("Y4NGZ_BurningEnemy");
                go.transform.SetParent(enemy.transform, worldPositionStays: false);
                effect = go.AddComponent<BurningEnemyEffect>();
                LogBurnDebug($"Created local burn effect object for enemy='{enemy.gameObject.name}' netId={enemy.NetworkObjectId}.");
            }
            else
            {
                LogBurnDebug($"Refreshing existing burn effect for enemy='{enemy.gameObject.name}' netId={enemy.NetworkObjectId}.");
            }

            effect.Refresh(enemy, sourcePlayerId, duration, damagePerTick, tickInterval);
        }

        private static BurningEnemyEffect FindActiveBurningEffect(EnemyAI enemy)
        {
            BurningEnemyEffect[] effects = enemy.GetComponentsInChildren<BurningEnemyEffect>(true);
            for (int i = 0; i < effects.Length; i++)
            {
                BurningEnemyEffect effect = effects[i];
                if (effect == null || effect.IsStopping) continue;
                return effect;
            }

            return null;
        }

        private const int BURN_PAYLOAD_BYTES = sizeof(ulong) + sizeof(int) + sizeof(float) + sizeof(int) + sizeof(float);

        private static void WriteBurnStart(
            FastBufferWriter writer,
            ulong enemyNetworkObjectId,
            int sourcePlayerId,
            float duration,
            int damagePerTick,
            float tickInterval)
        {
            writer.WriteValueSafe(enemyNetworkObjectId);
            writer.WriteValueSafe(sourcePlayerId);
            writer.WriteValueSafe(duration);
            writer.WriteValueSafe(damagePerTick);
            writer.WriteValueSafe(tickInterval);
        }

        /// <summary>
        /// #608: the host's panic decision, appended after the legacy fields. Old clients read the
        /// legacy fields and Netcode drops the unread tail.
        /// </summary>
        private static void WriteBurnPanic(FastBufferWriter writer, in BurnPanicExtension panic)
        {
            panic.WriteTo(ExtensionWriteBuffer, 0);
            writer.WriteBytesSafe(ExtensionWriteBuffer, BurnPanicExtension.V1Size);
        }

        /// <summary>
        /// Netcode has no client-to-all primitive - SendNamedMessageToAll reads ConnectedClientsIds,
        /// whose getter throws off-host. This runs from an EnemyAI.HitEnemyOnLocalClient postfix, so
        /// an escaping exception would break the patch chain. The host broadcasts; a client sends to
        /// the host, which relays. Only the host's message carries the panic extension.
        /// </summary>
        private static void BroadcastBurnStart(
            ulong enemyNetworkObjectId,
            int sourcePlayerId,
            float duration,
            int damagePerTick,
            float tickInterval,
            in BurnPanicExtension panic)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsListening) return;
            CustomMessagingManager messaging = network.CustomMessagingManager;
            if (messaging == null) return;

            LogBurnDebug(
                $"BroadcastBurnStart enemyNetId={enemyNetworkObjectId} sourcePlayerId={sourcePlayerId} " +
                $"duration={duration:0.00} damagePerTick={damagePerTick} tickInterval={tickInterval:0.00}.");

            bool isServer = network.IsServer;
            FastBufferWriter writer = new FastBufferWriter(
                isServer ? BURN_PAYLOAD_BYTES + BurnPanicExtension.V1Size : BURN_PAYLOAD_BYTES, Allocator.Temp);
            try
            {
                WriteBurnStart(writer, enemyNetworkObjectId, sourcePlayerId, duration, damagePerTick, tickInterval);
                if (isServer)
                {
                    WriteBurnPanic(writer, in panic);
                    messaging.SendNamedMessageToAll(MSG_BURN_START, writer);
                }
                else
                {
                    messaging.SendNamedMessage(MSG_BURN_START, NetworkManager.ServerClientId, writer);
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log?.LogWarning($"[EnemyStatusEffects] burn send failed: {ex.Message}");
            }
            finally
            {
                writer.Dispose();
            }
        }

        /// <summary>
        /// Host-only re-broadcast of a client's burn, never to the host itself. The sender already
        /// burned locally and is skipped, unless the host's answer names a panic (#608): a client
        /// burning an enemy it owns must learn the panic to drive it. The repeated burn refresh is
        /// idempotent.
        /// </summary>
        private static void RelayBurnStart(
            ulong senderClientId,
            bool includeSender,
            ulong enemyNetworkObjectId,
            int sourcePlayerId,
            float duration,
            int damagePerTick,
            float tickInterval,
            in BurnPanicExtension panic)
        {
            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messaging = network?.CustomMessagingManager;
            if (network == null || messaging == null || !network.IsServer) return;

            foreach (ulong clientId in network.ConnectedClientsIds)
            {
                if (clientId == network.LocalClientId || (clientId == senderClientId && !includeSender))
                    continue;

                FastBufferWriter writer = new FastBufferWriter(
                    BURN_PAYLOAD_BYTES + BurnPanicExtension.V1Size, Allocator.Temp);
                try
                {
                    WriteBurnStart(writer, enemyNetworkObjectId, sourcePlayerId, duration, damagePerTick, tickInterval);
                    WriteBurnPanic(writer, in panic);
                    messaging.SendNamedMessage(MSG_BURN_START, clientId, writer);
                }
                catch (System.Exception ex)
                {
                    Plugin.Log?.LogWarning($"[EnemyStatusEffects] burn relay to {clientId} failed: {ex.Message}");
                }
                finally
                {
                    writer.Dispose();
                }
            }
        }

        private static PlayerControllerB ResolvePlayerByActualClientId(ulong clientId)
        {
            PlayerControllerB[] players = StartOfRound.Instance?.allPlayerScripts;
            if (players == null)
                return null;

            for (int i = 0; i < players.Length; i++)
            {
                if (players[i] != null && players[i].actualClientId == clientId)
                    return players[i];
            }

            return null;
        }

        private static void OnReceiveBurnStart(ulong senderClientId, FastBufferReader reader)
        {
            try
            {
                ulong enemyNetworkObjectId;
                int sourcePlayerId;
                float duration;
                int damagePerTick;
                float tickInterval;

                reader.ReadValueSafe(out enemyNetworkObjectId);
                reader.ReadValueSafe(out sourcePlayerId);
                reader.ReadValueSafe(out duration);
                reader.ReadValueSafe(out damagePerTick);
                reader.ReadValueSafe(out tickInterval);

                LogBurnDebug(
                    $"Received burn sync from client={senderClientId} enemyNetId={enemyNetworkObjectId} sourcePlayerId={sourcePlayerId} " +
                    $"duration={duration:0.00} damagePerTick={damagePerTick} tickInterval={tickInterval:0.00}.");

                NetworkManager network = NetworkManager.Singleton;
                bool isServer = network != null && network.IsServer;
                EnemyAI enemy;
                BurnPanicExtension panic = default;
                bool hasPanic = false;
                if (isServer && senderClientId != network.LocalClientId)
                {
                    // The source player id in the payload is attacker-controlled and is used for
                    // damage attribution, so the host overwrites it with the player behind the
                    // connection the message arrived on.
                    PlayerControllerB sender = ResolvePlayerByActualClientId(senderClientId);
                    if (sender == null)
                        return;

                    sourcePlayerId = (int)sender.playerClientId;
                    // #608: the host decides the burn panic before relaying, so every relayed copy
                    // carries the decision.
                    enemy = ResolveEnemy(enemyNetworkObjectId);
                    if (enemy != null)
                    {
                        panic = BurnReaction.HostOnBurn(enemy, sender, duration);
                        hasPanic = true;
                    }

                    RelayBurnStart(
                        senderClientId, panic.PanicId != 0u, enemyNetworkObjectId, sourcePlayerId, duration,
                        damagePerTick, tickInterval, in panic);
                }
                else
                {
                    enemy = ResolveEnemy(enemyNetworkObjectId);
                    // #608: only a client reads the host's panic decision; a host loopback, if
                    // Netcode delivers one, never decides or applies one. An old host sends none.
                    if (!isServer && reader.Length - reader.Position >= BurnPanicExtension.V1Size)
                    {
                        byte[] block = ExtensionReadBuffer;
                        reader.ReadBytesSafe(ref block, BurnPanicExtension.V1Size);
                        hasPanic = BurnPanicExtension.TryRead(block, 0, BurnPanicExtension.V1Size, out panic);
                    }
                }

                StartBurnLocal(enemy, sourcePlayerId, duration, damagePerTick, tickInterval);
                if (hasPanic && enemy != null)
                    BurnReaction.ApplyLocal(enemy, in panic);
            }
            catch (System.Exception ex)
            {
                Plugin.Log?.LogWarning($"[EnemyStatusEffects] malformed burn sync: {ex.Message}");
            }
        }

        private static EnemyAI ResolveEnemy(ulong networkObjectId)
        {
            if (NetworkManager.Singleton == null || NetworkManager.Singleton.SpawnManager == null)
                return null;

            NetworkObject netObj;
            if (!NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(networkObjectId, out netObj))
                return null;

            if (netObj == null) return null;

            EnemyAI enemy = netObj.GetComponent<EnemyAI>();
            if (enemy != null) return enemy;

            enemy = netObj.GetComponentInChildren<EnemyAI>();
            if (enemy != null) return enemy;

            return netObj.GetComponentInParent<EnemyAI>();
        }

        private static void LogBurnDebug(string message)
        {
            if (Plugin.BurningDebugLogging == null || !Plugin.BurningDebugLogging.Value) return;
            Plugin.Log?.LogInfo($"[BurnDebug] {message}");
        }
    }
}
