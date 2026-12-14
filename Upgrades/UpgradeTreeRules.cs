using System;
using System.Collections.Generic;
using System.Text;
using Y4NGZUpgrades.Gui;

namespace Y4NGZUpgrades.Upgrades
{
    /// <summary>
    /// The skill tree an upgrade's Tree setting names (#806). The four class values equal the
    /// <see cref="Y4NGZSkillTreeClass"/> values. General is no tree: no rank gate and no
    /// requirements.
    /// </summary>
    public enum UpgradeTree
    {
        Enforcer = 0,
        Ghost = 1,
        Technician = 2,
        Foreman = 3,
        General = 4,
        Single = 5
    }

    /// <summary>What keeps an unowned upgrade from being bought. Both flags can be set.</summary>
    [Flags]
    internal enum UpgradeLock
    {
        None = 0,

        /// <summary>The class tree does not hold enough ranks for the node's tier yet.</summary>
        Gate = 1,

        /// <summary>At least one required upgrade is not owned.</summary>
        Requires = 2
    }

    /// <summary>One registered catalog row as the rules see it, in catalog order.</summary>
    internal readonly struct UpgradeRuleInput
    {
        internal UpgradeRuleInput(
            string id,
            string displayName,
            UpgradeTree settingTree,
            bool onTreePage,
            string[] requires,
            int firstRankPrice,
            int rankSupply)
        {
            Id = id ?? string.Empty;
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? Id : displayName;
            SettingTree = settingTree;
            OnTreePage = onTreePage;
            Requires = requires ?? Array.Empty<string>();
            FirstRankPrice = firstRankPrice;
            RankSupply = rankSupply;
        }

        internal string Id { get; }

        /// <summary>The name the tree draws on the node; it sets the node's width (#806 overflow rule).</summary>
        internal string DisplayName { get; }
        internal UpgradeTree SettingTree { get; }

        /// <summary>False for an imported row on the separate UPGRADES page: no tree rules apply.</summary>
        internal bool OnTreePage { get; }

        /// <summary>The parsed Requires setting, in listed order.</summary>
        internal string[] Requires { get; }

        /// <summary>The configured first-rank price (`Prices - Unlock Cost`); it sets the tier.</summary>
        internal int FirstRankPrice { get; }

        /// <summary>Ranks this row sells toward its class tree's gates.</summary>
        internal int RankSupply { get; }
    }

    /// <summary>One row after the rules ran: where it sits and what it needs.</summary>
    internal sealed class ResolvedUpgradeNode
    {
        internal ResolvedUpgradeNode(
            string id,
            UpgradeTree tree,
            bool onTreePage,
            int tier,
            int row,
            int gate,
            string[] requires)
        {
            Id = id;
            Tree = tree;
            OnTreePage = onTreePage;
            Tier = tier;
            Row = row;
            Gate = gate;
            Requires = requires ?? Array.Empty<string>();
        }

        internal string Id { get; }
        internal UpgradeTree Tree { get; }
        internal bool OnTreePage { get; }
        internal int Tier { get; }

        /// <summary>The row the tree draws it in: its tier, or deeper when a requirement sits deeper.</summary>
        internal int Row { get; }

        internal int Gate { get; }

        /// <summary>The requirements that count, in listed order.</summary>
        internal string[] Requires { get; }
    }

    /// <summary>Why the rules ignored one requirement (#806).</summary>
    internal enum IgnoredRequirementReason
    {
        /// <summary>The row names itself.</summary>
        Self,

        /// <summary>No catalog row has that id.</summary>
        Unknown,

        /// <summary>
        /// A catalog row this pass did not register: switched off, its provider missing or not
        /// offering it, or hidden by the LGU Upgrade Mode.
        /// </summary>
        NotActive,

        /// <summary>A tree-page row of another class tree.</summary>
        OtherTree,

        /// <summary>A tree-page row in GENERAL.</summary>
        GeneralRow,

        /// <summary>A row on the separate UPGRADES page.</summary>
        OffTreePage,

        /// <summary>The row itself is in GENERAL, which keeps no requirements.</summary>
        GeneralDropsAll,

        /// <summary>Accepting it would close a requirement loop.</summary>
        LoopEdge
    }

    /// <summary>One requirement the rules ignored, and why.</summary>
    internal readonly struct IgnoredRequirement
    {
        internal IgnoredRequirement(
            string rowId,
            UpgradeTree rowTree,
            string requirementId,
            UpgradeTree requirementTree,
            IgnoredRequirementReason reason)
        {
            RowId = rowId;
            RowTree = rowTree;
            RequirementId = requirementId;
            RequirementTree = requirementTree;
            Reason = reason;
        }

        /// <summary>The row whose Requires setting listed it.</summary>
        internal string RowId { get; }

        internal UpgradeTree RowTree { get; }

        /// <summary>The id as listed.</summary>
        internal string RequirementId { get; }

        /// <summary>The required row's Tree setting when this pass registered it; otherwise General.</summary>
        internal UpgradeTree RequirementTree { get; }

        internal IgnoredRequirementReason Reason { get; }
    }

    /// <summary>
    /// One upgrade the Perks tree could not fit, moved to GENERAL for this resolution (#806): the
    /// class tree it left, the width it needed, and the log line for the move.
    /// </summary>
    internal readonly struct UpgradeOverflowMove
    {
        internal UpgradeOverflowMove(string upgradeId, UpgradeTree fromTree, string displayName, double need)
        {
            UpgradeId = upgradeId;
            FromTree = fromTree;
            DisplayName = displayName;
            Need = need;
        }

        internal string UpgradeId { get; }
        internal UpgradeTree FromTree { get; }
        internal string DisplayName { get; }

        /// <summary>The width the tree needed before this upgrade moved, in layout units.</summary>
        internal double Need { get; }

        /// <summary>The log line for this move; the logger supplies its own prefix.</summary>
        internal string Line => SkillTreeLayout.FormatOverflowLog(UpgradeTreeRules.FormatTree(FromTree), Need, DisplayName);
    }

    /// <summary>The result of one <see cref="UpgradeTreeRules.Resolve"/> run.</summary>
    internal sealed class UpgradeTreeResolution
    {
        private static readonly int[] NoGates = new int[UpgradeTreeRules.TierCount];

        private readonly Dictionary<string, ResolvedUpgradeNode> _nodes;
        private readonly int[][] _classGates;

        internal UpgradeTreeResolution(
            Dictionary<string, ResolvedUpgradeNode> nodes,
            int[][] classGates,
            bool hasGeneral,
            IReadOnlyList<IgnoredRequirement> ignored,
            IReadOnlyList<UpgradeOverflowMove> moved)
        {
            _nodes = nodes;
            _classGates = classGates;
            HasGeneral = hasGeneral;
            Ignored = ignored;
            Moved = moved;
            Notes = UpgradeTreeRules.FormatNotes(moved, ignored);
        }

        /// <summary>An on-tree row resolved to the General tree.</summary>
        internal bool HasGeneral { get; }

        /// <summary>
        /// Every requirement the rules ignored, in a fixed order: step 3 in row order and then
        /// listed order, then step 4's loop edges in the same order.
        /// </summary>
        internal IReadOnlyList<IgnoredRequirement> Ignored { get; }

        /// <summary>
        /// The upgrades whose class tree overflowed the Perks page, moved to GENERAL for this
        /// resolution only, in the order they moved. The settings never change.
        /// </summary>
        internal IReadOnlyList<UpgradeOverflowMove> Moved { get; }

        /// <summary>
        /// The log lines: one per <see cref="Moved"/> upgrade, then <see cref="Ignored"/>'s: one
        /// per ignored requirement, except one per GENERAL row for everything that row dropped.
        /// </summary>
        internal IReadOnlyList<string> Notes { get; }

        internal bool TryGet(string id, out ResolvedUpgradeNode node)
        {
            node = null;
            return id != null && _nodes.TryGetValue(id, out node);
        }

        /// <summary>The gate for each tier of <paramref name="tree"/>, indexed by (tier - 1). A copy; General gates nothing.</summary>
        internal int[] GatesFor(UpgradeTree tree)
        {
            int index = (int)tree;
            int[] gates = index >= 0 && index < _classGates.Length ? _classGates[index] : NoGates;
            return (int[])gates.Clone();
        }
    }

    /// <summary>
    /// The skill-tree rules (#806): an upgrade's Tree, Requires and first-rank price decide its
    /// tree, tier, drawn row, gate and effective requirements. Every peer runs the same inputs
    /// through the same steps, so the host's settings give every player the same tree.
    ///
    /// Unity-free on purpose: the deterministic checks run these exact rules.
    /// </summary>
    internal static class UpgradeTreeRules
    {
        internal const int TierCount = 4;

        /// <summary>The longest id a Requires setting or the wire form accepts.</summary>
        internal const int MaxIdLength = 64;

        private const int ClassTreeCount = 4;
        private static readonly int[] DefaultTierGates = { 0, 3, 7, 11 };

        /// <summary>Class ranks a tier needs before anything limits it: 0/3/7/11.</summary>
        internal static int DefaultTierGate(int tier)
        {
            return DefaultTierGates[ClampTier(tier) - 1];
        }

        /// <summary>The tier a first-rank price sets: the price clamped to 1..4.</summary>
        internal static int TierForPrice(int firstRankPrice)
        {
            return ClampTier(firstRankPrice);
        }

        /// <summary>
        /// Reads a Tree setting: ENFORCER, GHOST, TECHNICIAN, FOREMAN or GENERAL, trimmed and in
        /// any case. Anything else, numbers included, is invalid.
        /// </summary>
        internal static bool TryParseTree(string raw, out UpgradeTree tree)
        {
            tree = UpgradeTree.General;
            if (raw == null)
                return false;

            string value = raw.Trim();
            for (int i = 0; i <= (int)UpgradeTree.Single; i++)
            {
                if (string.Equals(value, FormatTree((UpgradeTree)i), StringComparison.OrdinalIgnoreCase))
                {
                    tree = (UpgradeTree)i;
                    return true;
                }
            }

            return false;
        }

        internal static string FormatTree(UpgradeTree tree)
        {
            switch (tree)
            {
                case UpgradeTree.Enforcer: return "ENFORCER";
                case UpgradeTree.Ghost: return "GHOST";
                case UpgradeTree.Technician: return "TECHNICIAN";
                case UpgradeTree.Foreman: return "FOREMAN";
                case UpgradeTree.General: return "GENERAL";
                case UpgradeTree.Single: return "SINGLE";
                default: return tree.ToString().ToUpperInvariant();
            }
        }

        /// <summary>
        /// Reads a Requires setting. Empty means no requirements. Ids are split on commas,
        /// trimmed, lower-cased, and a repeat keeps its first place; every id must be 1-64
        /// lower-case letters, digits and underscores, otherwise the whole value is invalid. Unknown ids
        /// and the upgrade itself are not a parse error: the rules drop them with a note.
        /// </summary>
        internal static bool TryParseRequires(string raw, out string[] ids)
        {
            ids = Array.Empty<string>();
            if (string.IsNullOrWhiteSpace(raw))
                return true;

            var parsed = new List<string>();
            string[] tokens = raw.Split(',');
            for (int i = 0; i < tokens.Length; i++)
            {
                string token = tokens[i].Trim();
                if (token.Length == 0)
                    continue;

                token = token.ToLowerInvariant();
                if (token.Length > MaxIdLength || !IsIdForm(token))
                    return false;
                if (!parsed.Contains(token))
                    parsed.Add(token);
            }

            ids = parsed.ToArray();
            return true;
        }

        internal static string FormatRequires(IReadOnlyList<string> ids)
        {
            if (ids == null || ids.Count == 0)
                return string.Empty;

            var parts = new string[ids.Count];
            for (int i = 0; i < ids.Count; i++)
                parts[i] = ids[i];
            return string.Join(", ", parts);
        }

        /// <summary>Lower-case letters, digits and underscores, at least one character.</summary>
        internal static bool IsIdForm(string value)
        {
            if (string.IsNullOrEmpty(value))
                return false;

            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_')
                    continue;
                return false;
            }

            return true;
        }

        internal static UpgradeTree FromClass(Y4NGZSkillTreeClass treeClass)
        {
            return (UpgradeTree)(int)treeClass;
        }

        /// <summary>
        /// The one lock rule. An owned upgrade (<paramref name="currentLevel"/> above 0) is never
        /// locked. Otherwise <see cref="UpgradeLock.Gate"/> while the tree holds fewer ranks than
        /// the gate, and <see cref="UpgradeLock.Requires"/> while any required upgrade is unowned.
        /// </summary>
        internal static UpgradeLock Evaluate(
            int currentLevel,
            int gate,
            int treeRanks,
            IReadOnlyList<string> requires,
            Func<string, int> levelOf)
        {
            if (currentLevel > 0)
                return UpgradeLock.None;

            UpgradeLock locks = UpgradeLock.None;
            if (gate > 0 && treeRanks < gate)
                locks |= UpgradeLock.Gate;

            if (requires != null && levelOf != null)
            {
                for (int i = 0; i < requires.Count; i++)
                {
                    if (levelOf(requires[i]) <= 0)
                    {
                        locks |= UpgradeLock.Requires;
                        break;
                    }
                }
            }

            return locks;
        }

        /// <summary>
        /// Runs the rules over the registered rows in catalog order. Steps 1-4 settle each row's
        /// tree, tier and accepted requirements; steps 5-7 derive rows, gates and nodes from them.
        /// </summary>
        internal static UpgradeTreeResolution Resolve(
            IReadOnlyList<UpgradeRuleInput> rows,
            Func<string, bool> isCatalogId)
        {
            var ignored = new List<IgnoredRequirement>();
            var moved = new List<UpgradeOverflowMove>();
            List<RuleRow> work = ResolveMembershipAndRequirements(rows, isCatalogId, ignored);
            ResolveOverflow(work, isCatalogId, ignored, moved);
            return ResolveRowsAndGates(work, ignored, moved);
        }

        // The overflow outcome of the last resolution, per class tree, keyed by the tree's exact
        // layout inputs: Measure is the expensive call and every catalog pass re-resolves.
        private static readonly OverflowMemo[] OverflowMemos = new OverflowMemo[ClassTreeCount];
        private static readonly object OverflowMemoLock = new object();

        /// <summary>
        /// The overflow step, between steps 4 and 5 (#806). For each class tree it draws the tree
        /// as the Perks page would; while the drawing is wider than the page and the layout names
        /// an upgrade to give up, that upgrade is treated as GENERAL for this resolution (the
        /// settings are untouched), the requirement steps run again without it and the rows are
        /// recomputed. Steps 5-7 then run on the result, so gates no longer count the moved
        /// upgrade's ranks. Pure in the rows: every peer that resolves the host's snapshot moves
        /// the same upgrades.
        /// </summary>
        private static void ResolveOverflow(
            List<RuleRow> work,
            Func<string, bool> isCatalogId,
            List<IgnoredRequirement> ignored,
            List<UpgradeOverflowMove> moved)
        {
            var byId = new Dictionary<string, RuleRow>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < work.Count; i++)
                byId[work[i].Id] = work[i];

            AssignRows(work);
            for (int tree = 0; tree < ClassTreeCount; tree++)
            {
                var classTree = (UpgradeTree)tree;
                List<SkillTreeLayoutNode> layout = LayoutNodes(work, classTree);
                if (layout.Count == 0)
                    continue;

                string key = OverflowKey(work, classTree);
                UpgradeOverflowMove[] remembered = RememberedOverflow(tree, key);
                if (remembered != null)
                {
                    for (int m = 0; m < remembered.Length; m++)
                        byId[remembered[m].UpgradeId].Tree = UpgradeTree.General;
                    if (remembered.Length > 0)
                        RequalifyRows(work, byId, isCatalogId, ignored);
                    moved.AddRange(remembered);
                    continue;
                }

                var found = new List<UpgradeOverflowMove>();
                while (true)
                {
                    SkillTreeFit fit = SkillTreeLayout.Measure(layout);
                    string candidate = fit.OverflowCandidateId;
                    if (fit.Fits || candidate == null)
                        break;

                    RuleRow row = byId[candidate];
                    found.Add(new UpgradeOverflowMove(row.Id, classTree, row.DisplayName, fit.Need));
                    row.Tree = UpgradeTree.General;
                    RequalifyRows(work, byId, isCatalogId, ignored);
                    layout = LayoutNodes(work, classTree);
                }

                UpgradeOverflowMove[] outcome = found.ToArray();
                lock (OverflowMemoLock)
                    OverflowMemos[tree] = new OverflowMemo(key, outcome);
                moved.AddRange(outcome);
            }
        }

        /// <summary>
        /// Steps 3-4 and 5 again after a row changed tree. Candidates, Edges and the ignored list
        /// are rebuilt from the rows' listed requirements; nothing from the earlier run is kept.
        /// </summary>
        private static void RequalifyRows(
            List<RuleRow> work,
            Dictionary<string, RuleRow> byId,
            Func<string, bool> isCatalogId,
            List<IgnoredRequirement> ignored)
        {
            ignored.Clear();
            FilterRequirements(work, byId, isCatalogId, ignored);
            AcceptRequirementEdges(work, ignored);
            AssignRows(work);
        }

        /// <summary>The on-tree rows of one class tree as the layout takes them, in catalog order.</summary>
        private static List<SkillTreeLayoutNode> LayoutNodes(List<RuleRow> work, UpgradeTree tree)
        {
            var nodes = new List<SkillTreeLayoutNode>();
            for (int i = 0; i < work.Count; i++)
            {
                RuleRow row = work[i];
                if (!row.OnTreePage || row.Tree != tree)
                    continue;

                var requires = new string[row.Edges.Count];
                for (int e = 0; e < requires.Length; e++)
                    requires[e] = row.Edges[e].Id;
                // Work order is catalog order, so the position ranks the rows as the catalog index does.
                nodes.Add(new SkillTreeLayoutNode(row.Id, row.DisplayName, i, row.Tier, row.Row, requires));
            }

            return nodes;
        }

        /// <summary>
        /// Everything the overflow outcome of one tree depends on: each on-tree row's id, name,
        /// tier, row, accepted requirements and, because a move can free a requirement that was
        /// ignored as a loop, the requirements step 3 kept.
        /// </summary>
        private static string OverflowKey(List<RuleRow> work, UpgradeTree tree)
        {
            var key = new StringBuilder();
            for (int i = 0; i < work.Count; i++)
            {
                RuleRow row = work[i];
                if (!row.OnTreePage || row.Tree != tree)
                    continue;

                key.Append(row.Id).Append('\u0001')
                    .Append(row.DisplayName).Append('\u0001')
                    .Append(row.Tier).Append('\u0001')
                    .Append(row.Row).Append('\u0001');
                AppendRowIds(key, row.Edges);
                key.Append('\u0001');
                AppendRowIds(key, row.Candidates);
                key.Append('\u0002');
            }

            return key.ToString();
        }

        private static void AppendRowIds(StringBuilder key, List<RuleRow> rows)
        {
            for (int i = 0; i < rows.Count; i++)
                key.Append(rows[i].Id).Append(',');
        }

        private static UpgradeOverflowMove[] RememberedOverflow(int tree, string key)
        {
            lock (OverflowMemoLock)
            {
                OverflowMemo memo = OverflowMemos[tree];
                return memo != null && string.Equals(memo.Key, key, StringComparison.Ordinal) ? memo.Moves : null;
            }
        }

        private sealed class OverflowMemo
        {
            internal OverflowMemo(string key, UpgradeOverflowMove[] moves)
            {
                Key = key;
                Moves = moves;
            }

            internal string Key { get; }
            internal UpgradeOverflowMove[] Moves { get; }
        }

        /// <summary>
        /// The log lines: one per overflow move, then one per ignored requirement in its order,
        /// except that a GENERAL row's dropped requirements share one line.
        /// </summary>
        internal static string[] FormatNotes(
            IReadOnlyList<UpgradeOverflowMove> moved,
            IReadOnlyList<IgnoredRequirement> ignored)
        {
            int movedCount = moved?.Count ?? 0;
            if (movedCount == 0 && (ignored == null || ignored.Count == 0))
                return Array.Empty<string>();

            var notes = new List<string>(movedCount + (ignored?.Count ?? 0));
            for (int i = 0; i < movedCount; i++)
                notes.Add(moved[i].Line);
            for (int i = 0; ignored != null && i < ignored.Count; i++)
            {
                IgnoredRequirement item = ignored[i];
                if (item.Reason == IgnoredRequirementReason.GeneralDropsAll)
                {
                    var dropped = new List<string> { item.RequirementId };
                    while (i + 1 < ignored.Count
                           && ignored[i + 1].Reason == IgnoredRequirementReason.GeneralDropsAll
                           && string.Equals(ignored[i + 1].RowId, item.RowId, StringComparison.Ordinal))
                    {
                        dropped.Add(ignored[++i].RequirementId);
                    }

                    notes.Add($"[UpgradeTree] {item.RowId} is in GENERAL; its requirements are ignored: "
                        + $"{FormatRequires(dropped)}.");
                    continue;
                }

                notes.Add($"[UpgradeTree] {item.RowId}: requirement '{item.RequirementId}' ignored: "
                    + $"{DescribeReason(item)}.");
            }

            return notes.ToArray();
        }

        private static string DescribeReason(IgnoredRequirement item)
        {
            switch (item.Reason)
            {
                case IgnoredRequirementReason.Self:
                    return "it is this upgrade";
                case IgnoredRequirementReason.Unknown:
                    return "no upgrade has that id";
                case IgnoredRequirementReason.NotActive:
                    return "that upgrade is not offered in this game (switched off, its mod is missing, "
                        + "or the LGU Upgrade Mode hides it)";
                case IgnoredRequirementReason.OtherTree:
                    return $"it is in the {FormatTree(item.RequirementTree)} tree, not the {FormatTree(item.RowTree)} tree";
                case IgnoredRequirementReason.GeneralRow:
                    return $"it is in GENERAL, not the {FormatTree(item.RowTree)} tree";
                case IgnoredRequirementReason.OffTreePage:
                    return $"it is on the UPGRADES page, not in the {FormatTree(item.RowTree)} tree";
                case IgnoredRequirementReason.LoopEdge:
                    return "it would close a requirement loop";
                default:
                    return item.Reason.ToString();
            }
        }

        /// <summary>Steps 1-4: membership, tier, requirement filtering and loop breaking.</summary>
        private static List<RuleRow> ResolveMembershipAndRequirements(
            IReadOnlyList<UpgradeRuleInput> rows,
            Func<string, bool> isCatalogId,
            List<IgnoredRequirement> ignored)
        {
            var work = new List<RuleRow>(rows?.Count ?? 0);
            var byId = new Dictionary<string, RuleRow>(StringComparer.OrdinalIgnoreCase);
            if (rows != null)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    UpgradeRuleInput input = rows[i];
                    if (input.Id.Length == 0 || byId.ContainsKey(input.Id))
                        continue;

                    // Steps 1-2: membership and tier.
                    var row = new RuleRow(input, TierForPrice(input.FirstRankPrice));
                    work.Add(row);
                    byId[row.Id] = row;
                }
            }

            FilterRequirements(work, byId, isCatalogId, ignored);
            AcceptRequirementEdges(work, ignored);
            return work;
        }

        /// <summary>
        /// Step 3. A General row drops every requirement. A class row keeps, in listed order, each
        /// id that is not itself, names a catalog row this pass registered, and is a tree-page row
        /// of the same tree. Each id dropped is recorded with its reason.
        /// </summary>
        private static void FilterRequirements(
            List<RuleRow> work,
            Dictionary<string, RuleRow> byId,
            Func<string, bool> isCatalogId,
            List<IgnoredRequirement> ignored)
        {
            for (int i = 0; i < work.Count; i++)
            {
                RuleRow row = work[i];
                row.Candidates.Clear();
                if (!row.OnTreePage)
                    continue;

                for (int r = 0; r < row.Listed.Length; r++)
                {
                    string requirement = row.Listed[r];
                    RuleRow target = null;
                    if (requirement != null)
                        byId.TryGetValue(requirement, out target);
                    IgnoredRequirementReason reason;
                    if (row.Tree == UpgradeTree.General)
                        reason = IgnoredRequirementReason.GeneralDropsAll;
                    else if (string.Equals(requirement, row.Id, StringComparison.OrdinalIgnoreCase))
                        reason = IgnoredRequirementReason.Self;
                    else if (isCatalogId != null && !isCatalogId(requirement))
                        reason = IgnoredRequirementReason.Unknown;
                    else if (target == null)
                        reason = IgnoredRequirementReason.NotActive;
                    else if (!target.OnTreePage)
                        reason = IgnoredRequirementReason.OffTreePage;
                    else if (target.Tree == UpgradeTree.General)
                        reason = IgnoredRequirementReason.GeneralRow;
                    else if (target.Tree != row.Tree)
                        reason = IgnoredRequirementReason.OtherTree;
                    else
                    {
                        if (!row.Candidates.Contains(target))
                            row.Candidates.Add(target);
                        continue;
                    }

                    ignored.Add(new IgnoredRequirement(
                        row.Id, row.Tree, requirement, target?.Tree ?? UpgradeTree.General, reason));
                }
            }
        }

        /// <summary>
        /// Step 4. Rows in input order, each row's kept requirements in listed order: an edge
        /// X requires Y is accepted unless Y already reaches X through accepted edges, which would
        /// close a loop. The entry that would close it is the one ignored.
        /// </summary>
        private static void AcceptRequirementEdges(List<RuleRow> work, List<IgnoredRequirement> ignored)
        {
            for (int i = 0; i < work.Count; i++)
                work[i].Edges.Clear();

            var visited = new HashSet<RuleRow>();
            var stack = new Stack<RuleRow>();
            for (int i = 0; i < work.Count; i++)
            {
                RuleRow row = work[i];
                for (int c = 0; c < row.Candidates.Count; c++)
                {
                    RuleRow target = row.Candidates[c];
                    if (Reaches(target, row, visited, stack))
                    {
                        ignored.Add(new IgnoredRequirement(
                            row.Id, row.Tree, target.Id, target.Tree, IgnoredRequirementReason.LoopEdge));
                        continue;
                    }

                    row.Edges.Add(target);
                }
            }
        }

        private static bool Reaches(RuleRow from, RuleRow target, HashSet<RuleRow> visited, Stack<RuleRow> stack)
        {
            visited.Clear();
            stack.Clear();
            stack.Push(from);
            while (stack.Count > 0)
            {
                RuleRow current = stack.Pop();
                if (ReferenceEquals(current, target))
                    return true;
                if (!visited.Add(current))
                    continue;

                for (int e = 0; e < current.Edges.Count; e++)
                    stack.Push(current.Edges[e]);
            }

            return false;
        }

        /// <summary>Steps 5-7: rows, the class gate ladders and the resolved nodes.</summary>
        private static UpgradeTreeResolution ResolveRowsAndGates(
            List<RuleRow> work,
            List<IgnoredRequirement> ignored,
            List<UpgradeOverflowMove> moved)
        {
            // Step 5: row = max(tier, row of each accepted requirement), over an acyclic graph.
            AssignRows(work);

            // Step 6: per class tree, each tier's gate is the default clamped to the ranks sold
            // in rows drawn below it, so no tree can soft-lock.
            var classGates = new int[(int)UpgradeTree.Single + 1][];
            for (int tree = 0; tree < classGates.Length; tree++)
            {
                var gates = new int[TierCount];
                if (tree == (int)UpgradeTree.General)
                {
                    classGates[tree] = gates;
                    continue;
                }
                for (int tier = 1; tier <= TierCount; tier++)
                {
                    int supply = 0;
                    for (int i = 0; i < work.Count; i++)
                    {
                        RuleRow row = work[i];
                        if (row.OnTreePage && (int)row.Tree == tree && SuppliesGate(row, tier))
                            supply += Math.Max(0, row.RankSupply);
                    }

                    gates[tier - 1] = Math.Min(DefaultTierGate(tier), supply);
                }

                classGates[tree] = gates;
            }

            // Step 7: a class row takes its own tier's gate; General and off-tree rows none.
            var nodes = new Dictionary<string, ResolvedUpgradeNode>(StringComparer.OrdinalIgnoreCase);
            bool hasGeneral = false;
            for (int i = 0; i < work.Count; i++)
            {
                RuleRow row = work[i];
                bool classRow = row.OnTreePage && row.Tree != UpgradeTree.General;
                if (row.OnTreePage && row.Tree == UpgradeTree.General)
                    hasGeneral = true;

                int gate = classRow && (int)row.Tree < classGates.Length
                    ? classGates[(int)row.Tree][row.Tier - 1]
                    : 0;
                var requires = new string[row.Edges.Count];
                for (int e = 0; e < requires.Length; e++)
                    requires[e] = row.Edges[e].Id;

                nodes[row.Id] = new ResolvedUpgradeNode(
                    row.Id, row.Tree, row.OnTreePage, row.Tier, row.Row, gate, requires);
            }

            return new UpgradeTreeResolution(nodes, classGates, hasGeneral, ignored.ToArray(), moved.ToArray());
        }

        /// <summary>
        /// Decision 16: a row's ranks count toward a tier's gate when it is drawn in a row below
        /// that tier. This is the one supply test.
        /// </summary>
        private static bool SuppliesGate(RuleRow row, int tier) => row.Row < tier;

        private static int RowOf(RuleRow row)
        {
            if (row.Row > 0)
                return row.Row;

            int drawn = row.Tier;
            for (int e = 0; e < row.Edges.Count; e++)
                drawn = Math.Max(drawn, RowOf(row.Edges[e]));
            row.Row = drawn;
            return drawn;
        }

        /// <summary>
        /// The one row rule, used by the overflow step's layout and by step 5: a row is drawn at
        /// the deepest of its tier and its accepted requirements' rows.
        /// </summary>
        private static void AssignRows(List<RuleRow> work)
        {
            for (int i = 0; i < work.Count; i++)
                work[i].Row = 0;
            for (int i = 0; i < work.Count; i++)
                RowOf(work[i]);
        }

        private static int ClampTier(int tier)
        {
            return Math.Max(1, Math.Min(TierCount, tier));
        }

        private sealed class RuleRow
        {
            internal RuleRow(UpgradeRuleInput input, int tier)
            {
                Id = input.Id;
                DisplayName = input.DisplayName;
                Tree = input.SettingTree;
                OnTreePage = input.OnTreePage;
                Listed = input.Requires;
                Tier = tier;
                RankSupply = input.RankSupply;
            }

            internal string Id { get; }
            internal string DisplayName { get; }

            /// <summary>The tree this resolution puts the row in: its setting, or General once the overflow step moved it.</summary>
            internal UpgradeTree Tree { get; set; }
            internal bool OnTreePage { get; }
            internal string[] Listed { get; }
            internal int Tier { get; }
            internal int RankSupply { get; }

            /// <summary>Requirements step 3 kept, in listed order.</summary>
            internal List<RuleRow> Candidates { get; } = new List<RuleRow>();

            /// <summary>Requirements step 4 accepted, in listed order.</summary>
            internal List<RuleRow> Edges { get; } = new List<RuleRow>();

            internal int Row { get; set; }
        }
    }
}
