using BraveBackup.Application.Export;
using BraveBackup.Backup.Discovery;
using BraveBackup.Platform.Processes;
using Xunit;

namespace BraveBackup.Application.Tests;

public sealed class GlobalExportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "GlobalExport_" + Guid.NewGuid().ToString("N"));
    private static string Sample => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Bookmarks.sample.json");
    private const string ExtId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    public void Dispose() => Directory.Delete(_root, true);

    private GlobalExportProfile Profile(string installation, string directory, bool bookmarks = true, bool extension = false)
    {
        var data = Path.Combine(_root, installation); var profile = Path.Combine(data, directory); Directory.CreateDirectory(profile);
        if (bookmarks) File.Copy(Sample, Path.Combine(profile, "Bookmarks"));
        if (extension)
        {
            Directory.CreateDirectory(Path.Combine(profile, "Extensions", ExtId, "1.0_0"));
            File.WriteAllText(Path.Combine(profile, "Extensions", ExtId, "1.0_0", "manifest.json"), """{"manifest_version":3,"name":"Tool","version":"1.0"}""");
        }
        return new(new(BraveAppChannel.Stable, "1", Path.Combine(_root, "brave"), data), new(directory + " name", profile, Path.Combine(profile, "Bookmarks")), installation);
    }

    [Fact]
    public void WritesOneFilePerProfileAndKindAcrossInstallationsAndNeverReplaces()
    {
        var profiles = new[] { Profile("Brave Stable", "Default", extension: true), Profile("Brave Beta", "Profile 1"), Profile("Brave Beta", "Profile 2", bookmarks: false) };
        var folder = Path.Combine(_root, "out");
        var lines = GlobalExport.Run(profiles, GlobalExportKinds.BookmarksHtml | GlobalExportKinds.BookmarksJson | GlobalExportKinds.ExtensionsList, folder);

        Assert.Equal(9, lines.Count);
        Assert.Equal(5, lines.Count(l => l.Outcome == GlobalExportOutcome.Saved));   // two profiles with bookmarks x two formats, plus one extensions list
        Assert.Contains(lines, l => l.Profile == "Profile 2 name" && l.Kind == GlobalExportKinds.BookmarksHtml && l.Detail == "The profile has no Bookmarks file.");
        Assert.Contains(lines, l => l.Kind == GlobalExportKinds.ExtensionsList && l.Outcome == GlobalExportOutcome.Skipped && l.Detail == "No installed extensions.");
        Assert.True(File.Exists(Path.Combine(folder, "Brave_Stable_Default_bookmarks.html")));
        Assert.True(File.Exists(Path.Combine(folder, "Brave_Beta_Profile_1_bookmarks.json")));
        Assert.True(File.Exists(Path.Combine(folder, "Brave_Stable_Default_extensions.txt")));

        var again = GlobalExport.Run(profiles, GlobalExportKinds.BookmarksHtml, folder);                       // second run: everything exists
        Assert.All(again.Where(l => l.Profile != "Profile 2 name"), l => Assert.Equal(GlobalExportOutcome.Skipped, l.Outcome));
    }

    [Fact]
    public void ABrowserDataFolderIsRefusedBeforeAnythingIsWritten()
    {
        var profile = Profile("Brave Stable", "Default");
        var inside = Path.Combine(profile.Installation.UserDataDirectory, "exports");
        Assert.Throws<InvalidOperationException>(() => GlobalExport.Run([profile], GlobalExportKinds.BookmarksHtml, inside));
        Assert.False(Directory.Exists(inside));
        Assert.Throws<InvalidDataException>(() => GlobalExport.Run([profile], GlobalExportKinds.None, Path.Combine(_root, "out")));
    }

    [Fact]
    public void ARunningBrowserFailsOnlyTheTabManagerPlusItem()
    {
        var profiles = new[] { Profile("Brave Stable", "Default") };
        var lines = GlobalExport.Run(profiles, GlobalExportKinds.BookmarksJson | GlobalExportKinds.TabManagerPlus, Path.Combine(_root, "out"), () => ProcessPresence.Running);
        Assert.Equal(GlobalExportOutcome.Saved, lines.Single(l => l.Kind == GlobalExportKinds.BookmarksJson).Outcome);
        Assert.Equal(GlobalExportOutcome.Failed, lines.Single(l => l.Kind == GlobalExportKinds.TabManagerPlus).Outcome);
    }
}
