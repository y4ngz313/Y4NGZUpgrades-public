using System;
using System.Collections;
using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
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
        private static void EnsureDroneVisualAt(Vector3 groundPosition)
        {
            // An existing visual is moved here only for a spawn-time placement or a write the caller classified as within VisibleStepMaxMeters.
            if (_droneVisual != null)
            {
                _droneVisual.SetActive(true);
                _droneVisual.transform.position = ToFlightPosition(groundPosition);
                _droneGroundPosition = groundPosition;
                CourierDroneRuntimeAssets.EnsureDroneAudio(_droneVisual);
                CourierDroneRuntimeAssets.EnsureDroneHitbox(_droneVisual);
                ResetApiHitboxCache();
                UpdateCarriedItemTransforms();
                return;
            }

            _droneVisual = CourierDroneRuntimeAssets.InstantiateDroneVisual(ToFlightPosition(groundPosition), Quaternion.identity)
                ?? CreateFallbackDroneVisual(ToFlightPosition(groundPosition));
            ClearDroneRendererCache();
            _droneGroundPosition = groundPosition;
            CourierDroneRuntimeAssets.EnsureDroneAudio(_droneVisual);
            UpdateCarriedItemTransforms();
        }

        private static GameObject CreateFallbackDroneVisual(Vector3 position)
        {
            GameObject drone = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            drone.name = "Y4NGZ_CourierDrone_Placeholder";
            drone.transform.position = position;
            drone.transform.localScale = Vector3.one * 0.45f;
            Collider collider = drone.GetComponent<Collider>();
            if (collider != null) UnityEngine.Object.Destroy(collider);

            Renderer renderer = drone.GetComponent<Renderer>();
            if (renderer != null)
            {
                renderer.material = new Material(Shader.Find("Sprites/Default") ?? Shader.Find("Standard"));
                renderer.material.color = new Color(0.45f, 0.95f, 1f, 0.65f);
            }

            // #782: a separate child, so the deferred Destroy of the primitive's own collider above cannot take it.
            CourierDroneRuntimeAssets.EnsureDroneHitbox(drone);

            return drone;
        }

        /// <summary>
        /// #701 S9: each peer lights its own drone in the dark (inside the facility, an eclipse, or
        /// the evening on the HUD clock); visual only, never synced. Checked every
        /// AUTO_FLASHLIGHT_CHECK_SECONDS and applied on a change or a new visual. A new (or just
        /// landed) visual already has its light off, so it only needs the call when it is dark;
        /// an extra TurnOffFlashlight trigger there would sit in the animator.
        /// </summary>
        private static void UpdateAutoFlashlight()
        {
            GameObject visual = _droneVisual;
            if (visual == null)
            {
                _autoFlashlightVisual = null;
                return;
            }

            bool newVisual = !ReferenceEquals(visual, _autoFlashlightVisual);
            if (!newVisual && Time.time < _nextAutoFlashlightCheckAt)
                return;

            _nextAutoFlashlightCheckAt = Time.time + AUTO_FLASHLIGHT_CHECK_SECONDS;
            bool dark = IsDroneInDarkForFlashlight();
            if (!newVisual && dark == _autoFlashlightOn)
                return;

            _autoFlashlightVisual = visual;
            _autoFlashlightOn = dark;
            if (dark || !newVisual)
                CourierDroneRuntimeAssets.SetFlashlight(visual, dark);
        }

        private static bool IsDroneInDarkForFlashlight()
        {
            SelectableLevel level = StartOfRound.Instance != null ? StartOfRound.Instance.currentLevel : null;
            bool eclipsed = level != null && level.currentWeather == LevelWeatherType.Eclipsed;
            float normalizedTime = TimeOfDay.Instance != null ? TimeOfDay.Instance.normalizedTimeOfDay : 0f;
            return DroneRules.IsDark(_droneIsInside, eclipsed, normalizedTime);
        }

        /// <summary>The landing animation turns the light off; after a lift-off the next check re-applies it.</summary>
        private static void ForceAutoFlashlightRefresh()
        {
            _autoFlashlightVisual = null;
        }

        // #806 S8 A7, every peer: the point the drone last shot or burned at, faced until _combatFaceUntil.
        private static Vector3 _combatFacePoint;
        private static float _combatFaceUntil;
        // #806 S8 A7: the frame TryApplyCombatFacing last turned the root, and the frame the LateUpdate hold ran.
        private static int _combatFaceWriteFrame = -1;
        private static int _combatFaceHoldFrame = -1;

        /// <summary>
        /// #806 S8 A7, every peer: PlayDroneGunLocal and PlayDroneFlameLocal run off the host's shot on
        /// every peer, so each turns its drone toward the same point for DroneCombatRules.CombatFaceHoldSeconds.
        /// The rotation writers (FaceTravelDirection, EaseIdleYawTowardOwner) and, where none runs, the
        /// LateUpdate hold read it.
        /// </summary>
        private static void NoteCombatFacing(Vector3 point)
        {
            if (point == Vector3.zero)
                return;

            _combatFacePoint = point;
            _combatFaceUntil = Time.time + DroneCombatRules.CombatFaceHoldSeconds;
        }

        private static void ClearCombatFacing()
        {
            _combatFacePoint = Vector3.zero;
            _combatFaceUntil = 0f;
        }

        /// <summary>
        /// #806 S8 A7: the flat look direction to the combat face point while it holds, for the drone root
        /// only and never while piloted (the pilot's pose owns the yaw then).
        /// </summary>
        private static bool TryGetCombatFaceDirection(Transform transform, out Vector3 flatDirection)
        {
            flatDirection = Vector3.zero;
            if (_combatFaceUntil <= 0f || Time.time >= _combatFaceUntil || _mode == DroneMode.ManualControl)
                return false;
            if (_droneVisual == null || transform != _droneVisual.transform)
                return false;

            Vector3 toPoint = _combatFacePoint - transform.position;
            toPoint.y = 0f;
            if (toPoint.sqrMagnitude <= 0.0001f)
                return false;

            flatDirection = toPoint.normalized;
            return true;
        }

        /// <summary>
        /// #806 S8 A7: while the combat face point holds, turns the drone root flat (no tilt, no bank) toward it
        /// at VISUAL_TURN_SPEED and stamps the frame; false, with nothing written, otherwise.
        /// </summary>
        private static bool TryApplyCombatFacing(Transform transform)
        {
            if (!TryGetCombatFaceDirection(transform, out Vector3 combatDirection))
                return false;

            Quaternion faced = Quaternion.LookRotation(combatDirection, Vector3.up);
            transform.rotation = Quaternion.Slerp(transform.rotation, faced, Mathf.Clamp01(Time.deltaTime * VISUAL_TURN_SPEED));
            _combatFaceWriteFrame = Time.frameCount;
            return true;
        }

        /// <summary>
        /// #806 S8 A7, every peer, once per frame after the flight coroutines (they resume before
        /// LateUpdate): a drone no rotation writer turned this frame still turns to its combat face point.
        /// That is a drone parked at the ship, the SEND HOME landing and rescue materialize waits, and a
        /// late joiner holding a flight it joined during. A frame a writer already turned the root, and a
        /// piloted drone, are left alone, so the root has one writer per frame.
        /// </summary>
        [HarmonyPatch(typeof(PlayerControllerB), "LateUpdate")]
        [HarmonyPostfix]
        private static void PostPlayerLateUpdateCombatFacing()
        {
            int frame = Time.frameCount;
            if (_combatFaceHoldFrame == frame)
                return;

            _combatFaceHoldFrame = frame;
            if (_combatFaceUntil <= 0f || _combatFaceWriteFrame == frame || _droneVisual == null)
                return;

            try
            {
                if (TryApplyCombatFacing(_droneVisual.transform))
                    UpdateCarriedItemTransforms();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug($"Courier Drone combat facing hold skipped: {ex.Message}");
            }
        }

        private static void FaceTravelDirection(Transform transform, float deltaX, float deltaY, float deltaZ)
        {
            if (transform == null)
                return;
            // #806 S8 A7: while fighting, the root turns flat (no tilt, no bank) to the target, moving or not.
            if (TryApplyCombatFacing(transform))
                return;

            Vector3 delta = new Vector3(deltaX, deltaY, deltaZ);
            if (delta.sqrMagnitude <= 0.0001f)
                return;

            Vector3 flatDirection = new Vector3(delta.x, 0f, delta.z);
            if (flatDirection.sqrMagnitude <= 0.0001f)
            {
                // A (near) vertical step keeps the current yaw. The fallback is the FLATTENED forward (never the pitched
                // one), so the absolute pitch below is not stacked on the current pitch frame after frame.
                flatDirection = new Vector3(transform.forward.x, 0f, transform.forward.z);
                if (flatDirection.sqrMagnitude <= 0.0001f)
                    flatDirection = Quaternion.Euler(0f, transform.eulerAngles.y, 0f) * Vector3.forward;
            }

            flatDirection.Normalize();
            Vector3 currentFlatForward = new Vector3(transform.forward.x, 0f, transform.forward.z);
            if (currentFlatForward.sqrMagnitude <= 0.0001f)
                currentFlatForward = flatDirection;
            else
                currentFlatForward.Normalize();

            float signedTurn = Vector3.SignedAngle(currentFlatForward, flatDirection, Vector3.up);
            float bank = Mathf.Clamp(-signedTurn * 0.45f, -VISUAL_MAX_BANK, VISUAL_MAX_BANK);
            // Pitch follows the step's climb angle (the old Lerp on the already-normalised flat direction was always 10 degrees).
            float horizontalStep = Mathf.Sqrt(delta.x * delta.x + delta.z * delta.z);
            float pitch = DroneMovementRules.TravelPitchDegrees(horizontalStep, delta.y);
            Quaternion desired = Quaternion.LookRotation(flatDirection, Vector3.up) * Quaternion.Euler(pitch, 0f, bank);
            transform.rotation = Quaternion.Slerp(transform.rotation, desired, Mathf.Clamp01(Time.deltaTime * VISUAL_TURN_SPEED));
        }
    }
}
