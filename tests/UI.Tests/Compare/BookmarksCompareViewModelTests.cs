using BraveBackup.Application.Restore;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Compare;
using BraveBackup.Backup.Tests.Compare;
using BraveBackup.Platform.Processes;
using BraveBackup.UI.ViewModels;
using Xunit;
using static BraveBackup.UI.Tests.Compare.CompareTestSupport;

namespace BraveBackup.UI.Tests.Compare;

public sealed class BookmarksCompareViewModelTests : IDisposable
{
    private const string OnlyA = "https://oa.test/";
    private readonly CompareFixture _fx = new();
    private CompareWindowViewModel? _window;
    private ProcessPresence _presence = ProcessPresence.Stopped;

    public BookmarksCompareViewModelTests() => NoSamples();
    public void Dispose() { _window?.Dispose(); _fx.Dispose(); }

    private string LiveBookmarks(string installation) => Path.Combine(_fx.Root, installation, "Default", "Bookmarks");
    private static string[] Urls(byte[] bookmarks) => BraveBookmarksCompare.Flatten(BraveBookmarksParser.Parse(System.Text.Encoding.UTF8.GetString(bookmarks))).Select(e => e.Url).ToArray();

    /// <summary>The left side is the installation "Stable" (Home, Only A); the right side is chosen by <paramref name="right"/> (default: installation "Beta" with Home only).</summary>
    private async Task<BookmarksCompareViewModel> Open(Action<CompareWindowViewModel>? right = null)
    {
        var a = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/"), ("Only A", OnlyA)), CompareFixture.Prefs());
        var window = new CompareWindowViewModel([a.App]); _window = window;
        window.LeftChoice = window.RootChoices[0];
        if (right is null)
        {
            var b = _fx.Profile("Beta", "Default", CompareFixture.Marks(("Home", "https://a.test/")), CompareFixture.Prefs());
            window.RootChoices.Add(new CompareRootChoice("Beta", ws => InstalledBraveSource.ForInstallation(b.App, ws)));
            window.RightChoice = window.RootChoices[^1];
        }
        else right(window);
        await Loaded(window);
        var (l, r, lt, rt) = OpenComponent(window, "bookmarks");
        return new BookmarksCompareViewModel(l, r, lt, rt, Path.Combine(_fx.Root, "safety")) { Post = a => a(), ObserveBrowserState = () => _presence };
    }

    private async Task<string> BackupOfBeta(string? password = null)
    {
        var b = _fx.Profile("BetaSource", "Default", CompareFixture.Marks(("Home", "https://a.test/")), CompareFixture.Prefs());
        return await _fx.Archive("beta", b, ["bookmarks", "settings"], password);
    }

    // Copies "Only A" from the left into the right side's Bookmarks bar by drag and drop (the same call the window makes).
    private static void DropOnlyA(BookmarksCompareViewModel vm, bool move = false)
    {
        var item = Row(vm.LeftRoots, "Only A"); vm.SetMarked(true, [item]);
        vm.Drop(true, move, Row(vm.RightRoots, "bookmark_bar"));
    }

    private string[] UrlsIn(string archive, string? password)
    {
        if (archive.EndsWith(".previous")) { var copy = Path.Combine(_fx.Root, "previous.bravebackup"); File.Copy(archive, copy, true); archive = copy; }
        using var source = ArchiveSource.Open(archive, password, _fx.Workspace);
        return Urls(File.ReadAllBytes(Component(source.Root, "bookmarks").Staged!.Path));
    }

    [Fact]
    public async Task TheTreesShowWhatIsOnlyOnOneSide()
    {
        var vm = await Open();
        Assert.Equal(CompareStatus.OnlyLeft, Row(vm.LeftRoots, "Only A").Status);
        Assert.Contains("2 bookmarks", vm.Status); Assert.Contains("1 only left", vm.Status);
        Assert.Equal("Nothing pending. Click folders or bookmarks (Ctrl+click for several), right-click and choose Copy or Move, then click the place on the other side.", vm.PendingText);
        Assert.False(vm.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task DroppingABookmarkIsPendingUntilApplyAndShowsInTheTargetTree()
    {
        var vm = await Open();
        DropOnlyA(vm);
        Assert.Equal(1, vm.PendingCount); Assert.Contains("1 change pending into the right profile", vm.PendingText);
        Assert.Contains("to be added", Row(vm.RightRoots, "Only A").Summary);
        Assert.True(vm.ApplyCommand.CanExecute(null));
        Assert.DoesNotContain(OnlyA, Urls(File.ReadAllBytes(LiveBookmarks("Beta"))));                    // nothing written yet
        vm.ClearPendingCommand.Execute(null);
        Assert.Equal(0, vm.PendingCount); Assert.Equal(CompareStatus.OnlyLeft, Row(vm.LeftRoots, "Only A").Status);
    }

    [Fact]
    public async Task ApplyIntoAnInstalledProfileAddsTheBookmarkAndRollbackRestoresTheFile()
    {
        if (!OperatingSystem.IsLinux()) return;
        var vm = await Open();
        var before = File.ReadAllBytes(LiveBookmarks("Beta")); var sourceBefore = File.ReadAllBytes(LiveBookmarks("Stable"));
        DropOnlyA(vm);

        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(RestorePhase.Completed, vm.Phase);
        Assert.Contains(OnlyA, Urls(File.ReadAllBytes(LiveBookmarks("Beta")))); Assert.Contains("https://a.test/", Urls(File.ReadAllBytes(LiveBookmarks("Beta"))));
        Assert.Equal(sourceBefore, File.ReadAllBytes(LiveBookmarks("Stable")));                          // the copy's source is never written

        vm.OfferRollbackCommand.Execute(null); await vm.RollBackCommand.ExecuteAsync(null);
        Assert.Equal(RestorePhase.RolledBack, vm.Phase); Assert.Equal(before, File.ReadAllBytes(LiveBookmarks("Beta")));
    }

    [Fact]
    public async Task AMoveWritesTheCopyFirstAndRemovesTheOriginalInASecondApply()
    {
        if (!OperatingSystem.IsLinux()) return;
        var path = await BackupOfBeta();
        var vm = await Open(w => w.UseBackup(false, path));
        var closed = false; vm.Close = () => closed = true;
        DropOnlyA(vm, move: true);
        Assert.Contains("removed from the left profile in a second step", vm.PendingText);

        await vm.ApplyCommand.ExecuteAsync(null);                                                       // step 1: the copy goes into the backup
        Assert.Contains(OnlyA, UrlsIn(path, null)); Assert.False(vm.IsWrittenBack);
        Assert.Contains(OnlyA, Urls(File.ReadAllBytes(LiveBookmarks("Stable"))));                      // the original is still there
        Assert.StartsWith("Copy written.", vm.Status); Assert.Contains("Copies written.", vm.PendingText);

        await vm.ApplyCommand.ExecuteAsync(null);                                                       // step 2: the original is removed from the installed profile
        Assert.Equal(RestorePhase.Completed, vm.Phase);
        Assert.DoesNotContain(OnlyA, Urls(File.ReadAllBytes(LiveBookmarks("Stable")))); Assert.Contains("https://a.test/", Urls(File.ReadAllBytes(LiveBookmarks("Stable"))));
        vm.DoneCommand.Execute(null); Assert.True(closed);
    }

    [Fact]
    public async Task ApplyIsBlockedWhileBraveRunsAndNothingIsWritten()
    {
        if (!OperatingSystem.IsLinux()) return;
        var vm = await Open(); _presence = ProcessPresence.Running;
        var before = File.ReadAllBytes(LiveBookmarks("Beta"));
        DropOnlyA(vm);
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.NotEqual(RestorePhase.Completed, vm.Phase); Assert.NotEmpty(vm.Message);
        Assert.Equal(before, File.ReadAllBytes(LiveBookmarks("Beta")));
    }

    [Fact]
    public async Task ApplyRefusesWhenTheTargetChangedAfterTheComparison()
    {
        var vm = await Open();
        DropOnlyA(vm);
        File.WriteAllText(LiveBookmarks("Beta"), CompareFixture.Marks(("Home", "https://a.test/"), ("Added meanwhile", "https://meanwhile.test/")));
        var changed = File.ReadAllBytes(LiveBookmarks("Beta"));
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal("The target's bookmarks changed since the comparison. Close this window and compare again; nothing was written.", vm.Message);
        Assert.Equal(changed, File.ReadAllBytes(LiveBookmarks("Beta"))); Assert.Equal(RestorePhase.Idle, vm.Phase);
    }

    [Fact]
    public async Task AbortClosesWithoutWritingAnything()
    {
        var vm = await Open(); var closed = false; vm.Close = () => closed = true;
        var (left, right) = (File.ReadAllBytes(LiveBookmarks("Stable")), File.ReadAllBytes(LiveBookmarks("Beta")));
        DropOnlyA(vm); vm.AbortCommand.Execute(null);
        Assert.True(closed); Assert.Equal(left, File.ReadAllBytes(LiveBookmarks("Stable"))); Assert.Equal(right, File.ReadAllBytes(LiveBookmarks("Beta")));
    }

    [Fact]
    public async Task ABackupGetsANewFileAndTheOldOneIsKept()
    {
        var path = await BackupOfBeta();
        var vm = await Open(w => w.UseBackup(false, path));
        Assert.False(vm.NeedsTargetPassword);
        DropOnlyA(vm);
        Assert.Contains("new file", vm.ApplyNote);

        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.True(vm.IsWrittenBack); Assert.Equal(RestorePhase.Idle, vm.Phase);
        Assert.Equal("Written into beta.bravebackup. The previous version is kept next to it as beta.bravebackup.previous.", vm.Message);
        Assert.Contains(OnlyA, UrlsIn(path, null)); Assert.DoesNotContain(OnlyA, UrlsIn(path + ".previous", null));
        Assert.False(vm.ApplyCommand.CanExecute(null));                                                  // the trees are older than the file now
    }

    [Fact]
    public async Task AnEncryptedBackupNeedsItsPasswordAndAWrongOneChangesNothing()
    {
        var path = await BackupOfBeta("open sesame"); var original = File.ReadAllBytes(path);
        var vm = await Open(w => { w.BackupPassword = "open sesame"; w.UseBackup(false, path); });
        DropOnlyA(vm);
        Assert.True(vm.NeedsTargetPassword);

        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal("Enter the backup's password to write into it.", vm.Message); Assert.Equal(original, File.ReadAllBytes(path));

        vm.TargetPassword = "not it"; await vm.ApplyCommand.ExecuteAsync(null);
        Assert.False(vm.IsWrittenBack); Assert.Equal("", vm.TargetPassword); Assert.DoesNotContain("not it", vm.Message);
        Assert.Equal(original, File.ReadAllBytes(path)); Assert.False(File.Exists(path + ".previous"));

        vm.TargetPassword = "open sesame"; await vm.ApplyCommand.ExecuteAsync(null);
        Assert.True(vm.IsWrittenBack); Assert.Contains(OnlyA, UrlsIn(path, "open sesame"));
    }

    [Fact]
    public async Task AnExportFolderGetsANewBookmarksFileAndTheOldOneIsKept()
    {
        var folder = _fx.ExportFolder("mine", CompareFixture.Marks(("Home", "https://a.test/")));
        var original = File.ReadAllBytes(Path.Combine(folder, "Bookmarks.json"));
        var vm = await Open(w => w.UseExportFolder(false, folder));
        DropOnlyA(vm);
        Assert.Contains("export file", vm.ApplyNote);

        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.True(vm.IsWrittenBack);
        Assert.Equal("Written into mine/Bookmarks.json. The previous version is kept next to it as Bookmarks.json.previous.", vm.Message.Replace('\\', '/'));
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(folder, "Bookmarks.json.previous")));
        using var reopened = ExportFolderSource.Open(folder, _fx.Workspace);
        Assert.Contains(OnlyA, File.ReadAllText(Component(reopened.Root, "bookmarks").Staged!.Path));
    }

    [Fact]
    public async Task OnlyOneReceivingSideIsAllowedPerApplyAndTheReasonIsGiven()
    {
        var vm = await Open();
        Assert.Equal("Nothing is picked on the left side.", vm.WhyNot(true, false));
        vm.SetMarked(true, [Row(vm.LeftRoots, "Only A")]);
        Assert.Null(vm.WhyNot(true, false)); Assert.True(vm.CanBegin(true, true));                       // both sides are writable here, so a move is possible too
        vm.Drop(true, false, Row(vm.RightRoots, "bookmark_bar"));
        vm.SetMarked(false, [Row(vm.RightRoots, "Home")]);
        Assert.Contains("Pending changes already go into the right profile", vm.WhyNot(false, false));
        Assert.False(vm.CanBegin(false, false));
    }
}
