using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Y4NGZUpgrades.Gui;
using static Y4NGZUpgrades.Patches.TerminalUiKit;

namespace Y4NGZUpgrades.Patches
{
    // #806 (S6b): the tablet screen is one instance of the authored FieldTabletScreen prefab
    // (y4ngz-field-tablet-ui.bundle), bound to the pure plans through FieldTabletScreenView. The
    // prefab owns the layout; the runtime shows one body part per screen, writes plan text and role
    // colours, and grows the prefab's template lists. Every write sits behind a change guard.
    internal static partial class FieldTabletScreenRuntime
    {
        // The only translucent tints the runtime writes, and the rolling CRT line's flicker range. From
        // the contract (runtime-assets/source/field-tablet-ui/Editor/contract.tsv, Y4NGZFieldTabletUiAuthor
        // .Overlay; alphas linear-corrected per D38): Idle is ScreenDim@0.31 (an idle tab line, a refused
        // key cap), Empty is ScreenDim@0.10 (an unlit drone segment). The flicker is the code-built
        // screen's 0.17..0.28 through the same correction.
        private static readonly Color IdleTint = new Color(ScreenDim.r, ScreenDim.g, ScreenDim.b, 0.31f);
        private static readonly Color EmptyTint = new Color(ScreenDim.r, ScreenDim.g, ScreenDim.b, 0.10f);
        // The picture tints are the old code-built screen's wash, kept by Lawson's look call (S6b phase 2,
        // 2026-11-10): an exception to the six-role colour rule (C9). Written once at build.
        private static readonly Color MapPictureTint = new Color(0.62f, 1f, 0.66f, 0.9f);
        private static readonly Color FeedPictureTint = new Color(0.55f, 1f, 0.75f, 0.85f);
        private const float RollingAlphaMin = 0.034f;
        private const float RollingAlphaMax = 0.069f;
        // Bundle missing: how often the sound-only path looks for the prop while it has none.
        private const float AudioPropLookupRetrySeconds = 0.1f;
        private const string BootTitleText = "Y4NGZ INDUSTRIES";

        // The prefab part a screen shows beside Header, Legend and Crt. FACILITY shows List as well.
        private enum ScreenBody : byte { None, Boot, Map, List, Crew, Facility, Drone, Target }

        // The view of the live instance: built with the rig, dropped with it.
        private static FieldTabletScreenView _view;
        // The font applied to the instance and to every clone its lists make; null keeps the
        // bundle's placeholder font. The delegate is cached so pool growth allocates no closure.
        private static TMP_FontAsset _screenFont;
        private static readonly Action<GameObject> PrepareCloneAction = PrepareClone;
        private static readonly List<TMP_Text> FontTargets = new List<TMP_Text>();
        // Bundle missing: no screen is built, but the tablet sounds still bind to the prop.
        private static Transform _audioOnlyProp;
        private static float _audioOnlyPropRetryAt;
        // Applied state: the shown body part, the tab set the plates were filled for, the lit plate
        // and the legend array last laid out (the plan caches one array per state and labels).
        private static ScreenBody _appliedBody;
        private static FieldTabletTab[] _appliedTabs;
        private static IReadOnlyList<TabPlateView> _tabPlates;
        private static int _appliedLitTab = -1;
        private static FieldTabletLegendEntry[] _appliedLegend;

        // Called by EnsureScreenRig after the bundle gate passed, so the prefab is loaded.
        private static void BuildScreenView(RectTransform canvasRect)
        {
            GameObject instance = UnityEngine.Object.Instantiate(FieldTabletUiBundle.Prefab(FieldTabletUiPaths.Screen.Address), canvasRect, false);
            // The prefab root is authored at the canvas size (1844 x 1280); stretch it so it always fills.
            RectTransform rect = (RectTransform)instance.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            rect.localScale = Vector3.one;

            TMP_FontAsset font = ResolveFont();
            if (font != null)
            {
                ProbeEllipsisGlyph(font);
                _screenFont = font;
                ApplyScreenFont(instance);
            }
            else
            {
                _screenFont = null;
                Plugin.Log?.LogDebug("[Field Tablet] screen font did not resolve; the screen keeps the bundle's placeholder font.");
            }
            _view = new FieldTabletScreenView(instance.transform, PrepareCloneAction);
            _view.Map.Picture.color = MapPictureTint;
            _view.Drone.FeedPicture.color = FeedPictureTint;
            _appliedBody = ScreenBody.None;
        }

        // Construction and pool growth only. Cut text keeps its authored mode unless the font lacks
        // U+2026, where TMP's Ellipsis has no glyph: that text truncates, as the code-built screen did.
        private static void ApplyScreenFont(GameObject root)
        {
            root.GetComponentsInChildren(true, FontTargets);
            for (int i = 0; i < FontTargets.Count; i++)
            {
                TMP_Text text = FontTargets[i];
                text.font = _screenFont;
                if (!_ellipsisGlyphSupported && text.overflowMode == TextOverflowModes.Ellipsis)
                    text.overflowMode = TextOverflowModes.Truncate;
            }
            FontTargets.Clear();
            _screenLayoutDirty = true;
        }

        private static void PrepareClone(GameObject clone)
        {
            if (_screenFont != null)
                ApplyScreenFont(clone);
        }

        // An instance destroyed under a live rig (anything but Destroy) makes EnsureScreenOverlay
        // rebuild rig, instance and view together, so the view never outlives its instance.
        private static bool ScreenInstanceLost() => _view != null && _view.Root == null;

        private static void DestroyScreenRig()
        {
            DestroyObject(_screenRigRoot);
            _screenRigRoot = null;
            _screenCanvasRoot = null;
            _screenCamera = null;
            _calibrationRoot = null;
            _calibrationOffsetReadout = null;
            _calibrationSizeReadout = null;
            DropScreenView();
        }

        private static void DropScreenView()
        {
            _view = null;
            _screenFont = null;
            _appliedBody = ScreenBody.None;
            _nextDynamicTextRefreshAt = 0f;
            _appliedTabs = null;
            _tabPlates = null;
            _appliedLitTab = -1;
            _appliedLegend = null;
            ClearUiWriteCaches();
        }

        // Bundle missing or incomplete (logged once by FieldTabletUiBundle): no screen, no quads, no
        // log here; only the tablet sounds bind, to the prop, looked up at most every 0.1 s while absent.
        private static void BindAudioOnly(PlayerControllerB player)
        {
            if (_audioOnlyProp == null)
            {
                float now = Time.unscaledTime;
                if (now < _audioOnlyPropRetryAt)
                    return;
                _audioOnlyPropRetryAt = now + AudioPropLookupRetrySeconds;
                _audioOnlyProp = FindTabletProp(player);
                if (_audioOnlyProp == null)
                    return;
            }
            FieldTabletAudio.BindTo(_audioOnlyProp, player != null ? player.itemAudio : null);
        }

        // The gate closed after a screen was built (the bundle lost its prefab mid-session): the quads and
        // the rig with its instance go, so the tablet's own screen stays dark instead of showing a stranded
        // render texture. A no-op once nothing is left, so it costs nothing per frame afterwards.
        private static void DropScreenWithoutBundle()
        {
            if (ReferenceEquals(_screenRigRoot, null) && ReferenceEquals(_screenQuad, null)
                && ReferenceEquals(_bodyScreenQuad, null))
                return;

            DestroyObject(_screenQuad);
            DestroyObject(_screenQuadBack);
            _screenQuad = null;
            _screenQuadBack = null;
            DestroyBodyScreenQuads();
            DestroyScreenRig();
        }

        // Exactly one body part beside Header, Legend and Crt; Header hides only on the boot screen.
        private static void ShowBody(ScreenBody body)
        {
            if (body == _appliedBody)
                return;
            _appliedBody = body;
            FieldTabletScreenView view = _view;
            SetActiveIfChanged(view.Boot.Boot.gameObject, body == ScreenBody.Boot);
            SetActiveIfChanged(view.Header.Header, body != ScreenBody.Boot);
            SetActiveIfChanged(view.Map.Map, body == ScreenBody.Map);
            SetActiveIfChanged(view.List, body == ScreenBody.List || body == ScreenBody.Facility);
            SetActiveIfChanged(view.Crew, body == ScreenBody.Crew);
            SetActiveIfChanged(view.Facility.Facility, body == ScreenBody.Facility);
            SetActiveIfChanged(view.Drone.Drone, body == ScreenBody.Drone);
            SetActiveIfChanged(view.Target.Target, body == ScreenBody.Target);
        }

        // A template list's clone count changes layout like any other active-state write.
        private static IReadOnlyList<T> ShowList<T>(FieldTabletUiList<T> list, int count) where T : PlayerMenuView
        {
            if (list.Count != count)
                _screenLayoutDirty = true;
            return list.Show(count);
        }

        // The legend is laid out again only when the plan hands back a different array: a state,
        // seconds or rebind change. Arrow keys draw one triangle and no label; other keys draw the
        // plan's cap label. A refused entry draws its caps in the idle tint.
        private static void RenderLegend()
        {
            FieldTabletLegendEntry[] legend = FieldOperationsTabletPatch.TabletLegend(PromptState, PromptSeconds);
            if (ReferenceEquals(legend, _appliedLegend))
                return;
            _appliedLegend = legend;

            IReadOnlyList<LegendEntryView> entries = ShowList(_view.LegendEntries, legend.Length);
            for (int e = 0; e < entries.Count; e++)
            {
                FieldTabletLegendEntry entry = legend[e];
                LegendEntryView view = entries[e];
                string[] keys = entry.Keys ?? Array.Empty<string>();
                bool refused = FieldTabletLegendRules.CapRefused(entry.Kind);
                IReadOnlyList<KeyCapView> caps = view.CapList.Show(keys.Length);
                for (int k = 0; k < caps.Count; k++)
                    RenderKeyCap(caps[k], keys[k], refused);
                SetActiveIfChanged(view.Word.gameObject, true);
                SetTextIfChanged(view.Word, entry.Word);
                SetColorIfChanged(view.Word, ResolveColor(entry.WordRole));
            }
            FitLegend(entries);
        }

        private static void RenderKeyCap(KeyCapView cap, string key, bool refused)
        {
            bool arrow = FieldTabletPromptLabels.IsArrow(key);
            SetActiveIfChanged(cap.Up, arrow && key == "UP");
            SetActiveIfChanged(cap.Down, arrow && key == "DOWN");
            SetActiveIfChanged(cap.Left, arrow && key == "LEFT");
            SetActiveIfChanged(cap.Right, arrow && key == "RIGHT");
            SetTextIfChanged(cap.Label, arrow ? string.Empty : FieldTabletLegendRules.CapLabel(key));
            SetColorIfChanged(cap.RootImage, refused ? IdleTint : ScreenGreen);
        }

        // The contract's fit rule: while the entries are wider than the legend box, the right-most
        // word still shown hides; keys always stay (the box's RectMask2D clips anything left over).
        private static void FitLegend(IReadOnlyList<LegendEntryView> entries)
        {
            RectTransform legend = _view.Legend.Legend;
            LayoutRebuilder.ForceRebuildLayoutImmediate(legend);
            float width = legend.rect.width + 0.01f;
            for (int e = entries.Count - 1; e >= 0 && LayoutUtility.GetPreferredWidth(legend) > width; e--)
            {
                SetActiveIfChanged(entries[e].Word.gameObject, false);
                LayoutRebuilder.ForceRebuildLayoutImmediate(legend);
            }
            _screenLayoutDirty = true;
        }
    }
}
