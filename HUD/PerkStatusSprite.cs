using System;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Y4NGZUpgrades.Config;
using Y4NGZUpgrades.Gui;
using Y4NGZUpgrades.Patches;
using Y4NGZUpgrades.UITheme;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.HUD
{
    /// <summary>
    /// A small row of perk status icons, Lone Wolf and Buddy System, shown beside the local player's
    /// stamina meter while each perk is active (#701). The row is a HUD theme slot. A theme docks it by
    /// parenting the root under its own layer and owns the root's placement, scale, icon colours and
    /// alpha for as long as it stays there. Whenever the root is under its stock parent, the HUD canvas,
    /// this class places it beside the stock stamina element (vanilla SprintMeter, or EladsHUD's
    /// stamina group) in 1080-referenced units and fades it with the vitals. Presentation only: every
    /// flag it reads is local and round-gated.
    /// </summary>
    internal static class PerkStatusSprite
    {
        // Names are part of the theme contract.
        private const string RootName = "Y4NGZPerkStatus";
        private const string IconsName = "Icons";
        private const string LoneWolfIconName = "PerkStatus_LoneWolf";
        private const string BuddySystemIconName = "PerkStatus_BuddySystem";

        private const float IconSize = 24f;
        private const float IconGap = 4f;
        private const float RowWidth = IconSize * 2f + IconGap;
        // Gap between the stamina element's right edge and the first icon, in 1080-referenced units.
        private const float AnchorMargin = 6f;
        // Fallback when no stamina element resolves: anchored to the canvas's top-left corner, level
        // with the vanilla vitals, in 1080-referenced units.
        private const float FallbackX = 24f;
        private const float FallbackY = -150f;
        private const float ReferenceHeight = 1080f;

        private const float VisibilityInterval = 0.1f;
        private const float PlacementInterval = 0.25f;
        // A failed anchor search walks the HUD canvas; it is not retried more often than this.
        private const float AnchorRetryInterval = 3f;

        private const string VanillaCornerName = "TopLeftCorner";
        private const string VanillaMeterName = "SprintMeter";
        // EladsHUD instantiates its "PlayerInfo" prefab beside the vanilla player info.
        private const string EladsHudCloneName = "PlayerInfo(Clone)";
        private const string EladsHudComponentName = "CustomHUD_Mono";
        private const string EladsHudStaminaFieldName = "staminaGroup";

        // A HUD theme restyles and docks the row through this slot; undocked, it draws the stock look.
        private static readonly OptionalHudSurfaceSlot Slot =
            OptionalHudSurfaces.CreateSlot(OptionalHudSurfaces.PerkStatus);

        private static readonly Vector3[] Corners = new Vector3[4];

        private static GameObject _root;
        private static RectTransform _rootRect;
        private static CanvasGroup _rootGroup;
        private static RectTransform _iconsRect;
        private static Image _loneWolfIcon;
        private static Image _buddyIcon;
        private static Canvas _canvas;
        private static Transform _stockParent;
        private static bool _underStockParent;
        private static bool _loneWolfAvailable;
        private static bool _buddyAvailable;
        private static bool _showLoneWolf;
        private static bool _showBuddy;
        private static bool _gameplayUiVisible;
        private static bool _visibilityDirty;
        private static float _nextVisibilityAt;
        private static float _nextPlacementAt;
        private static float _appliedScaleRatio = -1f;
        private static float _appliedAlpha = -1f;

        private static RectTransform _anchor;
        private static Canvas _anchorCanvas;
        private static AnchorKind _anchorKind;
        private static float _nextAnchorSearchAt;

        private static bool _eladsHudResolved;
        private static Type _eladsHudComponentType;
        private static FieldInfo _eladsHudStaminaField;

        private static bool _loneWolfMissingLogged;
        private static bool _buddyMissingLogged;

        private enum AnchorKind
        {
            None,
            Fallback,
            Vanilla,
            EladsHudStamina,
            EladsHudPlayerInfo
        }

        /// <summary>
        /// Which icons show: Lone Wolf while it is active, Buddy System while the local player receives
        /// or supplies the aura, neither while gameplay UI is hidden. A pure rule, apart from the reads
        /// that feed it, so it stays in one place.
        /// </summary>
        private static void ResolveVisibility(
            bool gameplayUiVisible,
            bool loneWolfActive,
            bool buddyReceiving,
            bool buddySupplying,
            out bool showLoneWolf,
            out bool showBuddy)
        {
            showLoneWolf = gameplayUiVisible && loneWolfActive;
            showBuddy = gameplayUiVisible && (buddyReceiving || buddySupplying);
        }

        private static void Create(HUDManager hud)
        {
            if (hud == null || hud != HUDManager.Instance || hud.playerScreenTexture == null)
                return;

            Canvas canvas = hud.playerScreenTexture.canvas;
            if (canvas == null)
                return;

            DestroyRoot();

            _root = new GameObject(RootName, typeof(RectTransform));
            _root.layer = canvas.gameObject.layer;
            _rootRect = (RectTransform)_root.transform;
            _rootRect.SetParent(canvas.transform, false);
            _rootRect.anchorMin = _rootRect.anchorMax = new Vector2(0f, 1f);
            _rootRect.pivot = new Vector2(0f, 0.5f);
            _rootRect.sizeDelta = new Vector2(RowWidth, IconSize);
            _rootGroup = _root.AddComponent<CanvasGroup>();
            _rootGroup.interactable = false;
            _rootGroup.blocksRaycasts = false;

            GameObject icons = new GameObject(IconsName, typeof(RectTransform));
            icons.layer = _root.layer;
            _iconsRect = (RectTransform)icons.transform;
            _iconsRect.SetParent(_rootRect, false);
            _iconsRect.anchorMin = _iconsRect.anchorMax = _iconsRect.pivot = new Vector2(0f, 0.5f);
            _iconsRect.sizeDelta = new Vector2(RowWidth, IconSize);
            _iconsRect.anchoredPosition = ConfiguredOffset();

            _loneWolfIcon = CreateIcon(LoneWolfIconName, LoneWolfUpgrade.UPGRADE_ID, "Lone Wolf",
                ref _loneWolfMissingLogged, out _loneWolfAvailable);
            _buddyIcon = CreateIcon(BuddySystemIconName, BuddySystemUpgrade.UPGRADE_ID, "Buddy System",
                ref _buddyMissingLogged, out _buddyAvailable);

            _canvas = canvas;
            _stockParent = canvas.transform;
            _underStockParent = true;
            _showLoneWolf = false;
            _showBuddy = false;
            _anchor = null;
            _anchorCanvas = null;
            _anchorKind = AnchorKind.None;
            _nextAnchorSearchAt = 0f;
            _nextVisibilityAt = 0f;
            ResumeStock();
            // Placed before binding, so the stock state a theme records, and restores on undock, is this one.
            PlaceStock();
            MirrorVitalsAlpha();

            _root.AddComponent<PerkStatusDriver>();
            Slot.Bind(_rootRect);
        }

        private static Image CreateIcon(string name, string iconKey, string perkName, ref bool missingLogged, out bool available)
        {
            GameObject icon = new GameObject(name, typeof(RectTransform));
            icon.layer = _root.layer;
            RectTransform rect = (RectTransform)icon.transform;
            rect.SetParent(_iconsRect, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 0.5f);
            rect.sizeDelta = new Vector2(IconSize, IconSize);

            Image image = icon.AddComponent<Image>();
            image.sprite = UpgradeIconLoader.LoadUpgradeIconSprite(iconKey);
            image.preserveAspect = true;
            image.raycastTarget = false;
            icon.SetActive(false);

            available = image.sprite != null;
            if (!available && !missingLogged)
            {
                missingLogged = true;
                Plugin.Log?.LogWarning($"[Perk Status] Icon '{iconKey}' was not found; the {perkName} status icon stays hidden.");
            }

            return image;
        }

        private static void DestroyRoot()
        {
            if (_root != null)
            {
                // The theme restores its recorded stock state before the root goes.
                Slot.Unbind();
                UnityEngine.Object.Destroy(_root);
            }

            ClearRoot();
        }

        private static void ClearRoot()
        {
            _root = null;
            _rootRect = null;
            _rootGroup = null;
            _iconsRect = null;
            _loneWolfIcon = null;
            _buddyIcon = null;
            _canvas = null;
            _stockParent = null;
            _anchor = null;
            _anchorCanvas = null;
        }

        private static void Tick(GameObject owner)
        {
            if (!ReferenceEquals(owner, _root) || _rootRect == null)
                return;

            bool underStockParent = _rootRect.parent == _stockParent;
            if (underStockParent && !_underStockParent)
                ResumeStock();
            _underStockParent = underStockParent;
            if (underStockParent)
                MirrorVitalsAlpha();

            float now = Time.unscaledTime;
            bool iconsChanged = false;
            if (_visibilityDirty || now >= _nextVisibilityAt)
            {
                _visibilityDirty = false;
                _nextVisibilityAt = now + VisibilityInterval;
                iconsChanged = RefreshIcons();
            }

            // A changed icon set is placed and refreshed in this same tick.
            if (iconsChanged || now >= _nextPlacementAt)
            {
                _nextPlacementAt = now + PlacementInterval;
                RefreshPlacement();
            }
        }

        private static bool RefreshIcons()
        {
            ResolveVisibility(
                _gameplayUiVisible,
                LoneWolfUpgrade.LoneWolfActive,
                ForemanSupportPatch.IsBuddyAuraActiveForLocal,
                ForemanSupportPatch.IsBuddyAuraSuppliedByLocal,
                out bool showLoneWolf,
                out bool showBuddy);
            // A missing sprite never shows, so it never takes a slot.
            showLoneWolf &= _loneWolfAvailable;
            showBuddy &= _buddyAvailable;
            if (showLoneWolf == _showLoneWolf && showBuddy == _showBuddy)
                return false;

            _showLoneWolf = showLoneWolf;
            _showBuddy = showBuddy;
            float x = PackIcon(_loneWolfIcon, showLoneWolf, 0f);
            PackIcon(_buddyIcon, showBuddy, x);
            return true;
        }

        private static float PackIcon(Image icon, bool show, float x)
        {
            if (icon == null)
                return x;

            GameObject go = icon.gameObject;
            if (go.activeSelf != show)
                go.SetActive(show);
            if (!show)
                return x;

            icon.rectTransform.anchoredPosition = new Vector2(x, 0f);
            return x + IconSize + IconGap;
        }

        private static void RefreshPlacement()
        {
            ApplyOffset();
            bool themed = Slot.IsThemed;
            if (_underStockParent)
                PlaceStock();
            else if (!themed)
                ReclaimStockParent();

            // After the stock placement, so an attachment that docks or re-docks starts from it.
            if (themed)
                Slot.Refresh();
        }

        // Back under the stock parent (created, undocked or reclaimed). The theme restored its own
        // snapshot, so scale, alpha and ink are written again rather than trusted from the caches.
        private static void ResumeStock()
        {
            _appliedScaleRatio = -1f;
            _appliedAlpha = -1f;
            _nextPlacementAt = 0f;
            ApplyStockTint();
        }

        // No attachment holds the root, yet it is not under the HUD canvas: a theme that could not
        // restore it. Nothing else owns it, so it returns to the stock parent.
        private static void ReclaimStockParent()
        {
            if (_stockParent == null)
                return;

            _rootRect.SetParent(_stockParent, false);
            _underStockParent = true;
            ResumeStock();
            PlaceStock();
            MirrorVitalsAlpha();
        }

        // The temporary offset moves the icons inside the root in every mode; themes never touch it.
        private static void ApplyOffset()
        {
            if (_iconsRect == null)
                return;

            Vector2 offset = ConfiguredOffset();
            if (_iconsRect.anchoredPosition != offset)
                _iconsRect.anchoredPosition = offset;
        }

        private static Vector2 ConfiguredOffset()
        {
            ProgressionSettings config = Plugin.ProgressionConfig;
            if (config == null)
                return Vector2.zero;

            return new Vector2(config.PerkStatusOffsetX?.Value ?? 0f, config.PerkStatusOffsetY?.Value ?? 0f);
        }

        private static void ApplyStockTint()
        {
            Color accent = UiTheme.Accent;
            if (_loneWolfIcon != null)
                _loneWolfIcon.color = accent;
            if (_buddyIcon != null)
                _buddyIcon.color = accent;
        }

        // PlayerInfo's group is the one vanilla fades, and the one EladsHUD and Y4NGZUI repoint at
        // whatever draws the vitals, so the stock row fades with it. Written only on change.
        private static void MirrorVitalsAlpha()
        {
            if (_rootGroup == null)
                return;

            HUDManager hud = HUDManager.Instance;
            CanvasGroup vitals = hud != null && hud.PlayerInfo != null ? hud.PlayerInfo.canvasGroup : null;
            float alpha = vitals != null ? vitals.alpha : 1f;
            if (alpha == _appliedAlpha)
                return;

            _appliedAlpha = alpha;
            _rootGroup.alpha = alpha;
        }

        // Only under the stock parent: a docked root belongs to its theme.
        private static void PlaceStock()
        {
            if (_rootRect == null || _canvas == null)
                return;

            Vector2 topLeft = new Vector2(0f, 1f);
            Vector2 leftMiddle = new Vector2(0f, 0.5f);
            if (_rootRect.anchorMin != topLeft)
                _rootRect.anchorMin = topLeft;
            if (_rootRect.anchorMax != topLeft)
                _rootRect.anchorMax = topLeft;
            if (_rootRect.pivot != leftMiddle)
                _rootRect.pivot = leftMiddle;

            float ratio = HudScaleRatio(_canvas);
            if (Mathf.Abs(ratio - _appliedScaleRatio) > 0.0005f)
            {
                _appliedScaleRatio = ratio;
                _rootRect.localScale = new Vector3(ratio, ratio, 1f);
            }

            RectTransform anchor = ResolveAnchor();
            if (anchor != null && TryDockBeside(anchor, ratio))
                return;

            Vector2 fallback = new Vector2(FallbackX * ratio, FallbackY * ratio);
            if (_rootRect.anchoredPosition != fallback)
                _rootRect.anchoredPosition = fallback;
        }

        /// <summary>
        /// Same rule as the fallback prompt stack (UpgradeHUDManager.RefreshStackScale): the row is
        /// authored in 1080-referenced units scaled by screen height, and the canvas applies its own
        /// scale factor, so the root carries the ratio of the two.
        /// </summary>
        private static float HudScaleRatio(Canvas canvas)
        {
            float reference = Mathf.Max(0.001f, Screen.height / ReferenceHeight);
            return reference / Mathf.Max(0.001f, canvas.scaleFactor);
        }

        // Projects through each canvas's own camera, so a tilted or depth-offset meter (the vanilla
        // SprintMeter is both) and any render mode land where the player sees them.
        private static bool TryDockBeside(RectTransform anchor, float ratio)
        {
            RectTransform parent = _rootRect.parent as RectTransform;
            if (parent == null)
                return false;

            anchor.GetWorldCorners(Corners);
            Camera anchorCamera = CanvasCamera(_anchorCanvas);
            float right = float.NegativeInfinity;
            float bottom = float.PositiveInfinity;
            float top = float.NegativeInfinity;
            for (int i = 0; i < Corners.Length; i++)
            {
                Vector2 point = RectTransformUtility.WorldToScreenPoint(anchorCamera, Corners[i]);
                right = Mathf.Max(right, point.x);
                bottom = Mathf.Min(bottom, point.y);
                top = Mathf.Max(top, point.y);
            }

            Vector2 edge = new Vector2(right, (bottom + top) * 0.5f);
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, edge, CanvasCamera(_canvas), out Vector2 local))
                return false;

            Vector3 target = new Vector3(local.x + AnchorMargin * ratio, local.y, 0f);
            if ((_rootRect.localPosition - target).sqrMagnitude > 0.0001f)
                _rootRect.localPosition = target;
            return true;
        }

        private static Camera CanvasCamera(Canvas canvas)
        {
            if (canvas == null)
                return null;

            Canvas root = canvas.rootCanvas;
            return root.renderMode == RenderMode.ScreenSpaceOverlay ? null : root.worldCamera;
        }

        /// <summary>
        /// The stamina element the row docks beside, cached until it is destroyed. With EladsHUD
        /// loaded, its stamina group (or its player info clone); else the vanilla SprintMeter; null
        /// means the fixed fallback position.
        /// </summary>
        private static RectTransform ResolveAnchor()
        {
            if (_anchor != null)
                return _anchor;

            float now = Time.unscaledTime;
            if (now < _nextAnchorSearchAt)
                return null;
            _nextAnchorSearchAt = now + AnchorRetryInterval;

            RectTransform anchor = null;
            AnchorKind kind = AnchorKind.Fallback;
            HUDManager hud = HUDManager.Instance;
            if (hud != null)
            {
                if (OptionalPluginCapabilities.IsLoaded(OptionalPluginCapabilities.EladsHudGuid))
                    anchor = ResolveEladsHudAnchor(hud, out kind);
                if (anchor == null)
                {
                    anchor = ResolveVanillaMeter(hud);
                    kind = anchor != null ? AnchorKind.Vanilla : AnchorKind.Fallback;
                }
            }

            _anchor = anchor;
            Canvas anchorCanvas = anchor != null ? anchor.GetComponentInParent<Canvas>(true) : null;
            _anchorCanvas = anchorCanvas != null ? anchorCanvas : _canvas;
            if (kind != _anchorKind)
            {
                _anchorKind = kind;
                Plugin.Log?.LogInfo("[Perk Status] Status icons placed " + Describe(kind) + ".");
            }

            return anchor;
        }

        private static string Describe(AnchorKind kind)
        {
            switch (kind)
            {
                case AnchorKind.Vanilla: return "beside the vanilla " + VanillaCornerName + "/" + VanillaMeterName;
                case AnchorKind.EladsHudStamina: return "beside EladsHUD's stamina group";
                case AnchorKind.EladsHudPlayerInfo: return "beside EladsHUD's player info";
                default: return "at the fixed fallback position";
            }
        }

        private static RectTransform ResolveVanillaMeter(HUDManager hud)
        {
            CanvasGroup group = hud.PlayerInfo != null ? hud.PlayerInfo.canvasGroup : null;
            if (group == null)
                return null;

            // A HUD mod may point PlayerInfo at its own element; the stock corner stays its sibling.
            Transform corner = group.transform;
            if (corner.name != VanillaCornerName)
                corner = corner.parent != null ? corner.parent.Find(VanillaCornerName) : null;

            Transform meter = corner != null ? corner.Find(VanillaMeterName) : null;
            return meter as RectTransform;
        }

        private static RectTransform ResolveEladsHudAnchor(HUDManager hud, out AnchorKind kind)
        {
            kind = AnchorKind.Fallback;
            if (!ResolveEladsHudMembers())
                return null;

            // EladsHUD points PlayerInfo's canvas group at its clone; else search the HUD canvas.
            CanvasGroup group = hud.PlayerInfo != null ? hud.PlayerInfo.canvasGroup : null;
            Transform clone = group != null && group.name == EladsHudCloneName ? group.transform : null;
            Component mono = clone != null ? EladsHudComponentOn(clone) : null;
            if (mono == null && _canvas != null)
                clone = FindEladsHudClone(_canvas.rootCanvas.transform, out mono);
            if (mono == null)
                return null;

            Component stamina = null;
            try
            {
                stamina = _eladsHudStaminaField?.GetValue(mono) as Component;
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("[Perk Status] EladsHUD's " + EladsHudStaminaFieldName + " could not be read: " + e.Message);
            }

            if (stamina != null && stamina.transform is RectTransform staminaRect)
            {
                kind = AnchorKind.EladsHudStamina;
                return staminaRect;
            }

            kind = AnchorKind.EladsHudPlayerInfo;
            return clone as RectTransform;
        }

        // The shipped prefab carries the component on the clone's root; a child is accepted too.
        private static Component EladsHudComponentOn(Transform clone)
        {
            Component mono = clone.GetComponent(_eladsHudComponentType);
            return mono != null ? mono : clone.GetComponentInChildren(_eladsHudComponentType, true);
        }

        private static Transform FindEladsHudClone(Transform node, out Component mono)
        {
            for (int i = 0; i < node.childCount; i++)
            {
                Transform child = node.GetChild(i);
                if (child.name == EladsHudCloneName)
                {
                    mono = EladsHudComponentOn(child);
                    if (mono != null)
                        return child;
                }

                Transform found = FindEladsHudClone(child, out mono);
                if (found != null)
                    return found;
            }

            mono = null;
            return null;
        }

        // Resolved once from EladsHUD's own assembly, so a same-named type elsewhere never matches.
        private static bool ResolveEladsHudMembers()
        {
            if (_eladsHudResolved)
                return _eladsHudComponentType != null;

            _eladsHudResolved = true;
            bool inspected = true;
            bool notStarted = false;
            try
            {
                bool found = Chainloader.PluginInfos.TryGetValue(OptionalPluginCapabilities.EladsHudGuid, out BepInEx.PluginInfo info);
                // Unity's null check also reads null once BepInEx destroys the manager object
                // (HideManagerGameObject = false) although the plugin started; only a reference
                // that was never set means it did not.
                notStarted = !found || ReferenceEquals(info.Instance, null);
                if (found && info.Instance != null)
                {
                    _eladsHudComponentType = info.Instance.GetType().Assembly.GetType(EladsHudComponentName, throwOnError: false);
                    _eladsHudStaminaField = _eladsHudComponentType?.GetField(
                        EladsHudStaminaFieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                }
            }
            catch (Exception e)
            {
                inspected = false;
                Plugin.Log?.LogWarning("[Perk Status] EladsHUD could not be inspected: " + e.Message);
            }

            if (inspected && _eladsHudComponentType == null)
            {
                string line = "[Perk Status] EladsHUD is loaded without its " + EladsHudComponentName
                    + " component; the status icons use the vanilla stamina meter.";
                if (notStarted)
                    Plugin.Log?.LogWarning(line);
                else
                    Plugin.Log?.LogInfo(line);
            }
            else if (inspected && _eladsHudStaminaField == null)
            {
                Plugin.Log?.LogInfo("[Perk Status] EladsHUD's " + EladsHudComponentName + " has no " + EladsHudStaminaFieldName
                    + " field; the status icons dock beside its player info.");
            }
            return _eladsHudComponentType != null;
        }

        /// <summary>Ticks the row from its own root and follows the shared visibility and colour events.</summary>
        private sealed class PerkStatusDriver : MonoBehaviour
        {
            private GameObject _owner;

            private void Awake()
            {
                _owner = gameObject;
                GameplayUiVisibility.VisibilityChanged += OnGameplayUiVisibilityChanged;
                UiTheme.ThemeChanged += OnThemeChanged;
                OnGameplayUiVisibilityChanged(GameplayUiVisibility.IsVisible);
            }

            private void OnDestroy()
            {
                GameplayUiVisibility.VisibilityChanged -= OnGameplayUiVisibilityChanged;
                UiTheme.ThemeChanged -= OnThemeChanged;
                // No Unbind here: a root destroyed with its scene cannot be reparented while it goes,
                // and Core releases a destroyed root at the slot's next Refresh or Bind.
                if (ReferenceEquals(_owner, _root))
                    ClearRoot();
            }

            private void Update()
            {
                Tick(_owner);
            }

            private void OnGameplayUiVisibilityChanged(bool visible)
            {
                if (!ReferenceEquals(_owner, _root))
                    return;

                _gameplayUiVisible = visible;
                _visibilityDirty = true;
            }

            private void OnThemeChanged(HudColorPreset preset)
            {
                if (ReferenceEquals(_owner, _root) && _rootRect != null && _rootRect.parent == _stockParent)
                    ApplyStockTint();
            }
        }

        [HarmonyPatch(typeof(HUDManager), "Start")]
        private static class PerkStatusHudStartPatch
        {
            [HarmonyPostfix]
            private static void PostStart(HUDManager __instance)
            {
                try
                {
                    Create(__instance);
                }
                catch (Exception e)
                {
                    Plugin.Log?.LogWarning("[Perk Status] Status icons could not be created: " + e.Message);
                }
            }
        }
    }
}
