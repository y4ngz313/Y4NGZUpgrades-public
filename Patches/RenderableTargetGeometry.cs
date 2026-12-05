using GameNetcodeStuff;
using Unity.Netcode;
using UnityEngine;

namespace Y4NGZUpgrades.Patches
{
    // Uncached renderable-root and world-centre lookups shared by the outline and mark patches.
    internal static class RenderableTargetGeometry
    {
        internal static GameObject ResolveRenderableRoot(GameObject preferredRoot, GameObject fallbackRoot)
        {
            if (HasUsableRenderer(preferredRoot))
                return preferredRoot;

            if (HasUsableRenderer(fallbackRoot))
                return fallbackRoot;

            Transform cursor = preferredRoot != null ? preferredRoot.transform.parent : null;
            while (cursor != null)
            {
                if (HasUsableRenderer(cursor.gameObject))
                    return cursor.gameObject;

                NetworkObject networkObject = cursor.GetComponent<NetworkObject>();
                if (networkObject != null)
                    return cursor.gameObject;

                cursor = cursor.parent;
            }

            return preferredRoot != null ? preferredRoot : fallbackRoot;
        }

        internal static bool HasUsableRenderer(GameObject root)
        {
            if (root == null)
                return false;

            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(includeInactive: false);
            for (int i = 0; i < renderers.Length; i++)
            {
                if (IsUsableRenderer(renderers[i]))
                    return true;
            }

            return false;
        }

        internal static Vector3 ResolveRendererCenter(GameObject root, Vector3 fallback)
        {
            if (root == null)
                return fallback;

            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(includeInactive: false);
            Bounds bounds = default;
            bool hasBounds = false;
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (!IsUsableRenderer(renderer))
                    continue;

                if (!hasBounds)
                {
                    bounds = renderer.bounds;
                    hasBounds = true;
                }
                else
                {
                    bounds.Encapsulate(renderer.bounds);
                }
            }

            return hasBounds ? bounds.center : fallback;
        }

        internal static Vector3 ResolveEntranceCenter(EntranceTeleport entrance)
        {
            if (entrance == null)
                return Vector3.zero;

            return entrance.entrancePoint != null
                ? entrance.entrancePoint.position + Vector3.up * 1.2f
                : entrance.transform.position + Vector3.up * 1.2f;
        }

        internal static Vector3 ResolveEnemyCenter(EnemyAI enemy)
        {
            if (enemy == null)
                return Vector3.zero;
            if (enemy.eye != null)
                return enemy.eye.position;

            Renderer renderer = null;
            if (enemy.skinnedMeshRenderers != null)
            {
                for (int i = 0; i < enemy.skinnedMeshRenderers.Length; i++)
                {
                    if (enemy.skinnedMeshRenderers[i] == null)
                        continue;

                    renderer = enemy.skinnedMeshRenderers[i];
                    break;
                }
            }

            if (renderer == null && enemy.meshRenderers != null)
            {
                for (int i = 0; i < enemy.meshRenderers.Length; i++)
                {
                    if (enemy.meshRenderers[i] == null)
                        continue;

                    renderer = enemy.meshRenderers[i];
                    break;
                }
            }

            return renderer != null ? renderer.bounds.center : enemy.transform.position + Vector3.up * 1.2f;
        }

        internal static Vector3 ResolvePlayerCenter(PlayerControllerB player)
        {
            if (player == null)
                return Vector3.zero;
            if (player.playerGlobalHead != null)
                return player.playerGlobalHead.position;
            if (player.thisPlayerBody != null)
                return player.thisPlayerBody.position + Vector3.up * 1.4f;

            return player.transform.position + Vector3.up * 1.4f;
        }

        private static bool IsUsableRenderer(Renderer renderer)
        {
            return renderer != null
                && renderer.enabled
                && !(renderer is ParticleSystemRenderer)
                && !(renderer is LineRenderer)
                && !(renderer is TrailRenderer);
        }
    }
}
