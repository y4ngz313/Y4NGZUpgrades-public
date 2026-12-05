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
        private static void RenderActiveScreen(PlayerControllerB player)
        {
            if (_screenCanvasRoot == null || _view == null)
                return;

            float time = Time.unscaledTime;
            UpdateScanlines(time);
            RefreshDynamicScreenData(player);

            if (_mode == TabletScreenMode.Boot)
                RenderTabletBootView(player);
            else if (AimMachine.ShowsTarget)
                RenderTabletTargetView();
            else if (_mode == TabletScreenMode.Radar)
                RenderTabletRadarView(player);
            else if (_mode == TabletScreenMode.Drone)
                RenderTabletDroneView(player);
            else if (_mode == TabletScreenMode.Crew)
                RenderTabletCrewView();
            else if (_mode == TabletScreenMode.Ops || _mode == TabletScreenMode.Facility)
                RenderTabletListView();

            RenderTabBar();
            RenderLegend();
            RenderScreenTexture();
        }

        private static void RenderScreenTexture()
        {
            if (_screenCamera == null || _screenRenderTexture == null || _screenCanvasRoot == null)
                return;
            float time = Time.unscaledTime;
            if (!ShouldRenderScreenTexture(time))
                return;

            try
            {
                // F-TABLET-11: the global Canvas.ForceUpdateCanvases() used to run here at 30 Hz,
                // rebuilding layout for every canvas in the game - the vanilla HUD included - to
                // flush this one off-screen canvas. Scoped to the tablet's own rect instead, and
                // (#500) only when a write since the last render could have moved layout; the
                // canvas is re-rendered by the manual Render() below either way, since the
                // scanline, pulse and blink animate every frame.
                if (_screenLayoutDirty)
                {
                    _screenLayoutDirty = false;
                    RectTransform canvasRect = _screenCanvasRoot.transform as RectTransform;
                    if (canvasRect != null)
                        LayoutRebuilder.ForceRebuildLayoutImmediate(canvasRect);
                }
                RenderTexture previousActive = RenderTexture.active;
                RenderTexture previousTarget = _screenCamera.targetTexture;
                _screenCamera.targetTexture = _screenRenderTexture;
                _screenCamera.Render();
                RenderTexture.active = previousActive;
                _screenCamera.targetTexture = previousTarget;
                _screenRendersSinceRebind++;
                // #500: the very first render after an open runs before the canvas has ever been
                // built, so probing it reported black on a healthy screen. Probe the third render
                // after an open, RT rebuild or rig build, or the second once 0.2 s have passed
                // since the open; either way the canvas has been built and rendered before.
                if (!_screenRenderDiagnosticsLogged
                    && (_screenRendersSinceRebind >= ScreenProbeRenderIndex
                        || (_screenRendersSinceRebind >= 2 && time - _openedAt >= ScreenProbeMinSecondsAfterOpen)))
                {
                    _screenRenderDiagnosticsLogged = true;
                    float maxLuma = ProbeRenderTextureMaxLuma(_screenRenderTexture);
                    Plugin.Log?.LogInfo($"[Field Tablet] screen runtime v5 rendered rt={_screenRenderTexture.width}x{_screenRenderTexture.height} canvasActive={_screenCanvasRoot.activeInHierarchy} cameraLayer={ScreenRenderLayer} cameraEnabled={_screenCamera.enabled} rtMaxLuma={maxLuma:0.000}");
                    if (maxLuma <= 0.01f)
                        Plugin.Log?.LogWarning("[Field Tablet] screen RT probe came back black: the off-screen canvas is not reaching the render texture.");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug("[Field Tablet] screen render skipped: " + ex.Message);
            }
        }

        private static float ProbeRenderTextureMaxLuma(RenderTexture texture)
        {
            if (texture == null)
                return -1f;

            RenderTexture previous = RenderTexture.active;
            Texture2D probe = null;
            try
            {
                const int probeSize = 64;
                RenderTexture.active = texture;
                probe = new Texture2D(probeSize, probeSize, TextureFormat.RGBA32, false);
                probe.ReadPixels(new Rect((texture.width - probeSize) / 2f, (texture.height - probeSize) / 2f, probeSize, probeSize), 0, 0);
                probe.Apply(false);
                Color32[] pixels = probe.GetPixels32();
                byte max = 0;
                for (int i = 0; i < pixels.Length; i++)
                {
                    if (pixels[i].r > max) max = pixels[i].r;
                    if (pixels[i].g > max) max = pixels[i].g;
                    if (pixels[i].b > max) max = pixels[i].b;
                }
                return max / 255f;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogDebug("[Field Tablet] RT probe failed: " + ex.Message);
                return -1f;
            }
            finally
            {
                RenderTexture.active = previous;
                if (probe != null)
                    DestroyObject(probe);
            }
        }

        private static bool ShouldRenderScreenTexture(float time)
        {
            if (_hasRenderedScreenTexture && time < _nextScreenRenderAt)
                return false;

            _hasRenderedScreenTexture = true;
            _nextScreenRenderAt = time + ScreenRenderInterval;
            return true;
        }

        private static bool ShouldRefreshDynamicText(float time)
        {
            if (time < _nextDynamicTextRefreshAt)
                return false;

            _nextDynamicTextRefreshAt = time + TabletDynamicTextRefreshInterval;
            return true;
        }

        private static Color ResolveColor(FieldTabletColorRole role)
        {
            switch (role)
            {
                case FieldTabletColorRole.Green: return ScreenGreen;
                case FieldTabletColorRole.Dim: return ScreenDim;
                case FieldTabletColorRole.Amber: return ScreenAmber;
                case FieldTabletColorRole.Red: return ScreenRed;
                case FieldTabletColorRole.Cyan: return ScreenCyan;
                case FieldTabletColorRole.Panel: return ScreenPanel;
                default: throw new ArgumentOutOfRangeException(nameof(role), role, null);
            }
        }

        private static void SetTextIfChanged(TMP_Text target, string value)
        {
            if (target == null)
                return;

            value = value ?? string.Empty;
            if (CachedTextValues.TryGetValue(target, out string cached) && string.Equals(cached, value, StringComparison.Ordinal))
                return;
            if (!CachedTextValues.ContainsKey(target) && string.Equals(target.text, value, StringComparison.Ordinal))
            {
                CachedTextValues[target] = value;
                return;
            }

            target.text = value;
            CachedTextValues[target] = value;
            _screenLayoutDirty = true;
        }

        private static void SetActiveIfChanged(GameObject target, bool active)
        {
            if (target == null)
                return;
            if (CachedActiveStates.TryGetValue(target, out bool cached) && cached == active)
                return;
            if (!CachedActiveStates.ContainsKey(target) && target.activeSelf == active)
            {
                CachedActiveStates[target] = active;
                return;
            }

            target.SetActive(active);
            CachedActiveStates[target] = active;
            _screenLayoutDirty = true;
        }

        private static void SetEnabledIfChanged(Behaviour target, bool enabled)
        {
            if (target != null && target.enabled != enabled)
                target.enabled = enabled;
        }

        private static void SetFontStyleIfChanged(TMP_Text target, FontStyles value)
        {
            if (target == null)
                return;
            if (CachedFontStyles.TryGetValue(target, out FontStyles cached) && cached == value)
                return;
            if (!CachedFontStyles.ContainsKey(target) && target.fontStyle == value)
            {
                CachedFontStyles[target] = value;
                return;
            }

            target.fontStyle = value;
            CachedFontStyles[target] = value;
            _screenLayoutDirty = true;
        }

        private static void ClearUiWriteCaches()
        {
            CachedTextValues.Clear();
            CachedFontStyles.Clear();
            CachedActiveStates.Clear();
            _infoLineApplied = false;
            ClearColorWriteCaches();
        }

        private static void ResetDynamicTextState()
        {
            _nextDynamicTextRefreshAt = 0f;
            MainframeRows.Clear();
            CrewRows.Clear();
            CommandRows.Clear();
            FormattedStashCodes.Clear();
            Array.Clear(_crewMembers, 0, _crewMembers.Length);
            Array.Clear(_cameraEntries, 0, _cameraEntries.Length);
            CameraLabels.Clear();
            StashCodeLabels.Clear();
        }

        // Crt/Rolling sweeps the screen and flickers; the eight static lines are authored.
        private static void UpdateScanlines(float time)
        {
            if (_view == null)
                return;

            Gui.CrtView crt = _view.Crt;
            float y = Mathf.Lerp(-FieldTabletLayout.ScreenHeight * 0.52f, FieldTabletLayout.ScreenHeight * 0.52f, Mathf.Repeat(time * 0.18f, 1f));
            Vector2 position = new Vector2(0f, y);
            if (crt.Rolling.anchoredPosition != position)
                crt.Rolling.anchoredPosition = position;
            float flicker = Mathf.Lerp(RollingAlphaMin, RollingAlphaMax, Mathf.PerlinNoise(time * 2.7f, 0.33f));
            SetColorIfChanged(crt.RollingImage, new Color(ScreenGreen.r, ScreenGreen.g, ScreenGreen.b, flicker));
        }

        internal static void SetDronePointerReticle(bool show, Color color, float flashSeconds = 0f, string label = null, string keyLabel = null)
        {
            _dronePointerReticle.Show = show;
            _dronePointerReticle.Color = color;
            _dronePointerReticle.Size = WorldReticleBasePixels;
            _dronePointerReticle.FlashUntil = show && flashSeconds > 0f ? Time.unscaledTime + flashSeconds : (show ? _dronePointerReticle.FlashUntil : 0f);
            _dronePointerReticle.Label = show ? label ?? string.Empty : string.Empty;
            _dronePointerReticle.KeyLabel = show ? keyLabel ?? string.Empty : string.Empty;

            PlayerControllerB player = GameNetworkManager.Instance?.localPlayerController
                ?? StartOfRound.Instance?.localPlayerController;
            UpdateWorldReticle(player);
        }

        private static void UpdatePlayerCrosshair(PlayerControllerB player)
        {
            UpdateWorldReticle(player);
        }

        private static void UpdateWorldReticle(PlayerControllerB player)
        {
            Camera camera = player != null ? player.gameplayCamera : null;
            if (camera == null)
                camera = Camera.main;
            if (camera == null)
                return;

            WorldReticleRequest request = BuildWorldReticleRequest();
            EnsurePlayerCrosshair(camera);
            if (_playerReticleRoot == null)
                return;

            // #500: the components are cached when the reticle is built, and each property is
            // written only when its value moves.
            if (_playerReticleCanvas != null && !ReferenceEquals(_playerReticleCamera, camera))
            {
                _playerReticleCanvas.worldCamera = camera;
                _playerReticleCamera = camera;
            }

            bool show = request.Show;
            _worldReticleAlpha = Mathf.MoveTowards(_worldReticleAlpha, show ? 0.92f : 0f, Time.unscaledDeltaTime * 9f);
            bool visible = show || _worldReticleAlpha > 0.001f;
            SetActiveIfChanged(_playerReticleRoot, visible);

            if (_playerReticleGroup != null && _worldReticleAlpha != _playerReticleAppliedAlpha)
            {
                _playerReticleGroup.alpha = _worldReticleAlpha;
                _playerReticleAppliedAlpha = _worldReticleAlpha;
            }

            // An inactive reticle draws nothing, and the frame that reactivates it runs everything
            // below before it is drawn.
            if (!visible)
                return;

            Transform cameraTransform = camera.transform;
            _playerReticleRoot.transform.SetPositionAndRotation(
                cameraTransform.position + cameraTransform.forward * WorldReticleDistance,
                Quaternion.LookRotation(cameraTransform.forward, cameraTransform.up));

            float flashPulse = request.FlashUntil > Time.unscaledTime
                ? 1f + 0.16f * Mathf.Sin(Time.unscaledTime * 46f)
                : 1f;
            float size = Mathf.Max(1f, request.Size <= 0f ? WorldReticleBasePixels : request.Size) * flashPulse;
            RectTransform root = _playerReticleRect;
            if (root != null)
            {
                if (size != _playerReticleAppliedSize)
                {
                    root.sizeDelta = new Vector2(size, size);
                    _playerReticleAppliedSize = size;
                }
                float pixels = Mathf.Max(1f, camera.pixelHeight);
                float worldHeight = 2f * WorldReticleDistance * Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad * 0.5f);
                float worldUnitsPerPixel = worldHeight / pixels;
                if (worldUnitsPerPixel != _playerReticleAppliedScale)
                {
                    root.localScale = Vector3.one * worldUnitsPerPixel;
                    _playerReticleAppliedScale = worldUnitsPerPixel;
                }
            }

            Color color = show ? request.Color : new Color(request.Color.r, request.Color.g, request.Color.b, 0f);
            for (int i = 0; i < PlayerReticleLines.Count; i++)
            {
                if (PlayerReticleLines[i] != null)
                    SetColorIfChanged(PlayerReticleLines[i], color);
            }

            if (_worldReticleLabel != null)
            {
                string label = show ? request.Label ?? string.Empty : string.Empty;
                bool showLabel = show && !string.IsNullOrWhiteSpace(label);
                SetActiveIfChanged(_worldReticleLabel.gameObject, showLabel || _worldReticleAlpha > 0.001f);
                SetTextIfChanged(_worldReticleLabel, label);
                SetColorIfChanged(_worldReticleLabel, showLabel ? color : new Color(color.r, color.g, color.b, 0f));
            }

            if (_worldReticleKeyLabel != null)
            {
                string keyLabel = show ? request.KeyLabel ?? string.Empty : string.Empty;
                bool showKey = show && !string.IsNullOrWhiteSpace(keyLabel);
                SetActiveIfChanged(_worldReticleKeyLabel.gameObject, showKey || _worldReticleAlpha > 0.001f);
                SetTextIfChanged(_worldReticleKeyLabel, keyLabel);
                SetColorIfChanged(_worldReticleKeyLabel, showKey ? color : new Color(color.r, color.g, color.b, 0f));
            }
        }

        private static WorldReticleRequest BuildWorldReticleRequest()
        {
            // #806: the aimed tablet target has priority over the drone pointer, from the target
            // plan: its word below, the primary key above when holding or splicing would act. It
            // hides during HandBack, once the aim has left the target.
            if (FieldOperationsTabletPatch.IsTabletActive
                && AimMachine.ShowsTarget
                && AimMachine.Phase != FieldTabletAimPhase.HandBack)
            {
                return new WorldReticleRequest
                {
                    Show = true,
                    Color = ScreenAmber,
                    Size = WorldReticleBasePixels,
                    FlashUntil = 0f,
                    Label = _targetScreen.WorldWord,
                    KeyLabel = _targetScreen.WorldShowKey ? FieldOperationsTabletPatch.TabletWorldKey : null
                };
            }

            if (_dronePointerReticle.Show)
                return _dronePointerReticle;

            return new WorldReticleRequest
            {
                Show = false,
                Color = ScreenAmber,
                Size = 30f,
                FlashUntil = 0f,
                Label = string.Empty,
                KeyLabel = string.Empty
            };
        }
    }
}
