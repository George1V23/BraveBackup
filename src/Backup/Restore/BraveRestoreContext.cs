using System.Security.Cryptography;
using BraveBackup.Platform;
using BraveBackup.Core.Archive;
using BraveBackup.Platform.Files;
using BraveBackup.Platform.Host;
using BraveBackup.Platform.Processes;
using BraveBackup.Platform.Recovery.Linux;
using BraveBackup.Backup.Discovery;
using BraveBackup.Core.Restore;

namespace BraveBackup.Backup.Restore;

/// <summary>Read-only frozen source/target/process checks that run before an explicit restore transaction writes anything.</summary>
public sealed class BraveRestoreContext : IRestoreSourceVerifier
{
    private readonly string _source;
    private readonly (BraveAppInfo Installation, BraveProfileInfo Profile)[] _targets;
    private readonly Func<ProcessPresence>? _observe;
    private readonly string _fingerprint;
    private readonly (long Length, long WriteTicks) _stamp;
    private BraveRestoreContext(string source, (BraveAppInfo, BraveProfileInfo)[] targets, Func<ProcessPresence>? observe, string fingerprint, (long, long) stamp)
    { _source = source; _targets = targets; _observe = observe; _fingerprint = fingerprint; _stamp = stamp; }
    /// <summary>Freezes authorized mappings and source bytes only after closed-browser/path validation; performs no writes.</summary>
    /// <remarks>Archive authentication and explicit final restore approval are separate prerequisites owned by the host.</remarks>
    public static BraveRestoreContext Capture(string sourceArchive,
        IReadOnlyList<(BraveAppInfo Installation, BraveProfileInfo Profile)> targets,
        Func<ProcessPresence>? observe = null, CancellationToken token = default)
    {
        var frozen = targets.Select(target => (
            Installation: target.Installation with { UserDataDirectory = Path.GetFullPath(target.Installation.UserDataDirectory) },
            Profile: target.Profile with { ProfileDirectory = Path.GetFullPath(target.Profile.ProfileDirectory) })).ToArray();
        if (frozen.Length == 0) throw new InvalidDataException("Select restore destinations first.");
        var source = Path.GetFullPath(sourceArchive);
        // The stamp is read before and after hashing so an edit during capture is rejected rather than frozen.
        var before = Stamp(source);
        var fingerprint = Fingerprint(source, token);
        if (Stamp(source) != before) throw new IOException("The restore source archive changed during capture.");
        var context = new BraveRestoreContext(source, frozen, observe, fingerprint, before);
        context.Verify(token); return context;
    }
    /// <summary>Full verification: rereads and hashes the entire source archive. Use before any write.</summary>
    public void Verify(CancellationToken token = default) => VerifyCore(SourceCheck.Full, token);
    /// <summary>
    /// Routine verification: checks the source archive's length and modified time instead of hashing it. It catches ordinary edits and
    /// replacements but not a deliberate same-size rewrite that preserves the modified time; <see cref="Verify(CancellationToken)"/> does.
    /// </summary>
    public void VerifyQuick(CancellationToken token = default) => VerifyCore(SourceCheck.Quick, token);
    /// <summary>Rechecks target paths and stopped-browser state for rollback using the operation's verified safety data; the source archive may be gone.</summary>
    public void VerifyRecovery(CancellationToken token = default) => VerifyCore(SourceCheck.None, token);
    private enum SourceCheck { None, Quick, Full }
    private void VerifyCore(SourceCheck check, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Observe(token) != ProcessPresence.Stopped) throw new IOException("Close Brave; restore browser state is running or cannot be verified.");
        var paths = new HashSet<string>(HostEnvironment.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var directories = new List<RecoveryDirectoryIdentity>();
        try
        {
            foreach (var target in _targets)
            {
                var path = BraveRestoreTargetGuard.Validate(target.Installation, target.Profile, _source, token);
                if (!paths.Add(path)) throw new IOException("Restore destinations must be distinct.");
                if (HostEnvironment.IsLinux)
                {
                    var identity = RecoveryDirectoryIdentity.Open(path);
                    try
                    {
                        if (directories.Any(existing => existing.RefersToSameDirectory(identity)))
                            throw new IOException("Restore destinations refer to the same physical directory.");
                        directories.Add(identity);
                    }
                    catch { identity.Dispose(); throw; }
                }
            }
            foreach (var identity in directories) identity.Verify();
        }
        finally { foreach (var identity in directories) identity.Dispose(); }
        if (check == SourceCheck.Full ? Fingerprint(_source, token) != _fingerprint : check == SourceCheck.Quick && Stamp(_source) != _stamp)
            throw new IOException("The restore source archive changed.");
        token.ThrowIfCancellationRequested();
        if (Observe(token) != ProcessPresence.Stopped) throw new IOException("Restore browser state changed or cannot be verified.");
    }
    private static (long Length, long WriteTicks) Stamp(string source)
    {
        using var input = SnapshotFileAccess.OpenRead(source);
        return (input.Length, File.GetLastWriteTimeUtc(input.SafeFileHandle).Ticks);
    }
    /// <summary>Checks Brave again after a target-specific validation step.</summary>
    internal void VerifyBrowserStopped(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Observe(token) != ProcessPresence.Stopped)
            throw new IOException("Restore browser state changed or cannot be verified.");
    }

    /// <summary>Uses the current verification token for native process observation.</summary>
    // Only the installations that are written into count: another Brave (Beta, Nightly, Origin) that is open does not hold up the write.
    private ProcessPresence Observe(CancellationToken token)
    {
        if (_observe is not null) return _observe();
        var states = _targets.Select(t => t.Installation.ProgramPath).Distinct().Select(path => ProcessPresenceProbe.ObserveInstallation(path, token)).ToList();
        return states.Contains(ProcessPresence.Running) ? ProcessPresence.Running : states.Contains(ProcessPresence.Unknown) ? ProcessPresence.Unknown : ProcessPresence.Stopped;
    }

    private static string Fingerprint(string source, CancellationToken token)
    {
        using var input = SnapshotFileAccess.OpenRead(source);
        return Fingerprint(input, token);
    }

    /// <summary>Checks that an opened archive is the source frozen for this restore.</summary>
    internal void VerifyOpenedSource(Stream input, CancellationToken token)
    {
        if (Fingerprint(input, token) != _fingerprint)
            throw new IOException("The opened restore source archive changed.");
    }

    /// <summary>Requires the current source to match the digest captured for review.</summary>
    internal void VerifyReviewedDigest(string expected)
    {
        if (!string.Equals(_fingerprint, expected, StringComparison.Ordinal))
            throw new IOException("The archive changed after inspection. Inspect and review it again.");
    }

    /// <summary>Checks that the category planner and transaction froze the same source bytes.</summary>
    internal void VerifySameSource(BraveRestoreContext expected)
    {
        if (!string.Equals(_source, expected._source, HostEnvironment.PathComparison) || _fingerprint != expected._fingerprint)
            throw new IOException("The restore source changed while preparing the transaction.");
    }

    private static string Fingerprint(Stream input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        input.Position = 0;
        if (input.Length > ArchiveLimits.MaxBytes + 3L * 1024 * 1024) throw new InvalidDataException("Restore source exceeds its supported size.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); var buffer = new byte[65536];
        try
        {
            long total = 0; int count;
            while ((count = input.Read(buffer)) != 0)
            {
                token.ThrowIfCancellationRequested(); total += count;
                if (total > ArchiveLimits.MaxBytes + 3L * 1024 * 1024) throw new InvalidDataException("Restore source exceeds its supported size.");
                hash.AppendData(buffer.AsSpan(0, count));
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }
}
