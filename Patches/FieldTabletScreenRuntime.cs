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
        private const string PropInstanceName = "Y4NGZ_Y4NGZ_FPSTabletProp_Instance";
        private const float BootSeconds = 1.05f;
        private const float BootTransitionSeconds = 0.42f;
        // FACILITY uplink: one Enter-initiated channel per facility entry; duration is FieldTabletFacilityPlan.UplinkSeconds.
        // A target's own collider usually sits a few centimetres proud of the wall or ceiling it is
        // mounted on, and a wall-mounted camera's room collider can register marginally in front of
        // it. Allow that much slack past the opaque hit before a target counts as "behind a wall".
        private const float ScanOcclusionSkinDepth = 0.35f;
        private const float TargetScanInterval = 0.10f;
        private const float TabletDynamicTextRefreshInterval = 0.10f;
        private const float ScreenRenderInterval = 1f / 30f;
        private const float RadarRenderInterval = 1f / 15f;
        private const float RadarCameraHeight = 3.636f;
        // Render-texture mip 0 is sized to the screen's real on-screen footprint instead of being
        // oversized. Lethal Company renders the gameplay camera at 860x520 by default, where the
        // tablet screen occupies ~247x166 real pixels; a 2048-wide RT is 8.3x minification, so the
        // GPU samples mip 3-4 and the mip chain is what you end up reading. Buckets are multiples
        // of 64 in the canvas's own 1.4408:1 aperture ratio (F-TABLET-18: this said 16:10, which
        // the aperture correction in FieldTabletLayout retired) so a rebuild is rare.
        private const int ScreenRtBucketStep = 64;
        private const int ScreenRtMinWidth = 256;
        private const int ScreenRtMaxWidth = 1024;
        private const int ScreenRtDefaultWidth = 640;
        // Sample after the Get animation has settled into the Hold pose, then keep checking so FOV,
        // aspect and LCUltrawide multiplier changes re-tune without a stow/deploy cycle.
        private const float ScreenRtMeasureDelaySeconds = 0.5f;
        private const float ScreenRtMeasureIntervalSeconds = 0.5f;
        // Only shrink once the footprint is clear of the smaller bucket's ceiling, and only after two
        // consecutive samples agree, so a span hovering on a bucket edge cannot ping-pong the RT.
        private const int ScreenRtShrinkGuardPixels = 8;
        // A projection wider or taller than this many camera viewports is the quad passing
        // through the near plane during the Get animation, not a footprint (#500).
        private const float ScreenRtMaxSpanViewportRatio = 1.25f;
        // The black-RT probe waits until the canvas has been built and rendered at least once:
        // the third render after an open or RT rebuild, or the first render this long after open.
        private const int ScreenProbeRenderIndex = 3;
        private const float ScreenProbeMinSecondsAfterOpen = 0.2f;
        private const float ContourMapRetrySeconds = 5f;
        private const int TargetScanHitCapacity = 32;
        private const int RadarTextureSize = 1024;
        private const int ScreenRenderLayer = 5;
        // Fallback overlay depth when the tablet mesh cannot be measured at runtime.
        private const float ScreenLocalDepthFallback = 0.0176f;
        // Lift the exact-fit quad this far off the surface it sits on to avoid z-fighting.
        private const float ScreenSurfaceEpsilon = 0.0008f;
        // The screen is a flat plate recessed 7.9 mm inside the bezel, not the bezel's front face.
        // Parking the quad on the front face floated it 8.7 mm proud of the glass, which at the
        // ~0.25 m viewmodel distance is ~3% of parallax: the render slid across the aperture as the
        // hand moved, so no single rect could fit it from every angle. Sitting the quad on the
        // plate removes the parallax outright, and the bezel then occludes the far edge at grazing
        // angles the way a real recessed screen does. Measured off Tablet.FBX (FPS_Devices pack);
        // see docs/WORKFLOW_MOVEMENT_AND_TABLET_RUNTIME.md for the derivation.
        private const float ScreenPlaneLocalDepth = 0.00601f;
        // Half-depth of that same mesh. ResolveScreenLocalDepth reads it back from mesh bounds, so
        // it doubles as the fingerprint that says the bound prop is still the mesh these numbers
        // came from; if it is not, the baked plate depth cannot be trusted and the front face wins.
        private const float TabletMeshLocalHalfDepth = 0.013924f;
        private const float TabletMeshHalfDepthTolerance = 0.0015f;
        // The prefab's HP and cargo bars hold ten segments each (Drone/HpBar, Drone/CargoBar).
        private const int DroneTelemetrySegments = 10;
        private const float WorldReticleDistance = 0.8f;
        private const float WorldReticleBasePixels = 58f;

        private static readonly Vector3 ScreenRenderRigPosition = new Vector3(0f, -9500f, 250f);
        // Baked screen aperture in prop-local meters. The authored tablet mesh has a single
        // material, no screen submesh and isReadable = 0, so the aperture cannot be measured at
        // runtime the way the depth can. It is instead measured off the source mesh
        // (Tablet.FBX in the FPS_Devices pack) and baked: the screen is the recessed flat plate,
        // which spans mesh X [-11.893, 9.435] and Z [3.489, 18.292] centimetres. Plugin's
        // TabletScreenOffsetX/Y/Width/Height default to these and are applied live, so the rect
        // can still be nudged without a rebuild if the prop prefab is ever rebuilt.
        // The plate is off-centre on the tablet by 12.3 mm, which is the whole of the "empty strip
        // down one side" symptom: the old rect was centred 20 mm the other way and 27 mm too wide,
        // so it overhung the bezel on one side and left bare glass on the other.
        private static readonly Vector3 ScreenLocalPosition = new Vector3(0.01229f, 0.108905f, 0f);
        private static readonly Vector3 ScreenLocalScale = new Vector3(0.21328f, 0.14803f, 1f);

        private enum TabletScreenMode
        {
            Boot,
            Radar,
            Drone,
            Ops,
            Crew,
            Facility
        }

        // MAP is available on every install and is the fallback when an optional tab disappears.
        private const TabletScreenMode LandingMode = TabletScreenMode.Radar;

        private static FieldTabletTab[] _tabs;
        private static bool _facilityTabPresent;
        private static bool _droneTabPresent;
        private static FieldTabletTab _currentTab = FieldTabletTab.Map;
        private static FieldTabletTab[] Tabs => _tabs ?? (_tabs = FieldTabletLayout.TabsFor(IsCompanyPresent(), CourierDroneUpgrade.IsUnlocked()));

        private enum MainframeView
        {
            Root,
            StashCodes,
            Cameras
        }

        internal struct WorldReticleRequest
        {
            internal bool Show;
            internal Color Color;
            internal float Size;
            internal float FlashUntil;
            internal string Label;
            internal string KeyLabel;
        }

        private static TabletScreenMode _mode = TabletScreenMode.Boot;
        private static float _openedAt;
        private static float _nextTargetScanAt;
        private static float _nextDynamicTextRefreshAt;
        private static float _nextScreenRenderAt;
        private static float _nextRadarRenderAt;
        private static float _radarZoom = 1f;
        private static bool _radarRendered;
        private static bool _hasRenderedScreenTexture;
        private static TabletScreenMode _lastRadarRenderedMode = TabletScreenMode.Boot;
        private static bool _screenBindingDiagnosticsLogged;
        private static bool _screenRenderDiagnosticsLogged;
        private static int _screenRendersSinceRebind;
        // Set by every write that can move the screen canvas layout (text, font style, active
        // state, rig build, RT size, aperture rect); RenderScreenTexture rebuilds layout only then.
        private static bool _screenLayoutDirty = true;
        private static bool _screenRtRejectLoggedThisOpen;
        private static float _contourMapRetryAt;
        private static bool _screenMissingPropDiagnosticsLogged;
        private static WorldReticleRequest _dronePointerReticle;
        private static float _worldReticleAlpha;
        // The DRONE rows are re-read from CourierDronePatch at the text refresh interval; input
        // handling re-reads them itself on a press (RefreshCommandRows).
        private static int _commandWindowStart;

        private static GameObject _screenQuad;
        private static GameObject _screenQuadBack;
        private static GameObject _screenRigRoot;
        private static GameObject _screenCanvasRoot;
        private static GameObject _playerReticleRoot;
        private static TextMeshProUGUI _worldReticleLabel;
        private static TextMeshProUGUI _worldReticleKeyLabel;
        // Cached when the reticle is built and cleared in Destroy, so UpdateWorldReticle makes no
        // GetComponent calls; the last-applied values skip writes that would change nothing.
        private static Canvas _playerReticleCanvas;
        private static CanvasGroup _playerReticleGroup;
        private static RectTransform _playerReticleRect;
        private static Camera _playerReticleCamera;
        private static float _playerReticleAppliedAlpha = float.NaN;
        private static float _playerReticleAppliedSize = float.NaN;
        private static float _playerReticleAppliedScale = float.NaN;
        private static Camera _screenCamera;
        private static Camera _radarCamera;
        private static Camera _radarSourceCamera;
        private static RenderTexture _screenRenderTexture;
        private static RenderTexture _radarTexture;
        private static Material _screenMaterial;
        private static string _screenMaterialSource = "<none>";

        // Set by ProbeEllipsisGlyph when the screen font resolves; ASCII Truncate until then.
        private static TMP_FontAsset _ellipsisProbedFont;
        private static bool _ellipsisGlyphSupported;

        // The cargo readout is composed only when its rounded pounds move.
        private static int _droneCargoShownLb = int.MinValue;
        private static int _droneCargoShownCapLb = int.MinValue;
        private static string _droneCargoText = string.Empty;
        private static readonly CourierDroneCommandRow[] CommandEntries = new CourierDroneCommandRow[6];
        // The DRONE tab's rows: CommandEntries mapped through FieldTabletDronePlan.Row, refreshed with them.
        private static readonly List<FieldTabletRowSpec> CommandRows = new List<FieldTabletRowSpec>(CommandEntries.Length);
        private static readonly List<Image> PlayerReticleLines = new List<Image>();
        private static readonly Dictionary<TMP_Text, string> CachedTextValues = new Dictionary<TMP_Text, string>();
        private static readonly Dictionary<TMP_Text, FontStyles> CachedFontStyles = new Dictionary<TMP_Text, FontStyles>();
        private static readonly Dictionary<GameObject, bool> CachedActiveStates = new Dictionary<GameObject, bool>();
        private static int _commandSelection;
        // Set while the pilot link holds the arms down, so the first frame after it closes raises them
        // again for the DRONE rows.
        private static bool _pilotReleasedListHold;

        // FACILITY uplink state (local-authoritative; host validates tier on actions).
        private static bool _uplinkEstablished;
        private static bool _uplinkChannelActive;
        private static float _uplinkProgress;
        private static MainframeView _mainframeView = MainframeView.Root;
        private static int _mainframeSelection;
        private static int _mainframeWindowStart;
        private static float _cameraDisableReadyAt;
        private static float _lockdownReadyAt;
        private static float _alarmReadyAt;
        private static readonly List<FieldTabletRowSpec> MainframeRows = new List<FieldTabletRowSpec>(FieldTabletLayout.VisibleRows);
        private static readonly Dictionary<int, string> StashCodeLabels = new Dictionary<int, string>();
        private static RaycastHit[] TargetScanHits = new RaycastHit[TargetScanHitCapacity];
        private static readonly RaycastHitDistanceComparer TargetScanHitComparer = new RaycastHitDistanceComparer();

        private sealed class RaycastHitDistanceComparer : IComparer<RaycastHit>
        {
            public int Compare(RaycastHit a, RaycastHit b) => a.distance.CompareTo(b.distance);
        }


        // Transform.name allocates a new string per read, and the scan reads it for every hit ten
        // times a second; the answer per transform is cached until the tablet is destroyed.
        private static readonly Dictionary<int, bool> FieldTabletNamedTransforms = new Dictionary<int, bool>();

        // The two Company behaviours the splice can target, resolved once each and then reached
        // with GetComponentInParent(Type). The name walk is only the fallback for a type that does
        // not resolve.
        private const string MainframeTypeName = "Y4NGZCompany.Facility.Mainframe.MainframeSupport";
        private const string CctvCameraTypeName = "Y4NGZCompany.Facility.Cameras.CCTVCamera";
        private static readonly Dictionary<string, Type> ResolvedTargetTypes = new Dictionary<string, Type>();

        // Review pass: how long a failed probe stands before it is retried. See ResolveTargetType.
        private const float TargetTypeRetrySeconds = 5f;
        private static readonly Dictionary<string, float> TargetTypeRetryAt = new Dictionary<string, float>();

        // Player-crosshair canvas, not the tablet screen: 58 pixels square, so it has its own scale.
        private const float WorldReticleLabelFontSize = 10f;
        private const float WorldReticleKeyFontSize = 9f;

        private static float _measuredScreenLocalDepth = ScreenLocalDepthFallback;
        private static readonly Vector4 InvalidScreenRect = new Vector4(float.NaN, float.NaN, float.NaN, float.NaN);
        private static Vector4 _appliedScreenRect = InvalidScreenRect;
        private static GameObject _calibrationRoot;
        private static TextMeshProUGUI _calibrationOffsetReadout;
        private static TextMeshProUGUI _calibrationSizeReadout;

        private static int _screenRtWidth = ScreenRtDefaultWidth;
        private static int _pendingShrinkWidth;
        private static bool _screenRtMeasured;
        private static float _nextScreenRtMeasureAt;
        private static bool _screenRtLoggedThisOpen;

        // F-TABLET-11: UpdateRadarMarkers ran a full-scene FindObjectsOfType<EntranceTeleport>()
        // on every radar render (15 Hz) - and it is the single most expensive call on the MAP tab
        // in a large interior. Entrances are spawned with the dungeon and do not move, so the list
        // is cached for the round: the cache is dropped when StartOfRound changes (new round /
        // scene reload) or when any cached entry has been destroyed under us.
        private static EntranceTeleport[] _cachedEntrances;
        private static StartOfRound _cachedEntranceRound;

        // The HUD prompt block for the screen currently shown. FieldOperationsTabletPatch only
        // reads it while the tablet is deployed, and handles the stowed state itself. Each branch
        // mirrors what HandleTabletInputs reads in that phase.
        internal static FieldTabletPromptState PromptState
        {
            get
            {
                if (CourierDronePatch.IsLocalPilotModeActive)
                    return FieldTabletPromptState.DronePilot;
                // The target screen overlays every tab; its legend comes from the target plan.
                if (AimMachine.ShowsTarget)
                    return _targetScreen.Legend;

                FieldTabletRowSpec selected = _mainframeSelection < MainframeRows.Count
                    ? MainframeRows[_mainframeSelection] : default;
                switch (_mode)
                {
                    case TabletScreenMode.Boot: return FieldTabletPromptState.Boot;
                    case TabletScreenMode.Radar: return FieldTabletPromptState.Map;
                    case TabletScreenMode.Drone:
                        return FieldTabletLegendRules.Drone(_commandSelection < CommandRows.Count ? CommandRows[_commandSelection] : default);
                    case TabletScreenMode.Ops: return FieldTabletLegendRules.Ops(selected);
                    case TabletScreenMode.Crew:
                        FieldTabletCrewRowSpec member = _mainframeSelection < CrewRows.Count
                            ? CrewRows[_mainframeSelection] : default;
                        return FieldTabletLegendRules.Crew(member);
                    case TabletScreenMode.Facility:
                        if (_facilityInputs.Uplink == FieldTabletUplinkPhase.Linked)
                        {
                            if (_mainframeView == MainframeView.Cameras)
                                return FieldTabletLegendRules.FacilityCameras(selected);
                            if (_mainframeView == MainframeView.StashCodes)
                                return FieldTabletPromptState.FacilityStashCodes;
                        }
                        return FieldTabletLegendRules.Facility(_facilityInputs, selected);
                    default: return FieldTabletPromptState.Stowed;
                }
            }
        }

        // Seconds for the COOLDOWN nS legend; 0 for every other state.
        internal static int PromptSeconds => AimMachine.ShowsTarget ? _targetScreen.LegendSeconds : 0;

        internal static void OnTabletOpened()
        {
            _openedAt = Time.unscaledTime;
            _mode = TabletScreenMode.Boot;
            _currentTab = FieldTabletTab.Map;
            _radarZoom = 1f;
            _commandSelection = 0;
            _commandWindowStart = 0;
            _pilotReleasedListHold = false;
            _nextTargetScanAt = 0f;
            _nextDynamicTextRefreshAt = 0f;
            _nextScreenRenderAt = 0f;
            _nextRadarRenderAt = 0f;
            _screenRtMeasured = false;
            _screenRtLoggedThisOpen = false;
            _pendingShrinkWidth = 0;
            _screenRtRejectLoggedThisOpen = false;
            _screenRendersSinceRebind = 0;
            _screenLayoutDirty = true;
            _nextScreenRtMeasureAt = _openedAt + ScreenRtMeasureDelaySeconds;
            _radarRendered = false;
            _hasRenderedScreenTexture = false;
            _lastRadarRenderedMode = TabletScreenMode.Boot;
            _screenBindingDiagnosticsLogged = false;
            _screenRenderDiagnosticsLogged = false;
            _screenMissingPropDiagnosticsLogged = false;
            _mainframeView = MainframeView.Root;
            _mainframeSelection = 0;
            _mainframeWindowStart = 0;
            _uplinkChannelActive = false;
            _uplinkProgress = 0f;
            // A MAP miss in orbit must not hide the moon contour after landing.
            _contourMapRetryAt = 0f;
            ResetDynamicTextState();
            ClearSweptScrapItems();
            FieldOperationsTabletPatch.TrySetListActionReadyHold(false);
            _audioOnlyProp = null;
            _audioOnlyPropRetryAt = 0f;
            ResetAim();
        }

        /// <summary>
        /// Runs every frame for the local player (tablet deployed or stowed): the
        /// per-facility-entry uplink drops the moment the player leaves the facility
        /// or dies, an expired or orphaned LOCATE highlight clears, and death drops the aim.
        /// Late-joiners start with the default (no uplink, no aim).
        /// </summary>
        internal static void TickBackground(PlayerControllerB player)
        {
            TickLocate(player);
            bool alive = player != null && !player.isPlayerDead;
            if (!alive && (AimMachine.ShowsTarget || _aimComponent != null))
                ResetAim();
            if (alive && player.isInsideFactory)
                return;

            if (_uplinkEstablished || _uplinkChannelActive)
            {
                _uplinkEstablished = false;
                AbortUplink();
                _mainframeView = MainframeView.Root;
            }
        }

        internal static void ResetUplinkState()
        {
            _uplinkEstablished = false;
            _uplinkChannelActive = false;
            _uplinkProgress = 0f;
            ClearLocate();
            _opsInputs = default;
            ClearSweptScrapItems();
            _facilityInputs = default;
            _mainframeView = MainframeView.Root;
            _nextDynamicTextRefreshAt = 0f;
            ResetMainframeCooldownMirrors();
            ResetAim();
            _contourMapRetryAt = 0f;
        }

        /// <summary>
        /// Zeroes the client mirrors of the host's per-function cooldowns. Also called at every
        /// round start (FieldTabletMainframeNet.OnRoundStarted) when the host drops its own, so the
        /// tablet never shows a cooldown the host no longer enforces.
        /// </summary>
        internal static void ResetMainframeCooldownMirrors()
        {
            _cameraDisableReadyAt = 0f;
            _lockdownReadyAt = 0f;
            _alarmReadyAt = 0f;
        }

        /// <summary>
        /// FACILITY cooldown mirrors are updated only by host replies, never by a local press.
        /// </summary>
        internal static void OnMainframeActionResult(byte action, bool success, float value, int count, byte reason)
        {
            float now = Time.unscaledTime;
            switch (action)
            {
                case FieldTabletMainframeNet.ActionLockdownBegin:
                case FieldTabletMainframeNet.ActionLockdownEnd:
                    // The host burns this cooldown after the entry guards, including refusals
                    // from the provider, so preserve the same boundary in the local mirror.
                    if (reason == FieldTabletMainframeNet.ReasonCooldown)
                        _lockdownReadyAt = now + Mathf.Max(0f, value);
                    else if (reason != FieldTabletMainframeNet.ReasonNoTier
                             && reason != FieldTabletMainframeNet.ReasonNoCompany)
                        _lockdownReadyAt = now + FieldTabletCooldowns.LockdownSeconds;
                    break;
                case FieldTabletMainframeNet.ActionCamera:
                    if (success)
                        _cameraDisableReadyAt = now + FieldTabletCooldowns.CameraDisableSeconds;
                    else if (reason == FieldTabletMainframeNet.ReasonCooldown)
                        _cameraDisableReadyAt = now + Mathf.Max(0f, value);
                    break;
                case FieldTabletMainframeNet.ActionAlarm:
                    // Review pass: HandleAlarm burns the host's AlarmSeconds unconditionally once
                    // it gets past the entry guards - deliberately, since SetAlarmServerRpc is
                    // RequireOwnership = false and a refused request still has to cost its rate
                    // limit - so a ReasonRefused result (no live MainframeSupport) left the host
                    // on a live cooldown while this row still read READY. Only refusals before
                    // the burn (no tier, cooldown, no Company, not hacked) keep the mirror put.
                    if (reason == FieldTabletMainframeNet.ReasonCooldown)
                        _alarmReadyAt = now + Mathf.Max(0f, value);
                    else if (reason != FieldTabletMainframeNet.ReasonNoTier
                             && reason != FieldTabletMainframeNet.ReasonNoCompany
                             && reason != FieldTabletMainframeNet.ReasonNotHacked)
                        _alarmReadyAt = now + FieldTabletCooldowns.AlarmSeconds;
                    break;
            }
            _nextDynamicTextRefreshAt = 0f;
        }

        internal static void UpdateActive(PlayerControllerB player, Action fireTabletActionGesture)
        {
            if (player == null)
                return;

            RefreshAvailableTabs();
            EnsureScreenOverlay(player);
            UpdateScreenRenderTextureSize(player);
            UpdateBootState();
            RefreshAimScan(player);
            RefreshDynamicScreenData(player);
            HandleTabletInputs(player, fireTabletActionGesture);
            UpdatePlayerCrosshair(player);
            RenderActiveScreen(player);
        }

        internal static void Destroy()
        {
            FieldOperationsTabletPatch.TrySetListActionReadyHold(false);
            _pilotReleasedListHold = false;
            ResetAim();
            AbortUplink();
            FieldTabletAudio.Unbind();
            DestroyObject(_screenQuad);
            DestroyObject(_screenQuadBack);
            DestroyBodyScreenQuads();
            // The screen-prefab instance is a child of the rig and goes with it; the view goes too.
            DestroyScreenRig();
            DestroyObject(_playerReticleRoot);
            DestroyObject(_radarCamera != null ? _radarCamera.gameObject : null);

            DestroyObject(_screenMaterial);

            if (_screenRenderTexture != null)
            {
                _screenRenderTexture.Release();
                DestroyObject(_screenRenderTexture);
            }
            if (_radarTexture != null)
            {
                _radarTexture.Release();
                DestroyObject(_radarTexture);
            }

            _screenQuad = null;
            _screenQuadBack = null;
            _playerReticleRoot = null;
            _worldReticleLabel = null;
            _worldReticleKeyLabel = null;
            _playerReticleCanvas = null;
            _playerReticleGroup = null;
            _playerReticleRect = null;
            _playerReticleCamera = null;
            _playerReticleAppliedAlpha = float.NaN;
            _playerReticleAppliedSize = float.NaN;
            _playerReticleAppliedScale = float.NaN;
            _radarCamera = null;
            _radarSourceCamera = null;
            _screenRenderTexture = null;
            _radarTexture = null;
            _screenMaterial = null;
            _screenMaterialSource = "<none>";

            _audioOnlyProp = null;
            _audioOnlyPropRetryAt = 0f;
            _appliedScreenRect = InvalidScreenRect;
            _screenBindingDiagnosticsLogged = false;
            _screenRenderDiagnosticsLogged = false;
            _screenMissingPropDiagnosticsLogged = false;
            PlayerReticleLines.Clear();
            FieldTabletNamedTransforms.Clear();
            ResetDynamicTextState();
            ClearSweptScrapItems();
        }

        // Once per resolved font: TMP's Ellipsis mode needs U+2026 in the font or its fallbacks, and
        // the 3270 SDF atlas is not guaranteed to carry it. Without it the screen cuts to ASCII.
        private static void ProbeEllipsisGlyph(TMP_FontAsset font)
        {
            if (ReferenceEquals(font, _ellipsisProbedFont))
                return;
            _ellipsisProbedFont = font;
            bool supported;
            try
            {
                supported = font.HasCharacter('\u2026', true, false);
            }
            catch
            {
                supported = false;
            }
            _ellipsisGlyphSupported = supported;
            FieldTabletLayout.SetEllipsisGlyphSupported(supported);
            Plugin.Log?.LogDebug("[Field Tablet] screen font '" + font.name + "' "
                + (supported ? "has U+2026; cut text uses Ellipsis" : "lacks U+2026; cut text uses Truncate and '...'"));
        }

        private static void SetTexture(Material material, string property, Texture texture)
        {
            if (material != null && texture != null && material.HasProperty(property))
                material.SetTexture(property, texture);
        }

        private static void SetColor(Material material, string property, Color value)
        {
            if (material != null && material.HasProperty(property))
                material.SetColor(property, value);
        }

        private static string GetHierarchyPath(Transform transform)
        {
            if (transform == null)
                return "<null>";

            List<string> parts = new List<string>();
            Transform current = transform;
            while (current != null && parts.Count < 12)
            {
                parts.Add(current.name);
                current = current.parent;
            }
            parts.Reverse();
            return string.Join("/", parts);
        }

        private static void SetLayerRecursive(GameObject root, int layer)
        {
            if (root == null)
                return;

            Transform[] children = root.GetComponentsInChildren<Transform>(includeInactive: true);
            for (int i = 0; i < children.Length; i++)
            {
                if (children[i] != null)
                    children[i].gameObject.layer = layer;
            }
        }

        private static bool Contains(string value, string fragment)
        {
            return !string.IsNullOrEmpty(value)
                   && !string.IsNullOrEmpty(fragment)
                   && value.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void DestroyObject(UnityEngine.Object obj)
        {
            if (obj != null)
                UnityEngine.Object.Destroy(obj);
        }
    }
}
