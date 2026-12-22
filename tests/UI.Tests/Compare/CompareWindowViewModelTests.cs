using BraveBackup.Backup.Compare;
using BraveBackup.Backup.Tests.Compare;
using BraveBackup.UI.ViewModels;
using Xunit;
using static BraveBackup.UI.Tests.Compare.CompareTestSupport;

namespace BraveBackup.UI.Tests.Compare;

public sealed class CompareWindowViewModelTests : IDisposable
{
    private readonly CompareFixture _fx = new();
    public CompareWindowViewModelTests() => NoSamples();
    public void Dispose() => _fx.Dispose();

    private async Task<CompareWindowViewModel> TwoInstallations()
    {
        var a = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/"), ("Only A", "https://oa.test/")), CompareFixture.Prefs());
        var b = _fx.Profile("Beta", "Default", CompareFixture.Marks(("Home", "https://a.test/")), CompareFixture.Prefs("https://other.test/"));
        var vm = new CompareWindowViewModel([a.App, b.App]);
        vm.LeftChoice = vm.RootChoices[0]; vm.RightChoice = vm.RootChoices[1];
        await Loaded(vm);
        return vm;
    }

    [Fact]
    public async Task TwoInstallationsAreShownAsFacingRowsWithAComponentSummary()
    {
        using var vm = await TwoInstallations();
        Assert.Contains("components:", vm.Status); Assert.Contains("differ", vm.Status);
        var left = Row(vm.LeftRoots, "settings"); var right = Row(vm.RightRoots, "settings");
        Assert.Equal(CompareStatus.Differs, left.Status); Assert.Equal(CompareStatus.Differs, right.Status);
        Assert.Contains(vm.RowPairs, p => p.Left == left && p.Right == right);
        Assert.Equal(CompareStatus.Differs, Row(vm.LeftRoots, "bookmarks").Status);
    }

    [Fact]
    public async Task CompareIsOfferedOnlyForTwoComponentsOfTheSameKind()
    {
        using var vm = await TwoInstallations();
        Assert.False(vm.CompareCommand.CanExecute(null));
        vm.LeftSelected = Row(vm.LeftRoots, "bookmarks"); vm.RightSelected = Row(vm.RightRoots, "bookmarks");
        Assert.True(vm.CompareCommand.CanExecute(null));
        vm.LeftSelected = Row(vm.LeftRoots, "settings"); vm.RightSelected = Row(vm.RightRoots, "settings");
        Assert.True(vm.CompareCommand.CanExecute(null));
        vm.RightSelected = Row(vm.RightRoots, "bookmarks");
        Assert.False(vm.CompareCommand.CanExecute(null));                                             // different components cannot be compared
    }

    [Fact]
    public async Task ComponentsCanBeComparedOnlyAfterTheirProfilesAreAligned()
    {
        var a = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/")), CompareFixture.Prefs());
        var b = _fx.Profile("Nightly", "Profile 1", CompareFixture.Marks(("Home", "https://a.test/")), CompareFixture.Prefs());
        using var vm = new CompareWindowViewModel([a.App, b.App]);
        vm.LeftChoice = vm.RootChoices[0]; vm.RightChoice = vm.RootChoices[1];
        await Loaded(vm);
        foreach (var component in new[] { "bookmarks", "settings" })
        {
            vm.LeftSelected = Row(vm.LeftRoots, component); vm.RightSelected = Row(vm.RightRoots, component);
            Assert.False(vm.CompareCommand.CanExecute(null));
        }
        vm.LeftSelected = Row(vm.LeftRoots, "Default"); vm.RightSelected = Row(vm.RightRoots, "Profile 1");
        vm.AlignCommand.Execute(null);
        vm.LeftSelected = Row(vm.LeftRoots, "bookmarks"); vm.RightSelected = Row(vm.RightRoots, "bookmarks");
        Assert.True(vm.CompareCommand.CanExecute(null));
    }

    [Fact]
    public async Task AlignAndClearAlignmentAreOfferedOnlyWhenTheyWouldChangeSomething()
    {
        var a = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/")), CompareFixture.Prefs());
        var b = _fx.Profile("Nightly", "Profile 1", CompareFixture.Marks(("Home", "https://a.test/")), CompareFixture.Prefs());
        using var vm = new CompareWindowViewModel([a.App, b.App]);
        vm.LeftChoice = vm.RootChoices[0]; vm.RightChoice = vm.RootChoices[1];
        await Loaded(vm);
        Assert.False(vm.ClearAlignmentCommand.CanExecute(null));
        vm.LeftSelected = vm.LeftRoots[0]; vm.RightSelected = vm.RightRoots[0];                       // the installations already face each other
        Assert.False(vm.AlignCommand.CanExecute(null)); Assert.Equal("Already aligned.", vm.AlignText);
        vm.LeftSelected = Row(vm.LeftRoots, "Default"); vm.RightSelected = Row(vm.RightRoots, "Profile 1");
        Assert.True(vm.AlignCommand.CanExecute(null));
        vm.AlignCommand.Execute(null);
        Assert.False(vm.AlignCommand.CanExecute(null)); Assert.True(vm.ClearAlignmentCommand.CanExecute(null));
        vm.ClearAlignmentCommand.Execute(null);
        Assert.False(vm.ClearAlignmentCommand.CanExecute(null));
    }

    [Fact]
    public async Task ASourceShownOnOneSideCannotBeChosenOnTheOther()
    {
        var profile = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/")), CompareFixture.Prefs());
        var path = await _fx.Archive("one", profile, ["bookmarks"]);
        using var vm = new CompareWindowViewModel([profile.App]);
        vm.LeftChoice = vm.RootChoices[0];
        vm.RightChoice = vm.RootChoices[0];
        Assert.Null(vm.RightChoice); Assert.Contains("already on the left", vm.Status);

        vm.UseBackup(false, path); await WaitUntil(() => vm.Right is not null);
        var onRight = vm.RightChoice!;
        Assert.True(onRight.TakenByRight); Assert.False(onRight.TakenByLeft);
        var offered = vm.RootChoices.Count;
        vm.UseBackup(true, path);                                                                     // the same file through the file picker
        Assert.Same(vm.RootChoices[0], vm.LeftChoice); Assert.Equal(offered, vm.RootChoices.Count);
        Assert.Contains("already on the right", vm.Status);

        vm.SwapCommand.Execute(null);
        Assert.True(onRight.TakenByLeft); Assert.False(onRight.TakenByRight);
    }

    [Fact]
    public async Task TheDetailWindowsReceiveTheSelectedNodesAndWhereTheyCameFrom()
    {
        using var vm = await TwoInstallations();
        (CompareNode L, CompareNode R, string LT, string RT)? component = null, bookmarks = null;
        vm.OpenComponent = (l, r, lt, rt) => component = (l, r, lt, rt);
        vm.OpenBookmarks = (l, r, lt, rt) => bookmarks = (l, r, lt, rt);
        vm.LeftSelected = Row(vm.LeftRoots, "settings"); vm.RightSelected = Row(vm.RightRoots, "settings");
        vm.CompareCommand.Execute(null);
        Assert.Equal("settings", component!.Value.L.Category); Assert.Equal(7, component.Value.R.Leaves!.Children.Count);
        Assert.EndsWith("Settings", component.Value.LT); Assert.Contains("Default", component.Value.RT); Assert.Null(bookmarks);
        vm.LeftSelected = Row(vm.LeftRoots, "bookmarks"); vm.RightSelected = Row(vm.RightRoots, "bookmarks");
        vm.CompareCommand.Execute(null);
        Assert.NotNull(bookmarks!.Value.L.Staged);
    }

    [Fact]
    public async Task SwappingExchangesTheSidesAndKeepsWhatIsComparedTheSame()
    {
        using var vm = await TwoInstallations();
        var (left, right) = (vm.Left, vm.Right);
        vm.SwapCommand.Execute(null);
        Assert.Same(right, vm.Left); Assert.Same(left, vm.Right);
        Assert.Equal(CompareStatus.Differs, Row(vm.LeftRoots, "settings").Status);
    }

    [Fact]
    public async Task AWrongBackupPasswordIsReportedWithoutTheContentOrThePassword()
    {
        var profile = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/")));
        var path = await _fx.Archive("sealed", profile, ["bookmarks"], "right one");
        using var vm = new CompareWindowViewModel([profile.App]);
        vm.BackupPassword = "wrong one"; vm.UseBackup(true, path);
        await WaitUntil(() => !vm.IsLoading && vm.Status.Contains("could not be opened"));
        Assert.DoesNotContain("wrong one", vm.Status); Assert.Equal("", vm.BackupPassword);           // the typed password is used once and cleared
        Assert.Null(vm.Left);
        vm.BackupPassword = "right one"; vm.UseBackup(true, path);
        await WaitUntil(() => vm.Left is not null);
        Assert.Equal("", vm.BackupPassword);
    }

    [Fact]
    public async Task ClosingTheWindowDeletesTheWorkingCopies()
    {
        var vm = await TwoInstallations();
        var area = Path.GetDirectoryName(Component(vm.Left!.Root, "bookmarks").Staged!.Path)!;       // the private working area of this window
        Assert.True(Directory.Exists(area));
        vm.Dispose();
        Assert.False(Directory.Exists(area));
    }
}
