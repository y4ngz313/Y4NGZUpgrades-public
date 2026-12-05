using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using GameNetcodeStuff;
using HarmonyLib;
using TMPro;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Y4NGZUpgrades.Effects;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    internal static partial class CourierDronePatch
    {
        private static void UpdatePointerTargeting(PlayerControllerB player)
        {
            if (!CanPointerCommandBeActive(player))
            {
                _pointerCachedTarget = default;
                _nextPointerResolveAt = 0f;
                HidePointer();
                return;
            }

            // #500 perf: the ray runs at most once per POINTER_RESOLVE_INTERVAL. A command press, or a
            // cached target destroyed since, forces a fresh resolve so a command acts on a current target.
            bool commandPressed = WasPointerCommandPressedThisFrame();
            float now = Time.unscaledTime;
            if (commandPressed || now >= _nextPointerResolveAt || (_pointerCachedTarget.IsValid && _pointerCachedTarget.Source == null))
            {
                _nextPointerResolveAt = now + POINTER_RESOLVE_INTERVAL;
                _pointerCachedTarget = FindPointerTarget(player);
            }

            PointerTarget target = _pointerCachedTarget;
            if (!target.IsValid)
            {
                HidePointer();
                return;
            }

            // #701 S9: DroneRules decides; only a sendable decision sends, refusals just show their tip.
            DroneRules.PointerDecision decision = ResolvePointerDecision(player, in target);
            if (decision.Tip == null)
            {
                HidePointer();
                return;
            }

            // #806: the bracket reticle owns the prompt: the key above it for a sendable order, the
            // action or refusal text below it. Vanilla's cursor tip and hand icon are left alone.
            string keyLine = BuildPointerKeyLine(in decision);
            string labelLine = DroneRules.PointerLabelLine(decision);
            Color color = decision.Send ? target.ReticleColor : PointerRefusedColor;
            FieldTabletScreenRuntime.SetDronePointerReticle(true, color, 0f, labelLine, keyLine);
            if (!decision.Send || !commandPressed || Time.time < _nextPointerCommandAt)
                return;

            _nextPointerCommandAt = Time.time + POINTER_COMMAND_COOLDOWN_SECONDS;
            FieldTabletScreenRuntime.SetDronePointerReticle(true, color, 0.18f, labelLine, keyLine);
            SendPointerCommand((int)player.playerClientId, CourierDroneUpgrade.GetTier(), decision.Command, target.TargetReference);
        }

        /// <summary>
        /// #701 S9: classifies again only when an input changed (kind, busy, rank, fit or teammate),
        /// so a steady aim reuses the decision and its tip string.
        /// </summary>
        private static DroneRules.PointerDecision ResolvePointerDecision(PlayerControllerB player, in PointerTarget target)
        {
            bool busy = IsDroneBusyForLocal(player);
            int tier = CourierDroneUpgrade.GetTier();
            if (_pointerDecisionValid
                && _pointerDecisionKind == target.Kind
                && _pointerDecisionBusy == busy
                && _pointerDecisionTier == tier
                && _pointerDecisionScrapFits == target.ScrapFits
                && ReferenceEquals(_pointerDecisionName, target.TeammateName))
                return _pointerDecision;

            _pointerDecisionValid = true;
            _pointerDecisionKind = target.Kind;
            _pointerDecisionBusy = busy;
            _pointerDecisionTier = tier;
            _pointerDecisionScrapFits = target.ScrapFits;
            _pointerDecisionName = target.TeammateName;
            _pointerDecision = DroneRules.ClassifyPointer(
                target.Kind, tier, busy, target.ScrapFits, CourierDroneUpgrade.MAX_CARGO_WEIGHT_LB, target.TeammateName);
            return _pointerDecision;
        }

        /// <summary>
        /// #806: the "[KEY]" line above the reticle for a sendable order, rebuilt only when the
        /// rebind-aware key label changes; null for a refusal.
        /// </summary>
        private static string BuildPointerKeyLine(in DroneRules.PointerDecision decision)
        {
            if (!decision.Send)
                return null;

            string key = GetPointerKeyLabel();
            if (_pointerKeyLine == null || !ReferenceEquals(_pointerKeyLineFromKey, key))
            {
                _pointerKeyLineFromKey = key;
                _pointerKeyLine = DroneRules.PointerKeyLine(decision, key);
            }

            return _pointerKeyLine;
        }

        /// <summary>
        /// F-DRONE-9: this runs every frame from the PlayerControllerB.Update postfix. The binding
        /// lookup (GetBindingDisplayString + Trim + ToUpperInvariant) allocates and the binding only
        /// changes when the player rebinds, so the label is refreshed on a slow timer and replaced only
        /// when its text changes.
        /// </summary>
        private static string GetPointerKeyLabel()
        {
            if (_pointerKeyLabel == null || Time.time >= _nextPointerLabelRefreshAt)
            {
                _nextPointerLabelRefreshAt = Time.time + POINTER_LABEL_REFRESH_SECONDS;
                string key = Gui.UpgradeInput.DisplayLabel(Gui.Plugin.Keybinds?.CourierDroneCommand, "MMB");
                if (!string.Equals(key, _pointerKeyLabel, StringComparison.Ordinal))
                    _pointerKeyLabel = key;
            }

            return _pointerKeyLabel;
        }

        private static void HidePointer()
        {
            FieldTabletScreenRuntime.SetDronePointerReticle(false, Color.clear);
        }

        private static bool CanPointerCommandBeActive(PlayerControllerB player)
        {
            // #701 S9: someone else's PILOT LINK still shows DRONE BUSY; the local pilot's own link
            // (_manualControlActive) owns the input instead.
            return CourierDroneUpgrade.IsUnlocked()
                && _droneVisual != null
                && !_droneDestroyedThisRound
                && _mode != DroneMode.NotSpawned
                && !_manualControlActive
                && CanUsePointer(player);
        }

        private static bool CanUsePointer(PlayerControllerB player)
        {
            return player != null
                && !player.isPlayerDead
                && !player.isTypingChat
                && !player.inTerminalMenu
                && (player.quickMenuManager == null || !player.quickMenuManager.isMenuOpen);
        }

        private static PointerTarget FindPointerTarget(PlayerControllerB player)
        {
            Camera camera = player != null ? player.gameplayCamera : null;
            if (camera == null)
                camera = Camera.main;
            if (camera == null)
                return default;

            Ray ray = new Ray(camera.transform.position, camera.transform.forward);
            int hitCount = Physics.RaycastNonAlloc(ray, PointerRaycastHits, POINTER_COMMAND_RANGE, GetPointerRaycastMask(), QueryTriggerInteraction.Collide);
            if (hitCount <= 0)
                return default;

            SortPointerHitsByDistance(hitCount);
            for (int i = 0; i < hitCount; i++)
            {
                Collider collider = PointerRaycastHits[i].collider;
                if (collider == null)
                    continue;

                // The local body (the player layer is in the mask for teammates) and the drone never count.
                Transform hitTransform = collider.transform;
                if (hitTransform != null && player != null && hitTransform.IsChildOf(player.transform))
                    continue;
                if (hitTransform != null && _droneVisual != null && hitTransform.IsChildOf(_droneVisual.transform))
                    continue;
                if (hitTransform != null && IsFieldTabletTransform(hitTransform))
                    continue;

                if (TryBuildPointerEnemyTarget(collider, out PointerTarget target))
                    return target;
                if (TryBuildPointerItemTarget(collider, out target))
                    return target;
                if (TryBuildPointerTeammateTarget(collider, player, out target))
                    return target;
                if (!collider.isTrigger)
                    break;
            }

            return default;
        }

        private static bool IsFieldTabletTransform(Transform hitTransform)
        {
            int id = hitTransform.GetInstanceID();
            if (!PointerTabletTransformCache.TryGetValue(id, out bool isTablet))
            {
                isTablet = hitTransform.name.IndexOf("FieldTablet", StringComparison.OrdinalIgnoreCase) >= 0;
                PointerTabletTransformCache[id] = isTablet;
            }

            return isTablet;
        }

        /// <summary>
        /// F-DRONE-9: insertion sort over the fixed hit buffer. RaycastNonAlloc does not sort, and
        /// Array.Sort with a lambda allocated a ComparisonComparer on every frame the pointer ran.
        /// </summary>
        private static void SortPointerHitsByDistance(int count)
        {
            for (int i = 1; i < count; i++)
            {
                RaycastHit current = PointerRaycastHits[i];
                int j = i - 1;
                while (j >= 0 && PointerRaycastHits[j].distance > current.distance)
                {
                    PointerRaycastHits[j + 1] = PointerRaycastHits[j];
                    j--;
                }

                PointerRaycastHits[j + 1] = current;
            }
        }

        private static int GetPointerRaycastMask()
        {
            // A destroyed StartOfRound reads as null, as the uncached check did.
            StartOfRound round = StartOfRound.Instance != null ? StartOfRound.Instance : null;
            if (_pointerRaycastMaskValid && ReferenceEquals(round, _pointerRaycastMaskRound))
                return _pointerRaycastMask;

            int mask = round != null
                ? round.collidersAndRoomMaskAndDefault
                : Physics.DefaultRaycastLayers;
            mask |= 1 << 6;
            mask |= 1 << 9;
            mask |= 1 << 19;
            mask |= 1 << 23;
            // #701 S9: teammates are pointer targets (GUARD <NAME>).
            mask |= round != null ? round.playersMask : 1 << 3;
            _pointerRaycastMask = mask;
            _pointerRaycastMaskRound = round;
            _pointerRaycastMaskValid = true;
            return mask;
        }

        private static bool TryBuildPointerEnemyTarget(Collider collider, out PointerTarget target)
        {
            target = default;
            EnemyAI enemy = ResolveEnemyFromCollider(collider);
            if (enemy == null || enemy.isEnemyDead || !EnemySharesDroneSpace(enemy))
                return false;

            NetworkObject networkObject = enemy.NetworkObject != null ? enemy.NetworkObject : enemy.GetComponentInParent<NetworkObject>();
            if (networkObject == null)
                return false;

            target = new PointerTarget
            {
                Kind = DroneRules.PointerTargetKind.Enemy,
                TargetReference = new NetworkObjectReference(networkObject),
                ReticleColor = PointerEnemyColor,
                Source = enemy
            };
            return true;
        }

        private static bool TryBuildPointerItemTarget(Collider collider, out PointerTarget target)
        {
            target = default;
            GrabbableObject item = collider.GetComponentInParent<GrabbableObject>();
            if (!IsPointerScrapCandidate(item))
                return false;

            NetworkObject networkObject = item.NetworkObject != null ? item.NetworkObject : item.GetComponentInParent<NetworkObject>();
            if (networkObject == null)
                return false;

            target = new PointerTarget
            {
                Kind = DroneRules.PointerTargetKind.Scrap,
                TargetReference = new NetworkObjectReference(networkObject),
                ReticleColor = PointerItemColor,
                Source = item,
                ScrapFits = !WouldExceedCargoWeight(item, GetCarriedCargoWeightPounds())
            };
            return true;
        }

        // #701 S9: another live, controlled player; the drone guards them on GUARD <NAME>.
        private static bool TryBuildPointerTeammateTarget(Collider collider, PlayerControllerB localPlayer, out PointerTarget target)
        {
            target = default;
            PlayerControllerB teammate = collider.GetComponentInParent<PlayerControllerB>();
            if (teammate == null || teammate == localPlayer || !IsLiveControlledPlayer(teammate))
                return false;

            NetworkObject networkObject = teammate.NetworkObject;
            if (networkObject == null)
                return false;

            target = new PointerTarget
            {
                Kind = DroneRules.PointerTargetKind.Teammate,
                TargetReference = new NetworkObjectReference(networkObject),
                ReticleColor = PointerTeammateColor,
                Source = teammate,
                TeammateName = teammate.playerUsername
            };
            return true;
        }

        private static EnemyAI ResolveEnemyFromCollider(Collider collider)
        {
            if (collider == null)
                return null;

            EnemyAICollisionDetect collisionDetect = collider.GetComponentInParent<EnemyAICollisionDetect>();
            if (collisionDetect != null && collisionDetect.mainScript != null)
                return collisionDetect.mainScript;

            return collider.GetComponentInParent<EnemyAI>();
        }

        private static bool WasPointerCommandPressedThisFrame()
        {
            return Gui.UpgradeInput.WasPressed(Gui.Plugin.Keybinds?.CourierDroneCommand);
        }
    }
}
