using System.Security.Cryptography;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Restore;
using BraveBackup.Platform.Processes;

namespace BraveBackup.Backup.Compare;

/// <summary>
/// Copying bookmarks from one compared node to another. The comparison and the merged result are made from the working copies; the target is only
/// written by <see cref="CreateSession"/> (an installed profile: through the restore engine, Brave closed, automatic safety backup first, exact rollback,
/// and only after the live Bookmarks file is verified to still match the copy that was compared) or by <see cref="WriteBack"/> (a backup or an export folder:
/// a new file is swapped in and the old one is kept as <c>.previous</c>).
/// </summary>
public sealed class BookmarksCopyPlan
{
    private BookmarksCopyPlan(CompareNode from, CompareNode to, BookmarkComparison comparison)
    {
        From = from;
        To = to;
        Comparison = comparison;
    }

    /// <summary>Gets the node whose bookmarks are brought over.</summary>
    public CompareNode From { get; }

    /// <summary>Gets the node that receives them.</summary>
    public CompareNode To { get; }

    /// <summary>Gets the address-based comparison of <see cref="From"/> (source) against <see cref="To"/> (target).</summary>
    public BookmarkComparison Comparison { get; }

    /// <summary>Gets whether the target is an installed Brave profile, written through the restore engine.</summary>
    public bool IsLive => To.App is not null && To.Profile is not null && To.LivePath is not null;

    /// <summary>Gets whether Apply may write into the target: an installed profile, a backup or an export folder.</summary>
    public bool CanWrite => IsLive || To.WriteBack is not null;

    /// <summary>Parses the working copy of a Bookmarks component. Reads only.</summary>
    /// <exception cref="InvalidOperationException">The node has no working copy of its bookmarks.</exception>
    public static BraveBookmarksFile Read(CompareNode node) => Parse(File.ReadAllBytes(Copy(node).Path));

    /// <summary>A plan that only writes into <paramref name="to"/> (nothing is compared); used to add chosen bookmarks to a live profile.</summary>
    public static BookmarksCopyPlan ForTarget(CompareNode to) => Build(to, to);

    /// <summary>
    /// Adds the bookmarks (their destination root and folders are in each entry) to a copy of the target's bookmarks, skipping any that already exist
    /// in the same folder with the same address, and returns the complete new Bookmarks file. Nothing is removed from the target.
    /// </summary>
    /// <exception cref="InvalidOperationException">The live target file changed since it was compared ("Changed since compared").</exception>
    /// <exception cref="InvalidDataException">Nothing would be added ("nothing").</exception>
    public byte[] AddEntries(IEnumerable<BookmarkEntry> entries, DateTimeOffset now)
    {
        EnsureTargetUnchanged();
        var bytes = File.ReadAllBytes(Copy(To).Path);
        var present = BraveBookmarksCompare.Flatten(Parse(bytes)).Select(e => e.LocationKey + "\u0002" + e.Url).ToHashSet(StringComparer.Ordinal);
        var items = entries.Where(e => present.Add(e.LocationKey + "\u0002" + e.Url)).Select(e => new BookmarkComparisonItem(BookmarkDifference.OnlyInSource, e, null)).ToList();
        if (items.Count == 0) throw new InvalidDataException("nothing");
        var result = BraveBookmarksMerge.Merge(bytes, new BookmarkComparison(items, new Dictionary<string, string>()), _ => BookmarkResolution.Add, now);
        return result.Json;
    }

    /// <summary>
    /// Deletes the moved items from a copy of the target's bookmarks and returns the complete new Bookmarks file; only the listed items are removed.
    /// </summary>
    /// <exception cref="InvalidOperationException">The live target file changed since it was compared ("Changed since compared").</exception>
    /// <exception cref="InvalidDataException">None of the items was found ("nothing").</exception>
    public byte[] RemoveEntries(IEnumerable<BookmarkRemoval> removals)
    {
        EnsureTargetUnchanged();
        var (json, removed) = BraveBookmarksMerge.Remove(File.ReadAllBytes(Copy(To).Path), removals);
        if (removed == 0) throw new InvalidDataException("nothing");
        return json;
    }

    /// <summary>Compares the working copies of two Bookmarks components. Reads only.</summary>
    /// <exception cref="InvalidOperationException">A node has no working copy of its bookmarks.</exception>
    public static BookmarksCopyPlan Build(CompareNode from, CompareNode to) =>
        new(from, to, BraveBookmarksCompare.Compare(Parse(File.ReadAllBytes(Copy(from).Path)), Parse(File.ReadAllBytes(Copy(to).Path))));

    /// <summary>
    /// Merges the source into a copy of the target using the chosen resolutions and returns the complete new Bookmarks file.
    /// </summary>
    /// <exception cref="InvalidOperationException">The live target file changed since it was compared ("Changed since compared").</exception>
    /// <exception cref="InvalidDataException">The choices would change nothing ("nothing").</exception>
    public byte[] Merge(Func<BookmarkComparisonItem, BookmarkResolution?> choose, DateTimeOffset now)
    {
        EnsureTargetUnchanged();
        var result = BraveBookmarksMerge.Merge(File.ReadAllBytes(Copy(To).Path), Comparison, choose, now);
        if (result.Added + result.Retitled + result.Moved == 0) throw new InvalidDataException("nothing");
        return result.Json;
    }

    /// <summary>
    /// Re-reads the live target file and refuses when its hash differs from the working copy that was compared. A backup or export target is checked by
    /// <see cref="WriteBack"/> itself, against the file, at the moment it writes.
    /// </summary>
    public void EnsureTargetUnchanged()
    {
        if (To.WriteBack is not null) return;
        var live = To.LivePath ?? throw new InvalidOperationException("The target is not a live profile.");
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(live))).ToLowerInvariant();
        if (!string.Equals(hash, Copy(To).Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Changed since compared");
    }

    /// <summary>Opens the guarded write of <paramref name="merged"/> into the target profile; the caller runs it through a <c>RestoreOperation</c>.</summary>
    public BraveProfileRestoreSession CreateSession(byte[] merged, string recoveryDirectory, string? safetyPassword, Func<ProcessPresence>? observe, CancellationToken token) =>
        BraveBookmarksMergeSession.Create(To.App ?? throw new InvalidOperationException("The target is not a live profile."),
            To.Profile ?? throw new InvalidOperationException("The target is not a live profile."), merged, recoveryDirectory, safetyPassword, observe, token);

    /// <summary>
    /// Writes <paramref name="merged"/> (the complete new Bookmarks file) into the backup or export folder the target comes from: a backup gets the native
    /// file and its portable copy replaced, an export folder gets a new <c>Bookmarks.json</c>; the old file is kept as <c>.previous</c>.
    /// </summary>
    /// <param name="password">The password of an encrypted backup; null otherwise. Not kept.</param>
    /// <exception cref="InvalidOperationException">The file changed since it was compared ("Changed since compared"), or the target is not a backup or export folder.</exception>
    /// <exception cref="InvalidDataException">The backup cannot be opened, or the new content is not valid.</exception>
    public void WriteBack(byte[] merged, string? password, CancellationToken token = default)
    {
        byte[] portable;
        try
        {
            BraveBookmarksRestore.CheckSupported(merged);
            portable = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(BraveBookmarksExporter.Export(Parse(merged)), BraveBookmarksExporter.JsonOptions);
        }
        catch (System.Text.Json.JsonException) { throw new InvalidDataException("The new bookmarks are not valid."); }
        switch (To.WriteBack)
        {
            case ArchiveTarget archive: ArchiveWriteBack.Replace(archive, new Dictionary<string, byte[]> { ["native-source"] = merged, ["portable-v1"] = portable }, password, token); break;
            case ExportTarget export: ExportWriteBack.Replace(export, portable); break;
            default: throw new InvalidOperationException("The target is not a backup or an export folder.");
        }
    }

    private static Platform.Files.StagedFile Copy(CompareNode node) => node.Staged ?? throw new InvalidOperationException("No working copy of the bookmarks.");

    private static BraveBookmarksFile Parse(byte[] bytes) =>
        BraveBookmarksParser.Parse(System.Text.Encoding.UTF8.GetString(bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? bytes[3..] : bytes));
}
