using System.Security.Cryptography;
using BraveBackup.Platform.Files;
using Xunit;

namespace BraveBackup.Backup.Tests.Compare;

public sealed class CompareWorkspaceTests
{
    [Fact]
    public void StagedCopiesAreOwnerOnlyHashedAndDeletedWithTheArea()
    {
        var workspace = CompareWorkspace.Create();
        var staged = workspace.StageBytes("hello"u8, "Name with / slash");
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData("hello"u8)), staged.Sha256);
        Assert.Equal(5, staged.Length); Assert.StartsWith(workspace.Root, staged.Path);
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(staged.Path));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(workspace.Root));
        }
        workspace.Dispose();
        Assert.False(Directory.Exists(workspace.Root));
        Assert.Throws<ObjectDisposedException>(() => workspace.StageBytes("x"u8, "late"));
    }

    [Fact]
    public void StagingACopyNeverChangesTheOriginalAndRefusesAnOversizedFile()
    {
        using var workspace = CompareWorkspace.Create();
        var file = Path.Combine(workspace.Root, "..", "stage-source-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(file, "original");
        try
        {
            var staged = workspace.Stage(file, "copy");
            File.WriteAllText(staged.Path, "changed copy");
            Assert.Equal("original", File.ReadAllText(file));
            Assert.Throws<InvalidDataException>(() => workspace.StageBytes(new byte[CompareWorkspace.MaximumFileBytes + 1], "big"));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void AnAreaLeftByAKilledRunIsRemovedOnTheNextStartButARunningOneIsKept()
    {
        var folder = Path.Combine(Path.GetTempPath(), "CleanStale_" + Guid.NewGuid().ToString("N"));   // a private folder: other tests' areas are not touched
        try
        {
            var leftover = Directory.CreateDirectory(Path.Combine(folder, "BraveBackup-compare-" + Guid.NewGuid().ToString("N")));
            File.WriteAllText(Path.Combine(leftover.FullName, "1-Bookmarks"), "x");
            var mergeLeftover = Directory.CreateDirectory(Path.Combine(folder, "BraveBackup-merge-" + Guid.NewGuid().ToString("N")));
            var unrelated = Directory.CreateDirectory(Path.Combine(folder, "something-else"));
            CompareWorkspace.CleanStale(folder);                                           // cutoff = this process's start: an area created now is a running one
            Assert.True(leftover.Exists);
            CompareWorkspace.CleanStale(folder, DateTime.Now.AddMinutes(1));               // as if the area belonged to an earlier run
            leftover.Refresh(); unrelated.Refresh();
            mergeLeftover.Refresh(); Assert.False(leftover.Exists); Assert.False(mergeLeftover.Exists); Assert.True(unrelated.Exists);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void AWriteFolderThatWasNotCleanedUpIsRemovedAtExit()
    {
        var folder = CompareWorkspace.CreateMergeFolder();
        File.WriteAllText(Path.Combine(folder, "source.bookmarks.bin"), "x");
        CompareWorkspace.CleanOwn();
        Assert.False(Directory.Exists(folder));
    }
}
