using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Patches
{
    /// <summary>
    /// #806: Foreman Ping's on-screen marker. Every ping shows one clone of the vanilla HUD scan
    /// node (ring sprite, pop-in, header and sub text, all styled as vanilla): the header is the
    /// pinger's name, the sub text this viewer's distance. Clones sit under the HUD's scanner
    /// parent beside the vanilla elements but are never added to <c>HUDManager.scanElements</c> or
    /// its <c>scanNodes</c>, so a vanilla scan is untouched. A postfix on <c>HUDManager.Update</c>
    /// drives them the way <c>UpdateScanNodes</c> drives the vanilla elements. Presentation only:
    /// each peer spawns its own from the replicated mark; late joiners get none.
    /// </summary>
    [HarmonyPatch]
    internal static class ForemanPingScanNodes
    {
        private static readonly int ColorNumberHash = Animator.StringToHash("colorNumber");
        // Where vanilla UpdateScanNodes parks an element whose node left the viewport.
        private static readonly Vector3 OffScreenPosition = new Vector3(-400f, 0f, 0f);
        // Insertion order (index 0 is the oldest); capped at ForemanPingPatch.MAX_LIVE_PING_NODES.
        private static readonly List<Node> Live = new List<Node>();
        private static readonly Action<Node> EvictNodeAction = EvictNode;
        private static readonly Vector3[] ScreenCorners = new Vector3[4];
        // A stock scan element's CanvasGroup alpha at rest (read from an inactive template); -1
        // until one has been seen.
        private static float _restingAlpha = -1f;

        private sealed class Node
        {
            internal HUDManager Hud;
            internal GameObject GameObject;
            internal RectTransform Rect;
            internal Animator Animator;
            internal TextMeshProUGUI SubText;
            internal int ColorNumber;
            internal float ExpiresAt;
            // A node with a root follows it and is removed once the root is destroyed.
            internal bool HasRoot;
            internal Transform Root;
            internal Vector3 RootOffset;
            internal Vector3 FixedPoint;
            internal PlayerControllerB RootPlayer;
            internal GrabbableObject RootItem;
            internal int ShownMetres = -1;
        }

        /// <summary>
        /// Shows one scan node for a ping for <see cref="PingUpgrade.MARK_DURATION"/>. With a root
        /// it follows root.position plus the spawn-time offset to point; without one it stays at
        /// point. Does nothing when the HUD has no scan element to clone.
        /// </summary>
        internal static void Show(ForemanPingPatch.MarkKind kind, GameObject root, Vector3 point, PlayerControllerB pinger)
        {
            HUDManager hud = HUDManager.Instance;
            if (hud == null || hud.scanElements == null || hud.scanElements.Length == 0)
                return;

            // An inactive stock element rests at its authored alpha, so prefer one as the template.
            RectTransform template = null;
            for (int i = 0; i < hud.scanElements.Length; i++)
            {
                RectTransform element = hud.scanElements[i];
                if (element == null)
                    continue;
                if (template == null)
                    template = element;
                if (!element.gameObject.activeSelf)
                {
                    template = element;
                    break;
                }
            }
            if (template == null)
                return;

            CanvasGroup templateGroup = template.GetComponent<CanvasGroup>();
            if (templateGroup != null && !template.gameObject.activeSelf)
                _restingAlpha = templateGroup.alpha;

            GameObject clone = null;
            GameObject staging = new GameObject("Y4NGZ_PingScanNodeStaging");
            staging.SetActive(false);
            try
            {
                clone = UnityEngine.Object.Instantiate(template.gameObject, staging.transform, false);
                clone.name = "Y4NGZ_PingScanNode";

                CanvasGroup group = clone.GetComponent<CanvasGroup>();
                if (group == null)
                    group = clone.AddComponent<CanvasGroup>();
                // The clone gets the stock element's resting alpha (v81 authors 0.68), so a template
                // cloned mid fade-in does not leave it dim and the node never draws brighter than vanilla.
                if (templateGroup != null && _restingAlpha >= 0f)
                    group.alpha = _restingAlpha;
                group.blocksRaycasts = false;
                group.interactable = false;
                // Staged so no copied component wakes (Y4NGZUI's fade driver reads the group's alpha
                // in Awake); stays inactive until it pops in on screen, as vanilla's do.
                clone.SetActive(false);
                clone.transform.SetParent(template.parent, false);
                Graphic[] graphics = clone.GetComponentsInChildren<Graphic>(true);
                for (int i = 0; i < graphics.Length; i++)
                    graphics[i].raycastTarget = false;

                TextMeshProUGUI[] texts = clone.GetComponentsInChildren<TextMeshProUGUI>(true);
                if (texts.Length > 0)
                    texts[0].text = ForemanPingPatch.PingHeaderText(pinger != null ? pinger.playerUsername : null);

                GrabbableObject item = root != null ? root.GetComponentInParent<GrabbableObject>() : null;
                bool isScrap = kind == ForemanPingPatch.MarkKind.Item
                    && item != null
                    && item.itemProperties != null
                    && item.itemProperties.isScrap;

                Node node = new Node
                {
                    Hud = hud,
                    GameObject = clone,
                    Rect = clone.GetComponent<RectTransform>(),
                    Animator = clone.GetComponent<Animator>(),
                    SubText = texts.Length > 1 ? texts[1] : null,
                    ColorNumber = ForemanPingPatch.ScanNodeColorNumber(kind, isScrap),
                    ExpiresAt = Time.time + PingUpgrade.MARK_DURATION,
                    FixedPoint = point
                };
                if (root != null)
                {
                    node.HasRoot = true;
                    node.Root = root.transform;
                    node.RootOffset = point - root.transform.position;
                    node.RootPlayer = root.GetComponent<PlayerControllerB>();
                    node.RootItem = item;
                }

                ForemanPingPatch.AddCapped(Live, node, ForemanPingPatch.MAX_LIVE_PING_NODES, EvictNodeAction);
            }
            catch (Exception ex)
            {
                if (clone != null)
                    UnityEngine.Object.Destroy(clone);
                Plugin.Log?.LogWarning($"ForemanPingScanNodes: scan node spawn failed: {ex.Message}");
            }
            finally
            {
                UnityEngine.Object.Destroy(staging);
            }
        }

        // Destroys the oldest node's clone when a new ping goes past the cap.
        private static void EvictNode(Node node)
        {
            if (node.GameObject != null)
                UnityEngine.Object.Destroy(node.GameObject);
        }

        /// <summary>Destroys every ping scan node; tolerates nodes Unity already destroyed with the HUD.</summary>
        internal static void ClearAll()
        {
            for (int i = 0; i < Live.Count; i++)
            {
                GameObject node = Live[i].GameObject;
                if (node != null)
                    UnityEngine.Object.Destroy(node);
            }

            Live.Clear();
        }

        [HarmonyPatch(typeof(HUDManager), "Update")]
        [HarmonyPostfix]
        private static void PostHudUpdate(HUDManager __instance)
        {
            if (Live.Count == 0)
                return;

            try
            {
                UpdateNodes(__instance);
            }
            catch (Exception ex)
            {
                // Fail closed: an empty registry returns above, so this cannot repeat every frame.
                ClearAll();
                Plugin.Log?.LogWarning($"ForemanPingScanNodes: scan node update failed; cleared: {ex.Message}");
            }
        }

        private static void UpdateNodes(HUDManager hud)
        {
            GameNetworkManager network = GameNetworkManager.Instance;
            PlayerControllerB local = network != null ? network.localPlayerController : null;
            Camera camera = local != null ? local.gameplayCamera : null;
            // Vanilla CanPlayerScan, plus what this positioning needs.
            bool canScan = local != null
                && !local.isPlayerDead
                && !local.inSpecialInteractAnimation
                && camera != null
                && hud != null
                && hud.playerScreenRectTransform != null;

            bool flip = false;
            Vector3 eye = Vector3.zero;
            if (canScan)
            {
                hud.playerScreenRectTransform.GetWorldCorners(ScreenCorners);
                flip = IngamePlayerSettings.Instance != null && IngamePlayerSettings.Instance.flipCamera;
                eye = camera.transform.position;
            }

            float now = Time.time;
            for (int i = Live.Count - 1; i >= 0; i--)
            {
                Node node = Live[i];
                if (node.GameObject == null
                    || node.Hud != hud
                    || now >= node.ExpiresAt
                    || (node.HasRoot && node.Root == null))
                {
                    // Vanilla nodes vanish without a fade.
                    if (node.GameObject != null)
                        UnityEngine.Object.Destroy(node.GameObject);
                    Live.RemoveAt(i);
                    continue;
                }

                // Vanilla DisableAllScanElements: hidden while the player cannot scan, then pops
                // in again once allowed.
                if (!canScan)
                {
                    if (node.GameObject.activeSelf)
                        node.GameObject.SetActive(false);
                    continue;
                }

                Vector3 point = node.HasRoot ? node.Root.position + node.RootOffset : node.FixedPoint;
                Vector3 viewport = camera.WorldToViewportPoint(point);
                bool onScreen = viewport.z > 0f
                    && viewport.x >= 0f && viewport.x <= 1f
                    && viewport.y >= 0f && viewport.y <= 1f
                    && !FollowsLocalPlayer(node, local);
                if (!onScreen)
                {
                    // An element vanilla already showed is parked off screen, not disabled; one
                    // never shown stays inactive until its first time on screen.
                    if (node.GameObject.activeSelf)
                        node.Rect.position = OffScreenPosition;
                    continue;
                }

                if (!node.GameObject.activeSelf)
                {
                    node.GameObject.SetActive(true);
                    if (node.Animator != null)
                        node.Animator.SetInteger(ColorNumberHash, node.ColorNumber);
                }

                int metres = ForemanPingPatch.PingDistanceMetres(Vector3.Distance(eye, point));
                if (metres != node.ShownMetres && node.SubText != null)
                {
                    node.ShownMetres = metres;
                    node.SubText.text = ForemanPingPatch.PingDistanceText(metres);
                }

                float x = viewport.x;
                node.Rect.position = flip
                    ? Vector3.Lerp(Vector3.Lerp(ScreenCorners[3], ScreenCorners[0], x), Vector3.Lerp(ScreenCorners[2], ScreenCorners[1], x), viewport.y)
                    : Vector3.Lerp(Vector3.Lerp(ScreenCorners[0], ScreenCorners[3], x), Vector3.Lerp(ScreenCorners[1], ScreenCorners[2], x), viewport.y);
            }
        }

        // A node on the local player, or on an item the local player holds, would sit in their
        // own view.
        private static bool FollowsLocalPlayer(Node node, PlayerControllerB local)
        {
            if (node.RootPlayer != null && node.RootPlayer == local)
                return true;

            return node.RootItem != null && node.RootItem.isHeld && node.RootItem.playerHeldBy == local;
        }
    }
}
