using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Extensions;
using BraveBackup.Backup.Discovery;
using BraveBackup.Backup.Restore;
using BraveBackup.Core.Restore;
using BraveBackup.Platform.Processes;
using Xunit;

namespace BraveBackup.Linux.Tests;

/// <summary>Extension storage restored through the real engine: installed extensions only, whole-folder replacement, exact rollback.</summary>
public sealed class BraveExtensionsRestoreSessionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ExtRestore_" + Guid.NewGuid().ToString("N"));
    private const string Installed = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Missing = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    public void Dispose() => Directory.Delete(_root, true);

    private static void Write(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }

    private (BraveAppInfo App, BraveProfileInfo Profile) Browser(string name)
    {
        var data = Path.Combine(_root, name); var profile = Path.Combine(data, "Default"); Directory.CreateDirectory(profile);
        Write(Path.Combine(profile, "Bookmarks"), """{"roots":{},"version":1}""");
        return (new(BraveAppChannel.Stable, "fixture", Path.Combine(_root, "brave"), data), new("Profile", profile, Path.Combine(profile, "Bookmarks")));
    }

    private static void Package(string profile, string id) =>
        Write(Path.Combine(profile, "Extensions", id, "1.0_0", "manifest.json"), $$"""{"manifest_version":3,"name":"Ext {{id[..2]}}","version":"1.0"}""");

    private async Task<(string Archive, Guid SourceProfile)> Archive()
    {
        var source = Browser("source"); var profile = source.Profile.ProfileDirectory;
        foreach (var id in new[] { Installed, Missing })
        {
            Package(profile, id);
            Write(Path.Combine(profile, "Local Extension Settings", id, "000003.log"), "backup-log-" + id);
            Write(Path.Combine(profile, "Local Extension Settings", id, "MANIFEST-000001"), "backup-manifest");
        }
        Write(Path.Combine(profile, "Sync Extension Settings", Installed, "000003.log"), "backup-sync");
        var archive = Path.Combine(_root, "out", "backup.bravebackup"); Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        await BraveArchiveBackup.CreateAsync([new BraveBackupSelection(source.App, [source.Profile])], ["extensions"], archive, null, "fast",
            [source.App.UserDataDirectory], "fixture", _ => Task.FromResult(false), null, default,
            new ExtensionBackupOptions { ObserveBrowserState = () => ProcessPresence.Stopped, ConfirmUnencryptedData = _ => Task.FromResult(true) });
        return (archive, BraveArchiveInspection.Read(archive, null).Manifest!.Installations[0].Profiles[0].Id);
    }

    private static string Folder(BraveProfileInfo profile, string area, string id) => Path.Combine(profile.ProfileDirectory, area, id);

    [Fact]
    public async Task OnlyInstalledExtensionsGetTheirStorageReplacedAndRollbackIsExact()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (archive, sourceProfile) = await Archive();
        var destination = Browser("destination"); var profile = destination.Profile.ProfileDirectory;
        Package(profile, Installed);                                                                   // installed; the other one is not
        Write(Path.Combine(Folder(destination.Profile, "Local Extension Settings", Installed), "000009.log"), "stale-destination-state");
        var recovery = Path.Combine(_root, "safety"); Directory.CreateDirectory(recovery);

        using var session = BraveProfileRestoreSession.Create(archive, null, [new(sourceProfile, destination.App, destination.Profile, ["extensions"])],
            recovery, null, () => ProcessPresence.Stopped);
        Assert.Contains(session.Notes, n => n.Contains("Not installed"));
        session.Transaction.Prepare();
        Assert.Equal(2, session.Transaction.EntryStates.Count);                                         // local + sync of the installed one
        Assert.All(session.MutationSteps, step => Assert.Equal(0, step));
        session.Transaction.Run();
        Assert.Equal(RestoreTransactionState.Completed, session.Transaction.State);

        var local = Folder(destination.Profile, "Local Extension Settings", Installed);
        Assert.Equal(new[] { "000003.log", "MANIFEST-000001" }, Directory.GetFiles(local).Select(Path.GetFileName).Order().ToArray());   // stale file gone: whole-folder replacement
        Assert.Equal("backup-log-" + Installed, File.ReadAllText(Path.Combine(local, "000003.log")));
        Assert.Equal("backup-sync", File.ReadAllText(Path.Combine(Folder(destination.Profile, "Sync Extension Settings", Installed), "000003.log")));
        Assert.False(Directory.Exists(Folder(destination.Profile, "Local Extension Settings", Missing)));                         // not installed: untouched
        Assert.False(Directory.Exists(Path.Combine(profile, "Extensions", Missing)));                                            // package files are never restored
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(profile, "Local Extension Settings")).Where(p => Path.GetFileName(p).StartsWith('.')));

        session.Transaction.Rollback(true);
        Assert.Equal(RestoreTransactionState.RolledBack, session.Transaction.State);
        Assert.Equal(new[] { "000009.log" }, Directory.GetFiles(local).Select(Path.GetFileName).ToArray());                               // exact original
        Assert.Equal("stale-destination-state", File.ReadAllText(Path.Combine(local, "000009.log")));
        Assert.False(Directory.Exists(Folder(destination.Profile, "Sync Extension Settings", Installed)));                        // it did not exist before
    }

    [Fact]
    public async Task NothingInstalledBlocksTheRestoreBeforeAnyWrite()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (archive, sourceProfile) = await Archive();
        var destination = Browser("destination");
        var recovery = Path.Combine(_root, "safety"); Directory.CreateDirectory(recovery);
        var error = Assert.Throws<InvalidDataException>(() => BraveProfileRestoreSession.Create(archive, null,
            [new(sourceProfile, destination.App, destination.Profile, ["extensions"])], recovery, null, () => ProcessPresence.Stopped));
        Assert.Contains("Install the extensions first", error.Message);
        Assert.Empty(Directory.GetFiles(recovery));
        Assert.False(Directory.Exists(Path.Combine(destination.Profile.ProfileDirectory, "Local Extension Settings")));
    }

    [Fact]
    public async Task ADestinationFolderChangedAfterReviewIsReportedNotOverwritten()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (archive, sourceProfile) = await Archive();
        var destination = Browser("destination"); Package(destination.Profile.ProfileDirectory, Installed);
        var local = Folder(destination.Profile, "Local Extension Settings", Installed); Write(Path.Combine(local, "000009.log"), "original");
        var recovery = Path.Combine(_root, "safety"); Directory.CreateDirectory(recovery);
        using var session = BraveProfileRestoreSession.Create(archive, null, [new(sourceProfile, destination.App, destination.Profile, ["extensions"])],
            recovery, null, () => ProcessPresence.Stopped);
        Write(Path.Combine(local, "000010.log"), "changed-by-someone-else");
        Assert.ThrowsAny<Exception>(() => { session.Transaction.Prepare(); session.Transaction.Run(); });
        Assert.Equal("changed-by-someone-else", File.ReadAllText(Path.Combine(local, "000010.log")));
        Assert.Equal("original", File.ReadAllText(Path.Combine(local, "000009.log")));
    }
}
