using System;
using System.Collections.Generic;
using System.Globalization;

namespace Y4NGZUpgrades.Gui
{
    /// <summary>Effective in-tree requirements and rows supplied by the rules, in catalog order.</summary>
    public sealed class SkillTreeLayoutNode
    {
        public string Id { get; }
        public string Name { get; }
        public int CatalogOrder { get; }
        public int Tier { get; }
        public int Row { get; }
        public IReadOnlyList<string> Requires { get; }

        public SkillTreeLayoutNode(string id, string name, int catalogOrder, int tier, int row, IReadOnlyList<string> requires)
        {
            Id = id;
            Name = name.ToUpperInvariant();
            CatalogOrder = catalogOrder;
            Tier = tier;
            Row = row;
            Requires = requires;
        }
    }

    public readonly struct SkillTreeNodeBox
    {
        public string Id { get; }
        public double X { get; }
        public double Y { get; }
        public double Width { get; }
        public double Height { get; }
        public bool Large => Width > SkillTreeLayout.SmallSize;
        public int Row { get; }
        public string[] NameLines { get; }
        public double[] NameSpacings { get; }

        internal SkillTreeNodeBox(SkillTreeLayoutNode node, double x, double width)
        {
            Id = node.Id;
            X = x;
            Y = SkillTreeLayout.RowCentre(node.Row);
            Width = width;
            Height = width > SkillTreeLayout.SmallSize ? SkillTreeLayout.LargeHeight : SkillTreeLayout.SmallSize;
            Row = node.Row;
            NameLines = width > SkillTreeLayout.SmallSize ? SkillTreeLayout.NameLines(node.Name, width) : Array.Empty<string>();
            NameSpacings = new double[NameLines.Length];
            for (int i = 0; i < NameLines.Length; i++)
                NameSpacings[i] = SkillTreeLayout.NameSpacing(NameLines[i], width);
        }

        internal SkillTreeNodeBox(SkillTreeLayoutNode node, double x, double y, double width, double height, string[] names)
        {
            Id = node.Id;
            X = x;
            Y = y;
            Width = width;
            Height = height;
            Row = node.Row;
            NameLines = names;
            NameSpacings = new double[names.Length];
        }
    }

    public enum SkillTreeLineKind { Stem, Bus, Drop, SameRow, Extra }

    public readonly struct SkillTreeLine
    {
        public string RequirementId { get; }
        /// <summary>Null for a stem or bus shared by the requirement's upper dependents.</summary>
        public string DependentId { get; }
        public SkillTreeLineKind Kind { get; }
        public double X0 { get; }
        public double Y0 { get; }
        public double X1 { get; }
        public double Y1 { get; }

        public SkillTreeLine(string requirementId, string dependentId, SkillTreeLineKind kind, double x0, double y0, double x1, double y1)
        {
            RequirementId = requirementId;
            DependentId = dependentId;
            Kind = kind;
            X0 = x0;
            Y0 = y0;
            X1 = x1;
            Y1 = y1;
        }
    }

    public sealed class SkillTreeFit
    {
        public double Need { get; }
        public bool Fits => Need <= SkillTreeLayout.AvailableWidth - 0.01;
        public int Order { get; }
        public IReadOnlyList<string> Shrunk { get; }
        public string OverflowCandidateId { get; }

        internal SkillTreeFit(double need, int order, IReadOnlyList<string> shrunk, string overflowCandidateId)
        {
            Need = need;
            Order = order;
            Shrunk = shrunk;
            OverflowCandidateId = overflowCandidateId;
        }
    }

    public sealed class SkillTreeLayoutResult
    {
        public IReadOnlyList<SkillTreeNodeBox> Nodes { get; }
        public IReadOnlyList<SkillTreeLine> Lines { get; }
        public double Need => Fit.Need;
        public int Order => Fit.Order;
        public IReadOnlyList<string> Shrunk => Fit.Shrunk;
        public bool Fits => Fit.Fits;
        public double OuterWidth { get; }
        /// <summary>Each node's solved centre in node order, before the spread: the W/A/S/D cone walks these at every width.</summary>
        public IReadOnlyList<SkillTreeNavPoint> NavPoints { get; }
        /// <summary>
        /// How many times the authored width the tree area is spread (SkillTreeLayout.SpreadX). The boxes and lines spread
        /// as much, or less in a tree whose straight stem and drop would otherwise leave a node; that tree stays centred.
        /// </summary>
        public double Spread { get; }
        private SkillTreeFit Fit { get; }
        private readonly Func<double, SkillTreeLayoutResult> draw;

        internal SkillTreeLayoutResult(SkillTreeNodeBox[] nodes, SkillTreeLine[] lines, SkillTreeNavPoint[] navPoints,
            SkillTreeFit fit, double outerWidth, double spread, Func<double, SkillTreeLayoutResult> draw)
        {
            Nodes = nodes;
            Lines = lines;
            NavPoints = navPoints;
            Fit = fit;
            OuterWidth = outerWidth;
            Spread = spread;
            this.draw = draw;
        }

        /// <summary>The same solve drawn spread times the authored width; the solve does not run again.</summary>
        public SkillTreeLayoutResult WithSpread(double spread) => spread == Spread ? this : draw(spread);
    }

    public readonly struct TagRect
    {
        public double Left { get; }
        public double Top { get; }
        public double Width { get; }
        public double Height { get; }

        public TagRect(double left, double top, double width, double height)
        {
            Left = left;
            Top = top;
            Width = width;
            Height = height;
        }
    }

    public sealed class LineLayers
    {
        public IReadOnlyList<TagRect> Lit { get; }
        public IReadOnlyList<TagRect> Dim { get; }
        public IReadOnlyList<SkillTreeLine> LitExtra { get; }
        public IReadOnlyList<SkillTreeLine> DimExtra { get; }

        internal LineLayers(TagRect[] lit, TagRect[] dim, SkillTreeLine[] litExtra, SkillTreeLine[] dimExtra)
        {
            Lit = lit;
            Dim = dim;
            LitExtra = litExtra;
            DimExtra = dimExtra;
        }
    }

    /// <summary>
    /// A9 bottom-up geometry in 1920x1080 reference pixels, origin top-left. No Unity, purchase
    /// policy or row resolution lives here. Measure stops before the expensive position relaxation.
    /// </summary>
    public static class SkillTreeLayout
    {
        public const double TreeLeft = 430, TreeRight = 1202, TreeTop = 236, TreeBottom = 912;
        /// <summary>The tree area's width at the authored Panel width: the menu's centre column.</summary>
        public const double TreeWidth = TreeRight - TreeLeft;
        public const double ContentTop = 296, NodeLeft = 520, NodeRight = 1194, NodeBottom = 904;
        public const double AvailableWidth = NodeRight - NodeLeft;
        public const double GutterLeft = 438, GutterWidth = 76, GutterHeight = 110;
        public const double LargeWidth = 112, LargeHeight = 110, SmallSize = 54;
        public const double RowPitch = (NodeBottom - (ContentTop + 6)) / 4;
        public const double LineWidth = 3, TagHeight = 36;
        private const double Gap = 8, LinkGap = 24, LaneWidth = 3;
        // The node area's centre: a narrower tree is centred on it, and a tree drawn less spread than its area stays
        // centred on its spread place.
        private const double NodeMiddle = (NodeLeft + NodeRight) / 2;

        public static double RowCentre(int row) => NodeBottom - (row - 0.5) * RowPitch;

        /// <summary>A solved x drawn in a tree area spread times as wide: its left edge stays and every distance from it grows by spread.</summary>
        public static double SpreadX(double x, double spread) => TreeLeft + (x - TreeLeft) * spread;

        public static string[] NameLines(string name, double width)
        {
            var lines = new List<string>();
            foreach (string word in name.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
            {
                int last = lines.Count - 1;
                if (last >= 0 && LineWidthAt(lines[last].Length + 1 + word.Length, -1) <= width - 10)
                    lines[last] += " " + word;
                else
                    lines.Add(word);
            }
            return lines.ToArray();
        }

        public static double NameSpacing(string line, double width)
        {
            double natural = LineWidthAt(line.Length, 0);
            return natural <= width - 10 ? 0 : Math.Max(-1, (width - 10 - natural) / Math.Max(1, line.Length - 1));
        }

        private static double LineWidthAt(int length, double spacing) => 11 * length + spacing * (length - 1);

        public static double LargeWidthForName(string name)
        {
            // Count greedy lines without allocating the strings on every two-pixel width trial.
            string[] words = name.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            for (double width = LargeWidth; ; width += 2)
            {
                int count = 0, length = 0;
                bool fits = true;
                foreach (string word in words)
                {
                    if (count > 0 && LineWidthAt(length + 1 + word.Length, -1) <= width - 10)
                        length += 1 + word.Length;
                    else
                    {
                        count++;
                        length = word.Length;
                    }
                    if (LineWidthAt(length, -1) > width - 10)
                        fits = false;
                }
                if (count <= 2 && fits)
                    return width;
            }
        }

        public static SkillTreeFit Measure(IReadOnlyList<SkillTreeLayoutNode> nodes)
        {
            var solver = new Solver(nodes);
            solver.Select();
            return solver.Fit();
        }

        /// <summary>The logger supplies its own prefix. Python's .0f uses ties-to-even rounding.</summary>
        public static string FormatOverflowLog(string treeName, double need, string movedName)
        {
            string pixels = Math.Round(need, 0, MidpointRounding.ToEven).ToString("0", CultureInfo.InvariantCulture);
            return "Perks tree " + treeName.ToUpperInvariant() + " is " + pixels + " px wide, 674 px fit; "
                + movedName.ToUpperInvariant() + " moved to GENERAL.";
        }

        /// <summary>The tree solved and drawn at the authored width; WithSpread draws the same solve wider.</summary>
        public static SkillTreeLayoutResult Compute(IReadOnlyList<SkillTreeLayoutNode> nodes)
        {
            var solver = new Solver(nodes);
            solver.Select();
            return solver.Geometry();
        }

        private readonly struct Constraint
        {
            internal readonly int I, J;
            internal readonly double C;
            internal Constraint(int i, int j, double c) { I = i; J = j; C = c; }
        }

        private readonly struct Link
        {
            internal readonly int A, B;
            internal readonly bool Pin;
            internal Link(int a, int b, bool pin) { A = a; B = b; Pin = pin; }
        }

        private sealed class Solver
        {
            private readonly IReadOnlyList<SkillTreeLayoutNode> nodes;
            private readonly Dictionary<string, int> ids;
            private readonly int[] parent, dependents, roots;
            private readonly List<int>[] kids;
            private readonly double[] fullWidths;
            private readonly bool[] lonely;
            // These buffers are reused across all 5,041 permutations; indices replace mock lane strings.
            private readonly List<int>[] rows = { new List<int>(), new List<int>(), new List<int>(), new List<int>() };
            private readonly List<int>[] above;
            private readonly List<int> aboveOrder = new List<int>(), elems = new List<int>();
            private readonly List<Link> links = new List<Link>();
            private readonly List<Constraint> cons = new List<Constraint>();
            private readonly int[] below, beside;
            private readonly bool[] lane;
            private readonly double[] widths, work;
            private int count, order;
            private double need;
            private bool shrink;

            internal Solver(IReadOnlyList<SkillTreeLayoutNode> nodes)
            {
                this.nodes = nodes;
                int n = nodes.Count, capacity = n * 4;
                ids = new Dictionary<string, int>(n, StringComparer.Ordinal);
                parent = new int[n];
                dependents = new int[n];
                kids = new List<int>[n];
                fullWidths = new double[n];
                lonely = new bool[n];
                above = new List<int>[capacity];
                below = new int[capacity];
                beside = new int[capacity];
                lane = new bool[capacity];
                widths = new double[capacity];
                work = new double[capacity + 1];
                for (int i = 0; i < n; i++)
                {
                    ids.Add(nodes[i].Id, i);
                    kids[i] = new List<int>();
                    parent[i] = -1;
                    if (nodes[i].Row < 1 || nodes[i].Row > 4)
                        throw new ArgumentOutOfRangeException(nameof(nodes), "Resolved rows must be in 1..4.");
                }
                for (int i = 0; i < n; i++)
                {
                    foreach (string requirement in nodes[i].Requires)
                    {
                        int q = ids[requirement];
                        dependents[q]++;
                        int p = parent[i];
                        if (p < 0 || nodes[q].Row > nodes[p].Row
                            || nodes[q].Row == nodes[p].Row && nodes[q].CatalogOrder < nodes[p].CatalogOrder)
                            parent[i] = q;
                    }
                    if (parent[i] >= 0)
                        kids[parent[i]].Add(i);
                }
                var rootList = new List<int>();
                for (int i = 0; i < n; i++)
                {
                    kids[i].Sort(CompareNodes);
                    if (parent[i] < 0)
                        rootList.Add(i);
                    bool large = dependents[i] > 0 || parent[i] < 0 || nodes[i].Tier >= 4;
                    fullWidths[i] = large ? LargeWidthForName(nodes[i].Name) : SmallSize;
                    lonely[i] = parent[i] < 0 && dependents[i] == 0 && large;
                }
                rootList.Sort(CompareNodes);
                roots = rootList.ToArray();
            }

            private int CompareNodes(int a, int b)
            {
                int comparison = nodes[a].Row.CompareTo(nodes[b].Row);
                if (comparison == 0) comparison = nodes[a].CatalogOrder.CompareTo(nodes[b].CatalogOrder);
                return comparison == 0 ? a.CompareTo(b) : comparison;
            }

            internal void Select()
            {
                if (nodes.Count == 0)
                    return;
                if (Search())
                    return;
                for (int i = 0; i < roots.Length; i++)
                {
                    if (!lonely[roots[i]]) continue;
                    shrink = true;
                    Search();
                    return;
                }
            }

            private bool Search()
            {
                int[] permutation = new int[roots.Length];
                int[] best = new int[roots.Length];
                for (int i = 0; i < permutation.Length; i++) permutation[i] = i;
                double bestNeed = double.PositiveInfinity;
                int bestOrder = 0;
                for (int k = 0; k <= 5040; k++)
                {
                    Build(permutation);
                    double required = MinWidth();
                    if (required <= AvailableWidth - 0.01)
                    {
                        need = required;
                        order = k;
                        return true;
                    }
                    if (k == 0 || required < bestNeed)
                    {
                        bestNeed = required;
                        bestOrder = k;
                        Array.Copy(permutation, best, permutation.Length);
                    }
                    if (!NextPermutation(permutation)) break;
                }
                Build(best);
                need = bestNeed;
                order = bestOrder;
                return false;
            }

            private static bool NextPermutation(int[] values)
            {
                int i = values.Length - 2;
                while (i >= 0 && values[i] >= values[i + 1]) i--;
                if (i < 0) return false;
                int j = values.Length - 1;
                while (values[j] <= values[i]) j--;
                int swap = values[i]; values[i] = values[j]; values[j] = swap;
                Array.Reverse(values, i + 1, values.Length - i - 1);
                return true;
            }

            private void Build(int[] permutation)
            {
                foreach (List<int> row in rows) row.Clear();
                foreach (int e in aboveOrder) above[e].Clear();
                aboveOrder.Clear();
                elems.Clear();
                links.Clear();
                cons.Clear();
                count = nodes.Count;
                Array.Fill(below, -1);
                Array.Fill(beside, -1);
                Array.Clear(lane, 0, lane.Length);
                for (int i = 0; i < nodes.Count; i++)
                    widths[i] = shrink && lonely[i] ? SmallSize : fullWidths[i];
                foreach (int r in permutation)
                {
                    int root = roots[r];
                    for (int row = 1; row < nodes[root].Row; row++)
                    {
                        int slot = count++;
                        rows[row - 1].Add(slot);
                        widths[slot] = widths[root];
                        links.Add(new Link(slot, root, true));
                    }
                    Visit(root);
                }
                foreach (List<int> row in rows)
                {
                    elems.AddRange(row);
                    for (int i = 1; i < row.Count; i++)
                    {
                        int a = row[i - 1], b = row[i];
                        double gap = lane[a] || lane[b] ? 5 : Gap;
                        if (beside[b] == a) gap = LinkGap;
                        cons.Add(new Constraint(a, b, widths[a] / 2 + widths[b] / 2 + gap));
                    }
                }
                foreach (int p in aboveOrder)
                {
                    List<int> ups = above[p];
                    if (lane[p])
                    {
                        int first = ups[0];
                        double reach = Reach(first);
                        cons.Add(new Constraint(p, first, -reach));
                        cons.Add(new Constraint(first, p, -reach));
                    }
                    else
                    {
                        double reach = Reach(p);
                        cons.Add(new Constraint(p, ups[ups.Count - 1], -reach));
                        cons.Add(new Constraint(ups[0], p, -reach));
                    }
                }
                // Python used a set here. A9 goldens use this explicit insertion order instead.
                foreach (Link link in links)
                {
                    if (!link.Pin) continue;
                    cons.Add(new Constraint(link.A, link.B, 0));
                    cons.Add(new Constraint(link.B, link.A, 0));
                }
            }

            private void Visit(int node)
            {
                int row = nodes[node].Row;
                rows[row - 1].Add(node);
                foreach (int child in kids[node])
                {
                    if (nodes[child].Row == row) continue;
                    int previous = node;
                    for (int r = row + 1; r < nodes[child].Row; r++)
                    {
                        int slot = count++;
                        rows[r - 1].Add(slot);
                        widths[slot] = LaneWidth;
                        lane[slot] = true;
                        Join(previous, slot);
                        previous = slot;
                    }
                    Join(previous, child);
                    Visit(child);
                }
                foreach (int child in kids[node])
                {
                    if (nodes[child].Row != row) continue;
                    links.Add(new Link(node, child, false));
                    beside[child] = node;
                    Visit(child);
                }
            }

            private void Join(int lower, int upper)
            {
                if (above[lower] == null) above[lower] = new List<int>();
                if (above[lower].Count == 0) aboveOrder.Add(lower);
                above[lower].Add(upper);
                below[upper] = lower;
            }

            private double Reach(int e) => lane[e] ? 0 : widths[e] / 2 - (widths[e] >= 100 ? 10 : 8);

            private double MinWidth()
            {
                foreach (int e in elems) work[e] = NodeLeft + widths[e] / 2;
                for (int pass = 0; pass < elems.Count + 2; pass++)
                {
                    bool changed = false;
                    foreach (Constraint c in cons)
                    {
                        if (work[c.I] + c.C <= work[c.J] + 1e-9) continue;
                        work[c.J] = work[c.I] + c.C;
                        changed = true;
                    }
                    if (changed) continue;
                    double right = double.NegativeInfinity;
                    foreach (int e in elems) right = Math.Max(right, work[e] + widths[e] / 2);
                    return right - NodeLeft;
                }
                return double.PositiveInfinity;
            }

            internal SkillTreeFit Fit()
            {
                var shrunk = new List<string>();
                if (shrink)
                    foreach (int root in roots)
                        if (lonely[root]) shrunk.Add(nodes[root].Id);
                string pick = null;
                if (need > AvailableWidth - 0.01)
                {
                    double widest = double.NegativeInfinity;
                    // Visiting rows 1..4 retains the earlier row on packed-width ties.
                    foreach (List<int> row in rows)
                    {
                        double packed = 0, gaps = 0;
                        int candidate = -1;
                        for (int i = 0; i < row.Count; i++)
                        {
                            int e = row[i];
                            packed += widths[e];
                            if (i > 0) gaps += lane[row[i - 1]] || lane[e] ? 5 : Gap;
                            if (e < nodes.Count && dependents[e] == 0
                                && (candidate < 0 || nodes[e].CatalogOrder > nodes[candidate].CatalogOrder))
                                candidate = e;
                        }
                        packed += gaps;
                        if (candidate < 0 || packed <= widest) continue;
                        widest = packed;
                        pick = nodes[candidate].Id;
                    }
                }
                return new SkillTreeFit(need, order, shrunk.ToArray(), pick);
            }

            private bool Feasible(double[] lo, double[] hi, double[] result)
            {
                int source = count;
                foreach (int e in elems) work[e] = double.PositiveInfinity;
                work[source] = 0;
                for (int pass = 0; pass < elems.Count + 1; pass++)
                {
                    bool changed = false;
                    foreach (Constraint c in cons)
                        changed |= Relax(c.J, c.I, -c.C);
                    foreach (int e in elems) changed |= Relax(e, source, -lo[e]);
                    foreach (int e in elems) changed |= Relax(source, e, hi[e]);
                    if (changed) continue;
                    foreach (int e in elems) result[e] = work[e] - work[source];
                    return true;
                }
                return false;
            }

            private bool Relax(int from, int to, double weight)
            {
                if (work[from] + weight >= work[to] - 1e-9) return false;
                work[to] = work[from] + weight;
                return true;
            }

            private double[] Positions()
            {
                double right = need <= AvailableWidth - 0.01 ? NodeRight : NodeLeft + need + 1;
                var lo = new double[count];
                var hi = new double[count];
                var x = new double[count];
                var target = new double[count];
                foreach (int e in elems)
                {
                    lo[e] = NodeLeft + widths[e] / 2;
                    hi[e] = right - widths[e] / 2;
                }
                if (!Feasible(lo, hi, x))
                    throw new InvalidOperationException("The supplied tree has no feasible bottom-up layout.");
                for (int iteration = 0; iteration < 300; iteration++)
                {
                    foreach (int e in elems)
                    {
                        double sum = 0;
                        int pulls = 0;
                        List<int> ups = above[e];
                        if (ups != null && ups.Count > 0)
                        {
                            sum += (x[ups[0]] + x[ups[ups.Count - 1]]) / 2;
                            pulls++;
                        }
                        if (below[e] >= 0) { sum += x[below[e]]; pulls++; }
                        if (beside[e] >= 0)
                        {
                            int a = beside[e];
                            sum += x[a] + widths[a] / 2 + widths[e] / 2 + LinkGap;
                            pulls++;
                        }
                        target[e] = pulls > 0 ? sum / pulls : x[e];
                    }
                    foreach (int e in elems) x[e] += 0.25 * (target[e] - x[e]);
                    for (int pass = 0; pass < 30; pass++)
                    {
                        bool moved = false;
                        foreach (Constraint c in cons)
                        {
                            double d = c.C - (x[c.J] - x[c.I]);
                            if (d <= 1e-6) continue;
                            x[c.I] -= d / 2;
                            x[c.J] += d / 2;
                            moved = true;
                        }
                        foreach (int e in elems)
                        {
                            if (x[e] < lo[e]) { x[e] = lo[e]; moved = true; }
                            else if (x[e] > hi[e]) { x[e] = hi[e]; moved = true; }
                        }
                        if (!moved) break;
                    }
                }
                double worst = 0;
                foreach (Constraint c in cons) worst = Math.Max(worst, c.C - (x[c.J] - x[c.I]));
                if (worst > 0.5)
                {
                    var lo2 = new double[count];
                    var hi2 = new double[count];
                    foreach (double window in new double[] { 2, 5, 10, 20, 40, 80, 160, 1e9 })
                    {
                        foreach (int e in elems)
                        {
                            hi2[e] = Math.Min(hi[e], x[e] + window);
                            lo2[e] = Math.Max(lo[e], Math.Min(x[e] - window, hi2[e]));
                        }
                        if (Feasible(lo2, hi2, x)) break;
                    }
                }
                return x;
            }

            internal SkillTreeLayoutResult Geometry()
            {
                SkillTreeFit fit = Fit();
                if (nodes.Count == 0)
                    return Draw(Array.Empty<double>(), double.PositiveInfinity, fit, 0, 1);
                double[] x = Positions();
                double left = double.PositiveInfinity, right = double.NegativeInfinity;
                foreach (int e in elems)
                {
                    left = Math.Min(left, x[e] - widths[e] / 2);
                    right = Math.Max(right, x[e] + widths[e] / 2);
                }
                double dx = right - left < AvailableWidth ? NodeMiddle - (left + right) / 2 : 0;
                foreach (int e in elems) x[e] += dx;
                return Draw(x, WidestSpread(x), fit, right - left, 1);
            }

            // The widest spread at which every straight stem and drop (a stem standing on the line it continues) still
            // fits wholly on both its nodes. The solve lets their centres sit up to both nodes' reach apart, and that
            // distance grows with the spread while the nodes keep their widths. The limit sits 1e-9 inside, so rounding
            // in the drawn centres cannot part a pair at its limit.
            private double WidestSpread(double[] solved)
            {
                double widest = double.PositiveInfinity;
                for (int p = 0; p < nodes.Count; p++)
                {
                    List<int> ups = above[p];
                    if (kids[p].Count == 0 || ups == null || ups.Count == 0) continue;
                    Stem(solved, p, ups, out int under);
                    if (under < 0) continue;
                    int r = Reached(ups[under]);
                    double apart = Math.Abs(solved[r] - solved[p]);
                    if (apart > 0)
                        widest = Math.Min(widest, (widths[p] / 2 - LineWidth / 2 + widths[r] / 2 - LineWidth / 2 - 1e-9) / apart);
                }
                return widest;
            }

            // The solved centres drawn spread times as wide, or only as wide as the tree's straight lines allow (widest),
            // centred on the spread node area; the nav points keep the solved centres. The result draws the same centres
            // again at another spread, so this solver lives as long as its results.
            private SkillTreeLayoutResult Draw(double[] solved, double widest, SkillTreeFit fit, double outerWidth, double spread)
            {
                var navPoints = new SkillTreeNavPoint[nodes.Count];
                for (int i = 0; i < nodes.Count; i++) navPoints[i] = new SkillTreeNavPoint(nodes[i].Id, solved[i], RowCentre(nodes[i].Row));
                var x = new double[solved.Length];
                double drawn = Math.Min(spread, widest);
                foreach (int e in elems) x[e] = SpreadX(solved[e], spread) - (solved[e] - NodeMiddle) * (spread - drawn);
                var boxes = new SkillTreeNodeBox[nodes.Count];
                for (int i = 0; i < nodes.Count; i++) boxes[i] = new SkillTreeNodeBox(nodes[i], x[i], widths[i]);
                var lines = new List<SkillTreeLine>();
                for (int p = 0; p < nodes.Count; p++)
                {
                    if (kids[p].Count == 0) continue;
                    SkillTreeNodeBox box = boxes[p];
                    List<int> ups = above[p];
                    if (ups != null && ups.Count > 0)
                    {
                        // Same arithmetic as gap_y: midpoint of the facing large-node envelopes.
                        double bus = ((RowCentre(box.Row) - LargeHeight / 2)
                            + (RowCentre(box.Row + 1) + LargeHeight / 2)) / 2;
                        double stem = Stem(x, p, ups, out int under);
                        // Spreading carries a lane away from its node's centre while the node keeps its width, so a
                        // stem and every drop are held LineWidth / 2 inside the node they meet. The line the stem
                        // stands on goes with it, held inside both nodes (the spread stops where both still fit), so
                        // the two stay one straight line.
                        stem = Hold(stem, box, under < 0 ? box : boxes[Reached(ups[under])]);
                        double DropX(int u) =>
                            u == under ? stem : Hold(x[ups[u]], boxes[Reached(ups[u])], boxes[Reached(ups[u])]);
                        double left = stem, right = stem;
                        for (int u = 0; u < ups.Count; u++)
                        {
                            left = Math.Min(left, DropX(u));
                            right = Math.Max(right, DropX(u));
                        }
                        lines.Add(new SkillTreeLine(box.Id, null, SkillTreeLineKind.Stem, stem, box.Y - box.Height / 2, stem, bus));
                        if (right - left > 1)
                            lines.Add(new SkillTreeLine(box.Id, null, SkillTreeLineKind.Bus, left - 1.5, bus, right + 1.5, bus));
                        for (int u = 0; u < ups.Count; u++)
                        {
                            SkillTreeNodeBox reached = boxes[Reached(ups[u])];
                            lines.Add(new SkillTreeLine(box.Id, reached.Id, SkillTreeLineKind.Drop,
                                DropX(u), bus, DropX(u), reached.Y + reached.Height / 2));
                        }
                    }
                    foreach (int child in kids[p])
                    {
                        if (nodes[child].Row != box.Row) continue;
                        lines.Add(new SkillTreeLine(box.Id, boxes[child].Id, SkillTreeLineKind.SameRow,
                            box.X + box.Width / 2, box.Y, boxes[child].X - boxes[child].Width / 2, box.Y));
                    }
                }
                for (int c = 0; c < nodes.Count; c++)
                {
                    foreach (string requirement in nodes[c].Requires)
                    {
                        int q = ids[requirement];
                        if (q == parent[c]) continue;
                        lines.Add(new SkillTreeLine(requirement, nodes[c].Id, SkillTreeLineKind.Extra,
                            boxes[q].X, boxes[q].Y, boxes[c].X, boxes[c].Y));
                    }
                }
                return new SkillTreeLayoutResult(boxes, lines.ToArray(), navPoints, fit, outerWidth, spread,
                    next => Draw(solved, widest, fit, outerWidth, next));
            }

            // Where p's stem stands over its up elements at these centres: its own centre held between the first and the
            // last. under is the up element it stands on (the first at that x), or -1 when it stands between them.
            private double Stem(double[] at, int p, List<int> ups, out int under)
            {
                double stem = Math.Min(Math.Max(at[p], at[ups[0]]), at[ups[ups.Count - 1]]);
                under = -1;
                for (int u = 0; u < ups.Count && under < 0; u++)
                {
                    if (at[ups[u]] == stem) under = u;
                }
                return stem;
            }

            // The node a line from this element reaches: the element itself, or the node at the top of its lanes.
            private int Reached(int element)
            {
                while (lane[element]) element = above[element][0];
                return element;
            }

            // x held LineWidth / 2 inside both boxes (one box passed twice), so the whole line stands on them.
            private static double Hold(double x, SkillTreeNodeBox one, SkillTreeNodeBox other)
            {
                double low = Math.Max(one.X - (one.Width / 2 - LineWidth / 2), other.X - (other.Width / 2 - LineWidth / 2));
                double high = Math.Min(one.X + (one.Width / 2 - LineWidth / 2), other.X + (other.Width / 2 - LineWidth / 2));
                return Math.Min(Math.Max(x, low), high);
            }
        }

        /// <summary>Subtract every card from every segment, including half the stroke so diagonal ink clears its edges.</summary>
        internal static SkillTreeLine[] ClipLines(IReadOnlyList<SkillTreeLine> lines, IReadOnlyList<TagRect> cards)
        {
            var result = new List<SkillTreeLine>();
            var cuts = new List<(double Start, double End)>();
            foreach (SkillTreeLine line in lines)
            {
                cuts.Clear();
                double dx = line.X1 - line.X0, dy = line.Y1 - line.Y0;
                foreach (TagRect card in cards)
                {
                    double start = 0, end = 1, pad = LineWidth / 2;
                    if (ClipAxis(line.X0, dx, card.Left - pad, card.Left + card.Width + pad, ref start, ref end)
                        && ClipAxis(line.Y0, dy, card.Top - pad, card.Top + card.Height + pad, ref start, ref end))
                        cuts.Add((start, end));
                }
                cuts.Sort((a, b) => a.Start.CompareTo(b.Start));
                double cursor = 0;
                foreach (var cut in cuts)
                {
                    Add(cursor, cut.Start);
                    cursor = Math.Max(cursor, cut.End);
                }
                Add(cursor, 1);
                void Add(double start, double end)
                {
                    if (end - start <= 0.000001) return;
                    result.Add(new SkillTreeLine(line.RequirementId, line.DependentId, line.Kind,
                        line.X0 + dx * start, line.Y0 + dy * start, line.X0 + dx * end, line.Y0 + dy * end));
                }
            }
            return result.ToArray();
        }

        private static bool ClipAxis(double origin, double delta, double low, double high, ref double start, ref double end)
        {
            if (Math.Abs(delta) < 0.000001) return origin > low && origin < high;
            double a = (low - origin) / delta, b = (high - origin) / delta;
            start = Math.Max(start, Math.Min(a, b));
            end = Math.Min(end, Math.Max(a, b));
            return start < end;
        }

        /// <summary>Union each opacity layer before drawing; diagonal Extra segments stay separate.</summary>
        public static LineLayers LineRects(SkillTreeLayoutResult layout, Func<string, bool> requirementOwned,
            double width = LineWidth)
        {
            var lit = new List<TagRect>();
            var dim = new List<TagRect>();
            var litExtra = new List<SkillTreeLine>();
            var dimExtra = new List<SkillTreeLine>();
            foreach (SkillTreeLine line in layout.Lines)
            {
                bool owned = requirementOwned(line.RequirementId);
                if (line.Kind == SkillTreeLineKind.Extra)
                {
                    (owned ? litExtra : dimExtra).Add(line);
                    continue;
                }
                TagRect rectangle = line.X0 == line.X1
                    ? new TagRect(line.X0 - width / 2, Math.Min(line.Y0, line.Y1), width, Math.Abs(line.Y1 - line.Y0))
                    : new TagRect(Math.Min(line.X0, line.X1), line.Y0 - width / 2, Math.Abs(line.X1 - line.X0), width);
                if (rectangle.Width > 0 && rectangle.Height > 0) (owned ? lit : dim).Add(rectangle);
            }
            return new LineLayers(UnionRects(lit), UnionRects(dim), litExtra.ToArray(), dimExtra.ToArray());
        }

        private static TagRect[] UnionRects(List<TagRect> input)
        {
            // Sweep horizontal strips, union x intervals, then extend identical runs vertically.
            // Every edge is an original double coordinate: no raster rounding or opacity overlap.
            var edges = new List<double>(input.Count * 2);
            foreach (TagRect rect in input) { edges.Add(rect.Top); edges.Add(rect.Top + rect.Height); }
            edges.Sort();
            var result = new List<TagRect>();
            var intervals = new List<TagRect>(input.Count);
            var previous = new Dictionary<(double, double), int>();
            var current = new Dictionary<(double, double), int>();
            for (int y = 1; y < edges.Count; y++)
            {
                double top = edges[y - 1], bottom = edges[y];
                if (top == bottom) continue;
                intervals.Clear();
                foreach (TagRect rect in input)
                    if (rect.Top < bottom && rect.Top + rect.Height > top) intervals.Add(rect);
                intervals.Sort((a, b) => a.Left.CompareTo(b.Left));
                current.Clear();
                for (int i = 0; i < intervals.Count; i++)
                {
                    double left = intervals[i].Left, right = left + intervals[i].Width;
                    while (i + 1 < intervals.Count && intervals[i + 1].Left <= right)
                    {
                        i++;
                        right = Math.Max(right, intervals[i].Left + intervals[i].Width);
                    }
                    var key = (left, right);
                    int index;
                    if (previous.TryGetValue(key, out index) && result[index].Top + result[index].Height == top)
                    {
                        TagRect old = result[index];
                        result[index] = new TagRect(left, old.Top, right - left, bottom - old.Top);
                    }
                    else
                    {
                        index = result.Count;
                        result.Add(new TagRect(left, top, right - left, bottom - top));
                    }
                    current.Add(key, index);
                }
                var swap = previous; previous = current; current = swap;
            }
            return result.ToArray();
        }

        /// <summary>Caller supplies the measured TMP name width plus 28; no font estimate is used.</summary>
        public static TagRect PlaceFocusTag(SkillTreeLayoutResult layout, string focusId, double tagWidth)
        {
            SkillTreeNodeBox focus = default;
            bool found = false;
            foreach (SkillTreeNodeBox node in layout.Nodes)
                if (node.Id == focusId) { focus = node; found = true; break; }
            if (!found) throw new ArgumentException("Focus is not a node in this layout.", nameof(focusId));
            // The tag stays between the spread node column's left edge and the spread tree area's right edge less 6.
            double minLeft = SpreadX(NodeLeft, layout.Spread), maxRight = SpreadX(TreeRight, layout.Spread) - 6;
            int span = (int)(tagWidth + focus.Width);
            // Python: -int(tw+w) // 2 (floor, not C#'s truncation towards zero).
            int first = -(span + 1) / 2;
            int count = span / 2 >= first ? (span / 2 - first) / 6 + 1 : 0;
            int negatives = first >= 0 ? 0 : Math.Min(count, (-first + 5) / 6);
            TagRect best = default;
            int bestHidden = int.MaxValue;
            double bestDistance = double.PositiveInfinity;
            ConsiderSlides(focus.Y - focus.Height / 2 - 43);
            ConsiderSlides(focus.Y + focus.Height / 2 + 7);
            Consider(focus.X + focus.Width / 2 + 7, focus.Y - 18);
            Consider(focus.X - focus.Width / 2 - 7 - tagWidth, focus.Y - 18);
            if (bestHidden == int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(tagWidth), "No A9 focus-tag candidate fits the content bounds.");
            // name_tag clamps again and computes its bottom before its top; preserve that operation order.
            double drawnLeft = Math.Min(Math.Max(best.Left + tagWidth / 2 - tagWidth / 2, minLeft), maxRight - tagWidth);
            double drawnBottom = best.Top + 43 - 7;
            return new TagRect(drawnLeft, drawnBottom - TagHeight, tagWidth, TagHeight);

            // Order of the old sorted list: |slide| ascending, the negative slide first on a tie.
            void ConsiderSlides(double top)
            {
                int negative = negatives - 1, positive = negatives;
                while (negative >= 0 || positive < count)
                {
                    int slide;
                    if (negative >= 0 && (positive >= count || -(first + 6 * negative) <= first + 6 * positive)) slide = first + 6 * negative--;
                    else slide = first + 6 * positive++;
                    Consider(focus.X - tagWidth / 2 + slide, top);
                }
            }

            void Consider(double left, double top)
            {
                if (left < minLeft || left + tagWidth > maxRight || top < ContentTop) return;
                int hidden = 0;
                foreach (SkillTreeNodeBox node in layout.Nodes)
                {
                    if (node.Id == focusId) continue;
                    if (node.X - node.Width / 2 < left + tagWidth + 2 && node.X + node.Width / 2 > left - 2
                        && node.Y - node.Height / 2 < top + 38 && node.Y + node.Height / 2 > top - 2)
                        hidden++;
                }
                double distance = Math.Abs(left + tagWidth / 2 - focus.X) + Math.Abs(top + 18 - focus.Y);
                if (hidden > bestHidden || hidden == bestHidden && distance >= bestDistance) return;
                bestHidden = hidden;
                bestDistance = distance;
                best = new TagRect(left, top, tagWidth, TagHeight);
            }
        }
    }

    public readonly struct SkillTreeNavPoint
    {
        public string Id { get; }
        public double X { get; }
        public double Y { get; }
        public SkillTreeNavPoint(string id, double x, double y) { Id = id; X = x; Y = y; }
    }

    public enum SkillTreeNavKey { W, A, S, D, Other }
    public enum SkillTreeNavStepKind { Node, Tab, Stay, TabRow }

    public readonly struct SkillTreeNavStep
    {
        public SkillTreeNavStepKind Kind { get; }
        public string NodeId { get; }
        internal SkillTreeNavStep(SkillTreeNavStepKind kind, string nodeId)
        {
            Kind = kind;
            NodeId = nodeId;
        }
    }

    /// <summary>Cached A9 W/A/S/D cone navigation. Exact score ties keep the earlier input point.</summary>
    public sealed class SkillTreeNav
    {
        private const string Keys = "WASD";
        private readonly Dictionary<string, int> indices;
        private readonly string[] ids;
        private readonly int[,] next;

        public SkillTreeNav(IReadOnlyList<SkillTreeNavPoint> points)
        {
            indices = new Dictionary<string, int>(points.Count, StringComparer.Ordinal);
            ids = new string[points.Count];
            next = new int[points.Count, 4];
            for (int a = 0; a < points.Count; a++)
            {
                ids[a] = points[a].Id;
                indices.Add(ids[a], a);
                for (int key = 0; key < 4; key++)
                {
                    int dx = key == 1 ? -1 : key == 3 ? 1 : 0;
                    int dy = key == 0 ? -1 : key == 2 ? 1 : 0;
                    int best = -1;
                    double bestScore = 1e9;
                    for (int b = 0; b < points.Count; b++)
                    {
                        if (a == b) continue;
                        double vx = points[b].X - points[a].X, vy = points[b].Y - points[a].Y;
                        double along = vx * dx + vy * dy;
                        double across = Math.Abs(vx * dy - vy * dx);
                        if (along <= 8 || across > along * 2.0) continue;
                        double score = along + 2.2 * across;
                        if (score >= bestScore) continue;
                        best = b;
                        bestScore = score;
                    }
                    next[a, key] = best;
                }
            }
        }

        public string Next(string id, char key)
        {
            int direction = Keys.IndexOf(char.ToUpperInvariant(key));
            if (direction < 0 || !indices.TryGetValue(id, out int origin)) return null;
            int target = next[origin, direction];
            return target < 0 ? null : ids[target];
        }

        /// <summary>Null origin means the active class tab; its other keys belong to the tab row.</summary>
        public SkillTreeNavStep Step(string fromNodeIdOrNullForTab, SkillTreeNavKey key, string returnNodeId)
        {
            if (fromNodeIdOrNullForTab == null)
            {
                if (key != SkillTreeNavKey.S)
                    return new SkillTreeNavStep(SkillTreeNavStepKind.TabRow, null);
                string target = returnNodeId != null && indices.ContainsKey(returnNodeId)
                    ? returnNodeId : ids.Length > 0 ? ids[0] : null;
                return new SkillTreeNavStep(target == null ? SkillTreeNavStepKind.Stay : SkillTreeNavStepKind.Node, target);
            }
            string nextId = key >= SkillTreeNavKey.W && key <= SkillTreeNavKey.D
                ? Next(fromNodeIdOrNullForTab, Keys[(int)key]) : null;
            if (nextId != null) return new SkillTreeNavStep(SkillTreeNavStepKind.Node, nextId);
            return key == SkillTreeNavKey.W
                ? new SkillTreeNavStep(SkillTreeNavStepKind.Tab, null)
                : new SkillTreeNavStep(SkillTreeNavStepKind.Stay, fromNodeIdOrNullForTab);
        }

        public IReadOnlyCollection<string> Reachable(string startId)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (!indices.TryGetValue(startId, out int start)) return seen;
            var todo = new Stack<int>();
            seen.Add(startId);
            todo.Push(start);
            while (todo.Count > 0)
            {
                int a = todo.Pop();
                for (int key = 0; key < 4; key++)
                {
                    int b = next[a, key];
                    if (b >= 0 && seen.Add(ids[b])) todo.Push(b);
                }
            }
            return seen;
        }
    }
}
