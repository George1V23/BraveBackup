using System.Text;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Discovery;
using BraveBackup.Platform.Files;

namespace BraveBackup.Backup.Tests.Compare;

/// <summary>A temporary Brave-like data folder, a working area and helpers to make archives and export folders for the Sync &amp; Merge tests.</summary>
internal sealed class CompareFixture : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "CompareFixture_" + Guid.NewGuid().ToString("N"));
    public CompareWorkspace Workspace { get; } = CompareWorkspace.Create();

    public CompareFixture() => Directory.CreateDirectory(Root);

    public void Dispose()
    {
        Workspace.Dispose();
        if (Directory.Exists(Root)) Directory.Delete(Root, true);
    }

    /// <summary>A Chromium Bookmarks file with the given links in the bookmarks bar and optionally some in Other bookmarks.</summary>
    public static string Marks(params (string Name, string Url)[] bar) => Marks(bar, []);

    public static string Marks((string Name, string Url)[] bar, (string Name, string Url)[] other) =>
        """{"version":1,"roots":{"bookmark_bar":{"type":"folder","name":"Bookmarks bar","children":[""" + Links(bar) +
        """]},"other":{"type":"folder","name":"Other bookmarks","children":[""" + Links(other) + """]},"synced":{"type":"folder","name":"Mobile bookmarks","children":[]}}}""";

    private static string Links((string Name, string Url)[] items) =>
        string.Join(",", items.Select(i => $$"""{"type":"url","name":"{{i.Name}}","url":"{{i.Url}}"}"""));

    /// <summary>A Preferences file holding the seven supported settings plus unrelated data that must never be touched.</summary>
    public static string Prefs(string homepage = "https://home.test/", int startup = 4, bool showHome = true, int visibility = 1) =>
        $$$"""{"bookmark_bar":{"show_on_all_tabs":false,"visibility_state":{{{visibility}}}},"browser":{"show_home_button":{{{(showHome ? "true" : "false")}}},"other":"keep"},"homepage_is_newtabpage":false,"homepage":"{{{homepage}}}","session":{"restore_on_startup":{{{startup}}},"startup_urls":["https://s.test/"]},"unrelated":{"x":1}}""";

    /// <summary>Creates an installation folder with one profile holding the given files.</summary>
    public (BraveAppInfo App, BraveProfileInfo Profile) Profile(string installation, string directory, string bookmarks, string? preferences = null)
    {
        var data = Path.Combine(Root, installation);
        var path = Path.Combine(data, directory);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "Bookmarks"), bookmarks);
        if (preferences is not null) File.WriteAllText(Path.Combine(path, "Preferences"), preferences);
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(Path.Combine(path, "Bookmarks"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            if (preferences is not null) File.SetUnixFileMode(Path.Combine(path, "Preferences"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        return (new BraveAppInfo(BraveAppChannel.Stable, "1", Path.Combine(Root, "brave-" + installation), data), new BraveProfileInfo(directory, path, Path.Combine(path, "Bookmarks")));
    }

    /// <summary>Backs the profile up into a <c>.bravebackup</c> file (encrypted when a password is given).</summary>
    public async Task<string> Archive(string name, (BraveAppInfo App, BraveProfileInfo Profile) profile, string[] categories, string? password = null)
    {
        var path = Path.Combine(Root, "out", name + ".bravebackup");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await BraveArchiveBackup.CreateAsync([new BraveBackupSelection(profile.App, [profile.Profile])], categories, path, password, "fast",
            [profile.App.UserDataDirectory], "fixture", _ => Task.FromResult(false), null, default);
        return path;
    }

    /// <summary>Writes a folder holding the portable bookmarks export (<c>Bookmarks.json</c>) of the given Chromium bookmarks.</summary>
    public string ExportFolder(string name, string chromiumBookmarks)
    {
        var folder = Path.Combine(Root, "exports", name);
        Directory.CreateDirectory(folder);
        BraveBookmarksExporter.ExportToFile(BraveBookmarksExporter.ExportJson(chromiumBookmarks), Path.Combine(folder, "Bookmarks.json"));
        return folder;
    }

    public static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
}
