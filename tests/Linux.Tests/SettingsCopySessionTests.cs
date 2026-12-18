using System.Text.Json;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Compare;
using BraveBackup.Backup.Discovery;
using BraveBackup.Core.Restore;
using BraveBackup.Platform.Files;
using BraveBackup.Platform.Processes;
using Xunit;

namespace BraveBackup.Linux.Tests;

/// <summary>Settings copied between two profiles and written through the real engine: only the chosen settings change, safety backup, exact rollback, no leftovers.</summary>
public sealed class SettingsCopySessionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SettingsCopy_" + Guid.NewGuid().ToString("N"));
    private readonly CompareWorkspace _workspace = CompareWorkspace.Create();
    private const string SourcePrefs = """{"homepage":"https://new-home.test/","homepage_is_newtabpage":false,"browser":{"show_home_button":false},"session":{"restore_on_startup":1,"startup_urls":["https://n.test/"]},"bookmark_bar":{"show_on_all_tabs":true,"visibility_state":2}}""";
    private const string TargetPrefs = """{"homepage":"https://old-home.test/","homepage_is_newtabpage":false,"browser":{"show_home_button":true,"other":"keep"},"session":{"restore_on_startup":4,"startup_urls":["https://o.test/"]},"bookmark_bar":{"show_on_all_tabs":false,"visibility_state":1},"unrelated":{"x":1}}""";

    public void Dispose() { _workspace.Dispose(); Directory.Delete(_root, true); }

    private CompareNode Settings(string name, string preferences)
    {
        var data = Path.Combine(_root, name); var profile = Path.Combine(data, "Default"); Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "Bookmarks"), """{"version":1,"roots":{}}""");
        var prefs = Path.Combine(profile, "Preferences"); File.WriteAllText(prefs, preferences); File.SetUnixFileMode(prefs, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var app = new BraveAppInfo(BraveAppChannel.Stable, "fixture", Path.Combine(_root, "brave-" + name), data);
        using var source = InstalledBraveSource.ForProfile(app, new BraveProfileInfo("Default", profile, Path.Combine(profile, "Bookmarks")), _workspace);
        return source.Root.Children.Single(c => c.Key == "settings");
    }

    private (CompareNode Target, string Preferences, string Recovery, byte[] Payload) Plan(params string[] keys)
    {
        var from = Settings("source", SourcePrefs); var to = Settings("target", TargetPrefs);
        var recovery = Path.Combine(_root, "safety"); Directory.CreateDirectory(recovery);
        return (to, to.LivePath!, recovery, SettingsCopyPlan.Build(from, to, keys));
    }

    [Fact]
    public void WritesOnlyTheChosenSettingsThenRollsBackToTheExactOriginalAndLeavesNoTemporaryFile()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (target, file, recovery, payload) = Plan("homepage", "session.restore_on_startup");
        var original = File.ReadAllBytes(file);
        var tempBefore = Directory.GetDirectories(Path.GetTempPath(), "BraveBackup-merge-*").Length;

        using (var session = SettingsCopyPlan.CreateSession(target, payload, recovery, null, () => ProcessPresence.Stopped, default))
        {
            session.Transaction.Prepare(); session.Transaction.Run();
            Assert.Equal(RestoreTransactionState.Completed, session.Transaction.State);
            using var written = JsonDocument.Parse(File.ReadAllBytes(file));
            var root = written.RootElement;
            Assert.Equal("https://new-home.test/", root.GetProperty("homepage").GetString()); Assert.Equal(1, root.GetProperty("session").GetProperty("restore_on_startup").GetInt32());
            Assert.True(root.GetProperty("browser").GetProperty("show_home_button").GetBoolean());                       // not chosen: the target keeps its value
            Assert.Equal("keep", root.GetProperty("browser").GetProperty("other").GetString()); Assert.Equal(1, root.GetProperty("unrelated").GetProperty("x").GetInt32());
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
            session.Transaction.Rollback(true);
            Assert.Equal(RestoreTransactionState.RolledBack, session.Transaction.State);
            Assert.Equal(original, File.ReadAllBytes(file));                                                             // exact original bytes
            Assert.NotEmpty(Directory.GetFiles(recovery, "*.safety.backup"));
        }
        Assert.Equal(tempBefore, Directory.GetDirectories(Path.GetTempPath(), "BraveBackup-merge-*").Length);
    }

    [Fact]
    public void ARunningBrowserBlocksTheCopyBeforeAnyWrite()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (target, file, recovery, payload) = Plan("homepage");
        var before = File.ReadAllBytes(file);
        Assert.ThrowsAny<IOException>(() => SettingsCopyPlan.CreateSession(target, payload, recovery, null, () => ProcessPresence.Running, default));
        Assert.Equal(before, File.ReadAllBytes(file)); Assert.Empty(Directory.GetFiles(recovery));
    }

    [Fact]
    public void ASettingProtectedInSecurePreferencesIsRefusedAndNothingIsWritten()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (target, file, recovery, payload) = Plan("homepage");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(file)!, "Secure Preferences"), """{"homepage":"https://protected.test/"}""");
        var before = File.ReadAllBytes(file);
        var error = Assert.ThrowsAny<Exception>(() => { using var session = SettingsCopyPlan.CreateSession(target, payload, recovery, null, () => ProcessPresence.Stopped, default); session.Transaction.Prepare(); session.Transaction.Run(); });
        Assert.Contains("Secure Preferences", error.ToString());                                                          // refused for the right reason
        Assert.Equal(before, File.ReadAllBytes(file));
    }
}
