using BraveBackup.Backup.Compare;
using BraveBackup.Platform.Processes;
using BraveBackup.TestSupport;
using Xunit;

namespace BraveBackup.Backup.Tests.Compare;

public sealed class InstalledBraveSourceTests : IDisposable
{
    private readonly CompareFixture _fx = new();
    public void Dispose() => _fx.Dispose();

    private static CompareNode Component(CompareNode profile, string id) => profile.Children.Single(c => c.Key == id);

    [Fact]
    public void AProfileShowsItsBookmarksAndSettingsAsWorkingCopiesAndTheLiveFilesStayUntouched()
    {
        var (app, profile) = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/")), CompareFixture.Prefs());
        var before = (File.ReadAllBytes(profile.BookmarksPath), File.ReadAllBytes(Path.Combine(profile.ProfileDirectory, "Preferences")));
        using var source = InstalledBraveSource.ForProfile(app, profile, _fx.Workspace);

        var bookmarks = Component(source.Root, "bookmarks");
        Assert.StartsWith(_fx.Workspace.Root, bookmarks.Staged!.Path); Assert.Equal(profile.BookmarksPath, bookmarks.LivePath);
        Assert.NotEqual(profile.BookmarksPath, bookmarks.Staged.Path);
        var settings = Component(source.Root, "settings");
        Assert.Equal(7, settings.Leaves!.Children.Count); Assert.Equal("https://home.test/", settings.Leaves.Children.Single(c => c.Key == "homepage").Summary);
        Assert.Equal(Path.Combine(profile.ProfileDirectory, "Preferences"), settings.LivePath);
        Assert.Equal(ComponentLeaves.Digest(settings.Leaves), settings.Digest);
        Assert.Equal(before.Item1, File.ReadAllBytes(profile.BookmarksPath));
        Assert.Equal(before.Item2, File.ReadAllBytes(Path.Combine(profile.ProfileDirectory, "Preferences")));
    }

    [Fact]
    public void AProfileWithoutAFileHasNoSuchComponentAndTwoSourcesShowItAsOneSided()
    {
        var left = _fx.Profile("A", "Default", CompareFixture.Marks(("Home", "https://a.test/")), CompareFixture.Prefs());
        var right = _fx.Profile("B", "Default", CompareFixture.Marks(("Home", "https://a.test/")));
        using var a = InstalledBraveSource.ForProfile(left.App, left.Profile, _fx.Workspace);
        using var b = InstalledBraveSource.ForProfile(right.App, right.Profile, _fx.Workspace);
        Assert.DoesNotContain(b.Root.Children, c => c.Key == "settings");
        var pair = NodeComparer.Pair(a.Root, b.Root);
        Assert.True(a.Root.Children.Single(c => c.Key == "bookmarks").Digest is not null, "left " + string.Join(",", a.Root.Children.Select(c => c.Key + ":" + c.Summary)));
        Assert.True(b.Root.Children.Single(c => c.Key == "bookmarks").Digest is not null, "right " + string.Join(",", b.Root.Children.Select(c => c.Key + ":" + c.Summary)));
        Assert.Equal(CompareStatus.OnlyLeft, pair.Children.Single(c => c.Left?.Key == "settings").Status);
        Assert.Equal(CompareStatus.Same, pair.Children.Single(c => c.Left?.Key == "bookmarks").Status);
    }

    [Fact]
    public void ProfilesAreFoundFromTheirFoldersAndEachGetsItsOwnComponents()
    {
        var one = _fx.Profile("Stable", "Default", CompareFixture.Marks(("A", "https://a.test/")));
        _fx.Profile("Stable", "Profile 1", CompareFixture.Marks(("B", "https://b.test/")));
        using var source = InstalledBraveSource.ForInstallation(one.App, _fx.Workspace);
        Assert.Equal(CompareNodeKind.Installation, source.Root.Kind);
        Assert.Equal(2, source.Root.Children.Count);
        Assert.All(source.Root.Children, p => Assert.NotNull(Component(p, "bookmarks").Staged));
    }

    [Fact]
    public void SessionsAreReadWhileBraveRunsButTabManagerPlusNeedsBraveClosed()
    {
        var (app, profile) = _fx.Profile("Stable", "Default", CompareFixture.Marks(("A", "https://a.test/")));
        SyntheticFixtures.PrepareTabManagerPlusProfile(profile.ProfileDirectory);
        using var running = InstalledBraveSource.ForProfile(app, profile, _fx.Workspace, () => ProcessPresence.Running);
        Assert.NotNull(Component(running.Root, "sessions").Leaves); Assert.Contains("window", Component(running.Root, "sessions").Summary);
        Assert.Null(Component(running.Root, "tabmanagerplus").Leaves); Assert.Equal("close Brave to read", Component(running.Root, "tabmanagerplus").Summary);
        Assert.Null(Component(running.Root, "tabmanagerplus").Digest);

        using var stopped = InstalledBraveSource.ForProfile(app, profile, _fx.Workspace, () => ProcessPresence.Stopped);
        Assert.NotNull(Component(stopped.Root, "tabmanagerplus").Leaves);
        Assert.Equal(CompareStatus.Unknown, NodeComparer.Pair(Component(running.Root, "tabmanagerplus"), Component(running.Root, "tabmanagerplus")).Status); // not read on either side: not comparable
    }

    [Fact]
    public void AnUnreadableSettingsFileIsReportedWithoutItsContent()
    {
        var (app, profile) = _fx.Profile("Stable", "Default", CompareFixture.Marks(("A", "https://a.test/")), "{ not json at all SECRET-CONTENT");
        using var source = InstalledBraveSource.ForProfile(app, profile, _fx.Workspace);
        var settings = Component(source.Root, "settings");
        Assert.Equal("unreadable", settings.Summary); Assert.Null(settings.Leaves); Assert.Null(settings.Staged);
    }
}
