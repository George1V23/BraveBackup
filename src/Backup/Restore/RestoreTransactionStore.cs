using BraveBackup.Platform;
using BraveBackup.Core.Restore;
using BraveBackup.Platform.Host;
using BraveBackup.Platform.Recovery;
using BraveBackup.Platform.Recovery.Linux;

namespace BraveBackup.Backup.Restore;

/// <summary>Platform-neutral <see cref="IRestoreTransactionStore"/> over retained per-target state and owned recovery artifacts.</summary>
/// <remarks>
/// Use <see cref="Create"/> for the host platform. Targets are single files directly inside authorized directories and are retained
/// from construction. Writes act only on the retained file identity, so external edits or replacements are reported instead of
/// overwritten. The host must authenticate the archive, obtain final approval and keep the artifacts alive. Routine context checks are quick
/// (source length/time); the source is fully re-hashed at construction and before each write. Windows support is not natively validated.
/// </remarks>
public class RestoreTransactionStore : IRestoreTransactionStore, IDisposable
{
    private readonly IRestoreSourceVerifier _context;
    private readonly IRestoreArtifacts _artifacts;
    private readonly Dictionary<Guid, IRestoreTargetState> _targets = [];
    /// <summary>The retained targets by mutation, for subclasses that describe them to the restart record.</summary>
    protected IReadOnlyDictionary<Guid, IRestoreTargetState> Targets => _targets;
    private bool _disposed;

    /// <summary>Creates a store for the host OS. <paramref name="artifacts"/> must come from the same platform.</summary>
    public static RestoreTransactionStore Create(IRestoreSourceVerifier context, IRestoreArtifacts artifacts,
        IReadOnlyDictionary<Guid, (string Directory, string Name)> targets, CancellationToken token = default)
    {
        return new(context, artifacts, targets, RecoveryPlatform.OpenTarget, token);
    }

    /// <summary>Captures every target's original state; nothing is written. Disposes partial captures on failure.</summary>
    public RestoreTransactionStore(IRestoreSourceVerifier context, IRestoreArtifacts artifacts,
        IReadOnlyDictionary<Guid, (string Directory, string Name)> targets,
        Func<string, string, CancellationToken, IRestoreTargetState> openTarget, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(context); ArgumentNullException.ThrowIfNull(artifacts); ArgumentNullException.ThrowIfNull(openTarget);
        if (targets.Count == 0) throw new ArgumentException("At least one restore target is required.");
        _context = context; _artifacts = artifacts;
        try
        {
            context.Verify(token);
            var seen = new HashSet<(string, string)>(HostEnvironment.IsWindows ? new CaseInsensitivePair() : EqualityComparer<(string, string)>.Default);
            foreach (var (id, target) in targets)
            {
                if (!seen.Add((Path.GetFullPath(target.Directory), target.Name))) throw new IOException("Restore targets must be distinct.");
                _targets.Add(id, openTarget(target.Directory, target.Name, token));
            }
        }
        catch { Dispose(); throw; }
    }

    private sealed class CaseInsensitivePair : IEqualityComparer<(string, string)>
    {
        public bool Equals((string, string) x, (string, string) y) =>
            string.Equals(x.Item1, y.Item1, StringComparison.OrdinalIgnoreCase) && string.Equals(x.Item2, y.Item2, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string, string) value) => HashCode.Combine(value.Item1.ToUpperInvariant(), value.Item2.ToUpperInvariant());
    }

    /// <summary>Quick check of frozen source (length/time), paths, browser state and artifact ownership; writes re-verify the source fully.</summary>
    public void VerifyContext(CancellationToken token) { ObjectDisposedException.ThrowIf(_disposed, this); _context.VerifyQuick(token); _artifacts.Verify(); }
    /// <summary>Rollback prerequisites: artifacts and browser/target state, without requiring the source archive to still exist.</summary>
    public void VerifyRecoveryContext(CancellationToken token) { ObjectDisposedException.ThrowIf(_disposed, this); _context.VerifyRecovery(token); _artifacts.Verify(); }
    public RestoreFileImage ReadTarget(Guid mutationId, CancellationToken token) => Target(mutationId).ReadCurrent(token);
    public void WriteTargetAtomic(Guid mutationId, RestoreFileImage image)
    {
        var target = Target(mutationId);
        _context.Verify(); // full source hash immediately before every write; routine checks are quick
        // Linux file targets publish under the directory lock and re-run this check at the last moment before the rename.
        if (target is ILinuxRestoreTarget guarded) guarded.Publish(image, () => { _context.Verify(); _artifacts.Verify(); });
        else target.Publish(image);
    }
    /// <summary>Publishes a rollback image with the recovery checks, so rollback still works after the source archive was moved or deleted.</summary>
    public void WriteRecoveryTargetAtomic(Guid mutationId, RestoreFileImage image)
    {
        var target = Target(mutationId);
        _context.VerifyRecovery();
        if (target is ILinuxRestoreTarget guarded) guarded.Publish(image, () => { _context.VerifyRecovery(); _artifacts.Verify(); });
        else target.Publish(image);
    }
    public void SaveSafety(ReadOnlyMemory<byte> encryptedBytes) => _artifacts.SaveSafety(encryptedBytes);
    public byte[] ReadSafety() => _artifacts.ReadSafety();
    public void SaveJournal(ReadOnlyMemory<byte> encryptedBytes) => _artifacts.SaveJournal(encryptedBytes);
    public byte[] ReadJournal() => _artifacts.ReadJournal();

    private IRestoreTargetState Target(Guid id)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _targets.TryGetValue(id, out var state) ? state : throw new KeyNotFoundException("Unknown restore target.");
    }
    /// <summary>Releases target handles and buffers; the artifacts remain owned by the caller.</summary>
    public void Dispose()
    { if (_disposed) return; _disposed = true; foreach (var state in _targets.Values) state.Dispose(); _targets.Clear(); }
}
