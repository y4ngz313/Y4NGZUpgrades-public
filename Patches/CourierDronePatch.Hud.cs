using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Y4NGZUpgrades.Upgrades;
using static Y4NGZUpgrades.Patches.TerminalUiKit;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// #782: the Courier Drone pilot HUD, on the local pilot's machine only: built by
    /// ActivateManualCamera, ticked by TickManualControl, destroyed by StopManualControl. The layout
    /// is the approved slice-D mock in 1920x1080 reference units (y down from the anchor in the
    /// builders below); the look is the Field Operations tablet's terminal screen (TerminalUiKit
    /// palette, vanilla's 3270 HUD font borrowed from HUDManager.controlTipLines). The tick allocates
    /// nothing in steady state: every number is a string from a table built with the first HUD,
    /// every write sits behind a change guard, and the groups that move every frame (heading tape,
    /// ALT and PITCH tapes, reticle, cue plates) sit in nested canvases so they never re-batch the
    /// static panels.
    /// </summary>
    internal static partial class CourierDronePatch
    {
        private const string MANUAL_HUD_ROOT_NAME = "Y4NGZ_CourierDroneManualHUD";
        private const int MANUAL_HUD_SORTING_ORDER = 32000;
        private const float MANUAL_HUD_LIFT_PROBE_INTERVAL = 0.2f;
        private const int MANUAL_HUD_LIFT_PROBE_CAPACITY = 128;
        private const float MANUAL_HUD_BOOT_SYNC_PROGRESS = 0.58f;
        private const float MANUAL_HUD_RING_DIAMETER = 124f;
        private const int MANUAL_HUD_TAPE_SOFTNESS = 60;
        private const float MANUAL_HUD_RETICLE_HALF = 34f;
        private const float MANUAL_HUD_RETICLE_LIFT_HALF = 44f;
        private const float MANUAL_HUD_CUE_FIRST_TOP = 96f;
        private const float MANUAL_HUD_CUE_SECOND_TOP = 138f;
        private const int MANUAL_HUD_MAX_ALTITUDE_TENTHS = 300;
        private const int MANUAL_HUD_MAX_PITCH = 60;
        private const int MANUAL_HUD_PITCH_LABEL_SPAN = 9;
        private const int MANUAL_HUD_MAX_FLAME_TENTHS = 600;
        private const int MANUAL_HUD_MAX_FLAME_SECONDS = 60;
        private const int MANUAL_HUD_MAX_INTEGER = 64;
        // A float cache value no real reading is within an epsilon of, so the first tick writes.
        private const float MANUAL_HUD_UNSET = -100000f;

        private static readonly Vector2 ManualHudCenter = new Vector2(0.5f, 0.5f);
        private static readonly Vector2 ManualHudTopLeft = new Vector2(0f, 1f);
        private static readonly Vector2 ManualHudTopCenter = new Vector2(0.5f, 1f);
        private static readonly Vector2 ManualHudLeftMiddle = new Vector2(0f, 0.5f);

        private static readonly string[] ManualHudHeadingLabels =
        {
            "N", "030", "060", "E", "120", "150", "S", "210", "240", "W", "300", "330"
        };

        private static ManualHudView _manualHud;

        // Display strings, built once with the first HUD and never rebuilt.
        private static string[] _manualHudHeadingTexts;
        private static string[] _manualHudPitchTexts;
        private static string[] _manualHudPitchLabels;
        private static string[] _manualHudAltitudeTexts;
        private static string[] _manualHudFlameTenthTexts;
        private static string[] _manualHudFlameSecondTexts;
        private static string[] _manualHudHealthTexts;
        private static string[] _manualHudCargoTexts;
        private static string[] _manualHudIntegerTexts;

        private static readonly Collider[] ManualLiftProbeHits = new Collider[MANUAL_HUD_LIFT_PROBE_CAPACITY];
        private static int _manualLiftProbeMask;

        private enum ManualHudTapeKind
        {
            Heading,
            Altitude,
            Pitch
        }

        /// <summary>
        /// Every reference and change cache of one HUD. DestroyManualHud drops the whole view, so the
        /// next link starts with every cache unset and rebuilds cleanly.
        /// </summary>
        private sealed class ManualHudView
        {
            internal GameObject Root;
            internal bool Ready;

            internal TextMeshProUGUI ZoneValue;
            internal int ZoneInside = int.MinValue;

            internal readonly List<Image> HpSegments = new List<Image>(10);
            internal readonly List<Image> CargoSegments = new List<Image>(10);
            internal TextMeshProUGUI HpValue;
            internal TextMeshProUGUI CargoValue;
            internal TextMeshProUGUI ItemsValue;
            internal TextMeshProUGUI HullCritical;
            internal int Health = int.MinValue;
            internal int HealthCritical = int.MinValue;
            internal int CargoPounds = int.MinValue;
            internal int CargoLit = int.MinValue;
            internal int ItemCount = int.MinValue;

            internal ManualHudTape HeadingTape;
            internal TextMeshProUGUI HeadingReadout;
            internal float Heading = MANUAL_HUD_UNSET;
            internal int HeadingShown = int.MinValue;

            internal ManualHudTape AltTape;
            internal TextMeshProUGUI AltReadout;
            internal float Altitude = MANUAL_HUD_UNSET;
            internal int AltitudeShown = int.MinValue;

            internal ManualHudTape PitchTape;
            internal TextMeshProUGUI PitchReadout;
            internal float Pitch = MANUAL_HUD_UNSET;
            internal int PitchShown = int.MinValue;

            internal RectTransform ReticleBrackets;
            internal readonly List<Graphic> ReticleGraphics = new List<Graphic>(9);
            internal int ReticleLift = int.MinValue;
            internal Image RingReady;
            internal Image RingTrack;
            internal Image RingFill;
            internal int RingState = int.MinValue; // 0 hidden, 1 ready, 2 recharging
            internal float RingFillAmount = MANUAL_HUD_UNSET;

            internal ManualHudCue LiftCue;
            internal ManualHudCue FlameCue;
            internal bool FlameResolved;
            internal ManualFlameStatus FlameStatus;
            internal int FlameValue;
            internal float NextLiftProbeAt;
            internal GrabbableObject LiftTarget;
            internal GrabbableObject LiftCueItem;
            internal bool LiftCueDirty = true;
            internal string LiftCuePrefix = string.Empty;
            // The composed lift cue per Item, so a name is upper-cased once per Item.
            internal readonly Dictionary<Item, string> LiftCueTexts = new Dictionary<Item, string>();

            internal RectTransform ControlStrip;
            internal readonly List<ManualHudControlEntry> ControlEntries = new List<ManualHudControlEntry>(6);
            internal bool LegendBuilt;
            internal FieldTabletPromptLabels LegendLabels;

            internal GameObject BootRoot;
            internal RectTransform BootFill;
            internal RectTransform BootScanline;
            internal TextMeshProUGUI BootPhase;
            internal TextMeshProUGUI BootHint;
            internal int BootShown = int.MinValue;
            internal float BootProgress = MANUAL_HUD_UNSET;
            internal int BootPhaseShown = int.MinValue;
        }

        private sealed class ManualHudCue
        {
            internal GameObject Root;
            internal RectTransform Rect;
            internal TextMeshProUGUI Label;
            internal string Shown;
            internal bool Active;
        }

        private sealed class ManualHudControlEntry
        {
            internal RectTransform Cap;
            internal TextMeshProUGUI Key;
            internal TextMeshProUGUI Word;

            internal void SetActive(bool active)
            {
                if (Cap.gameObject.activeSelf != active)
                    Cap.gameObject.SetActive(active);
                if (Word.gameObject.activeSelf != active)
                    Word.gameObject.SetActive(active);
            }
        }

        /// <summary>
        /// A scrolling tape: a fixed pool of ticks and labels on one Content rect. A value change
        /// moves only Content; the pool is re-assigned (tick lengths, label texts and positions)
        /// only when the first tick index changes. Tick index k sits at value k * UnitsPerTick.
        /// </summary>
        private sealed class ManualHudTape
        {
            internal ManualHudTapeKind Kind;
            internal bool Horizontal;
            internal float PixelsPerUnit;
            internal float UnitsPerTick;
            internal float Spacing;
            internal float HalfWindowUnits;
            // The first tick index is rounded down to a multiple of Align; when Align is the major
            // period, every slot keeps its major/minor length for good.
            internal int Align;
            internal int MajorEvery;
            internal int LabelEvery;
            internal float CrossOffset;
            internal float LabelCross;
            internal Vector2 MajorSize;
            internal Vector2 MinorSize;
            internal RectTransform Content;
            internal RectTransform[] Ticks;
            internal int[] TickMajor;
            internal TextMeshProUGUI[] Labels;
            internal RectTransform[] LabelRects;
            internal int[] LabelIndex;
            internal int FirstTick = int.MinValue;

            internal void SetValue(float value)
            {
                int first = FloorDiv(Mathf.FloorToInt((value - HalfWindowUnits) / UnitsPerTick), Align) * Align;
                float along = first * Spacing - value * PixelsPerUnit;
                Content.anchoredPosition = Horizontal ? new Vector2(along, CrossOffset) : new Vector2(CrossOffset, along);
                if (first != FirstTick)
                    Relayout(first);
            }

            private void Relayout(int first)
            {
                FirstTick = first;
                for (int i = 0; i < Ticks.Length; i++)
                {
                    int major = PositiveMod(first + i, MajorEvery) == 0 ? 1 : 0;
                    if (major == TickMajor[i])
                        continue;
                    TickMajor[i] = major;
                    Ticks[i].sizeDelta = major == 1 ? MajorSize : MinorSize;
                }

                // Label index j lives in slot j mod pool size, so a step re-texts one slot only.
                int firstLabel = -FloorDiv(-first, LabelEvery);
                for (int m = 0; m < Labels.Length; m++)
                {
                    int labelIndex = firstLabel + m;
                    int slot = PositiveMod(labelIndex, Labels.Length);
                    float along = (labelIndex * LabelEvery - first) * Spacing;
                    LabelRects[slot].anchoredPosition = Horizontal ? new Vector2(along, LabelCross) : new Vector2(LabelCross, along);
                    if (labelIndex == LabelIndex[slot])
                        continue;

                    LabelIndex[slot] = labelIndex;
                    TextMeshProUGUI label = Labels[slot];
                    string text = ResolveManualHudTapeLabel(Kind, labelIndex, out bool cardinal);
                    if (text == null)
                    {
                        if (label.enabled)
                            label.enabled = false;
                        continue;
                    }

                    label.text = text;
                    if (Kind == ManualHudTapeKind.Heading)
                        label.color = cardinal ? ScreenGreen : ScreenDim;
                    if (!label.enabled)
                        label.enabled = true;
                }
            }
        }

        private static void CreateManualHud()
        {
            DestroyManualHud();
            EnsureManualHudStrings();

            GameObject root = new GameObject(MANUAL_HUD_ROOT_NAME);
            Canvas canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = MANUAL_HUD_SORTING_ORDER;
            CanvasScaler scaler = root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            // Expand: a 2560x1080 screen gets a 2560x1080 canvas, so nothing stretches and the
            // corner groups follow the corners. No GraphicRaycaster: nothing here takes a click.
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;

            // Published before the build so a throwing builder still leaves the root for
            // DestroyManualHud; UpdateManualHud waits for Ready.
            ManualHudView view = new ManualHudView { Root = root };
            _manualHud = view;
            RectTransform screen = canvas.GetComponent<RectTransform>();
            BuildManualHudFrameCorners(screen, "FrameCorners");
            BuildManualHudLinkPanel(view, screen);
            BuildManualHudVitalsPanel(view, screen);
            BuildManualHudHeadingTape(view, screen);
            BuildManualHudCenterGroups(view, screen);
            BuildManualHudControlStrip(view, screen);
            BuildManualHudBootOverlay(view, screen);
            view.Ready = true;
            UpdateManualHud();
        }

        // 1. Screen frame corners (mock draw_frame_corners); the boot overlay repeats them.
        private static void BuildManualHudFrameCorners(RectTransform parent, string name)
        {
            RectTransform frame = CreateManualHudFill(name, parent);
            BuildManualHudCornerBrackets(frame, 18f, 46f, 2f, ManualHudAlpha(ScreenGreen, 0.40f), null);
        }

        // 2. Link panel, top-left (mock draw_link_panel). Children run from the panel's top-left.
        private static void BuildManualHudLinkPanel(ManualHudView view, RectTransform screen)
        {
            RectTransform panel = CreateManualHudGroup("LinkPanel", screen, ManualHudTopLeft, ManualHudTopLeft, new Vector2(40f, -40f), new Vector2(430f, 128f));
            BuildManualHudPanelChrome(panel, 0.88f, 0.25f, 0.85f);
            AddManualHudText("Title", panel, ManualHudTopLeft, 22f, 18f, "COURIER DRONE", 32f, TextAlignmentOptions.Left, ScreenGreen, FontStyles.Bold, 8f);
            for (int i = 0; i < 3; i++)
            {
                float x = 372f + i * 9f;
                AddManualHudRect("LinkBar" + i, panel, ManualHudTopLeft, x, 44f - (10f + i * 6f), x + 6f, 44f, ScreenGreen);
            }

            AddManualHudText("StatusLabel", panel, ManualHudTopLeft, 22f, 64f, "STATUS", 22f, TextAlignmentOptions.Left, ScreenDim);
            AddManualHudText("StatusValue", panel, ManualHudTopLeft, 130f, 64f, "REMOTE LINK ACTIVE", 22f, TextAlignmentOptions.Left, ScreenGreen);
            AddManualHudText("ZoneLabel", panel, ManualHudTopLeft, 22f, 94f, "ZONE", 22f, TextAlignmentOptions.Left, ScreenDim);
            view.ZoneValue = AddManualHudText("ZoneValue", panel, ManualHudTopLeft, 130f, 94f, "EXTERIOR", 22f, TextAlignmentOptions.Left, ScreenGreen);
        }

        // 3. Vitals panel, top-right (mock draw_vitals_panel). Children run from the panel's
        // top-left; the right-aligned values end 22 inside its right edge.
        private static void BuildManualHudVitalsPanel(ManualHudView view, RectTransform screen)
        {
            const float valueRight = 478f;
            RectTransform panel = CreateManualHudGroup("VitalsPanel", screen, Vector2.one, Vector2.one, new Vector2(-40f, -40f), new Vector2(500f, 128f));
            BuildManualHudPanelChrome(panel, 0.88f, 0.25f, 0.85f);
            AddManualHudText("HpLabel", panel, ManualHudTopLeft, 22f, 20f, "HP", 22f, TextAlignmentOptions.Left, ScreenDim);
            BuildManualHudSegmentBar(panel, "HpBar", 20f, view.HpSegments);
            view.HpValue = AddManualHudText("HpValue", panel, ManualHudTopLeft, valueRight, 18f, string.Empty, 26f, TextAlignmentOptions.Right, ScreenGreen);
            AddManualHudText("CargoLabel", panel, ManualHudTopLeft, 22f, 58f, "CARGO", 22f, TextAlignmentOptions.Left, ScreenDim);
            BuildManualHudSegmentBar(panel, "CargoBar", 58f, view.CargoSegments);
            view.CargoValue = AddManualHudText("CargoValue", panel, ManualHudTopLeft, valueRight, 56f, string.Empty, 26f, TextAlignmentOptions.Right, ScreenGreen);
            AddManualHudText("ItemsLabel", panel, ManualHudTopLeft, 22f, 94f, "ITEMS", 22f, TextAlignmentOptions.Left, ScreenDim);
            view.ItemsValue = AddManualHudText("ItemsValue", panel, ManualHudTopLeft, 112f, 94f, string.Empty, 22f, TextAlignmentOptions.Left, ScreenGreen);
            view.HullCritical = AddManualHudText("HullCritical", panel, ManualHudTopLeft, valueRight, 94f, "HULL CRITICAL", 22f, TextAlignmentOptions.Right, ScreenRed);
            view.HullCritical.enabled = false;
        }

        // Ten segments over x 112..332 with 4 px gaps: the row is widened by the 2 px segment inset
        // on each side, so the outer segments end flush with the mock's bar.
        private static void BuildManualHudSegmentBar(RectTransform panel, string name, float top, List<Image> segments)
        {
            RectTransform bar = CreateManualHudGroup(name, panel, ManualHudTopLeft, ManualHudTopLeft, new Vector2(110f, -top), new Vector2(224f, 22f));
            BuildSegmentRow(bar, "Segments", 0f, 1f, 0f, 1f, 10, segments, 2f);
        }

        // 4. Heading tape, top-centre (mock draw_heading_tape). Children run from the strip's
        // top-centre: tick bottoms and baseline at 52, caret 54..64, readout box 64..98.
        private static void BuildManualHudHeadingTape(ManualHudView view, RectTransform screen)
        {
            RectTransform strip = CreateManualHudGroup("HeadingTape", screen, ManualHudTopCenter, ManualHudTopCenter, new Vector2(0f, -40f), new Vector2(600f, 54f));
            CreateImage("Background", strip, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, ManualHudAlpha(ScreenPanel, 0.70f));
            AddManualHudRect("Baseline", strip, ManualHudTopCenter, -300f, 52f, 300f, 54f, ManualHudAlpha(ScreenGreen, 0.35f));
            AddManualHudRect("Caret", strip, ManualHudTopCenter, -1f, 54f, 1f, 64f, ScreenGreen);
            // Window's mask clips the Live labels to the strip (0..54), so they never reach this box.
            RectTransform box = CreateManualHudGroup("ReadoutBox", strip, ManualHudTopCenter, ManualHudTopCenter, new Vector2(0f, -64f), new Vector2(92f, 34f));
            BuildManualHudPanelChrome(box, 1.00f, 0.25f, 0f);

            RectTransform live = CreateManualHudFill("Live", strip);
            live.gameObject.AddComponent<Canvas>();
            RectTransform window = CreateManualHudFill("Window", live);
            // The soft mask fades ticks and labels toward the ends, with no per-element alpha.
            window.gameObject.AddComponent<RectMask2D>().softness = new Vector2Int(MANUAL_HUD_TAPE_SOFTNESS, 0);
            RectTransform content = CreateManualHudGroup("Content", window, ManualHudTopCenter, ManualHudTopCenter, Vector2.zero, Vector2.zero);
            // 5 px per degree, a tick every 5 degrees (long on tens), a label every 30.
            view.HeadingTape = new ManualHudTape
            {
                Kind = ManualHudTapeKind.Heading,
                Horizontal = true,
                PixelsPerUnit = 5f,
                UnitsPerTick = 5f,
                HalfWindowUnits = 60f,
                Align = 2,
                MajorEvery = 2,
                LabelEvery = 6,
                CrossOffset = 0f,
                LabelCross = -18f,
                MajorSize = new Vector2(2f, 16f),
                MinorSize = new Vector2(2f, 8f),
                Content = content
            };
            BuildManualHudTapeElements(view.HeadingTape, 27, 7, new Vector2(0.5f, 0f), -52f, TextAlignmentOptions.Center, 20f);
            view.HeadingReadout = AddManualHudText("Readout", live, ManualHudTopCenter, 0f, 70f, string.Empty, 26f, TextAlignmentOptions.Center, ScreenGreen, width: 92f);
        }

        // 5-7. Reticle, ALT and PITCH tapes and cue plates, around the screen centre.
        private static void BuildManualHudCenterGroups(ManualHudView view, RectTransform screen)
        {
            RectTransform centre = CreateManualHudGroup("Centre", screen, ManualHudCenter, ManualHudCenter, Vector2.zero, Vector2.zero);
            BuildManualHudReticle(view, centre);
            // ALT: 60 px per metre, a tick every 0.25 m, a label every metre.
            view.AltTape = BuildManualHudVerticalTape(centre, "AltTape", -250f, -1f, "ALT", ManualHudTapeKind.Altitude, 60f, 0.25f, 1, 4, 4, 23, 8, out view.AltReadout);
            // PITCH: 5 px per degree, a tick every 5 degrees, a label every 10.
            view.PitchTape = BuildManualHudVerticalTape(centre, "PitchTape", 250f, 1f, "PITCH", ManualHudTapeKind.Pitch, 5f, 5f, 2, 2, 2, 15, 9, out view.PitchReadout);
            BuildManualHudCues(view, centre);
        }

        // 5. Reticle and flame ring (mock draw_reticle), children centred on the screen.
        private static void BuildManualHudReticle(ManualHudView view, RectTransform centre)
        {
            RectTransform reticle = CreateManualHudGroup("Reticle", centre, ManualHudCenter, ManualHudCenter, Vector2.zero, Vector2.zero);
            reticle.gameObject.AddComponent<Canvas>();
            float size = MANUAL_HUD_RETICLE_HALF * 2f;
            view.ReticleBrackets = CreateManualHudGroup("Brackets", reticle, ManualHudCenter, ManualHudCenter, Vector2.zero, new Vector2(size, size));
            BuildManualHudCornerBrackets(view.ReticleBrackets, 0f, 15f, 3f, ScreenGreen, view.ReticleGraphics);
            view.ReticleGraphics.Add(AddManualHudRect("Dot", reticle, ManualHudCenter, -2f, -2f, 2f, 2f, ScreenGreen));

            // Vanilla's hold-interaction meter art, borrowed once per build like TerminalUiKit's font:
            // CircleMeterFill (HUDManager.holdInteractionFillAmount.sprite) and CircleMeterOutline
            // (a sibling Image of it). A missing sprite disables that ring; nothing is generated.
            Sprite fillSprite = null;
            Sprite outlineSprite = null;
            HUDManager hud = HUDManager.Instance;
            Image holdFill = hud != null ? hud.holdInteractionFillAmount : null;
            if (holdFill != null)
            {
                fillSprite = holdFill.sprite;
                Transform holdParent = holdFill.transform.parent;
                if (holdParent != null)
                {
                    Image[] siblings = holdParent.GetComponentsInChildren<Image>(true);
                    for (int i = 0; i < siblings.Length; i++)
                    {
                        Sprite candidate = siblings[i].sprite;
                        if (candidate != null && candidate.name == "CircleMeterOutline")
                        {
                            outlineSprite = candidate;
                            break;
                        }
                    }
                }
            }

            view.RingReady = AddManualHudRing("RingReady", reticle, outlineSprite, ManualHudAlpha(ScreenGreen, 0.30f));
            view.RingTrack = AddManualHudRing("RingTrack", reticle, fillSprite, ManualHudAlpha(ScreenAmber, 0.18f));
            view.RingFill = AddManualHudRing("RingFill", reticle, fillSprite, ScreenAmber);
            view.RingFill.type = Image.Type.Filled;
            view.RingFill.fillMethod = Image.FillMethod.Radial360;
            view.RingFill.fillOrigin = (int)Image.Origin360.Top;
            view.RingFill.fillClockwise = true;
            view.RingFill.fillAmount = 0f;
            view.RingTrack.enabled = false;
            view.RingFill.enabled = false;
            // Ready and Track/Fill are enabled by UpdateManualHudFlame; a ring without art stays off.
            view.RingReady.gameObject.SetActive(outlineSprite != null);
            view.RingTrack.gameObject.SetActive(fillSprite != null);
            view.RingFill.gameObject.SetActive(fillSprite != null);
        }

        private static Image AddManualHudRing(string name, RectTransform parent, Sprite sprite, Color color)
        {
            float radius = MANUAL_HUD_RING_DIAMETER * 0.5f;
            Image ring = AddManualHudRect(name, parent, ManualHudCenter, -radius, -radius, radius, radius, color);
            ring.sprite = sprite;
            return ring;
        }

        // 6. One side tape (mock draw_vertical_tape) with its spine spineX from the screen centre
        // and its labels on side (-1 left for ALT, +1 right for PITCH); higher values are higher up.
        // Children run from the spine's centre.
        private static ManualHudTape BuildManualHudVerticalTape(
            RectTransform centre,
            string name,
            float spineX,
            float side,
            string title,
            ManualHudTapeKind kind,
            float pixelsPerUnit,
            float unitsPerTick,
            int align,
            int majorEvery,
            int labelEvery,
            int tickCount,
            int labelCount,
            out TextMeshProUGUI readout)
        {
            RectTransform tape = CreateManualHudGroup(name, centre, ManualHudCenter, ManualHudCenter, new Vector2(spineX, 0f), Vector2.zero);
            tape.gameObject.AddComponent<Canvas>();
            float backingX = side < 0f ? -64f : 0f;
            AddManualHudRect("Backing", tape, ManualHudCenter, backingX, -150f, backingX + 64f, 150f, ManualHudAlpha(ScreenPanel, 0.50f));
            AddManualHudRect("Spine", tape, ManualHudCenter, -1f, -150f, 1f, 150f, ManualHudAlpha(ScreenGreen, 0.30f));

            // The masked window covers the backing plus the spine; Content is shifted back onto
            // the spine so tick and label offsets stay spine-relative.
            RectTransform window = CreateManualHudGroup("Window", tape, ManualHudCenter, ManualHudCenter, new Vector2(side * 31f, 0f), new Vector2(66f, 300f));
            window.gameObject.AddComponent<RectMask2D>().softness = new Vector2Int(0, MANUAL_HUD_TAPE_SOFTNESS);
            RectTransform content = CreateManualHudGroup("Content", window, ManualHudCenter, ManualHudCenter, new Vector2(-side * 31f, 0f), Vector2.zero);
            ManualHudTape result = new ManualHudTape
            {
                Kind = kind,
                Horizontal = false,
                PixelsPerUnit = pixelsPerUnit,
                UnitsPerTick = unitsPerTick,
                HalfWindowUnits = 150f / pixelsPerUnit,
                Align = align,
                MajorEvery = majorEvery,
                LabelEvery = labelEvery,
                CrossOffset = -side * 31f,
                LabelCross = side * 22f,
                MajorSize = new Vector2(14f, 2f),
                MinorSize = new Vector2(7f, 2f),
                Content = content
            };
            BuildManualHudTapeElements(result, tickCount, labelCount, new Vector2(side < 0f ? 1f : 0f, 0.5f), 0f,
                side < 0f ? TextAlignmentOptions.Right : TextAlignmentOptions.Left, 18f);

            float boxCentre = side * (18f + 46f);
            // In the tape's canvas after Window, so the opaque fill draws over the labels under it.
            RectTransform box = CreateManualHudGroup("ReadoutBox", tape, ManualHudCenter, ManualHudCenter, new Vector2(boxCentre, 0f), new Vector2(92f, 34f));
            BuildManualHudPanelChrome(box, 1.00f, 0.25f, 0f);
            readout = AddManualHudText("Readout", tape, ManualHudCenter, boxCentre, -12f, string.Empty, 24f, TextAlignmentOptions.Center, ScreenGreen, width: 92f);
            // Bottom of the title at 158 above the centre.
            AddManualHudText("Title", tape, ManualHudCenter, side * 32f, -158f - 18f, title, 18f, TextAlignmentOptions.Center, ScreenGreen, width: 120f);
            return result;
        }

        private static void BuildManualHudTapeElements(ManualHudTape tape, int tickCount, int labelCount, Vector2 tickPivot, float tickCross, TextAlignmentOptions labelAlignment, float labelSize)
        {
            tape.Spacing = tape.UnitsPerTick * tape.PixelsPerUnit;
            tape.Ticks = new RectTransform[tickCount];
            tape.TickMajor = new int[tickCount];
            for (int i = 0; i < tickCount; i++)
            {
                RectTransform tick = CreateImage("Tick" + i, tape.Content, ManualHudCenter, ManualHudCenter, Vector2.zero, Vector2.zero, ScreenGreen).rectTransform;
                tick.pivot = tickPivot;
                tick.sizeDelta = tape.MinorSize;
                float along = i * tape.Spacing;
                tick.anchoredPosition = tape.Horizontal ? new Vector2(along, tickCross) : new Vector2(tickCross, along);
                tape.Ticks[i] = tick;
                tape.TickMajor[i] = -1;
            }

            tape.Labels = new TextMeshProUGUI[labelCount];
            tape.LabelRects = new RectTransform[labelCount];
            tape.LabelIndex = new int[labelCount];
            for (int m = 0; m < labelCount; m++)
            {
                TextMeshProUGUI label = CreateText("Label" + m, tape.Content, string.Empty, labelSize, FontStyles.Normal, labelAlignment, ManualHudCenter, new Vector2(64f, labelSize * 1.5f), ScreenGreen);
                label.enabled = false;
                tape.Labels[m] = label;
                tape.LabelRects[m] = label.rectTransform;
                tape.LabelIndex[m] = int.MinValue;
            }
        }

        // 7. Cue plates under the reticle (mock cue): the lift cue owns slot 1 and the flame cue
        // takes the next free slot (UpdateManualHudCueLayout).
        private static void BuildManualHudCues(ManualHudView view, RectTransform centre)
        {
            RectTransform cues = CreateManualHudGroup("Cues", centre, ManualHudCenter, ManualHudCenter, Vector2.zero, Vector2.zero);
            cues.gameObject.AddComponent<Canvas>();
            view.LiftCue = BuildManualHudCue(cues, "LiftCue", ScreenCyan);
            view.FlameCue = BuildManualHudCue(cues, "FlameCue", ScreenAmber);
        }

        // A plate from 4 above the text top to 30 below it, as wide as its text plus 28, with a
        // 3 px accent bar on its left edge.
        private static ManualHudCue BuildManualHudCue(RectTransform parent, string name, Color color)
        {
            RectTransform plate = CreateManualHudGroup(name, parent, ManualHudCenter, ManualHudTopCenter, ManualHudCuePosition(MANUAL_HUD_CUE_FIRST_TOP), new Vector2(28f, 34f));
            CreateImage("Background", plate, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, ManualHudAlpha(ScreenPanel, 0.85f));
            CreateImage("Accent", plate, Vector2.zero, new Vector2(0f, 1f), Vector2.zero, new Vector2(3f, 0f), color);
            TextMeshProUGUI text = CreateText("Text", plate, string.Empty, 24f, FontStyles.Normal, TextAlignmentOptions.Center, ManualHudCenter, new Vector2(900f, 36f), color);
            text.characterSpacing = 4f;
            // The plate's middle is 13 below the text top, the text line's middle 12.
            text.rectTransform.anchoredPosition = new Vector2(0f, 1f);
            plate.gameObject.SetActive(false);
            return new ManualHudCue { Root = plate.gameObject, Rect = plate, Label = text };
        }

        private static Vector2 ManualHudCuePosition(float textTop)
        {
            return new Vector2(0f, -(textTop - 4f));
        }

        // 8. Control strip, bottom-centre (mock draw_control_strip). Its key caps come from
        // RebuildManualHudControlStrip once the prompt labels are read.
        private static void BuildManualHudControlStrip(ManualHudView view, RectTransform screen)
        {
            Vector2 bottomCentre = new Vector2(0.5f, 0f);
            view.ControlStrip = CreateManualHudGroup("ControlStrip", screen, bottomCentre, bottomCentre, new Vector2(0f, 40f), new Vector2(44f, 48f));
            BuildManualHudPanelChrome(view.ControlStrip, 0.88f, 0.20f, 0.75f);
        }

        // 9. Boot overlay (mock draw_boot), the last sibling so it covers the whole HUD. Children
        // run from the screen centre.
        private static void BuildManualHudBootOverlay(ManualHudView view, RectTransform screen)
        {
            RectTransform boot = CreateManualHudFill("BootOverlay", screen);
            CreateImage("Background", boot, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, ManualHudAlpha(ScreenPanel, 0.97f));
            // The tablet's rolling scanline (FieldTabletScreenRuntime.CanvasBuild): one 16 unit
            // ScreenGreen bar, moved by UpdateManualStartupOverlay. No flicker.
            view.BootScanline = CreateImage("RollingScanline", boot, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -8f), new Vector2(0f, 8f), ManualHudAlpha(ScreenGreen, 0.20f)).rectTransform;
            BuildManualHudFrameCorners(boot, "FrameCorners");
            RectTransform box = CreateManualHudGroup("Box", boot, ManualHudCenter, ManualHudCenter, Vector2.zero, new Vector2(840f, 300f));
            BuildManualHudPanelChrome(box, 0f, 0.25f, 0.85f);

            // Title and phase are centred on their lines at 92 and 28 above the centre.
            AddManualHudText("Title", boot, ManualHudCenter, 0f, -92f - 30f, "COURIER DRONE", 60f, TextAlignmentOptions.Center, ScreenGreen, FontStyles.Bold, 8f, 900f);
            view.BootPhase = AddManualHudText("Phase", boot, ManualHudCenter, 0f, -28f - 14f, "LINK INITIALIZING", 28f, TextAlignmentOptions.Center, ScreenGreen, FontStyles.Normal, 6f, 900f);
            Image barBack = AddManualHudRect("BarBack", boot, ManualHudCenter, -300f, 22f, 300f, 48f, ManualHudAlpha(ScreenGreen, 0.22f));
            // Anchor-based like the tablet's boot fill: anchorMax.x is the progress.
            view.BootFill = CreateImage("BarFill", barBack.rectTransform, Vector2.zero, new Vector2(0f, 1f), Vector2.zero, Vector2.zero, ScreenGreen).rectTransform;
            AddManualHudRect("Baseline", boot, ManualHudCenter, -300f, 68f, 300f, 70f, ManualHudAlpha(ScreenGreen, 0.35f));
            // Centred on its line at 102 below the centre.
            view.BootHint = AddManualHudText("Hint", boot, ManualHudCenter, 0f, 102f - 10f, string.Empty, 20f, TextAlignmentOptions.Center, ScreenDim, width: 900f);
            view.BootRoot = boot.gameObject;
            view.BootRoot.SetActive(false);
        }

        // Mock Hud.panel: a ScreenPanel fill, a 2 px ScreenGreen outline and 14x3 corner brackets;
        // an alpha of 0 leaves that layer out.
        private static void BuildManualHudPanelChrome(RectTransform panel, float fillAlpha, float outlineAlpha, float bracketAlpha)
        {
            if (fillAlpha > 0f)
                CreateImage("Fill", panel, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, ManualHudAlpha(ScreenPanel, fillAlpha));
            BuildBoxOutline(panel, "Outline", Vector2.zero, Vector2.one, 2f, ManualHudAlpha(ScreenGreen, outlineAlpha));
            if (bracketAlpha > 0f)
                BuildManualHudCornerBrackets(panel, 0f, 14f, 3f, ManualHudAlpha(ScreenGreen, bracketAlpha), null);
        }

        // An L in each corner of parent, inset from its edges, both arms pointing inward.
        private static void BuildManualHudCornerBrackets(RectTransform parent, float inset, float arm, float thickness, Color color, List<Graphic> output)
        {
            for (int corner = 0; corner < 4; corner++)
            {
                bool right = (corner & 1) != 0;
                bool bottom = (corner & 2) != 0;
                Vector2 anchor = new Vector2(right ? 1f : 0f, bottom ? 0f : 1f);
                float inwardX = right ? -1f : 1f;
                float inwardY = bottom ? 1f : -1f;
                float x = inwardX * inset;
                float y = inwardY * inset;
                Image across = CreateImage("BracketH" + corner, parent, anchor, anchor,
                    new Vector2(Mathf.Min(x, x + inwardX * arm), Mathf.Min(y, y + inwardY * thickness)),
                    new Vector2(Mathf.Max(x, x + inwardX * arm), Mathf.Max(y, y + inwardY * thickness)),
                    color);
                Image down = CreateImage("BracketV" + corner, parent, anchor, anchor,
                    new Vector2(Mathf.Min(x, x + inwardX * thickness), Mathf.Min(y, y + inwardY * arm)),
                    new Vector2(Mathf.Max(x, x + inwardX * thickness), Mathf.Max(y, y + inwardY * arm)),
                    color);
                if (output != null)
                {
                    output.Add(across);
                    output.Add(down);
                }
            }
        }

        private static RectTransform CreateManualHudGroup(string name, Transform parent, Vector2 anchor, Vector2 pivot, Vector2 position, Vector2 size)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform rect = go.AddComponent<RectTransform>();
            rect.anchorMin = anchor;
            rect.anchorMax = anchor;
            rect.pivot = pivot;
            rect.sizeDelta = size;
            rect.anchoredPosition = position;
            return rect;
        }

        private static RectTransform CreateManualHudFill(string name, Transform parent)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform rect = go.AddComponent<RectTransform>();
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            return rect;
        }

        // A filled rect from (x0, y0) to (x1, y1), y down from the anchor point.
        private static Image AddManualHudRect(string name, Transform parent, Vector2 anchor, float x0, float y0, float x1, float y1, Color color)
        {
            return CreateImage(name, parent, anchor, anchor, new Vector2(x0, -y1), new Vector2(x1, -y0), color);
        }

        // A text line placed like the mock's: x is its left, centre or right edge (by alignment)
        // and top the top of its ascender, y down from the anchor point. The 3270 em is 0.8 ascent
        // plus 0.2 descent, so the middle-aligned line sits size / 2 below its top.
        private static TextMeshProUGUI AddManualHudText(
            string name,
            Transform parent,
            Vector2 anchor,
            float x,
            float top,
            string text,
            float size,
            TextAlignmentOptions alignment,
            Color color,
            FontStyles style = FontStyles.Normal,
            float characterSpacing = 0f,
            float width = 480f)
        {
            TextMeshProUGUI label = CreateText(name, parent, text, size, style, alignment, anchor, new Vector2(width, size * 1.5f), color);
            label.characterSpacing = characterSpacing;
            label.rectTransform.anchoredPosition = new Vector2(x, -(top + size * 0.5f));
            return label;
        }

        private static Color ManualHudAlpha(Color color, float alpha)
        {
            Color result = color;
            result.a = alpha;
            return result;
        }

        /// <summary>
        /// Runs every frame while piloting. Each group writes only what changed since the last
        /// tick; the only string building is on the rebuild paths (prompt labels changed, a new
        /// lift target Item).
        /// </summary>
        private static void UpdateManualHud()
        {
            ManualHudView view = _manualHud;
            if (view == null || !view.Ready || view.Root == null)
                return;

            UpdateManualHudLegend(view);
            bool booting = IsManualDroneBooting;
            UpdateManualStartupOverlay(view, booting);
            UpdateManualHudLinkAndVitals(view);
            UpdateManualHudAttitude(view);
            UpdateManualHudFlame(view);
            UpdateManualHudLiftCue(view, booting);
            UpdateManualHudCueLayout(view);
        }

        /// <summary>
        /// The control strip, the boot hint and the lift cue's key all come from the tablet's cached
        /// prompt labels: the strip is FieldTabletPromptPlan.PilotControlLines, the same lines as the
        /// tablet's DronePilot block, so a rebind changes both. Rebuilt only when the labels change.
        /// </summary>
        private static void UpdateManualHudLegend(ManualHudView view)
        {
            FieldTabletPromptLabels labels = FieldOperationsTabletPatch.CurrentPromptLabels;
            if (view.LegendBuilt && labels.Equals(view.LegendLabels))
                return;

            view.LegendBuilt = true;
            view.LegendLabels = labels;
            RebuildManualHudControlStrip(view, FieldTabletPromptPlan.PilotControlLines(labels));
            view.BootHint.text = "[" + ManualHudKeyLabel(labels.PilotExit) + "] EXIT LINK";
            view.LiftCuePrefix = "[" + ManualHudKeyLabel(labels.PilotLift) + "] LIFT  ";
            view.LiftCueTexts.Clear();
            view.LiftCueDirty = true;
        }

        private static string ManualHudKeyLabel(string label)
        {
            return (label ?? string.Empty).ToUpperInvariant();
        }

        // 8. Each "[KEY] WORD" line becomes a filled key cap (8 px padding) and its word 10 px
        // after it, 28 px between entries and 22 px inside each end; the strip is sized to fit.
        private static void RebuildManualHudControlStrip(ManualHudView view, string[] lines)
        {
            float x = 22f;
            for (int i = 0; i < lines.Length; i++)
            {
                SplitManualHudControlLine((lines[i] ?? string.Empty).ToUpperInvariant(), out string key, out string word);
                if (view.ControlEntries.Count <= i)
                    view.ControlEntries.Add(CreateManualHudControlEntry(view.ControlStrip, i));

                ManualHudControlEntry entry = view.ControlEntries[i];
                entry.SetActive(true);
                entry.Key.text = key;
                entry.Word.text = word;
                float capWidth = entry.Key.preferredWidth + 16f;
                entry.Cap.sizeDelta = new Vector2(capWidth, 28f);
                entry.Cap.anchoredPosition = new Vector2(x, 0f);
                entry.Word.rectTransform.anchoredPosition = new Vector2(x + capWidth + 10f, 0f);
                x += capWidth + 10f + entry.Word.preferredWidth + 28f;
            }

            for (int i = lines.Length; i < view.ControlEntries.Count; i++)
                view.ControlEntries[i].SetActive(false);

            float width = lines.Length > 0 ? x - 28f + 22f : 44f;
            view.ControlStrip.sizeDelta = new Vector2(width, 48f);
        }

        private static ManualHudControlEntry CreateManualHudControlEntry(RectTransform strip, int index)
        {
            RectTransform cap = CreateImage("Key" + index, strip, ManualHudLeftMiddle, ManualHudLeftMiddle, Vector2.zero, Vector2.zero, ManualHudAlpha(ScreenGreen, 0.88f)).rectTransform;
            cap.pivot = ManualHudLeftMiddle;
            cap.sizeDelta = new Vector2(16f, 28f);
            TextMeshProUGUI key = CreateText("Label", cap, string.Empty, 21f, FontStyles.Normal, TextAlignmentOptions.Left, ManualHudLeftMiddle, new Vector2(400f, 32f), ScreenPanel);
            key.rectTransform.anchoredPosition = new Vector2(8f, 0f);
            TextMeshProUGUI word = CreateText("Word" + index, strip, string.Empty, 21f, FontStyles.Normal, TextAlignmentOptions.Left, ManualHudLeftMiddle, new Vector2(400f, 32f), ScreenGreen);
            return new ManualHudControlEntry { Cap = cap, Key = key, Word = word };
        }

        private static void SplitManualHudControlLine(string line, out string key, out string word)
        {
            int close = line.Length > 0 && line[0] == '[' ? line.IndexOf(']') : -1;
            if (close < 0)
            {
                key = string.Empty;
                word = line;
                return;
            }

            key = line.Substring(1, close - 1);
            word = line.Substring(close + 1).Trim();
        }

        // 9. The 1 s boot screen; its timing is IsManualDroneBooting's, unchanged.
        private static void UpdateManualStartupOverlay(ManualHudView view, bool booting)
        {
            int shown = booting ? 1 : 0;
            if (shown != view.BootShown)
            {
                view.BootShown = shown;
                view.BootRoot.SetActive(booting);
            }
            if (!booting)
                return;

            float remaining = Mathf.Max(0f, _manualDroneStartupUntil - Time.unscaledTime);
            float progress = Mathf.Clamp01(1f - remaining / MANUAL_DRONE_BOOT_SCREEN_SECONDS);
            if (Mathf.Abs(progress - view.BootProgress) > 0.002f)
            {
                view.BootProgress = progress;
                view.BootFill.anchorMax = new Vector2(progress, 1f);
                // The rolling scanline sweeps top to bottom once over the boot, anchored so it
                // follows any canvas height.
                view.BootScanline.anchorMin = new Vector2(0f, 1f - progress);
                view.BootScanline.anchorMax = new Vector2(1f, 1f - progress);
            }

            int phase = progress < MANUAL_HUD_BOOT_SYNC_PROGRESS ? 0 : 1;
            if (phase != view.BootPhaseShown)
            {
                view.BootPhaseShown = phase;
                view.BootPhase.text = phase == 0 ? "LINK INITIALIZING" : "FEED SYNCING";
            }
        }

        // 2-3. Zone, HP, cargo and item count, each written when its displayed value moves.
        private static void UpdateManualHudLinkAndVitals(ManualHudView view)
        {
            int inside = _droneIsInside ? 1 : 0;
            if (inside != view.ZoneInside)
            {
                view.ZoneInside = inside;
                view.ZoneValue.text = inside == 1 ? "INTERIOR" : "EXTERIOR";
                view.ZoneValue.color = inside == 1 ? ScreenCyan : ScreenGreen;
            }

            int health = Mathf.Clamp(_droneHealth, 0, DRONE_MAX_HEALTH);
            if (health != view.Health)
            {
                view.Health = health;
                float normalized = health / (float)DRONE_MAX_HEALTH;
                // The tablet's rule (FieldTabletScreenRuntime.Pages): red at 30 % or less.
                bool critical = normalized <= 0.3f;
                Color color = critical ? ScreenRed : ScreenGreen;
                SetSegmentBar(view.HpSegments, normalized, color);
                view.HpValue.text = _manualHudHealthTexts[health];
                int criticalFlag = critical ? 1 : 0;
                if (criticalFlag != view.HealthCritical)
                {
                    view.HealthCritical = criticalFlag;
                    view.HpValue.color = color;
                    view.HullCritical.enabled = critical;
                }
            }

            float pounds = GetCarriedCargoWeightPounds();
            int shownPounds = Mathf.Clamp(Mathf.RoundToInt(pounds), 0, _manualHudCargoTexts.Length - 1);
            if (shownPounds != view.CargoPounds)
            {
                view.CargoPounds = shownPounds;
                view.CargoValue.text = _manualHudCargoTexts[shownPounds];
            }

            float cargoNormalized = Mathf.Clamp01(pounds / CourierDroneUpgrade.MAX_CARGO_WEIGHT_LB);
            int lit = Mathf.RoundToInt(cargoNormalized * view.CargoSegments.Count);
            if (lit != view.CargoLit)
            {
                view.CargoLit = lit;
                SetSegmentBar(view.CargoSegments, cargoNormalized, ScreenGreen);
            }

            int count = Mathf.Min(CarriedItems.Count, MANUAL_HUD_MAX_INTEGER);
            if (count != view.ItemCount)
            {
                view.ItemCount = count;
                view.ItemsValue.text = _manualHudIntegerTexts[count];
            }
        }

        /// <summary>
        /// 4 + 6. Heading, ALT and PITCH tapes and readouts. The compass is world-relative: 000 is
        /// world +Z and 090 (E) world +X, the frame _manualYaw is measured in, not the ship's or the
        /// moon's north.
        /// </summary>
        private static void UpdateManualHudAttitude(ManualHudView view)
        {
            float heading = Mathf.Repeat(_manualYaw, 360f);
            if (Mathf.Abs(heading - view.Heading) > 0.01f)
            {
                view.Heading = heading;
                view.HeadingTape.SetValue(heading);
                int shown = Mathf.RoundToInt(heading) % 360;
                if (shown != view.HeadingShown)
                {
                    view.HeadingShown = shown;
                    view.HeadingReadout.text = _manualHudHeadingTexts[shown];
                }
            }

            // Nose-up positive.
            float pitch = -_manualPitch;
            if (Mathf.Abs(pitch - view.Pitch) > 0.01f)
            {
                view.Pitch = pitch;
                view.PitchTape.SetValue(pitch);
                int shown = Mathf.Clamp(Mathf.RoundToInt(pitch), -MANUAL_HUD_MAX_PITCH, MANUAL_HUD_MAX_PITCH);
                if (shown != view.PitchShown)
                {
                    view.PitchShown = shown;
                    view.PitchReadout.text = _manualHudPitchTexts[shown + MANUAL_HUD_MAX_PITCH];
                }
            }

            float altitude = _droneVisual != null
                ? Mathf.Max(0f, _droneVisual.transform.position.y - _droneGroundPosition.y)
                : 0f;
            if (Mathf.Abs(altitude - view.Altitude) > 0.001f)
            {
                view.Altitude = altitude;
                view.AltTape.SetValue(altitude);
                int tenths = Mathf.Clamp(Mathf.RoundToInt(altitude * 10f), 0, MANUAL_HUD_MAX_ALTITUDE_TENTHS);
                if (tenths != view.AltitudeShown)
                {
                    view.AltitudeShown = tenths;
                    view.AltReadout.text = _manualHudAltitudeTexts[tenths];
                }
            }
        }

        // 5 + 7. The flame cue and the cooldown ring. Both cooldown cases (host or solo: the real
        // _nextFlameAt; client: this machine's estimate) show the recharging ring.
        private static void UpdateManualHudFlame(ManualHudView view)
        {
            ManualFlameStatus status = ResolveManualFlameStatus(out int value);
            if (!view.FlameResolved || status != view.FlameStatus || value != view.FlameValue)
            {
                view.FlameResolved = true;
                view.FlameStatus = status;
                view.FlameValue = value;
                SetManualHudCueText(view.FlameCue, ResolveManualFlameCueText(status, value));
            }

            bool recharging = status == ManualFlameStatus.Cooldown || status == ManualFlameStatus.Recharging;
            if (recharging)
            {
                float readyAt = status == ManualFlameStatus.Cooldown ? _nextFlameAt : _manualFlameEstimatedReadyAt;
                float total = Plugin.GetDroneFlameCooldownSeconds();
                float fill = total > 0f ? Mathf.Clamp01(1f - (readyAt - Time.time) / total) : 1f;
                if (Mathf.Abs(fill - view.RingFillAmount) > 0.002f)
                {
                    view.RingFillAmount = fill;
                    view.RingFill.fillAmount = fill;
                }
            }

            int ringState = recharging ? 2 : status == ManualFlameStatus.None ? 1 : 0;
            if (ringState != view.RingState)
            {
                view.RingState = ringState;
                view.RingReady.enabled = ringState == 1;
                view.RingTrack.enabled = ringState == 2;
                view.RingFill.enabled = ringState == 2;
            }
        }

        private static string ResolveManualFlameCueText(ManualFlameStatus status, int value)
        {
            switch (status)
            {
                case ManualFlameStatus.NeedsRank: return "FLAME NEEDS RANK 3";
                case ManualFlameStatus.NotOwner: return "FLAME OWNER ONLY";
                case ManualFlameStatus.Unavailable: return "FLAME UNAVAILABLE";
                case ManualFlameStatus.Cooldown: return _manualHudFlameTenthTexts[Mathf.Clamp(value, 0, MANUAL_HUD_MAX_FLAME_TENTHS)];
                case ManualFlameStatus.Recharging: return _manualHudFlameSecondTexts[Mathf.Clamp(value, 0, MANUAL_HUD_MAX_FLAME_SECONDS)];
                default: return null;
            }
        }

        // 7. The lift cue names the item Lift would take. The probe runs at most every
        // MANUAL_HUD_LIFT_PROBE_INTERVAL; the cue text is composed once per Item.
        private static void UpdateManualHudLiftCue(ManualHudView view, bool booting)
        {
            float now = Time.time;
            if (now >= view.NextLiftProbeAt)
            {
                view.NextLiftProbeAt = now + MANUAL_HUD_LIFT_PROBE_INTERVAL;
                view.LiftTarget = booting ? null : ProbeManualLiftTarget();
            }

            // A target destroyed since the probe reads as no target.
            GrabbableObject target = view.LiftTarget != null ? view.LiftTarget : null;
            if (!view.LiftCueDirty && ReferenceEquals(target, view.LiftCueItem))
                return;

            view.LiftCueDirty = false;
            view.LiftCueItem = target;
            SetManualHudCueText(view.LiftCue, target != null ? ResolveManualLiftCueText(view, target.itemProperties) : null);
        }

        private static string ResolveManualLiftCueText(ManualHudView view, Item item)
        {
            if (item == null)
                return view.LiftCuePrefix + "SCRAP";
            if (view.LiftCueTexts.TryGetValue(item, out string text))
                return text;

            text = view.LiftCuePrefix + (string.IsNullOrEmpty(item.itemName) ? "SCRAP" : item.itemName.ToUpperInvariant());
            view.LiftCueTexts[item] = text;
            return text;
        }

        /// <summary>
        /// The item TryManualPickup would lift right now, or null when Lift would refuse: during
        /// the boot screen (the caller), the pickup lock, a full hold, no eligible item in reach, or
        /// a best item over the weight limit. Uses FindManualPickupTarget's eligibility and score.
        /// </summary>
        private static GrabbableObject ProbeManualLiftTarget()
        {
            if (_droneVisual == null || Time.time < _manualPickupLockedUntil || IsCargoWeightFull())
                return null;

            Vector3 dronePosition = _droneVisual.transform.position;
            Vector3 cameraPosition = _manualCamera != null ? _manualCamera.transform.position : dronePosition;
            Vector3 cameraForward = _manualCamera != null ? _manualCamera.transform.forward : _droneVisual.transform.forward;
            float radiusSqr = MANUAL_PICKUP_RADIUS * MANUAL_PICKUP_RADIUS;
            int hits = Physics.OverlapSphereNonAlloc(dronePosition, MANUAL_PICKUP_RADIUS, ManualLiftProbeHits, GetManualLiftProbeMask(), QueryTriggerInteraction.Collide);
            GrabbableObject best = null;
            float bestScore = float.MaxValue;
            for (int i = 0; i < hits; i++)
            {
                Collider hit = ManualLiftProbeHits[i];
                if (hit == null)
                    continue;
                GrabbableObject item = hit.GetComponentInParent<GrabbableObject>();
                if (item == null || ReferenceEquals(item, best) || !IsManualPickupEligible(item, dronePosition, radiusSqr))
                    continue;

                float score = ScoreManualPickupCandidate(item, dronePosition, cameraPosition, cameraForward);
                if (score >= bestScore)
                    continue;

                bestScore = score;
                best = item;
            }

            return best != null && !WouldExceedCargoWeight(best, GetCarriedCargoWeightPounds()) ? best : null;
        }

        /// <summary>
        /// Default (0), Props (6) and InteractableObject (9): the item layers the pointer ray adds on top of the
        /// room mask (GetPointerRaycastMask), and the item layers of vanilla's grab ray mask
        /// (interactableObjectsMask 1073742656 = Props, Room, InteractableObject, Vehicle). Default is
        /// there because some dropped items sit on it; eligibility filters out non-items. Room and
        /// Vehicle are left out: the sphere needs no walls to stop it, and the cruiser is no item.
        /// </summary>
        private static int GetManualLiftProbeMask()
        {
            if (_manualLiftProbeMask != 0)
                return _manualLiftProbeMask;

            int props = LayerMask.NameToLayer("Props");
            int interactable = LayerMask.NameToLayer("InteractableObject");
            _manualLiftProbeMask = (1 << 0) | (1 << (props >= 0 ? props : 6)) | (1 << (interactable >= 0 ? interactable : 9));
            return _manualLiftProbeMask;
        }

        // 5 + 7. While the lift cue shows, the reticle turns cyan and opens to 44, and the flame
        // cue moves down to slot 2.
        private static void UpdateManualHudCueLayout(ManualHudView view)
        {
            int lift = view.LiftCue.Active ? 1 : 0;
            if (lift == view.ReticleLift)
                return;

            view.ReticleLift = lift;
            bool active = lift == 1;
            Color color = active ? ScreenCyan : ScreenGreen;
            for (int i = 0; i < view.ReticleGraphics.Count; i++)
                view.ReticleGraphics[i].color = color;
            float size = (active ? MANUAL_HUD_RETICLE_LIFT_HALF : MANUAL_HUD_RETICLE_HALF) * 2f;
            view.ReticleBrackets.sizeDelta = new Vector2(size, size);
            view.FlameCue.Rect.anchoredPosition = ManualHudCuePosition(active ? MANUAL_HUD_CUE_SECOND_TOP : MANUAL_HUD_CUE_FIRST_TOP);
        }

        // Shows the plate with text (null hides it); a new text re-measures the plate.
        private static void SetManualHudCueText(ManualHudCue cue, string text)
        {
            bool show = text != null;
            if (show != cue.Active)
            {
                cue.Active = show;
                cue.Root.SetActive(show);
            }
            if (!show || string.Equals(text, cue.Shown, StringComparison.Ordinal))
                return;

            cue.Shown = text;
            cue.Label.text = text;
            cue.Rect.sizeDelta = new Vector2(cue.Label.preferredWidth + 28f, 34f);
        }

        private static string ResolveManualHudTapeLabel(ManualHudTapeKind kind, int labelIndex, out bool cardinal)
        {
            cardinal = false;
            switch (kind)
            {
                case ManualHudTapeKind.Heading:
                    int heading = PositiveMod(labelIndex, ManualHudHeadingLabels.Length);
                    cardinal = heading % 3 == 0;
                    return ManualHudHeadingLabels[heading];
                case ManualHudTapeKind.Altitude:
                    // Whole metres; none below the ground.
                    return labelIndex >= 0 && labelIndex < _manualHudIntegerTexts.Length ? _manualHudIntegerTexts[labelIndex] : null;
                default:
                    int pitch = labelIndex + MANUAL_HUD_PITCH_LABEL_SPAN;
                    return pitch >= 0 && pitch < _manualHudPitchLabels.Length ? _manualHudPitchLabels[pitch] : null;
            }
        }

        private static int FloorDiv(int value, int divisor)
        {
            int quotient = value / divisor;
            return value % divisor != 0 && (value < 0) != (divisor < 0) ? quotient - 1 : quotient;
        }

        private static int PositiveMod(int value, int divisor)
        {
            int remainder = value % divisor;
            return remainder < 0 ? remainder + divisor : remainder;
        }

        // Every number the HUD shows, built once; the tick only indexes these tables.
        private static void EnsureManualHudStrings()
        {
            if (_manualHudHeadingTexts != null)
                return;

            CultureInfo invariant = CultureInfo.InvariantCulture;
            string[] integers = new string[MANUAL_HUD_MAX_INTEGER + 1];
            for (int i = 0; i < integers.Length; i++)
                integers[i] = i.ToString(invariant);

            // No degree sign: the 3270 SDF atlas is not guaranteed to carry U+00B0.
            string[] pitch = new string[MANUAL_HUD_MAX_PITCH * 2 + 1];
            for (int i = 0; i < pitch.Length; i++)
            {
                int degrees = i - MANUAL_HUD_MAX_PITCH;
                pitch[i] = degrees == 0
                    ? "00"
                    : (degrees > 0 ? "+" : "-") + Math.Abs(degrees).ToString("00", invariant);
            }

            string[] pitchLabels = new string[MANUAL_HUD_PITCH_LABEL_SPAN * 2 + 1];
            for (int i = 0; i < pitchLabels.Length; i++)
            {
                int degrees = (i - MANUAL_HUD_PITCH_LABEL_SPAN) * 10;
                pitchLabels[i] = degrees > 0 ? "+" + degrees.ToString(invariant) : degrees.ToString(invariant);
            }

            string[] altitude = new string[MANUAL_HUD_MAX_ALTITUDE_TENTHS + 1];
            for (int i = 0; i < altitude.Length; i++)
                altitude[i] = FormatManualHudTenths(i, invariant) + "M";

            string[] flameTenths = new string[MANUAL_HUD_MAX_FLAME_TENTHS + 1];
            for (int i = 0; i < flameTenths.Length; i++)
                flameTenths[i] = "FLAME " + FormatManualHudTenths(i, invariant) + "S";

            string[] flameSeconds = new string[MANUAL_HUD_MAX_FLAME_SECONDS + 1];
            for (int i = 0; i < flameSeconds.Length; i++)
                flameSeconds[i] = "FLAME ~" + i.ToString(invariant) + "S";

            string maxHealth = DRONE_MAX_HEALTH.ToString(invariant);
            string[] health = new string[DRONE_MAX_HEALTH + 1];
            for (int i = 0; i < health.Length; i++)
                health[i] = i.ToString(invariant) + "/" + maxHealth;

            int capPounds = Mathf.RoundToInt(CourierDroneUpgrade.MAX_CARGO_WEIGHT_LB);
            string cap = capPounds.ToString(invariant);
            string[] cargo = new string[capPounds + 1];
            for (int i = 0; i < cargo.Length; i++)
                cargo[i] = i.ToString(invariant) + "/" + cap + " LB";

            string[] heading = new string[360];
            for (int i = 0; i < heading.Length; i++)
                heading[i] = i.ToString("000", invariant);

            _manualHudIntegerTexts = integers;
            _manualHudPitchTexts = pitch;
            _manualHudPitchLabels = pitchLabels;
            _manualHudAltitudeTexts = altitude;
            _manualHudFlameTenthTexts = flameTenths;
            _manualHudFlameSecondTexts = flameSeconds;
            _manualHudHealthTexts = health;
            _manualHudCargoTexts = cargo;
            // Last: it is the built flag.
            _manualHudHeadingTexts = heading;
        }

        private static string FormatManualHudTenths(int tenths, CultureInfo invariant)
        {
            return (tenths / 10).ToString(invariant) + "." + (tenths % 10).ToString(invariant);
        }

        private static void DestroyManualHud()
        {
            ManualHudView view = _manualHud;
            if (view == null)
                return;

            // Every reference and change cache lives on the view, so dropping it resets them all.
            _manualHud = null;
            ForgetColorWrites(view.HpSegments);
            ForgetColorWrites(view.CargoSegments);
            if (view.Root != null)
                UnityEngine.Object.Destroy(view.Root);
        }
    }
}
