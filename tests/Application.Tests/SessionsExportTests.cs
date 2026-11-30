using BraveBackup.Application.Export;
using Xunit;

namespace BraveBackup.Application.Tests;

public sealed class SessionsExportTests : IDisposable
{
    private static readonly Guid Profile = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static string Fixture => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Sessions", "Archive.v4.sessions.bravebackup");
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SessionsExport_" + Guid.NewGuid().ToString("N"));

    public SessionsExportTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public async Task WritesAWindowFolderPerWindowWithGroupsAsSubfolders()
    {
        var path = Path.Combine(_root, "session.html");
        var result = await SessionsExportOperation.ExportAsync(Fixture, null, Profile, path);
        Assert.True(result.Windows >= 1 && result.Tabs >= 1);
        var html = File.ReadAllText(path);
        Assert.StartsWith("<!DOCTYPE NETSCAPE-Bookmark-file-1>", html);
        Assert.Contains("Window 1", html);
        Assert.Contains("Group Îñ", html);                                        // the open tab group becomes a subfolder
        Assert.Contains("HREF=\"https://selected.example.test/\"", html);
    }

    [Fact]
    public async Task NeverOverwritesAndRejectsAProfileWithoutASession()
    {
        var exists = Path.Combine(_root, "exists.html"); File.WriteAllText(exists, "keep");
        await Assert.ThrowsAsync<BraveBackup.Backup.Archive.BackupOperationException>(() => SessionsExportOperation.ExportAsync(Fixture, null, Profile, exists));
        Assert.Equal("keep", File.ReadAllText(exists));
        var none = Path.Combine(_root, "none.html");
        await Assert.ThrowsAsync<InvalidDataException>(() => SessionsExportOperation.ExportAsync(Fixture, null, Guid.NewGuid(), none));
        Assert.False(File.Exists(none));
    }
}
