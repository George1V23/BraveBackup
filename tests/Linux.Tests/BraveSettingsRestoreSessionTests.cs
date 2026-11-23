using System.Text.Json.Nodes;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Discovery;
using BraveBackup.Backup.Restore;
using BraveBackup.Core.Restore;
using BraveBackup.Platform.Processes;
using Xunit;

namespace BraveBackup.Linux.Tests;

/// <summary>Bookmarks and settings restored together through the real engine: exact result, safety backup, exact rollback.</summary>
public sealed class BraveSettingsRestoreSessionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SettingsRestore_" + Guid.NewGuid().ToString("N"));
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private const string Marks = """{"roots":{},"version":1,"synthetic":"source-bookmarks"}""";

    public void Dispose() => Directory.Delete(_root, true);

    private (BraveAppInfo App, BraveProfileInfo Profile) Browser(string name, string preferences, string bookmarks)
    {
        var data = Path.Combine(_root, name); var profile = Path.Combine(data, "Default"); Directory.CreateDirectory(profile);
        foreach (var (file, text) in new[] { ("Preferences", preferences), ("Bookmarks", bookmarks) })
        {
            var path = Path.Combine(profile, file); File.WriteAllText(path, text);
            if (OperatingSystem.IsLinux()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        return (new(BraveAppChannel.Stable, "fixture", Path.Combine(_root, "brave"), data), new("Profile", profile, Path.Combine(profile, "Bookmarks")));
    }

    private async Task<(string Archive, Guid SourceProfile)> Archive()
    {
        var source = Browser("source", File.ReadAllText(Path.Combine(Fixtures, "Preferences.settings.json")), Marks);
        var archive = Path.Combine(_root, "out", "backup.bravebackup"); Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        await BraveArchiveBackup.CreateAsync([new BraveBackupSelection(source.App, [source.Profile])], ["bookmarks", "settings"], archive, null, "fast",
            [source.App.UserDataDirectory], "fixture", _ => Task.FromResult(false), null, default);
        return (archive, BraveArchiveInspection.Read(archive, null).Manifest!.Installations[0].Profiles[0].Id);
    }

    private static JsonNode At(JsonNode root, string path) => path.Split('.').Aggregate(root, (node, part) => node[part]!);

    [Fact]
    public async Task SettingsAndBookmarksRestoreTogetherAndRollBackToTheExactOriginalBytes()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (archive, sourceProfile) = await Archive();
        var destination = Browser("destination", File.ReadAllText(Path.Combine(Fixtures, "Preferences.restore-destination.json")), """{"roots":{},"version":1,"original":true}""");
        var preferences = Path.Combine(destination.Profile.ProfileDirectory, "Preferences");
        var originalPreferences = File.ReadAllBytes(preferences); var originalBookmarks = File.ReadAllBytes(destination.Profile.BookmarksPath);
        var recovery = Path.Combine(_root, "safety"); Directory.CreateDirectory(recovery);

        using var session = BraveProfileRestoreSession.Create(archive, null, [new(sourceProfile, destination.App, destination.Profile, ["bookmarks", "settings"])],
            recovery, safetyPassword: null, () => ProcessPresence.Stopped);
        session.Transaction.Prepare();
        Assert.Equal(2, session.Transaction.EntryStates.Count);                         // one entry per profile and category
        session.Transaction.Run();
        Assert.Equal(RestoreTransactionState.Completed, session.Transaction.State);
        Assert.All(session.Transaction.EntryStates, state => Assert.Equal(RestoreEntryState.Applied, state));

        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(Marks), File.ReadAllBytes(destination.Profile.BookmarksPath));
        var restored = JsonNode.Parse(File.ReadAllBytes(preferences))!;
        Assert.Equal("https://home.example.test/", (string?)At(restored, "homepage")); Assert.Equal(4, (int?)At(restored, "session.restore_on_startup"));
        Assert.Equal(2, At(restored, "session.startup_urls").AsArray().Count); Assert.Equal(1, (int?)At(restored, "bookmark_bar.visibility_state"));
        Assert.Equal("Synthetic destination", (string?)At(restored, "profile.name"));      // unrelated preferences stay
        Assert.NotNull(At(restored, "protection.macs"));                                    // Brave's integrity data is untouched
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(preferences));

        session.Transaction.Rollback(true);
        Assert.Equal(RestoreTransactionState.RolledBack, session.Transaction.State);
        Assert.Equal(originalPreferences, File.ReadAllBytes(preferences));                   // exact bytes, including formatting
        Assert.Equal(originalBookmarks, File.ReadAllBytes(destination.Profile.BookmarksPath));
    }

    [Fact]
    public async Task OnlySettingsCanBeRestoredAndLeavesBookmarksAlone()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (archive, sourceProfile) = await Archive();
        var destination = Browser("destination", File.ReadAllText(Path.Combine(Fixtures, "Preferences.restore-destination.json")), """{"roots":{},"version":1,"original":true}""");
        var originalBookmarks = File.ReadAllBytes(destination.Profile.BookmarksPath);
        var recovery = Path.Combine(_root, "safety"); Directory.CreateDirectory(recovery);
        using var session = BraveProfileRestoreSession.Create(archive, null, [new(sourceProfile, destination.App, destination.Profile, ["settings"])],
            recovery, null, () => ProcessPresence.Stopped);
        session.Transaction.Prepare(); session.Transaction.Run();
        Assert.Single(session.Transaction.EntryStates);
        Assert.Equal(originalBookmarks, File.ReadAllBytes(destination.Profile.BookmarksPath));
    }

    [Fact]
    public async Task ADestinationWithoutPreferencesBlocksTheRestoreBeforeAnyWrite()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (archive, sourceProfile) = await Archive();
        var destination = Browser("destination", "{}", """{"roots":{},"version":1,"original":true}""");
        File.Delete(Path.Combine(destination.Profile.ProfileDirectory, "Preferences"));
        var recovery = Path.Combine(_root, "safety"); Directory.CreateDirectory(recovery);
        var error = Assert.Throws<InvalidDataException>(() => BraveProfileRestoreSession.Create(archive, null,
            [new(sourceProfile, destination.App, destination.Profile, ["settings"])], recovery, null, () => ProcessPresence.Stopped));
        Assert.Contains("open it in Brave", error.Message);
        Assert.Empty(Directory.GetFiles(recovery));
    }

    [Fact]
    public async Task ARunningBrowserBlocksASettingsRestore()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (archive, sourceProfile) = await Archive();
        var destination = Browser("destination", "{}", """{"roots":{},"version":1}""");
        var recovery = Path.Combine(_root, "safety"); Directory.CreateDirectory(recovery);
        Assert.ThrowsAny<IOException>(() => BraveProfileRestoreSession.Create(archive, null, [new(sourceProfile, destination.App, destination.Profile, ["settings"])],
            recovery, null, () => ProcessPresence.Running));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(destination.Profile.ProfileDirectory, "Preferences")));
    }

    [Fact]
    public async Task UnsupportedCategoriesAreRejectedUpFront()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (archive, sourceProfile) = await Archive();
        var destination = Browser("destination", "{}", """{"roots":{},"version":1}""");
        Assert.Throws<InvalidDataException>(() => BraveProfileRestoreSession.Create(archive, null, [new(sourceProfile, destination.App, destination.Profile, ["passwords"])],
            _root, null, () => ProcessPresence.Stopped));
    }
}
