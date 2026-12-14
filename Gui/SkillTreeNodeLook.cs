namespace Y4NGZUpgrades.Gui
{
    // #806 P2: how one skill tree node or grid tile looks, decided without Unity types.
    // Port of render_skilltree.py (Tree.state, draw_large_bu, draw_icon_node, draw_general) and
    // render_trees.py (_plate_border). The Unity side maps each LookRole to a Palette colour.

    internal enum SkillTreeNodeState
    {
        Owned,
        Part,
        Buyable,
        CannotAfford,
        NeedsUpgrade,
        RankGate,
        Both,
    }

    internal enum LookRole
    {
        Accent,
        Gold,
        Locked,
        Warning,
        BgInput,
        RowText,
        Body,
        Dim,
    }

    /// <summary>A palette role at an alpha.</summary>
    internal readonly struct LookTint
    {
        public readonly LookRole Role;
        public readonly float Alpha;

        public LookTint(LookRole role, float alpha)
        {
            Role = role;
            Alpha = alpha;
        }
    }

    /// <summary><c>Palette.Shade(role, Strength, Alpha)</c>: black lerped toward the role by Strength, at Alpha.</summary>
    internal readonly struct LookShade
    {
        public readonly LookRole Role;
        public readonly float Strength;
        public readonly float Alpha;

        public LookShade(LookRole role, float strength, float alpha)
        {
            Role = role;
            Strength = strength;
            Alpha = alpha;
        }
    }

    internal enum SkillTreeSmallBadge
    {
        None,
        Price,
        Check,
        Lock,
    }

    internal struct SkillTreeNodeLookInput
    {
        public int OwnedRanks;
        public int MaxRanks;
        /// <summary>A Requires entry is not owned.</summary>
        public bool RequirementMissing;
        /// <summary>The tree's rank total is below the gate for this node's tier.</summary>
        public bool RankGated;
        public int Wallet;
        /// <summary>Price of the next rank (ignored when maxed).</summary>
        public int NextRankPrice;
        /// <summary>Tree row 1-4; ignored for grid tiles.</summary>
        public int Row;
        public bool Large;
        /// <summary>GENERAL / UPGRADES tile: large look, no locks, chip on every non-maxed tile.</summary>
        public bool GridTile;
    }

    internal readonly struct SkillTreeNodeLook
    {
        public SkillTreeNodeState State { get; }
        public LookShade PlateFill { get; }
        public LookTint Frame { get; }
        /// <summary>Opacity of the whole node: 1 or 0.55.</summary>
        public float NodeAlpha { get; }
        public LookTint Icon { get; }
        public bool ShowName { get; }
        public bool ShowPips { get; }
        public int GoldPips { get; }
        /// <summary>Check glyph: top right on a large node, in the badge on a small one.</summary>
        public bool ShowCheck { get; }
        /// <summary>Lock glyph where the name goes (large) or in the badge (small).</summary>
        public bool ShowLock { get; }
        /// <summary>Chain mark, top left.</summary>
        public bool ShowChainMark { get; }
        /// <summary>Next-rank price text (large) or price badge (small).</summary>
        public bool ChipVisible { get; }
        public LookRole ChipRole { get; }
        /// <summary>Small nodes only; None on a large node.</summary>
        public SkillTreeSmallBadge Badge { get; }
        /// <summary>Frame role of the price badge (equals ChipRole); meaningful when Badge is Price.</summary>
        public LookRole BadgeFrameRole { get; }

        public SkillTreeNodeLook(
            SkillTreeNodeState state, LookShade plateFill, LookTint frame, float nodeAlpha, LookTint icon,
            bool showName, bool showPips, int goldPips, bool showCheck, bool showLock, bool showChainMark,
            bool chipVisible, LookRole chipRole, SkillTreeSmallBadge badge)
        {
            State = state;
            PlateFill = plateFill;
            Frame = frame;
            NodeAlpha = nodeAlpha;
            Icon = icon;
            ShowName = showName;
            ShowPips = showPips;
            GoldPips = goldPips;
            ShowCheck = showCheck;
            ShowLock = showLock;
            ShowChainMark = showChainMark;
            ChipVisible = chipVisible;
            ChipRole = chipRole;
            Badge = badge;
            BadgeFrameRole = chipRole;
        }
    }

    internal readonly struct TierTreeMarks
    {
        internal readonly TagRect Chip, Check, Lock, Link;
        internal TierTreeMarks(float width)
        {
            Chip = new TagRect(width / 2 + 16, 0, 20, 21);
            Check = new TagRect(width / 2 + 22, 3, 14, 14);
            Lock = new TagRect(width / 2 + 25, 2, 11, 16);
            Link = new TagRect(width / 2 - 42, 5, 12, 12);
        }
    }

    internal static class SkillTreeNodeLooks
    {
        internal static SkillTreeNodeLook TierTree(in SkillTreeNodeLookInput input, in SkillTreeNodeLook look)
        {
            bool requires = input.RequirementMissing && input.OwnedRanks == 0;
            bool maxed = input.OwnedRanks >= input.MaxRanks;
            bool gated = input.RankGated && input.OwnedRanks == 0;
            return new SkillTreeNodeLook(look.State, look.PlateFill,
                gated ? new LookTint(LookRole.Accent, 0.95f) : look.Frame, gated ? 1f : look.NodeAlpha,
                gated ? new LookTint(LookRole.Accent, 1f) : look.Icon,
                true, true, look.GoldPips, maxed, requires, requires,
                !maxed && !requires, look.ChipRole, SkillTreeSmallBadge.None);
        }

        public const float DimNodeAlpha = 0.55f;

        public static SkillTreeNodeLook Classify(in SkillTreeNodeLookInput input)
        {
            int maxRanks = input.MaxRanks;
            int owned = input.OwnedRanks < 0 ? 0 : input.OwnedRanks;
            bool maxed = owned >= maxRanks;
            bool affordable = input.Wallet >= input.NextRankPrice;

            // Part and Owned win over every lock (P1: an upgrade with a rank stays open).
            bool needsUpgrade = !input.GridTile && input.RequirementMissing;
            bool rankGate = !input.GridTile && input.RankGated;

            SkillTreeNodeState state;
            if (maxed) state = SkillTreeNodeState.Owned;
            else if (owned > 0) state = SkillTreeNodeState.Part;
            else if (rankGate && needsUpgrade) state = SkillTreeNodeState.Both;
            else if (rankGate) state = SkillTreeNodeState.RankGate;
            else if (needsUpgrade) state = SkillTreeNodeState.NeedsUpgrade;
            else state = affordable ? SkillTreeNodeState.Buyable : SkillTreeNodeState.CannotAfford;

            bool teaser = state == SkillTreeNodeState.NeedsUpgrade
                || state == SkillTreeNodeState.RankGate
                || state == SkillTreeNodeState.Both;
            bool gateLock = state == SkillTreeNodeState.RankGate || state == SkillTreeNodeState.Both;
            bool chain = state == SkillTreeNodeState.NeedsUpgrade || state == SkillTreeNodeState.Both;
            bool dim = teaser || state == SkillTreeNodeState.CannotAfford;

            // Chip: the next-rank price when it differs from the row's price (rows 1-3: the row number;
            // row 4: only above 4). A grid tile has no row, so every non-maxed tile shows it.
            bool chip;
            if (maxed || gateLock) chip = false;
            else if (input.GridTile) chip = true;
            else
            {
                int rowPrice = input.Row < 1 ? 1 : input.Row > 4 ? 4 : input.Row;
                chip = input.NextRankPrice != rowPrice || (input.Row == 4 && input.NextRankPrice > 4);
                // Row 4's price is 4, so "differs" (below 4) and "above 4" together show everything but 4.
            }

            bool large = input.Large || input.GridTile;

            // A small node's badge is empty for Needs upgrade (the chain mark takes the corner).
            if (!large && state == SkillTreeNodeState.NeedsUpgrade) chip = false;

            LookShade plate = state == SkillTreeNodeState.Owned ? new LookShade(LookRole.Accent, 0.20f, 0.96f)
                : state == SkillTreeNodeState.Part ? new LookShade(LookRole.Accent, 0.12f, 0.96f)
                : new LookShade(LookRole.BgInput, 0.45f, 0.94f);

            // Maxed keeps the open-node outline: the light (Gold) outline is the keyboard focus ring's alone. A maxed node reads by its
            // stronger fill, its check and its filled pips.
            LookTint frame = state == SkillTreeNodeState.CannotAfford ? new LookTint(LookRole.Accent, 0.45f)
                : teaser ? new LookTint(LookRole.Locked, 0.50f)
                : new LookTint(LookRole.Accent, 0.95f);

            LookTint icon = state == SkillTreeNodeState.Owned ? new LookTint(LookRole.Gold, 1f)
                : teaser ? new LookTint(LookRole.Locked, 0.50f)
                : new LookTint(LookRole.Accent, 1f);

            SkillTreeSmallBadge badge = SkillTreeSmallBadge.None;
            if (!large)
            {
                if (maxed) badge = SkillTreeSmallBadge.Check;
                else if (gateLock) badge = SkillTreeSmallBadge.Lock;
                else if (chip) badge = SkillTreeSmallBadge.Price;
            }

            return new SkillTreeNodeLook(
                state, plate, frame, dim ? DimNodeAlpha : 1f, icon,
                showName: !gateLock, showPips: !gateLock, goldPips: owned > maxRanks ? maxRanks : owned,
                showCheck: maxed, showLock: gateLock, showChainMark: chain,
                chipVisible: chip, chipRole: affordable ? LookRole.Accent : LookRole.Warning, badge: badge);
        }
    }
}
