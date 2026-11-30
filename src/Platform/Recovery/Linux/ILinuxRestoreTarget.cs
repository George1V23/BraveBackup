using BraveBackup.Core.Restore;

namespace BraveBackup.Platform.Recovery.Linux;

/// <summary>A retained Linux restore target (file or flat directory) that the session verifies, reads and publishes under guard.</summary>
public interface ILinuxRestoreTarget : IDisposable
{
    /// <summary>Total bytes of the retained original image, for limit checks.</summary>
    long ImageBytes { get; }
    /// <summary>Same-boot directory-chain evidence bound into the restart record.</summary>
    string CaptureRestartDirectoryEvidence();
    /// <summary>Verifies and returns an owned copy of the currently expected state.</summary>
    RestoreFileImage ReadCurrent(CancellationToken token);
    /// <summary>Publishes <paramref name="image"/> under the directory lock after a final caller-owned context check, then adopts it.</summary>
    void Publish(RestoreFileImage image, Action verifyContext);
}
