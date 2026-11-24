using System.Text;

namespace BraveBackup.Core.Restore;

/// <summary>
/// Canonical byte image of a whole directory tree (files and empty directories), so the restore engine's single-image safety backup,
/// journal and rollback can carry folders such as extension storage. Paths are relative with '/'; entries are sorted ordinally.
/// </summary>
/// <remarks>Permissions and times are not part of the image: restored entries get owner-only modes from the platform target.</remarks>
public static class RestoreDirectoryPack
{
    public const int MaximumBytes = 64 * 1024 * 1024;
    public const int MaximumEntries = 20000;
    private static readonly byte[] Magic = "BBKDIR01"u8.ToArray();

    /// <summary>One file (<c>Content</c> set) or empty directory (<c>Content</c> null).</summary>
    public readonly record struct Entry(string Path, byte[]? Content);

    /// <summary>Whether <paramref name="path"/> is a safe relative path: no empty, dot or dot-dot parts, no separators other than '/', no control characters.</summary>
    public static bool IsSafePath(string? path) => !string.IsNullOrEmpty(path) && path.Length <= 768 && path.Split('/').All(part =>
        part.Length > 0 && part is not ("." or "..") && !part.Any(c => char.IsControl(c) || c is '\\' or ':'));

    /// <summary>Encodes the entries canonically (sorted, unique, safe paths, no file below another file). Throws when over the limits.</summary>
    public static byte[] Pack(IEnumerable<Entry> entries)
    {
        var sorted = entries.OrderBy(e => e.Path, StringComparer.Ordinal).ToArray();
        if (sorted.Length > MaximumEntries) throw new InvalidDataException("The folder has too many entries to restore safely.");
        long total = Magic.Length + 4;
        for (var i = 0; i < sorted.Length; i++)
        {
            if (!IsSafePath(sorted[i].Path)) throw new InvalidDataException("The folder contains an unsupported path.");
            if (i > 0 && (sorted[i].Path == sorted[i - 1].Path)) throw new InvalidDataException("The folder contains a duplicate path.");
            total += 9 + Encoding.UTF8.GetByteCount(sorted[i].Path) + (sorted[i].Content?.Length ?? 0);
            if (total > MaximumBytes) throw new InvalidDataException("The folder exceeds the 64 MiB restore limit.");
        }
        var files = sorted.Where(e => e.Content is not null).Select(e => e.Path + "/").ToArray();
        if (sorted.Any(e => files.Any(prefix => e.Path.StartsWith(prefix, StringComparison.Ordinal))))
            throw new InvalidDataException("The folder has a file where a directory is expected.");
        using var stream = new MemoryStream(checked((int)total)); using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
        writer.Write(Magic); writer.Write(sorted.Length);
        foreach (var entry in sorted)
        {
            var name = Encoding.UTF8.GetBytes(entry.Path);
            writer.Write(entry.Content is null ? (byte)0 : (byte)1); writer.Write(name.Length); writer.Write(name);
            writer.Write(entry.Content?.Length ?? 0); if (entry.Content is not null) writer.Write(entry.Content);
        }
        return stream.ToArray();
    }

    /// <summary>Decodes and re-validates an image produced by <see cref="Pack"/>; anything malformed or non-canonical throws.</summary>
    public static IReadOnlyList<Entry> Unpack(ReadOnlySpan<byte> image)
    {
        var bytes = image.ToArray();
        try
        {
            using var stream = new MemoryStream(bytes); using var reader = new BinaryReader(stream, Encoding.UTF8);
            if (!reader.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic)) throw Invalid();
            var count = reader.ReadInt32(); if (count is < 0 or > MaximumEntries) throw Invalid();
            var list = new List<Entry>(count);
            for (var i = 0; i < count; i++)
            {
                var kind = reader.ReadByte(); var nameLength = reader.ReadInt32();
                if (kind > 1 || nameLength is < 1 or > 4096 || nameLength > stream.Length - stream.Position) throw Invalid();
                var path = Encoding.UTF8.GetString(reader.ReadBytes(nameLength)); var length = reader.ReadInt32();
                if (length < 0 || length > stream.Length - stream.Position || kind == 0 && length != 0) throw Invalid();
                list.Add(new(path, kind == 0 ? null : reader.ReadBytes(length)));
            }
            if (stream.Position != stream.Length) throw Invalid();
            if (!Pack(list).AsSpan().SequenceEqual(bytes)) throw Invalid();   // canonical order, safe paths, limits
            return list;
        }
        catch (Exception error) when (error is EndOfStreamException or ArgumentException or OverflowException or DecoderFallbackException) { throw Invalid(); }
    }

    private static InvalidDataException Invalid() => new("Invalid folder restore image.");
}
