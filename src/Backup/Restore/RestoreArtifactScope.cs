using BraveBackup.Platform;
using BraveBackup.Platform.Host;
using BraveBackup.Backup.Export;
using BraveBackup.Core.Restore;
using BraveBackup.Platform.Recovery;

namespace BraveBackup.Backup.Restore;

/// <summary>Frozen, operation-scoped recovery paths outside browser/source data. No constructor writes occur.</summary>
public sealed class RestoreArtifactScope : IRestoreArtifactScope
{
    private readonly string[] _protectedRoots;
    private readonly string? _source;
    public string SafetyPath { get; }
    public string JournalPath { get; }
    public string RestartRecordPath { get; }
    /// <param name="unprotected">
    /// True for the automatic safety backup, which uses plain framing and the file names <c>.safety.backup</c> / <c>.journal.backup</c>;
    /// encrypted artifacts keep <c>.safety.encrypted</c> / <c>.journal.encrypted</c> so a file's name always matches its framing.
    /// Restart rollback (authenticated restart records) exists for the encrypted names only.
    /// </param>
    public RestoreArtifactScope(Guid operationId, string directory, string sourceArchive, IEnumerable<string> protectedDirectories, bool unprotected = false)
        : this(operationId, directory, protectedDirectories, Path.GetFullPath(sourceArchive), unprotected)
    {
    }

    internal static RestoreArtifactScope ForRestart(Guid operationId, string directory, IEnumerable<string> protectedDirectories) =>
        new(operationId, directory, protectedDirectories, null, false);

    private RestoreArtifactScope(Guid operationId, string directory, IEnumerable<string> protectedDirectories, string? source, bool unprotected)
    {
        if (operationId == Guid.Empty) throw new ArgumentException("A recovery operation identity is required.");
        _protectedRoots = protectedDirectories.Select(Path.GetFullPath).ToArray();
        _source = source;
        var folder = Path.GetFullPath(directory);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Choose an existing recovery folder.");
        SafetyPath = Path.Combine(folder, operationId.ToString("N") + (unprotected ? ".safety.backup" : ".safety.encrypted"));
        JournalPath = Path.Combine(folder, operationId.ToString("N") + (unprotected ? ".journal.backup" : ".journal.encrypted"));
        RestartRecordPath = Path.Combine(folder, operationId.ToString("N") + (unprotected ? ".restart.backup" : ".restart.encrypted"));
        Validate();
    }
    /// <summary>Rechecks fixed output paths against frozen browser roots, source collisions and filesystem links.</summary>
    public void Validate()
    {
        foreach (var path in new[] { SafetyPath, JournalPath, RestartRecordPath })
        {
            ExportDestinationGuard.Validate(path, _protectedRoots);
            if (string.Equals(path, _source, HostEnvironment.PathComparison))
                throw new InvalidOperationException("Recovery artifacts cannot replace the source archive.");
        }
    }
    /// <summary>Creates the safety artifact once; existing safety state is never refreshed during resume.</summary>
    public void SaveSafety(ReadOnlyMemory<byte> encrypted) { Validate(); RestoreArtifactStorage.Publish(SafetyPath, encrypted); }
    /// <summary>Reads the fixed safety artifact for authenticated coordinator verification.</summary>
    public byte[] ReadSafety() { Validate(); return RestoreArtifactStorage.Read(SafetyPath); }
    /// <summary>Publishes a journal revision at its fixed authorized path.</summary>
    public void SaveJournal(ReadOnlyMemory<byte> encrypted)
    {
        Validate(); RestoreArtifactStorage.Publish(JournalPath, encrypted, File.Exists(JournalPath));
    }
    /// <summary>Reads the fixed journal path for authenticated coordinator verification.</summary>
    public byte[] ReadJournal() { Validate(); return RestoreArtifactStorage.Read(JournalPath); }
}
