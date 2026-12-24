using BraveBackup.Application.Restore;
using BraveBackup.Backup.Compare;
using BraveBackup.Backup.Tests.Compare;
using BraveBackup.Platform.Processes;
using BraveBackup.UI.ViewModels;
using Xunit;
using static BraveBackup.UI.Tests.Compare.CompareTestSupport;

namespace BraveBackup.UI.Tests.Compare;

public sealed class LeafCompareViewModelTests : IDisposable
{
    private readonly CompareFixture _fx = new();
    private CompareWindowViewModel? _window;
    private ProcessPresence _presence = ProcessPresence.Stopped;

    public LeafCompareViewModelTests() => NoSamples();
    public void Dispose() { _window?.Dispose(); _fx.Dispose(); }

    private LeafCompareViewModel Open(CompareWindowViewModel window, string category = "settings")
    {
        _window = window;
        var (l, r, lt, rt) = OpenComponent(window, category);
        return new LeafCompareViewModel(l, r, lt, rt, Path.Combine(_fx.Root, "safety")) { Post = a => a(), ObserveBrowserState = () => _presence };
    }

    private async Task<CompareWindowViewModel> Window(Action<CompareWindowViewModel, string>? configure = null, string? sidePath = null)
    {
        var a = _fx.Profile("Stable", "Default", CompareFixture.Marks(("Home", "https://a.test/")), CompareFixture.Prefs("https://a.test/"));
        var vm = new CompareWindowViewModel([a.App]);
        vm.LeftChoice = vm.RootChoices[0];
        if (configure is null)
        {
            var b = _fx.Profile("Beta", "Default", CompareFixture.Marks(("Home", "https://a.test/")), CompareFixture.Prefs("https://b.test/"));
            vm.RootChoices.Add(new CompareRootChoice("Beta", ws => InstalledBraveSource.ForInstallation(b.App, ws)));
            vm.RightChoice = vm.RootChoices[^1];
        }
        else configure(vm, sidePath!);
        await Loaded(vm);
        return vm;
    }

    private string Prefs(string installation) => Path.Combine(_fx.Root, installation, "Default", "Preferences");

    [Fact]
    public async Task SettingsOfTwoInstalledProfilesAreComparedOneSettingPerRow()
    {
        var vm = Open(await Window());
        Assert.Equal("Settings", vm.ComponentName);
        Assert.Equal(7, vm.LeftRoots.Count); Assert.Equal(7, vm.RightRoots.Count);
        Assert.Equal(CompareStatus.Differs, Row(vm.LeftRoots, "homepage").Status);
        Assert.Equal(CompareStatus.Same, Row(vm.LeftRoots, "session.restore_on_startup").Status);
        Assert.Contains("7 items: 6 the same, 1 different", vm.Status);
        Assert.True(vm.CanCopyAny); Assert.True(vm.ShowApplyPanel); Assert.Equal("Nothing pending.", vm.PendingText);
    }

    [Fact]
    public async Task CopyingASettingIsPendingUntilApplyAndCanBeTakenBack()
    {
        var vm = Open(await Window());
        Assert.False(vm.CopyToRightCommand.CanExecute(null)); Assert.Equal("Nothing is picked on the left side.", vm.WhyNot(true));
        vm.LeftSelected = Row(vm.LeftRoots, "homepage");
        Assert.True(vm.CopyToRightCommand.CanExecute(null)); vm.CopyToRightCommand.Execute(null);
        var target = Row(vm.RightRoots, "homepage");
        Assert.Contains("· pending", target.Summary); Assert.Equal(CompareStatus.Same, target.Status);
        Assert.Equal("1 setting pending into the right profile (" + vm.RightTitle + ").", vm.PendingText);
        vm.RightSelected = Row(vm.RightRoots, "homepage_is_newtabpage");
        Assert.Contains("Pending copies already go into the right profile", vm.WhyNot(false));    // one receiving side per Apply
        vm.ClearPendingCommand.Execute(null);
        Assert.Equal("Nothing pending.", vm.PendingText); Assert.Equal(CompareStatus.Differs, Row(vm.RightRoots, "homepage").Status);
        Assert.DoesNotContain("pending", Row(vm.RightRoots, "homepage").Summary);
    }

    [Fact]
    public async Task ApplyIntoAnInstalledProfileChangesOnlyThatSettingAndRollbackRestoresTheFile()
    {
        if (!OperatingSystem.IsLinux()) return;
        var vm = Open(await Window());
        var right = Prefs("Beta"); var left = Prefs("Stable");
        var (rightBefore, leftBefore) = (File.ReadAllBytes(right), File.ReadAllBytes(left));
        vm.LeftSelected = Row(vm.LeftRoots, "homepage"); vm.CopyToRightCommand.Execute(null);

        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(RestorePhase.Completed, vm.Phase); Assert.True(vm.CanOfferRollback);
        var after = File.ReadAllText(right);
        Assert.Contains("\"homepage\":\"https://a.test/\"", after.Replace(" ", "").Replace("\n", "").Replace("\r", ""));
        Assert.Contains("\"unrelated\"", after); Assert.Contains("keep", after);                    // everything else in Preferences stays
        Assert.Equal(leftBefore, File.ReadAllBytes(left));                                          // the copy's source is never written
        Assert.Empty(vm.TargetPassword);

        vm.OfferRollbackCommand.Execute(null); await vm.RollBackCommand.ExecuteAsync(null);
        Assert.Equal(RestorePhase.Idle, vm.Phase); Assert.False(vm.IsFinished); Assert.StartsWith("Undone", vm.Message); Assert.Equal(rightBefore, File.ReadAllBytes(right));
    }

    [Fact]
    public async Task ApplyIsBlockedWhileBraveRunsAndNothingIsWritten()
    {
        if (!OperatingSystem.IsLinux()) return;
        var vm = Open(await Window()); _presence = ProcessPresence.Running;
        var before = File.ReadAllBytes(Prefs("Beta"));
        vm.LeftSelected = Row(vm.LeftRoots, "homepage"); vm.CopyToRightCommand.Execute(null);
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.NotEqual(RestorePhase.Completed, vm.Phase); Assert.NotEmpty(vm.Message);
        Assert.Equal(before, File.ReadAllBytes(Prefs("Beta")));
    }

    [Fact]
    public async Task ApplyRefusesWhenTheTargetChangedAfterTheComparison()
    {
        if (!OperatingSystem.IsLinux()) return;
        var vm = Open(await Window());
        vm.LeftSelected = Row(vm.LeftRoots, "homepage"); vm.CopyToRightCommand.Execute(null);
        File.WriteAllText(Prefs("Beta"), CompareFixture.Prefs("https://changed.test/"));            // Brave (or the user) changed the file meanwhile
        var changed = File.ReadAllBytes(Prefs("Beta"));
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal("The target's settings changed since the comparison. Close this window and compare again; nothing was written.", vm.Message);
        Assert.Equal(changed, File.ReadAllBytes(Prefs("Beta"))); Assert.Equal(RestorePhase.Idle, vm.Phase);
    }

    [Fact]
    public async Task AbortClosesWithoutWritingAnything()
    {
        var vm = Open(await Window()); var closed = false; vm.Close = () => closed = true;
        var (left, right) = (File.ReadAllBytes(Prefs("Stable")), File.ReadAllBytes(Prefs("Beta")));
        vm.LeftSelected = Row(vm.LeftRoots, "homepage"); vm.CopyToRightCommand.Execute(null);
        vm.AbortCommand.Execute(null);
        Assert.True(closed); Assert.Equal(left, File.ReadAllBytes(Prefs("Stable"))); Assert.Equal(right, File.ReadAllBytes(Prefs("Beta")));
    }

    [Fact]
    public async Task CopyingIntoABackupWritesANewFileAndKeepsTheOldOne()
    {
        var b = _fx.Profile("Beta", "Default", CompareFixture.Marks(("Home", "https://a.test/")), CompareFixture.Prefs("https://b.test/"));
        var path = await _fx.Archive("beta", b, ["bookmarks", "settings"]);
        var vm = Open(await Window((w, p) => w.UseBackup(false, p), path));
        Assert.True(vm.CanCopyAny); Assert.False(vm.NeedsTargetPassword);
        vm.LeftSelected = Row(vm.LeftRoots, "homepage"); vm.CopyToRightCommand.Execute(null);
        Assert.Contains("new file", vm.ApplyNote);

        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.True(vm.IsWrittenBack); Assert.Equal(RestorePhase.Idle, vm.Phase);
        Assert.Equal("Written into beta.bravebackup. The previous version is kept next to it as beta.bravebackup.previous.", vm.Message);
        Assert.True(File.Exists(path + ".previous"));
        Assert.Equal("https://a.test/", Setting(path, null, "homepage"));
        Assert.Equal("https://b.test/", Setting(path + ".previous", null, "homepage"));              // the old version is intact
        Assert.False(vm.ApplyCommand.CanExecute(null)); Assert.False(vm.CopyToRightCommand.CanExecute(null));
    }

    [Fact]
    public async Task AnEncryptedBackupNeedsItsPasswordAtApplyAndForgetsIt()
    {
        var b = _fx.Profile("Beta", "Default", CompareFixture.Marks(("Home", "https://a.test/")), CompareFixture.Prefs("https://b.test/"));
        var path = await _fx.Archive("sealed", b, ["bookmarks", "settings"], "open sesame");
        var vm = Open(await Window((w, p) => { w.BackupPassword = "open sesame"; w.UseBackup(false, p); }, path));
        vm.LeftSelected = Row(vm.LeftRoots, "homepage"); vm.CopyToRightCommand.Execute(null);
        Assert.True(vm.NeedsTargetPassword);

        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal("Enter the backup's password to write into it.", vm.Message); Assert.False(vm.IsWrittenBack);
        Assert.False(File.Exists(path + ".previous"));

        vm.TargetPassword = "not it"; await vm.ApplyCommand.ExecuteAsync(null);
        Assert.False(vm.IsWrittenBack); Assert.DoesNotContain("not it", vm.Message); Assert.Equal("", vm.TargetPassword);
        Assert.Equal("https://b.test/", Setting(path, "open sesame", "homepage"));                  // a wrong password changed nothing

        vm.TargetPassword = "open sesame"; await vm.ApplyCommand.ExecuteAsync(null);
        Assert.True(vm.IsWrittenBack); Assert.Equal("", vm.TargetPassword);
        Assert.Equal("https://a.test/", Setting(path, "open sesame", "homepage"));
    }

    [Fact]
    public async Task OtherComponentsAreOnlyCompared()
    {
        var left = new CompareNode(CompareNodeKind.Component, "extensions", "Extensions", "", null, "extensions", []) { Leaves = ComponentLeaves.Extensions([("a", "Ad blocker", "1.0"), ("b", "Notes", "2.0")]) };
        var right = new CompareNode(CompareNodeKind.Component, "extensions", "Extensions", "", null, "extensions", []) { Leaves = ComponentLeaves.Extensions([("a", "Ad blocker", "1.1")]) };
        await Task.CompletedTask;
        using var vm = new LeafCompareViewModel(left, right, "L", "R");
        Assert.False(vm.CanCopyAny); Assert.False(vm.ShowApplyPanel); Assert.Contains("compares only", vm.Explanation);
        Assert.Equal("Only Settings can be copied here.", vm.WhyNot(true)); Assert.False(vm.CopyToRightCommand.CanExecute(null));
        Assert.Contains("1 only left", vm.Status);
        Assert.Contains(CompareStatus.Differs, All(vm.LeftRoots).Select(i => i.Status));            // the version differs
    }

    // Reads one setting out of a backup (or its .previous copy), the way Sync & Merge would show it.
    private string Setting(string archive, string? password, string key)
    {
        if (archive.EndsWith(".previous")) { var copy = Path.Combine(_fx.Root, "previous.bravebackup"); File.Copy(archive, copy, true); archive = copy; } // a backup is opened by its extension
        using var source = ArchiveSource.Open(archive, password, _fx.Workspace);
        return Component(source.Root, "settings").Leaves!.Children.First(c => c.Key == key).Summary;
    }
}
