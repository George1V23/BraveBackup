using System.Security.Cryptography;
using BraveBackup.Core.Restore;
using BraveBackup.Platform.Files;

namespace BraveBackup.Platform.Recovery;

/// <summary>
/// A retained destination folder (for example one extension's storage) that the restore engine reads, replaces or removes as one
/// <see cref="RestoreDirectoryPack"/> image. The folder's content hash is retained at construction; any outside change before a read or
/// publish is reported instead of overwritten. Links and special files inside the folder are rejected, never followed.
/// </summary>
/// <remarks>
/// Replacement is a staged copy next to the target followed by two renames (old aside, new in); a crash between them leaves the old folder
/// as <c>.&lt;name&gt;.bbk-old-*</c> beside the target. Restored entries get owner-only modes. Linux is tested; Windows is not natively validated.
/// </remarks>
public sealed class DirectoryRestoreTarget : IRestoreTargetState
{
    private readonly string _parent, _path;
    private byte[]? _expected;       // pack hash of the retained state; null while the folder is absent
    private bool _absent;

    public DirectoryRestoreTarget(string parentDirectory, string name, CancellationToken token = default)
    {
        if (!RestoreDirectoryPack.IsSafePath(name) || name.Contains('/')) throw new ArgumentException("Invalid folder name.", nameof(name));
        _parent = Path.GetFullPath(parentDirectory); _path = Path.Combine(_parent, name);
        if (SnapshotFileAccess.Kind(_parent) is not (SnapshotNodeKind.Directory or SnapshotNodeKind.Missing)) throw new IOException("The destination folder's parent is not a plain directory.");
        (_absent, _expected) = Capture(token);
    }

    public RestoreFileImage ReadCurrent(CancellationToken token = default)
    {
        var pack = Verified(token);
        return pack is null ? new RestoreFileImage(false, default) : new RestoreFileImage(true, pack);
    }

    public void Publish(RestoreFileImage image, CancellationToken token = default)
    {
        Verified(token);
        IReadOnlyList<RestoreDirectoryPack.Entry>? entries = image.Exists ? RestoreDirectoryPack.Unpack(image.Content.Bytes.Span) : null;
        BackupFileOperations.CreatePrivateDirectory(_parent);    // a profile whose extension never stored data has no parent folder yet
        var tag = Guid.NewGuid().ToString("N");
        var stage = Path.Combine(_parent, $".{Path.GetFileName(_path)}.bbk-new-{tag}"); var old = Path.Combine(_parent, $".{Path.GetFileName(_path)}.bbk-old-{tag}");
        try
        {
            if (entries is not null) Materialize(stage, entries, token);
            var hadOld = Directory.Exists(_path);
            if (hadOld) Directory.Move(_path, old);
            try { if (entries is not null) Directory.Move(stage, _path); }
            catch { if (hadOld) Directory.Move(old, _path); throw; }
            if (hadOld) Directory.Delete(old, true);
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        var (absent, hash) = Capture(token);
        var expectedHash = entries is null ? null : SHA256.HashData(image.Content.Bytes.Span);
        if (absent != (entries is null) || !(hash ?? []).AsSpan().SequenceEqual(expectedHash ?? [])) throw new IOException("The restored folder does not match the expected content.");
        (_absent, _expected) = (absent, hash);
    }

    public void Dispose() { }

    private byte[]? Verified(CancellationToken token)
    {
        var (absent, hash) = Capture(token, keepPack: true, out var pack);
        if (absent != _absent || !(hash ?? []).AsSpan().SequenceEqual(_expected ?? [])) throw new IOException("The destination folder changed unexpectedly.");
        return pack;
    }

    private (bool Absent, byte[]? Hash) Capture(CancellationToken token) => Capture(token, false, out _);

    private (bool, byte[]?) Capture(CancellationToken token, bool keepPack, out byte[]? pack)
    {
        pack = null;
        var kind = SnapshotFileAccess.Kind(_path);
        if (kind == SnapshotNodeKind.Missing) return (true, null);
        if (kind != SnapshotNodeKind.Directory) throw new IOException("The destination is not a plain folder.");
        var entries = new List<RestoreDirectoryPack.Entry>();
        Walk(_path, "", entries, token);
        var bytes = RestoreDirectoryPack.Pack(entries); var hash = SHA256.HashData(bytes);
        if (keepPack) pack = bytes;
        return (false, hash);
    }

    private static void Walk(string directory, string prefix, List<RestoreDirectoryPack.Entry> entries, CancellationToken token)
    {
        var names = Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName).Select(n => n!).ToArray();
        if (names.Length == 0 && prefix.Length > 0) entries.Add(new(prefix.TrimEnd('/'), null));
        foreach (var name in names)
        {
            token.ThrowIfCancellationRequested();
            var full = Path.Combine(directory, name); var relative = prefix + name;
            switch (SnapshotFileAccess.Kind(full))
            {
                case SnapshotNodeKind.RegularFile:
                    var length = new FileInfo(full).Length;
                    if (length > RestoreDirectoryPack.MaximumBytes) throw new InvalidDataException("The folder exceeds the 64 MiB restore limit.");
                    entries.Add(new(relative, File.ReadAllBytes(full))); break;
                case SnapshotNodeKind.Directory: Walk(full, relative + "/", entries, token); break;
                default: throw new IOException("The folder contains a link or special file and cannot be restored safely.");
            }
        }
    }

    private static void Materialize(string root, IReadOnlyList<RestoreDirectoryPack.Entry> entries, CancellationToken token)
    {
        BackupFileOperations.CreatePrivateDirectory(root);
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var full = Path.Combine(root, entry.Path.Replace('/', Path.DirectorySeparatorChar));
            if (entry.Content is null) { Directory.CreateDirectory(full, PrivateDirectoryMode); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(full)!, PrivateDirectoryMode);
            File.WriteAllBytes(full, entry.Content);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(full, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private static UnixFileMode PrivateDirectoryMode => UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
}
