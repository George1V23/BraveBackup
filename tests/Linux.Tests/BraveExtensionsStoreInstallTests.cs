using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Extensions;
using BraveBackup.Backup.Discovery;
using BraveBackup.Platform.Processes;
using Xunit;

namespace BraveBackup.Linux.Tests;

/// <summary>The Web Store install preparation: drop-in files for missing Store extensions only, nothing else written, foreign files left alone.</summary>
public sealed class BraveExtensionsStoreInstallTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ExtStore_" + Guid.NewGuid().ToString("N"));
    private const string Store = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Side = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", Have = "cccccccccccccccccccccccccccccccc";
    private const string Json = "{\"external_update_url\":\"https://clients2.google.com/service/update2/crx\"}";

    public void Dispose() => Directory.Delete(_root, true);

    private static void Write(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }

    private (BraveAppInfo App, BraveProfileInfo Profile) Browser(string name)
    {
        var data = Path.Combine(_root, name); var profile = Path.Combine(data, "Default"); Directory.CreateDirectory(profile);
        Write(Path.Combine(profile, "Bookmarks"), """{"roots":{},"version":1}""");
        return (new(BraveAppChannel.Stable, "fixture", Path.Combine(_root, "brave"), data), new("Profile", profile, Path.Combine(profile, "Bookmarks")));
    }

    private static void Package(string profile, string id, string? updateUrl) =>
        Write(Path.Combine(profile, "Extensions", id, "2.5_0", "manifest.json"),
            "{\"manifest_version\":3,\"name\":\"Ext " + id[..2] + "\",\"version\":\"2.5\"" + (updateUrl is null ? "" : ",\"update_url\":\"" + updateUrl + "\"") + "}");

    private async Task<(string Archive, Guid SourceProfile)> Archive()
    {
        var source = Browser("source"); var profile = source.Profile.ProfileDirectory;
        Package(profile, Store, "https://clients2.google.com/service/update2/crx");
        Package(profile, Side, null);                                             // sideloaded: no Store update URL
        Package(profile, Have, "https://clients2.google.com/service/update2/crx");
        var archive = Path.Combine(_root, "out", "backup.bravebackup"); Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        await BraveArchiveBackup.CreateAsync([new BraveBackupSelection(source.App, [source.Profile])], ["extensions"], archive, null, "fast",
            [source.App.UserDataDirectory], "fixture", _ => Task.FromResult(false), null, default,
            new ExtensionBackupOptions { ObserveBrowserState = () => ProcessPresence.Stopped, ConfirmUnencryptedData = _ => Task.FromResult(true) });
        return (archive, BraveArchiveInspection.Read(archive, null).Manifest!.Installations[0].Profiles[0].Id);
    }

    [Fact]
    public async Task OnlyMissingStoreExtensionsGetAnInstallFile()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (archive, source) = await Archive(); var destination = Browser("destination");
        Package(destination.Profile.ProfileDirectory, Have, "https://clients2.google.com/service/update2/crx");           // already installed
        var folder = BraveExtensionsStoreInstall.DropInFolder(destination.App.UserDataDirectory);
        var before = Directory.GetFileSystemEntries(destination.App.UserDataDirectory).Length;

        var result = BraveExtensionsStoreInstall.Prepare(archive, null, source, destination.App, destination.Profile, () => ProcessPresence.Stopped);
        Assert.Equal(("Ext aa", "2.5"), Assert.Single(result.Prepared));
        Assert.Contains(result.Skipped, s => s.ExtensionId == Side && s.Reason.Contains("Not from the Chrome Web Store"));
        Assert.Contains(result.Skipped, s => s.ExtensionId == Have && s.Reason.Contains("Already installed"));
        Assert.Equal(Json, File.ReadAllText(Path.Combine(folder, Store + ".json")));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(folder, Store + ".json")));
        Assert.Single(Directory.GetFiles(folder));
        Assert.Equal(before + 1, Directory.GetFileSystemEntries(destination.App.UserDataDirectory).Length);               // only the folder; no profile file touched
        Assert.False(Directory.Exists(Path.Combine(destination.Profile.ProfileDirectory, "Extensions", Store)));

        var again = BraveExtensionsStoreInstall.Prepare(archive, null, source, destination.App, destination.Profile, () => ProcessPresence.Stopped);
        Assert.Empty(again.Prepared); Assert.Contains(again.Skipped, s => s.ExtensionId == Store && s.Reason.Contains("already prepared"));

    }

    [Fact]
    public async Task ARunningBrowserBlocksPreparationAndWritesNothing()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (archive, source) = await Archive(); var destination = Browser("destination");
        Assert.Throws<BraveBackup.Backup.Archive.BackupOperationException>(() => BraveExtensionsStoreInstall.Prepare(archive, null, source, destination.App, destination.Profile, () => ProcessPresence.Running));
        Assert.False(Directory.Exists(BraveExtensionsStoreInstall.DropInFolder(destination.App.UserDataDirectory)));
    }

    [Fact]
    public async Task AnExistingForeignInstallFileIsLeftAlone()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (archive, source) = await Archive(); var destination = Browser("destination");
        var foreign = Path.Combine(BraveExtensionsStoreInstall.DropInFolder(destination.App.UserDataDirectory), Store + ".json");
        Write(foreign, "{\"external_crx\":\"/mine.crx\"}");
        var result = BraveExtensionsStoreInstall.Prepare(archive, null, source, destination.App, destination.Profile, () => ProcessPresence.Stopped);
        Assert.Contains(result.Skipped, s => s.ExtensionId == Store && s.Reason.Contains("left alone"));
        Assert.Equal("{\"external_crx\":\"/mine.crx\"}", File.ReadAllText(foreign));
        Assert.Equal("{\"external_crx\":\"/mine.crx\"}", File.ReadAllText(foreign));
    }
}
