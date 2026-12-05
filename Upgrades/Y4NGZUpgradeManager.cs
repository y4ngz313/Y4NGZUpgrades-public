using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Y4NGZUpgrades.Upgrades
{
    public static class Y4NGZUpgradeManager
    {
        private sealed class ProgressionWallet : IUpgradeWallet
        {
            internal static readonly ProgressionWallet Instance = new ProgressionWallet();

            public bool TryReserve(string transactionId, int amount)
            {
                return ProgressionApi.TryReserveTokenSpend(transactionId, amount);
            }

            public bool Commit(string transactionId)
            {
                return ProgressionApi.CommitTokenSpend(transactionId);
            }

            public void Cancel(string transactionId)
            {
                ProgressionApi.CancelTokenSpend(transactionId);
            }
        }

        private static readonly Dictionary<string, Y4NGZUpgradeDefinition> Definitions =
            new Dictionary<string, Y4NGZUpgradeDefinition>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Y4NGZUpgradeNode> Nodes =
            new Dictionary<string, Y4NGZUpgradeNode>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<UpgradeTree, Y4NGZSkillTreeDefinition> SkillTrees =
            new Dictionary<UpgradeTree, Y4NGZSkillTreeDefinition>();
        private static readonly Dictionary<string, Y4NGZSkillTreeNodeDefinition> SkillTreeNodes =
            new Dictionary<string, Y4NGZSkillTreeNodeDefinition>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Y4NGZUpgradeMigrationRule> MigrationRules =
            new Dictionary<string, Y4NGZUpgradeMigrationRule>(StringComparer.OrdinalIgnoreCase);
        // Memoized name/id resolution. Accessors call IsUnlocked()/GetTier() every
        // frame from PlayerControllerB.Update patches; NormalizeId allocates several
        // strings per call, so successful resolutions are cached to keep the
        // steady-state path allocation-free. Cleared with ClearDefinitions().
        private static readonly Dictionary<string, string> ExactIdCache =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> ResolvedIdCache =
            new Dictionary<string, string>(StringComparer.Ordinal);
        // Cached once so the per-frame lookups and lock checks never allocate a delegate.
        private static readonly Func<string, int> LevelOf = GetLevel;
        private static readonly Func<string, bool> IsStableId = IsCatalogStableId;
        private static readonly Func<string, string> MigrationTargetOf = normalized =>
            MigrationRules.TryGetValue(normalized, out Y4NGZUpgradeMigrationRule rule) ? rule.TargetId : null;
        // Sprinter is removed; the merge stays so legacy ranks reach its refund.
        private static readonly string[] PhysicalConditioningMergeIds =
        {
            "physical_conditioning",
            "reinforced_boots",
            "climbing_gloves"
        };
        private static readonly string[] LightFeetMergeIds =
        {
            "light_feet",
            "dont_shoot",
            "don_t_shoot",
            "grounded",
            "spatial_awareness"
        };
        private static readonly string[] RemovedUpgradeIds =
        {
            "aluminium_coils",
            "escape_protocol",
            "glow_in_the_dark",
            "lithium_batteries",
            "npc",
            "locksmith",
            "mechanical_arms",
            "sleight_of_hand",
            "predator_instinct",
            "salvager",
            "bandaids",
            "stimpack",
            "deeper_pockets",
            "shoulder_check",
            "pipe_bomb",
            "bait_bomb",
            "bait_beacon",
            "flare_burst",
            "rally_call",
            // Cut because Late Game Upgrades sells the same effects, plus Veteran. Every
            // owned rank is refunded by RemovedRankRefunds; the ids are save keys, never reused.
            "back_muscles",
            "protein_powder",
            "thick_skin",
            "physical_conditioning",
            "surefooted",
            "better_scanner",
            "quick_hands",
            "quota_guard"
        };

        // saveKey -> grant id -> removed-rank refunds owed but not yet paid. NormalizeStateLevels
        // drops removed rows and clamps cut ranks on its own, so all that is owed is the tokens,
        // paid once per save through the ProgressionManager ledger.
        private static readonly Dictionary<string, Dictionary<string, RemovedRankRefunds.Grant>> PendingRemovedRankRefunds =
            new Dictionary<string, Dictionary<string, RemovedRankRefunds.Grant>>(StringComparer.OrdinalIgnoreCase);

        private static readonly string SaveDir =
            Path.Combine(Application.persistentDataPath, "Y4NGZUpgrades");
        private static readonly string SavePath =
            Path.Combine(SaveDir, "upgrade_levels.txt");

        // Owns the per-save levels and which save is live. While no save key resolves the store has
        // no current state at all, so a level can never be written somewhere unpersistable.
        private static readonly UpgradeSaveStateStore Store =
            new UpgradeSaveStateStore(SaveKey.TryGetCurrent);

        // Last save scope announced by LogResolvedSaveScope, so the line lands once per lobby.
        private static string _loggedSaveScopeKey;

        public static event Action UpgradesChanged;

        /// <summary>
        /// Republishes the upgrade set after something other than a purchase changed which rows
        /// exist - a second catalog pass, for instance, when an optional provider turned out not to
        /// support a row after all. Levels are untouched; this only tells every consumer to
        /// re-read them.
        /// </summary>
        internal static void RaiseUpgradesChanged()
        {
            UpgradesChanged?.Invoke();
        }

        public static int Currency => ProgressionApi.UpgradeCurrency;

        private static NativeUpgradePolicy _policy = NativeUpgradePolicy.AllFull;

        /// <summary>
        /// The one resolved snapshot of which native families sell what. Published by
        /// <see cref="Y4NGZUpgradeCatalog.RegisterDefaults"/> before any row is registered, so the
        /// catalog, the effects, the prices and the menu can never disagree about the active mode.
        /// </summary>
        internal static NativeUpgradePolicy CurrentPolicy
        {
            get => _policy;
            set => _policy = value ?? NativeUpgradePolicy.AllFull;
        }

        internal static NativeFamilyMode ModeOf(string upgradeId) => CurrentPolicy.ModeOf(upgradeId);

        /// <summary>
        /// True while this family's identity is still unsettled because Late Game Upgrades is
        /// installed but has not finished loading. Selling a rank now would sell an effect that is
        /// about to change meaning.
        /// </summary>
        internal static bool IsFamilyPending(string upgradeId) => CurrentPolicy.IsPending(upgradeId);

        internal static void Load()
        {
            Store.Clear();
            PendingRemovedRankRefunds.Clear();

            bool loaded = true;
            try
            {
                if (File.Exists(SavePath))
                {
                    foreach (KeyValuePair<string, UpgradeSaveState> entry in UpgradeSaveState.DecodeFile(
                                 SavePath,
                                 File.ReadAllLines(SavePath),
                                 LguUpgradeBridge.IsBridgedUpgrade,
                                 message => Plugin.Log?.LogError(message)))
                    {
                        string saveKey = entry.Key;
                        UpgradeSaveState state = entry.Value;

                        // Field Mechanic's retired unique rank becomes its full rank first,
                        // so a carried-over rank 3 is refunded below like a bought one.
                        RemovedRankRefunds.CarryOverFieldMechanicUniqueRank(state.Levels, state.UniqueLevels);

                        // Recorded before NormalizeStateLevels drops the removed rows and ranks.
                        RecordRemovedRankRefunds(saveKey, state);

                        Store.SetState(saveKey, state);
                    }
                }
            }
            catch (Exception ex)
            {
                loaded = false;
                Plugin.Log?.LogError($"[Y4NGZUpgrades] Failed to load upgrade levels: {ex}");
            }

            // ProgressionManager.Load() runs first (Plugin.cs), so every save's token ledger is
            // already in memory and the refund can be paid for all affected saves at once.
            FlushPendingRemovedRankRefunds();

            // Late Game Upgrades installed but not integrated sells the imported rows for
            // credits this session. Every save's one-time import is re-armed and written now, so
            // the next integrated load merges what was bought (the larger of the token rank and
            // LGU's) instead of driving it away. Token levels are untouched. After the refund
            // flush, because the write normalizes away removed-rank evidence; a file that did not
            // load completely is never rewritten from here.
            if (loaded && !Plugin.LguIntegrationActive
                && OptionalPluginCapabilities.IsLoaded(OptionalPluginCapabilities.LateGameUpgradesGuid))
            {
                try
                {
                    int rearmed = Store.RearmLguImports();
                    if (rearmed > 0)
                    {
                        WriteStatesToDisk();
                        Plugin.Log?.LogInfo(
                            $"[LGU] Integration is off; re-armed the one-time Late Game Upgrades import on {rearmed} save(s).");
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogError($"[Y4NGZUpgrades] Failed to re-arm the Late Game Upgrades import: {ex}");
                }
            }

            SwitchToCurrentSave();
        }

        /// <summary>
        /// Notes every removed rank this save had already bought. Must be called before
        /// NormalizeStateLevels, which drops removed rows, clamps cut ranks and drops unique records
        /// of deleted families, erasing the evidence. The legacy merges run on a copy, so the
        /// planner sees the same full ranks normalization will, without touching the stored state.
        /// </summary>
        private static void RecordRemovedRankRefunds(string saveKey, UpgradeSaveState state)
        {
            if (string.IsNullOrWhiteSpace(saveKey) || state == null)
                return;

            var merged = new UpgradeSaveState();
            foreach (KeyValuePair<string, int> pair in state.Levels)
                merged.Levels[pair.Key] = pair.Value;
            ApplyLegacyLevelMerges(merged);

            IReadOnlyList<RemovedRankRefunds.Grant> grants =
                RemovedRankRefunds.Plan(merged.Levels, state.UniqueLevels);
            if (grants.Count == 0)
                return;

            if (!PendingRemovedRankRefunds.TryGetValue(saveKey, out Dictionary<string, RemovedRankRefunds.Grant> pending))
            {
                pending = new Dictionary<string, RemovedRankRefunds.Grant>(StringComparer.OrdinalIgnoreCase);
                PendingRemovedRankRefunds[saveKey] = pending;
            }

            for (int i = 0; i < grants.Count; i++)
                pending[grants[i].GrantId] = grants[i];
        }

        private static void FlushPendingRemovedRankRefunds(string onlySaveKey = null)
        {
            if (PendingRemovedRankRefunds.Count == 0)
                return;

            foreach (string saveKey in PendingRemovedRankRefunds.Keys.ToArray())
            {
                if (onlySaveKey != null && !string.Equals(saveKey, onlySaveKey, StringComparison.OrdinalIgnoreCase))
                    continue;

                Dictionary<string, RemovedRankRefunds.Grant> pending = PendingRemovedRankRefunds[saveKey];
                foreach (RemovedRankRefunds.Grant grant in pending.Values.ToArray())
                {
                    // False while this save's token ledger is not loaded; the grant stays pending.
                    if (!ProgressionManager.TryApplyLedgeredTokenGrant(saveKey, grant.GrantId, grant.Tokens))
                        continue;

                    pending.Remove(grant.GrantId);
                    Plugin.Log?.LogInfo(
                        $"[Y4NGZUpgrades] {grant.DisplayName} {grant.Detail} was removed; save '{saveKey}' is refunded {grant.Tokens} token(s).");
                }

                if (pending.Count == 0)
                    PendingRemovedRankRefunds.Remove(saveKey);
            }
        }

        internal static void Save()
        {
            try
            {
                // The switch writes the live state back into the store before re-pointing, so
                // pending mutations survive a save that lands on a different (or no) key.
                if (!SwitchToCurrentSave())
                    return;

                WriteStatesToDisk();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[Y4NGZUpgrades] Failed to save upgrade levels: {ex}");
            }
        }

        /// <summary>True once a save key resolves and the live state is addressable.</summary>
        internal static bool HasCurrentSave => Store.Current != null;
        internal static string CurrentSaveKey => Store.CurrentKey;

        /// <summary>The manager-owned save state; null until a save identity resolves.</summary>
        internal static UpgradeSaveState CurrentSaveState => Store.Current;

        internal static bool ImportLguLevel(string id, int level)
        {
            return Store.Current != null && Store.Current.ImportLguLevel(id, Math.Max(0, level));
        }

        internal static void ClearLguImport(string id)
        {
            Store.Current?.ClearLguImport(id);
        }

        // Import must reach disk before the bridge retires LGU's copy of these ranks.
        internal static void PersistLguImport()
        {
            if (Store.Current == null)
                throw new InvalidOperationException("No save for LGU ownership migration.");
            WriteStatesToDisk();
        }

        internal static bool SwitchToCurrentSave()
        {
            string previousKey = Store.CurrentKey;
            if (!Store.SwitchToCurrentSave())
                return false;

            UpgradeSaveState state = Store.Current;

            // Both of these are ledgered per save in ProgressionManager, so re-running them on
            // every save switch is a no-op after the first application. The refund is recorded
            // before NormalizeStateLevels below drops the removed ranks.
            RecordRemovedRankRefunds(Store.CurrentKey, state);
            FlushPendingRemovedRankRefunds(Store.CurrentKey);

            NormalizeStateLevels(state);
            ProgressionManager.ApplyOverachieverRankBonusBackfill();

            // A save-scope change is an upgrade change for everyone downstream. Without this a
            // joining client's real tiers never reach the host (it keeps the all-zero set published
            // while the store was unpointed) and Chameleon, Scavenger, Veteran, Field Mechanic and
            // Field Operations do nothing for every non-host player.
            if (!string.Equals(previousKey, Store.CurrentKey, StringComparison.OrdinalIgnoreCase))
            {
                LogResolvedSaveScope(Store.CurrentKey);
                UpgradesChanged?.Invoke();
            }

            return true;
        }

        /// <summary>
        /// Joining a friend's lobby moves every store onto the HOST's save, which is by
        /// design but reads as lost progress. Say which profile is live, once per scope.
        /// </summary>
        private static void LogResolvedSaveScope(string key)
        {
            if (string.IsNullOrWhiteSpace(key)
                || string.Equals(key, _loggedSaveScopeKey, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _loggedSaveScopeKey = key;
            if (key.StartsWith(SaveIdentityNames.HostKeyPrefix, StringComparison.OrdinalIgnoreCase))
            {
                Plugin.Log?.LogInfo(
                    "[Y4NGZUpgrades] Upgrade profile: " + DescribeSaveScope(key)
                    + ". Your own solo progress is untouched and returns when you host or play alone.");
                return;
            }

            Plugin.Log?.LogInfo("[Y4NGZUpgrades] Upgrade profile: " + DescribeSaveScope(key) + ".");
        }

        /// <summary>
        /// The resolved profile as one line, for the purchase-menu header. The log
        /// above and the menu must never disagree, so both derive it from the live store key.
        /// </summary>
        internal static string DescribeResolvedSaveScope() => DescribeSaveScope(Store.CurrentKey);

        private static string DescribeSaveScope(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return "no active save";

            if (key.StartsWith(SaveIdentityNames.HostKeyPrefix, StringComparison.OrdinalIgnoreCase))
                return "crew save of host " + key.Substring(SaveIdentityNames.HostKeyPrefix.Length);

            int separator = key.IndexOf('#');
            return "solo save " + (separator > 0 ? key.Substring(0, separator) : key);
        }

        internal static IReadOnlyCollection<string> GetKnownSaveKeys()
        {
            return Store.Keys;
        }

        /// <summary>
        /// Clears whole saves. Both ownership records live on the same state object, so a reset
        /// takes the unique-only ranks with the full-native ones and nothing can be re-granted
        /// from metadata left behind.
        /// </summary>
        internal static int DeleteForKeys(IEnumerable<string> keys)
        {
            int removed = Store.RemoveKeys(keys);
            if (removed > 0)
            {
                WriteStatesToDisk();
                UpgradesChanged?.Invoke();
            }
            return removed;
        }

        internal static void ClearDefinitions()
        {
            Definitions.Clear();
            Nodes.Clear();
            SkillTrees.Clear();
            SkillTreeNodes.Clear();
            MigrationRules.Clear();
            ExactIdCache.Clear();
            ResolvedIdCache.Clear();
        }

        internal static void RegisterDefinition(Y4NGZUpgradeDefinition definition)
        {
            if (definition == null || string.IsNullOrWhiteSpace(definition.Id))
                return;

            Definitions[definition.Id] = definition;
            Nodes[definition.Id] = new Y4NGZUpgradeNode(definition);
            InvalidateResolutionCaches();
        }

        internal static void RegisterSkillTree(Y4NGZSkillTreeDefinition definition)
        {
            if (definition == null)
                return;

            SkillTrees[definition.Tree] = definition;
        }

        internal static void RegisterSkillTreeNode(Y4NGZSkillTreeNodeDefinition definition)
        {
            if (definition == null || string.IsNullOrWhiteSpace(definition.UpgradeId))
                return;

            SkillTreeNodes[definition.UpgradeId] = definition;
        }

        internal static void RegisterMigrationRule(Y4NGZUpgradeMigrationRule rule)
        {
            if (rule == null
                || string.IsNullOrWhiteSpace(rule.SourceId)
                || string.IsNullOrWhiteSpace(rule.TargetId)
                || string.Equals(rule.SourceId, rule.TargetId, StringComparison.OrdinalIgnoreCase))
                return;

            MigrationRules[rule.SourceId] = rule;
            InvalidateResolutionCaches();
        }

        /// <summary>
        /// Misses are memoized too, so anything that can change a resolution -
        /// registering a definition or a migration rule - has to drop both caches, otherwise a
        /// late-registered row stays invisible for the rest of the session.
        /// </summary>
        private static void InvalidateResolutionCaches()
        {
            ExactIdCache.Clear();
            ResolvedIdCache.Clear();
        }

        public static IReadOnlyList<Y4NGZUpgradeNode> GetUpgradeNodes()
        {
            return Nodes.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static IReadOnlyList<Y4NGZSkillTreeDefinition> GetSkillTrees()
        {
            return SkillTrees.Values.OrderBy(x => x.Order).ToList();
        }

        public static IReadOnlyList<Y4NGZSkillTreeNodeDefinition> GetSkillTreeNodes()
        {
            return SkillTreeNodes.Values
                .OrderBy(TreeOrderOf)
                .ThenBy(x => x.Tier)
                .ThenBy(x => x.CatalogOrder)
                .ToList();
        }

        /// <summary>
        /// The tree's own nodes, by tier then catalog order. Rows on the flat UPGRADES page
        /// are not part of any tree: no branch lines, no gates, no investment.
        /// </summary>
        public static IReadOnlyList<Y4NGZSkillTreeNodeDefinition> GetSkillTreeNodes(UpgradeTree tree)
        {
            return SkillTreeNodes.Values
                .Where(x => x.Tree == tree && !x.FlatCatalog)
                .OrderBy(x => x.Tier)
                .ThenBy(x => x.CatalogOrder)
                .ToList();
        }

        /// <summary>
        /// The flat UPGRADES page, ordered by each row's Tree setting, tier and catalog order.
        /// Empty unless the catalog registered imported rows flat: the separate-catalog layout,
        /// or LGU-only mode with Late Game Upgrades installed.
        /// </summary>
        public static IReadOnlyList<Y4NGZSkillTreeNodeDefinition> GetFlatCatalogNodes()
        {
            return SkillTreeNodes.Values
                .Where(x => x.FlatCatalog)
                .OrderBy(TreeOrderOf)
                .ThenBy(x => x.Tier)
                .ThenBy(x => x.CatalogOrder)
                .ToList();
        }

        private static int TreeOrderOf(Y4NGZSkillTreeNodeDefinition node)
        {
            if (SkillTrees.TryGetValue(node.Tree, out Y4NGZSkillTreeDefinition tree))
                return tree.Order;

            // A flat row whose Tree is General sorts after the class trees even when no General
            // tree is registered.
            return node.Tree == UpgradeTree.General ? int.MaxValue - 1 : int.MaxValue;
        }

        public static Y4NGZSkillTreeNodeDefinition GetSkillTreeNode(string idOrName)
        {
            string id = ResolveId(idOrName);
            if (id != null && SkillTreeNodes.TryGetValue(id, out Y4NGZSkillTreeNodeDefinition node))
                return node;

            // A dormant native id must not select its imported namesake after a mode change.
            if (IsCatalogStableId(idOrName))
                return null;

            string normalized = Y4NGZUpgradeDefinition.NormalizeId(idOrName);
            foreach (Y4NGZSkillTreeNodeDefinition candidate in SkillTreeNodes.Values)
            {
                if (string.Equals(candidate.DisplayName, idOrName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Y4NGZUpgradeDefinition.NormalizeId(candidate.DisplayName), normalized, StringComparison.OrdinalIgnoreCase))
                    return candidate;
            }

            return null;
        }

        /// <summary>Live levels of the registered tree nodes (not UPGRADES-page rows) in that tree.</summary>
        public static int GetTreeInvestment(UpgradeTree tree)
        {
            int total = 0;
            foreach (Y4NGZSkillTreeNodeDefinition node in SkillTreeNodes.Values)
            {
                if (node == null || node.Tree != tree || node.FlatCatalog)
                    continue;

                total += Mathf.Max(0, GetLevel(node.UpgradeId));
            }

            return total;
        }

        /// <summary>
        /// The one lock rule: <see cref="UpgradeTreeRules.Evaluate"/> over the node's gate,
        /// its tree's live investment and its effective requirements. An owned node is never locked.
        /// </summary>
        internal static UpgradeLock GetUpgradeLock(Y4NGZSkillTreeNodeDefinition node, int currentLevel)
        {
            if (node == null || currentLevel > 0)
                return UpgradeLock.None;

            // The investment walk only matters when there is a gate to compare it with.
            int treeRanks = node.GateRequirement > 0 ? GetTreeInvestment(node.Tree) : 0;
            return UpgradeTreeRules.Evaluate(
                currentLevel, node.GateRequirement, treeRanks, node.PrerequisiteUpgradeIds, LevelOf);
        }

        /// <summary>
        /// The name a requirement is listed under: the registered definition's, else its tree node's,
        /// else the id itself.
        /// </summary>
        public static string GetUpgradeDisplayName(string upgradeId)
        {
            if (Definitions.TryGetValue(upgradeId, out Y4NGZUpgradeDefinition definition))
                return definition.Name;

            Y4NGZSkillTreeNodeDefinition skillNode = GetSkillTreeNode(upgradeId);
            return skillNode != null ? skillNode.DisplayName : upgradeId;
        }

        public static Y4NGZUpgradeNode GetUpgradeNode(string idOrName)
        {
            string id = ResolveId(idOrName);
            return id != null && Nodes.TryGetValue(id, out Y4NGZUpgradeNode node) ? node : null;
        }

        public static bool IsUnlocked(string idOrName)
        {
            return GetLevel(idOrName) > 0;
        }

        public static bool IsExactUnlocked(string idOrName)
        {
            return GetExactLevel(idOrName) > 0;
        }

        /// <summary>
        /// The live level: what the menu, purchases, gates, prerequisites and tree investment
        /// read. A row that sells fewer levels than it stores shows how many of its live
        /// ranks the stored rank has reached.
        /// </summary>
        public static int GetLevel(string idOrName)
        {
            string id = ResolveId(idOrName);
            if (id == null || !Definitions.TryGetValue(id, out Y4NGZUpgradeDefinition definition))
                return 0;

            LiveRankLadder ladder = definition.LiveLadder;
            return ladder == null
                ? Store.GetLevel(id, definition.MaxTier, CurrentPolicy.RecordOf(id))
                : ladder.Project(Store.GetLevel(id, ladder.StoredCap, CurrentPolicy.RecordOf(id)));
        }

        /// <summary>
        /// The stored rank effects read. For a row with a live ladder this is the record's
        /// own rank clamped to its authored cap, never the live level count, so a stored rank 2
        /// keeps its battery capability while only one level is sold.
        /// </summary>
        public static int GetExactLevel(string idOrName)
        {
            if (string.IsNullOrWhiteSpace(idOrName) || Store.Current == null)
                return 0;

            if (!ExactIdCache.TryGetValue(idOrName, out string id))
            {
                id = ResolveExactId(idOrName);

                // Misses are memoized too (as null), so a dead accessor never re-runs NormalizeId
                // plus a full linear scan on every frame. The caches are
                // dropped by RegisterDefinition/RegisterMigrationRule, which keeps late registration
                // discoverable without paying for it per call.
                ExactIdCache[idOrName] = id;
            }

            if (id == null || !Definitions.TryGetValue(id, out Y4NGZUpgradeDefinition definition))
                return 0;

            return Store.GetLevel(
                id,
                definition.LiveLadder?.StoredCap ?? definition.MaxTier,
                CurrentPolicy.RecordOf(id));
        }

        /// <summary>
        /// The full-native ranks this save owns, whatever the live policy sells. Always clamped
        /// to the authored catalog row, never to a smaller live variant: a reduced MaxTier is not
        /// a save migration, and dormant full ranks must come back intact.
        /// </summary>
        internal static int GetFullNativeLevel(string upgradeId)
        {
            if (string.IsNullOrWhiteSpace(upgradeId) || Store.Current == null)
                return 0;

            int maxTier = UpgradeCatalogTable.TryGet(upgradeId, out UpgradeCatalogTable.Entry entry)
                ? entry.MaxTier
                : int.MaxValue;
            return Store.GetLevel(upgradeId, maxTier, UpgradeRankRecord.Full);
        }

        /// <summary>
        /// The unique-only ranks this save owns, including the ones its full-native ranks have
        /// already earned. Zero for a row that has no unique variant.
        /// </summary>
        internal static int GetUniqueOnlyLevel(string upgradeId)
        {
            if (string.IsNullOrWhiteSpace(upgradeId) || Store.Current == null)
                return 0;
            if (!NativeUpgradeFamilies.TryGet(upgradeId, out NativeUpgradeFamily family)
                || family.UniqueVariant == null)
            {
                return 0;
            }

            return Store.GetLevel(
                upgradeId, family.UniqueVariant.RankCount, UpgradeRankRecord.UniqueOnly);
        }

        /// <summary>
        /// Exact (non-migrating) id/display-name resolution, or null.
        ///
        /// An exact display-name match wins over a normalized-id match unless the caller
        /// passed a registered id verbatim. `NormalizeId("Veteran")` is `"veteran"`, which is the
        /// Overachiever row's stable id, so an id-first order would return Overachiever's
        /// level for a lookup by the Veteran row's display name. Ids are lower_snake_case, so an
        /// ordinal comparison against the stored id is what separates "an id" from "a display name".
        /// </summary>
        private static string ResolveExactId(string idOrName)
        {
            if (Definitions.TryGetValue(idOrName, out Y4NGZUpgradeDefinition byId)
                && string.Equals(byId.Id, idOrName, StringComparison.Ordinal))
            {
                return byId.Id;
            }

            // A catalog stable id passed verbatim resolves only to itself, and a removed id to
            // nothing. "back_muscles" (a removed id) or a hidden family id must not fall through to
            // the display-name scan, where it would match the imported "Back Muscles" row and hand
            // the LGU rank to a caller asking for the native perk. Ordinal: "Veteran" is a
            // display name, "veteran" is an id.
            if (IsCatalogStableId(idOrName))
                return null;

            foreach (Y4NGZUpgradeDefinition candidate in Definitions.Values)
            {
                if (string.Equals(candidate.Name, idOrName, StringComparison.OrdinalIgnoreCase))
                    return candidate.Id;
            }

            string normalized = Y4NGZUpgradeDefinition.NormalizeId(idOrName);
            if (Definitions.ContainsKey(normalized))
                return normalized;

            foreach (Y4NGZUpgradeDefinition candidate in Definitions.Values)
            {
                if (string.Equals(
                        Y4NGZUpgradeDefinition.NormalizeId(candidate.Name),
                        normalized,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return candidate.Id;
                }
            }

            return null;
        }

        /// <summary>
        /// A catalog stable id or a removed id passed verbatim (ordinal), as opposed to a display
        /// name. Removed ids count because several share a normalized name with an imported row
        /// (back_muscles, protein_powder, better_scanner, quick_hands).
        /// </summary>
        private static bool IsCatalogStableId(string value)
        {
            return value != null
                && ((UpgradeCatalogTable.TryGet(value, out UpgradeCatalogTable.Entry entry)
                     && string.Equals(entry.Id, value, StringComparison.Ordinal))
                    || Array.IndexOf(RemovedUpgradeIds, value) >= 0);
        }

        public static void SetLevel(string idOrName, int level)
        {
            SetLevelCore(idOrName, level, null, null);
        }

        /// <summary>
        /// An auto-grant may only mutate the same save whose LGU ranks earned it. The save switch
        /// must occur before checking identity because a pending host/save scope can resolve here.
        /// </summary>
        internal static bool TrySetLevelForSave(
            string idOrName, int level, string expectedKey, UpgradeSaveState expectedState)
        {
            return expectedState != null && !string.IsNullOrWhiteSpace(expectedKey)
                && SetLevelCore(idOrName, level, expectedKey, expectedState);
        }

        private static bool SetLevelCore(
            string idOrName, int level, string expectedKey, UpgradeSaveState expectedState)
        {
            string id = ResolveId(idOrName);
            if (id == null || !Definitions.TryGetValue(id, out Y4NGZUpgradeDefinition definition))
                return false;

            // Without a resolvable save key the write would land on state nothing persists.
            if (!SwitchToCurrentSave())
            {
                Plugin.Log?.LogWarning(
                    $"[Y4NGZUpgrades] Ignored level change for '{id}': no save is active yet.");
                return false;
            }

            if (expectedState != null
                && (!ReferenceEquals(Store.Current, expectedState)
                    || !string.Equals(Store.CurrentKey, expectedKey, StringComparison.OrdinalIgnoreCase)))
                return false;

            UpgradeSaveState state = Store.Current;
            // Reset and debug writes address the record the row actually sells, so clearing a
            // unique-only rank cannot be undone by stale full-native metadata and vice versa.
            Dictionary<string, int> ranks = state.RanksFor(CurrentPolicy.RecordOf(id));
            // The argument is a live level; a live ladder stores it as that level's own rank.
            int clamped = Mathf.Clamp(level, 0, definition.MaxTier);
            if (definition.LiveLadder != null)
                clamped = definition.LiveLadder.StoredRankFor(clamped);
            if (clamped <= 0)
                ranks.Remove(id);
            else
                ranks[id] = clamped;

            Save();
            ApplyOverachieverBackfillFor(id);
            UpgradesChanged?.Invoke();
            return true;
        }

        /// <summary>
        /// Overachiever only pays for ranks gained after purchase, so buying or tiering it up has
        /// to settle up for the ranks already earned. Idempotent per save per tier.
        /// </summary>
        private static void ApplyOverachieverBackfillFor(string upgradeId)
        {
            if (string.Equals(upgradeId, OverachieverUpgrade.UPGRADE_ID, StringComparison.OrdinalIgnoreCase))
                ProgressionManager.ApplyOverachieverRankBonusBackfill();
        }

        public static int GetCurrentPrice(string idOrName)
        {
            Y4NGZUpgradeNode node = GetUpgradeNode(idOrName);
            return node?.GetCurrentPrice() ?? int.MaxValue;
        }

        /// <param name="quotedPrice">
        /// Price the caller displayed to the player. The purchase is refused outright when the live
        /// price no longer agrees, so a menu label and the charge can never diverge. Pass
        /// <see cref="UpgradePurchaseFlow.NoQuotedPrice"/> for non-interactive callers.
        /// </param>
        public static Y4NGZUpgradePurchaseResult Purchase(
            string idOrName,
            int quotedPrice = UpgradePurchaseFlow.NoQuotedPrice)
        {
            Y4NGZUpgradeNode node = GetUpgradeNode(idOrName);
            // Unknown upgrade, family still resolving, host settings not here yet,
            // save key not resolved: UpgradePurchaseGuard keeps that order.
            Y4NGZUpgradePurchaseResult? refusal = UpgradePurchaseGuard.Refusal(
                node != null,
                node?.Id,
                IsFamilyPending,
                () => UpgradeTreeSettingsSource.PurchasesWaitingForHost,
                SwitchToCurrentSave);
            if (refusal.HasValue)
                return refusal.Value;
            if (!LguUpgradeBridge.TryCreatePurchase(node.Id, out IUpgradePurchaseEffect effect))
                return Y4NGZUpgradePurchaseResult.ProviderUnavailable;

            int level = GetLevel(node.Id);
            if (level >= node.Definition.MaxTier)
                return Y4NGZUpgradePurchaseResult.Maxed;

            UpgradeLock locks = GetUpgradeLock(GetSkillTreeNode(node.Id), level);
            if ((locks & UpgradeLock.Gate) != 0)
                return Y4NGZUpgradePurchaseResult.GateLocked;

            if ((locks & UpgradeLock.Requires) != 0)
                return Y4NGZUpgradePurchaseResult.PrerequisiteLocked;

            // The quote belongs to one resolved catalog. If a family changes mode before the
            // commit the purchase is refused even when the new numeric price happens to match.
            int generation = CurrentPolicy.Generation;
            UpgradeRankRecord record = CurrentPolicy.RecordOf(node.Id);
            string transactionId = "upgrade_purchase:" + node.Id + ":" + Guid.NewGuid().ToString("N");
            UpgradePurchaseOutcome outcome = UpgradePurchaseFlow.TryPurchase(
                Store,
                node.Id,
                node.Definition.MaxTier,
                node.GetPriceForLevel,
                quotedPrice,
                ProgressionWallet.Instance,
                transactionId,
                out int chargedPrice,
                out int newLevel,
                effect,
                record,
                () => CurrentPolicy.Generation == generation,
                node.Definition.LiveLadder,
                error =>
                {
                    if (LogGate.Once("Y4NGZUpgrades.Purchase.apply:" + node.Id))
                        Plugin.Log?.LogWarning(
                            $"[Y4NGZUpgrades.Purchase] Applying '{node.Id}' threw {error.GetType().Name}: {error.Message}; the purchase was refused without charge; check the provider mod that supplies this upgrade.");
                    Plugin.Log?.LogDebug(error.ToString());
                });

            switch (outcome)
            {
                case UpgradePurchaseOutcome.Success:
                    break;
                case UpgradePurchaseOutcome.Maxed:
                    return Y4NGZUpgradePurchaseResult.Maxed;
                case UpgradePurchaseOutcome.SaveUnavailable:
                    return Y4NGZUpgradePurchaseResult.SaveUnavailable;
                case UpgradePurchaseOutcome.ProviderUnavailable:
                    return Y4NGZUpgradePurchaseResult.ProviderUnavailable;
                case UpgradePurchaseOutcome.CatalogChanged:
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades] Refused '{node.Id}': the upgrade catalog changed while the purchase was in flight.");
                    return Y4NGZUpgradePurchaseResult.PriceChanged;
                case UpgradePurchaseOutcome.PriceChanged:
                    Plugin.Log?.LogWarning(
                        $"[Y4NGZUpgrades] Refused '{node.Id}': quoted {quotedPrice} token(s), live price is {node.GetCurrentPrice()}.");
                    return Y4NGZUpgradePurchaseResult.PriceChanged;
                default:
                    return Y4NGZUpgradePurchaseResult.NotEnoughCurrency;
            }

            Save();
            ApplyOverachieverBackfillFor(node.Id);
            UpgradesChanged?.Invoke();
            Plugin.Log?.LogInfo(
                $"[Y4NGZUpgrades] Purchased '{node.Id}' level {newLevel} for {chargedPrice} token(s) on save '{Store.CurrentKey}'.");
            return Y4NGZUpgradePurchaseResult.Success;
        }

        private static string ResolveId(string idOrName)
        {
            if (string.IsNullOrWhiteSpace(idOrName))
                return null;

            if (ResolvedIdCache.TryGetValue(idOrName, out string cached))
                return cached;

            // The decision order lives in UpgradeIdLookup so the deterministic checks run it.
            // Every answer is cached, the fallback too. RegisterDefinition and
            // RegisterMigrationRule drop the cache, so a late-registered definition is still
            // discoverable.
            string id = UpgradeIdLookup.Resolve(idOrName, Definitions, MigrationTargetOf, IsStableId);
            ResolvedIdCache[idOrName] = id;
            return id;
        }

        private static void NormalizeStateLevels(UpgradeSaveState state)
        {
            if (state == null)
                return;

            ApplyLegacyLevelMerges(state);

            for (int i = 0; i < RemovedUpgradeIds.Length; i++)
            {
                string removedId = RemovedUpgradeIds[i];
                if (!SkillTreeNodes.ContainsKey(removedId))
                    state.Levels.Remove(removedId);
            }

            foreach (string id in state.Levels.Keys.ToList())
            {
                // LGU's host can expose more ranks than the authored default, or
                // temporarily expose fewer. Only the live view is capped; owned
                // ranks survive provider/config changes in the persisted state.
                if (LguUpgradeBridge.IsBridgedUpgrade(id))
                {
                    if (state.Levels[id] <= 0)
                        state.Levels.Remove(id);
                    continue;
                }
                if (!Definitions.TryGetValue(id, out Y4NGZUpgradeDefinition definition))
                {
                    // A catalog row can be unregistered on purpose: its optional provider is
                    // absent, or the player switched it off in config. Keep those
                    // purchased levels dormant in the save so neither uninstalling an
                    // integration nor flipping a switch destroys progress. GetLevel still
                    // returns zero without a live definition, so the hidden upgrade cannot apply.
                    if (UpgradeCatalogTable.TryGet(id, out UpgradeCatalogTable.Entry catalogEntry))
                    {
                        int dormantLevel = Mathf.Clamp(state.Levels[id], 0, catalogEntry.MaxTier);
                        if (dormantLevel <= 0)
                            state.Levels.Remove(id);
                        else
                            state.Levels[id] = dormantLevel;
                        continue;
                    }

                    if (!SkillTreeNodes.ContainsKey(id))
                        state.Levels.Remove(id);
                    continue;
                }

                // Always the authored catalog cap, never the live definition's: a unique-only
                // variant sells fewer ranks than the row was authored with, and clamping the full
                // record to it would read a reduced MaxTier as a save migration.
                int clamped = Mathf.Clamp(state.Levels[id], 0, CatalogCapFor(id, definition));
                if (clamped <= 0)
                    state.Levels.Remove(id);
                else
                    state.Levels[id] = clamped;
            }

            NormalizeUniqueLevels(state);
        }

        /// <summary>
        /// Folds legacy ids into the rows that replaced them. RecordRemovedRankRefunds runs these
        /// same steps on a copy first, so the refund reads the full ranks normalization sees.
        /// </summary>
        private static void ApplyLegacyLevelMerges(UpgradeSaveState state)
        {
            ApplyMigrationRules(state);
            MergeLevels(state, "physical_conditioning", PhysicalConditioningMergeIds);
            MergeLevels(state, "light_feet", LightFeetMergeIds);
        }

        /// <summary>
        /// The authored rank count for a row, which is what the persisted full record is measured
        /// in. Falls back to the live definition for ids the catalog does not carry (migrated
        /// legacy keys).
        /// </summary>
        private static int CatalogCapFor(string id, Y4NGZUpgradeDefinition definition)
        {
            return UpgradeCatalogTable.TryGet(id, out UpgradeCatalogTable.Entry entry)
                ? entry.MaxTier
                : definition.MaxTier;
        }

        /// <summary>
        /// Keeps the unique-only record inside its variant's rank count and writes the credit the
        /// save's full-native ranks have already earned straight through. Writing it through is
        /// what makes the credit idempotent and independent of any one-time marker: a full rank
        /// bought later still grants its milestone, and a unique rank bought on its own is never
        /// promoted back into a full-native rank. A record whose family no longer exists (Stagger,
        /// Firm Footing, Field Lighting) is dropped: RemovedRankRefunds already recorded its
        /// refund from the raw save before normalization.
        /// </summary>
        private static void NormalizeUniqueLevels(UpgradeSaveState state)
        {
            foreach (string id in state.UniqueLevels.Keys.ToList())
            {
                if (!NativeUpgradeFamilies.TryGet(id, out NativeUpgradeFamily owner)
                    || owner.UniqueVariant == null)
                {
                    state.UniqueLevels.Remove(id);
                }
            }

            IReadOnlyList<NativeUpgradeFamily> families = NativeUpgradeFamilies.All;
            for (int i = 0; i < families.Count; i++)
            {
                NativeUpgradeFamily family = families[i];
                NativeUpgradeVariant variant = family.UniqueVariant;
                if (variant == null)
                    continue;

                state.UniqueLevels.TryGetValue(family.NativeId, out int stored);
                state.Levels.TryGetValue(family.NativeId, out int fullRank);
                int earned = Mathf.Clamp(
                    Mathf.Max(stored, variant.ProjectFullRank(fullRank)), 0, variant.RankCount);
                if (earned > 0)
                    state.UniqueLevels[family.NativeId] = earned;
                else
                    state.UniqueLevels.Remove(family.NativeId);
            }
        }

        private static void MergeLevels(UpgradeSaveState state, string targetId, string[] sourceIds)
        {
            if (state == null || sourceIds == null)
                return;

            // A row hidden by its Enabled switch (or by a missing optional provider) is never
            // registered, so a merge keyed on Definitions alone would skip it, and the sweep in
            // NormalizeStateLevels would then delete every legacy sub-id, because they are neither
            // catalog rows nor tree nodes. The catalog table has every live target row, so the levels
            // stay in the save and come back when the row is switched on again. The cap comes from
            // the table first because this is a legacy full-record repair, measured in authored ranks
            // even when the live definition is a smaller unique-only variant. A removed target
            // (Sprinter) merges uncapped: its rank only feeds the refund planner, which pays at most
            // the ranks the row sold, and the removed-id sweep in NormalizeStateLevels then drops it.
            int maxTier;
            if (UpgradeCatalogTable.TryGet(targetId, out UpgradeCatalogTable.Entry catalogEntry))
                maxTier = catalogEntry.MaxTier;
            else if (Definitions.TryGetValue(targetId, out Y4NGZUpgradeDefinition target))
                maxTier = target.MaxTier;
            else
                maxTier = int.MaxValue;

            int mergedLevel = state.Levels.TryGetValue(targetId, out int existing) ? existing : 0;
            for (int i = 0; i < sourceIds.Length; i++)
            {
                string sourceId = sourceIds[i];
                if (state.Levels.TryGetValue(sourceId, out int sourceLevel))
                    mergedLevel = Mathf.Max(mergedLevel, sourceLevel);
            }

            for (int i = 0; i < sourceIds.Length; i++)
            {
                if (!string.Equals(sourceIds[i], targetId, StringComparison.OrdinalIgnoreCase))
                    state.Levels.Remove(sourceIds[i]);
            }

            mergedLevel = Mathf.Clamp(mergedLevel, 0, maxTier);
            if (mergedLevel > 0)
                state.Levels[targetId] = mergedLevel;
            else
                state.Levels.Remove(targetId);
        }

        private static void ApplyMigrationRules(UpgradeSaveState state)
        {
            if (state == null || MigrationRules.Count == 0)
                return;

            foreach (Y4NGZUpgradeMigrationRule rule in MigrationRules.Values)
            {
                if (!state.Levels.TryGetValue(rule.SourceId, out int sourceLevel))
                    continue;

                int mergedLevel = sourceLevel;
                if (state.Levels.TryGetValue(rule.TargetId, out int targetLevel))
                    mergedLevel = Mathf.Max(mergedLevel, targetLevel);

                if (UpgradeCatalogTable.TryGet(rule.TargetId, out UpgradeCatalogTable.Entry targetEntry))
                    mergedLevel = Mathf.Clamp(mergedLevel, 0, targetEntry.MaxTier);
                else if (Definitions.TryGetValue(rule.TargetId, out Y4NGZUpgradeDefinition targetDefinition))
                    mergedLevel = Mathf.Clamp(mergedLevel, 0, targetDefinition.MaxTier);

                state.Levels.Remove(rule.SourceId);
                if (mergedLevel > 0)
                    state.Levels[rule.TargetId] = mergedLevel;
            }
        }

        private static void WriteStatesToDisk()
        {
            Directory.CreateDirectory(SaveDir);

            var lines = new List<string>();
            foreach (KeyValuePair<string, UpgradeSaveState> pair in Store.Entries.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                    continue;

                UpgradeSaveState state = pair.Value ?? new UpgradeSaveState();
                NormalizeStateLevels(state);
                lines.Add(state.Encode(pair.Key));
            }

            SaveDataFile.WriteAllLinesAtomic(SavePath, lines);
        }
    }
}
