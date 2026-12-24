using System.Text.Json;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Categories.Settings;
using BraveBackup.Backup.Compare;
using BraveBackup.Core.Portable;
using Xunit;

namespace BraveBackup.Backup.Tests.Compare;

/// <summary>What Apply would write: bookmarks and settings built from the working copies, refusing a live file that changed since it was compared.</summary>
public sealed class CopyPlanTests : IDisposable
{
    private readonly CompareFixture _fx = new();
    public void Dispose() => _fx.Dispose();

    private static CompareNode Component(CompareNode root, string id) => root.Children.Single(c => c.Key == id);

    [Fact]
    public void BookmarksAreAddedWithoutDuplicatesAndMovedItemsAreRemovedOnlyWhenListed()
    {
        var (app, profile) = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/"), ("Gone", "https://gone.test/")));
        using var source = InstalledBraveSource.ForProfile(app, profile, _fx.Workspace);
        var plan = BookmarksCopyPlan.ForTarget(Component(source.Root, "bookmarks"));
        Assert.True(plan.IsLive); Assert.True(plan.CanWrite);

        var added = Apply(plan, Add("New", "https://new.test/"), Add("Home again", "https://a.test/"));
        var text = System.Text.Encoding.UTF8.GetString(added);
        Assert.Contains("https://new.test/", text); Assert.Contains("https://gone.test/", text); Assert.Equal(1, text.Split("https://a.test/").Length - 1);   // the existing address is not added twice
        Assert.Equal("nothing", Assert.Throws<InvalidDataException>(() => Apply(plan, Add("Home", "https://a.test/"))).Message);

        var removed = System.Text.Encoding.UTF8.GetString(Apply(plan, new BookmarkStep.Remove([new BookmarkRemoval("bookmark_bar", [], "Gone", "https://gone.test/")])));
        Assert.DoesNotContain("gone.test", removed); Assert.Contains("https://a.test/", removed);
        Assert.Equal("nothing", Assert.Throws<InvalidDataException>(() => Apply(plan, new BookmarkStep.Remove([new BookmarkRemoval("bookmark_bar", [], "Nope", "https://nope.test/")]))).Message);
    }

    private static BookmarkStep Add(string title, string url) => new BookmarkStep.Add([new BookmarkEntry("bookmark_bar", [], title, url)]);
    private static byte[] Apply(BookmarksCopyPlan plan, params BookmarkStep[] steps) => plan.Apply(steps, DateTimeOffset.UtcNow);

    [Fact]
    public void StepsRunInOrderAndAMoveKeepsTheNodeAndWhatIsInside()
    {
        var (app, profile) = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/")).Replace("\"name\":\"Home\"", "\"guid\":\"kept\",\"name\":\"Home\""));
        using var source = InstalledBraveSource.ForProfile(app, profile, _fx.Workspace);
        var plan = BookmarksCopyPlan.ForTarget(Component(source.Root, "bookmarks"));

        var bytes = Apply(plan,
            new BookmarkStep.Add([new BookmarkEntry("other", ["Box"], "", "")]),                                             // an empty folder
            new BookmarkStep.Move([new BookmarkRemoval("bookmark_bar", [], "Home", "https://a.test/")], "other", ["Box"]),
            new BookmarkStep.Move([new BookmarkRemoval("other", [], "Box", null)], "bookmark_bar", ["Shelf"]),
            new BookmarkStep.Move([new BookmarkRemoval("bookmark_bar", [], "Shelf", null)], "bookmark_bar", ["Shelf", "Box"]));   // into itself: stays

        var file = BraveBookmarksParser.Parse(System.Text.Encoding.UTF8.GetString(bytes));
        var entry = Assert.Single(BraveBookmarksCompare.Flatten(file));
        Assert.Equal("bookmark_bar/Shelf/Box/Home", string.Join("/", entry.Folders.Prepend(entry.Root).Append(entry.Title)));
        Assert.Contains("\"kept\"", System.Text.Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void ALiveBookmarksFileThatChangedSinceItWasComparedIsRefusedBeforeAnythingIsBuilt()
    {
        var (app, profile) = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/")));
        using var source = InstalledBraveSource.ForProfile(app, profile, _fx.Workspace);
        var plan = BookmarksCopyPlan.ForTarget(Component(source.Root, "bookmarks"));
        File.WriteAllText(profile.BookmarksPath, CompareFixture.Marks(("Home", "https://a.test/"), ("Meanwhile", "https://m.test/")));
        var changed = File.ReadAllBytes(profile.BookmarksPath);
        Assert.Equal("Changed since compared", Assert.Throws<InvalidOperationException>(() => Apply(plan, Add("New", "https://new.test/"))).Message);
        Assert.Equal(changed, File.ReadAllBytes(profile.BookmarksPath));
    }

    private (CompareNode From, CompareNode To, string ToDirectory) TwoProfiles(string fromPrefs, string toPrefs)
    {
        var a = _fx.Profile("A", "Default", CompareFixture.Marks(("x", "https://x.test/")), fromPrefs);
        var b = _fx.Profile("B", "Default", CompareFixture.Marks(("x", "https://x.test/")), toPrefs);
        var from = Component(InstalledBraveSource.ForProfile(a.App, a.Profile, _fx.Workspace).Root, "settings");
        var to = Component(InstalledBraveSource.ForProfile(b.App, b.Profile, _fx.Workspace).Root, "settings");
        return (from, to, b.Profile.ProfileDirectory);
    }

    private static PortableSettings Parse(byte[] payload) => BraveSettingsBackup.ParsePayload(payload, CancellationToken.None);

    [Fact]
    public void SettingsIntoAnInstalledProfileKeepTheTargetsOwnValuesAndTakeOnlyTheChosenOnesThatDiffer()
    {
        var (from, to, _) = TwoProfiles(CompareFixture.Prefs("https://new-home.test/", startup: 1, showHome: false), CompareFixture.Prefs());
        Assert.True(SettingsCopyPlan.IsLive(to) && SettingsCopyPlan.CanWrite(to));
        var payload = Parse(SettingsCopyPlan.Build(from, to, ["homepage", "session.restore_on_startup", "bookmark_bar.visibility_state"]));   // the last one is the same on both sides
        Assert.Equal(7, payload.Values.Count); Assert.Empty(payload.AbsentKeys);                                              // the target's own seven settings
        Assert.Equal("https://new-home.test/", payload.Values["homepage"].GetString()); Assert.Equal(1, payload.Values["session.restore_on_startup"].GetInt32());
        Assert.True(payload.Values["browser.show_home_button"].GetBoolean());                                                  // not chosen: the target's value stays (the source's was false)
        Assert.Equal("nothing", Assert.Throws<InvalidDataException>(() => SettingsCopyPlan.Build(from, to, ["bookmark_bar.visibility_state", "homepage_is_newtabpage"])).Message);
    }

    [Fact]
    public void ASettingTheSourceDoesNotHaveIsRemovedFromTheTarget()
    {
        var withoutHomepage = CompareFixture.Prefs().Replace("\"homepage\":\"https://home.test/\",", "");
        var (from, to, _) = TwoProfiles(withoutHomepage, CompareFixture.Prefs());
        var payload = Parse(SettingsCopyPlan.Build(from, to, ["homepage"]));
        Assert.Equal(6, payload.Values.Count); Assert.False(payload.Values.ContainsKey("homepage")); Assert.Equal<string>(["homepage"], payload.AbsentKeys);
    }

    [Fact]
    public void TheTargetsSettingsChangedSinceTheyWereComparedAreRefused()
    {
        var (_, to, directory) = TwoProfiles(CompareFixture.Prefs(), CompareFixture.Prefs());
        SettingsCopyPlan.EnsureTargetUnchanged(to);                                                // unchanged: fine
        File.WriteAllText(Path.Combine(directory, "Preferences"), CompareFixture.Prefs("https://changed-meanwhile.test/"));
        Assert.Equal("Changed since compared", Assert.Throws<InvalidOperationException>(() => SettingsCopyPlan.EnsureTargetUnchanged(to)).Message);
    }

    [Fact]
    public void TheWrittenImageChangesOnlyTheChosenKeysAndLeavesEveryOtherPreferenceAsItWas()
    {
        var (from, to, directory) = TwoProfiles(CompareFixture.Prefs("https://new-home.test/"), CompareFixture.Prefs());
        var payload = SettingsCopyPlan.Build(from, to, ["homepage"]);
        using var image = BraveSettingsRestore.BuildReviewedImage(payload, directory);
        using var written = JsonDocument.Parse(image.Content.Bytes.ToArray());
        Assert.Equal("https://new-home.test/", written.RootElement.GetProperty("homepage").GetString());
        Assert.Equal(1, written.RootElement.GetProperty("unrelated").GetProperty("x").GetInt32());
        Assert.Equal("keep", written.RootElement.GetProperty("browser").GetProperty("other").GetString());
        Assert.Equal(4, written.RootElement.GetProperty("session").GetProperty("restore_on_startup").GetInt32());           // not chosen: untouched
    }

    [Fact]
    public void AKeyThatLivesInSecurePreferencesOrConflictsWithAnExistingValueIsRefusedNotWritten()
    {
        var (from, to, directory) = TwoProfiles(CompareFixture.Prefs("https://new-home.test/", visibility: 2), CompareFixture.Prefs());
        File.WriteAllText(Path.Combine(directory, "Secure Preferences"), """{"homepage":"https://protected.test/"}""");
        var payload = SettingsCopyPlan.Build(from, to, ["homepage"]);
        Assert.Throws<BackupOperationException>(() => BraveSettingsRestore.BuildReviewedImage(payload, directory));
        File.Delete(Path.Combine(directory, "Secure Preferences"));
        File.WriteAllText(Path.Combine(directory, "Preferences"), """{"homepage":"https://old.test/","bookmark_bar":5}""");
        var conflicting = SettingsCopyPlan.Build(from, to, ["bookmark_bar.visibility_state", "homepage"]);                // the destination now holds a non-dictionary where bookmark_bar must be one
        Assert.Throws<BackupOperationException>(() => BraveSettingsRestore.BuildReviewedImage(conflicting, directory));
    }

    [Fact]
    public void RemovingTheLastStoredSettingIsAllowedAndKeepsEverythingElse()
    {
        var (from, to, directory) = TwoProfiles("{}", """{"homepage":"https://old.test/","unrelated":{"x":1}}""");
        var payload = SettingsCopyPlan.Build(from, to, ["homepage"]);
        Assert.Empty(Parse(payload).Values);
        using var image = BraveSettingsRestore.BuildReviewedImage(payload, directory);
        using var written = JsonDocument.Parse(image.Content.Bytes.ToArray());
        Assert.False(written.RootElement.TryGetProperty("homepage", out _)); Assert.Equal(1, written.RootElement.GetProperty("unrelated").GetProperty("x").GetInt32());
    }

    [Fact]
    public async Task SettingsIntoABackupCarryTheWholeSettingsOfThatProfileWithTheChosenKeysChanged()
    {
        var a = _fx.Profile("A", "Default", CompareFixture.Marks(("x", "https://x.test/")), CompareFixture.Prefs("https://new-home.test/"));
        var b = _fx.Profile("B", "Default", CompareFixture.Marks(("x", "https://x.test/")), CompareFixture.Prefs());
        var path = await _fx.Archive("s", b, ["bookmarks", "settings"]);
        var from = Component(InstalledBraveSource.ForProfile(a.App, a.Profile, _fx.Workspace).Root, "settings");
        using var backup = ArchiveSource.Open(path, null, _fx.Workspace);
        var to = Component(backup.Root.Children.Single(), "settings");
        Assert.True(SettingsCopyPlan.CanWrite(to)); Assert.False(SettingsCopyPlan.IsLive(to));

        var payload = SettingsCopyPlan.Build(from, to, ["homepage"]);
        Assert.Equal(7, Parse(payload).Values.Count);                                              // the profile's own seven settings, one of them changed
        SettingsCopyPlan.WriteBack(to, payload, null);

        using var reopened = ArchiveSource.Open(path, null, _fx.Workspace);
        Assert.Equal("https://new-home.test/", Component(reopened.Root.Children.Single(), "settings").Leaves!.Children.Single(c => c.Key == "homepage").Summary);
        Assert.True(File.Exists(path + ".previous"));
        Assert.Throws<InvalidOperationException>(() => SettingsCopyPlan.WriteBack(from, payload, null));   // an installed profile is not written this way
    }

    [Fact]
    public void SyncCopiesMissingBookmarksBothWaysAndLeavesConflictsAndMergeSettlesThem()
    {
        var (a, pa) = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/"), ("OnlyA", "https://only-a.test/"), ("Same url", "https://c.test/")));
        var (b, pb) = _fx.Profile("Nightly", "Default", CompareFixture.Marks(("Home", "https://a.test/"), ("OnlyB", "https://only-b.test/"), ("Other title", "https://c.test/")));
        using var left = InstalledBraveSource.ForProfile(a, pa, _fx.Workspace); using var right = InstalledBraveSource.ForProfile(b, pb, _fx.Workspace);
        static string[] Titles(byte[] bytes) => BraveBookmarksCompare.Flatten(BraveBookmarksParser.Parse(System.Text.Encoding.UTF8.GetString(bytes))).Select(e => e.Url + "=" + e.Title).Order().ToArray();

        var both = BookmarksSyncPlan.Build(Component(left.Root, "bookmarks"), Component(right.Root, "bookmarks"), SyncDirection.Both);
        Assert.Equal("only-a.test", new Uri(Assert.Single(both.AddToRight).Url).Host); Assert.Equal("only-b.test", new Uri(Assert.Single(both.AddToLeft).Url).Host);
        Assert.Equal(("Same url", "Other title"), (both.Conflicts[0].Left.Title, both.Conflicts[0].Right.Title));
        Assert.Contains("https://only-a.test/=OnlyA", Titles(both.MergedRight()!)); Assert.Contains("https://c.test/=Other title", Titles(both.MergedRight()!));   // the conflict stays as it is
        Assert.Contains("https://only-b.test/=OnlyB", Titles(both.MergedLeft()!)); Assert.Contains("https://c.test/=Same url", Titles(both.MergedLeft()!));

        var oneWay = BookmarksSyncPlan.Build(Component(left.Root, "bookmarks"), Component(right.Root, "bookmarks"), SyncDirection.LeftToRight);
        Assert.Null(oneWay.MergedLeft()); Assert.Empty(oneWay.AddToLeft); Assert.NotNull(oneWay.MergedRight());

        Assert.Contains("https://c.test/=Same url", Titles(both.MergedRight((_, _) => ConflictChoice.KeepLeft)!));
        Assert.Contains("https://c.test/=Same url", Titles(both.MergedLeft((_, _) => ConflictChoice.KeepLeft)!));          // KeepLeft keeps the left title on the left side too
        Assert.Contains("https://c.test/=Other title", Titles(both.MergedLeft((_, _) => ConflictChoice.KeepRight)!));
        var kept = Titles(both.MergedRight((_, _) => ConflictChoice.KeepBoth)!);
        Assert.Contains("https://c.test/=Same url", kept); Assert.Contains("https://c.test/=Other title", kept);
    }

    [Fact]
    public void SettingsSyncLeavesDifferentValuesAndMergeTakesTheChosenSide()
    {
        var (left, right, _) = TwoProfiles(CompareFixture.Prefs("https://left.test/"), CompareFixture.Prefs("https://right.test/"));
        var sync = SettingsSyncPlan.Build(left, right, SyncDirection.Both);
        Assert.Equal(["homepage"], sync.Conflicts); Assert.Empty(sync.AddToLeft); Assert.Empty(sync.AddToRight);
        Assert.Null(sync.MergedRight()); Assert.Null(sync.MergedLeft());                                                       // a conflict is left as it is

        Assert.Equal("https://left.test/", Parse(sync.MergedRight(_ => ConflictChoice.KeepLeft)!).Values["homepage"].GetString());
        Assert.Equal("https://right.test/", Parse(sync.MergedLeft(_ => ConflictChoice.KeepRight)!).Values["homepage"].GetString());
        Assert.Null(sync.MergedRight(_ => ConflictChoice.KeepRight));                                                          // the right side already has its own value
        Assert.Null(SettingsSyncPlan.Build(left, right, SyncDirection.RightToLeft).MergedRight(_ => ConflictChoice.KeepLeft));  // that side is not written
    }
}
