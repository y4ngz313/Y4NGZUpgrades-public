using System;
using GameNetcodeStuff;
using UnityEngine;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// What the Command Net minimap and the Field Tablet radar share when they render the vanilla map
    /// camera a second time: the floor point under the player the camera centres on, hiding the
    /// vanilla map screen UI that render must not draw, putting it back afterwards, and finding the
    /// moon's contour map.
    /// </summary>
    internal static class VanillaMapUiCapture
    {
        private const string ContourMapTag = "TerrainContourMap";
        private static bool _contourTagFailureLogged;

        /// <summary>The enabled or active state of each vanilla map UI element before it was hidden.</summary>
        internal struct VanillaMapUiState
        {
            public bool MapScreenPlayerNameEnabled;
            public bool MapScreenPlayerNameBgEnabled;
            public bool HeadMountedCamUiEnabled;
            public bool LocalPlayerPlaceholderEnabled;
            public bool CompassRoseEnabled;
            public bool ShipArrowUiActive;
            public bool ShipIconActive;
            public bool LostSignalUiActive;
            public bool ExitLineEnabled;
        }

        /// <summary>The floor up to 5 m under the player, 6 cm up; the player's position when no floor is hit.</summary>
        internal static Vector3 ResolveMapFocus(PlayerControllerB player)
        {
            Vector3 focus = player.transform.position;
            int mask = StartOfRound.Instance != null ? StartOfRound.Instance.collidersAndRoomMask : ~0;
            if (Physics.Raycast(player.transform.position + Vector3.up * 0.1f, Vector3.down, out RaycastHit hit, 5f, mask, QueryTriggerInteraction.Ignore))
                focus = hit.point + Vector3.up * 0.06f;
            return focus;
        }

        internal static VanillaMapUiState HideVanillaMapUi(ManualCameraRenderer mapScreen)
        {
            VanillaMapUiState state = new VanillaMapUiState();
            StartOfRound round = StartOfRound.Instance;

            if (round != null)
            {
                if (round.mapScreenPlayerName != null)
                {
                    state.MapScreenPlayerNameEnabled = round.mapScreenPlayerName.enabled;
                    round.mapScreenPlayerName.enabled = false;
                }

                if (round.mapScreenPlayerNameBG != null)
                {
                    state.MapScreenPlayerNameBgEnabled = round.mapScreenPlayerNameBG.enabled;
                    round.mapScreenPlayerNameBG.enabled = false;
                }
            }

            if (mapScreen == null)
                return state;

            if (mapScreen.headMountedCamUI != null)
            {
                state.HeadMountedCamUiEnabled = mapScreen.headMountedCamUI.enabled;
                mapScreen.headMountedCamUI.enabled = false;
            }

            if (mapScreen.localPlayerPlaceholder != null)
            {
                state.LocalPlayerPlaceholderEnabled = mapScreen.localPlayerPlaceholder.enabled;
                mapScreen.localPlayerPlaceholder.enabled = false;
            }

            if (mapScreen.compassRose != null)
            {
                state.CompassRoseEnabled = mapScreen.compassRose.enabled;
                mapScreen.compassRose.enabled = false;
            }

            if (mapScreen.shipArrowUI != null)
            {
                state.ShipArrowUiActive = mapScreen.shipArrowUI.activeSelf;
                mapScreen.shipArrowUI.SetActive(false);
            }

            if (mapScreen.shipIcon != null)
            {
                state.ShipIconActive = mapScreen.shipIcon.activeSelf;
                mapScreen.shipIcon.SetActive(false);
            }

            if (mapScreen.LostSignalUI != null)
            {
                state.LostSignalUiActive = mapScreen.LostSignalUI.activeSelf;
                mapScreen.LostSignalUI.SetActive(false);
            }

            if (mapScreen.lineFromRadarTargetToExit != null)
            {
                state.ExitLineEnabled = mapScreen.lineFromRadarTargetToExit.enabled;
                mapScreen.lineFromRadarTargetToExit.enabled = false;
            }

            return state;
        }

        internal static void RestoreVanillaMapUi(ManualCameraRenderer mapScreen, in VanillaMapUiState state)
        {
            StartOfRound round = StartOfRound.Instance;
            if (round != null)
            {
                if (round.mapScreenPlayerName != null)
                    round.mapScreenPlayerName.enabled = state.MapScreenPlayerNameEnabled;
                if (round.mapScreenPlayerNameBG != null)
                    round.mapScreenPlayerNameBG.enabled = state.MapScreenPlayerNameBgEnabled;
            }

            if (mapScreen == null)
                return;

            if (mapScreen.headMountedCamUI != null)
                mapScreen.headMountedCamUI.enabled = state.HeadMountedCamUiEnabled;
            if (mapScreen.localPlayerPlaceholder != null)
                mapScreen.localPlayerPlaceholder.enabled = state.LocalPlayerPlaceholderEnabled;
            if (mapScreen.compassRose != null)
                mapScreen.compassRose.enabled = state.CompassRoseEnabled;
            if (mapScreen.shipArrowUI != null)
                mapScreen.shipArrowUI.SetActive(state.ShipArrowUiActive);
            if (mapScreen.shipIcon != null)
                mapScreen.shipIcon.SetActive(state.ShipIconActive);
            if (mapScreen.LostSignalUI != null)
                mapScreen.LostSignalUI.SetActive(state.LostSignalUiActive);
            if (mapScreen.lineFromRadarTargetToExit != null)
                mapScreen.lineFromRadarTargetToExit.enabled = state.ExitLineEnabled;
        }

        /// <summary>
        /// The map screen's contour map, else a search by its tag that stores a find on the map
        /// screen. Null when the scene has none.
        /// </summary>
        internal static GameObject ResolveContourMap(ManualCameraRenderer mapScreen)
        {
            if (mapScreen == null)
                return null;
            if (mapScreen.contourMap != null)
                return mapScreen.contourMap;

            GameObject contour;
            try
            {
                contour = GameObject.FindGameObjectWithTag(ContourMapTag);
            }
            catch (Exception ex)
            {
                // Unity throws here when the tag is not defined; vanilla's own map screen searches
                // the same tag unguarded, so a throw means the game changed.
                if (!_contourTagFailureLogged)
                {
                    _contourTagFailureLogged = true;
                    Plugin.Log?.LogWarning("[Y4NGZUpgrades.MapCapture] contour map search failed for tag "
                        + ContourMapTag + "; the Command Net minimap and Field Tablet radar draw without the moon contour; "
                        + "check that the game still defines that tag.");
                    Plugin.Log?.LogDebug("[Y4NGZUpgrades.MapCapture] contour map search: " + ex);
                }

                return null;
            }

            if (contour != null)
                mapScreen.contourMap = contour;
            return contour;
        }
    }
}
