using System.Buffers.Binary;
using BraveBackup.Backup.Restore;
using BraveBackup.Core.Restore;
using BraveBackup.Platform.Recovery;
using BraveBackup.Platform.Recovery.Linux;
using Xunit;

namespace BraveBackup.Linux.Tests;

/// <summary>The host recovery selector: it must hand out the Linux implementations without callers checking the OS.</summary>
public sealed class RecoveryPlatformTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "RecoveryPlatform_" + Guid.NewGuid().ToString("N"));

    public RecoveryPlatformTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void CaptureMetadata_SetsOnlyTheModifiedTime()
    {
        if (!OperatingSystem.IsLinux()) return;
        var path = Path.Combine(_root, "file");
        File.WriteAllText(path, "content");
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var raw = LinuxRecoveryMetadata.Capture(handle);
        var captured = RecoveryPlatform.CaptureMetadata(handle, 123456789);
        Assert.Equal(raw.Length, captured.Length);
        Assert.Equal(123456789, BinaryPrimitives.ReadInt64LittleEndian(captured.AsSpan(12)));
        // Everything outside the modified-time field is exactly what the platform captured.
        Assert.Equal(raw.AsSpan(0, 12).ToArray(), captured.AsSpan(0, 12).ToArray());
        Assert.Equal(raw.AsSpan(20).ToArray(), captured.AsSpan(20).ToArray());
    }

    [Fact]
    public void CanCreateFromSibling_IsEnabledOnLinux()
    {
        if (!OperatingSystem.IsLinux()) return;
        Assert.True(RecoveryPlatform.CanCreateFromSibling);
    }

    [Fact]
    public void OpenTarget_RetainsTheTargetAndReportsExternalEdits()
    {
        if (!OperatingSystem.IsLinux()) return;
        var path = Path.Combine(_root, "target");
        File.WriteAllText(path, "original");
        using var state = RecoveryPlatform.OpenTarget(_root, "target", CancellationToken.None);
        using (var current = state.ReadCurrent())
            Assert.Equal("original"u8.ToArray(), current.Content.Bytes.ToArray());
        File.WriteAllText(path, "edited externally");
        Assert.Throws<IOException>(() => state.ReadCurrent());
    }

    [Fact]
    public void AcquireArtifacts_ReturnsAnOwnedVerifiableLeaseForTheScope()
    {
        if (!OperatingSystem.IsLinux()) return;
        var source = Path.Combine(_root, "source.bravebackup");
        File.WriteAllText(source, "synthetic");
        var folder = Directory.CreateDirectory(Path.Combine(_root, "recovery")).FullName;
        var scope = new RestoreArtifactScope(Guid.NewGuid(), folder, source, [Path.Combine(_root, "browser")]);
        var artifacts = RecoveryPlatform.AcquireArtifacts(scope);
        using var owner = Assert.IsAssignableFrom<IDisposable>(artifacts);
        artifacts.Verify();
        Assert.IsType<RestoreArtifactLease>(artifacts);
    }
}
