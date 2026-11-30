using BraveBackup.Core.Restore;

namespace BraveBackup.Core.Restore;

/// <summary>Target file state retained by the transaction store: verified reads and guarded publication.</summary>
public interface IRestoreTargetState : IDisposable
{
    /// <summary>Returns an owned copy of the verified current target; an unexpected change throws.</summary>
    RestoreFileImage ReadCurrent(CancellationToken token = default);
    /// <summary>Replaces, creates or deletes the target only from its retained state and adopts the result after exact verification.</summary>
    void Publish(RestoreFileImage image, CancellationToken token = default);
}
/// <summary>Operation-owned encrypted recovery artifacts (safety and journal) with ownership checks.</summary>
public interface IRestoreArtifacts
{
    void Verify();
    void SaveSafety(ReadOnlyMemory<byte> encrypted);
    byte[] ReadSafety();
    void SaveJournal(ReadOnlyMemory<byte> encrypted);
    byte[] ReadJournal();
}

/// <summary>Verifies that the frozen restore source (and, for hosts that add them, browser state and paths) is unchanged.</summary>
/// <remarks>The store calls <see cref="Verify"/> immediately before every write and <see cref="VerifyQuick"/> for routine checks.</remarks>
public interface IRestoreSourceVerifier
{
    /// <summary>Full verification, including a complete re-read and hash of the source. Throws when anything changed.</summary>
    void Verify(CancellationToken token = default);
    /// <summary>Cheaper routine verification; it may rely on length and modified time instead of hashing the source.</summary>
    void VerifyQuick(CancellationToken token = default);
    /// <summary>Rollback prerequisites only (targets and browser state); the source archive may be gone.</summary>
    void VerifyRecovery(CancellationToken token = default);
}

/// <summary>Frozen, operation-scoped recovery artifact paths and the bounded I/O that platform artifact owners delegate to.</summary>
public interface IRestoreArtifactScope
{
    /// <summary>Full path of the encrypted safety artifact.</summary>
    string SafetyPath { get; }
    /// <summary>Full path of the encrypted journal artifact.</summary>
    string JournalPath { get; }
    /// <summary>Where the authenticated restart record is published (encrypted artifacts only).</summary>
    string RestartRecordPath { get; }
    /// <summary>Rechecks the fixed paths against protected roots, source collisions and links; throws when unsafe.</summary>
    void Validate();
    /// <summary>Creates the safety artifact once; it is never refreshed on resume.</summary>
    void SaveSafety(ReadOnlyMemory<byte> encrypted);
    /// <summary>Reads the safety artifact for authenticated verification.</summary>
    byte[] ReadSafety();
    /// <summary>Publishes a journal revision.</summary>
    void SaveJournal(ReadOnlyMemory<byte> encrypted);
    /// <summary>Reads the journal artifact for authenticated verification.</summary>
    byte[] ReadJournal();
}
