using BraveBackup.Core.Restore;
using BraveBackup.Platform.Recovery.Linux;

namespace BraveBackup.Backup.Restore;

/// <summary>
/// A <see cref="RestoreTransactionStore"/> that also publishes the authenticated restart record, so the restore can be rolled back after the
/// app restarts (see <c>LinuxRestartRollback</c>). Linux, encrypted safety backups and file targets only: a plain safety backup has no key to
/// authenticate the record with, and folder targets carry no directory evidence.
/// </summary>
public sealed class RestartRestoreStore : RestoreTransactionStore, IRestoreRestartRecordStore
{
    private readonly RestoreArtifactLease _lease;
    private readonly IReadOnlyDictionary<Guid, (string Directory, string Name)> _paths;
    private readonly IReadOnlyDictionary<Guid, (string InstallationRoot, string ProfileDirectory)> _owners;

    /// <param name="owners">For each mutation, the installation's user-data directory and the destination profile directory.</param>
    public RestartRestoreStore(IRestoreSourceVerifier context, RestoreArtifactLease artifacts,
        IReadOnlyDictionary<Guid, (string Directory, string Name)> targets,
        IReadOnlyDictionary<Guid, (string InstallationRoot, string ProfileDirectory)> owners,
        Func<string, string, CancellationToken, IRestoreTargetState> openTarget, CancellationToken token = default)
        : base(context, artifacts, targets, openTarget, token)
    { _lease = artifacts; _paths = targets; _owners = owners; }

    /// <summary>True when every target can describe itself to a restart record.</summary>
    public static bool CanDescribe(IEnumerable<IRestoreTargetState> targets) => targets.All(target => target is ILinuxRestoreTarget);

    /// <inheritdoc />
    public RestoreRestartTarget DescribeRestartTarget(Guid mutationId, string originalFingerprint, string replacementFingerprint, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (directory, name) = _paths[mutationId];
        var (installation, profile) = _owners[mutationId];
        var evidence = ((ILinuxRestoreTarget)Targets[mutationId]).CaptureRestartDirectoryEvidence();
        return new(mutationId, RestoreRestartTargetKind.File, installation, profile,
            Path.GetRelativePath(profile, Path.Combine(directory, name)), evidence, originalFingerprint, replacementFingerprint);
    }

    /// <inheritdoc />
    public void SaveRestartRecord(ReadOnlyMemory<byte> encryptedBytes) => _lease.SaveRestartRecord(encryptedBytes);
    /// <inheritdoc />
    public byte[] ReadRestartRecord() => _lease.ReadRestartRecord();
}
