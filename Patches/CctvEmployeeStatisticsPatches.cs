using System;
using System.Reflection;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// Optional CCTV seams which only become active when the LethalCCTV assembly is present.
    /// Camera detection supplies an authoritative tracked player. Physical sabotage does not,
    /// so it is intentionally excluded from the personal alarm statistic.
    /// </summary>
    [HarmonyPatch]
    internal static class CctvEmployeeStatisticsAlarmPatch
    {
        private static MethodBase _refreshAlarmMethod;
        private static MethodInfo _findCameraState;
        private static FieldInfo _trackedPlayerField;
        private static PropertyInfo _timedAlarmActiveProperty;

        private struct AlarmAttempt
        {
            internal bool Valid;
            internal ulong ActorClientId;
            internal string CameraKey;
        }

        private static bool Prepare()
        {
            if (!OptionalPluginCapabilities.LethalCctv)
                return false;

            Type directorType = Type.GetType(
                "Y4NGZCompany.Facility.Security.CctvSecurityDirector, LethalCCTV",
                throwOnError: false);
            Type registryType = Type.GetType(
                "Y4NGZCompany.Facility.Security.CctvSecurityCameraRegistry, LethalCCTV",
                throwOnError: false);
            Type stateType = Type.GetType(
                "Y4NGZCompany.Facility.Security.CctvSecurityCameraState, LethalCCTV",
                throwOnError: false);
            _refreshAlarmMethod = directorType?.GetMethod(
                "RefreshAlarmTimer",
                BindingFlags.Static | BindingFlags.NonPublic,
                binder: null,
                types: new[] { typeof(Component), typeof(string) },
                modifiers: null);
            _findCameraState = registryType?.GetMethod(
                "Find",
                BindingFlags.Static | BindingFlags.Public,
                binder: null,
                types: new[] { typeof(Component) },
                modifiers: null);
            _trackedPlayerField = stateType?.GetField(
                "TrackedPlayer",
                BindingFlags.Instance | BindingFlags.Public);
            _timedAlarmActiveProperty = directorType?.GetProperty(
                "IsTimedAlarmActive",
                BindingFlags.Static | BindingFlags.Public);
            if (_refreshAlarmMethod != null
                && _findCameraState != null
                && _trackedPlayerField != null
                && _timedAlarmActiveProperty != null)
            {
                return true;
            }

            string missing = directorType == null ? "CctvSecurityDirector"
                : _refreshAlarmMethod == null ? "CctvSecurityDirector.RefreshAlarmTimer"
                : _timedAlarmActiveProperty == null ? "CctvSecurityDirector.IsTimedAlarmActive"
                : registryType == null ? "CctvSecurityCameraRegistry"
                : _findCameraState == null ? "CctvSecurityCameraRegistry.Find"
                : stateType == null ? "CctvSecurityCameraState"
                : "CctvSecurityCameraState.TrackedPlayer";
            ProgressionPatches.WarnOptionalMissing(
                "Progression",
                $"{missing} (patch {nameof(CctvEmployeeStatisticsAlarmPatch)})",
                OptionalPluginCapabilities.LethalCctvGuid,
                "LethalCCTV",
                "the personal alarm statistic is off");
            return false;
        }

        private static MethodBase TargetMethod()
        {
            return _refreshAlarmMethod;
        }

        [HarmonyPrefix]
        private static void Prefix(Component __0, string __1, out AlarmAttempt __state)
        {
            __state = default;
            if (!IsServer()
                || !string.Equals(__1, "SECURITY CAMERA", StringComparison.Ordinal)
                || IsTimedAlarmActive())
            {
                return;
            }

            try
            {
                object cameraState = _findCameraState.Invoke(null, new object[] { __0 });
                if (cameraState == null)
                    return;

                PlayerControllerB actor = _trackedPlayerField.GetValue(cameraState) as PlayerControllerB;
                if (actor == null)
                    return;

                __state = new AlarmAttempt
                {
                    Valid = true,
                    ActorClientId = actor.actualClientId,
                    CameraKey = "camera." + NetworkObjectKey.For(__0)
                };
            }
            catch (Exception ex)
            {
                // A provider update that changes this optional seam must not affect CCTV play.
                WarnFailed("CctvEmployeeStatisticsAlarmPatch prefix", ex);
            }
        }

        [HarmonyPostfix]
        private static void Postfix(AlarmAttempt __state)
        {
            if (__state.Valid && IsTimedAlarmActive())
                CctvEmployeeStatisticsNetwork.RecordHostConfirmedAlarm(
                    __state.ActorClientId,
                    __state.CameraKey);
        }

        private static bool IsServer()
        {
            return NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer;
        }

        private static bool IsTimedAlarmActive()
        {
            try
            {
                return _timedAlarmActiveProperty != null
                       && _timedAlarmActiveProperty.GetValue(null) is bool active
                       && active;
            }
            catch (Exception ex)
            {
                WarnFailed("CctvSecurityDirector.IsTimedAlarmActive read", ex);
                return false;
            }
        }

        private static void WarnFailed(string what, Exception ex)
        {
            ProgressionPatches.WarnOptionalThrew(
                "Progression", what, ex, OptionalPluginCapabilities.LethalCctvGuid, "LethalCCTV", "the personal alarm statistic stops counting");
        }
    }
}
