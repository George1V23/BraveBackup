using System.Buffers.Binary;
using BraveBackup.Core.Restore;
using BraveBackup.Platform.Recovery.Linux;
using BraveBackup.Platform.Recovery.Windows;
using Microsoft.Win32.SafeHandles;

namespace BraveBackup.Platform.Recovery;

/// <summary>
/// The single place that selects the host's restore recovery implementation. Callers stay free of
/// <c>OperatingSystem</c> checks; an unsupported host throws <see cref="PlatformNotSupportedException"/>.
/// Windows support is compiled but not natively validated.
/// </summary>
public static class RecoveryPlatform
{
    /// <summary>
    /// Whether a missing destination file may be created using permissions borrowed from an existing sibling file.
    /// True on Linux; the Windows destination-absent case is not supported yet.
    /// </summary>
    public static bool CanCreateFromSibling => OperatingSystem.IsLinux();

    /// <summary>Retains one target file (directory and file name) for guarded verified reads and publication.</summary>
    public static IRestoreTargetState OpenTarget(string directory, string name, CancellationToken token)
    {
        if (OperatingSystem.IsLinux()) return new LinuxRestoreExpectedState(directory, name, token);
        if (OperatingSystem.IsWindows()) return new WindowsRestoreExpectedState(directory, name, token);
        throw new PlatformNotSupportedException();
    }

    /// <summary>Acquires operation-lifetime ownership of the recovery artifacts. The result is disposable and must be disposed by the caller.</summary>
    public static IRestoreArtifacts AcquireArtifacts(IRestoreArtifactScope scope)
    {
        if (OperatingSystem.IsLinux()) return RestoreArtifactLease.Acquire(scope);
        if (OperatingSystem.IsWindows()) return WindowsRestoreArtifacts.Acquire(scope);
        throw new PlatformNotSupportedException();
    }

    /// <summary>
    /// Captures the recovery metadata (permissions and times) of an open file and sets its modified time to
    /// <paramref name="modifiedUtcTicks"/>. Linux stores the modified time at offset 12; Windows stores write time at 16 and access time at 24.
    /// </summary>
    public static byte[] CaptureMetadata(SafeFileHandle handle, long modifiedUtcTicks)
    {
        byte[] metadata;
        if (OperatingSystem.IsLinux())
        {
            metadata = LinuxRecoveryMetadata.Capture(handle);
            BinaryPrimitives.WriteInt64LittleEndian(metadata.AsSpan(12), modifiedUtcTicks);
        }
        else if (OperatingSystem.IsWindows())
        {
            metadata = WindowsRecoveryMetadata.Capture(handle);
            BinaryPrimitives.WriteInt64LittleEndian(metadata.AsSpan(16), modifiedUtcTicks);
            BinaryPrimitives.WriteInt64LittleEndian(metadata.AsSpan(24), modifiedUtcTicks);
        }
        else throw new PlatformNotSupportedException();
        return metadata;
    }
}
