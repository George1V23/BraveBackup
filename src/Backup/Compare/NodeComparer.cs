namespace BraveBackup.Backup.Compare;

/// <summary>A left/right pair of nodes with their relation and the paired children.</summary>
/// <param name="Manual">True when the user paired the two nodes by hand (Beyond Compare's "Align With") instead of by name.</param>
public sealed record PairedNode(CompareNode? Left, CompareNode? Right, CompareStatus Status, IReadOnlyList<PairedNode> Children, bool Manual = false);

/// <summary>
/// Pairs the trees of two sources into aligned rows, the way the folder compare tools do: below a pair of folders the children are matched by name
/// (a folder only with a folder, a file only with a file), rows run folders first and then files, each by name, and an item without a partner
/// stands alone. The user can override the name matching for two nodes of the same kind (see <c>docs/sync-merge-alignment.md</c>).
/// </summary>
public static class NodeComparer
{
    /// <summary>
    /// Pairs two roots. Roots of the same kind are compared with each other whatever their names (so any two installations or profiles can be
    /// compared); roots of different kinds are shown as two one-sided rows. Below the roots, children pair by <see cref="CompareNode.Key"/>.
    /// </summary>
    public static IReadOnlyList<PairedNode> PairRoots(CompareNode? left, CompareNode? right, IReadOnlyList<(CompareNode Left, CompareNode Right)>? overrides = null)
    {
        if (left is null && right is null) return [];
        if (left is not null && right is not null && left.Kind == right.Kind) return [Pair(left, right, overrides)];
        var rows = new List<PairedNode>();
        if (left is not null) rows.Add(Pair(left, null, overrides));
        if (right is not null) rows.Add(Pair(null, right, overrides));
        return rows;
    }

    /// <summary>
    /// Pairs two nodes and, recursively, their children. A hand pairing of two nodes whose parents do not face each other puts the pair where the shallower node
    /// (the left one when both are as deep) is, and the other node is listed there too instead of under its own parent (the view puts it back under its real parent and levels the rows with filler rows); a pairing that cannot be placed is ignored.
    /// </summary>
    public static PairedNode Pair(CompareNode? left, CompareNode? right, IReadOnlyList<(CompareNode Left, CompareNode Right)>? overrides = null, bool manual = false)
    {
        var depth = new Dictionary<CompareNode, int>(ReferenceEqualityComparer.Instance);
        void Measure(CompareNode? node, int level) { if (node is null) return; depth[node] = level; foreach (var c in node.Children) Measure(c, level + 1); }
        Measure(left, 0); Measure(right, 0);
        var active = overrides ?? [];
        while (true)
        {
            var context = new Context(active, depth);
            var pair = Pair(left, right, context, manual);
            var unplaced = context.Displaced.Where(n => !context.Placed.Contains(n)).ToList();
            if (unplaced.Count == 0) return pair;
            active = active.Where(o => !unplaced.Any(n => ReferenceEquals(n, o.Left) || ReferenceEquals(n, o.Right))).ToList();
        }
    }

    // What one pairing run knows: the hand pairings, how deep every node is, and which nodes were taken from their own parent and where they were put.
    private sealed record Context(IReadOnlyList<(CompareNode Left, CompareNode Right)> Overrides, Dictionary<CompareNode, int> Depth)
    {
        public HashSet<CompareNode> Displaced { get; } = new(ReferenceEqualityComparer.Instance);
        public HashSet<CompareNode> Placed { get; } = new(ReferenceEqualityComparer.Instance);
    }

    private static PairedNode Pair(CompareNode? left, CompareNode? right, Context context, bool manual)
    {
        var children = PairChildren(left?.Children ?? [], right?.Children ?? [], context, left is not null && right is not null);
        return new PairedNode(left, right, StatusOf(left, right, children), children, manual);
    }

    private static bool IsLeaf(CompareNode node) => node.Kind is CompareNodeKind.Component or CompareNodeKind.Bookmark or CompareNodeKind.Item;

    private static bool IsFolder(CompareNode node) => !IsLeaf(node);

    private static IReadOnlyList<PairedNode> PairChildren(IReadOnlyList<CompareNode> leftKids, IReadOnlyList<CompareNode> rightKids, Context context, bool bothSides)
    {
        var overrides = context.Overrides;
        var (left, right) = (leftKids.ToList(), rightKids.ToList());
        foreach (var o in overrides) // a pairing across levels: the shallower node keeps its place, the other one is shown beside it
        {
            bool inLeft = left.Any(n => ReferenceEquals(n, o.Left)), inRight = right.Any(n => ReferenceEquals(n, o.Right));
            if (inLeft == inRight) continue;
            var leftAnchors = context.Depth.GetValueOrDefault(o.Left) <= context.Depth.GetValueOrDefault(o.Right);
            if (inLeft && leftAnchors && bothSides) { right.Add(o.Right); context.Placed.Add(o.Right); }
            else if (inRight && !leftAnchors && bothSides) { left.Add(o.Left); context.Placed.Add(o.Left); }
            else if (inLeft && !leftAnchors) { left.RemoveAll(n => ReferenceEquals(n, o.Left)); context.Displaced.Add(o.Left); }
            else if (inRight && leftAnchors) { right.RemoveAll(n => ReferenceEquals(n, o.Right)); context.Displaced.Add(o.Right); }
        }
        var rows = new List<(PairedNode Pair, string SortName, bool Folder)>();
        var usedRight = new HashSet<CompareNode>(ReferenceEqualityComparer.Instance);
        foreach (var l in left)
        {
            var manual = overrides.FirstOrDefault(o => ReferenceEquals(o.Left, l) && right.Contains(o.Right));
            var r = manual.Right ?? right.FirstOrDefault(x => !usedRight.Contains(x) && x.Kind == l.Kind && string.Equals(x.Key, l.Key, StringComparison.OrdinalIgnoreCase)
                                                              && !overrides.Any(o => ReferenceEquals(o.Right, x)));
            if (r is not null) usedRight.Add(r);
            rows.Add((Pair(l, r, context, manual.Right is not null), l.Name, IsFolder(l)));
        }
        foreach (var r in right.Where(x => !usedRight.Contains(x))) rows.Add((Pair(null, r, context, false), r.Name, IsFolder(r)));
        return rows.OrderBy(x => x.Folder ? 0 : 1).ThenBy(x => x.SortName, NaturalOrder.Instance).Select(x => x.Pair).ToList();
    }

    /// <summary>Orders nodes the way paired rows are ordered: folders first, then files, each by name.</summary>
    public static IReadOnlyList<CompareNode> Order(IEnumerable<CompareNode> nodes) =>
        nodes.OrderBy(n => IsFolder(n) ? 0 : 1).ThenBy(n => n.Name, NaturalOrder.Instance).ToList();

    private static CompareStatus StatusOf(CompareNode? left, CompareNode? right, IReadOnlyList<PairedNode> children)
    {
        if (left is null) return CompareStatus.OnlyRight;
        if (right is null) return CompareStatus.OnlyLeft;
        if (IsLeaf(left))
            return left.Digest is null || right.Digest is null ? CompareStatus.Unknown
                : left.Digest == right.Digest ? CompareStatus.Same : CompareStatus.Differs;
        if (children.Any(c => c.Status is CompareStatus.Differs or CompareStatus.OnlyLeft or CompareStatus.OnlyRight)) return CompareStatus.Differs;
        return children.Any(c => c.Status == CompareStatus.Unknown) ? CompareStatus.Unknown : CompareStatus.Same;
    }
}

/// <summary>Orders names the way file managers do: case-insensitive, and digit runs by their number ("Window 2" before "Window 10").</summary>
internal sealed class NaturalOrder : IComparer<string>
{
    public static readonly NaturalOrder Instance = new();

    public int Compare(string? x, string? y)
    {
        x ??= ""; y ??= "";
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                int si = i, sj = j;
                while (i < x.Length && char.IsAsciiDigit(x[i])) i++;
                while (j < y.Length && char.IsAsciiDigit(y[j])) j++;
                var a = x.AsSpan(si, i - si).TrimStart('0'); var b = y.AsSpan(sj, j - sj).TrimStart('0');
                var byLength = a.Length.CompareTo(b.Length);                                   // more digits = bigger number
                if (byLength != 0) return byLength;
                var byDigits = a.SequenceCompareTo(b);
                if (byDigits != 0) return byDigits;
            }
            else
            {
                var c = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (x.Length - i).CompareTo(y.Length - j);
    }
}
