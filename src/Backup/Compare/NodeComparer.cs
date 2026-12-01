namespace BraveBackup.Backup.Compare;

/// <summary>A left/right pair of nodes with their relation and the paired children.</summary>
public sealed record PairedNode(CompareNode? Left, CompareNode? Right, CompareStatus Status, IReadOnlyList<PairedNode> Children);

/// <summary>Pairs the trees of two sources into aligned rows.</summary>
public static class NodeComparer
{
    /// <summary>
    /// Pairs two roots. Roots of the same kind are compared with each other whatever their names (so any two installations or profiles can be
    /// compared); roots of different kinds are shown as two one-sided rows. Below the roots, children pair by <see cref="CompareNode.Key"/>.
    /// </summary>
    public static IReadOnlyList<PairedNode> PairRoots(CompareNode? left, CompareNode? right)
    {
        if (left is null && right is null) return [];
        if (left is not null && right is not null && left.Kind == right.Kind) return [Pair(left, right)];
        var rows = new List<PairedNode>();
        if (left is not null) rows.Add(Pair(left, null));
        if (right is not null) rows.Add(Pair(null, right));
        return rows;
    }

    /// <summary>Pairs two nodes and, recursively, their children.</summary>
    public static PairedNode Pair(CompareNode? left, CompareNode? right)
    {
        var children = PairChildren(left?.Children ?? [], right?.Children ?? []);
        return new PairedNode(left, right, StatusOf(left, right, children), children);
    }

    private static IReadOnlyList<PairedNode> PairChildren(IReadOnlyList<CompareNode> left, IReadOnlyList<CompareNode> right)
    {
        var rightByKey = right.ToDictionary(n => n.Key, StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rows = new List<PairedNode>();
        foreach (var l in left)
        {
            rightByKey.TryGetValue(l.Key, out var r);
            if (r is not null) used.Add(r.Key);
            rows.Add(Pair(l, r));
        }
        rows.AddRange(right.Where(r => !used.Contains(r.Key)).Select(r => Pair(null, r)));
        return rows;
    }

    private static CompareStatus StatusOf(CompareNode? left, CompareNode? right, IReadOnlyList<PairedNode> children)
    {
        if (left is null) return CompareStatus.OnlyRight;
        if (right is null) return CompareStatus.OnlyLeft;
        if (left.Kind == CompareNodeKind.Component)
            return left.Digest is null || right.Digest is null ? CompareStatus.Unknown
                : left.Digest == right.Digest ? CompareStatus.Same : CompareStatus.Differs;
        if (children.Any(c => c.Status is CompareStatus.Differs or CompareStatus.OnlyLeft or CompareStatus.OnlyRight)) return CompareStatus.Differs;
        return children.Any(c => c.Status == CompareStatus.Unknown) ? CompareStatus.Unknown : CompareStatus.Same;
    }
}
