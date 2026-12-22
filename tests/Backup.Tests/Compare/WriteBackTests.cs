using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Compare;
using BraveBackup.Core.Archive;
using Xunit;

namespace BraveBackup.Backup.Tests.Compare;

/// <summary>Writing a new version into a backup or an export folder: a new file, checked, the old one kept as <c>.previous</c>, nothing written when the file changed.</summary>
public sealed class WriteBackTests : IDisposable
{
    private readonly CompareFixture _fx = new();
    public void Dispose() => _fx.Dispose();

    private static CompareNode Bookmarks(CompareNode root) => (root.Kind == CompareNodeKind.Component ? [root] : root.Children.SelectMany(c => c.Kind == CompareNodeKind.Profile ? c.Children : [c])).Single(c => c.Key == "bookmarks");

    private static byte[] AddOne(CompareNode target, string title = "Added", string url = "https://added.test/") =>
        BookmarksCopyPlan.ForTarget(target).Apply([new BookmarkStep.Add([new BookmarkEntry("bookmark_bar", [], title, url)])], DateTimeOffset.UtcNow);

    private static string[] Temporaries(string folder) => Directory.GetFiles(folder, ".bravebackup-*.tmp");

    [Theory]
    [InlineData(null)]
    [InlineData("pass phrase")]
    public async Task ABackupGetsTheNewBookmarksKeepsItsOtherContentAndTheOldFileAsPrevious(string? password)
    {
        var profile = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/")), CompareFixture.Prefs());
        var path = await _fx.Archive("b", profile, ["bookmarks", "settings"], password);
        var original = File.ReadAllBytes(path);
        string settingsBefore;
        using (var before = ArchiveSource.Open(path, password, _fx.Workspace)) settingsBefore = before.Root.Children.Single().Children.Single(c => c.Key == "settings").Digest!;

        using (var backup = ArchiveSource.Open(path, password, _fx.Workspace))
        {
            var node = Bookmarks(backup.Root);
            var plan = BookmarksCopyPlan.ForTarget(node);
            Assert.True(plan.CanWrite); Assert.False(plan.IsLive);
            plan.WriteBack(AddOne(node), password);
        }

        Assert.Equal(original, File.ReadAllBytes(path + ".previous"));                                  // the old version is kept as it was
        using var file = File.OpenRead(path);
        Assert.Equal(password is not null, ArchiveEncryption.IsEncrypted(file));                          // same envelope
        Assert.Empty(Temporaries(Path.GetDirectoryName(path)!));
        using var reopened = ArchiveSource.Open(path, password, _fx.Workspace);                           // Open validates the whole archive again
        Assert.Contains("https://added.test/", File.ReadAllText(Bookmarks(reopened.Root).Staged!.Path));
        Assert.Contains("https://a.test/", File.ReadAllText(Bookmarks(reopened.Root).Staged!.Path));
        Assert.Equal(settingsBefore, reopened.Root.Children.Single().Children.Single(c => c.Key == "settings").Digest);   // other categories are carried over unchanged
    }

    [Fact]
    public async Task ABackupThatChangedSinceItWasComparedIsNotWrittenAndNothingIsLeftBehind()
    {
        var profile = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/")));
        var path = await _fx.Archive("c", profile, ["bookmarks"]);
        using var first = ArchiveSource.Open(path, null, _fx.Workspace);
        using var second = ArchiveSource.Open(path, null, _fx.Workspace);
        BookmarksCopyPlan.ForTarget(Bookmarks(first.Root)).WriteBack(AddOne(Bookmarks(first.Root), "First", "https://first.test/"), null);   // someone else writes first
        var afterFirst = File.ReadAllBytes(path);

        var error = Assert.Throws<InvalidOperationException>(() => BookmarksCopyPlan.ForTarget(Bookmarks(second.Root)).WriteBack(AddOne(Bookmarks(second.Root), "Second", "https://second.test/"), null));
        Assert.Equal("Changed since compared", error.Message);
        Assert.Equal(afterFirst, File.ReadAllBytes(path));
        Assert.Empty(Temporaries(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public async Task AWrongOrMissingPasswordWritesNothingAndTheMessageHasNoContent()
    {
        var profile = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/")));
        var path = await _fx.Archive("d", profile, ["bookmarks"], "right");
        var original = File.ReadAllBytes(path);
        using var backup = ArchiveSource.Open(path, "right", _fx.Workspace);
        var node = Bookmarks(backup.Root);
        var merged = AddOne(node);
        Assert.Contains("password", Assert.Throws<InvalidDataException>(() => BookmarksCopyPlan.ForTarget(node).WriteBack(merged, null)).Message);
        var wrong = Assert.Throws<InvalidDataException>(() => BookmarksCopyPlan.ForTarget(node).WriteBack(merged, "wrong"));
        Assert.DoesNotContain("wrong", wrong.Message); Assert.DoesNotContain(path, wrong.Message);
        Assert.Equal(original, File.ReadAllBytes(path)); Assert.False(File.Exists(path + ".previous")); Assert.Empty(Temporaries(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public async Task ContentThatDoesNotFitTheBackupsLayoutOrIsNotBookmarksIsRefused()
    {
        var profile = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/")));
        var path = await _fx.Archive("e", profile, ["bookmarks"]);
        var original = File.ReadAllBytes(path);
        using var backup = ArchiveSource.Open(path, null, _fx.Workspace);
        var target = (ArchiveTarget)Bookmarks(backup.Root).WriteBack!;
        Assert.Throws<InvalidDataException>(() => ArchiveWriteBack.Replace(target, new Dictionary<string, byte[]> { ["native-source"] = "{}"u8.ToArray() }, null));                       // a role is missing
        Assert.Throws<InvalidDataException>(() => BookmarksCopyPlan.ForTarget(Bookmarks(backup.Root)).WriteBack("not json"u8.ToArray(), null));   // not a Bookmarks file
        Assert.Equal(original, File.ReadAllBytes(path)); Assert.Empty(Temporaries(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void AnExportFolderGetsANewBookmarksExportAndKeepsTheOldOneAndOtherFiles()
    {
        var folder = _fx.ExportFolder("mine", CompareFixture.Marks(("Home", "https://a.test/")));
        var other = Path.Combine(folder, "Extensions.txt"); File.WriteAllText(other, "keep me");
        var original = File.ReadAllBytes(Path.Combine(folder, "Bookmarks.json"));
        using var source = ExportFolderSource.Open(folder, _fx.Workspace);
        var node = Bookmarks(source.Root);
        Assert.IsType<ExportTarget>(node.WriteBack); Assert.True(source.CanWrite);

        BookmarksCopyPlan.ForTarget(node).WriteBack(AddOne(node), null);

        Assert.Equal(original, File.ReadAllBytes(Path.Combine(folder, "Bookmarks.json.previous")));
        Assert.Equal("keep me", File.ReadAllText(other));
        using var reopened = ExportFolderSource.Open(folder, _fx.Workspace);
        Assert.Contains("https://added.test/", File.ReadAllText(Bookmarks(reopened.Root).Staged!.Path));
        Assert.Contains("https://a.test/", File.ReadAllText(Bookmarks(reopened.Root).Staged!.Path));
        Assert.Empty(Temporaries(folder));
    }

    [Fact]
    public void AnExportThatChangedSinceItWasComparedIsNotWritten()
    {
        var folder = _fx.ExportFolder("mine", CompareFixture.Marks(("Home", "https://a.test/")));
        using var source = ExportFolderSource.Open(folder, _fx.Workspace);
        var node = Bookmarks(source.Root);
        var merged = AddOne(node);
        File.AppendAllText(Path.Combine(folder, "Bookmarks.json"), " ");                       // changed meanwhile
        var changed = File.ReadAllBytes(Path.Combine(folder, "Bookmarks.json"));
        Assert.Equal("Changed since compared", Assert.Throws<InvalidOperationException>(() => BookmarksCopyPlan.ForTarget(node).WriteBack(merged, null)).Message);
        Assert.Equal(changed, File.ReadAllBytes(Path.Combine(folder, "Bookmarks.json"))); Assert.False(File.Exists(Path.Combine(folder, "Bookmarks.json.previous")));
    }

    [Fact]
    public void AFolderWithoutABookmarksExportIsRefusedAndALiveProfileIsNotAWriteBackTarget()
    {
        var empty = Path.Combine(_fx.Root, "empty"); Directory.CreateDirectory(empty);
        Assert.Throws<InvalidDataException>(() => ExportFolderSource.Open(empty, _fx.Workspace));
        var (app, profile) = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/")));
        using var installed = InstalledBraveSource.ForProfile(app, profile, _fx.Workspace);
        var node = Bookmarks(installed.Root);
        Assert.Null(node.WriteBack);
        Assert.Throws<InvalidOperationException>(() => BookmarksCopyPlan.ForTarget(node).WriteBack(AddOne(node), null));
    }
}
