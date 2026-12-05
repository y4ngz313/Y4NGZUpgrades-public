using System;
using System.Reflection;
using HarmonyLib;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Reflection seam onto the Lategame Upgrades (LGU) effect helpers whose results this mod's own
    /// player effects have to compose with. Nothing here registers, prices, displays or owns an LGU
    /// upgrade - <see cref="LguUpgradeBridge"/> does all of that. This type answers exactly one kind
    /// of question: "what value does the game actually use for X right now, given that LGU may have
    /// rewritten the instruction that reads it".
    ///
    /// LGU owns its damage-ceiling rewrite and explosion-death mitigation. The reflection
    /// reads here keep shield/revive ceilings and the Nine Lives save aligned with those
    /// effects without requiring the optional provider or altering its patches.
    /// </summary>
    internal static class LguEffectCompatibility
    {
        internal const string StimpackTypeName =
            "MoreShipUpgrades.UpgradeComponents.TierUpgrades.AttributeUpgrades.Stimpack";
        private const string BaseUpgradeTypeName =
            "MoreShipUpgrades.Misc.Upgrades.BaseUpgrade";
        private const string PlayerPatcherTypeName =
            "MoreShipUpgrades.Patches.PlayerController.PlayerControllerBPatcher";
        private const string UpgradeBusTypeName = "MoreShipUpgrades.Managers.UpgradeBus";
        private const string LguStoreTypeName = "MoreShipUpgrades.Managers.LguStore";

        /// <summary>Upgrade key LGU's own <c>PreventInstantKill</c> prefix gates on.</summary>
        private const string ExplosionResistanceUpgradeName = "Explosion Resistance";

        private static bool? _present;
        private static bool _resolved;
        private static bool _runtimeProbeBound;
        private static Assembly _providerAssembly;
        private static Func<object> _upgradeBusInstance;
        private static Func<object> _storeInstance;

        private static Func<int, int> _stimpackCeiling;
        private static Func<string, bool> _upgradeActive;
        private static Func<string, int> _upgradeLevel;
        private static FieldInfo _stimpackInstance;
        private static FieldInfo _playerHealthLevels;
        private static FieldInfo _explosionMitigationLatch;

        /// <summary>
        /// True when Lategame Upgrades is loaded at all. Plugin presence, not type discovery, for
        /// the same reason <see cref="OptionalPluginCapabilities"/> uses it: a stale type of the
        /// same name in another assembly must never switch a composition rule on.
        /// </summary>
        internal static bool Present
        {
            get
            {
                if (!_present.HasValue)
                    _present = OptionalPluginCapabilities.IsLoaded(
                        OptionalPluginCapabilities.LateGameUpgradesGuid);

                return _present.Value;
            }
        }

        /// <summary>
        /// Whether LGU's live effect state may be read right now (#493). Integrated into the
        /// player menu, the bridge's readiness decides, as it always has. Not integrated, the
        /// bridge never starts and LGU sells every upgrade for credits, so LGU's own runtime decides:
        /// its UpgradeBus and its lobby store are both alive (<see cref="IsRuntimeLive"/>). The rule
        /// is <see cref="LguEffectComposition.CanReadLiveEffects"/>.
        /// </summary>
        private static bool CanReadLive()
        {
            bool present = Present;
            bool integrated = Plugin.LguIntegrationActive;
            return LguEffectComposition.CanReadLiveEffects(
                present,
                integrated,
                integrated && LguUpgradeBridge.IsReady,
                present && !integrated && IsRuntimeLive());
        }

        /// <summary>
        /// LGU's UpgradeBus and LguStore singletons both exist as live Unity objects right now. Their
        /// creation time is never assumed - the bus comes from LGU's own startup and the store
        /// spawns with each lobby - so either one missing or destroyed simply reads as not live.
        /// Read through delegates bound once, so the per-frame probe is two calls and two Unity
        /// null checks.
        /// </summary>
        private static bool IsRuntimeLive()
        {
            if (!_runtimeProbeBound)
            {
                Assembly provider = ProviderAssembly();
                if (provider == null)
                    return false;
                _runtimeProbeBound = true;
                _upgradeBusInstance = BindInstanceGetter(provider, UpgradeBusTypeName);
                _storeInstance = BindInstanceGetter(provider, LguStoreTypeName);
            }

            return IsAlive(_upgradeBusInstance, UpgradeBusTypeName) && IsAlive(_storeInstance, LguStoreTypeName);
        }

        private static Func<object> BindInstanceGetter(Assembly provider, string typeName)
        {
            try
            {
                Type owner = provider.GetType(typeName, false);
                MethodInfo getter = owner == null ? null : AccessTools.PropertyGetter(owner, "Instance");
                if (getter != null && getter.IsStatic
                    && Delegate.CreateDelegate(typeof(Func<object>), getter, throwOnBindFailure: false)
                        is Func<object> bound)
                    return bound;

                Plugin.Log?.LogWarning(
                    "LGU compatibility: " + typeName + ".Instance is missing. Composition with Late Game "
                    + "Upgrades stands down while it is not integrated into the player menu.");
            }
            catch (Exception error)
            {
                Plugin.Log?.LogWarning(
                    "LGU compatibility: could not bind " + typeName + ".Instance: " + error.Message);
            }

            return null;
        }

        private static bool IsAlive(Func<object> instance, string typeName)
        {
            if (instance == null)
                return false;
            try
            {
                return instance() is UnityEngine.Object live && live != null;
            }
            catch (Exception error)
            {
                if (LogGate.Once("Y4NGZUpgrades.LguCompat.alive:" + typeName, LogScope.Session))
                {
                    Plugin.Log?.LogWarning(
                        "[Y4NGZUpgrades.LguCompat] Reading " + typeName + ".Instance threw " + error.GetType().Name + ": "
                        + error.Message + "; composition with Late Game Upgrades stands down while it is not integrated "
                        + "into the player menu; check the Late Game Upgrades version.");
                    Plugin.Log?.LogDebug("[Y4NGZUpgrades.LguCompat] " + typeName + ".Instance read exception: " + error);
                }

                return false;
            }
        }

        private static Assembly ProviderAssembly()
        {
            if (_providerAssembly != null)
                return _providerAssembly;
            if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(
                    OptionalPluginCapabilities.LateGameUpgradesGuid, out var plugin))
                return null;
            if (plugin.Instance == null)
            {
                if (ReferenceEquals(plugin.Instance, null))
                {
                    if (LogGate.Once("Y4NGZUpgrades.LguCompat.instance", LogScope.Session))
                        Plugin.Log?.LogWarning(
                            "[Y4NGZUpgrades.LguCompat] Late Game Upgrades is installed but has no plugin instance (it did not start); "
                            + "composition with it stands down; check the BepInEx log for a Late Game Upgrades error.");
                }
                else if (LogGate.Once("Y4NGZUpgrades.LguCompat.instanceDestroyed", LogScope.Session))
                {
                    Plugin.Log?.LogDebug(
                        "[Y4NGZUpgrades.LguCompat] Late Game Upgrades' plugin object reads as destroyed (BepInEx HideManagerGameObject = false); "
                        + "composition with it stands down.");
                }

                return null;
            }

            _providerAssembly = plugin.Instance.GetType().Assembly;
            return _providerAssembly;
        }

        /// <summary>
        /// Binds every helper once, the first time <see cref="CanReadLive"/> says LGU's state may be
        /// read. Every caller checks that first; before it a failed bind is not cached.
        /// </summary>
        private static void EnsureResolved()
        {
            if (_resolved || !Present || ProviderAssembly() == null)
                return;

            _resolved = true;

            _stimpackCeiling = Bind<Func<int, int>>(StimpackTypeName, "CheckForAdditionalHealth");
            _upgradeActive = Bind<Func<string, bool>>(BaseUpgradeTypeName, "GetActiveUpgrade");
            _upgradeLevel = Bind<Func<string, int>>(BaseUpgradeTypeName, "GetUpgradeLevel");
            Type stimpack = _providerAssembly.GetType(StimpackTypeName, false);
            _stimpackInstance = stimpack == null ? null : AccessTools.DeclaredField(stimpack, "Instance");
            _playerHealthLevels = stimpack == null ? null : AccessTools.DeclaredField(stimpack, "playerHealthLevels");

            Type playerPatcher = _providerAssembly.GetType(PlayerPatcherTypeName, false);
            _explosionMitigationLatch = playerPatcher == null
                ? null
                : AccessTools.DeclaredField(playerPatcher, "alreadyMitigated");
        }

        private static TDelegate Bind<TDelegate>(string typeName, string methodName)
            where TDelegate : class
        {
            try
            {
                Type owner = _providerAssembly.GetType(typeName, false);
                MethodInfo method = owner == null
                    ? null
                    : AccessTools.DeclaredMethod(owner, methodName);
                if (method == null || !method.IsStatic)
                {
                    Plugin.Log?.LogWarning(
                        "LGU compatibility: " + typeName + "." + methodName + " is missing. The "
                        + "matching composition rule stands down for this session.");
                    return null;
                }

                return Delegate.CreateDelegate(typeof(TDelegate), method, throwOnBindFailure: false)
                    as TDelegate;
            }
            catch (Exception error)
            {
                Plugin.Log?.LogWarning(
                    "LGU compatibility: could not bind " + typeName + "." + methodName + ": "
                    + error.Message);
                return null;
            }
        }

        /// <summary>
        /// Health ceiling the game's own damage path enforces, given this mod's
        /// <paramref name="nativeMax"/>.
        ///
        /// LGU owns the <c>DamagePlayer</c> ceiling and its purchase/revive health grants.
        /// Shield and revive consumers read the same helper once the local rank is synchronized.
        /// </summary>
        /// <returns>
        /// False when the live ceiling cannot be established; callers use their native maximum.
        /// </returns>
        internal static bool TryComposeMaxHealth(int nativeMax, out int composed)
        {
            composed = nativeMax;
            if (!Present)
                return true;
            // LGU's own DamagePlayer patch owns its ceiling; no native transpiler gate is needed.
            // Live readiness and the synchronized local rank determine when that ceiling is safe to read.
            if (!CanReadLive())
                return false;

            EnsureResolved();
            Func<int, int> ceiling = _stimpackCeiling;
            if (ceiling == null)
                return false;

            int value;
            try
            {
                if (!IsLocalHealthRankSynchronized())
                    return false;
                value = ceiling(nativeMax);
            }
            catch (Exception error)
            {
                _stimpackCeiling = null;
                Plugin.Log?.LogWarning(
                    "LGU compatibility: the Stimpack health ceiling threw, so ceiling composition "
                    + "stands down for this session: " + error.Message);
                return false;
            }

            composed = value < nativeMax ? nativeMax : value;
            return true;
        }

        private static bool IsLocalHealthRankSynchronized()
        {
            var player = GameNetworkManager.Instance?.localPlayerController;
            if (player == null || _upgradeActive == null || _upgradeLevel == null
                || _stimpackInstance == null || _playerHealthLevels == null)
                return false;

            object instance = _stimpackInstance.GetValue(null);
            if (instance == null || !(_playerHealthLevels.GetValue(instance)
                is System.Collections.Generic.Dictionary<ulong, int> levels))
                return false;

            bool published = levels.TryGetValue(player.playerSteamId, out int publishedLevel);
            return LguEffectComposition.IsHealthRankSynchronized(
                _upgradeActive("Stimpack"), _upgradeLevel("Stimpack"), published, publishedLevel);
        }

        /// <summary>
        /// True when LGU is about to convert this explosion death into survivable damage instead.
        ///
        /// Its <c>KillPlayer</c> prefix turns a <see cref="CauseOfDeath.Blast"/> kill into
        /// <c>DamagePlayer(GetExplosionDamageResistance(100))</c> and skips vanilla, but only while
        /// its own re-entrancy latch is clear; on the second pass it lets the death through. Nine
        /// Lives runs first (<c>Priority.First</c>) and would otherwise spend its once-per-round
        /// save on a death that costs the player nothing, exactly the way the existing lightning
        /// immunity is allowed to win first. The reduced damage still reaches Nine Lives through
        /// <c>DamagePlayer</c>, so deferring never removes the save - it only stops it being wasted.
        /// </summary>
        internal static bool WillMitigateExplosionDeath()
        {
            if (!CanReadLive())
                return false;

            EnsureResolved();
            Func<string, bool> active = _upgradeActive;
            FieldInfo latch = _explosionMitigationLatch;
            if (active == null || latch == null)
                return false;

            try
            {
                if (!active(ExplosionResistanceUpgradeName))
                    return false;

                return latch.GetValue(null) is bool mitigated && !mitigated;
            }
            catch (Exception error)
            {
                _upgradeActive = null;
                _explosionMitigationLatch = null;
                Plugin.Log?.LogWarning(
                    "LGU compatibility: could not read the explosion mitigation state: "
                    + error.Message);
                return false;
            }
        }
    }
}
