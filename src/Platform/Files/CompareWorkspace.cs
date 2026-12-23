using System.Security.Cryptography;

namespace BraveBackup.Platform.Files;

/// <summary>A read-only snapshot of one source file placed in a <see cref="CompareWorkspace"/>.</summary>
/// <param name="Path">Absolute path of the working copy.</param>
/// <param name="Sha256">Lower-case hex SHA-256 of the copied bytes; Apply compares the live file against it.</param>
/// <param name="Length">Size in bytes.</param>
public sealed record StagedFile(string Path, string Sha256, long Length);

/// <summary>
/// Owner-only working area for Sync &amp; Merge. Sources are copied here when they enter a comparison; browsing, comparing and merging
/// run against the copies, so nothing real changes until the user approves. Disposing (abort or window close) deletes everything.
/// </summary>
public sealed class CompareWorkspace : IDisposable
{
    /// <summary>Largest single file that may be staged (same limit the bookmark merge page used).</summary>
    public const long MaximumFileBytes = 64L * 1024 * 1024;

    private const string Prefix = "BraveBackup-compare-";
    private const string MergePrefix = "BraveBackup-merge-";
    private static readonly System.Collections.Concurrent.ConcurrentBag<string> OwnMergeFolders = new();
    private int _counter;
    private bool _disposed;

    private CompareWorkspace(string root) => Root = root;

    /// <summary>Gets the private directory holding the working copies.</summary>
    public string Root { get; }

    /// <summary>Creates a new empty working area under the temporary folder, readable only by the current user.</summary>
    public static CompareWorkspace Create()
    {
        var root = Path.Combine(Path.GetTempPath(), Prefix + Guid.NewGuid().ToString("N"));
        BackupFileOperations.CreatePrivateDirectory(root);
        return new CompareWorkspace(root);
    }

    /// <summary>
    /// Creates a private temporary folder for one guarded write (the merged file frozen as the engine's source). The session deletes it when it is disposed;
    /// <see cref="CleanOwn"/> deletes what is left when the application exits.
    /// </summary>
    public static string CreateMergeFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), MergePrefix + Guid.NewGuid().ToString("N"));
        BackupFileOperations.CreatePrivateDirectory(folder);
        OwnMergeFolders.Add(folder);
        return folder;
    }

    /// <summary>Deletes the write folders this process created and did not clean up (call at exit); failures to delete are ignored.</summary>
    public static void CleanOwn()
    {
        foreach (var folder in OwnMergeFolders)
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Copies <paramref name="sourcePath"/> into the working area and returns the copy with its hash.</summary>
    /// <exception cref="InvalidDataException">The file is larger than <see cref="MaximumFileBytes"/>.</exception>
    public StagedFile Stage(string sourcePath, string name)
    {
        using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (input.Length > MaximumFileBytes) throw new InvalidDataException("The file is too large to compare.");
        return Write(name, output => input.CopyTo(output));
    }

    /// <summary>Places in-memory bytes (for example data read out of a backup) into the working area.</summary>
    public StagedFile StageBytes(ReadOnlySpan<byte> bytes, string name)
    {
        if (bytes.Length > MaximumFileBytes) throw new InvalidDataException("The data is too large to compare.");
        var copy = bytes.ToArray();
        return Write(name, output => output.Write(copy));
    }

    /// <summary>Deletes the whole working area; failures to delete are ignored (the next start cleans leftovers).</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Removes working areas and write folders left behind by an earlier run that was killed before it could clean up.</summary>
    /// <param name="temporaryFolder">The folder to clean; null means the user's temporary folder (where <see cref="Create"/> puts the areas).</param>
    /// <param name="createdBefore">Only areas created before this time are removed; null means before this process started (so a running window's area is kept).</param>
    public static void CleanStale(string? temporaryFolder = null, DateTime? createdBefore = null)
    {
        try
        {
            var started = createdBefore ?? System.Diagnostics.Process.GetCurrentProcess().StartTime;
            foreach (var directory in new[] { Prefix, MergePrefix }.SelectMany(prefix => Directory.EnumerateDirectories(temporaryFolder ?? Path.GetTempPath(), prefix + "*")))
            {
                if (Directory.GetCreationTime(directory) >= started) continue;
                try { Directory.Delete(directory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private StagedFile Write(string name, Action<Stream> fill)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var safeName = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var path = Path.Combine(Root, Interlocked.Increment(ref _counter) + "-" + safeName);
        using var output = BackupFileOperations.CreatePrivateFile(path);
        fill(output);
        output.Flush();
        output.Position = 0;
        return new StagedFile(path, Convert.ToHexString(SHA256.HashData(output)).ToLowerInvariant(), output.Length);
    }
}
