using BraveBackup.Backup.Compare;
using BraveBackup.Core.Archive;
using Xunit;

namespace BraveBackup.Backup.Tests.Compare;

public sealed class ArchiveSourceTests : IDisposable
{
    private readonly CompareFixture _fx = new();
    public void Dispose() => _fx.Dispose();

    private static CompareNode Component(CompareNode root, string id) => root.Children.Single().Children.Single(c => c.Key == id);

    [Fact]
    public async Task APlainBackupOpensAsAnInstallationWhoseProfileFacesTheInstalledOne()
    {
        var profile = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/")), CompareFixture.Prefs());
        var path = await _fx.Archive("plain", profile, ["bookmarks", "settings"]);
        var before = File.ReadAllBytes(path);
        using var backup = ArchiveSource.Open(path, null, _fx.Workspace);
        using var installed = InstalledBraveSource.ForInstallation(profile.App, _fx.Workspace);

        Assert.Equal(CompareNodeKind.Installation, backup.Root.Kind);
        var bookmarks = Component(backup.Root, "bookmarks");
        Assert.NotNull(bookmarks.Staged); Assert.IsType<ArchiveTarget>(bookmarks.WriteBack); Assert.False(((ArchiveTarget)bookmarks.WriteBack!).Encrypted);
        Assert.Equal(7, Component(backup.Root, "settings").Leaves!.Children.Count);
        var pair = NodeComparer.PairRoots(installed.Root, backup.Root).Single();
        Assert.Equal(CompareStatus.Same, pair.Children.Single().Status);              // the profile of the backup is the installed profile, byte for byte in what is compared
        Assert.Equal(before, File.ReadAllBytes(path));                                  // opening never changes the backup
    }

    [Fact]
    public async Task AnEncryptedBackupNeedsItsPasswordAndRefusesAWrongOneWithoutEchoingIt()
    {
        var profile = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/")));
        var path = await _fx.Archive("sealed", profile, ["bookmarks"], "correct horse");
        Assert.Contains("password", Assert.Throws<InvalidDataException>(() => ArchiveSource.Open(path, null, _fx.Workspace)).Message);
        var wrong = Assert.Throws<InvalidDataException>(() => ArchiveSource.Open(path, "wrong password", _fx.Workspace));
        Assert.DoesNotContain("wrong password", wrong.Message); Assert.DoesNotContain(path, wrong.Message);
        using var source = ArchiveSource.Open(path, "correct horse", _fx.Workspace);
        Assert.True(((ArchiveTarget)Component(source.Root, "bookmarks").WriteBack!).Encrypted);
    }

    [Fact]
    public async Task ACategoryTheBackupLacksIsOneSidedAndAFileThatIsNoBackupIsRefused()
    {
        var profile = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/")), CompareFixture.Prefs());
        var path = await _fx.Archive("bm-only", profile, ["bookmarks"]);
        using var backup = ArchiveSource.Open(path, null, _fx.Workspace);
        using var installed = InstalledBraveSource.ForInstallation(profile.App, _fx.Workspace);
        var rows = NodeComparer.PairRoots(installed.Root, backup.Root).Single().Children.Single().Children;
        Assert.Equal(CompareStatus.OnlyLeft, rows.Single(r => r.Left!.Key == "settings").Status);

        var junk = Path.Combine(_fx.Root, "junk.bravebackup"); File.WriteAllText(junk, "SECRET-CONTENT not a zip");
        var error = Assert.Throws<InvalidDataException>(() => ArchiveSource.Open(junk, null, _fx.Workspace));
        Assert.DoesNotContain("SECRET", error.Message);
    }
}
