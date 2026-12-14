using System;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using BepInEx.Configuration;
using Unity.Netcode;
using UnityEngine;
using Y4NGZUpgrades.Config;

namespace Y4NGZUpgrades.TokenCoins
{
    /// <summary>
    /// Builds the three coin prefabs and their scrap Items once, at plugin Awake, and registers
    /// them with DawnLib as interior scrap at this machine's configured weights. Everything a coin
    /// is (kind, zero value, hover line, scan text) lives on the prefab, so a coin from any spawner
    /// and a late joiner's copy are the same coin.
    /// </summary>
    internal static class TokenCoinRegistry
    {
        private const string ConfigSection = "Token Coins";
        private const int PropsLayer = 6;
        private const int ScanNodeFallbackLayer = 22;

        private static bool _registered;

        internal static void RegisterAll()
        {
            if (_registered)
                return;
            _registered = true;

            // A save switch, including the crew being fired, drops a collect still in flight.
            SaveIdentityApi.StoresRepointed += TokenCoinNet.ForgetPending;

            // Bound first, so the config file keeps its keys when the coins cannot be built.
            var weights = new int[TokenCoinRules.Denominations.Length];
            for (int i = 0; i < weights.Length; i++)
                weights[i] = BindSpawnWeight(TokenCoinRules.Denominations[i]).Value;

            if (!TokenCoinVisual.TryLoadAssets(out string problem))
            {
                Plugin.Log?.LogWarning(
                    $"[Y4NGZUpgrades.TokenCoins] Coin assets unusable: {problem}; no token coin is registered or spawns this session; " +
                    "check the package's Assets/TokenCoins folder.");
                return;
            }

            for (int i = 0; i < weights.Length; i++)
            {
                TokenCoinDenomination denomination = TokenCoinRules.Denominations[i];
                try
                {
                    BuildAndRegister(denomination, weights[i]);
                }
                catch (Exception e)
                {
                    Plugin.Log?.LogError(
                        $"[Y4NGZUpgrades.TokenCoins] {denomination.ItemName} was not registered: {e.Message}; " +
                        "it never spawns this session; check the DawnLib lines above.");
                }
            }
        }

        private static ConfigEntry<int> BindSpawnWeight(TokenCoinDenomination denomination)
        {
            string worth = denomination.Tokens == 1 ? "1 upgrade token" : $"{denomination.Tokens} upgrade tokens";
            return Y4NGZConfigFiles.BindMigrated(
                Y4NGZConfigFiles.Progression,
                ConfigSection,
                TokenCoinRules.SpawnWeightKey(denomination),
                denomination.DefaultSpawnWeight,
                new ConfigDescription(
                    $"Interior scrap weight of the {denomination.ItemName}, a coin worth {worth}: higher spawns "
                    + "it more often on every moon, 0 stops it spawning as moon scrap. Storage Locker loot is set by "
                    + "LethalCCTV's Loot Pool. Pressing E on a coin adds its tokens to your balance; it never takes "
                    + "a slot. The host's value decides. Takes effect on restart.",
                    new AcceptableValueRange<int>(0, 100)));
        }

        private static void BuildAndRegister(TokenCoinDenomination denomination, int weight)
        {
            GameObject holder = null;
            Item item = null;
            try
            {
                GameObject prefab = BuildPrefab(denomination, out holder, out PhysicsProp prop);
                item = BuildItem(denomination, prefab);
                prop.itemProperties = item;

                DawnLibCompat.FixMixerGroups(prefab);
                DawnLibCompat.RegisterNetworkPrefab(prefab);
                DawnLibCompat.RegisterScrapItem(denomination.Id, item, weight);
                TokenCoinDropOff.AddDisplayItem(denomination.Tokens, item);
                Plugin.Log?.LogInfo(
                    $"[Y4NGZUpgrades.TokenCoins] Registered {denomination.ItemName} " +
                    $"(hash={prefab.GetComponent<NetworkObject>().GlobalObjectIdHash}): interior weight {weight}.");
            }
            catch
            {
                if (holder != null)
                    UnityEngine.Object.DestroyImmediate(holder);
                if (item != null)
                    UnityEngine.Object.DestroyImmediate(item);
                throw;
            }
        }

        private static GameObject BuildPrefab(TokenCoinDenomination denomination, out GameObject holder, out PhysicsProp prop)
        {
            holder = new GameObject("Y4NGZ_" + denomination.Id + "_InactiveHolder");
            holder.hideFlags = HideFlags.HideAndDontSave;
            holder.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(holder);

            var root = new GameObject("Y4NGZ_" + denomination.Id + "_Prefab");
            root.transform.SetParent(holder.transform, false);
            root.layer = PropsLayer;
            root.tag = "PhysicsProp";

            NetworkObject networkObject = root.AddComponent<NetworkObject>();
            networkObject.SynchronizeTransform = true;
            networkObject.SceneMigrationSynchronization = true;
            networkObject.SpawnWithObservers = true;
            networkObject.DontDestroyWithOwner = true;
            networkObject.AutoObjectParentSync = true;
            AssignStableNetworkHash(networkObject, denomination.Id);

            Rigidbody body = root.AddComponent<Rigidbody>();
            // GrabbableObject owns falling and placement; a dynamic body would fight those writes.
            body.isKinematic = true;
            body.useGravity = false;

            AudioSource itemAudio = root.AddComponent<AudioSource>();
            itemAudio.playOnAwake = false;
            itemAudio.spatialBlend = 1f;
            itemAudio.dopplerLevel = 0f;
            itemAudio.rolloffMode = AudioRolloffMode.Logarithmic;
            itemAudio.minDistance = 1f;
            itemAudio.maxDistance = 16f;

            prop = root.AddComponent<PhysicsProp>();
            prop.grabbable = true;
            prop.grabbableToEnemies = false;
            prop.scrapValue = 0;
            prop.rotateObject = false;
            prop.propBody = body;
            prop.originalScale = Vector3.one;
            prop.customGrabTooltip = TokenCoinRules.Prompt(denomination);

            TokenCoinVisualResult visual = TokenCoinVisual.Build(root, denomination);
            // Spans the hovering coin's spin and bob, so the E prompt and vanilla's grab ray find the coin the player sees.
            BoxCollider pickupCollider = root.AddComponent<BoxCollider>();
            pickupCollider.isTrigger = false;
            pickupCollider.center = visual.LocalBounds.center;
            pickupCollider.size = visual.LocalBounds.size;
            prop.propColliders = new Collider[] { pickupCollider };
            prop.mainObjectRenderer = visual.Renderer;

            BuildScanNode(root, pickupCollider, denomination);
            root.AddComponent<TokenCoin>().DenominationId = denomination.Id;
            return root;
        }

        /// <summary>A scrap node like vanilla's gold bar's, worth nothing, naming the tokens instead,
        /// at the hovering coin's centre.</summary>
        private static void BuildScanNode(GameObject root, BoxCollider pickupCollider, TokenCoinDenomination denomination)
        {
            var scanObject = new GameObject("ScanNode");
            scanObject.transform.SetParent(root.transform, false);
            int scanLayer = LayerMask.NameToLayer("ScanNode");
            scanObject.layer = scanLayer >= 0 ? scanLayer : ScanNodeFallbackLayer;
            scanObject.transform.localPosition = pickupCollider.center;

            BoxCollider scanCollider = scanObject.AddComponent<BoxCollider>();
            scanCollider.isTrigger = true;
            scanCollider.size = pickupCollider.size + Vector3.one * 0.08f;

            // Without its own body this trigger joins the root's kinematic compound and the scan
            // ray resolves to the root, which carries no ScanNodeProperties.
            Rigidbody scanBody = scanObject.AddComponent<Rigidbody>();
            scanBody.isKinematic = true;
            scanBody.useGravity = false;

            ScanNodeProperties scanNode = scanObject.AddComponent<ScanNodeProperties>();
            scanNode.headerText = denomination.ItemName;
            scanNode.subText = TokenCoinRules.ScanSubText(denomination);
            scanNode.maxRange = 13;
            scanNode.minRange = 1;
            scanNode.requiresLineOfSight = true;
            scanNode.nodeType = 2;
            scanNode.creatureScanID = -1;
            scanNode.scrapValue = 0;
        }

        private static Item BuildItem(TokenCoinDenomination denomination, GameObject prefab)
        {
            Item item = ScriptableObject.CreateInstance<Item>();
            item.name = "Y4NGZ_" + denomination.Id + "_Item";
            item.itemName = denomination.ItemName;
            item.spawnPrefab = prefab;
            item.spawnPositionTypes = new List<ItemGroup>();
            item.isScrap = true;
            item.itemSpawnsOnGround = true;
            // Zero bounds and zero worth: nothing that rolls a scrap value gives a coin one.
            item.minValue = 0;
            item.maxValue = 0;
            item.creditsWorth = 0;
            item.weight = 1f;
            item.twoHanded = false;
            item.twoHandedAnimation = false;
            item.canBeGrabbedBeforeGameStart = true;
            item.disallowUtilitySlot = true;
            item.isConductiveMetal = false;
            item.requiresBattery = false;
            item.canBeInspected = false;
            item.saveItemVariable = false;
            item.syncGrabFunction = false;
            item.syncUseFunction = false;
            item.syncDiscardFunction = false;
            item.syncInteractLRFunction = false;
            item.toolTips = Array.Empty<string>();
            item.meshVariants = Array.Empty<Mesh>();
            item.materialVariants = Array.Empty<Material>();
            item.itemIcon = TokenCoinVisual.Icon(denomination);
            // The root sits this far above the floor; the visual hovers above it.
            item.verticalOffset = TokenCoinVisual.RootGroundOffset;
            item.floorYOffset = 0;
            item.restingRotation = Vector3.zero;
            item.rotationOffset = Vector3.zero;
            item.positionOffset = Vector3.zero;
            item.meshOffset = false;
            item.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(item);
            return item;
        }

        /// <summary>Every peer derives the same prefab hash from the plugin and the coin id, so the
        /// host's spawn resolves to this prefab on every client.</summary>
        private static void AssignStableNetworkHash(NetworkObject networkObject, string id)
        {
            uint hash;
            using (MD5 md5 = MD5.Create())
            {
                byte[] bytes = md5.ComputeHash(Encoding.UTF8.GetBytes(Plugin.Guid + ".TokenCoin." + id));
                hash = BitConverter.ToUInt32(bytes, 0);
            }

            FieldInfo field =
                typeof(NetworkObject).GetField("GlobalObjectIdHash", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? typeof(NetworkObject).GetField("<GlobalObjectIdHash>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null)
                throw new MissingFieldException(typeof(NetworkObject).FullName, "GlobalObjectIdHash");
            field.SetValue(networkObject, hash);
        }
    }
}
