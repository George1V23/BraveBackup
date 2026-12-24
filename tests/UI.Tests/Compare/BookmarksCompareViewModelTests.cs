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
    private async Task<BookmarksCompareViewModel> Open(Action<CompareWindowViewModel>? right = null, string? left = null, string? beta = null)
    {
        var a = _fx.Profile("Stable", "Default", left ?? CompareFixture.Marks(("Home", "https://a.test/"), ("Only A", OnlyA)), CompareFixture.Prefs());
        var window = new CompareWindowViewModel([a.App]); _window = window;
        window.LeftChoice = window.RootChoices[0];
        if (right is null)
        {
            var b = _fx.Profile("Beta", "Default", beta ?? CompareFixture.Marks(("Home", "https://a.test/")), CompareFixture.Prefs());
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
    public async Task MoveFromTheOtherSideOnABlankRowMovesWhatFacesIt()
    {
        var vm = await Open();
        var only = Row(vm.LeftRoots, "Only A");
        var blank = All(vm.RightRoots).First(r => r.IsSpacer && ReferenceEquals(r.Partner, only));
        Assert.True(vm.CanTakeFacing(false, blank, true));
        vm.TakeFacing(false, blank, true);
        Assert.True(RightShows(vm, OnlyA)); Assert.False(All(vm.LeftRoots).Any(r => r.Node?.Entry?.Url == OnlyA));
        Assert.True(vm.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task CopyFromTheOtherSideOnABlankRowKeepsTheOriginal()
    {
        var vm = await Open();
        var blank = All(vm.RightRoots).First(r => r.IsSpacer && ReferenceEquals(r.Partner, Row(vm.LeftRoots, "Only A")));
        Assert.True(vm.CanTakeFacing(false, blank, false));
        vm.TakeFacing(false, blank, false);
        Assert.True(RightShows(vm, OnlyA)); Assert.True(All(vm.LeftRoots).Any(r => r.Node?.Entry?.Url == OnlyA));
    }

    [Fact]
    public async Task TheTreesShowWhatIsOnlyOnOneSide()
    {
        var vm = await Open();
        Assert.Equal(CompareStatus.OnlyLeft, Row(vm.LeftRoots, "Only A").Status);
        Assert.Contains("2 bookmarks", vm.Status); Assert.Contains("1 only left", vm.Status);
        Assert.Equal("Nothing pending. Click folders or bookmarks (Ctrl+click for several), right-click and choose Copy or Cut, then click the place on the other side (Cut can also be pasted on the same side).", vm.PendingText);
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
        Assert.Equal(RestorePhase.Idle, vm.Phase); Assert.StartsWith("Applied", vm.Message); Assert.False(vm.IsFinished); Assert.True(vm.CanUndoWrite);                           // no Done / delete-backup step after an apply
        Assert.Contains(OnlyA, Urls(File.ReadAllBytes(LiveBookmarks("Beta")))); Assert.Contains("https://a.test/", Urls(File.ReadAllBytes(LiveBookmarks("Beta"))));
        Assert.Equal(sourceBefore, File.ReadAllBytes(LiveBookmarks("Stable")));                          // the copy's source is never written
        Assert.Equal(0, vm.PendingCount); Assert.True(RightShows(vm, OnlyA));                            // the trees show what the file holds now

        await vm.UndoWriteCommand.ExecuteAsync(null);
        Assert.Equal(RestorePhase.Idle, vm.Phase); Assert.False(vm.IsFinished); Assert.StartsWith("Undone", vm.Message); Assert.False(vm.CanUndoWrite); Assert.Equal(before, File.ReadAllBytes(LiveBookmarks("Beta")));
        Assert.False(RightShows(vm, OnlyA));                                                             // and the restored file after a rollback
    }

    private static bool RightShows(BookmarksCompareViewModel vm, string url) => All(vm.RightRoots).Any(r => r.Node?.Entry?.Url == url);

    [Fact]
    public async Task AMoveWritesTheCopyAndRemovesTheOriginalInOneApply()
    {
        if (!OperatingSystem.IsLinux()) return;
        var path = await BackupOfBeta();
        var vm = await Open(w => w.UseBackup(false, path));
        DropOnlyA(vm, move: true);
        Assert.Contains("removed from the left profile in the same Apply", vm.PendingText);

        await vm.ApplyCommand.ExecuteAsync(null);                                                       // the copy goes into the backup, the original leaves the installed profile
        Assert.Contains(OnlyA, UrlsIn(path, null)); Assert.True(vm.IsWrittenBack);
        Assert.False(vm.UndoCommand.CanExecute(null)); Assert.False(vm.RedoCommand.CanExecute(null)); Assert.False(vm.ClearPendingCommand.CanExecute(null));
        Assert.DoesNotContain(OnlyA, Urls(File.ReadAllBytes(LiveBookmarks("Stable")))); Assert.Contains("https://a.test/", Urls(File.ReadAllBytes(LiveBookmarks("Stable"))));
        Assert.False(vm.IsFinished);
    }

    [Fact]
    public async Task AMoveBetweenTwoOpenBrowsersClosesBothWritesBothAndOpensBothAtOnce()
    {
        if (!OperatingSystem.IsLinux()) return;
        var vm = await Open(); _presence = ProcessPresence.Running;
        var fake = new FakeBrowsers(() => _presence = ProcessPresence.Stopped, () => _presence = ProcessPresence.Running); vm.Browsers = fake;
        var (stable, beta) = (File.ReadAllBytes(LiveBookmarks("Stable")), File.ReadAllBytes(LiveBookmarks("Beta")));
        DropOnlyA(vm, move: true);
        var apply = vm.ApplyCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.IsAskingBrowser); vm.CloseBrowserAndApplyCommand.Execute(null);   // one question covers both, and both are closed before anything is written
        await apply;
        Assert.Equal(2, fake.Closed); Assert.Equal(2, fake.Launched);
        Assert.Contains(OnlyA, Urls(File.ReadAllBytes(LiveBookmarks("Beta")))); Assert.DoesNotContain(OnlyA, Urls(File.ReadAllBytes(LiveBookmarks("Stable"))));

        var undo = vm.UndoWriteCommand.ExecuteAsync(null);                                              // one undo puts both profiles back
        await WaitUntil(() => vm.IsAskingBrowser); vm.CloseBrowserAndApplyCommand.Execute(null);
        await undo;
        Assert.Equal(stable, File.ReadAllBytes(LiveBookmarks("Stable"))); Assert.Equal(beta, File.ReadAllBytes(LiveBookmarks("Beta")));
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

    private sealed class FakeBrowsers(Action stopped, Action running) : IBrowserProcessControl
    {
        private readonly HashSet<string> _stopped = [];
        public int Closed, Launched;
        public ProcessPresence Observe(BrowserInstallation installation) => _stopped.Contains(installation.UserDataDirectory) ? ProcessPresence.Stopped : ProcessPresence.Running;
        public Task<bool> CloseAsync(BrowserInstallation installation, TimeSpan timeout, CancellationToken token = default) { Closed++; _stopped.Add(installation.UserDataDirectory); stopped(); return Task.FromResult(true); }
        public void Launch(BrowserInstallation installation) { Launched++; _stopped.Remove(installation.UserDataDirectory); running(); }
    }

    [Fact]
    public async Task ApplyIntoAnOpenBraveAsksThenClosesAppliesAndOpensItAtOnce()
    {
        if (!OperatingSystem.IsLinux()) return;
        var vm = await Open(); _presence = ProcessPresence.Running;
        var browsers = vm.Browsers = new FakeBrowsers(() => _presence = ProcessPresence.Stopped, () => _presence = ProcessPresence.Running);
        DropOnlyA(vm);
        var apply = vm.ApplyCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.IsAskingBrowser);
        Assert.True(vm.IsAskingBrowser); Assert.False(vm.ApplyCommand.CanExecute(null)); Assert.Equal(0, ((FakeBrowsers)browsers).Closed);
        vm.CloseBrowserAndApplyCommand.Execute(null); await apply;
        Assert.False(vm.IsAskingBrowser); Assert.StartsWith("Applied", vm.Message);
        Assert.Contains(OnlyA, Urls(File.ReadAllBytes(LiveBookmarks("Beta"))));
        var fake = (FakeBrowsers)browsers;
        Assert.Equal(1, fake.Closed); Assert.Equal(1, fake.Launched);                                   // Brave is opened again at once, with the new file
        var rollback = vm.UndoWriteCommand.ExecuteAsync(null);                                          // it is open again, so the undo asks to close it
        await WaitUntil(() => vm.IsAskingBrowser);
        vm.CloseBrowserAndApplyCommand.Execute(null); await rollback;
        Assert.Equal(RestorePhase.Idle, vm.Phase); Assert.StartsWith("Undone", vm.Message); Assert.Equal(2, fake.Closed); Assert.Equal(2, fake.Launched);
    }

    [Fact]
    public async Task OpeningTheComparisonAgainReadsTheLiveBookmarksAgain()
    {
        await Open();
        File.WriteAllBytes(LiveBookmarks("Beta"), File.ReadAllBytes(LiveBookmarks("Stable")));          // the browser's file changed after Sync & Merge was opened
        var (_, right, _, _) = OpenComponent(_window!, "bookmarks");
        Assert.Equal(File.ReadAllBytes(LiveBookmarks("Beta")), File.ReadAllBytes(right.Staged!.Path));
        Assert.Equal(right.Staged.Sha256, right.Digest);
    }

    [Fact]
    public async Task UndoWorksAfterBraveRewroteTheFilesItWasOpenedOn()
    {
        if (!OperatingSystem.IsLinux()) return;
        var vm = await Open(); var live = LiveBookmarks("Beta"); var copy = Path.Combine(Path.GetDirectoryName(live)!, "EncryptedBookmarks2");
        var before = File.ReadAllBytes(live); File.WriteAllText(copy, "v10 old copy");
        DropOnlyA(vm);
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(RestorePhase.Idle, vm.Phase); Assert.StartsWith("Applied", vm.Message); Assert.False(File.Exists(copy));
        File.WriteAllText(live, File.ReadAllText(live).Replace("\n", "\r\n")); File.WriteAllText(copy, "v10 new copy");   // what Brave does when it runs on the file

        await vm.UndoWriteCommand.ExecuteAsync(null);
        Assert.Equal(RestorePhase.Idle, vm.Phase); Assert.StartsWith("Undone", vm.Message); Assert.False(File.Exists(copy));
        Assert.Equal(Urls(before), Urls(File.ReadAllBytes(live))); Assert.DoesNotContain(OnlyA, Urls(File.ReadAllBytes(live)));
    }

    [Fact]
    public async Task ApplyIntoAnOpenBraveWritesNothingWhenTheUserKeepsItOpen()
    {
        if (!OperatingSystem.IsLinux()) return;
        var vm = await Open(); _presence = ProcessPresence.Running;
        var browsers = new FakeBrowsers(() => _presence = ProcessPresence.Stopped, () => _presence = ProcessPresence.Running); vm.Browsers = browsers;
        var before = File.ReadAllBytes(LiveBookmarks("Beta"));
        DropOnlyA(vm);
        var apply = vm.ApplyCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.IsAskingBrowser);
        vm.KeepBrowserOpenCommand.Execute(null); await apply;
        Assert.Equal(0, browsers.Closed); Assert.Equal(0, browsers.Launched); Assert.Equal(before, File.ReadAllBytes(LiveBookmarks("Beta")));
        Assert.True(vm.ApplyCommand.CanExecute(null)); Assert.NotEmpty(vm.Message);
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

    // The left side ("Stable") with a folder "Work" (holding "W") and an empty folder "Spare" beside Home and Only A; the right side is Beta with Home only.
    private Task<BookmarksCompareViewModel> OpenWithFolders()
    {
        const string start = "\"children\":[";
        var folders = start + "{\"type\":\"folder\",\"name\":\"Spare\",\"children\":[]},{\"type\":\"folder\",\"name\":\"Work\",\"children\":[{\"type\":\"url\",\"name\":\"W\",\"url\":\"https://w.test/\"}]},";
        var bar = CompareFixture.Marks(("Home", "https://a.test/"), ("Only A", OnlyA));
        var at = bar.IndexOf(start, StringComparison.Ordinal);
        return Open(left: bar[..at] + folders + bar[(at + start.Length)..]);
    }

    private BraveBookmarksFile Written(string installation) => BraveBookmarksParser.Parse(File.ReadAllText(LiveBookmarks(installation)));
    private string[] Places(string installation) => BraveBookmarksCompare.Flatten(Written(installation)).Select(e => string.Join("/", e.Folders.Append(e.Title))).Order().ToArray();
    private static IEnumerable<CompareTreeItem> Named(IEnumerable<CompareTreeItem> roots, string name) => All(roots).Where(r => r.Name == name);

    [Fact]
    public async Task CutRowsAreGreyedOutUntilTheyArePastedOrTheCutIsCancelled()
    {
        var vm = await OpenWithFolders();
        vm.Begin(true, true, Row(vm.LeftRoots, "Work"));
        Assert.True(Row(vm.LeftRoots, "Work").IsCut); Assert.True(Row(vm.LeftRoots, "W").IsCut); Assert.False(Row(vm.LeftRoots, "Home").IsCut);
        vm.CancelCarryCommand.Execute(null);
        Assert.DoesNotContain(All(vm.LeftRoots), r => r.IsCut); Assert.Equal(0, vm.PendingCount);
        vm.Begin(true, false, Row(vm.LeftRoots, "Work"));                                                // a copy greys nothing
        Assert.DoesNotContain(All(vm.LeftRoots), r => r.IsCut);
    }

    [Fact]
    public async Task AWaitingCutNeitherSwitchesOffTheMenuNorRemove()
    {
        var vm = await OpenWithFolders();
        vm.Begin(true, true, Row(vm.LeftRoots, "Work"));
        var home = Row(vm.LeftRoots, "Home");
        Assert.True(vm.CanBegin(true, false, home)); Assert.True(vm.CanDelete(true, home));
        vm.Delete(true, home);
        Assert.Equal(1, vm.PendingCount); Assert.False(vm.IsCarrying);
    }

    [Fact]
    public async Task ACutIsPastedOnTheSameSideAndOnlyThatFileIsWritten()
    {
        if (!OperatingSystem.IsLinux()) return;
        var vm = await OpenWithFolders(); var right = File.ReadAllBytes(LiveBookmarks("Beta"));
        vm.Begin(true, true, Row(vm.LeftRoots, "Only A"));
        vm.LeftSelected = Row(vm.LeftRoots, "Work");                                                     // browsing the same side moves nothing
        Assert.Equal(0, vm.PendingCount);
        vm.Paste(true, Row(vm.LeftRoots, "Work"));
        Assert.Equal(1, vm.PendingCount); Assert.Single(Named(vm.LeftRoots, "Only A")); Assert.Equal("Work", Row(vm.LeftRoots, "Only A").Parent!.Name);
        vm.Begin(true, true, Row(vm.LeftRoots, "Work"));                                                 // a folder, with what was just put in it
        vm.Paste(true, Row(vm.LeftRoots, "Spare"));
        Assert.Equal("Work", Row(vm.LeftRoots, "Only A").Parent!.Name); Assert.Equal("Spare", Row(vm.LeftRoots, "Work").Parent!.Name);

        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(RestorePhase.Idle, vm.Phase); Assert.StartsWith("Applied", vm.Message);
        Assert.Equal(new[] { "Home", "Spare/Work/Only A", "Spare/Work/W" }, Places("Stable"));
        Assert.Equal(right, File.ReadAllBytes(LiveBookmarks("Beta")));
    }

    [Fact]
    public async Task ACopyStaysOnTheOtherSideAndAFolderCannotGoIntoItself()
    {
        var vm = await OpenWithFolders();
        vm.Begin(true, false, Row(vm.LeftRoots, "Only A"));
        Assert.False(vm.CanPaste(Row(vm.LeftRoots, "Work")));
        vm.Paste(true, Row(vm.LeftRoots, "Work"));
        Assert.Contains("use Cut", vm.Message); Assert.Equal(0, vm.PendingCount); Assert.True(vm.IsCarrying);
        vm.Begin(true, true, Row(vm.LeftRoots, "Work"));
        vm.Paste(true, Row(vm.LeftRoots, "Work"));
        Assert.Contains("into itself", vm.Message); Assert.Equal(0, vm.PendingCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DroppingWhatIsThereAlreadyChangesNothingAndShowsADittoMark(bool move)
    {
        var vm = await Open();
        var (home, bar) = (Row(vm.LeftRoots, "Home"), Row(vm.RightRoots, "bookmark_bar"));
        Assert.True(vm.AlreadyAt(true, bar, home));
        vm.Drop(true, move, bar, home);
        Assert.Equal(0, vm.PendingCount); Assert.False(vm.UndoCommand.CanExecute(null));
        Assert.False(Row(vm.RightRoots, "Home").IsDitto);                                   // no mark after a URL: the message says it
        Assert.Contains("〃", vm.Status); Assert.False(vm.HasMessage);                       // and the same text is not shown twice
        Assert.Contains(All(vm.LeftRoots), r => r.Name == "Home");
    }

    [Fact]
    public async Task OnlyWhatIsNewIsMovedWhenPartOfADropIsThereAlready()
    {
        var vm = await Open();
        vm.SetMarked(true, [Row(vm.LeftRoots, "Home"), Row(vm.LeftRoots, "Only A")]);
        vm.Drop(true, true, Row(vm.RightRoots, "bookmark_bar"));
        Assert.Equal(1, vm.PendingCount); Assert.Contains("〃", vm.Status);
        Assert.DoesNotContain(All(vm.LeftRoots), r => r.Name == "Only A");
        Assert.Contains(All(vm.LeftRoots), r => r.Name == "Home");
    }

    [Fact]
    public async Task CopiesAndRemovalsGoBothWaysAndBothSidesAreWrittenByOneApply()
    {
        if (!OperatingSystem.IsLinux()) return;
        var vm = await OpenWithFolders();
        vm.Drop(true, false, Row(vm.RightRoots, "bookmark_bar"), Row(vm.LeftRoots, "Only A"));
        vm.Delete(false, Row(vm.RightRoots, "Home"));
        vm.Drop(false, false, Row(vm.LeftRoots, "Work"), Row(vm.RightRoots, "Only A"));                  // and back the other way
        Assert.Equal(3, vm.PendingCount); Assert.Contains("both profiles", vm.PendingText);

        await vm.ApplyCommand.ExecuteAsync(null);                                                        // the side that only gains is written first
        Assert.StartsWith("Applied", vm.Message); Assert.False(vm.UndoCommand.CanExecute(null));
        Assert.Contains("Work/Only A", Places("Stable"));
        Assert.Equal(new[] { "Only A" }, Places("Beta"));
    }

    [Fact]
    public async Task WhatWasMovedCanBeMovedBackAndAnythingLeftWouldNotLoseItems()
    {
        var vm = await Open();
        DropOnlyA(vm, move: true);
        vm.Drop(false, true, Row(vm.LeftRoots, "bookmark_bar"), Row(vm.RightRoots, "Only A"));            // all of it goes back
        Assert.Equal(0, vm.PendingCount); Assert.Contains(All(vm.LeftRoots), r => r.Name == "Only A"); Assert.DoesNotContain(All(vm.RightRoots), r => r.Name == "Only A");
        Assert.Equal("", vm.ApplyHint); Assert.False(vm.ApplyCommand.CanExecute(null));            // back where it started: nothing to write
    }

    [Fact]
    public async Task MovesThatEachSideWouldGiveAwayBeforeTheOtherHasThemAreRefused()
    {
        var vm = await Open(beta: CompareFixture.Marks(("Home", "https://a.test/"), ("Only B", "https://ob.test/")));
        vm.Drop(true, true, Row(vm.RightRoots, "bookmark_bar"), Row(vm.LeftRoots, "Only A"));
        vm.Drop(false, true, Row(vm.LeftRoots, "bookmark_bar"), Row(vm.RightRoots, "Only B"));
        Assert.Equal(2, vm.PendingCount); Assert.Contains("give up items", vm.ApplyHint); Assert.False(vm.ApplyCommand.CanExecute(null));
        vm.UndoCommand.Execute(null);
        Assert.Equal("", vm.ApplyHint); Assert.True(vm.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task AFolderThatWasClosedArrivesClosed()
    {
        var vm = await OpenWithFolders();
        Assert.False(Row(vm.LeftRoots, "Work").IsExpanded);
        vm.Drop(true, false, Row(vm.RightRoots, "bookmark_bar"), Row(vm.LeftRoots, "Work"));
        Assert.False(Row(vm.RightRoots, "Work").IsExpanded);
    }

    [Fact]
    public async Task PickingTheLastRowOfAFolderDoesNotPickTheFolderAndSelectContentPicksWhatIsInside()
    {
        var vm = await OpenWithFolders();
        var bar = Row(vm.LeftRoots, "bookmark_bar");
        foreach (var row in bar.Children.Where(c => !c.IsSpacer)) vm.TogglePick(true, row);
        Assert.All(bar.Children.Where(c => !c.IsSpacer), r => Assert.True(r.IsMarked)); Assert.False(bar.IsMarked);
        vm.ClearPicks();
        Assert.DoesNotContain(All(vm.LeftRoots), r => r.IsMarked); Assert.Empty(vm.MarkedLeft);

        var work = Row(vm.LeftRoots, "Work");
        vm.SelectContent(true, work);
        Assert.True(work.IsExpanded); Assert.False(work.IsMarked); Assert.True(Row(vm.LeftRoots, "W").IsMarked);
        vm.TogglePick(true, Row(vm.LeftRoots, "W"));                                                    // unpicking inside unpicks the folders above
        vm.SelectContent(true, bar);
        vm.TogglePick(true, Row(vm.LeftRoots, "Home"));
        Assert.False(bar.IsMarked); Assert.True(Row(vm.LeftRoots, "Only A").IsMarked);
    }

    private async Task<BookmarksCompareViewModel> OpenForAlignment()
    {
        var other = "\"other\":{\"type\":\"folder\",\"name\":\"Other bookmarks\",\"children\":[";
        var beta = CompareFixture.Marks(("Home", "https://a.test/"));
        beta = beta.Insert(beta.IndexOf(other, StringComparison.Ordinal) + other.Length,
            "{\"type\":\"folder\",\"name\":\"Projects\",\"children\":[{\"type\":\"url\",\"name\":\"P\",\"url\":\"https://p.test/\"}]}");
        var left = CompareFixture.Marks(("Home", "https://a.test/"));
        var at = left.IndexOf("\"children\":[", StringComparison.Ordinal) + "\"children\":[".Length;
        return await Open(left: left[..at] + "{\"type\":\"folder\",\"name\":\"Work\",\"children\":[{\"type\":\"url\",\"name\":\"W\",\"url\":\"https://w.test/\"}]}," + left[at..], beta: beta);
    }

    private static void Align(BookmarksCompareViewModel vm)
    {
        vm.LeftSelected = Row(vm.LeftRoots, "Work"); vm.RightSelected = Row(vm.RightRoots, "Projects");
        vm.AlignCommand.Execute(null);
    }

    private static bool IsPaired(BookmarksCompareViewModel vm) => vm.RowPairs.Any(p => p.Left.Name == "Work" && p.Right.Name == "Projects");

    [Fact]
    public async Task AligningCanBeUndoneAndRedone()
    {
        var vm = await OpenForAlignment();
        Align(vm);
        Assert.True(IsPaired(vm)); Assert.True(vm.UndoCommand.CanExecute(null));
        vm.UndoCommand.Execute(null);
        Assert.False(IsPaired(vm)); Assert.False(vm.UndoCommand.CanExecute(null)); Assert.True(vm.RedoCommand.CanExecute(null));
        vm.RedoCommand.Execute(null);
        Assert.True(IsPaired(vm)); Assert.False(vm.RedoCommand.CanExecute(null));
    }

    [Fact]
    public async Task UnpairingWhatWasJustAlignedTakesThatStepOutOfTheHistory()
    {
        var vm = await OpenForAlignment();
        Align(vm);
        vm.LeftSelected = Row(vm.LeftRoots, "Work");
        vm.UnpairCommand.Execute(null);
        Assert.False(IsPaired(vm)); Assert.False(vm.UndoCommand.CanExecute(null)); Assert.Contains("Same as Undo", vm.Status);
    }

    [Fact]
    public async Task AligningAgainWhatWasUndoneIsARedo()
    {
        var vm = await OpenForAlignment();
        Align(vm); vm.UndoCommand.Execute(null);
        Align(vm);
        Assert.True(IsPaired(vm)); Assert.True(vm.UndoCommand.CanExecute(null)); Assert.False(vm.RedoCommand.CanExecute(null));
        vm.UndoCommand.Execute(null);
        Assert.False(IsPaired(vm)); Assert.False(vm.UndoCommand.CanExecute(null));
    }

    [Fact]
    public async Task MovingSomethingBackIsAnUndoAndLeavesNoPendingChange()
    {
        var vm = await Open();
        DropOnlyA(vm, move: true);
        Assert.Equal(1, vm.PendingCount);
        vm.SetMarked(false, [Row(vm.RightRoots, "Only A")]);
        vm.Drop(false, true, Row(vm.LeftRoots, "bookmark_bar"));
        Assert.Equal(0, vm.PendingCount); Assert.False(vm.UndoCommand.CanExecute(null)); Assert.True(vm.RedoCommand.CanExecute(null));
        Assert.Contains(All(vm.LeftRoots), r => r.Name == "Only A"); Assert.DoesNotContain(All(vm.RightRoots), r => r.Name == "Only A");
        vm.RedoCommand.Execute(null);
        Assert.Equal(1, vm.PendingCount);
    }

    [Fact]
    public async Task APickedFolderIsClearedFromTheMenuAndTheCountsShowWhatIsPicked()
    {
        var vm = await OpenWithFolders();
        var bar = Row(vm.LeftRoots, "bookmark_bar");
        Assert.Equal("", vm.LeftPickedText); Assert.Equal("", vm.RightPickedText);
        var work = Row(vm.LeftRoots, "Work");
        Assert.False(BookmarksCompareViewModel.IsContentPicked(work));
        vm.SelectContent(true, work);
        Assert.True(BookmarksCompareViewModel.IsContentPicked(work)); Assert.Equal("1 URL picked", vm.LeftPickedText);
        vm.TogglePick(true, Row(vm.LeftRoots, "Home")); vm.TogglePick(true, Row(vm.LeftRoots, "Spare"));
        Assert.Equal("1 folder + 2 URLs picked", vm.LeftPickedText);   // Spare is a folder; Work's own URL and Home are counted once
        vm.ClearContent(true, work);
        Assert.False(BookmarksCompareViewModel.IsContentPicked(work)); Assert.Equal("1 folder + 1 URL picked", vm.LeftPickedText);
        vm.TogglePick(true, bar);                                          // a picked main folder counts alone, whatever is inside it
        Assert.Equal("1 folder picked", vm.LeftPickedText);
        vm.ClearContent(true, bar);
        Assert.Equal("", vm.LeftPickedText);
    }

    [Fact]
    public async Task FoldersShowWhatIsPickedInsideThemAndTheirParentsToo()
    {
        var vm = await OpenWithFolders();
        var (bar, work) = (Row(vm.LeftRoots, "bookmark_bar"), Row(vm.LeftRoots, "Work"));
        Assert.Equal("", bar.PickText); Assert.Equal("", work.PickText);
        vm.TogglePick(true, Row(vm.LeftRoots, "W"));
        Assert.Equal("content picked", work.PickText);                      // its only content is picked, the folder itself is not
        Assert.Equal("1 URL picked", bar.PickText);                         // the parent counts it
        vm.TogglePick(true, Row(vm.LeftRoots, "Home"));
        Assert.Equal("2 URLs picked", bar.PickText);
        vm.TogglePick(true, work);
        Assert.Equal("picked", work.PickText); Assert.Equal("1 folder + 1 URL picked", bar.PickText);
        vm.TogglePick(true, bar);
        Assert.Equal("picked", bar.PickText); Assert.Equal("picked", work.PickText);
        vm.SetMarked(true, []);
        Assert.Equal("", bar.PickText); Assert.Equal("", work.PickText);
        Assert.Equal("", Row(vm.RightRoots, "bookmark_bar").PickText);      // the other side shows nothing
    }

    [Fact]
    public async Task FoldersOnDifferentLevelsCanBeAlignedAndTheSelectionClears()
    {
        var other = "\"other\":{\"type\":\"folder\",\"name\":\"Other bookmarks\",\"children\":[";
        var beta = CompareFixture.Marks(("Home", "https://a.test/"));
        beta = beta.Insert(beta.IndexOf(other, StringComparison.Ordinal) + other.Length,
            "{\"type\":\"folder\",\"name\":\"Stuff\",\"children\":[{\"type\":\"folder\",\"name\":\"Projects\",\"children\":[{\"type\":\"url\",\"name\":\"P\",\"url\":\"https://p.test/\"}]}]}");
        var left = CompareFixture.Marks(("Home", "https://a.test/"));
        var at = left.IndexOf("\"children\":[", StringComparison.Ordinal) + "\"children\":[".Length;
        var vm = await Open(left: left[..at] + "{\"type\":\"folder\",\"name\":\"Work\",\"children\":[{\"type\":\"url\",\"name\":\"W\",\"url\":\"https://w.test/\"}]}," + left[at..], beta: beta);
        vm.LeftSelected = Row(vm.LeftRoots, "Work"); vm.RightSelected = Row(vm.RightRoots, "Projects");
        Assert.True(vm.AlignCommand.CanExecute(null));
        vm.AlignCommand.Execute(null);

        Assert.Null(vm.LeftSelected); Assert.Null(vm.RightSelected);                                    // aligning clears the selection
        Assert.Contains(vm.RowPairs, p => p.Left.Name == "Work" && p.Right.Name == "Projects");
        Assert.Equal("Stuff", Row(vm.RightRoots, "Projects").Parent!.Name);                              // neither folder leaves its own parent
        Assert.Contains(Row(vm.RightRoots, "Stuff").Children, c => c.Name == "Projects");
        Assert.False(Row(vm.RightRoots, "Projects").IsExpanded);
        foreach (var name in new[] { "Bookmarks bar", "Other bookmarks", "Stuff" })
            foreach (var roots in new[] { vm.LeftRoots, vm.RightRoots })
                if (All(roots).FirstOrDefault(r => r.Name == name) is { } row) row.IsExpanded = true;
        Assert.Equal(LineOf(vm.LeftRoots, "Work"), LineOf(vm.RightRoots, "Projects"));                    // filler rows put the two on one line

        Row(vm.RightRoots, "Projects").IsExpanded = true;                                                 // opening them (together) keeps the rows after them level too
        Assert.True(Row(vm.LeftRoots, "Work").IsExpanded);
        Assert.Equal(LineOf(vm.LeftRoots, "Work"), LineOf(vm.RightRoots, "Projects"));
        Assert.NotEqual(LineOf(vm.LeftRoots, "Other bookmarks"), LineOf(vm.RightRoots, "Other bookmarks"));   // crossing the hand pairing: paired by name, but not on one line
    }

    // The line (in rows) a row starts on: the rows, fillers included, above it in the visible tree.
    private static double LineOf(System.Collections.ObjectModel.ObservableCollection<CompareTreeItem> roots, string name)
    {
        double line = 0;
        bool Walk(System.Collections.Generic.IEnumerable<CompareTreeItem> items)
        {
            foreach (var item in items)
            {
                if (item.Name == name && !item.IsSpacer) return true;
                line += item.RowHeight / CompareTreeItem.RowPitch;
                if (item.IsExpanded && Walk(item.Children)) return true;
            }
            return false;
        }
        Assert.True(Walk(roots));
        return line;

    }

    [Fact]
    public async Task ExpandingAlignedFoldersOfDifferentLevelsDoesNotOpenTheirFormerPartners()
    {
        string Folder(string name, params string[] urls) => "{\"type\":\"folder\",\"name\":\"" + name + "\",\"children\":[" + string.Join(",", urls.Select(u => "{\"type\":\"url\",\"name\":\"" + u + "\",\"url\":\"https://" + u + ".test/\"}")) + "]}";
        string With(string json, string add) { var at = json.IndexOf("\"children\":[", StringComparison.Ordinal) + "\"children\":[".Length; return json[..at] + add + "," + json[at..]; }
        var left = With(CompareFixture.Marks(("Home", "https://a.test/")), Folder("Alpha", "a1") + "," + Folder("Elite", "l1", "l2"));
        var right = With(CompareFixture.Marks(("Home", "https://a.test/")), Folder("Elite", "r1", "r2", "r3"));
        var vm = await Open(left: left, beta: right);
        foreach (var roots in new[] { vm.LeftRoots, vm.RightRoots }) foreach (var r in All(roots).Where(r => r.Name is "Bookmarks bar" or "Elite")) r.IsExpanded = r.Name == "Bookmarks bar";
        vm.LeftSelected = Row(vm.LeftRoots, "Elite"); vm.RightSelected = Row(vm.RightRoots, "Bookmarks bar");
        vm.AlignCommand.Execute(null);
        Assert.Single(vm.RowPairs, p => p.Manual);                                           // the folders they used to face are not paired with each other

        Row(vm.LeftRoots, "Elite").IsExpanded = true;                                       // opens its partner, the right "Bookmarks bar" ...
        Assert.True(Row(vm.RightRoots, "Bookmarks bar").IsExpanded);
        Assert.False(Row(vm.RightRoots, "Elite").IsExpanded);                               // ... but not the right "Elite" it used to face: that one was closed
        Assert.Equal(LineOf(vm.LeftRoots, "Elite"), LineOf(vm.RightRoots, "Bookmarks bar"));
    }

    private static string BarFolder(string name, params string[] urls) => "{\"type\":\"folder\",\"name\":\"" + name + "\",\"children\":[" + string.Join(",", urls.Select(u => "{\"type\":\"url\",\"name\":\"" + u + "\",\"url\":\"https://" + u + ".test/\"}")) + "]}";
    private static string WithFolders(string json, params string[] folders) { var at = json.IndexOf("\"children\":[", StringComparison.Ordinal) + "\"children\":[".Length; return json[..at] + string.Join(",", folders) + "," + json[at..]; }

    [Fact]
    public async Task MovingSomethingAcrossKeepsTheHandPairings()
    {
        var left = WithFolders(CompareFixture.Marks(("Home", "https://a.test/")), BarFolder("Elite", "l1"), BarFolder("Earn", "e1"));
        var right = WithFolders(CompareFixture.Marks(("Home", "https://a.test/")), BarFolder("Elite", "r1"));
        var vm = await Open(left: left, beta: right);
        vm.LeftSelected = Row(vm.LeftRoots, "Elite"); vm.RightSelected = Row(vm.RightRoots, "Bookmarks bar");
        vm.AlignCommand.Execute(null);
        Assert.Single(vm.RowPairs, p => p.Manual);
        vm.Drop(true, true, Row(vm.RightRoots, "Bookmarks bar"), Row(vm.LeftRoots, "Earn"));
        Assert.Contains(All(vm.RightRoots), r => r.Name == "Earn");
        Assert.Single(vm.RowPairs, p => p.Manual && p.Left.Name == "Elite" && p.Right.Name == "Bookmarks bar");
    }

    [Fact]
    public async Task AligningAgainAfterACrossLevelPairingComparesTheNewPairOnly()
    {
        var left = WithFolders(CompareFixture.Marks(("Choicely", "https://c.test/"), ("Crafting", "https://crafting.test/")), BarFolder("Elite", "l1"), BarFolder("Higgs", "h1", "h2"));
        var right = WithFolders(CompareFixture.Marks(("Choicely", "https://c.test/"), ("NeetCode", "https://neet.test/")), BarFolder("Elite", "r1"), BarFolder("Higgs", "x1"));
        var vm = await Open(left: left, beta: right);
        vm.LeftSelected = Row(vm.LeftRoots, "Elite"); vm.RightSelected = Row(vm.RightRoots, "Bookmarks bar");
        vm.AlignCommand.Execute(null);
        vm.LeftSelected = Row(vm.LeftRoots, "Other bookmarks"); vm.RightSelected = Row(vm.RightRoots, "Higgs");
        vm.AlignCommand.Execute(null);
        // the left bar has no partner now, so everything in it is only on the left; the right bar likewise
        Assert.Equal(CompareStatus.OnlyLeft, Row(vm.LeftRoots, "Choicely").Status);
        Assert.Equal(CompareStatus.OnlyRight, Row(vm.RightRoots, "Choicely").Status);
        Assert.Equal(CompareStatus.OnlyLeft, Row(vm.LeftRoots, "Crafting").Status);
        Assert.Equal(CompareStatus.OnlyRight, Row(vm.RightRoots, "NeetCode").Status);
    }

    [Fact]
    public async Task RemovingSeveralRowsTakesEveryOneOut()
    {
        var vm = await OpenWithFolders();
        vm.SetMarked(true, [Row(vm.LeftRoots, "Home"), Row(vm.LeftRoots, "Only A")]);
        vm.Delete(true);
        Assert.DoesNotContain(All(vm.LeftRoots), r => r.Name == "Home"); Assert.DoesNotContain(All(vm.LeftRoots), r => r.Name == "Only A");
        Assert.Equal("2 items", Row(vm.LeftRoots, "bookmark_bar").Summary);                                 // the folders Spare and Work
    }

    [Fact]
    public async Task AnEmptyFolderMovedAcrossArrivesBeforeItIsRemoved()
    {
        if (!OperatingSystem.IsLinux()) return;
        var vm = await OpenWithFolders();
        vm.Drop(true, true, Row(vm.RightRoots, "bookmark_bar"), Row(vm.LeftRoots, "Spare"));
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Contains(Written("Beta").Roots.SelectMany(r => r.Children), c => c.Name == "Spare");
    }

    [Fact]
    public async Task UndoingAMoveBetweenTwoProfilesPutsBothFilesBack()
    {
        if (!OperatingSystem.IsLinux()) return;
        var vm = await Open(); var (stable, beta) = (File.ReadAllBytes(LiveBookmarks("Stable")), File.ReadAllBytes(LiveBookmarks("Beta")));
        DropOnlyA(vm, move: true);
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.False(vm.UndoCommand.CanExecute(null)); Assert.False(vm.RedoCommand.CanExecute(null)); Assert.False(vm.ClearPendingCommand.CanExecute(null));   // the history is gone with the apply
        Assert.Contains(OnlyA, Urls(File.ReadAllBytes(LiveBookmarks("Beta")))); Assert.DoesNotContain(OnlyA, Urls(File.ReadAllBytes(LiveBookmarks("Stable"))));
        Assert.False(vm.IsFinished);                                                                     // no Done / delete-backup step after an apply

        await vm.UndoWriteCommand.ExecuteAsync(null);
        Assert.False(vm.UndoCommand.CanExecute(null)); Assert.False(vm.RedoCommand.CanExecute(null)); Assert.False(vm.ClearPendingCommand.CanExecute(null));
        Assert.False(vm.IsFinished); Assert.Equal(stable, File.ReadAllBytes(LiveBookmarks("Stable"))); Assert.Equal(beta, File.ReadAllBytes(LiveBookmarks("Beta")));
        Assert.Contains(All(vm.LeftRoots), r => r.Node?.Entry?.Url == OnlyA); Assert.False(RightShows(vm, OnlyA));   // both trees show the restored files
        Assert.Null(vm.WhyNot(true, false, Row(vm.LeftRoots, "Home"))); Assert.Equal(0, vm.PendingCount);          // and editing goes on
        RemoveOn(vm, false, "Home"); Assert.Equal(1, vm.PendingCount); Assert.True(vm.ApplyCommand.CanExecute(null));
    }

    private static void RemoveOn(BookmarksCompareViewModel vm, bool left, string name)
    {
        vm.SetMarked(left, [Row(left ? vm.LeftRoots : vm.RightRoots, name)]);
        vm.Delete(left);
    }

    [Fact]
    public async Task RemoveWritesOnlyTheSideItWasChosenOn()
    {
        if (!OperatingSystem.IsLinux()) return;
        var vm = await Open();
        var right = File.ReadAllBytes(LiveBookmarks("Beta"));
        RemoveOn(vm, true, "Home");                                    // "Home" exists on both sides
        Assert.Contains("pending into the left profile", vm.PendingText); Assert.DoesNotContain("Moved", vm.PendingText);
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(RestorePhase.Idle, vm.Phase); Assert.StartsWith("Applied", vm.Message);
        Assert.DoesNotContain("https://a.test/", Urls(File.ReadAllBytes(LiveBookmarks("Stable"))));
        Assert.Equal(right, File.ReadAllBytes(LiveBookmarks("Beta")));
    }

    [Fact]
    public async Task UndoAndRedoStepThroughTheChangesAndDiscardForgetsThem()
    {
        var vm = await Open();
        DropOnlyA(vm);
        RemoveOn(vm, true, "Home");
        Assert.Equal(2, vm.PendingCount);

        vm.UndoCommand.Execute(null);
        Assert.Equal(1, vm.PendingCount); Assert.Contains(All(vm.LeftRoots), r => r.Name == "Home");
        vm.UndoCommand.Execute(null);
        Assert.Equal(0, vm.PendingCount); Assert.False(vm.UndoCommand.CanExecute(null));
        Assert.DoesNotContain(All(vm.RightRoots), r => r.Name == "Only A");

        vm.RedoCommand.Execute(null); vm.RedoCommand.Execute(null);
        Assert.Equal(2, vm.PendingCount); Assert.DoesNotContain(All(vm.LeftRoots), r => r.Name == "Home"); Assert.False(vm.RedoCommand.CanExecute(null));

        vm.UndoCommand.Execute(null);
        RemoveOn(vm, false, "Home");                                   // a new change drops what could be redone
        Assert.False(vm.RedoCommand.CanExecute(null));

        vm.ClearPendingCommand.Execute(null);
        Assert.Equal(0, vm.PendingCount); Assert.False(vm.UndoCommand.CanExecute(null)); Assert.False(vm.RedoCommand.CanExecute(null));
    }

    [Fact]
    public async Task DiscardIsStillOfferedAfterEverythingWasUndone()
    {
        var vm = await Open();
        DropOnlyA(vm); vm.UndoCommand.Execute(null);
        Assert.True(vm.ClearPendingCommand.CanExecute(null));
        vm.ClearPendingCommand.Execute(null);
        Assert.False(vm.RedoCommand.CanExecute(null));
    }

    [Fact]
    public async Task RowsStandingSideBySideAreAlwaysOpenOrClosedTogether()
    {
        // The left side has a folder "Work" (with one inside) that the right side lacks; copying it pairs a closed folder with a new one.
        var bar = CompareFixture.Marks(("Home", "https://a.test/"));
        var at = bar.IndexOf("\"children\":[", StringComparison.Ordinal) + "\"children\":[".Length;
        var vm = await Open(left: bar[..at] + "{\"type\":\"folder\",\"name\":\"Work\",\"children\":[{\"type\":\"folder\",\"name\":\"Deep\",\"children\":[{\"type\":\"url\",\"name\":\"W\",\"url\":\"https://w.test/\"}]}]}," + bar[at..], beta: bar);
        void SameState() { foreach (var pair in vm.RowPairs) Assert.Equal(pair.Left.IsExpanded, pair.Right.IsExpanded); }
        SameState();
        vm.Drop(true, false, Row(vm.RightRoots, "bookmark_bar"), Row(vm.LeftRoots, "Work"));
        Assert.Contains(vm.RowPairs, p => p.Left.Name == "Work");
        SameState();
    }

    [Fact]
    public async Task ARowThatIsNotPickedIsActedOnAloneWithoutPickingIt()
    {
        var vm = await Open();
        vm.SetMarked(true, [Row(vm.LeftRoots, "Home")]);
        var pointed = Row(vm.LeftRoots, "Only A");
        vm.Drop(true, false, Row(vm.RightRoots, "bookmark_bar"), pointed);
        Assert.Equal(1, vm.PendingCount); Assert.Contains("to be added", Row(vm.RightRoots, "Only A").Summary);
        Assert.False(Row(vm.LeftRoots, "Only A").IsMarked);
        Assert.DoesNotContain("to be added", Row(vm.RightRoots, "Home").Summary);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task MobileBookmarksShowOnlyWhenASideHasSome(bool filled, bool shown)
    {
        var mobile = CompareFixture.Marks(("Home", "https://a.test/"));
        if (filled) mobile = mobile.Replace("\"Mobile bookmarks\",\"children\":[]", "\"Mobile bookmarks\",\"children\":[{\"type\":\"url\",\"name\":\"Phone\",\"url\":\"https://phone.test/\"}]");
        var b = _fx.Profile("Phone", "Default", mobile, CompareFixture.Prefs());
        var vm = await Open(w => { w.RootChoices.Add(new CompareRootChoice("Phone", ws => InstalledBraveSource.ForInstallation(b.App, ws))); w.RightChoice = w.RootChoices[^1]; });
        Assert.Equal(shown, All(vm.LeftRoots).Any(r => r.Node?.Key == "synced"));
        Assert.Equal(shown, All(vm.RightRoots).Any(r => r.Node?.Key == "synced"));
    }
}
