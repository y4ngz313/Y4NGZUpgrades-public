using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using Y4NGZUpgrades.Effects;
using Y4NGZUpgrades.Upgrades;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// Host-visible Shadow Step state for every player in the lobby.
    ///
    /// WHY THIS EXISTS (#362 / S1): enemy AI runs on its owning peer, often the host. The old implementation early-returned
    /// unless the detection result was <c>localPlayerController</c>, so a non-host client's cloak
    /// was evaluated on a machine that does not own the AI - it did nothing.
    /// Every peer now publishes its own (tier, cloaked) pair and every peer keeps the full table, so
    /// the enemy owner can resolve the Shadow Step state of an arbitrary player.
    ///
    /// Shadow Step has one rank. The tier byte stays on the wire and is clamped with
    /// <see cref="ShadowStepCloakState.ClampSyncedTier"/> on send and on every receive, so a peer
    /// still on the three-rank build (tier 2-3) applies as rank 1 instead of being dropped.
    ///
    /// Wire shapes (all named messages, ReliableFragmentedSequenced):
    ///   SetServerRpc      client -> host   : byte tier, bool cloaked           (owner implied by sender)
    ///   SetClientRpc      host   -> all    : ulong clientId, byte tier, bool cloaked
    ///   RequestAllServer  client -> host   : (empty)
    ///   SyncAllClientRpc  host   -> caller : short count, then count * (ulong, byte, bool)
    ///
    /// The payload never carries a caller-chosen owner id: the host trusts only the connection a
    /// message arrived on, so a client can only ever cloak itself.
    ///
    /// Modeled on <see cref="UpgradeTierSync"/>. Shadow Step is kept out of that table because it
    /// must also carry the volatile cloak flag, which changes mid-round and must not be
    /// coupled to the purchase-time tier broadcast.
    /// </summary>
#pragma warning disable Harmony003 // Custom message serializers mutate FastBufferReader/FastBufferWriter by design.
    internal static class ShadowStepNetState
    {
        private const string MSG_SET_SERVER = "Y4NGZShadowStep.SetServerRpc";
        private const string MSG_SET_CLIENT = "Y4NGZShadowStep.SetClientRpc";
        private const string MSG_REQUEST_ALL_SERVER = "Y4NGZShadowStep.RequestAllServerRpc";
        private const string MSG_SYNC_ALL_CLIENT = "Y4NGZShadowStep.SyncAllClientRpc";

        private struct Entry
        {
            internal byte Tier;
            internal bool Cloaked;
        }

        private static readonly Dictionary<ulong, Entry> StatesByClient = new Dictionary<ulong, Entry>();

        // F-SHADOW-4: CheckLineOfSightForPosition is one of the busiest AI calls in the game and is
        // used far more often for objects than for players. Keep a running cloak count so the
        // postfix can bail with a single int compare when nobody in the lobby is cloaked.
        private static int _cloakedCount;

        private static bool _messagesRegistered;

        // - Queries -

        internal static bool AnyCloaked => _cloakedCount > 0;

        internal static bool IsCloaked(PlayerControllerB player)
        {
            if (player == null)
                return false;

            return StatesByClient.TryGetValue(player.actualClientId, out Entry entry) && entry.Cloaked;
        }

        // - Lifecycle -

        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            CustomMessagingManager messaging = network.CustomMessagingManager;
            if (network.IsServer)
            {
                messaging.RegisterNamedMessageHandler(MSG_SET_SERVER, OnSetStateServerRpc);
                messaging.RegisterNamedMessageHandler(MSG_REQUEST_ALL_SERVER, OnRequestAllServerRpc);
            }

            messaging.RegisterNamedMessageHandler(MSG_SET_CLIENT, OnSetStateClientRpc);
            messaging.RegisterNamedMessageHandler(MSG_SYNC_ALL_CLIENT, OnSyncAllClientRpc);

            Plugin.Log?.LogInfo("[Shadow Step] network handlers registered.");
            _messagesRegistered = true;
        }

        internal static void Clear()
        {
            StatesByClient.Clear();
            _cloakedCount = 0;
            _messagesRegistered = false;
        }

        /// <summary>
        /// Ship reset drops the cached table but keeps the handlers alive, then re-publishes and
        /// re-requests so the table repopulates within a round trip.
        /// </summary>
        internal static void ResetForNewCycle()
        {
            StatesByClient.Clear();
            _cloakedCount = 0;
            ShadowStepPatch.PublishLocalState(force: true);
            RequestAllFromServer();
        }

        /// <summary>Late joiner / reconnect resync (#362 / S4).</summary>
        internal static void RequestAllFromServer()
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || network.CustomMessagingManager == null || network.IsServer)
                return;

            var writer = new FastBufferWriter(4, Allocator.Temp);
            try
            {
                network.CustomMessagingManager.SendNamedMessage(
                    MSG_REQUEST_ALL_SERVER, NetworkManager.ServerClientId, writer,
                    NetworkDelivery.ReliableFragmentedSequenced);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning($"[Shadow Step] RequestAllFromServer failed: {e.Message}");
            }
            finally
            {
                writer.Dispose();
            }
        }

        internal static void RemoveClient(ulong clientId)
        {
            if (StatesByClient.TryGetValue(clientId, out Entry entry) && entry.Cloaked)
                _cloakedCount--;
            StatesByClient.Remove(clientId);
        }

        // - Publish -

        internal static void PublishLocalState(byte tier, bool cloaked)
        {
            NetworkManager network = NetworkManager.Singleton;
            CustomMessagingManager messaging = network?.CustomMessagingManager;
            PlayerControllerB local = GameNetworkManager.Instance != null
                ? GameNetworkManager.Instance.localPlayerController
                : null;

            if (local == null)
                return;

            // Always record locally so a single-player / pre-connect session still reads correctly.
            ApplyState(local.actualClientId, tier, cloaked, allowVisuals: false);

            if (network == null || messaging == null || !network.IsClient || !_messagesRegistered)
                return;

            try
            {
                if (network.IsServer)
                {
                    BroadcastState(local.actualClientId, tier, cloaked);
                }
                else
                {
                    // tier(1) + cloaked(1)
                    var writer = new FastBufferWriter(4, Allocator.Temp);
                    try
                    {
                        writer.WriteValueSafe(tier);
                        writer.WriteValueSafe(cloaked);
                        messaging.SendNamedMessage(
                            MSG_SET_SERVER, NetworkManager.ServerClientId, writer,
                            NetworkDelivery.ReliableFragmentedSequenced);
                    }
                    finally
                    {
                        writer.Dispose();
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning($"[Shadow Step] PublishLocalState failed: {e.Message}");
            }
        }

        private static void BroadcastState(ulong clientId, byte tier, bool cloaked)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer || network.CustomMessagingManager == null)
                return;

            // clientId(8) + tier(1) + cloaked(1)
            var writer = new FastBufferWriter(16, Allocator.Temp);
            try
            {
                writer.WriteValueSafe(clientId);
                writer.WriteValueSafe(tier);
                writer.WriteValueSafe(cloaked);
                network.CustomMessagingManager.SendNamedMessageToAll(
                    MSG_SET_CLIENT, writer, NetworkDelivery.ReliableFragmentedSequenced);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning($"[Shadow Step] BroadcastState failed: {e.Message}");
            }
            finally
            {
                writer.Dispose();
            }
        }

        // - Receive -

        private static void OnSetStateServerRpc(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer)
                return;

            try
            {
                reader.ReadValueSafe(out byte wireTier);
                reader.ReadValueSafe(out bool cloaked);
                // A three-rank peer may still send 2-3: apply it as rank 1, never drop it.
                byte tier = ShadowStepCloakState.ClampSyncedTier(wireTier);

                // The owner is the connection, never a payload field: a client can only cloak itself.
                ApplyState(senderClientId, tier, cloaked, allowVisuals: true);
                BroadcastState(senderClientId, tier, cloaked);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning($"[Shadow Step] malformed SetServer message: {e.Message}");
            }
        }

        private static void OnSetStateClientRpc(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || network.IsServer || senderClientId != NetworkManager.ServerClientId)
                return;

            try
            {
                reader.ReadValueSafe(out ulong clientId);
                reader.ReadValueSafe(out byte wireTier);
                reader.ReadValueSafe(out bool cloaked);
                byte tier = ShadowStepCloakState.ClampSyncedTier(wireTier);

                ApplyState(clientId, tier, cloaked, allowVisuals: true);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning($"[Shadow Step] malformed SetClient message: {e.Message}");
            }
        }

        private static void OnRequestAllServerRpc(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer || network.CustomMessagingManager == null)
                return;

            try
            {
                int count = StatesByClient.Count;
                // count(2) + per entry clientId(8) + tier(1) + cloaked(1)
                var writer = new FastBufferWriter(4 + count * 12, Allocator.Temp);
                try
                {
                    writer.WriteValueSafe((short)count);
                    foreach (KeyValuePair<ulong, Entry> kvp in StatesByClient)
                    {
                        writer.WriteValueSafe(kvp.Key);
                        writer.WriteValueSafe(kvp.Value.Tier);
                        writer.WriteValueSafe(kvp.Value.Cloaked);
                    }

                    network.CustomMessagingManager.SendNamedMessage(
                        MSG_SYNC_ALL_CLIENT, senderClientId, writer,
                        NetworkDelivery.ReliableFragmentedSequenced);
                }
                finally
                {
                    writer.Dispose();
                }
            }
            catch (Exception e)
            {
                Plugin.Log?.LogError($"[Shadow Step] OnRequestAllServerRpc failed: {e}");
            }
        }

        private static void OnSyncAllClientRpc(ulong senderClientId, FastBufferReader reader)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || network.IsServer || senderClientId != NetworkManager.ServerClientId)
                return;

            try
            {
                reader.ReadValueSafe(out short count);
                for (int i = 0; i < count; i++)
                {
                    reader.ReadValueSafe(out ulong clientId);
                    reader.ReadValueSafe(out byte tier);
                    reader.ReadValueSafe(out bool cloaked);
                    ApplyState(clientId, ShadowStepCloakState.ClampSyncedTier(tier), cloaked, allowVisuals: true);
                }
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning($"[Shadow Step] malformed SyncAll message: {e.Message}");
            }
        }

        private static void ApplyState(ulong clientId, byte tier, bool cloaked, bool allowVisuals)
        {
            StatesByClient.TryGetValue(clientId, out Entry previous);
            bool hadEntry = StatesByClient.ContainsKey(clientId);
            StatesByClient[clientId] = new Entry { Tier = tier, Cloaked = cloaked };

            bool becameCloaked = cloaked && (!hadEntry || !previous.Cloaked);
            bool becameVisible = !cloaked && hadEntry && previous.Cloaked;

            if (becameCloaked) _cloakedCount++;
            else if (becameVisible) _cloakedCount--;

            if (becameCloaked)
            {
                // De-aggro runs on each enemy's current owning peer.
                ShadowStepPatch.ForceDeaggroForPlayer(ResolvePlayer(clientId));
            }

            if (!allowVisuals || (!becameCloaked && !becameVisible))
                return;

            PlayerControllerB player = ResolvePlayer(clientId);
            if (player == null)
                return; // The reconcile pass in ShadowStepPatch picks this up once the object exists.

            PlayerControllerB local = GameNetworkManager.Instance != null
                ? GameNetworkManager.Instance.localPlayerController
                : null;
            if (local != null && player == local)
                return; // The owner drives its own visuals through StartCloakEffects/StopCloakEffects.

            CamoShellCloak.SetCloaked(player, cloaked);
            ShadowStepPatch.SpawnSmokePoof(player.transform.position, cloaked);
        }

        internal static PlayerControllerB ResolvePlayer(ulong actualClientId)
        {
            PlayerControllerB[] players = StartOfRound.Instance != null
                ? StartOfRound.Instance.allPlayerScripts
                : null;
            if (players == null)
                return null;

            for (int i = 0; i < players.Length; i++)
            {
                if (players[i] != null && players[i].actualClientId == actualClientId)
                    return players[i];
            }

            return null;
        }
    }
#pragma warning restore Harmony003

    [HarmonyPatch]
    internal static class ShadowStepPatch
    {

        private const float RemoteReconcileInterval = 0.25f;

        private static byte _publishedTier = 255;
        private static bool _publishedCloak;
        private static bool _publishedOnce;
        private static float _nextRemoteReconcile;

        // F-SHADOW-17: PublishLocalState reads the local tier every owner frame.
        // Cache it and let Y4NGZUpgradeManager.UpgradesChanged invalidate it, the same way
        // UpgradeTierSync already refreshes off that event.
        private static int _localTier = -1;
        private static bool _tierHookInstalled;

        // --- Cloak effects state ---
        private static AudioSource _loopSource;
        private static bool _cloakEffectsActive = false;
        private static AudioLowPassFilter _cloakLowPassFilter;
        private static AudioSource _movementAudio;
        private static UnityEngine.Audio.AudioMixerGroup _movementAudioMixerGroup;
        private static bool _movementAudioBypassListenerEffects;
        private static bool _movementAudioCaptured;

        private const float CLOAK_LOW_PASS_CUTOFF = 2000f;
        private const float CLOAK_LOW_PASS_RESONANCE = 1f;
        private const float CLOAK_VIGNETTE_BASE_ALPHA = 0.25f;

        // --- Cloak vignette ---
        private static Canvas _cloakOverlayCanvas;
        private static GameObject _cloakVignetteObj;
        private static RawImage _cloakVignette;
        private static Texture2D _vignetteTexture;

        // -----------------------------------------------------------------------
        // VANILLA AUDIO PLACEHOLDERS
        // -----------------------------------------------------------------------

        // ChangeSuit.ogg, StartOfRound.changeSuitSFX (SampleSceneRelay.unity:220620).
        // S13 may replace this placeholder with an authored clip.
        private static AudioClip ResolveActivationClip()
        {
            StartOfRound round = StartOfRound.Instance;
            return round != null ? round.changeSuitSFX : null;
        }

        // CutSpeaker.ogg, StartOfRound.disableSpeakerSFX (SampleSceneRelay.unity:220681).
        // S13 may replace this placeholder with an authored clip.
        private static AudioClip ResolveEndClip()
        {
            StartOfRound round = StartOfRound.Instance;
            return round != null ? round.disableSpeakerSFX : null;
        }

        // WarningHUD.ogg, HUDManager.warningSFX[0] (SampleSceneRelay.unity:224994-224996).
        // S13 may replace this placeholder with an authored clip.
        private static AudioClip ResolveBreakClip()
        {
            HUDManager hud = HUDManager.Instance;
            AudioClip[] clips = hud != null ? hud.warningSFX : null;
            return clips != null && clips.Length > 0 ? clips[0] : null;
        }

        // BreathingUnderwater.ogg, HUDManager.breathingUnderwaterAudio.clip (SampleSceneRelay.unity:219046 -> 81654).
        // S13 may replace this placeholder with an authored clip.
        private static AudioClip ResolveLoopClip()
        {
            HUDManager hud = HUDManager.Instance;
            AudioSource source = hud != null ? hud.breathingUnderwaterAudio : null;
            return source != null ? source.clip : null;
        }

        // -----------------------------------------------------------------------
        // 1) SHADOW STEP STATE RESOLUTION (ANY PLAYER, HOST-SAFE)
        // -----------------------------------------------------------------------

        private static PlayerControllerB LocalPlayer =>
            GameNetworkManager.Instance != null ? GameNetworkManager.Instance.localPlayerController : null;

        private static bool IsLocal(PlayerControllerB player)
        {
            PlayerControllerB local = LocalPlayer;
            return local != null && player != null && player == local;
        }

        /// <summary>
        /// Cloak state for an ARBITRARY player. The local player answers from its own live flags
        /// (no network round trip, no one-frame lag); everyone else answers from the synced table.
        /// </summary>
        internal static bool IsPlayerCloaked(PlayerControllerB player)
        {
            if (player == null)
                return false;
            if (IsLocal(player))
                return IsAnyInvisibilityActive();

            return ShadowStepNetState.IsCloaked(player);
        }

        /// <summary>
        /// F-SHADOW-17: the local tier, resolved once and invalidated by the manager's own change
        /// event instead of a dictionary lookup on every owner frame.
        /// </summary>
        private static int LocalTier
        {
            get
            {
                if (!_tierHookInstalled)
                {
                    Y4NGZUpgradeManager.UpgradesChanged += InvalidateLocalTier;
                    _tierHookInstalled = true;
                }

                if (_localTier < 0)
                    _localTier = ShadowStepUpgrade.GetTier();
                return _localTier;
            }
        }

        private static void InvalidateLocalTier() => _localTier = -1;

        /// <summary>
        /// True when <paramref name="player"/> must be removed from an enemy's visual result. Only a
        /// live, controlled, cloaked player is hidden; everyone else keeps vanilla's answer.
        /// </summary>
        private static bool IsHiddenFromSight(PlayerControllerB player)
        {
            return player != null && !player.isPlayerDead && player.isPlayerControlled && IsPlayerCloaked(player);
        }

        // -----------------------------------------------------------------------
        // 2) CLOAK SIGHT FILTER (POSTFIX) - APPLIES TO EVERY PLAYER, NOT JUST LOCAL
        // -----------------------------------------------------------------------

        private static int SightRange(EnemyAI enemy, int range)
        {
            return enemy.isOutside && enemy.enemyType != null && !enemy.enemyType.canSeeThroughFog
                && TimeOfDay.Instance != null && TimeOfDay.Instance.currentLevelWeather == LevelWeatherType.Foggy
                ? Mathf.Clamp(range, 0, 30) : range;
        }

        /// <summary>
        /// Vanilla <c>CheckLineOfSightFor(Closest)Player</c> with cloaked players skipped. It runs
        /// only when vanilla's own pick was cloaked, so the next visible crewmate is still found and
        /// every player who is not cloaked gets exactly vanilla's answer.
        ///
        /// F-SHADOW-6: this deliberately does NOT call <c>PlayerIsTargetable</c>. Vanilla's two
        /// sight methods iterate <c>allPlayerScripts</c> raw, so adding that gate would have
        /// silently hidden sinking, mineshaft-split and inside/outside-mismatched crewmates from
        /// every enemy on any peer where a Shadow Step owner exists - including players who own no
        /// Shadow Step at all.
        /// </summary>
        private static PlayerControllerB SelectVisiblePlayer(EnemyAI enemy, float width, int range,
            int proximityAwareness, bool closest, float bufferDistance)
        {
            var round = StartOfRound.Instance;
            if (round == null || enemy == null || enemy.eye == null) return null;
            int effectiveRange = SightRange(enemy, range);
            PlayerControllerB best = null;
            // Vanilla EnemyAI.CheckLineOfSightForClosestPlayer starts its minimum at 1000f and keeps only
            // a strictly smaller distance, so a visible player 1000 m or more away is never picked.
            float bestDistance = 1000f;
            foreach (var candidate in round.allPlayerScripts)
            {
                if (candidate == null || candidate.gameplayCamera == null) continue;
                if (IsHiddenFromSight(candidate)) continue;
                Vector3 position = candidate.gameplayCamera.transform.position;
                float distance = Vector3.Distance(enemy.eye.position, position);
                // Vanilla's closest-player variant clamps the range for fog but never compares to it.
                if (!closest && distance >= effectiveRange) continue;
                if (Vector3.Angle(enemy.eye.forward, position - enemy.eye.position) >= width
                    && (proximityAwareness < 0 || distance >= proximityAwareness)) continue;
                int mask = round.collidersAndRoomMaskAndDefault;
                // F-SHADOW-6: the closest-player variant is the one that publishes raycastHit;
                // some AI reads it after the call, so write it exactly where vanilla does.
                if (closest)
                {
                    if (Physics.Linecast(enemy.eye.position, position, out enemy.raycastHit, mask, QueryTriggerInteraction.Ignore)
                        || Physics.Linecast(position, enemy.eye.position, out enemy.raycastHit, mask, QueryTriggerInteraction.Ignore)) continue;
                }
                else if (Physics.Linecast(enemy.eye.position, position, mask, QueryTriggerInteraction.Ignore)
                    || Physics.Linecast(position, enemy.eye.position, mask, QueryTriggerInteraction.Ignore)) continue;
                if (!closest) return candidate;
                if (distance < bestDistance) { best = candidate; bestDistance = distance; }
            }
            if (best != null && enemy.targetPlayer != null && !IsPlayerCloaked(enemy.targetPlayer)
                && enemy.targetPlayer != best && bufferDistance > 0f
                && Mathf.Abs(bestDistance - Vector3.Distance(enemy.transform.position, enemy.targetPlayer.transform.position)) < bufferDistance)
                return null;
            if (best != null) enemy.mostOptimalDistance = bestDistance;
            return best;
        }

        // F-SHADOW-6: postfix, not prefix. Hiding a player can only REMOVE candidates, so when
        // vanilla's own pick is not cloaked it is still the right answer and the selection never
        // has to be re-run. F-SHADOW-17: one int compare when nobody in the lobby is cloaked.
        [HarmonyPatch(typeof(EnemyAI), nameof(EnemyAI.CheckLineOfSightForPlayer))]
        [HarmonyPostfix]
        private static void PostCheckLineOfSightForPlayer(EnemyAI __instance,
            ref PlayerControllerB __result, float width, int range, int proximityAwareness)
        {
            if (!ShadowStepNetState.AnyCloaked || __instance == null || !IsHiddenFromSight(__result)) return;
            __result = SelectVisiblePlayer(__instance, width, range, proximityAwareness, false, 0f);
        }

        [HarmonyPatch(typeof(EnemyAI), nameof(EnemyAI.CheckLineOfSightForClosestPlayer))]
        [HarmonyPostfix]
        private static void PostCheckLineOfSightForClosestPlayer(EnemyAI __instance,
            ref PlayerControllerB __result, float width, int range, int proximityAwareness, float bufferDistance)
        {
            if (!ShadowStepNetState.AnyCloaked || __instance == null || !IsHiddenFromSight(__result)) return;
            __result = SelectVisiblePlayer(__instance, width, range, proximityAwareness, true, bufferDistance);
        }

        /// <summary>
        /// F-SHADOW-4b: <c>CheckLineOfSightForPosition</c> is a player-visibility path for the
        /// Nutcracker, Old Bird, Spring Man, Jester, Sand Spider and Cave Dweller - they pass a
        /// player's gameplayCamera/transform position rather than going through the player-typed
        /// sight helpers, so the cloak used to be invisible to all of them.
        ///
        /// Scoping: only a position that actually coincides with a cloaked player's eye or feet is
        /// suppressed, so object LOS checks (doors, ship, scrap) are untouched. Turrets are
        /// deliberately NOT covered: <c>Turret.CheckForPlayersInLineOfSight</c> is on Turret, not
        /// EnemyAI, and Light Feet L2 owns turret visibility.
        /// </summary>
        [HarmonyPatch(typeof(EnemyAI), nameof(EnemyAI.CheckLineOfSightForPosition))]
        [HarmonyPostfix]
        private static void PostCheckLineOfSightForPosition(ref bool __result, Vector3 objectPosition)
        {
            if (!__result || !ShadowStepNetState.AnyCloaked) return;

            PlayerControllerB[] players = StartOfRound.Instance != null
                ? StartOfRound.Instance.allPlayerScripts
                : null;
            if (players == null) return;

            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (player == null || !IsPlayerCloaked(player)) continue;

                if (player.gameplayCamera != null
                    && (player.gameplayCamera.transform.position - objectPosition).sqrMagnitude <= CLOAKED_POSITION_TOLERANCE_SQR)
                {
                    __result = false;
                    return;
                }

                if ((player.transform.position - objectPosition).sqrMagnitude <= CLOAKED_POSITION_TOLERANCE_SQR)
                {
                    __result = false;
                    return;
                }
            }
        }

        /// <summary>0.35 m squared - tight enough that no unrelated object shares the sample point.</summary>
        private const float CLOAKED_POSITION_TOLERANCE_SQR = 0.1225f;

        [HarmonyPatch(typeof(EnemyAI), nameof(EnemyAI.GetAllPlayersInLineOfSight))]
        [HarmonyPostfix]
        private static void PostGetAllPlayersInLineOfSight(ref PlayerControllerB[] __result)
        {
            try
            {
                if (!ShadowStepNetState.AnyCloaked || __result == null || __result.Length == 0) return;

                bool anyHidden = false;
                for (int i = 0; i < __result.Length; i++)
                {
                    if (IsHiddenFromSight(__result[i]))
                    {
                        anyHidden = true;
                        break;
                    }
                }

                if (!anyHidden) return;

                // Vanilla returns StartOfRound.allPlayerScripts itself when all four are visible,
                // so the filtered result MUST be a fresh array - mutating that one corrupts the game.
                var kept = new List<PlayerControllerB>(__result.Length);
                for (int i = 0; i < __result.Length; i++)
                {
                    if (__result[i] != null && !IsHiddenFromSight(__result[i]))
                        kept.Add(__result[i]);
                }

                __result = kept.Count == 0 ? null : kept.ToArray();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Shadow Step] GetAllPlayersInLineOfSight patch error: {e}");
            }
        }

        [HarmonyPatch(typeof(EnemyAI), nameof(EnemyAI.GetAllPlayersInLineOfSightNonAlloc),
            new[] { typeof(float), typeof(int), typeof(Transform), typeof(float), typeof(int) })]
        [HarmonyPostfix]
        private static void PostGetAllPlayersNonAlloc(ref int __result)
        {
            if (!ShadowStepNetState.AnyCloaked) return;
            FilterNonAllocSight(RoundManager.Instance?.tempPlayersArray, ref __result);
        }

        [HarmonyPatch(typeof(EnemyAI), nameof(EnemyAI.GetAllPlayersInLineOfSightNonAlloc),
            new[] { typeof(PlayerControllerB[]), typeof(float), typeof(int), typeof(Transform), typeof(float), typeof(int) })]
        [HarmonyPostfix]
        private static void PostGetAllPlayersNonAllocBuffer(PlayerControllerB[] playersArray, ref int __result)
        {
            FilterNonAllocSight(playersArray, ref __result);
        }

        private static void FilterNonAllocSight(PlayerControllerB[] results, ref int count)
        {
            if (!ShadowStepNetState.AnyCloaked || results == null || count <= 0) return;
            int length = Mathf.Min(count, results.Length);
            int kept = 0;
            for (int i = 0; i < length; i++)
                if (results[i] != null && !IsHiddenFromSight(results[i]))
                    results[kept++] = results[i];
            for (int i = kept; i < length; i++) results[i] = null;
            count = kept;
        }

        /// <summary>
        /// Only visual searches filter cloak. Non-visual searches and physical collisions retain
        /// vanilla targetability so noise and contact can still endanger a cloaked player. When
        /// vanilla's nearest pick is cloaked, its selection is re-run without cloaked players, so
        /// the enemy turns to the nearest visible crewmate exactly as vanilla would without them.
        /// </summary>
        [HarmonyPatch(typeof(EnemyAI), nameof(EnemyAI.GetClosestPlayer))]
        [HarmonyPostfix]
        private static void PostGetClosestPlayer(
            EnemyAI __instance,
            ref PlayerControllerB __result,
            bool requireLineOfSight,
            bool cannotBeInShip,
            bool cannotBeNearShip)
        {
            try
            {
                if (!ShadowStepNetState.AnyCloaked || __instance == null
                    || (!requireLineOfSight && !(__instance is FlowermanAI))) return;

                // Vanilla already returned the nearest real distance. If that player is visible, no
                // cloaked player elsewhere can change the answer.
                if (!IsHiddenFromSight(__result)) return;

                PlayerControllerB[] players = StartOfRound.Instance != null
                    ? StartOfRound.Instance.allPlayerScripts
                    : null;
                if (players == null) return;

                // Vanilla's own cut-off, which is also its "nobody found" sentinel.
                PlayerControllerB best = null;
                float bestDistance = 2000f;

                for (int i = 0; i < players.Length; i++)
                {
                    PlayerControllerB candidate = players[i];
                    if (candidate == null || IsHiddenFromSight(candidate)) continue;
                    if (!__instance.PlayerIsTargetable(candidate, cannotBeInShip)) continue;

                    if (cannotBeNearShip)
                    {
                        if (candidate.isInElevator) continue;
                        if (IsNearSpawnDenialPoint(candidate)) continue;
                    }

                    if (requireLineOfSight && Physics.Linecast(
                            __instance.transform.position + Vector3.up * 0.25f,
                            candidate.transform.position, 256))
                    {
                        continue;
                    }

                    float distance = Vector3.Distance(__instance.transform.position, candidate.transform.position);
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        best = candidate;
                    }
                }

                __result = best;
                // Downstream vanilla logic reads mostOptimalDistance; keep it the REAL distance.
                // F-SHADOW-15: when the only candidate was cloaked, vanilla has already written that
                // player's distance here. bestDistance is still vanilla's 2000 sentinel then, so a
                // cloaked player's distance never reaches an AI that skips the null check.
                __instance.mostOptimalDistance = bestDistance;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Shadow Step] GetClosestPlayer patch error: {e}");
            }
        }

        private static bool IsNearSpawnDenialPoint(PlayerControllerB player)
        {
            GameObject[] denialPoints = RoundManager.Instance != null
                ? RoundManager.Instance.spawnDenialPoints
                : null;
            if (denialPoints == null) return false;

            for (int i = 0; i < denialPoints.Length; i++)
            {
                if (denialPoints[i] == null) continue;
                if (Vector3.Distance(denialPoints[i].transform.position, player.transform.position) < 10f)
                    return true;
            }

            return false;
        }

        // -----------------------------------------------------------------------
        // 3) LOCAL-PLAYER UPDATE TICK (KEYBIND POLL + HUD/OVERLAY DRIVERS)
        // -----------------------------------------------------------------------

        internal static void TickLocalPlayer(PlayerControllerB player)
        {
            if (player == null) return;
            if (!IsLocal(player)) return;

            // Janitors first: they must keep running even when the local player is dead or the
            // owner checks below bail out (#362 / S7-S8).
            CamoShellCloak.Tick();
            ReconcileRemoteCloakVisuals();

            if (!player.IsOwner || !player.isPlayerControlled) return;

            PublishLocalState(force: false);
            PollKeybind(player);
            UpdateInvisibilityTimer(player);
            if (ShadowStepUpgrade.Cloak.IsCloaked)
            {
                // Shadow Step rule: a cloaked owner's stamina stays full and never exhausts.
                player.sprintMeter = 1f;
                player.isExhausted = false;
            }
            UpdateCloakVignette();
        }

        /// <summary>
        /// Publishes (tier, cloaked) whenever either changes. Covers every activation path -
        /// keybind, timer expiry, tier purchase - without each one remembering to broadcast.
        /// </summary>
        internal static void PublishLocalState(bool force)
        {
            byte tier = ShadowStepCloakState.ClampSyncedTier(LocalTier);
            bool cloaked = IsAnyInvisibilityActive();

            if (!force && _publishedOnce && tier == _publishedTier && cloaked == _publishedCloak)
                return;

            _publishedTier = tier;
            _publishedCloak = cloaked;
            _publishedOnce = true;
            ShadowStepNetState.PublishLocalState(tier, cloaked);
        }

        /// <summary>
        /// Drift guard for remote camo. A snapshot that arrived before the player object existed
        /// (late join, mid-round spawn) leaves the table correct and the visual missing; this pass
        /// closes that gap and also repairs any visual that a scene load stranded.
        /// </summary>
        private static void ReconcileRemoteCloakVisuals()
        {
            if (Time.time < _nextRemoteReconcile) return;
            _nextRemoteReconcile = Time.time + RemoteReconcileInterval;

            PlayerControllerB[] players = StartOfRound.Instance != null
                ? StartOfRound.Instance.allPlayerScripts
                : null;
            if (players == null) return;

            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (player == null || IsLocal(player)) continue;

                bool wantCloaked = player.isPlayerControlled
                    && !player.isPlayerDead
                    && ShadowStepNetState.IsCloaked(player);

                if (CamoShellCloak.IsCloaked(player) != wantCloaked)
                    CamoShellCloak.SetCloaked(player, wantCloaked);
            }
        }

        private static void PollKeybind(PlayerControllerB player)
        {
            if (!ShadowStepUpgrade.HasActiveAbility()) return;
            // The drone pilot captures every gameplay key (local-only predicate).
            if (CourierDronePatch.IsLocalInputCaptured) return;
            if (player.isPlayerDead) return;
            if (player.quickMenuManager != null && player.quickMenuManager.isMenuOpen) return;
            if (player.isTypingChat) return;
            if (player.inSpecialInteractAnimation) return;
            if (player.inTerminalMenu) return;

            if (Gui.UpgradeInput.WasPressed(Gui.Plugin.Keybinds?.ShadowStep))
                ActivateInvisibility(player);
        }

        // -----------------------------------------------------------------------
        // 4) INVISIBILITY ACTIVATION + TIMER
        // -----------------------------------------------------------------------

        private static void ActivateInvisibility(PlayerControllerB player)
        {
            // One cloak per round, no cooldown: a press while cloaked or after this round's cloak
            // is spent is silent (no tip, no sound).
            if (!ShadowStepUpgrade.Cloak.TryActivate(ShadowStepUpgrade.GetTier(), Time.time)) return;

            // The de-aggro is host work: publishing the cloak makes the host run it (S3).
            // F-SHADOW-14: PublishLocalState -> ShadowStepNetState.ApplyState already calls
            // ForceDeaggroForPlayer on the becameCloaked edge, so do NOT call it again here.
            PublishLocalState(force: true);
            PlayActivationCue(player);
            StartCloakEffects();

            Plugin.Log.LogInfo($"[Shadow Step] Cloak ACTIVATED - {ShadowStepCloakState.CloakSeconds}s, spent for this round.");
        }

        /// <summary>An attack ends the cloak early (ShadowStepActionPatch, NativeFistsPatch).</summary>
        internal static void BreakCloakForAction(PlayerControllerB player)
        {
            if (!IsLocal(player) || !ShadowStepUpgrade.Cloak.Break()) return;
            StopCloakEffects();
            PublishLocalState(force: true);
            // F-SHADOW-13: "I swung and lost it" must not sound like "it ran out".
            PlayBreakCue(player);
        }

        private static void UpdateInvisibilityTimer(PlayerControllerB player)
        {
            if (!ShadowStepUpgrade.Cloak.Tick(Time.time)) return;

            StopCloakEffects();
            PublishLocalState(force: true);
            PlayEndCue(player);

            Plugin.Log.LogInfo("[Shadow Step] Cloak ENDED.");
        }

        // -----------------------------------------------------------------------
        // 5) FORCE DE-AGGRO (SERVER-AUTHORITATIVE)
        // -----------------------------------------------------------------------

        /// <summary>
        /// Drops the generic visual pursuit target on each enemy's current owning peer.
        ///
        /// Never switch an arbitrary AI to state zero: those indices have enemy-specific meaning.
        /// Hearing may reacquire the last noise position, and physical contact remains dangerous.
        /// </summary>
        internal static void ForceDeaggroForPlayer(PlayerControllerB player)
        {
            try
            {
                if (player == null) return;

                NetworkManager network = NetworkManager.Singleton;
                if (network == null || !network.IsListening) return;

                // F-SHADOW-14: RoundManager already keeps the live enemy list, and every peer used
                // to run UnityEngine.Object.FindObjectsOfType over the whole scene graph on every
                // broadcast even though the !IsOwner guard below made it a no-op for most of them.
                // The scan cannot be gated on IsServer: EnemyAI.ChangeOwnershipOfEnemy hands
                // individual enemies to clients, so a client really can own the enemy to de-aggro.
                List<EnemyAI> enemies = RoundManager.Instance != null
                    ? RoundManager.Instance.SpawnedEnemies
                    : null;
                if (enemies == null || enemies.Count == 0) return;

                int deaggroCount = 0;

                for (int i = 0; i < enemies.Count; i++)
                {
                    EnemyAI enemy = enemies[i];
                    if (enemy == null || enemy.isEnemyDead || !enemy.IsOwner) continue;
                    if (enemy is ForestGiantAI giant) ShadowStepEnemyPatch.LoseGiantTarget(giant, player);
                    if (enemy.targetPlayer != player) continue;

                    enemy.targetPlayer = null;
                    enemy.movingTowardsTargetPlayer = false;

                    deaggroCount++;
                }

                if (deaggroCount > 0)
                {
                    Plugin.Log.LogInfo(
                        $"[Shadow Step] Owner de-aggroed {deaggroCount} enemies from player {player.playerClientId}.");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Shadow Step] ForceDeaggroForPlayer error: {e}");
            }
        }


        // -----------------------------------------------------------------------
        // 7) CLOAK EFFECTS - CAMO SHELL + AUDIO DAMPENING + LOOP + VIGNETTE
        // -----------------------------------------------------------------------

        private static void StartCloakEffects()
        {
            if (_cloakEffectsActive) return;

            _cloakEffectsActive = true;

            PlayerControllerB player = LocalPlayer;
            if (player != null)
            {
                // Third-person body only: CamoShellCloak never touches the FP arms rig or the visor,
                // so the owner keeps their own hands and HUD while their body camo-fades for others
                // (and in mirrors / shadows / the security cam).
                CamoShellCloak.Cloak(player);

                StartAudioDampening(player);

                AudioClip loopClip = ResolveLoopClip();
                if (loopClip != null)
                {
                    Transform audioHost = player.gameplayCamera != null ? player.gameplayCamera.transform : player.transform;
                    _loopSource = audioHost.gameObject.AddComponent<AudioSource>();
                    _loopSource.clip = loopClip;
                    _loopSource.loop = true;
                    _loopSource.volume = 0.09f;
                    _loopSource.spatialBlend = 0f;
                    _loopSource.outputAudioMixerGroup = null;
                    _loopSource.bypassListenerEffects = true;
                    _loopSource.playOnAwake = false;
                    _loopSource.Play();
                }
            }

            CreateCloakVignette();
        }

        private static void StopCloakEffects()
        {
            _cloakEffectsActive = false;

            PlayerControllerB player = LocalPlayer;
            if (player != null)
                CamoShellCloak.Decloak(player);

            StopAudioDampening();

            // F-SHADOW-9: null the handle even when the Unity-null check fails because a scene load
            // destroyed the camera GameObject - otherwise a destroyed reference is held until the
            // next StartCloakEffects overwrites it.
            if (_loopSource != null)
            {
                _loopSource.Stop();
                UnityEngine.Object.Destroy(_loopSource);
            }
            _loopSource = null;

            DestroyCloakVignette();
        }

        private static void StartAudioDampening(PlayerControllerB player)
        {
            if (!IsLocal(player)) return;

            AudioSource movementAudio = player.movementAudio;
            if (!_movementAudioCaptured && movementAudio != null)
            {
                _movementAudio = movementAudio;
                _movementAudioMixerGroup = movementAudio.outputAudioMixerGroup;
                _movementAudioBypassListenerEffects = movementAudio.bypassListenerEffects;
                _movementAudioCaptured = true;

                // Unity ignores bypassListenerEffects for mixer-routed sources; movementAudio uses
                // Diagetic/SFX (Player.prefab:9205). Vanilla UIAudio/breathing use no group + bypass
                // (SampleSceneRelay.unity:82711/82728, 81653/81670). For these 6 s, owner footsteps
                // skip Diagetic's SFX +2 dB/chorus and master echo/compressor effects.
                movementAudio.outputAudioMixerGroup = null;
                movementAudio.bypassListenerEffects = true;
            }

            if (_cloakLowPassFilter != null) return;

            StartOfRound round = StartOfRound.Instance;
            AudioListener listener = round != null ? round.audioListener : null;
            if (listener == null)
                listener = UnityEngine.Object.FindObjectOfType<AudioListener>();
            if (listener == null) return;

            // Vanilla HUDManager.audioListenerLowPass shares this object (SampleSceneRelay.unity:18361-18375).
            // HUDManager.UnderwaterScreenFilters (HUDManager.cs:1551-1580) rewrites/disables it each frame.
            _cloakLowPassFilter = listener.gameObject.AddComponent<AudioLowPassFilter>();
            _cloakLowPassFilter.enabled = true;
            _cloakLowPassFilter.cutoffFrequency = CLOAK_LOW_PASS_CUTOFF;
            _cloakLowPassFilter.lowpassResonanceQ = CLOAK_LOW_PASS_RESONANCE;
        }

        private static void StopAudioDampening()
        {
            if (_cloakLowPassFilter != null)
                UnityEngine.Object.Destroy(_cloakLowPassFilter);
            _cloakLowPassFilter = null;

            // Restore the captured source, not a replacement player/source after a scene change.
            if (_movementAudio != null)
            {
                _movementAudio.outputAudioMixerGroup = _movementAudioMixerGroup;
                _movementAudio.bypassListenerEffects = _movementAudioBypassListenerEffects;
            }
            _movementAudio = null;
            _movementAudioMixerGroup = null;
            _movementAudioBypassListenerEffects = false;
            _movementAudioCaptured = false;
        }

        // Owner-only cues; remote players hear SpawnSmokePoof instead.
        private static void PlayActivationCue(PlayerControllerB player) =>
            PlayLocalShadowStepClip(ResolveActivationClip(), player.transform.position, 0.75f);

        private static void PlayEndCue(PlayerControllerB player) =>
            PlayLocalShadowStepClip(ResolveEndClip(), player.transform.position, 0.7f);

        private static void PlayBreakCue(PlayerControllerB player) =>
            PlayLocalShadowStepClip(ResolveBreakClip(), player.transform.position, 0.3f);

        private static void PlayLocalShadowStepClip(AudioClip clip, Vector3 position, float volume)
        {
            if (clip == null) return;

            HUDManager hud = HUDManager.Instance;
            AudioSource uiAudio = hud != null ? hud.UIAudio : null;
            if (uiAudio != null)
            {
                uiAudio.PlayOneShot(clip, volume);
                return;
            }

            GameObject host = new GameObject("Y4NGZ_ShadowStep_LocalCue");
            host.transform.position = position;
            AudioSource source = host.AddComponent<AudioSource>();
            source.clip = clip;
            source.volume = volume;
            source.spatialBlend = 0f;
            source.outputAudioMixerGroup = null;
            source.bypassListenerEffects = true;
            source.playOnAwake = false;
            source.Play();
            UnityEngine.Object.Destroy(host, clip.length + 0.1f);
        }

        // --- Vignette texture generation (cached once) ---

        private static Texture2D GetVignetteTexture()
        {
            if (_vignetteTexture != null) return _vignetteTexture;

            int size = 256;
            _vignetteTexture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            Color[] pixels = new Color[size * size];
            float center = size / 2f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - center) / center;
                    float dy = (y - center) / center;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);

                    float alpha = Mathf.Clamp01((dist - 0.38f) / 0.62f);
                    alpha = alpha * alpha * (3f - 2f * alpha);

                    pixels[y * size + x] = new Color(0f, 0f, 0f, alpha);
                }
            }

            _vignetteTexture.SetPixels(pixels);
            _vignetteTexture.Apply();
            return _vignetteTexture;
        }

        private static void CreateCloakVignette()
        {
            if (_cloakVignetteObj != null) return;

            Canvas targetCanvas = null;
            if (HUDManager.Instance != null && HUDManager.Instance.playerScreenTexture != null)
                targetCanvas = HUDManager.Instance.playerScreenTexture.canvas;

            if (targetCanvas == null)
            {
                GameObject canvasGo = new GameObject("Y4NGZ_ShadowStep_OverlayCanvas");
                _cloakOverlayCanvas = canvasGo.AddComponent<Canvas>();
                _cloakOverlayCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
                _cloakOverlayCanvas.sortingOrder = 320;
                canvasGo.AddComponent<CanvasScaler>();
                canvasGo.AddComponent<GraphicRaycaster>();
                UnityEngine.Object.DontDestroyOnLoad(canvasGo);
                targetCanvas = _cloakOverlayCanvas;
            }

            _cloakVignetteObj = new GameObject("ShadowStepCloakVignette");
            _cloakVignetteObj.transform.SetParent(targetCanvas.transform, false);

            RectTransform rect = _cloakVignetteObj.AddComponent<RectTransform>();
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            _cloakVignette = _cloakVignetteObj.AddComponent<RawImage>();
            _cloakVignette.texture = GetVignetteTexture();
            _cloakVignette.color = new Color(0f, 0.02f, 0.015f, CLOAK_VIGNETTE_BASE_ALPHA);
            _cloakVignette.raycastTarget = false;
            _cloakVignetteObj.transform.SetAsLastSibling();

            Plugin.Log.LogInfo("[Shadow Step] Cloak vignette created.");
        }

        private static void DestroyCloakVignette()
        {
            if (_cloakVignetteObj != null)
            {
                UnityEngine.Object.Destroy(_cloakVignetteObj);
                _cloakVignetteObj = null;
                _cloakVignette = null;
            }

            if (_cloakOverlayCanvas != null)
            {
                UnityEngine.Object.Destroy(_cloakOverlayCanvas.gameObject);
                _cloakOverlayCanvas = null;
            }
        }

        private static void UpdateCloakVignette()
        {
            if (!_cloakEffectsActive || _cloakVignette == null) return;

            _cloakVignetteObj?.transform.SetAsLastSibling();
            float pulse = CLOAK_VIGNETTE_BASE_ALPHA + Mathf.Sin(Time.time * 2f) * 0.05f;
            _cloakVignette.color = new Color(0f, 0.02f, 0.015f, Mathf.Clamp01(pulse));
        }

        // F-SHADOW-12: the external-invisibility state machine had exactly one caller,
        // EscapeReflexPatch, which was itself dead (F-SHADOW-10). Cloak state is now just the
        // Shadow Step flag.
        private static bool IsAnyInvisibilityActive() => ShadowStepUpgrade.IsInvisible;

        // -----------------------------------------------------------------------
        // 8) NETWORK LIFECYCLE HOOKS
        // -----------------------------------------------------------------------

        [HarmonyPatch(typeof(PlayerControllerB), "ConnectClientToPlayerObject")]
        [HarmonyPostfix]
        private static void PostConnectClientToPlayerObject()
        {
            try
            {
                // A late joiner publishes its own state, then pulls everyone else's.
                PublishLocalState(force: true);
                ShadowStepNetState.RequestAllFromServer();
            }
            catch (Exception e)
            {
                Plugin.Log?.LogError($"[Shadow Step] ConnectClientToPlayerObject hook failed: {e}");
            }
        }

        internal static void OnRunReset()
        {
            try
            {
                ShadowStepNetState.ResetForNewCycle();
            }
            catch (Exception e)
            {
                Plugin.Log?.LogError($"[Shadow Step] ResetShip hook failed: {e}");
            }
        }

        /// <summary>S7: a departing player leaves no orphaned table entry or stranded camo shell.</summary>
        [HarmonyPatch(typeof(StartOfRound), "OnPlayerDC")]
        [HarmonyPostfix]
        private static void PostOnPlayerDC(int playerObjectNumber, ulong clientId)
        {
            try
            {
                PlayerControllerB player = ShadowStepNetState.ResolvePlayer(clientId);
                if (player == null && StartOfRound.Instance != null
                    && StartOfRound.Instance.allPlayerScripts != null
                    && playerObjectNumber >= 0
                    && playerObjectNumber < StartOfRound.Instance.allPlayerScripts.Length)
                {
                    player = StartOfRound.Instance.allPlayerScripts[playerObjectNumber];
                }

                ShadowStepNetState.RemoveClient(clientId);
                if (player != null)
                    CamoShellCloak.ForgetPlayer(player);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogError($"[Shadow Step] OnPlayerDC cleanup failed: {e}");
            }
        }

        // -----------------------------------------------------------------------
        // 9) SMOKE POOF AUDIO
        // -----------------------------------------------------------------------

        /// <summary>
        /// Remote cloak / decloak tell for a player who is NOT the local one.
        ///
        /// F-SHADOW-8: this used to Instantiate the first loaded object whose name contained
        /// "smoke", "poof" or "stun" - Resources.FindObjectsOfTypeAll returns live scene instances
        /// and mod-added systems too, so it could clone a stun-grenade host with its own audio,
        /// light, scripts and an unspawned NetworkObject. The self-owned procedural effect is now
        /// the only path.
        ///
        /// F-SHADOW-1: the 2D HUDManager.UIAudio one-shot and the 7-intensity point light are gone.
        /// They announced every cloak AND every decloak to the entire lobby, through walls, from
        /// anywhere on the map. The replacement is a world-space AudioSource that falls off within
        /// 12 m and uses ChangeSuit as the placeholder poof for either transition. The owner's own
        /// audio stays with PlayActivationCue / PlayBreakCue / PlayEndCue.
        /// </summary>
        internal static void SpawnSmokePoof(Vector3 position, bool cloaked)
        {
            GameObject poof = new GameObject("Y4NGZ_ShadowStep_ProceduralPoof");
            poof.transform.position = position + Vector3.up;
            ParticleSystem ps = poof.AddComponent<ParticleSystem>();
            ParticleSystem.MainModule main = ps.main;
            main.duration = 0.28f;
            main.loop = false;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.38f, 0.72f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.25f, 0.85f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.45f, 1.2f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.08f, 0.14f, 0.13f, 0.42f),
                new Color(0.28f, 0.42f, 0.36f, 0.34f));
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.gravityModifier = -0.03f;

            ParticleSystem.EmissionModule emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = 0f;
            emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 18) });

            ParticleSystem.ShapeModule shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.35f;

            ps.Play(withChildren: true);
            UnityEngine.Object.Destroy(poof, 1.4f);

            PlayWorldShadowStepCue(ResolveActivationClip(), position, 0.5f);
        }

        /// <summary>
        /// F-SHADOW-1: a remote cue must be audible only to people who are actually near the player
        /// it belongs to, so it rides its own spatialised source instead of the 2D UI mixer.
        /// </summary>
        private static void PlayWorldShadowStepCue(AudioClip clip, Vector3 position, float volume)
        {
            if (clip == null) return;

            GameObject host = new GameObject("Y4NGZ_ShadowStep_WorldCue");
            host.transform.position = position;

            AudioSource source = host.AddComponent<AudioSource>();
            source.clip = clip;
            source.volume = volume;
            source.spatialBlend = 1f;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.minDistance = 1.5f;
            source.maxDistance = 12f;
            source.playOnAwake = false;
            source.Play();

            UnityEngine.Object.Destroy(host, clip.length + 0.1f);
        }

        // -----------------------------------------------------------------------
        // 10) ROUND RESET + END-OF-ROUND + DEATH CLEANUP
        // -----------------------------------------------------------------------

        // Per-round reset, dispatched by RoundLifecycle.RoundStarted. It used to postfix
        // StartOfRound.StartGame, which never runs on a client (#214).
        internal static void OnRoundStarted()
        {
            StopCloakEffects();
            DestroyCloakVignette();
            CamoShellCloak.CleanupAll();
            // One cloak per round on every peer: RoundLifecycle dispatches this on host and clients.
            ShadowStepUpgrade.Cloak.ResetRound();
            _localTier = -1;
            PublishLocalState(force: true);
        }

        internal static void OnEndOfGame()
        {
            Cleanup();
        }

        [HarmonyPatch(typeof(PlayerControllerB), "KillPlayer")]
        [HarmonyPostfix]
        private static void PostKillPlayer(PlayerControllerB __instance)
        {
            try
            {
                if (__instance == null || !__instance.isPlayerDead) return;

                // Any player's death restores their visuals, local or remote (S8).
                CamoShellCloak.ForgetPlayer(__instance);

                if (!IsLocal(__instance)) return;

                ShadowStepUpgrade.Cloak.Break();
                StopCloakEffects();
                PublishLocalState(force: true);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Shadow Step] KillPlayer cleanup error: {e}");
            }
        }

        internal static void OnDisconnected()
        {
            Cleanup();
            ShadowStepNetState.Clear();
        }

        private static void Cleanup()
        {
            StopCloakEffects();
            DestroyCloakVignette();

            ShadowStepUpgrade.Cloak.Break();
            _localTier = -1;

            _publishedOnce = false;
            _publishedTier = 255;
            _publishedCloak = false;

            CamoShellCloak.CleanupAll();
        }
    }
}
