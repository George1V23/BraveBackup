namespace BraveBackup.Backup.Compare;

/// <summary>
/// Sync and Merge of two Settings components: a supported setting that only one side has is copied to the other side; one that both sides have with a
/// different value is a conflict, which Sync leaves as it is and Merge settles per key with a <see cref="ConflictChoice"/> (<c>KeepBoth</c> counts as leave: a setting has one value).
/// Built from the working copies; the result is the payload to write into each side with the Settings write.
/// </summary>
public sealed class SettingsSyncPlan
{
    private readonly CompareNode _left, _right;
    private readonly Dictionary<string, string?> _l, _r;

    private SettingsSyncPlan(CompareNode left, CompareNode right, SyncDirection direction)
    {
        (_left, _right, Direction) = (left, right, direction);
        _l = Values(left); _r = Values(right);
    }

    private static Dictionary<string, string?> Values(CompareNode component) =>
        (component.Leaves?.Children ?? []).ToDictionary(c => c.Key, c => c.Digest, StringComparer.Ordinal);

    /// <summary>Gets which sides are written.</summary>
    public SyncDirection Direction { get; }

    /// <summary>Gets the keys only the left side has, to be copied to the right side (empty when the right side is not written).</summary>
    public IReadOnlyList<string> AddToRight => Direction == SyncDirection.RightToLeft ? [] : _l.Keys.Where(k => !_r.ContainsKey(k)).Order(StringComparer.Ordinal).ToList();

    /// <summary>Gets the keys only the right side has, to be copied to the left side (empty when the left side is not written).</summary>
    public IReadOnlyList<string> AddToLeft => Direction == SyncDirection.LeftToRight ? [] : _r.Keys.Where(k => !_l.ContainsKey(k)).Order(StringComparer.Ordinal).ToList();

    /// <summary>Gets the keys both sides have with different values.</summary>
    public IReadOnlyList<string> Conflicts => _l.Keys.Where(k => _r.TryGetValue(k, out var v) && v != _l[k]).Order(StringComparer.Ordinal).ToList();

    /// <summary>Compares two Settings components. Reads the working copies only.</summary>
    public static SettingsSyncPlan Build(CompareNode left, CompareNode right, SyncDirection direction) => new(left, right, direction);

    /// <summary>The settings payload for the right side, or null when it is not written or nothing would change.</summary>
    public byte[]? MergedRight(Func<string, ConflictChoice>? choose = null) =>
        Direction == SyncDirection.RightToLeft ? null : Write(_left, _right, AddToRight, k => choose?.Invoke(k) == ConflictChoice.KeepLeft);

    /// <summary>The settings payload for the left side, or null when it is not written or nothing would change.</summary>
    public byte[]? MergedLeft(Func<string, ConflictChoice>? choose = null) =>
        Direction == SyncDirection.LeftToRight ? null : Write(_right, _left, AddToLeft, k => choose?.Invoke(k) == ConflictChoice.KeepRight);

    private byte[]? Write(CompareNode source, CompareNode target, IReadOnlyList<string> missing, Func<string, bool> takeSource)
    {
        var keys = missing.Concat(Conflicts.Where(takeSource)).ToList();
        if (keys.Count == 0) return null;
        try { return SettingsCopyPlan.Build(source, target, keys); }
        catch (InvalidDataException error) when (error.Message == "nothing") { return null; }
    }
}
