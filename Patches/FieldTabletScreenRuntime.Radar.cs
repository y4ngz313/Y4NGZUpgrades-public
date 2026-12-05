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
using static Y4NGZUpgrades.Patches.TerminalUiKit;

namespace Y4NGZUpgrades.Patches
{
    internal static partial class FieldTabletScreenRuntime
    {
        // A null focus is the MAP tab's player focus, resolved (with its floor raycast) only when a
        // render is actually due.
        private static bool TryRenderRadarTextureThrottled(PlayerControllerB player, Vector3? focus, bool insideFactory, bool inShipRoom, bool updateMarkers)
        {
            float time = Time.unscaledTime;
            bool modeChanged = _mode != _lastRadarRenderedMode;
            if (!modeChanged && time < _nextRadarRenderAt)
                return _radarRendered;

            _nextRadarRenderAt = time + RadarRenderInterval;
            _lastRadarRenderedMode = _mode;
            _radarRendered = RenderRadarTexture(player, focus ?? VanillaMapUiCapture.ResolveMapFocus(player), insideFactory, inShipRoom);
            if (_radarRendered && updateMarkers)
                UpdateRadarMarkers(player);
            return _radarRendered;
        }

        private static bool RenderRadarTexture(PlayerControllerB player, Vector3 focus, bool insideFactory, bool inShipRoom)
        {
            ManualCameraRenderer mapScreen = StartOfRound.Instance != null ? StartOfRound.Instance.mapScreen : null;
            Camera sourceCamera = mapScreen != null ? mapScreen.mapCamera : null;
            if (player == null || sourceCamera == null)
                return false;

            EnsureRadarTexture();
            EnsureRadarCamera(sourceCamera);
            if (_radarCamera == null || _radarTexture == null)
                return false;

            ConfigureRadarCamera(mapScreen, sourceCamera, focus, insideFactory, inShipRoom);
            VanillaMapUiCapture.VanillaMapUiState vanillaUi = VanillaMapUiCapture.HideVanillaMapUi(mapScreen);
            GameObject contourMap = ResolveContourMap(mapScreen);
            bool restoreContour = false;
            bool contourWasActive = false;
            Vector3 contourPosition = Vector3.zero;
            if (contourMap != null)
            {
                restoreContour = true;
                contourWasActive = contourMap.activeSelf;
                contourPosition = contourMap.transform.position;
                bool showOutsideMap = !insideFactory;
                contourMap.SetActive(showOutsideMap);
                if (showOutsideMap)
                    contourMap.transform.position = new Vector3(contourPosition.x, focus.y - 1.5f, contourPosition.z);
            }

            try
            {
                _radarCamera.Render();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug("[Field Tablet] radar render skipped: " + ex.Message);
                return false;
            }
            finally
            {
                if (restoreContour && contourMap != null)
                {
                    contourMap.SetActive(contourWasActive);
                    contourMap.transform.position = contourPosition;
                }
                VanillaMapUiCapture.RestoreVanillaMapUi(mapScreen, vanillaUi);
            }

            return true;
        }

        private static void EnsureRadarTexture()
        {
            if (_radarTexture != null && _radarTexture.IsCreated())
                return;

            // F-TABLET-13: same leak as the screen RT, and worse here - _radarTexture carries
            // HideFlags.HideAndDontSave, so an orphaned one survives scene loads for the session.
            if (_radarTexture != null)
            {
                _radarTexture.Release();
                DestroyObject(_radarTexture);
                _radarTexture = null;
            }

            _radarTexture = new RenderTexture(RadarTextureSize, RadarTextureSize, 16, RenderTextureFormat.ARGB32)
            {
                name = "Y4NGZ_FieldTablet_RadarTexture",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                autoGenerateMips = false
            };
            _radarTexture.Create();
        }

        private static void EnsureRadarCamera(Camera sourceCamera)
        {
            if (sourceCamera == null)
                return;
            if (_radarCamera == null)
            {
                GameObject cameraGo = new GameObject("Y4NGZ_FieldTablet_RadarCamera") { hideFlags = HideFlags.HideAndDontSave };
                _radarCamera = cameraGo.AddComponent<Camera>();
            }
            if (_radarSourceCamera != sourceCamera)
            {
                _radarCamera.CopyFrom(sourceCamera);
                _radarSourceCamera = sourceCamera;
            }
            _radarCamera.enabled = false;
            _radarCamera.targetTexture = _radarTexture;
            _radarCamera.rect = new Rect(0f, 0f, 1f, 1f);
            _radarCamera.aspect = 1f;
        }

        private static void ConfigureRadarCamera(ManualCameraRenderer mapScreen, Camera sourceCamera, Vector3 focus, bool insideFactory, bool inShipRoom)
        {
            _radarCamera.transform.SetPositionAndRotation(
                new Vector3(focus.x, focus.y + RadarCameraHeight, focus.z),
                sourceCamera.transform.rotation);

            _radarCamera.cullingMask = sourceCamera.cullingMask;
            _radarCamera.clearFlags = sourceCamera.clearFlags;
            _radarCamera.backgroundColor = sourceCamera.backgroundColor;
            _radarCamera.orthographic = sourceCamera.orthographic;
            _radarCamera.orthographicSize = Mathf.Max(1f, sourceCamera.orthographicSize / Mathf.Max(0.1f, _radarZoom));
            _radarCamera.fieldOfView = sourceCamera.fieldOfView;

            if (inShipRoom)
            {
                _radarCamera.nearClipPlane = -0.96f;
                _radarCamera.farClipPlane = 7.52f;
            }
            else if (!insideFactory)
            {
                float near = mapScreen != null ? mapScreen.cameraNearPlane : sourceCamera.nearClipPlane;
                float far = mapScreen != null ? mapScreen.cameraFarPlane : sourceCamera.farClipPlane;
                _radarCamera.nearClipPlane = near - 18f;
                _radarCamera.farClipPlane = far + 18f;
            }
            else
            {
                _radarCamera.nearClipPlane = mapScreen != null ? mapScreen.cameraNearPlane : sourceCamera.nearClipPlane;
                _radarCamera.farClipPlane = mapScreen != null ? mapScreen.cameraFarPlane : sourceCamera.farClipPlane;
            }
        }

        // A miss waits ContourMapRetrySeconds before the next tag search.
        private static GameObject ResolveContourMap(ManualCameraRenderer mapScreen)
        {
            if (mapScreen != null && mapScreen.contourMap == null && Time.unscaledTime < _contourMapRetryAt)
                return null;

            GameObject contour = VanillaMapUiCapture.ResolveContourMap(mapScreen);
            if (contour == null && mapScreen != null)
                _contourMapRetryAt = Time.unscaledTime + ContourMapRetrySeconds;
            return contour;
        }

        private static EntranceTeleport[] ResolveRoundEntrances()
        {
            StartOfRound round = StartOfRound.Instance;
            // An empty result is never cached: the radar can be opened before the dungeon has
            // finished spawning its entrances, and that must not freeze an empty list in.
            if (_cachedEntrances != null && _cachedEntrances.Length > 0 && _cachedEntranceRound == round)
            {
                bool intact = true;
                for (int i = 0; i < _cachedEntrances.Length; i++)
                {
                    if (_cachedEntrances[i] == null)
                    {
                        intact = false;
                        break;
                    }
                }
                if (intact)
                    return _cachedEntrances;
            }

            _cachedEntranceRound = round;
            _cachedEntrances = UnityEngine.Object.FindObjectsOfType<EntranceTeleport>();
            return _cachedEntrances;
        }

        // Marker positions on Map/Markers, gathered per radar render and written into the pools.
        private static readonly List<Vector2> TeammateMarkers = new List<Vector2>(4);
        private static readonly List<Vector2> EntranceMarkers = new List<Vector2>(2);
        private static readonly List<Vector2> FireExitMarkers = new List<Vector2>(4);

        // MAP only: the local player turned to its heading, same-floor teammates, the main entrance
        // and the fire exits of the floor shown, projected through the radar camera. The templates
        // carry each marker's shape, size, colour and resting rotation.
        private static void UpdateRadarMarkers(PlayerControllerB player)
        {
            if (_view == null || _radarCamera == null || player == null)
                return;

            Rect layer = _view.Map.Markers.rect;
            bool hasPlayer = TryWorldToRadarPosition(layer, player.transform.position, out Vector2 playerPosition);
            IReadOnlyList<Gui.MarkerView> players = ShowList(_view.MapPlayers, hasPlayer ? 1 : 0);
            if (hasPlayer)
            {
                RectTransform rt = players[0].Rect;
                if (rt.anchoredPosition != playerPosition)
                    rt.anchoredPosition = playerPosition;
                Quaternion heading = Quaternion.Euler(0f, 0f, -player.transform.eulerAngles.y);
                if (rt.localRotation != heading)
                    rt.localRotation = heading;
            }

            TeammateMarkers.Clear();
            StartOfRound round = StartOfRound.Instance;
            if (round != null && round.allPlayerScripts != null)
            {
                for (int i = 0; i < round.allPlayerScripts.Length; i++)
                {
                    PlayerControllerB teammate = round.allPlayerScripts[i];
                    if (teammate == null || teammate == player || teammate.isPlayerDead || !teammate.isPlayerControlled || teammate.isInsideFactory != player.isInsideFactory)
                        continue;
                    if (TryWorldToRadarPosition(layer, teammate.transform.position, out Vector2 position))
                        TeammateMarkers.Add(position);
                }
            }

            EntranceMarkers.Clear();
            FireExitMarkers.Clear();
            EntranceTeleport[] entrances = ResolveRoundEntrances();
            bool wantEntranceToBuilding = !player.isInsideFactory;
            for (int i = 0; i < entrances.Length; i++)
            {
                EntranceTeleport entrance = entrances[i];
                if (entrance == null || entrance.isEntranceToBuilding != wantEntranceToBuilding)
                    continue;
                Vector3 pos = entrance.entrancePoint != null ? entrance.entrancePoint.position : entrance.transform.position;
                if (TryWorldToRadarPosition(layer, pos, out Vector2 position))
                    (entrance.entranceId == 0 ? EntranceMarkers : FireExitMarkers).Add(position);
            }

            PlaceRadarMarkers(_view.MapTeammates, TeammateMarkers);
            PlaceRadarMarkers(_view.MapEntrances, EntranceMarkers);
            PlaceRadarMarkers(_view.MapFireExits, FireExitMarkers);
        }

        private static void PlaceRadarMarkers(Gui.FieldTabletUiList<Gui.MarkerView> pool, List<Vector2> positions)
        {
            IReadOnlyList<Gui.MarkerView> markers = ShowList(pool, positions.Count);
            for (int i = 0; i < markers.Count; i++)
            {
                RectTransform rt = markers[i].Rect;
                if (rt.anchoredPosition != positions[i])
                    rt.anchoredPosition = positions[i];
            }
        }

        // A marker sits 0.25 m above its world point; layer is the marker layer's rect (the map box).
        private static bool TryWorldToRadarPosition(Rect layer, Vector3 worldPosition, out Vector2 anchoredPosition)
        {
            anchoredPosition = Vector2.zero;
            Vector3 viewport = _radarCamera.WorldToViewportPoint(worldPosition + Vector3.up * 0.25f);
            if (viewport.z < 0f || viewport.x < 0f || viewport.x > 1f || viewport.y < 0f || viewport.y > 1f)
                return false;

            anchoredPosition = new Vector2((viewport.x - 0.5f) * layer.width, (viewport.y - 0.5f) * layer.height);
            return true;
        }
    }
}
