using System.Text;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Discovery;
using BraveBackup.Backup.Restore;
using BraveBackup.Core.Restore;
using BraveBackup.Platform.Processes;
using Xunit;

namespace BraveBackup.Linux.Tests;

/// <summary>A merged Bookmarks file written through the real engine: exact result, safety backup, exact rollback, no leftovers.</summary>
public sealed class BraveBookmarksMergeSessionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MergeSession_" + Guid.NewGuid().ToString("N"));
    private const string Original = """{"roots":{"bookmark_bar":{"children":[{"id":"5","name":"Keep","type":"url","url":"https://keep.test/"}],"id":"1","name":"Bookmarks bar","type":"folder"},"other":{"children":[],"id":"2","name":"Other","type":"folder"},"synced":{"children":[],"id":"3","name":"Mobile","type":"folder"}},"version":1,"original":true}""";
    public void Dispose() => Directory.Delete(_root, true);

    private (BraveAppInfo App, BraveProfileInfo Profile) Target()
    {
        var data = Path.Combine(_root, "data"); var profile = Path.Combine(data, "Default"); Directory.CreateDirectory(profile);
        var path = Path.Combine(profile, "Bookmarks"); File.WriteAllText(path, Original); File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return (new(BraveAppChannel.Stable, "fixture", Path.Combine(_root, "brave"), data), new("Profile", profile, path));
    }

    private static byte[] Merged(string json = Original)
    {
        BraveBookmark Url(string n, string u) => new(BraveBookmarkType.Url, n, null, null, null, null, u, []);
        var source = new BraveBookmarksFile(1, [new BraveBookmarkRoot("bookmark_bar", "Bookmarks bar", null, null, [Url("New", "https://new.test/")])]);
        return BraveBookmarksMerge.Merge(Encoding.UTF8.GetBytes(json), BraveBookmarksCompare.Compare(source, BraveBookmarksParser.Parse(json)), null, DateTimeOffset.UtcNow).Json;
    }

    [Fact]
    public void WritesTheMergedFileThenRollsBackToTheExactOriginalAndLeavesNoTemporaryFile()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (app, profile) = Target(); var recovery = Path.Combine(_root, "safety"); Directory.CreateDirectory(recovery);
        var originalBytes = File.ReadAllBytes(profile.BookmarksPath); var merged = Merged();
        var tempBefore = Directory.GetDirectories(Path.GetTempPath(), "BraveBackup-merge-*").Length;

        using (var session = BraveBookmarksMergeSession.Create(app, profile, merged, recovery, null, () => ProcessPresence.Stopped))
        {
            session.Transaction.Prepare(); session.Transaction.Run();
            Assert.Equal(RestoreTransactionState.Completed, session.Transaction.State);
            Assert.Contains("https://new.test/", File.ReadAllText(profile.BookmarksPath)); Assert.Contains("https://keep.test/", File.ReadAllText(profile.BookmarksPath));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(profile.BookmarksPath));
            session.Transaction.Rollback(true);
            Assert.Equal(RestoreTransactionState.RolledBack, session.Transaction.State);
            Assert.Equal(originalBytes, File.ReadAllBytes(profile.BookmarksPath));                          // exact original bytes
            Assert.NotEmpty(Directory.GetFiles(recovery, "*.safety.backup"));                              // the safety backup is retained
        }
        Assert.Equal(tempBefore, Directory.GetDirectories(Path.GetTempPath(), "BraveBackup-merge-*").Length);   // the frozen source was deleted
    }

    [Fact]
    public void BravesEncryptedBookmarksCopyIsRemovedWithTheWriteAndComesBackWithTheRollback()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (app, profile) = Target(); var recovery = Path.Combine(_root, "safety"); Directory.CreateDirectory(recovery);
        var copy = Path.Combine(profile.ProfileDirectory, "EncryptedBookmarks2"); var bak = Path.Combine(profile.ProfileDirectory, "EncryptedBookmarks2.bak");
        File.WriteAllText(copy, "v10 old copy"); File.WriteAllText(bak, "v10 older copy");                 // Brave Nightly would load the copy and drop the new file

        using var session = BraveBookmarksMergeSession.Create(app, profile, Merged(), recovery, null, () => ProcessPresence.Stopped);
        session.Transaction.Prepare(); session.Transaction.Run();
        Assert.Equal(RestoreTransactionState.Completed, session.Transaction.State);
        Assert.False(File.Exists(copy)); Assert.True(File.Exists(bak));                                     // only the copy Brave trusts; the .bak is left alone
        Assert.Contains("https://new.test/", File.ReadAllText(profile.BookmarksPath));

        session.Transaction.Rollback(true);
        Assert.Equal("v10 old copy", File.ReadAllText(copy)); Assert.Contains("\"original\"", File.ReadAllText(profile.BookmarksPath));
    }

    [Fact]
    public void ARunningBrowserBlocksTheMergeBeforeAnyWriteAndInvalidBytesAreRejected()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (app, profile) = Target(); var recovery = Path.Combine(_root, "safety"); Directory.CreateDirectory(recovery);
        var before = File.ReadAllBytes(profile.BookmarksPath);
        Assert.ThrowsAny<IOException>(() => BraveBookmarksMergeSession.Create(app, profile, Merged(), recovery, null, () => ProcessPresence.Running));
        Assert.ThrowsAny<Exception>(() => BraveBookmarksMergeSession.Create(app, profile, "not json"u8.ToArray(), recovery, null, () => ProcessPresence.Stopped));
        Assert.Equal(before, File.ReadAllBytes(profile.BookmarksPath)); Assert.Empty(Directory.GetFiles(recovery));
    }
}
