using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;
using Y4NGZUpgrades.Patches;

namespace Y4NGZUpgrades.Interactive.Patches
{
    /// <summary>
    /// Drives <see cref="HeldItemStowService"/> from vanilla state: any special interaction
    /// (ladder, CCTV station, mainframe, terminal-style props) puts a mod weapon or a two-handed
    /// item away for its duration, emotes hide all held item meshes across local and remote views,
    /// and death / drop / round-end tear the bookkeeping down.
    /// </summary>
    [HarmonyPatch]
    internal static class HeldItemStowPatches
    {
        private const string SpecialInteractReason = "special-interact";

        private sealed class EmoteItemState
        {
            public bool WasPerformingEmote;
            public GrabbableObject HiddenItem;
            public bool ReparentedForDebugThirdPerson;
        }

        // Per-instance so a remote player's ladder climb is detected on that player, not on
        // whichever controller happened to Update first.
        private static readonly Dictionary<PlayerControllerB, bool> SpecialInteractState =
            new Dictionary<PlayerControllerB, bool>();

        private static readonly Dictionary<PlayerControllerB, EmoteItemState> EmoteStates =
            new Dictionary<PlayerControllerB, EmoteItemState>();
        private static readonly List<PlayerControllerB> EmoteScratchPlayers =
            new List<PlayerControllerB>();
        private static bool _onBeforeRenderHooked;

        [HarmonyPatch(typeof(PlayerControllerB), "Update")]
        [HarmonyPostfix]
        private static void PostPlayerUpdate(PlayerControllerB __instance)
        {
            if (__instance == null)
                return;

            bool inSpecial = __instance.inSpecialInteractAnimation || __instance.isClimbingLadder;
            SpecialInteractState.TryGetValue(__instance, out bool wasInSpecial);
            if (inSpecial != wasInSpecial)
            {
                SpecialInteractState[__instance] = inSpecial;
                if (inSpecial)
                {
                    // Not forced: a one-handed vanilla item on a ladder keeps vanilla behavior.
                    HeldItemStowService.Begin(__instance, SpecialInteractReason);
                }
                else
                {
                    HeldItemStowService.End(__instance, SpecialInteractReason);
                }
            }

            TickPlayerEmoteItemVisibility(__instance);

            // Tick() deliberately does NOT run here any more (#211): the local player's Update is
            // the first thing to stop when a stow strands on player teardown, so the janitor runs
            // on Y4NGZPersistentRunner instead.
        }

        internal static void TickLateEmoteItemVisibility()
        {
            if (EmoteStates.Count == 0)
                return;

            EmoteScratchPlayers.Clear();
            foreach (PlayerControllerB player in EmoteStates.Keys)
                EmoteScratchPlayers.Add(player);

            for (int i = 0; i < EmoteScratchPlayers.Count; i++)
            {
                PlayerControllerB player = EmoteScratchPlayers[i];
                if (player == null || player.gameObject == null)
                {
                    EmoteStates.Remove(player);
                    continue;
                }

                TickPlayerEmoteItemVisibility(player);
            }
            EmoteScratchPlayers.Clear();
        }

        private static void EnsureEmoteRenderHooks()
        {
            Y4NGZPersistentRunner.Ensure();
            if (_onBeforeRenderHooked)
                return;

            _onBeforeRenderHooked = true;
            Application.onBeforeRender += TickLateEmoteItemVisibility;
        }

        private static void TickPlayerEmoteItemVisibility(PlayerControllerB player)
        {
            bool emoting = !player.isPlayerDead && player.isPlayerControlled && player.performingEmote;
            EmoteStates.TryGetValue(player, out EmoteItemState state);

            if (emoting)
            {
                if (state == null)
                {
                    state = new EmoteItemState();
                    EmoteStates[player] = state;
                }
                state.WasPerformingEmote = true;
                EnsureEmoteRenderHooks();

                GrabbableObject held = player.currentlyHeldObjectServer;
                if (state.HiddenItem != null && state.HiddenItem != held)
                {
                    // If the item was dropped to the world mid-emote, make sure its meshes come back.
                    if (!state.HiddenItem.isPocketed && state.HiddenItem.playerHeldBy != player)
                        SafeEnableItemMeshes(state.HiddenItem, true);
                    state.HiddenItem = null;
                }

                if (held != null)
                {
                    state.HiddenItem = held;
                    SafeEnableItemMeshes(held, false);
                }
                return;
            }

            if (state == null)
                return;

            if (state.WasPerformingEmote)
            {
                state.WasPerformingEmote = false;
                ClearResidualEmoteNumber(player);

                GrabbableObject held = player.currentlyHeldObjectServer;
                if (state.HiddenItem != null && state.HiddenItem != held)
                {
                    if (!state.HiddenItem.isPocketed && state.HiddenItem.playerHeldBy != player)
                        SafeEnableItemMeshes(state.HiddenItem, true);
                    state.HiddenItem = null;
                }

                if (held != null && !held.isPocketed && !player.isPlayerDead)
                {
                    bool isLocal = IsLocalPlayer(player);
                    bool debugTp = LedgeMantlePatch.IsDebugThirdPersonCamActive();
                    if ((!isLocal || debugTp) &&
                        player.serverItemHolder != null &&
                        held.parentObject == player.localItemHolder)
                    {
                        held.parentObject = player.serverItemHolder;
                        state.ReparentedForDebugThirdPerson = isLocal && debugTp;
                    }

                    if (!ArmoryBridge.ShouldSuppressHeldItemWorldMesh(player, held))
                    {
                        SafeEnableItemMeshes(held, true);
                    }
                }
            }

            if (state.ReparentedForDebugThirdPerson)
            {
                GrabbableObject held = player.currentlyHeldObjectServer;
                if (player.isPlayerDead || held == null || held.isPocketed || !IsLocalPlayer(player))
                {
                    EmoteStates.Remove(player);
                }
                else if (!LedgeMantlePatch.IsDebugThirdPersonCamActive())
                {
                    if (player.localItemHolder != null && held.parentObject == player.serverItemHolder)
                        held.parentObject = player.localItemHolder;
                    EmoteStates.Remove(player);
                }
                return;
            }

            EmoteStates.Remove(player);
        }

        private static bool IsLocalPlayer(PlayerControllerB player)
        {
            if (player == null)
                return false;

            PlayerControllerB local =
                GameNetworkManager.Instance?.localPlayerController ??
                StartOfRound.Instance?.localPlayerController;
            return player == local;
        }

        private static void ClearResidualEmoteNumber(PlayerControllerB player)
        {
            Animator body = player != null ? player.playerBodyAnimator : null;
            if (body == null)
                return;

            try
            {
                if (body.GetInteger("emoteNumber") != 0)
                    body.SetInteger("emoteNumber", 0);
            }
            catch
            {
            }
        }

        private static void SafeEnableItemMeshes(GrabbableObject item, bool enable)
        {
            if (item == null)
                return;

            try
            {
                item.EnableItemMeshes(enable);
            }
            catch
            {
            }
        }

        [HarmonyPatch(typeof(PlayerControllerB), "KillPlayer")]
        [HarmonyPrefix]
        private static void PreKillPlayer(PlayerControllerB __instance, bool __runOriginal)
        {
            if (!__runOriginal) return;
            // No restore: the item stays in ItemSlots so the vanilla death drop still finds it.
            HeldItemStowService.Clear(__instance);
            if (__instance != null)
            {
                SpecialInteractState.Remove(__instance);
                EmoteStates.Remove(__instance);
            }
        }

        [HarmonyPatch(typeof(PlayerControllerB), "DropAllHeldItems")]
        [HarmonyPrefix]
        private static void PreDropAllHeldItems(PlayerControllerB __instance)
        {
            HeldItemStowService.Clear(__instance);
            if (__instance != null && EmoteStates.TryGetValue(__instance, out EmoteItemState state))
            {
                if (state.HiddenItem != null)
                    SafeEnableItemMeshes(state.HiddenItem, true);
                EmoteStates.Remove(__instance);
            }
        }

        internal static void OnEndOfGame()
        {
            HeldItemStowService.AbortAll("round-end");
            SpecialInteractState.Clear();
            ResetEmoteTracking();
        }

        internal static void OnDisconnected()
        {
            HeldItemStowService.AbortAll("disconnect");
            SpecialInteractState.Clear();
            ResetEmoteTracking();
        }

        private static void ResetEmoteTracking()
        {
            if (_onBeforeRenderHooked)
            {
                Application.onBeforeRender -= TickLateEmoteItemVisibility;
                _onBeforeRenderHooked = false;
            }
            EmoteStates.Clear();
            EmoteScratchPlayers.Clear();
        }
    }
}
