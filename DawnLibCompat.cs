using System;
using System.Runtime.CompilerServices;
using Dawn;
using UnityEngine;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Thin isolation shim over DawnLib for the courier drone's runtime assets and the token
    /// coins' network prefabs and scrap items. Each call stays isolated behind a NoInlining method
    /// so DawnLib is only touched when the caller runs.
    /// </summary>
    internal static class DawnLibCompat
    {
        internal const string ItemNamespace = "y4ngz_upgrades";

        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
        internal static void FixMixerGroups(GameObject prefab)
        {
            DawnLib.FixMixerGroups(prefab);
        }

        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
        internal static void RegisterNetworkPrefab(GameObject prefab)
        {
            DawnLib.RegisterNetworkPrefab(prefab);
        }

        /// <summary>
        /// Defines <paramref name="item"/> as interior scrap under <c>yfourngz_upgrades:</c><paramref name="itemKey"/> (DawnLib's spelling of the namespace <c>y4ngz_upgrades</c>)
        /// with one weight on every moon. DawnLib applies the weight on every
        /// <c>RoundManager.SpawnScrapInLevel</c>; it is fixed at this call, so a config change
        /// applies at the next launch. Zero still defines the entry and keeps it out of the spawn.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
        internal static void RegisterScrapItem(string itemKey, Item item, int weight)
        {
            NamespacedKey<DawnItemInfo> key = NamespacedKey<DawnItemInfo>.From(ItemNamespace, itemKey);
            int clamped = Math.Max(0, weight);
            DawnLib.DefineItem(key, item, builder =>
                builder.DefineScrap(scrap => scrap.SetWeights(w => w.SetGlobalWeight(clamped))));
        }
    }
}
