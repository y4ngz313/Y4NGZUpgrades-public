using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using UnityEngine;

namespace Y4NGZUpgrades.Effects
{
    /// <summary>
    /// Finds the third-person body "metarig" of a player (the "metarig" whose parent is
    /// "ScavengerModel", never the first-person "ScavengerModelArmsOnly" viewmodel rig). The
    /// whole-hierarchy search used to run on every remote slide start and every remote mantle, so
    /// the result is cached per player and revalidated on each hit.
    /// </summary>
    internal static class EscapeArtistBodyMetarig
    {
        private const string MetarigName = "metarig";
        private const string BodyModelName = "ScavengerModel";

        private static readonly Dictionary<int, Transform> CacheByPlayer = new Dictionary<int, Transform>();

        internal static Transform Resolve(PlayerControllerB player)
        {
            if (player == null)
                return null;

            Transform playerTransform = player.transform;
            int key = player.GetInstanceID();
            if (CacheByPlayer.TryGetValue(key, out Transform cached))
            {
                if (cached != null && cached.IsChildOf(playerTransform))
                    return cached;

                CacheByPlayer.Remove(key);
            }

            Transform found = Search(player);
            if (found != null)
                CacheByPlayer[key] = found;

            return found;
        }

        /// <summary>
        /// Drops every cached transform. Called with the remote slide presentations at round
        /// start, round end and disconnect, so destroyed players do not accumulate.
        /// </summary>
        internal static void Clear()
        {
            CacheByPlayer.Clear();
        }

        private static Transform Search(PlayerControllerB player)
        {
            foreach (Transform transform in player.GetComponentsInChildren<Transform>(true))
            {
                if (string.Equals(transform.name, MetarigName, StringComparison.Ordinal)
                    && transform.parent != null
                    && string.Equals(transform.parent.name, BodyModelName, StringComparison.Ordinal))
                {
                    return transform;
                }
            }

            return null;
        }
    }
}
