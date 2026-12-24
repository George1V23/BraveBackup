using BraveBackup.Backup.Categories.Bookmarks;

namespace BraveBackup.Backup.Compare;

/// <summary>Which sides a Sync writes: both ways, or only one side (the other one is the source).</summary>
public enum SyncDirection { Both, LeftToRight, RightToLeft }

/// <summary>What a Merge does with a bookmark that is on both sides with a different title or folder; a Sync always uses <see cref="Leave"/>.</summary>
public enum ConflictChoice { Leave, KeepLeft, KeepRight, KeepBoth }

/// <summary>
/// Sync and Merge of two Bookmarks components, planned from their working copies (nothing is read from or written to a live file here).
/// A bookmark (by address) that only one side has is copied to the other side; one that both sides have with a different title or folder is a conflict,
/// which Sync leaves as it is on both sides and Merge settles per item with a <see cref="ConflictChoice"/>. The result is the complete new file of each side to write.
/// </summary>
public sealed class BookmarksSyncPlan
{
    private readonly BookmarksCopyPlan _toRight, _toLeft;

    private BookmarksSyncPlan(BookmarksCopyPlan toRight, BookmarksCopyPlan toLeft, SyncDirection direction) { _toRight = toRight; _toLeft = toLeft; Direction = direction; }

    /// <summary>Gets which sides are written.</summary>
    public SyncDirection Direction { get; }

    /// <summary>Gets the bookmarks only the left side has, as they would be added to the right side (empty when the right side is not written).</summary>
    public IReadOnlyList<BookmarkEntry> AddToRight => Direction == SyncDirection.RightToLeft ? [] : Only(_toRight);

    /// <summary>Gets the bookmarks only the right side has, as they would be added to the left side (empty when the left side is not written).</summary>
    public IReadOnlyList<BookmarkEntry> AddToLeft => Direction == SyncDirection.LeftToRight ? [] : Only(_toLeft);

    /// <summary>Gets the bookmarks on both sides that differ: the left side's entry and the right side's entry.</summary>
    public IReadOnlyList<(BookmarkEntry Left, BookmarkEntry Right)> Conflicts =>
        _toRight.Comparison.Items.Where(i => i.Kind == BookmarkDifference.Differs).Select(i => (i.Source!, i.Target!)).ToList();

    private static List<BookmarkEntry> Only(BookmarksCopyPlan plan) =>
        plan.Comparison.Items.Where(i => i.Kind == BookmarkDifference.OnlyInSource).Select(i => i.Source!).ToList();

    /// <summary>Compares two Bookmarks components. Reads the working copies only.</summary>
    public static BookmarksSyncPlan Build(CompareNode left, CompareNode right, SyncDirection direction) =>
        new(BookmarksCopyPlan.Build(left, right), BookmarksCopyPlan.Build(right, left), direction);

    /// <summary>The right side's new Bookmarks file, or null when it is not written or nothing would change. A live target that changed since the comparison is refused.</summary>
    public byte[]? MergedRight(Func<BookmarkEntry, BookmarkEntry, ConflictChoice>? choose = null, DateTimeOffset? now = null) =>
        Direction == SyncDirection.RightToLeft ? null : Write(_toRight, i => Resolution(choose?.Invoke(i.Source!, i.Target!), true), now);

    /// <summary>The left side's new Bookmarks file, or null when it is not written or nothing would change. A live target that changed since the comparison is refused.</summary>
    public byte[]? MergedLeft(Func<BookmarkEntry, BookmarkEntry, ConflictChoice>? choose = null, DateTimeOffset? now = null) =>
        Direction == SyncDirection.LeftToRight ? null : Write(_toLeft, i => Resolution(choose?.Invoke(i.Target!, i.Source!), false), now);

    // The plan's source is the side the choice is called "keep" for: KeepLeft takes the source when the source is the left side.
    private static BookmarkResolution Resolution(ConflictChoice? choice, bool sourceIsLeft) => choice switch
    {
        ConflictChoice.KeepBoth => BookmarkResolution.KeepBoth,
        ConflictChoice.KeepLeft when sourceIsLeft => BookmarkResolution.TakeSource,
        ConflictChoice.KeepRight when !sourceIsLeft => BookmarkResolution.TakeSource,
        _ => BookmarkResolution.KeepTarget
    };

    private static byte[]? Write(BookmarksCopyPlan plan, Func<BookmarkComparisonItem, BookmarkResolution> resolve, DateTimeOffset? now)
    {
        try { return plan.Merge(i => i.Kind == BookmarkDifference.Differs ? resolve(i) : null, now ?? DateTimeOffset.Now); }
        catch (InvalidDataException error) when (error.Message == "nothing") { return null; }
    }
}
