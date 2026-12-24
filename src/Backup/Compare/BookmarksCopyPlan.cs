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

    /// <summary>
    /// For an installed profile, reads the live Bookmarks file again into the node's working copy (so the comparison shows what the browser's file holds now)
    /// and returns the node with the new digest; any other node is returned as it is.
    /// </summary>
    /// <exception cref="IOException">The live file or the working copy cannot be read or written.</exception>
    public static CompareNode Reread(CompareNode node)
    {
        if (node.Staged is not { } staged || node.App is null || node.Profile is null || node.LivePath is null) return node;
        var bytes = File.ReadAllBytes(node.LivePath);
        File.WriteAllBytes(staged.Path, bytes);
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return node with { Staged = new Platform.Files.StagedFile(staged.Path, hash, bytes.Length), Digest = hash };
    }

    /// <summary>Parses the working copy of a Bookmarks component. Reads only.</summary>
    /// <exception cref="InvalidOperationException">The node has no working copy of its bookmarks.</exception>
    public static BraveBookmarksFile Read(CompareNode node) => Parse(File.ReadAllBytes(Copy(node).Path));

    /// <summary>A plan that only writes into <paramref name="to"/> (nothing is compared); used to add chosen bookmarks to a live profile.</summary>
    public static BookmarksCopyPlan ForTarget(CompareNode to) => Build(to, to);

    /// <summary>
    /// Applies the steps, in order, to a copy of the target's bookmarks and returns the complete new Bookmarks file. An added bookmark that already exists in
    /// the same folder with the same address is skipped. Nothing is removed beyond what a Remove or Move step names.
    /// </summary>
    /// <exception cref="InvalidOperationException">The live target file changed since it was compared ("Changed since compared").</exception>
    /// <exception cref="InvalidDataException">The steps would change nothing ("nothing").</exception>
    public byte[] Apply(IEnumerable<BookmarkStep> steps, DateTimeOffset now)
    {
        EnsureTargetUnchanged();
        var bytes = Replay(File.ReadAllBytes(Copy(To).Path), steps, now, out var changed);
        if (changed == 0) throw new InvalidDataException("nothing");
        return bytes;
    }

    /// <summary>The addresses in the bookmarks of the node's working copy once the steps are applied (no steps: as compared). Reads only.</summary>
    public static HashSet<string> Addresses(CompareNode node, IEnumerable<BookmarkStep> steps) =>
        BraveBookmarksCompare.Flatten(Parse(Replay(File.ReadAllBytes(Copy(node).Path), steps, DateTimeOffset.UtcNow, out _))).Select(e => e.Url).ToHashSet(StringComparer.Ordinal);

    private static byte[] Replay(byte[] bytes, IEnumerable<BookmarkStep> steps, DateTimeOffset now, out int changed)
    {
        changed = 0;
        foreach (var step in steps)
        {
            int count;
            switch (step)
            {
                case BookmarkStep.Add add:
                    var present = BraveBookmarksCompare.Flatten(Parse(bytes)).Select(e => e.LocationKey + "\u0002" + e.Url).ToHashSet(StringComparer.Ordinal);
                    var items = add.Entries.Where(e => present.Add(e.LocationKey + "\u0002" + e.Url)).Select(e => new BookmarkComparisonItem(BookmarkDifference.OnlyInSource, e, null)).ToList();
                    count = items.Count;
                    if (count > 0) bytes = BraveBookmarksMerge.Merge(bytes, new BookmarkComparison(items, new Dictionary<string, string>()), _ => BookmarkResolution.Add, now).Json;
                    break;
                case BookmarkStep.Remove remove: (bytes, count) = BraveBookmarksMerge.Remove(bytes, remove.Items); break;
                case BookmarkStep.Move move: (bytes, count) = BraveBookmarksMerge.Move(bytes, move.Items, move.Root, move.Folders, now); break;
                default: throw new InvalidOperationException("Unknown step.");
            }
            changed += count;
        }
        return bytes;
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

    /// <summary>The target's bookmarks file as it was compared (and, for a live target, as it is until a write), used to write it back for an undo.</summary>
    public byte[] Original() => File.ReadAllBytes(Copy(To).Path);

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
