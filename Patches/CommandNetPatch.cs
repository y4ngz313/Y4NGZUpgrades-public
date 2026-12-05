using System;
using System.Collections.Generic;
using System.Text;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Y4NGZUpgrades.Interactive.Hud;
using Y4NGZUpgrades.UITheme;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    [HarmonyPatch]
    internal static class CommandNetPatch
    {
        // Versioned name: the v2 payload is int playerId, bool speaking. The unversioned name carried
        // a message id first, and an older build resolves no handler for this name, a clean failure.
        private const string MSG_WALKIE = "CommandNet_Walkie_v2";
        private const string MSG_DAMAGE_OUTLINE = "CommandNet_DamageOutline";
        private const string PROMPT_KEY = "command_net_walkie";
        // F-FOREMAN-B-6: 5 Hz. Every refresh is a second full HDRP camera render on top of
        // vanilla's own radar render, for a widget that is 130 px across.
        private const float MINIMAP_REFRESH_INTERVAL = 0.20f;
        private const float MINIMAP_SIZE = 130f;
        private const float MINIMAP_MARGIN = 18f;
        private const float MINIMAP_CHAT_GAP = 10f;
        private const float MINIMAP_INSET = 5f;
        private const float MINIMAP_BORDER_THICKNESS = CommandNetMinimapLook.StockBorderThickness;
        private const float MINIMAP_BORDER_ALPHA = CommandNetMinimapLook.StockBorderAlpha;
        private const float MINIMAP_GRID_ALPHA = CommandNetMinimapLook.StockGridAlpha;
        private const float MINIMAP_CORNER_ARM_LENGTH = 12f;
        private const float MINIMAP_CAMERA_HEIGHT = 3.636f;
        private const float MINIMAP_BOOT_DURATION = 0.42f;
        private const float MINIMAP_BOOT_LINE_PHASE = 0.16f;
        private const float MINIMAP_TACTICAL_DOT_SIZE = 7.5f;
        private const float MINIMAP_TACTICAL_DOT_INSET = 1.35f;
        // F-FOREMAN-B-6: 256 px is already more than the 130 px widget resolves.
        private const int MINIMAP_TEXTURE_SIZE = 256;
        private const int MINIMAP_SCANLINE_COUNT = 11;
        // F-FOREMAN-B-14: the damage-outline dedup set is capped. A few hundred ids is far more than
        // the reliable-sequenced reorder window these messages can produce.
        private const int SEEN_MESSAGE_CAPACITY = 256;

        private static readonly HashSet<long> SeenDamageMessages = new HashSet<long>();
        private static readonly Queue<long> SeenDamageOrder = new Queue<long>();
        // Click targets of the last walkie transition, for its log line.
        private static readonly StringBuilder RealClickTargets = new StringBuilder();
        private static readonly StringBuilder VirtualClickTargets = new StringBuilder();

        private static uint _nextMessageCounter;
        private static PlayerControllerB _listeningPlayer;
        // Per player slot: whether that player transmits on the Supervisor walkie.
        private static bool[] _virtualSpeaking = Array.Empty<bool>();
        private static int _virtualSpeakingCount;
        // After a game ends, a transmit key still held from it is released before it transmits again.
        private static bool _transmitKeyNeedsRelease;
        private static AudioSource[] _virtualWalkieAudio = Array.Empty<AudioSource>();
        private static WalkieTalkie _walkiePrefab;
        private static bool _walkiePrefabResolved;
        private static float _nextMinimapRefresh;
        private static bool _presentationVisible;
        private static bool _hangarStateKnown;
        private static bool _wasInHangarShipRoom;
        private static Vector2 _hudMotionOffset;
        private static bool _cameraMarkerFailureLogged;

        // A HUD theme restyles the minimap through this slot (#1523); unbound, it draws the stock look.
        private static readonly OptionalHudSurfaceSlot MinimapSlot =
            OptionalHudSurfaces.CreateSlot(OptionalHudSurfaces.Minimap);

        private static GameObject _minimapRoot;
        private static RectTransform _minimapRect;
        private static CanvasGroup _minimapCanvasGroup;
        private static Image _minimapPanel;
        private static Image _minimapVignette;
        private static CommandNetMinimapLook _minimapLook;
        private static RawImage _radarImage;
        private static RectTransform _tacticalMarkerLayer;
        private static RectTransform _markerLayer;
        private static Image _bootLine;
        private static RenderTexture _minimapTexture;
        private static Camera _minimapCamera;
        private static Camera _minimapSourceCamera;
        private static Sprite _circleSprite;
        private static Sprite _vignetteSprite;
        private static RectTransform _chatRect;
        private static Vector2 _chatOriginalAnchoredPosition;
        private static bool _chatLayoutCaptured;
        private static float _minimapBootStartTime;
        private static bool _minimapBootActive;
        private static readonly List<Image> MinimapMarkers = new List<Image>();
        private static readonly List<CommandNetMinimapMarkerKind> MinimapMarkerKinds = new List<CommandNetMinimapMarkerKind>();
        private static readonly List<MinimapTacticalDot> MinimapTacticalDots = new List<MinimapTacticalDot>();
        private static readonly List<Image> MinimapAccentImages = new List<Image>();
        private static readonly List<Image> MinimapCornerTickImages = new List<Image>(8);
        private static readonly List<Image> MinimapGridImages = new List<Image>();
        private static readonly List<Image> MinimapScanlineImages = new List<Image>();

        private sealed class MinimapTacticalDot
        {
            public RectTransform Rect;
            public Image Fill;
            public CommandNetMinimapMarkerKind Kind;
        }

        // Per-round reset, dispatched by RoundLifecycle.RoundStarted.
        internal static void OnRoundStarted()
        {
            ClearSeenMessages();
            _nextMinimapRefresh = 0f;
            _hangarStateKnown = false;
            _wasInHangarShipRoom = true;
            _cameraMarkerFailureLogged = false;
            SetMinimapPresentationActive(false);
            SetLocalSpeaking(false);
        }

        internal static void SetPresentationVisible(bool visible)
        {
            _presentationVisible = visible;
            if (!visible)
                SetMinimapPresentationActive(false);
        }

        internal static void SetHudMotionOffset(Vector2 offset)
        {
            if ((_hudMotionOffset - offset).sqrMagnitude <= 0.0001f)
                return;

            _hudMotionOffset = offset;
            ApplyMinimapLayout();
            if (_minimapRoot != null && _minimapRoot.activeSelf)
                ApplyChatLayoutForMinimap();
        }

        internal static void RefreshPresentationTheme()
        {
            RefreshMinimapStyle();
        }

        internal static void ShutdownPresentation()
        {
            _presentationVisible = false;
            _hudMotionOffset = Vector2.zero;
            _hangarStateKnown = false;
            DestroyMinimap();
            SupervisorWalkiePose.Clear();
        }

        internal static void OnEndOfGame()
        {
            SetLocalSpeaking(false);
            _transmitKeyNeedsRelease = true;
            ExitVirtualRadio();
            DestroyMinimap();
            Y4ngzPromptOverlay.ClearPostPlayerMenuPrompt(PROMPT_KEY);
            ClearSeenMessages();
        }

        private static void ClearSeenMessages()
        {
            SeenDamageMessages.Clear();
            SeenDamageOrder.Clear();
        }

        /// <summary>
        /// F-FOREMAN-B-14: dedup with a bounded window. The sets used to be cleared only at round
        /// start and end, so they grew monotonically for a whole round.
        /// </summary>
        private static bool TryMarkSeen(HashSet<long> seen, Queue<long> order, long messageId)
        {
            if (!seen.Add(messageId))
                return false;

            order.Enqueue(messageId);
            while (order.Count > SEEN_MESSAGE_CAPACITY)
                seen.Remove(order.Dequeue());
            return true;
        }

        internal static void TickLocalPlayer(PlayerControllerB player)
        {
            if (!LocalPlayerCheck.IsLocal(player))
                return;

            UpdateVirtualRadioState(player);
            PollTransmitKey(player);
            SweepVirtualSpeakers(player);
            SupervisorWalkiePose.Update(
                StartOfRound.Instance != null ? StartOfRound.Instance.allPlayerScripts : null,
                _virtualSpeaking,
                _virtualSpeakingCount);
            UpdateCommandPrompt(player);
            UpdateMinimap(player);
        }

        [HarmonyPatch(typeof(PlayerControllerB), "DamagePlayer")]
        [HarmonyPostfix]
        private static void PostDamagePlayer(PlayerControllerB __instance, int damageNumber)
        {
            if (!LocalPlayerCheck.IsLocal(__instance))
                return;
            if (damageNumber <= 0 || __instance.isPlayerDead)
                return;

            int playerId = (int)__instance.playerClientId;
            long messageId = NextMessageId();
            HandleDamageNotice(messageId, playerId);
            SendDamageNotice(messageId, playerId);
        }

        private static void UpdateVirtualRadioState(PlayerControllerB player)
        {
            if (player == null || player.isPlayerDead || !CommandNetUpgrade.HasVirtualWalkie())
            {
                SetLocalSpeaking(false);
                ExitVirtualRadio();
                return;
            }

            EnterVirtualRadio(player);
        }

        private static void PollTransmitKey(PlayerControllerB player)
        {
            if (player == null || !CommandNetUpgrade.HasVirtualWalkie())
                return;

            bool canTransmit = !player.isPlayerDead
                               && !player.isTypingChat
                               && !player.inTerminalMenu
                               && !player.inSpecialInteractAnimation
                               && !CourierDronePatch.IsLocalInputCaptured
                               && (player.quickMenuManager == null || !player.quickMenuManager.isMenuOpen);

            bool pressed = Gui.UpgradeInput.IsPressed(Gui.Plugin.Keybinds?.CommandNetTransmit);
            if (!pressed)
                _transmitKeyNeedsRelease = false;
            SetLocalSpeaking(canTransmit && pressed && !_transmitKeyNeedsRelease);
        }

        private static void EnterVirtualRadio(PlayerControllerB player)
        {
            if (player == null)
                return;

            // F-FOREMAN-B-1: this runs from a PlayerControllerB.Update postfix, so it is reached
            // every frame. UpdatePlayerVoiceEffects() walks every player doing three GetComponent
            // calls each and resets vanilla's own 2 s interval, so it may only run on an actual
            // transition - never on a frame where the state is already what we want.
            if (_listeningPlayer == player && player.holdingWalkieTalkie)
                return;

            if (_listeningPlayer != player)
            {
                ExitVirtualRadio();
                _listeningPlayer = player;
            }

            player.holdingWalkieTalkie = true;
            UpdateVoiceEffects();
        }

        private static void ExitVirtualRadio()
        {
            // F-FOREMAN-B-1: nothing to undo means nothing to recompute. This used to fall
            // through to UpdateVoiceEffects() every frame for every player, upgrade or not.
            if (_listeningPlayer == null)
                return;

            PlayerControllerB player = _listeningPlayer;
            _listeningPlayer = null;
            // F-FOREMAN-B-15: the walkie item owns this flag. Restoring a snapshot taken on the
            // first Enter wrote a stale false over a player who had since switched a real walkie
            // on, leaving them deaf to it; re-read the live state from the walkies in their slots (belt included).
            player.holdingWalkieTalkie = HasSwitchedOnWalkie(player);
            UpdateVoiceEffects();
        }

        private static bool HasSwitchedOnWalkie(PlayerControllerB player)
        {
            return HoldsWalkie(player, false);
        }

        // Vanilla fills the hotbar and the utility belt on every peer, late joiners included, and clears both on a drop; a despawned walkie reads as null.
        private static bool HoldsWalkie(PlayerControllerB player, bool transmitting)
        {
            if (player == null)
                return false;

            WalkieTalkie belt = player.ItemOnlySlot as WalkieTalkie;
            if (belt != null && (transmitting ? belt.clientIsHoldingAndSpeakingIntoThis : belt.isBeingUsed))
                return true;

            GrabbableObject[] slots = player.ItemSlots;
            for (int i = 0; slots != null && i < slots.Length; i++)
            {
                WalkieTalkie walkie = slots[i] as WalkieTalkie;
                if (walkie != null && (transmitting ? walkie.clientIsHoldingAndSpeakingIntoThis : walkie.isBeingUsed))
                    return true;
            }

            return false;
        }

        private static void SetLocalSpeaking(bool speaking)
        {
            PlayerControllerB player = GameNetworkManager.Instance?.localPlayerController;
            if (player == null || SpeakingStateMatches(player, speaking))
                return;

            if (speaking && _listeningPlayer == null)
                EnterVirtualRadio(player);

            SetVirtualSpeaking(player, speaking, true, "local key");
            SendWalkieMessage((int)player.playerClientId, speaking);
        }

        /// <summary>
        /// The one place a player's Supervisor walkie transmission starts or stops, on every peer.
        /// Voice routing needs only the speaker's speakingToWalkieTalkie and the listener's
        /// holdingWalkieTalkie; no real walkie is marked as transmitting, so none relays its holder's
        /// sounds.
        /// </summary>
        private static void SetVirtualSpeaking(PlayerControllerB player, bool speaking, bool playClicks, string reason)
        {
            if (player == null || SpeakingStateMatches(player, speaking))
                return;

            int slot = (int)player.playerClientId;
            // A player already transmitting on a real walkie has had vanilla's clicks; the real walkie owns them.
            bool realWalkieOwnsClicks = IsTransmittingOnRealWalkie(player);
            SetSpeakingRecord(slot, speaking);
            if (speaking)
                player.speakingToWalkieTalkie = true;
            else if (!IsTransmittingOnRealWalkie(player))
                player.speakingToWalkieTalkie = false;

            RealClickTargets.Clear();
            VirtualClickTargets.Clear();
            (int realClicks, int virtualClicks) = playClicks && !realWalkieOwnsClicks ? PlayTransmitClicks(player, speaking) : (0, 0);
            UpdateVoiceEffects();
            Plugin.Log?.LogInfo(
                $"[Command Net] walkie player #{slot} {player.playerUsername} speaking={(speaking ? "true" : "false")} ({reason}); "
                + $"clicks real={realClicks} [{RealClickTargets}] virtual={virtualClicks} [{VirtualClickTargets}]; "
                + $"radio here={DescribeRadioHere(player)}");
        }

        // A start whose flag vanilla cleared meanwhile does not match, so it re-applies.
        private static bool SpeakingStateMatches(PlayerControllerB player, bool speaking)
        {
            return IsVirtualSpeaking((int)player.playerClientId) == speaking
                   && (!speaking || player.speakingToWalkieTalkie);
        }

        private static bool IsVirtualSpeaking(int slot)
        {
            return slot >= 0 && slot < _virtualSpeaking.Length && _virtualSpeaking[slot];
        }

        private static void SetSpeakingRecord(int slot, bool speaking)
        {
            if (slot < 0 || IsVirtualSpeaking(slot) == speaking)
                return;

            if (slot >= _virtualSpeaking.Length)
            {
                PlayerControllerB[] players = StartOfRound.Instance != null ? StartOfRound.Instance.allPlayerScripts : null;
                Array.Resize(ref _virtualSpeaking, Math.Max(slot + 1, players != null ? players.Length : 0));
            }

            _virtualSpeaking[slot] = speaking;
            _virtualSpeakingCount += speaking ? 1 : -1;
        }

        internal static bool IsTransmittingOnRealWalkie(PlayerControllerB player)
        {
            return HoldsWalkie(player, true);
        }

        // Ends remote transmissions whose stop never reaches this peer: a disconnect (which also
        // clears vanilla's stale flag on the vacated slot), a death (with the stop clicks), and a flag
        // vanilla reset itself, such as a real walkie's stop. The local slot belongs to SetLocalSpeaking.
        private static void SweepVirtualSpeakers(PlayerControllerB local)
        {
            if (_virtualSpeakingCount == 0)
                return;

            PlayerControllerB[] players = StartOfRound.Instance != null ? StartOfRound.Instance.allPlayerScripts : null;
            int localSlot = (int)local.playerClientId;
            for (int slot = 0; slot < _virtualSpeaking.Length; slot++)
            {
                if (!_virtualSpeaking[slot] || slot == localSlot)
                    continue;

                PlayerControllerB player = players != null && slot < players.Length ? players[slot] : null;
                if (player == null)
                    SetSpeakingRecord(slot, false);
                else if (player.isPlayerDead)
                    SetVirtualSpeaking(player, false, true, "died");
                else if (!player.isPlayerControlled)
                    SetVirtualSpeaking(player, false, false, "disconnected");
                else if (!player.speakingToWalkieTalkie)
                    SetSpeakingRecord(slot, false);
            }
        }

        // Every peer plays the clicks itself, as vanilla does: each real walkie's own click, plus a
        // virtual click at each living Supervisor whose own walkies play no real click.
        private static (int Real, int Virtual) PlayTransmitClicks(PlayerControllerB speaker, bool start)
        {
            int realClicks = 0;
            List<WalkieTalkie> walkies = WalkieTalkie.allWalkieTalkies;
            for (int i = 0; walkies != null && i < walkies.Count; i++)
            {
                WalkieTalkie walkie = walkies[i];
                if (walkie == null
                    || walkie.thisAudio == null
                    || !WalkieClicks(walkie, speaker, start))
                    continue;

                AudioClip[] clips = start ? walkie.startTransmissionSFX : walkie.stopTransmissionSFX;
                if (clips == null || clips.Length == 0)
                    continue;
                RoundManager.PlayRandomClip(walkie.thisAudio, clips);
                realClicks++;
                AppendClickTarget(RealClickTargets, walkie.playerHeldBy);
            }

            int virtualClicks = 0;
            WalkieTalkie prefab = GetWalkiePrefab();
            AudioClip[] prefabClips = prefab == null ? null : start ? prefab.startTransmissionSFX : prefab.stopTransmissionSFX;
            PlayerControllerB[] players = StartOfRound.Instance != null ? StartOfRound.Instance.allPlayerScripts : null;
            if (prefabClips == null || prefabClips.Length == 0 || players == null)
                return (realClicks, virtualClicks);

            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB listener = players[i];
                if (listener == null)
                    continue;

                bool isSpeaker = listener == speaker;
                if (!CommandNetWalkieRules.VirtualWalkieClicks(
                        start,
                        isSpeaker,
                        isSpeaker || UpgradeTierSync.GetTier(listener.actualClientId, CommandNetUpgrade.UPGRADE_ID) >= 1,
                        listener.isPlayerControlled && !listener.isPlayerDead,
                        OwnWalkieClicks(listener, speaker, start)))
                    continue;

                RoundManager.PlayRandomClip(VirtualWalkieAudio(listener, prefab.thisAudio), prefabClips);
                virtualClicks++;
                AppendClickTarget(VirtualClickTargets, listener);
            }

            return (realClicks, virtualClicks);
        }

        // Vanilla's real click for one walkie at this transition.
        private static bool WalkieClicks(WalkieTalkie walkie, PlayerControllerB speaker, bool start)
        {
            return CommandNetWalkieRules.RealWalkieClicks(
                start, walkie.isBeingUsed, walkie.playerHeldBy == speaker, IsPocketedHeldWalkie(walkie));
        }

        // Whether any walkie in the listener's utility belt or hotbar plays the real click for this
        // transition; a despawned walkie reads as null.
        private static bool OwnWalkieClicks(PlayerControllerB listener, PlayerControllerB speaker, bool start)
        {
            WalkieTalkie belt = listener.ItemOnlySlot as WalkieTalkie;
            if (belt != null && WalkieClicks(belt, speaker, start))
                return true;

            GrabbableObject[] slots = listener.ItemSlots;
            for (int i = 0; slots != null && i < slots.Length; i++)
            {
                WalkieTalkie walkie = slots[i] as WalkieTalkie;
                if (walkie != null && WalkieClicks(walkie, speaker, start))
                    return true;
            }

            return false;
        }

        private static void AppendClickTarget(StringBuilder targets, PlayerControllerB holder)
        {
            if (targets.Length > 0)
                targets.Append(' ');
            if (holder != null)
                targets.Append(holder.playerClientId);
            else
                targets.Append("floor");
        }

        // One source per player slot, at the head, with the vanilla walkie's own audio settings, so
        // the click sounds like a walkie in that player's hand.
        private static AudioSource VirtualWalkieAudio(PlayerControllerB player, AudioSource template)
        {
            int slot = (int)player.playerClientId;
            if (slot >= _virtualWalkieAudio.Length)
                Array.Resize(ref _virtualWalkieAudio, slot + 1);
            if (_virtualWalkieAudio[slot] != null)
                return _virtualWalkieAudio[slot];

            GameObject holder = new GameObject("Y4NGZ_CommandNetWalkieAudio");
            holder.transform.SetParent(player.playerGlobalHead != null ? player.playerGlobalHead : player.transform, false);
            AudioSource source = holder.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.volume = template.volume;
            source.priority = template.priority;
            source.dopplerLevel = template.dopplerLevel;
            source.minDistance = template.minDistance;
            source.maxDistance = template.maxDistance;
            source.rolloffMode = template.rolloffMode;
            source.spread = template.spread;
            source.spatialBlend = template.spatialBlend;
            source.outputAudioMixerGroup = template.outputAudioMixerGroup;
            source.SetCustomCurve(AudioSourceCurveType.CustomRolloff, template.GetCustomCurve(AudioSourceCurveType.CustomRolloff));
            source.SetCustomCurve(AudioSourceCurveType.SpatialBlend, template.GetCustomCurve(AudioSourceCurveType.SpatialBlend));
            source.SetCustomCurve(AudioSourceCurveType.Spread, template.GetCustomCurve(AudioSourceCurveType.Spread));
            source.SetCustomCurve(AudioSourceCurveType.ReverbZoneMix, template.GetCustomCurve(AudioSourceCurveType.ReverbZoneMix));
            _virtualWalkieAudio[slot] = source;
            return source;
        }

        // The vanilla walkie item, found once in StartOfRound.allItemsList: its clips and audio
        // settings voice the virtual clicks.
        private static WalkieTalkie GetWalkiePrefab()
        {
            if (_walkiePrefabResolved)
                return _walkiePrefab;

            List<Item> items = StartOfRound.Instance != null && StartOfRound.Instance.allItemsList != null
                ? StartOfRound.Instance.allItemsList.itemsList
                : null;
            if (items == null)
                return null;

            _walkiePrefabResolved = true;
            for (int i = 0; i < items.Count; i++)
            {
                GameObject prefab = items[i] != null ? items[i].spawnPrefab : null;
                WalkieTalkie walkie = prefab != null ? prefab.GetComponent<WalkieTalkie>() : null;
                if (walkie == null)
                    continue;

                if (walkie.thisAudio != null)
                    _walkiePrefab = walkie;
                break;
            }

            if (_walkiePrefab == null)
                Plugin.Log?.LogWarning("[Command Net] No walkie-talkie item with an audio source; Supervisor walkie clicks play on real walkies only.");
            return _walkiePrefab;
        }

        // This peer's voice routing of the speaker, read after UpdatePlayerVoiceEffects.
        private static string DescribeRadioHere(PlayerControllerB player)
        {
            if (LocalPlayerCheck.IsLocal(player))
                return "own voice";

            AudioSource voice = player.currentVoiceChatAudioSource;
            if (voice == null)
                return "no voice source";

            AudioHighPassFilter highPass = voice.GetComponent<AudioHighPassFilter>();
            return highPass != null && highPass.enabled && voice.spatialBlend == 0f ? "on" : "off";
        }

        private static bool IsPocketedHeldWalkie(WalkieTalkie walkie)
        {
            if (walkie == null || walkie.playerHeldBy == null)
                return false;
            GrabbableObject held = walkie.playerHeldBy.currentlyHeldObjectServer;
            return held != null && held.GetComponent<WalkieTalkie>() != null && walkie.isPocketed;
        }

        private static void UpdateVoiceEffects()
        {
            if (StartOfRound.Instance == null)
                return;

            try
            {
                StartOfRound.Instance.UpdatePlayerVoiceEffects();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"[Command Net] Voice update skipped: {ex.Message}");
            }
        }

        private static void HandleDamageNotice(long messageId, int playerId)
        {
            if (!TryMarkSeen(SeenDamageMessages, SeenDamageOrder, messageId))
                return;
            if (!CommandNetUpgrade.HasDamageOutline())
                return;

            StartOfRound round = StartOfRound.Instance;
            if (round == null || round.allPlayerScripts == null)
                return;
            if (playerId < 0 || playerId >= round.allPlayerScripts.Length)
                return;

            PlayerControllerB damaged = round.allPlayerScripts[playerId];
            if (damaged == null || damaged.isPlayerDead || !damaged.isPlayerControlled)
                return;

            // F-FOREMAN-B-3: apply the outline locally only. The damage notice is already fanned
            // out to every client and gated here on the *receiver* owning level 2, so every
            // eligible player paints their own outline. Re-fanning a ping mark from each receiver
            // amplified O(N^2) and, because the ping receive path has no ownership check, painted
            // the outline on players who own neither upgrade.
            // F-FOREMAN-B-12: the duration comes from Command Net's own constant so the catalog's
            // "5 seconds" cannot drift when Ping is retuned.
            ForemanPingPatch.MarkTeammateFromCommandNetLocal(damaged, CommandNetUpgrade.DAMAGE_OUTLINE_SECONDS);
        }

        private static string _cachedPromptText;
        private static string _cachedPromptPath;
        private static bool _cachedPromptSpeaking;

        private static void UpdateCommandPrompt(PlayerControllerB player)
        {
            // F-FOREMAN-B-18: also clear in orbit. The prompt used to sit on the HUD all game,
            // matching the Worklight prompt's gating (WorklightBeaconPatch.UpdatePrompt).
            if (!CommandNetUpgrade.HasVirtualWalkie()
                || player == null
                || player.isPlayerDead
                || player.isTypingChat
                || player.inTerminalMenu
                || (StartOfRound.Instance != null && StartOfRound.Instance.inShipPhase)
                || (player.quickMenuManager != null && player.quickMenuManager.isMenuOpen))
            {
                Y4ngzPromptOverlay.ClearPostPlayerMenuPrompt(PROMPT_KEY);
                return;
            }

            string bindingPath = Gui.UpgradeInput.EffectivePath(Gui.Plugin.Keybinds?.CommandNetTransmit);
            bool speaking = IsVirtualSpeaking((int)player.playerClientId);
            if (_cachedPromptText == null
                || _cachedPromptSpeaking != speaking
                || !string.Equals(_cachedPromptPath, bindingPath, StringComparison.Ordinal))
            {
                _cachedPromptPath = bindingPath;
                _cachedPromptSpeaking = speaking;
                string label = Gui.UpgradeInput.DisplayLabel(Gui.Plugin.Keybinds?.CommandNetTransmit, "J");
                // F-FOREMAN-B-18: nothing on screen told the player the key was actually keying
                // the channel.
                _cachedPromptText = speaking
                    ? $"Walkie-talkie: [{label}] TRANSMITTING"
                    : $"Walkie-talkie: [{label}]";
            }

            Y4ngzPromptOverlay.SetPostPlayerMenuPrompt(PROMPT_KEY, _cachedPromptText);
        }

        private static void UpdateMinimap(PlayerControllerB player)
        {
            if (!CommandNetUpgrade.HasMinimap() || player == null || player.isPlayerDead || !IsLandedOnPlanet())
            {
                _hangarStateKnown = false;
                DestroyMinimap();
                return;
            }

            bool inHangarShipRoom = player.isInHangarShipRoom;
            bool exitedShip = !_hangarStateKnown
                ? !inHangarShipRoom
                : _wasInHangarShipRoom && !inHangarShipRoom;
            _hangarStateKnown = true;
            _wasInHangarShipRoom = inHangarShipRoom;

            if (inHangarShipRoom || !_presentationVisible)
            {
                SetMinimapPresentationActive(false);
                return;
            }

            bool existedBeforeExit = _minimapRoot != null;
            EnsureMinimap();
            if (_minimapRoot == null)
                return;

            SetMinimapPresentationActive(true);
            if (existedBeforeExit && exitedShip)
                RestartMinimapBootAnimation();

            ApplyChatLayoutForMinimap();
            UpdateMinimapBootAnimation();

            if (Time.unscaledTime < _nextMinimapRefresh)
                return;
            _nextMinimapRefresh = Time.unscaledTime + MINIMAP_REFRESH_INTERVAL;

            bool rendered = RenderMinimap(player);
            if (!rendered)
            {
                if (_radarImage != null)
                    _radarImage.enabled = false;
                HideAllMinimapMarkers();
                return;
            }

            if (_radarImage != null)
                _radarImage.enabled = true;

            UpdateMinimapMarkers(player);
        }

        private static bool IsLandedOnPlanet()
        {
            StartOfRound round = StartOfRound.Instance;
            return round != null && !round.inShipPhase && round.shipDoorsEnabled;
        }

        private static void SetMinimapPresentationActive(bool active)
        {
            if (_minimapRoot == null)
            {
                if (!active)
                    RestoreChatLayout();
                return;
            }

            if (_minimapRoot.activeSelf != active)
                _minimapRoot.SetActive(active);

            if (active)
            {
                ApplyMinimapLayout();
                return;
            }

            RestoreChatLayout();
        }

        private static void RestartMinimapBootAnimation()
        {
            if (_minimapRect == null || _minimapCanvasGroup == null)
                return;

            _minimapBootStartTime = Time.unscaledTime;
            _minimapBootActive = true;
            _minimapRect.localScale = new Vector3(1f, 0.02f, 1f);
            _minimapCanvasGroup.alpha = 0f;
            SetBootLineVisible(false, 0f);
        }

        private static void ApplyMinimapLayout()
        {
            if (_minimapRect == null)
                return;

            Canvas canvas = _minimapRect.GetComponentInParent<Canvas>();
            float scaleFactor = canvas != null && canvas.scaleFactor > 0.01f ? canvas.scaleFactor : 1f;
            Rect safeArea = Screen.safeArea;
            float safeLeft = safeArea.xMin / scaleFactor;
            float safeBottom = safeArea.yMin / scaleFactor;
            _minimapRect.anchoredPosition = new Vector2(
                MINIMAP_MARGIN + safeLeft + _hudMotionOffset.x,
                MINIMAP_MARGIN + MINIMAP_SIZE * 0.5f + safeBottom + _hudMotionOffset.y);
        }

        private static void UpdateMinimapBootAnimation()
        {
            if (_minimapRect == null || _minimapCanvasGroup == null)
                return;

            if (!_minimapBootActive)
            {
                _minimapRect.localScale = Vector3.one;
                _minimapCanvasGroup.alpha = 1f;
                if (_bootLine != null)
                    _bootLine.gameObject.SetActive(false);
                return;
            }

            float elapsed = Time.unscaledTime - _minimapBootStartTime;
            float lineT = Mathf.Clamp01(elapsed / MINIMAP_BOOT_LINE_PHASE);
            float expandT = Mathf.Clamp01((elapsed - MINIMAP_BOOT_LINE_PHASE) / (MINIMAP_BOOT_DURATION - MINIMAP_BOOT_LINE_PHASE));
            float smoothLine = Mathf.SmoothStep(0f, 1f, lineT);
            float smoothExpand = Mathf.SmoothStep(0f, 1f, expandT);

            if (elapsed < MINIMAP_BOOT_LINE_PHASE)
            {
                _minimapRect.localScale = new Vector3(1f, Mathf.Lerp(0.012f, 0.035f, smoothLine), 1f);
                _minimapCanvasGroup.alpha = Mathf.Lerp(0.2f, 1f, smoothLine);
                SetBootLineVisible(true, Mathf.Lerp(0.35f, 0.96f, smoothLine));
                return;
            }

            _minimapRect.localScale = new Vector3(1f, Mathf.Lerp(0.05f, 1f, smoothExpand), 1f);
            _minimapCanvasGroup.alpha = 1f;
            SetBootLineVisible(expandT < 0.78f, Mathf.Lerp(0.9f, 0f, expandT));

            if (elapsed >= MINIMAP_BOOT_DURATION)
            {
                _minimapBootActive = false;
                _minimapRect.localScale = Vector3.one;
                _minimapCanvasGroup.alpha = 1f;
                SetBootLineVisible(false, 0f);
            }
        }

        private static void SetBootLineVisible(bool visible, float alpha)
        {
            if (_bootLine == null)
                return;

            _bootLine.gameObject.SetActive(visible);
            _bootLine.color = _minimapLook.BootLine.WithAlpha(alpha).ToColor();
        }

        private static void ApplyChatLayoutForMinimap()
        {
            RectTransform chatRect = ResolveChatRect();
            if (chatRect == null)
                return;

            if (_chatRect != chatRect)
            {
                RestoreChatLayout();
                _chatRect = chatRect;
                _chatOriginalAnchoredPosition = chatRect.anchoredPosition;
                _chatLayoutCaptured = true;
            }

            float bottomMargin = _minimapRect != null
                ? _minimapRect.anchoredPosition.y - MINIMAP_SIZE * 0.5f
                : MINIMAP_MARGIN;
            float verticalOffset = MINIMAP_SIZE + bottomMargin + MINIMAP_CHAT_GAP;
            chatRect.anchoredPosition = _chatOriginalAnchoredPosition + new Vector2(0f, verticalOffset);
        }

        /// <summary>
        /// F-FOREMAN-B-6: ApplyChatLayoutForMinimap is not throttled - it runs every frame - so the
        /// GetComponent is cached and only re-paid when the HUDManager instance itself changes.
        /// </summary>
        private static RectTransform ResolveChatRect()
        {
            HUDManager hud = HUDManager.Instance;
            if (hud == null)
            {
                _resolvedChatHud = null;
                _resolvedChatRect = null;
                return null;
            }

            if (ReferenceEquals(_resolvedChatHud, hud) && _resolvedChatRect != null)
                return _resolvedChatRect;

            if (hud.Chat == null || hud.Chat.canvasGroup == null)
                return null;

            _resolvedChatHud = hud;
            _resolvedChatRect = hud.Chat.canvasGroup.GetComponent<RectTransform>();
            return _resolvedChatRect;
        }

        private static HUDManager _resolvedChatHud;
        private static RectTransform _resolvedChatRect;

        private static void RestoreChatLayout()
        {
            if (_chatLayoutCaptured && _chatRect != null)
                _chatRect.anchoredPosition = _chatOriginalAnchoredPosition;

            _chatRect = null;
            _chatOriginalAnchoredPosition = Vector2.zero;
            _chatLayoutCaptured = false;
        }

        private static void EnsureMinimap()
        {
            if (_minimapRoot != null)
                return;
            if (HUDManager.Instance == null || HUDManager.Instance.playerScreenTexture == null)
                return;

            Canvas canvas = HUDManager.Instance.playerScreenTexture.canvas;
            if (canvas == null)
                return;

            _minimapRoot = new GameObject("Y4NGZ_CommandNetMinimap");
            _minimapRoot.transform.SetParent(canvas.transform, worldPositionStays: false);
            _minimapRoot.transform.SetAsLastSibling();
            _minimapCanvasGroup = _minimapRoot.AddComponent<CanvasGroup>();
            _minimapCanvasGroup.alpha = 0f;
            _minimapCanvasGroup.interactable = false;
            _minimapCanvasGroup.blocksRaycasts = false;
            _minimapRect = _minimapRoot.AddComponent<RectTransform>();
            _minimapRect.anchorMin = Vector2.zero;
            _minimapRect.anchorMax = Vector2.zero;
            _minimapRect.pivot = new Vector2(0f, 0.5f);
            _minimapRect.sizeDelta = new Vector2(MINIMAP_SIZE, MINIMAP_SIZE);
            _minimapRect.localScale = new Vector3(1f, 0.02f, 1f);

            _minimapPanel = _minimapRoot.AddComponent<Image>();
            _minimapPanel.sprite = TerminalUiKit.GetPixelSprite();
            _minimapPanel.color = GetMinimapPanelColor(CommandNetMinimapLook.StockPanelAlpha);
            _minimapPanel.raycastTarget = false;

            GameObject imageGo = new GameObject("VanillaRadarTexture");
            imageGo.transform.SetParent(_minimapRoot.transform, worldPositionStays: false);
            RectTransform imageRect = imageGo.AddComponent<RectTransform>();
            imageRect.anchorMin = Vector2.zero;
            imageRect.anchorMax = Vector2.one;
            imageRect.offsetMin = new Vector2(MINIMAP_INSET, MINIMAP_INSET);
            imageRect.offsetMax = new Vector2(-MINIMAP_INSET, -MINIMAP_INSET);
            _radarImage = imageGo.AddComponent<RawImage>();
            _radarImage.color = UiTheme.White.ToRgba().WithAlpha(CommandNetMinimapLook.StockRadarAlpha).ToColor();
            _radarImage.raycastTarget = false;
            _radarImage.uvRect = new Rect(0f, 0f, 1f, 1f);

            GameObject tacticalMarkerGo = new GameObject("TacticalMarkers");
            tacticalMarkerGo.transform.SetParent(_minimapRoot.transform, worldPositionStays: false);
            _tacticalMarkerLayer = tacticalMarkerGo.AddComponent<RectTransform>();
            _tacticalMarkerLayer.anchorMin = Vector2.zero;
            _tacticalMarkerLayer.anchorMax = Vector2.one;
            _tacticalMarkerLayer.offsetMin = imageRect.offsetMin;
            _tacticalMarkerLayer.offsetMax = imageRect.offsetMax;

            GameObject markerGo = new GameObject("NavigationMarkers");
            markerGo.transform.SetParent(_minimapRoot.transform, worldPositionStays: false);
            _markerLayer = markerGo.AddComponent<RectTransform>();
            _markerLayer.anchorMin = Vector2.zero;
            _markerLayer.anchorMax = Vector2.one;
            _markerLayer.offsetMin = imageRect.offsetMin;
            _markerLayer.offsetMax = imageRect.offsetMax;

            Color accent = GetMinimapAccentColor(MINIMAP_BORDER_ALPHA);
            Color grid = GetMinimapAccentColor(MINIMAP_GRID_ALPHA);
            CreateCrtScanlines(_minimapRoot.transform);
            CreateCrtVignette(_minimapRoot.transform);
            CreateLine("GridV1", _minimapRoot.transform, new Vector2(0.333f, 0f), new Vector2(0.333f, 1f), new Vector2(-0.5f, MINIMAP_INSET + 2f), new Vector2(0.5f, -MINIMAP_INSET - 2f), grid, registerAccent: false);
            CreateLine("GridV2", _minimapRoot.transform, new Vector2(0.666f, 0f), new Vector2(0.666f, 1f), new Vector2(-0.5f, MINIMAP_INSET + 2f), new Vector2(0.5f, -MINIMAP_INSET - 2f), grid, registerAccent: false);
            CreateLine("GridH1", _minimapRoot.transform, new Vector2(0f, 0.333f), new Vector2(1f, 0.333f), new Vector2(MINIMAP_INSET + 2f, -0.5f), new Vector2(-MINIMAP_INSET - 2f, 0.5f), grid, registerAccent: false);
            CreateLine("GridH2", _minimapRoot.transform, new Vector2(0f, 0.666f), new Vector2(1f, 0.666f), new Vector2(MINIMAP_INSET + 2f, -0.5f), new Vector2(-MINIMAP_INSET - 2f, 0.5f), grid, registerAccent: false);

            CreateLine("Top", _minimapRoot.transform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -MINIMAP_BORDER_THICKNESS), new Vector2(0f, 0f), accent, registerAccent: true);
            CreateLine("Bottom", _minimapRoot.transform, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 0f), new Vector2(0f, MINIMAP_BORDER_THICKNESS), accent, registerAccent: true);
            CreateLine("Left", _minimapRoot.transform, new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0f), new Vector2(MINIMAP_BORDER_THICKNESS, 0f), accent, registerAccent: true);
            CreateLine("Right", _minimapRoot.transform, new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(-MINIMAP_BORDER_THICKNESS, 0f), new Vector2(0f, 0f), accent, registerAccent: true);
            CreateMinimapCornerTicks(_minimapRoot.transform, accent);
            CreateBootLine(_minimapRoot.transform, accent);

            EnsureMinimapTexture();
            ApplyMinimapLayout();
            RefreshMinimapStyle();
            RestartMinimapBootAnimation();
            MinimapSlot.Bind(_minimapRoot.transform);
        }

        private static void CreateLine(
            string name,
            Transform parent,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 offsetMin,
            Vector2 offsetMax,
            Color color,
            bool registerAccent)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, worldPositionStays: false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.offsetMin = offsetMin;
            rt.offsetMax = offsetMax;
            Image img = go.AddComponent<Image>();
            img.sprite = TerminalUiKit.GetPixelSprite();
            img.color = color;
            img.raycastTarget = false;

            if (registerAccent)
                MinimapAccentImages.Add(img);
            else
                MinimapGridImages.Add(img);
        }

        private static void CreateMinimapCornerTicks(Transform parent, Color color)
        {
            for (int i = 0; i < 8; i++)
            {
                int corner = i / 2;
                Vector2 anchor = new Vector2(corner % 2, corner / 2);
                GameObject go = new GameObject($"CornerTick{i}");
                go.transform.SetParent(parent, worldPositionStays: false);
                RectTransform rt = go.AddComponent<RectTransform>();
                rt.anchorMin = anchor;
                rt.anchorMax = anchor;
                rt.pivot = anchor;
                rt.anchoredPosition = Vector2.zero;
                rt.sizeDelta = i % 2 == 0
                    ? new Vector2(MINIMAP_CORNER_ARM_LENGTH, MINIMAP_BORDER_THICKNESS)
                    : new Vector2(MINIMAP_BORDER_THICKNESS, MINIMAP_CORNER_ARM_LENGTH);
                Image img = go.AddComponent<Image>();
                img.sprite = TerminalUiKit.GetPixelSprite();
                img.color = color;
                img.raycastTarget = false;
                img.enabled = false;
                MinimapCornerTickImages.Add(img);
            }
        }

        private static Color GetMinimapAccentColor(float alpha)
        {
            Color color = UiTheme.Accent;
            color.a = alpha;
            return color;
        }

        private static Color GetMinimapPanelColor(float alpha)
        {
            Color color = UiTheme.Panel;
            color.a = alpha;
            return color;
        }

        private static void CreateCrtScanlines(Transform parent)
        {
            for (int i = 1; i < MINIMAP_SCANLINE_COUNT; i++)
            {
                float y = i / (float)MINIMAP_SCANLINE_COUNT;
                GameObject go = new GameObject($"Scanline{i}");
                go.transform.SetParent(parent, worldPositionStays: false);
                RectTransform rt = go.AddComponent<RectTransform>();
                rt.anchorMin = new Vector2(0f, y);
                rt.anchorMax = new Vector2(1f, y);
                rt.offsetMin = new Vector2(MINIMAP_INSET + 1f, -0.4f);
                rt.offsetMax = new Vector2(-MINIMAP_INSET - 1f, 0.4f);

                Image img = go.AddComponent<Image>();
                img.sprite = TerminalUiKit.GetPixelSprite();
                img.color = CommandNetMinimapLook.StockScanline.ToColor();
                img.raycastTarget = false;
                MinimapScanlineImages.Add(img);
            }
        }

        private static void CreateCrtVignette(Transform parent)
        {
            GameObject go = new GameObject("CrtVignette");
            go.transform.SetParent(parent, worldPositionStays: false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(MINIMAP_INSET, MINIMAP_INSET);
            rt.offsetMax = new Vector2(-MINIMAP_INSET, -MINIMAP_INSET);

            _minimapVignette = go.AddComponent<Image>();
            _minimapVignette.sprite = GetVignetteSprite();
            _minimapVignette.color = new Color(1f, 1f, 1f, 0.90f);
            _minimapVignette.raycastTarget = false;
        }

        private static void CreateBootLine(Transform parent, Color accent)
        {
            GameObject go = new GameObject("BootLine");
            go.transform.SetParent(parent, worldPositionStays: false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 0.5f);
            rt.anchorMax = new Vector2(1f, 0.5f);
            rt.offsetMin = new Vector2(MINIMAP_INSET + 1f, -0.8f);
            rt.offsetMax = new Vector2(-MINIMAP_INSET - 1f, 0.8f);

            _bootLine = go.AddComponent<Image>();
            _bootLine.sprite = TerminalUiKit.GetPixelSprite();
            _bootLine.color = accent;
            _bootLine.raycastTarget = false;
            _bootLine.gameObject.SetActive(false);
        }

        private static bool RenderMinimap(PlayerControllerB player)
        {
            ManualCameraRenderer mapScreen = StartOfRound.Instance != null
                ? StartOfRound.Instance.mapScreen
                : null;
            Camera sourceCamera = mapScreen != null ? mapScreen.mapCamera : null;
            if (player == null || sourceCamera == null)
                return false;

            EnsureMinimapTexture();
            EnsureMinimapCamera(sourceCamera);
            if (_minimapCamera == null || _minimapTexture == null)
                return false;

            Vector3 focus = VanillaMapUiCapture.ResolveMapFocus(player);

            // Everything that mutates vanilla state happens inside the try, so an exception in the
            // camera or contour setup cannot leave the real map screen blanked.
            GameObject contourMap = null;
            bool hidVanillaUi = false;
            VanillaMapUiCapture.VanillaMapUiState vanillaUi = default;
            bool restoreContour = false;
            bool contourWasActive = false;
            Vector3 contourPosition = Vector3.zero;
            try
            {
                ConfigureMinimapCamera(player, mapScreen, sourceCamera, focus.x, focus.y, focus.z);

                vanillaUi = VanillaMapUiCapture.HideVanillaMapUi(mapScreen);
                hidVanillaUi = true;

                contourMap = VanillaMapUiCapture.ResolveContourMap(mapScreen);
                if (contourMap != null)
                {
                    restoreContour = true;
                    contourWasActive = contourMap.activeSelf;
                    contourPosition = contourMap.transform.position;
                    bool showOutsideMap = !player.isInsideFactory;
                    contourMap.SetActive(showOutsideMap);
                    if (showOutsideMap)
                    {
                        Vector3 pos = contourMap.transform.position;
                        contourMap.transform.position = new Vector3(pos.x, focus.y - 1.5f, pos.z);
                    }
                }

                _minimapCamera.Render();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"[Command Net] Minimap render skipped: {ex.Message}");
                return false;
            }
            finally
            {
                if (restoreContour && contourMap != null)
                {
                    contourMap.SetActive(contourWasActive);
                    contourMap.transform.position = contourPosition;
                }
                if (hidVanillaUi)
                    VanillaMapUiCapture.RestoreVanillaMapUi(mapScreen, vanillaUi);
            }

            return true;
        }

        private static void EnsureMinimapTexture()
        {
            if (_minimapTexture != null && _minimapTexture.IsCreated())
            {
                if (_radarImage != null && _radarImage.texture != _minimapTexture)
                    _radarImage.texture = _minimapTexture;
                return;
            }

            if (_minimapTexture != null)
                _minimapTexture.Release();

            _minimapTexture = new RenderTexture(MINIMAP_TEXTURE_SIZE, MINIMAP_TEXTURE_SIZE, 16, RenderTextureFormat.ARGB32)
            {
                name = "Y4NGZ_CommandNetMinimapTexture",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                autoGenerateMips = false
            };
            _minimapTexture.Create();

            if (_radarImage != null)
                _radarImage.texture = _minimapTexture;
        }

        private static void EnsureMinimapCamera(Camera sourceCamera)
        {
            if (sourceCamera == null)
                return;

            if (_minimapCamera == null)
            {
                GameObject cameraGo = new GameObject("Y4NGZ_CommandNetMinimapCamera")
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                _minimapCamera = cameraGo.AddComponent<Camera>();
            }

            if (_minimapSourceCamera != sourceCamera)
            {
                _minimapCamera.CopyFrom(sourceCamera);
                _minimapSourceCamera = sourceCamera;
            }

            _minimapCamera.enabled = false;
            _minimapCamera.targetTexture = _minimapTexture;
            _minimapCamera.rect = new Rect(0f, 0f, 1f, 1f);
            _minimapCamera.aspect = 1f;
        }

        private static void ConfigureMinimapCamera(
            PlayerControllerB player,
            ManualCameraRenderer mapScreen,
            Camera sourceCamera,
            float focusX,
            float focusY,
            float focusZ)
        {
            _minimapCamera.transform.SetPositionAndRotation(
                new Vector3(focusX, focusY + MINIMAP_CAMERA_HEIGHT, focusZ),
                sourceCamera.transform.rotation);

            _minimapCamera.cullingMask = sourceCamera.cullingMask;
            _minimapCamera.clearFlags = sourceCamera.clearFlags;
            _minimapCamera.backgroundColor = sourceCamera.backgroundColor;
            _minimapCamera.orthographic = sourceCamera.orthographic;
            _minimapCamera.orthographicSize = sourceCamera.orthographicSize;
            _minimapCamera.fieldOfView = sourceCamera.fieldOfView;

            if (player.isInHangarShipRoom)
            {
                _minimapCamera.nearClipPlane = -0.96f;
                _minimapCamera.farClipPlane = 7.52f;
            }
            else if (!player.isInsideFactory)
            {
                float near = mapScreen != null ? mapScreen.cameraNearPlane : sourceCamera.nearClipPlane;
                float far = mapScreen != null ? mapScreen.cameraFarPlane : sourceCamera.farClipPlane;
                _minimapCamera.nearClipPlane = near - 18f;
                _minimapCamera.farClipPlane = far + 18f;
            }
            else
            {
                _minimapCamera.nearClipPlane = mapScreen != null ? mapScreen.cameraNearPlane : sourceCamera.nearClipPlane;
                _minimapCamera.farClipPlane = mapScreen != null ? mapScreen.cameraFarPlane : sourceCamera.farClipPlane;
            }
        }

        private static void RefreshMinimapStyle()
        {
            _minimapLook = CommandNetMinimapLook.Stock(
                UiTheme.Accent.ToRgba(), UiTheme.Panel.ToRgba(), UiTheme.White.ToRgba());
            Color border = _minimapLook.Border.ToColor();
            const float thickness = MINIMAP_BORDER_THICKNESS;
            for (int i = 0; i < MinimapAccentImages.Count; i++)
            {
                Image image = MinimapAccentImages[i];
                if (image == null)
                    continue;

                image.enabled = true;
                image.color = border;
                RectTransform rt = image.rectTransform;
                if (rt.anchorMin.x != rt.anchorMax.x)
                {
                    bool top = rt.anchorMin.y > 0f;
                    rt.offsetMin = new Vector2(0f, top ? -thickness : 0f);
                    rt.offsetMax = new Vector2(0f, top ? 0f : thickness);
                }
                else
                {
                    bool right = rt.anchorMin.x > 0f;
                    rt.offsetMin = new Vector2(right ? -thickness : 0f, 0f);
                    rt.offsetMax = new Vector2(right ? 0f : thickness, 0f);
                }
            }

            for (int i = 0; i < MinimapCornerTickImages.Count; i++)
            {
                Image image = MinimapCornerTickImages[i];
                if (image == null)
                    continue;

                image.enabled = false;
                image.color = border;
                image.rectTransform.sizeDelta = i % 2 == 0
                    ? new Vector2(MINIMAP_CORNER_ARM_LENGTH, thickness)
                    : new Vector2(thickness, MINIMAP_CORNER_ARM_LENGTH);
            }

            Color grid = _minimapLook.Grid.ToColor();
            for (int i = 0; i < MinimapGridImages.Count; i++)
            {
                if (MinimapGridImages[i] != null)
                    MinimapGridImages[i].color = grid;
            }

            if (_minimapPanel != null)
                _minimapPanel.color = _minimapLook.Panel.ToColor();
            if (_radarImage != null)
                _radarImage.color = _minimapLook.Radar.ToColor();

            Color scanline = _minimapLook.Scanline.ToColor();
            for (int i = 0; i < MinimapScanlineImages.Count; i++)
            {
                Image image = MinimapScanlineImages[i];
                if (image == null)
                    continue;

                image.enabled = true;
                image.color = scanline;
            }

            if (_minimapVignette != null)
                _minimapVignette.enabled = true;
            if (_bootLine != null && !_minimapBootActive)
                _bootLine.color = _minimapLook.BootLine.ToColor();

            // After the stock writes, so the theme re-reads them as the new stock values.
            MinimapSlot.Refresh();
        }

        private static void UpdateMinimapMarkers(PlayerControllerB player)
        {
            if (_tacticalMarkerLayer == null || _markerLayer == null || _minimapCamera == null || player == null)
                return;

            int tacticalUsed = 0;
            if (OptionalPluginCapabilities.LethalCctv)
            {
                try
                {
                    AddCameraMarkers(ref tacticalUsed);
                }
                catch (Exception ex)
                {
                    if (!_cameraMarkerFailureLogged)
                    {
                        _cameraMarkerFailureLogged = true;
                        Plugin.Log?.LogWarning($"[Command Net] CCTV marker integration unavailable: {ex.Message}");
                    }
                }
            }

            AddObjectiveMarkers(ref tacticalUsed);
            AddEnemyMarkers(ref tacticalUsed, player);
            for (int i = tacticalUsed; i < MinimapTacticalDots.Count; i++)
            {
                MinimapTacticalDot dot = MinimapTacticalDots[i];
                if (dot?.Rect != null)
                    dot.Rect.gameObject.SetActive(false);
            }

            int used = 0;
            Color accent = GetMinimapAccentColor(0.92f);
            AddMinimapMarker(ref used, player.transform.position, accent, 7f, player.transform.eulerAngles.y, CommandNetMinimapMarkerKind.Self);

            StartOfRound round = StartOfRound.Instance;
            if (round != null && round.allPlayerScripts != null)
            {
                for (int i = 0; i < round.allPlayerScripts.Length; i++)
                {
                    PlayerControllerB teammate = round.allPlayerScripts[i];
                    if (teammate == null
                        || teammate == player
                        || teammate.isPlayerDead
                        || !teammate.isPlayerControlled
                        || teammate.isInsideFactory != player.isInsideFactory)
                    {
                        continue;
                    }

                    AddMinimapMarker(
                        ref used,
                        teammate.transform.position,
                        new Color(0.96f, 0.86f, 0.62f, 0.92f),
                        5.5f,
                        float.NaN,
                        CommandNetMinimapMarkerKind.Teammate);
                }
            }

            AddEntranceMarkers(ref used, player.isInsideFactory, accent.r, accent.g, accent.b);

            if (!player.isInsideFactory && round != null && round.elevatorTransform != null)
            {
                AddMinimapMarker(
                    ref used,
                    round.elevatorTransform.position,
                    new Color(0.62f, 0.88f, 1f, 0.78f),
                    6f,
                    float.NaN,
                    CommandNetMinimapMarkerKind.Ship);
            }

            for (int i = used; i < MinimapMarkers.Count; i++)
            {
                if (MinimapMarkers[i] != null)
                    MinimapMarkers[i].gameObject.SetActive(false);
            }
        }

        // F-FOREMAN-B-6: reused buffers. These used to allocate a fresh List on every refresh.
        private static readonly List<Transform> CameraMarkerBuffer = new List<Transform>();
        private static readonly List<Vector3> ObjectiveMarkerBuffer = new List<Vector3>();

        private static void AddCameraMarkers(ref int used)
        {
            List<Transform> cameras = CameraMarkerBuffer;
            cameras.Clear();
            OptionalCctvBridge.CollectCameraTransforms(cameras);

            Color color = _minimapLook.CameraMarker.ToColor();
            for (int i = 0; i < cameras.Count; i++)
            {
                Transform camera = cameras[i];
                if (camera == null)
                    continue;

                AddMinimapTacticalDot(ref used, camera.position, color, CommandNetMinimapMarkerKind.Camera);
            }
        }

        private static void AddObjectiveMarkers(ref int used)
        {
            List<Vector3> objectives = ObjectiveMarkerBuffer;
            objectives.Clear();
            OptionalCctvBridge.CollectActiveObjectivePositions(objectives);

            Color color = UiTheme.Warning;
            color.a = 0.98f;
            for (int i = 0; i < objectives.Count; i++)
            {
                AddMinimapTacticalDot(ref used, objectives[i], color, CommandNetMinimapMarkerKind.Objective);
            }
        }

        private static void AddEnemyMarkers(ref int used, PlayerControllerB player)
        {
            List<EnemyAI> enemies = RoundManager.Instance != null
                ? RoundManager.Instance.SpawnedEnemies
                : null;
            if (enemies == null || player == null)
                return;

            bool playerIsOutside = !player.isInsideFactory;
            Color color = UiTheme.Danger;
            color.a = 0.98f;
            // F-FOREMAN-B-17 / F-FOREMAN-B-12: the declared 80 m range is now the enemy-marker
            // limit. Frustum culling alone made the widget perfect ESP over a large fraction of
            // the interior, which is a lot for one level of a tier-2 upgrade.
            Vector3 origin = player.transform.position;
            float rangeSqr = CommandNetUpgrade.MINIMAP_RANGE_METERS * CommandNetUpgrade.MINIMAP_RANGE_METERS;
            for (int i = 0; i < enemies.Count; i++)
            {
                EnemyAI enemy = enemies[i];
                if (enemy == null || enemy.isEnemyDead || enemy.isOutside != playerIsOutside)
                    continue;
                if ((enemy.transform.position - origin).sqrMagnitude > rangeSqr)
                    continue;

                AddMinimapTacticalDot(ref used, enemy.transform.position, color, CommandNetMinimapMarkerKind.Enemy);
            }
        }

        private static void AddEntranceMarkers(ref int used, bool playerIsInside, float accentR, float accentG, float accentB)
        {
            EntranceTeleport[] entrances = RoundEntrances.Get();
            bool wantEntranceToBuilding = !playerIsInside;
            for (int i = 0; i < entrances.Length; i++)
            {
                EntranceTeleport entrance = entrances[i];
                if (entrance == null || entrance.isEntranceToBuilding != wantEntranceToBuilding)
                    continue;

                bool mainEntrance = entrance.entranceId == 0;
                Color color = mainEntrance
                    ? new Color(accentR, accentG, accentB, 0.86f)
                    : new Color(1f, 0.68f, 0.34f, 0.78f);
                AddMinimapMarker(
                    ref used,
                    ResolveEntrancePosition(entrance),
                    color,
                    mainEntrance ? 6f : 4.5f,
                    float.NaN,
                    mainEntrance ? CommandNetMinimapMarkerKind.EntranceMain : CommandNetMinimapMarkerKind.EntranceFire);
            }
        }

        private static Vector3 ResolveEntrancePosition(EntranceTeleport entrance)
        {
            if (entrance == null)
                return Vector3.zero;
            return entrance.entrancePoint != null ? entrance.entrancePoint.position : entrance.transform.position;
        }

        private static void AddMinimapMarker(ref int used, Vector3 worldPosition, Color color, float size, float headingDegrees, CommandNetMinimapMarkerKind kind)
        {
            if (!TryWorldToMinimapPosition(worldPosition + Vector3.up * 0.25f, out Vector2 anchoredPosition))
                return;

            Image marker = GetMinimapMarker(used, kind);
            used++;

            RectTransform rect = marker.GetComponent<RectTransform>();
            rect.anchoredPosition = anchoredPosition;
            rect.sizeDelta = new Vector2(size, size);
            rect.localEulerAngles = float.IsNaN(headingDegrees)
                ? new Vector3(0f, 0f, 45f)
                : new Vector3(0f, 0f, -headingDegrees);

            marker.color = color;
            marker.gameObject.SetActive(true);
        }

        private static void AddMinimapTacticalDot(ref int used, Vector3 worldPosition, Color color, CommandNetMinimapMarkerKind kind)
        {
            if (!TryWorldToMinimapPosition(worldPosition + Vector3.up * 0.25f, out Vector2 anchoredPosition))
                return;

            MinimapTacticalDot dot = GetMinimapTacticalDot(used, kind);
            used++;
            dot.Rect.anchoredPosition = anchoredPosition;
            dot.Rect.sizeDelta = new Vector2(MINIMAP_TACTICAL_DOT_SIZE, MINIMAP_TACTICAL_DOT_SIZE);
            dot.Rect.localEulerAngles = Vector3.zero;
            dot.Fill.color = color;
            dot.Rect.gameObject.SetActive(true);
        }

        private static bool TryWorldToMinimapPosition(Vector3 worldPosition, out Vector2 anchoredPosition)
        {
            anchoredPosition = Vector2.zero;
            if (_minimapCamera == null || _markerLayer == null)
                return false;

            Vector3 viewport = _minimapCamera.WorldToViewportPoint(worldPosition);
            float nearDepth = Mathf.Min(_minimapCamera.nearClipPlane, _minimapCamera.farClipPlane);
            float farDepth = Mathf.Max(_minimapCamera.nearClipPlane, _minimapCamera.farClipPlane);
            if (viewport.z < nearDepth
                || viewport.z > farDepth
                || viewport.x < 0f
                || viewport.x > 1f
                || viewport.y < 0f
                || viewport.y > 1f)
            {
                return false;
            }

            Rect rect = _markerLayer.rect;
            anchoredPosition = new Vector2(
                (viewport.x - 0.5f) * rect.width,
                (viewport.y - 0.5f) * rect.height);
            return true;
        }

        private static Image GetMinimapMarker(int index, CommandNetMinimapMarkerKind kind)
        {
            while (MinimapMarkers.Count <= index)
            {
                GameObject go = new GameObject(CommandNetMinimapMarkers.NameOf(kind));
                go.transform.SetParent(_markerLayer, worldPositionStays: false);
                RectTransform rt = go.AddComponent<RectTransform>();
                rt.anchorMin = new Vector2(0.5f, 0.5f);
                rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                Image img = go.AddComponent<Image>();
                img.sprite = TerminalUiKit.GetPixelSprite();
                img.raycastTarget = false;
                go.SetActive(false);
                MinimapMarkers.Add(img);
                MinimapMarkerKinds.Add(kind);
            }

            if (MinimapMarkerKinds[index] != kind)
            {
                MinimapMarkers[index].gameObject.name = CommandNetMinimapMarkers.NameOf(kind);
                MinimapMarkerKinds[index] = kind;
            }

            return MinimapMarkers[index];
        }

        private static MinimapTacticalDot GetMinimapTacticalDot(int index, CommandNetMinimapMarkerKind kind)
        {
            while (MinimapTacticalDots.Count <= index)
            {
                GameObject go = new GameObject(CommandNetMinimapMarkers.NameOf(kind));
                go.transform.SetParent(_tacticalMarkerLayer, worldPositionStays: false);
                RectTransform rt = go.AddComponent<RectTransform>();
                rt.anchorMin = new Vector2(0.5f, 0.5f);
                rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);

                Image halo = go.AddComponent<Image>();
                halo.sprite = GetCircleSprite();
                halo.color = new Color(0.01f, 0.015f, 0.02f, 0.94f);
                halo.raycastTarget = false;

                GameObject fillGo = new GameObject("Fill");
                fillGo.transform.SetParent(rt, worldPositionStays: false);
                RectTransform fillRect = fillGo.AddComponent<RectTransform>();
                fillRect.anchorMin = Vector2.zero;
                fillRect.anchorMax = Vector2.one;
                fillRect.offsetMin = new Vector2(MINIMAP_TACTICAL_DOT_INSET, MINIMAP_TACTICAL_DOT_INSET);
                fillRect.offsetMax = new Vector2(-MINIMAP_TACTICAL_DOT_INSET, -MINIMAP_TACTICAL_DOT_INSET);
                Image fill = fillGo.AddComponent<Image>();
                fill.sprite = GetCircleSprite();
                fill.raycastTarget = false;

                go.SetActive(false);
                MinimapTacticalDots.Add(new MinimapTacticalDot
                {
                    Rect = rt,
                    Fill = fill,
                    Kind = kind,
                });
            }

            MinimapTacticalDot pooled = MinimapTacticalDots[index];
            if (pooled.Kind != kind)
            {
                pooled.Rect.gameObject.name = CommandNetMinimapMarkers.NameOf(kind);
                pooled.Kind = kind;
            }

            return pooled;
        }

        private static void HideAllMinimapMarkers()
        {
            for (int i = 0; i < MinimapTacticalDots.Count; i++)
            {
                MinimapTacticalDot dot = MinimapTacticalDots[i];
                if (dot?.Rect != null)
                    dot.Rect.gameObject.SetActive(false);
            }

            for (int i = 0; i < MinimapMarkers.Count; i++)
            {
                if (MinimapMarkers[i] != null)
                    MinimapMarkers[i].gameObject.SetActive(false);
            }
        }

        private static void DestroyMinimap()
        {
            // The theme restores the stock view before the root goes.
            MinimapSlot.Unbind();
            RestoreChatLayout();

            if (_minimapRoot != null)
                UnityEngine.Object.Destroy(_minimapRoot);

            if (_minimapCamera != null)
                UnityEngine.Object.Destroy(_minimapCamera.gameObject);

            if (_minimapTexture != null)
            {
                _minimapTexture.Release();
                UnityEngine.Object.Destroy(_minimapTexture);
            }

            _minimapRoot = null;
            _minimapRect = null;
            _minimapCanvasGroup = null;
            _minimapPanel = null;
            _minimapVignette = null;
            _radarImage = null;
            _tacticalMarkerLayer = null;
            _markerLayer = null;
            _bootLine = null;
            _minimapCamera = null;
            _minimapSourceCamera = null;
            _minimapTexture = null;
            _minimapBootStartTime = 0f;
            _minimapBootActive = false;
            MinimapMarkers.Clear();
            MinimapMarkerKinds.Clear();
            MinimapTacticalDots.Clear();
            MinimapAccentImages.Clear();
            MinimapCornerTickImages.Clear();
            MinimapGridImages.Clear();
            MinimapScanlineImages.Clear();
        }

        private static Sprite GetCircleSprite()
        {
            if (_circleSprite != null)
                return _circleSprite;

            const int size = 32;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float nx = ((x + 0.5f) / size) * 2f - 1f;
                    float ny = ((y + 0.5f) / size) * 2f - 1f;
                    float distance = Mathf.Sqrt(nx * nx + ny * ny);
                    float alpha = 1f - Mathf.SmoothStep(0.78f, 1f, distance);
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
                }
            }

            tex.Apply(false, true);
            _circleSprite = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f));
            _circleSprite.hideFlags = HideFlags.HideAndDontSave;
            return _circleSprite;
        }

        private static Sprite GetVignetteSprite()
        {
            if (_vignetteSprite != null)
                return _vignetteSprite;

            const int size = 48;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float nx = ((x + 0.5f) / size) * 2f - 1f;
                    float ny = ((y + 0.5f) / size) * 2f - 1f;
                    float dist = Mathf.Sqrt(nx * nx + ny * ny);
                    float alpha = Mathf.SmoothStep(0f, 0.42f, Mathf.InverseLerp(0.62f, 1.25f, dist));
                    tex.SetPixel(x, y, new Color(0f, 0f, 0f, alpha));
                }
            }

            tex.Apply(false, true);
            _vignetteSprite = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f));
            _vignetteSprite.hideFlags = HideFlags.HideAndDontSave;
            return _vignetteSprite;
        }

        /// <summary>
        /// F-FOREMAN-B-14: a plain monotonic (clientId &lt;&lt; 32 | counter). The old id mixed the
        /// clock into the low bits, so two ids could collide and silently suppress a legitimate
        /// outline.
        /// </summary>
        private static long NextMessageId()
        {
            unchecked
            {
                ulong client = GameNetworkManager.Instance?.localPlayerController != null
                    ? GameNetworkManager.Instance.localPlayerController.actualClientId
                    : 0UL;
                _nextMessageCounter++;
                return (long)(((client & 0xFFFFFFFFUL) << 32) | _nextMessageCounter);
            }
        }

        /// <summary>
        /// The walkie speaking records, the click audio and the walkie poses belong to the lobby,
        /// and a held transmit key must be released before the next transmission.
        /// </summary>
        internal static void OnDisconnected()
        {
            Array.Clear(_virtualSpeaking, 0, _virtualSpeaking.Length);
            _virtualSpeakingCount = 0;
            _transmitKeyNeedsRelease = true;
            Array.Clear(_virtualWalkieAudio, 0, _virtualWalkieAudio.Length);
            SupervisorWalkiePose.Clear();
            _walkiePrefab = null;
            _walkiePrefabResolved = false;
        }

        internal static void RegisterNetworkMessages(NetworkManager network)
        {
            CustomMessagingManager messages = network.CustomMessagingManager;
            messages.RegisterNamedMessageHandler(MSG_WALKIE, OnReceiveWalkie);
            messages.RegisterNamedMessageHandler(MSG_DAMAGE_OUTLINE, OnReceiveDamageNotice);
        }

#pragma warning disable Harmony003
        private static void SendWalkieMessage(int playerId, bool speaking)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsClient || network.CustomMessagingManager == null)
                return;
            // F-FOREMAN-B-14: no round, nobody to tell.
            if (StartOfRound.Instance == null)
                return;

            if (network.IsServer)
                SendWalkieMessage(playerId, speaking, null);
            else
                SendWalkieMessage(playerId, speaking, NetworkManager.ServerClientId);
        }

        private static void SendWalkieMessage(int playerId, bool speaking, ulong? clientId)
        {
            if (NetworkManager.Singleton == null || NetworkManager.Singleton.CustomMessagingManager == null)
                return;

            FastBufferWriter writer = new FastBufferWriter(sizeof(int) + sizeof(bool), Allocator.Temp);
            try
            {
                writer.WriteValueSafe(playerId);
                writer.WriteValueSafe(speaking);
                if (clientId.HasValue)
                {
                    NetworkManager.Singleton.CustomMessagingManager.SendNamedMessage(
                        MSG_WALKIE,
                        clientId.Value,
                        writer,
                        NetworkDelivery.ReliableSequenced);
                }
                else
                {
                    NetworkManager.Singleton.CustomMessagingManager.SendNamedMessageToAll(
                        MSG_WALKIE,
                        writer,
                        NetworkDelivery.ReliableSequenced);
                }
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void OnReceiveWalkie(ulong senderClientId, FastBufferReader reader)
        {
            int playerId;
            bool speaking;
            try
            {
                reader.ReadValueSafe(out playerId);
                reader.ReadValueSafe(out speaking);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"CommandNetPatch: malformed walkie message: {ex.Message}");
                return;
            }

            NetworkManager network = NetworkManager.Singleton;
            StartOfRound round = StartOfRound.Instance;
            if (network == null || round == null || round.allPlayerScripts == null)
                return;

            PlayerControllerB player = playerId >= 0 && playerId < round.allPlayerScripts.Length
                ? round.allPlayerScripts[playerId]
                : null;

            if (network.IsServer)
            {
                bool exists = player != null;
                WalkieHostDecision decision = CommandNetWalkieRules.EvaluateHost(
                    senderClientId,
                    network.LocalClientId,
                    exists,
                    exists ? player.actualClientId : 0UL,
                    exists && player.isPlayerControlled,
                    exists && player.isPlayerDead,
                    exists ? UpgradeTierSync.GetTier(player.actualClientId, CommandNetUpgrade.UPGRADE_ID) : 0,
                    speaking);
                if (decision == WalkieHostDecision.OwnBroadcast)
                    return;
                if (decision != WalkieHostDecision.Accept)
                {
                    Plugin.Log?.LogDebug(
                        $"[Command Net] walkie message dropped: {decision} slot={playerId} sender={senderClientId} speaking={speaking}");
                    return;
                }

                SetVirtualSpeaking(player, speaking, true, "host accepted");
                SendWalkieMessage(playerId, speaking, null);
                return;
            }

            PlayerControllerB local = GameNetworkManager.Instance != null ? GameNetworkManager.Instance.localPlayerController : null;
            if (!CommandNetWalkieRules.ClientAccepts(
                    senderClientId, NetworkManager.ServerClientId, playerId, local != null ? (int)local.playerClientId : -1))
            {
                if (senderClientId != NetworkManager.ServerClientId)
                    Plugin.Log?.LogDebug(
                        $"[Command Net] walkie message dropped: sender={senderClientId} is not the host, slot={playerId}");
                return;
            }

            if (player != null)
                SetVirtualSpeaking(player, speaking, true, "host relay");
        }

        private static void SendDamageNotice(long messageId, int playerId)
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsClient || network.CustomMessagingManager == null)
                return;
            // F-FOREMAN-B-14: no round, nobody to tell.
            if (StartOfRound.Instance == null)
                return;

            if (network.IsServer)
                SendDamageNotice(messageId, playerId, null);
            else
                SendDamageNotice(messageId, playerId, NetworkManager.ServerClientId);
        }

        private static void SendDamageNotice(long messageId, int playerId, ulong? clientId)
        {
            if (NetworkManager.Singleton == null || NetworkManager.Singleton.CustomMessagingManager == null)
                return;

            FastBufferWriter writer = new FastBufferWriter(sizeof(long) + sizeof(int), Allocator.Temp);
            try
            {
                writer.WriteValueSafe(messageId);
                writer.WriteValueSafe(playerId);
                if (clientId.HasValue)
                {
                    NetworkManager.Singleton.CustomMessagingManager.SendNamedMessage(
                        MSG_DAMAGE_OUTLINE,
                        clientId.Value,
                        writer,
                        NetworkDelivery.ReliableSequenced);
                }
                else
                {
                    NetworkManager.Singleton.CustomMessagingManager.SendNamedMessageToAll(
                        MSG_DAMAGE_OUTLINE,
                        writer,
                        NetworkDelivery.ReliableSequenced);
                }
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void OnReceiveDamageNotice(ulong senderClientId, FastBufferReader reader)
        {
            try
            {
                long messageId;
                int playerId;
                reader.ReadValueSafe(out messageId);
                reader.ReadValueSafe(out playerId);
                HandleDamageNotice(messageId, playerId);

                NetworkManager network = NetworkManager.Singleton;
                if (network != null
                    && network.IsServer
                    && senderClientId != network.LocalClientId)
                {
                    SendDamageNotice(messageId, playerId, null);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"CommandNetPatch: malformed damage notice: {ex.Message}");
            }
        }
#pragma warning restore Harmony003
    }
}
