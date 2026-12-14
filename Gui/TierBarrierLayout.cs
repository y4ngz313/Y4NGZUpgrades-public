using System;
using System.Collections.Generic;
using System.Linq;
using Y4NGZUpgrades.Upgrades;

namespace Y4NGZUpgrades.Gui;

/// <summary>Four tier bands, with one reserved frontier band. Coordinates are reference pixels.</summary>
internal sealed class TierBarrierLayout
{
    internal const double LockWidth = 96, LockHeight = 39, LockAboveRail = 21;
    internal const double ClassWidth = 100, ClassHeight = 96;
    internal readonly SkillTreeLayoutResult Layout;
    internal readonly int Frontier;
    internal readonly int Have, Gate;
    internal readonly double RailY;
    internal readonly double[] TierCentres = new double[5];
    internal readonly bool[] Open = new bool[5];
    internal readonly int[] Tiers;
    private readonly List<(int Source, int Destination)> connections = new List<(int, int)>();
    internal TagRect LockBounds => new TagRect(SkillTreeLayout.SpreadX(857, Layout.Spread) - LockWidth / 2,
        RailY - LockAboveRail, LockWidth, LockHeight);

    internal static int NextLocked(Func<int, int> have, Func<int, int> gate)
    {
        for (int tier = 1; tier <= 4; tier++)
            if (have(tier) < gate(tier)) return tier;
        return 0;
    }

    internal TierBarrierLayout(IReadOnlyList<SkillTreeLayoutNode> inputs, bool single, double spread,
        Func<int, int> have, Func<int, int> gate)
    {
        Frontier = NextLocked(have, gate);
        Have = Frontier == 0 ? 0 : have(Frontier);
        Gate = Frontier == 0 ? 0 : gate(Frontier);
        var boxes = new SkillTreeNodeBox[inputs.Count];
        var nav = new SkillTreeNavPoint[inputs.Count];
        Tiers = new int[inputs.Count];
        double width = single ? SingleTreeLayout.NodeWidth : ClassWidth;
        double height = single ? SingleTreeLayout.NodeHeight : ClassHeight;
        double bottom = single ? (Frontier == 4 ? 903 : 900) : 876;
        double viewportTop = single ? 276 : SkillTreeLayout.ContentTop;
        double cardsHeight = 0;
        for (int tier = 1; tier <= 4; tier++)
        {
            int rows = single ? (tier <= 2 ? 2 : 1) : Math.Max(1, (inputs.Count(n => n.Tier == tier) + 5) / 6);
            cardsHeight += rows * height * (have(tier) >= gate(tier) ? 1 : TierBarrierAnimation.LockedScale) + (rows - 1) * 8;
        }
        double belowGate = single ? 14 : 42, aboveRail = 88;
        double gateSpace = Frontier == 0 ? 0 : single ? 142 : 158;
        if (!single) bottom = Math.Min(SkillTreeLayout.TreeBottom - 6, Math.Max(bottom,
            viewportTop + 12 + cardsHeight + gateSpace + (Frontier == 0 ? 24 : 16)));
        if (!single && Frontier != 0)
        {
            // Wrapped class rows spend the spare bottom margin first, then tighten only the crowded gate.
            double squeeze = Math.Max(0, viewportTop + 2 + cardsHeight + gateSpace + 16 - bottom);
            belowGate -= Math.Min(22, squeeze);
            aboveRail -= Math.Max(0, squeeze - 22);
            gateSpace -= squeeze;
        }
        double gap = Math.Max(8, Math.Min(single ? 14 : 42,
            (bottom - viewportTop - (single ? 12 : 2) - cardsHeight - gateSpace) / (Frontier == 0 ? 3 : 2)));
        for (int tier = 1; tier <= 4; tier++)
        {
            Open[tier] = have(tier) >= gate(tier);
            double scale = Open[tier] ? 1 : TierBarrierAnimation.LockedScale;
            var indices = Enumerable.Range(0, inputs.Count).Where(i => inputs[i].Tier == tier)
                .OrderBy(i => inputs[i].CatalogOrder).ToArray();
            int rows = single ? (tier <= 2 ? 2 : 1) : Math.Max(1, (indices.Length + 5) / 6);
            if (tier == Frontier)
            {
                RailY = bottom - (single ? 40 : 28);
                bottom = RailY - aboveRail;
            }
            double bandHeight = rows * height * scale + (rows - 1) * 8;
            double top = bottom - bandHeight;
            TierCentres[tier] = (top + bottom) / 2;
            for (int n = 0; n < indices.Length; n++)
            {
                int i = indices[n];
                int row = n / 6, column = n % 6;
                int columns = Math.Min(6, indices.Length - row * 6);
                double x = 857 + (column - (columns - 1) / 2.0) * 112;
                if (single && SingleUpgradeTree.TryGet(inputs[i].Id, out var slot))
                {
                    row = slot.Row - (tier == 1 ? 4 : tier == 2 ? 2 : tier == 3 ? 1 : 0);
                    x = 530 + SingleTreeLayout.ColumnWidth * (slot.Column + 0.5);
                }
                double y = top + height * scale / 2 + row * (height * scale + 8);
                boxes[i] = new SkillTreeNodeBox(inputs[i], SkillTreeLayout.SpreadX(x, spread), y, width, height,
                    SingleTreeLayout.NameLines(inputs[i].Name));
                nav[i] = new SkillTreeNavPoint(inputs[i].Id, x, y);
                Tiers[i] = tier;
            }
            bottom = top - (tier + 1 == Frontier ? belowGate : gap);
        }
        var byId = Enumerable.Range(0, inputs.Count).ToDictionary(i => inputs[i].Id, StringComparer.Ordinal);
        for (int i = 0; i < inputs.Count; i++)
            foreach (string requirement in inputs[i].Requires)
                if (byId.TryGetValue(requirement, out int parent) && ConnectorVisible(Open[Tiers[parent]], Open[Tiers[i]]))
                    connections.Add((parent, i));
        Layout = new SkillTreeLayoutResult(boxes, Connectors(boxes, null, 1), nav,
            new SkillTreeFit(640, 0, Array.Empty<string>(), null), 640 * spread, spread,
            next => new TierBarrierLayout(inputs, single, next, have, gate).Layout);
    }

    internal SkillTreeLine[] ConnectorsAt(TierBarrierLayout before, double blend) => Connectors(Layout.Nodes, before, blend);

    private SkillTreeLine[] Connectors(IReadOnlyList<SkillTreeNodeBox> nodes, TierBarrierLayout before, double blend)
    {
        var bounds = new TagRect[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
        {
            SkillTreeNodeBox box = nodes[i];
            double scale = before == null ? Scale(i) : before.Scale(i) + (Scale(i) - before.Scale(i)) * blend;
            double y = before == null ? box.Y : before.Layout.Nodes[i].Y + (box.Y - before.Layout.Nodes[i].Y) * blend;
            bounds[i] = new TagRect(box.X - box.Width * scale / 2, y - box.Height * scale / 2,
                box.Width * scale, box.Height * scale);
        }
        var lines = new List<SkillTreeLine>();
        foreach (var connection in connections)
        {
            TagRect a = bounds[connection.Source], b = bounds[connection.Destination];
            lines.Add(new SkillTreeLine(nodes[connection.Source].Id, nodes[connection.Destination].Id, SkillTreeLineKind.Extra,
                a.Left + a.Width / 2, a.Top + a.Height / 2, b.Left + b.Width / 2, b.Top + b.Height / 2));
        }
        return SkillTreeLayout.ClipLines(lines, bounds);
    }

    // Extra ink stays in the empty strips either side of the original hit target.
    // Reserve the fully expanded size, including the reference font and focus margin,
    // even while locked cards are at 75%. A second column always keeps compact marks.
    internal bool HasSideRoom(int index, double measuredName, double measuredPrice)
    {
        SkillTreeNodeBox card = Layout.Nodes[index];
        if (card.Width != ClassWidth || measuredName <= 0 || measuredName > SideNameWidth
            || measuredPrice > 80 || card.X + 74 + SideNameWidth > SkillTreeLayout.SpreadX(SkillTreeLayout.NodeRight, Layout.Spread)
            || card.X - 210 < SkillTreeLayout.SpreadX(SkillTreeLayout.NodeLeft, Layout.Spread))
            return false;
        foreach (SkillTreeNodeBox other in Layout.Nodes)
            if (other.X != card.X) return false;
        return true;
    }

    internal const float SideNameWidth = 232;

    internal double Scale(int index) => Open[Tiers[index]] ? 1 : TierBarrierAnimation.LockedScale;
    internal TagRect NodeBounds(int index, double focusMargin = 4)
    {
        SkillTreeNodeBox box = Layout.Nodes[index];
        double w = (box.Width + focusMargin * 2) * Scale(index), h = (box.Height + focusMargin * 2) * Scale(index);
        return new TagRect(box.X - w / 2, box.Y - h / 2, w, h);
    }
    internal static bool ConnectorVisible(bool sourceTierOpen, bool destinationTierOpen) => sourceTierOpen && destinationTierOpen;
}
