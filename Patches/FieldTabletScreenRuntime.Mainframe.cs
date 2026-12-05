using System;
using System.Collections.Generic;
using System.Reflection;
using GameNetcodeStuff;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    internal static partial class FieldTabletScreenRuntime
    {
        private static FieldTabletOpsInputs _opsInputs;
        private static FieldTabletFacilityInputs _facilityInputs;
        private static FieldTabletCameraEntry[] _cameraEntries = Array.Empty<FieldTabletCameraEntry>();
        private static readonly Dictionary<int, string> CameraLabels = new Dictionary<int, string>();
        private static readonly List<string> FormattedStashCodes = new List<string>();
        private static readonly FieldTabletScrapSet<GrabbableObject> SweptScrap = new FieldTabletScrapSet<GrabbableObject>(64);

        private static void HandleMainframeInputs(PlayerControllerB player, bool up, bool down, bool activate, bool back, Action fireTabletActionGesture)
        {
            if (back)
            {
                if (_mode == TabletScreenMode.Crew)
                {
                    _mode = TabletScreenMode.Ops;
                    ResetListSelection();
                }
                else if (_mode == TabletScreenMode.Facility && _uplinkChannelActive)
                    AbortUplink();
                else if (_mode == TabletScreenMode.Facility && _mainframeView != MainframeView.Root)
                {
                    _mainframeView = MainframeView.Root;
                    ResetListSelection();
                }
                else
                    return;
                fireTabletActionGesture?.Invoke();
                FieldTabletAudio.PlayBack();
                return;
            }

            int count = _mode == TabletScreenMode.Crew ? CrewRows.Count : MainframeRows.Count;
            if (up || down)
            {
                _mainframeSelection = FieldTabletListWindow.Wrap(_mainframeSelection, down ? 1 : -1, count);
                _nextDynamicTextRefreshAt = 0f;
                FieldTabletAudio.PlayMovement();
            }
            if (!activate)
                return;

            // Re-observe before an action; the cached rows still drive ordinary input frames.
            RefreshListRows(player);
            if (_mode == TabletScreenMode.Crew)
            {
                LocateSelectedCrew(player, fireTabletActionGesture);
                return;
            }
            if (_mainframeSelection >= MainframeRows.Count)
                return;
            FieldTabletRowSpec row = MainframeRows[_mainframeSelection];
            if (!row.Enabled)
                return;
            ActivateMainframeRow(row, fireTabletActionGesture);
        }

        private static void ResetListSelection()
        {
            _mainframeSelection = 0;
            _mainframeWindowStart = 0;
            _nextDynamicTextRefreshAt = 0f;
        }

        private static void AbortUplink()
        {
            _uplinkChannelActive = false;
            _uplinkProgress = 0f;
            _nextDynamicTextRefreshAt = 0f;
        }

        // Requests do not change cooldown mirrors. Only OnMainframeActionResult does that.
        private static void ActivateMainframeRow(in FieldTabletRowSpec row, Action fireTabletActionGesture)
        {
            switch (row.Action)
            {
                case FieldTabletRowAction.ScrapCheck:
                    RefreshScrapCheck();
                    break;
                case FieldTabletRowAction.OpenCrew:
                    _mode = TabletScreenMode.Crew;
                    ResetListSelection();
                    break;
                case FieldTabletRowAction.EstablishUplink:
                    _uplinkChannelActive = true;
                    _uplinkProgress = 0f;
                    FieldTabletAudio.PlayHack();
                    break;
                case FieldTabletRowAction.OpenStashCodes:
                    _mainframeView = MainframeView.StashCodes;
                    ResetListSelection();
                    break;
                case FieldTabletRowAction.OpenCameras:
                    _mainframeView = MainframeView.Cameras;
                    ResetListSelection();
                    break;
                case FieldTabletRowAction.DisableCamera:
                    FieldTabletMainframeNet.RequestCameraDisable(row.Payload);
                    break;
                case FieldTabletRowAction.AlarmToggle:
                    FieldTabletMainframeNet.RequestAlarm(CompanyIsAlarmOn() ? FieldTabletMainframeNet.AlarmOpOff : FieldTabletMainframeNet.AlarmOpOn);
                    break;
                case FieldTabletRowAction.AlarmSilence:
                    FieldTabletMainframeNet.RequestAlarm(FieldTabletMainframeNet.AlarmOpSilence);
                    break;
                case FieldTabletRowAction.Lockdown:
                    FieldTabletMainframeNet.RequestLockdown(!CompanyIsLockdownActive());
                    break;
                default:
                    return;
            }
            _nextDynamicTextRefreshAt = 0f;
            if (row.Action != FieldTabletRowAction.EstablishUplink)
                FieldTabletAudio.PlaySelect();
            fireTabletActionGesture?.Invoke();
        }

        private static void RefreshListRows(PlayerControllerB player)
        {
            switch (_mode)
            {
                case TabletScreenMode.Ops: RefreshOpsRows(); break;
                case TabletScreenMode.Crew: RefreshCrewRows(player); break;
                case TabletScreenMode.Facility: RefreshFacilityRows(player); break;
            }
            int count = _mode == TabletScreenMode.Crew ? CrewRows.Count : MainframeRows.Count;
            _mainframeSelection = count > 0 ? Mathf.Clamp(_mainframeSelection, 0, count - 1) : 0;
            _mainframeWindowStart = FieldTabletListWindow.Resolve(_mainframeWindowStart, _mainframeSelection, count, FieldTabletLayout.VisibleRows);
        }

        private static void RefreshOpsRows()
        {
            _opsInputs.CrewAlive = 0;
            _opsInputs.CrewTotal = 0;
            PlayerControllerB[] players = StartOfRound.Instance?.allPlayerScripts;
            if (players != null)
            {
                for (int i = 0; i < players.Length; i++)
                {
                    PlayerControllerB member = players[i];
                    if (member == null || (!member.isPlayerControlled && !member.isPlayerDead))
                        continue;
                    _opsInputs.CrewTotal++;
                    if (member.isPlayerControlled && !member.isPlayerDead)
                        _opsInputs.CrewAlive++;
                }
            }
            _opsInputs.ThreatsInside = 0;
            List<EnemyAI> enemies = RoundManager.Instance?.SpawnedEnemies;
            if (enemies != null)
            {
                for (int i = 0; i < enemies.Count; i++)
                {
                    EnemyAI enemy = enemies[i];
                    if (enemy != null && !enemy.isEnemyDead && !enemy.isOutside)
                        _opsInputs.ThreatsInside++;
                }
            }
            TimeOfDay day = TimeOfDay.Instance;
            _opsInputs.QuotaKnown = day != null;
            _opsInputs.QuotaFulfilled = day != null ? day.quotaFulfilled : 0;
            _opsInputs.ProfitQuota = day != null ? day.profitQuota : 0;
            _opsInputs.ShipScrapValue = SumShipScrapValue();
            FieldTabletOpsPlan.Build(_opsInputs, MainframeRows);
        }

        private static FieldTabletUplinkPhase UplinkPhase => _uplinkEstablished
            ? FieldTabletUplinkPhase.Linked : _uplinkChannelActive ? FieldTabletUplinkPhase.Linking : FieldTabletUplinkPhase.None;

        private static void RefreshFacilityRows(PlayerControllerB player)
        {
            _facilityInputs = new FieldTabletFacilityInputs
            {
                Tier = FieldOperationsUpgrade.GetTier(),
                InFacility = player != null && !player.isPlayerDead && player.isInsideFactory,
                Uplink = UplinkPhase,
                UplinkProgress = _uplinkProgress,
                UplinkSecondsLeft = FieldTabletFacilityPlan.UplinkSeconds * (1f - _uplinkProgress),
                AlarmCooldownSeconds = _alarmReadyAt - Time.unscaledTime,
                LockdownCooldownSeconds = _lockdownReadyAt - Time.unscaledTime
            };
            if (_facilityInputs.Uplink != FieldTabletUplinkPhase.Linked)
            {
                _mainframeView = MainframeView.Root;
                FieldTabletFacilityPlan.BuildRoot(_facilityInputs, MainframeRows);
                return;
            }

            // These optional-provider reads are reached only on the gated FACILITY tab.
            IReadOnlyList<int> codes = OptionalCctvBridge.GetStashCodes();
            _facilityInputs.StashCodeCount = codes?.Count ?? 0;
            IReadOnlyList<int> ids = OptionalCctvBridge.GetCameraIds();
            int cameraCount = ids?.Count ?? 0;
            if (_cameraEntries.Length < cameraCount)
                Array.Resize(ref _cameraEntries, cameraCount);
            for (int i = 0; i < cameraCount; i++)
            {
                int id = ids[i];
                bool offline = CompanyIsCameraDisabled(id);
                if (!CameraLabels.TryGetValue(id, out string label))
                {
                    label = CompanyGetCameraLabel(id);
                    CameraLabels.Add(id, label);
                }
                _cameraEntries[i] = new FieldTabletCameraEntry { Id = id, Label = label, Offline = offline };
                if (!offline)
                    _facilityInputs.CamerasOnline++;
            }
            _facilityInputs.AlarmOn = CompanyIsAlarmOn();
            _facilityInputs.MainframeHacked = CompanyIsMainframeHacked();
            _facilityInputs.SecurityAlarmActive = CompanyIsSecurityAlarmActive();
            _facilityInputs.LockdownActive = CompanyIsLockdownActive();

            if (_mainframeView == MainframeView.Cameras)
                FieldTabletFacilityPlan.BuildCameras(_cameraEntries, cameraCount, _cameraDisableReadyAt - Time.unscaledTime, MainframeRows);
            else if (_mainframeView == MainframeView.StashCodes)
            {
                FormattedStashCodes.Clear();
                for (int i = 0; i < _facilityInputs.StashCodeCount; i++)
                {
                    int code = codes[i];
                    if (!StashCodeLabels.TryGetValue(code, out string formatted))
                    {
                        formatted = OptionalCctvBridge.FormatStashCode(code);
                        StashCodeLabels.Add(code, formatted);
                    }
                    FormattedStashCodes.Add(formatted);
                }
                FieldTabletFacilityPlan.BuildStashCodes(FormattedStashCodes, MainframeRows);
            }
            else
                FieldTabletFacilityPlan.BuildRoot(_facilityInputs, MainframeRows);
        }

        // The only object sweep: OPS entry and an explicit SCRAP CHECK press. Ship and interior
        // values share the same pass; missing interior nodes must not suppress the ship total.
        // The swept scrap set stays live after the sweep, so the OPS tick follows items carried on and
        // off the ship and scrap that spawns later (SumShipScrapValue, OnGrabbableStarted) without another scene search.
        private static void RefreshScrapCheck()
        {
            _opsInputs.ScrapSwept = false;
            _opsInputs.ScrapValue = 0;
            _opsInputs.ScrapCount = 0;
            _opsInputs.ShipScrapValue = 0;
            SweptScrap.BeginSweep();
            try
            {
                bool hasInterior = FacilityPositionQuery.CaptureNodes();
                GrabbableObject[] items = UnityEngine.Object.FindObjectsByType<GrabbableObject>(FindObjectsSortMode.None);
                for (int i = 0; i < items.Length; i++)
                {
                    GrabbableObject item = items[i];
                    if (item == null || !item.gameObject.activeInHierarchy || item.itemProperties == null || !item.itemProperties.isScrap
                        || TokenCoins.TokenCoin.Is(item))
                        continue;
                    SweptScrap.Add(item);
                    if (item.isInShipRoom)
                    {
                        _opsInputs.ShipScrapValue += item.scrapValue;
                        continue;
                    }
                    if (item.isInElevator || !hasInterior || !FacilityPositionQuery.IsInsideFactoryCaptured(item.transform.position))
                        continue;
                    _opsInputs.ScrapValue += item.scrapValue;
                    _opsInputs.ScrapCount++;
                }
                _opsInputs.ScrapSwept = true;
            }
            catch (Exception ex)
            {
                SweptScrap.Clear();
                Plugin.Log?.LogDebug("[Field Tablet] scrap check failed: " + ex.Message);
            }
        }

        // Ship total over the live scrap set, same predicate as the sweep's ship branch. Items the
        // sweep found and items that appeared later (OnGrabbableStarted) are both in the set;
        // destroyed objects (Unity-null) are pruned, no scene search runs.
        private static int SumShipScrapValue() => SweptScrap.Sum(ShipScrapValueOf, ScrapIsDestroyed);

        private static readonly Func<GrabbableObject, int> ShipScrapValueOf = ShipScrapValue;
        private static readonly Func<GrabbableObject, bool> ScrapIsDestroyed = IsScrapDestroyed;

        private static int ShipScrapValue(GrabbableObject item)
        {
            if (!item.gameObject.activeInHierarchy || item.itemProperties == null || !item.itemProperties.isScrap)
                return 0;
            return item.isInShipRoom ? item.scrapValue : 0;
        }

        private static bool IsScrapDestroyed(GrabbableObject item) => item == null;

        // GrabbableObject.Start postfix target (FieldTabletScrapStartPatch). Ignored until a sweep
        // has made the set live and again after any clear, so no object is held across rounds.
        internal static void OnGrabbableStarted(GrabbableObject item)
        {
            if (!SweptScrap.Live || item == null || item.itemProperties == null || !item.itemProperties.isScrap
                || TokenCoins.TokenCoin.Is(item))
                return;
            SweptScrap.Add(item);
        }

        // Drops the held references wherever the sweep state resets (tablet open, round end, disconnect, destroy).
        private static void ClearSweptScrapItems() => SweptScrap.Clear();

        // - Company reads (kept in non-inlined methods behind the presence gate so the
        //   Y4NGZCompany type references only JIT behind IsCompanyPresent()) -

        // F-TABLET-18: one gate, shared with the host side in FieldTabletMainframeNet. The reads
        // below still JIT only behind it, which is the whole point of the non-inlined wrappers.
        private static bool IsCompanyPresent() => FieldTabletCooldowns.IsCompanyPresent();


        private static string CompanyGetCameraLabel(int cameraId)
        {
            return OptionalCctvBridge.GetCameraLabel(cameraId);
        }

        private static bool CompanyIsCameraDisabled(int cameraId)
        {
            return OptionalCctvBridge.IsCameraDisabled(cameraId);
        }

        private static bool CompanyIsAlarmOn()
        {
            return IsCompanyPresent() && OptionalCctvBridge.IsAlarmActive;
        }

        private static bool CompanyIsSecurityAlarmActive()
        {
            return IsCompanyPresent() && OptionalCctvBridge.IsSecurityAlarmActive();
        }

        private static bool CompanyIsLockdownActive()
        {
            return IsCompanyPresent() && OptionalCctvBridge.IsLockdownActive;
        }

        private static bool CompanyIsMainframeHacked()
        {
            return IsCompanyPresent() && OptionalCctvBridge.IsMainframeHacked;
        }

        private static void UpdateBootState()
        {
            if (_mode != TabletScreenMode.Boot)
                return;

            float elapsed = Time.unscaledTime - _openedAt;
            if (elapsed >= BootSeconds + BootTransitionSeconds
                && FieldTabletLayout.TryGetTab(ViewForMode(LandingMode), out FieldTabletTab landing))
                EnterTab(landing);
        }
    }

    // #806: scrap that appears after the OPS sweep (round-start scrap, a later spawn) joins the
    // tablet's live scrap set. GrabbableObject.Start runs on every peer when the item's
    // NetworkObject spawns there, so a client receives it too. Vanilla scrap subclasses reach
    // GrabbableObject.Start through base.Start(); CaveDwellerPhysicsProp (Maneater, not scrap) does
    // not; a modded scrap override that skips base.Start() counts only from the next sweep.
    [HarmonyLib.HarmonyPatch]
    internal static class FieldTabletScrapStartPatch
    {
        [HarmonyLib.HarmonyPatch(typeof(GrabbableObject), "Start")]
        [HarmonyLib.HarmonyPostfix]
        private static void PostGrabbableStart(GrabbableObject __instance)
        {
            FieldTabletScreenRuntime.OnGrabbableStarted(__instance);
        }
    }
}
