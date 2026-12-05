using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using UnityEngine;
using Y4NGZUpgrades.Effects;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    internal static partial class FieldTabletScreenRuntime
    {
        private static FieldTabletCrewMember[] _crewMembers = Array.Empty<FieldTabletCrewMember>();
        private static readonly List<FieldTabletCrewRowSpec> CrewRows = new List<FieldTabletCrewRowSpec>();
        private static PlayerControllerB _locateTarget;
        private static GameObject _locateRoot;
        private static int _locateSlot = -1;
        private static ulong _locateClientId;
        private static float _locateExpiresAt;

        private static void RefreshCrewRows(PlayerControllerB localPlayer)
        {
            PlayerControllerB[] players = StartOfRound.Instance?.allPlayerScripts;
            int slots = players?.Length ?? 0;
            if (_crewMembers.Length < slots)
                Array.Resize(ref _crewMembers, slots);
            int count = 0;
            for (int slot = 0; slot < slots; slot++)
            {
                PlayerControllerB player = players[slot];
                if (player == null || (!player.isPlayerControlled && !player.isPlayerDead))
                    continue;
                _crewMembers[count++] = new FieldTabletCrewMember
                {
                    Slot = slot,
                    Name = player.playerUsername,
                    IsLocal = player == localPlayer,
                    Dead = player.isPlayerDead,
                    Inside = player.isInsideFactory,
                    Health = player.health
                };
            }
            FieldTabletCrewPlan.Build(_crewMembers, count, CrewRows);
        }

        private static void LocateSelectedCrew(PlayerControllerB localPlayer, Action fireTabletActionGesture)
        {
            if (_mainframeSelection >= CrewRows.Count)
                return;
            FieldTabletCrewRowSpec row = CrewRows[_mainframeSelection];
            if (!row.CanLocate)
                return;
            PlayerControllerB[] players = StartOfRound.Instance?.allPlayerScripts;
            if (players == null || row.Slot < 0 || row.Slot >= players.Length)
                return;
            PlayerControllerB target = players[row.Slot];
            if (target == null || target == localPlayer || target.isPlayerDead || !target.isPlayerControlled)
                return;

            // ForemanPingPatch's player marks use this root, not the body mesh or its parent.
            GameObject root = target.gameObject;
            if (_locateSlot != row.Slot || _locateTarget != target || _locateRoot != root || _locateClientId != target.actualClientId)
                ClearLocate();
            _locateTarget = target;
            _locateRoot = root;
            _locateSlot = row.Slot;
            _locateClientId = target.actualClientId;
            _locateExpiresAt = Time.time + PingUpgrade.MARK_DURATION;
            // Show overwrites this source's expiry, so repeating LOCATE restarts the full duration.
            OutlineEffectBridge.Show(root, UpgradeOutlineChannel.Friendly, PingUpgrade.MARK_DURATION, UpgradeOutlineSource.Locate);
            FieldTabletAudio.PlaySelect();
            fireTabletActionGesture?.Invoke();
        }

        // Called by the existing per-frame background hook even with the tablet stowed.
        private static void TickLocate(PlayerControllerB localPlayer)
        {
            if (_locateSlot < 0)
                return;
            PlayerControllerB[] players = StartOfRound.Instance?.allPlayerScripts;
            // The holder's own death ends LOCATE; an ordinary stow does not.
            if (localPlayer == null || localPlayer.isPlayerDead || !localPlayer.isPlayerControlled
                || _locateTarget == null || _locateRoot == null
                || _locateTarget.isPlayerDead || !_locateTarget.isPlayerControlled
                || players == null || _locateSlot >= players.Length || players[_locateSlot] != _locateTarget
                || _locateTarget.actualClientId != _locateClientId
                || Time.time >= _locateExpiresAt)
                ClearLocate();
        }

        private static void ClearLocate()
        {
            if (_locateRoot != null)
                OutlineEffectBridge.Clear(_locateRoot, UpgradeOutlineSource.Locate);
            _locateTarget = null;
            _locateRoot = null;
            _locateSlot = -1;
            _locateClientId = 0;
            _locateExpiresAt = 0f;
        }
    }
}
