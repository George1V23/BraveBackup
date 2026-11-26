using BraveBackup.Application.Restore;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Discovery;
using BraveBackup.Platform.Processes;
using BraveBackup.UI.ViewModels;
using Xunit;

namespace BraveBackup.UI.Tests;

public sealed class SyncMergeViewModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SyncMergeVm_" + Guid.NewGuid().ToString("N"));
    public void Dispose() => Directory.Delete(_root, true);

    private static string Marks(params (string Name, string Url)[] items) =>
        """{"version":1,"roots":{"bookmark_bar":{"name":"Bookmarks bar","children":[""" +
        string.Join(",", items.Select(i => $$"""{"type":"url","name":"{{i.Name}}","url":"{{i.Url}}"}""")) + """]}}}""";

    private InstallationViewModel Installation(string name, params (string Directory, string Json)[] profiles)
    {
        var data = Path.Combine(_root, name); var installation = new InstallationViewModel(new(BraveAppChannel.Stable, "1", Path.Combine(_root, "brave"), data), string.Empty, _ => { });
        foreach (var (directory, json) in profiles)
        {
            var path = Path.Combine(data, directory); Directory.CreateDirectory(path); File.WriteAllText(Path.Combine(path, "Bookmarks"), json);
            installation.Profiles.Add(new ProfileSelectionViewModel(installation, new BraveProfileInfo(directory, path, Path.Combine(path, "Bookmarks")), new BraveProfileSummary(0, 0), _ => { }));
        }
        return installation;
    }

    [Fact]
    public async Task ComparesTwoProfilesReadOnlyAndExplainsTheDifferences()
    {
        var a = Installation("Stable", ("Default", Marks(("Home", "https://a.test/"), ("Only A", "https://oa.test/"))));
        var b = Installation("Beta", ("Default", Marks(("Home", "https://a.test/"), ("Only B", "https://ob.test/"))));
        var before = File.ReadAllBytes(b.Profiles[0].ProfileInfo.BookmarksPath);
        var vm = new SyncMergeViewModel(); vm.Load([a, b]);
        Assert.False(vm.CompareCommand.CanExecute(null)); Assert.Contains("Choose a source", vm.Availability);
        vm.Source = vm.Profiles[0]; vm.Target = vm.Profiles[0]; Assert.False(vm.CompareCommand.CanExecute(null)); Assert.Contains("two different", vm.Availability);
        vm.Target = vm.Profiles[1]; Assert.True(vm.CompareCommand.CanExecute(null));
        await vm.CompareCommand.ExecuteAsync(null);

        Assert.StartsWith("1 the same · 0 differ · 1 only in the source", vm.Summary);
        Assert.Contains(vm.Rows, r => r.Text.StartsWith("Only in source — Only A") && r.Text.Contains("https://oa.test/"));
        Assert.Single(vm.Rows);                                                                   // only items that need a decision are listed
        Assert.Equal(before, File.ReadAllBytes(b.Profiles[0].ProfileInfo.BookmarksPath));        // read-only
    }

    [Fact]
    public async Task AnInvalidBookmarksFileIsReportedWithoutDetails()
    {
        var a = Installation("Stable", ("Default", "{ nope"), ("Profile 1", Marks(("X", "https://x.test/"))));
        var vm = new SyncMergeViewModel(); vm.Load([a]); vm.Source = vm.Profiles[0]; vm.Target = vm.Profiles[1];
        await vm.CompareCommand.ExecuteAsync(null);
        Assert.Equal("A Bookmarks file is not valid.", vm.Summary); Assert.Empty(vm.Rows);
    }

    private (SyncMergeViewModel Vm, string TargetFile, byte[] Original) Merging(ProcessPresence presence = ProcessPresence.Stopped)
    {
        var a = Installation("Stable", ("Default", Marks(("Home", "https://a.test/"), ("Only A", "https://oa.test/"), ("Docs", "https://d.test/"))));
        var b = Installation("Beta", ("Default", Marks(("Home", "https://a.test/"), ("Docs renamed", "https://d.test/"), ("Mine", "https://mine.test/"))));
        var file = b.Profiles[0].ProfileInfo.BookmarksPath; if (OperatingSystem.IsLinux()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var vm = new SyncMergeViewModel(Path.Combine(_root, "safety")) { Post = action => action(), ObserveBrowserState = () => presence };
        vm.Load([a, b]); vm.Source = vm.Profiles[0]; vm.Target = vm.Profiles[1];
        return (vm, file, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task IdenticalDuplicateSourceBookmarksDoNotBreakMerge()
    {
        if (!OperatingSystem.IsLinux()) return;
        var a = Installation("Stable", ("Default", Marks(("Dup", "https://d.test/"), ("Dup", "https://d.test/"))));
        var b = Installation("Beta", ("Default", Marks(("Home", "https://a.test/"))));
        File.SetUnixFileMode(b.Profiles[0].ProfileInfo.BookmarksPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var vm = new SyncMergeViewModel(Path.Combine(_root, "safety")) { Post = action => action(), ObserveBrowserState = () => ProcessPresence.Stopped };
        vm.Load([a, b]); vm.Source = vm.Profiles[0]; vm.Target = vm.Profiles[1];
        await vm.CompareCommand.ExecuteAsync(null);
        await vm.MergeCommand.ExecuteAsync(null);
        Assert.Equal(RestorePhase.Completed, vm.Phase);
    }

    [Fact]
    public async Task MergesWithTheChosenResolutionsKeepsASafetyBackupAndCanBeRolledBackExactly()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (vm, file, original) = Merging();
        await vm.CompareCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Rows.Count); Assert.True(vm.MergeCommand.CanExecute(null));
        var conflict = vm.Rows.Single(r => r.Item.Kind == BookmarkDifference.Differs); conflict.Selected = conflict.Options.Single(o => o.Value == BookmarkResolution.TakeSource);
        await vm.MergeCommand.ExecuteAsync(null);

        Assert.Equal(RestorePhase.Completed, vm.Phase); Assert.True(vm.IsFinished); Assert.True(vm.CanOfferRollback);
        var merged = File.ReadAllText(file);
        Assert.Contains("https://oa.test/", merged); Assert.Contains("\"Docs\"", merged); Assert.DoesNotContain("Docs renamed", merged); Assert.Contains("https://mine.test/", merged);
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "safety"), "*.safety.backup"));

        vm.OfferRollbackCommand.Execute(null); Assert.True(vm.RollbackPromptVisible);
        await vm.RollBackCommand.ExecuteAsync(null);
        Assert.Equal(original, File.ReadAllBytes(file));                                       // exact original bytes
        vm.DoneCommand.Execute(null); Assert.Equal(RestorePhase.Idle, vm.Phase); Assert.False(vm.HasRows);
    }

    [Fact]
    public async Task ALeftOutItemIsNotWrittenAndATargetChangedSinceTheComparisonBlocksTheMerge()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (vm, file, original) = Merging();
        await vm.CompareCommand.ExecuteAsync(null);
        var add = vm.Rows.Single(r => r.Item.Kind == BookmarkDifference.OnlyInSource); add.Selected = add.Options.Single(o => o.Value == BookmarkResolution.Skip);
        await vm.MergeCommand.ExecuteAsync(null);
        Assert.Equal("Nothing to merge with these choices.", vm.Message); Assert.Equal(original, File.ReadAllBytes(file));

        File.WriteAllText(file, Marks(("Home", "https://a.test/"), ("Changed meanwhile", "https://c.test/")));
        add.Selected = add.Options.Single(o => o.Value == BookmarkResolution.Add);
        await vm.MergeCommand.ExecuteAsync(null);
        Assert.Contains("changed since the comparison", vm.Message); Assert.DoesNotContain("oa.test", File.ReadAllText(file)); Assert.False(vm.HasRows);
    }

    [Fact]
    public async Task ARunningBrowserBlocksTheMergeAndWritesNothing()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (vm, file, original) = Merging(ProcessPresence.Running);
        await vm.CompareCommand.ExecuteAsync(null);
        await vm.MergeCommand.ExecuteAsync(null);
        Assert.Contains("running", vm.Message); Assert.Equal(original, File.ReadAllBytes(file));
        Assert.False(Directory.Exists(Path.Combine(_root, "safety")) && Directory.GetFiles(Path.Combine(_root, "safety")).Length > 0);
    }

    private async Task<string> Archive(string? password)
    {
        var data = Path.Combine(_root, "archive-source"); var profile = Path.Combine(data, "Default"); Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "Bookmarks"), Marks(("Home", "https://a.test/"), ("From backup", "https://fb.test/")));
        var app = new BraveAppInfo(BraveAppChannel.Stable, "1", Path.Combine(_root, "brave"), data);
        var path = Path.Combine(_root, "out", "b.bravebackup"); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await BraveArchiveBackup.CreateAsync([new BraveBackupSelection(app, [new BraveProfileInfo("Archived", profile, Path.Combine(profile, "Bookmarks"))])], ["bookmarks"], path, password, "fast",
            [data], "fixture", _ => Task.FromResult(false), null, default);
        return path;
    }

    [Fact]
    public async Task ABackupFileIsAnotherSourceForTheSameComparisonAndMerge()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (vm, file, _) = Merging();
        vm.BackupPath = await Archive(null); vm.SourceIsBackup = true;
        await vm.OpenBackupCommand.ExecuteAsync(null);
        Assert.Contains("Backup validated", vm.BackupStatus); Assert.Equal("Archived", vm.BackupProfiles.Single().Label.Split(" › ")[1]); Assert.NotNull(vm.SelectedBackupProfile);
        await vm.CompareCommand.ExecuteAsync(null);
        Assert.Contains(vm.Rows, r => r.Text.StartsWith("Only in source — From backup"));
        await vm.MergeCommand.ExecuteAsync(null);
        Assert.Equal(RestorePhase.Completed, vm.Phase); Assert.Contains("https://fb.test/", File.ReadAllText(file)); Assert.Contains("https://mine.test/", File.ReadAllText(file));
        Assert.Contains("b.bravebackup", vm.Report);
    }

    [Fact]
    public async Task AnEncryptedBackupAsksForItsPasswordAndAWrongOneChangesNothing()
    {
        var (vm, _, _) = Merging();
        vm.BackupPath = await Archive("correct horse battery"); vm.SourceIsBackup = true;
        await vm.OpenBackupCommand.ExecuteAsync(null);
        Assert.True(vm.NeedsUnlock); Assert.Contains("password", vm.BackupStatus); Assert.Empty(vm.BackupProfiles);
        vm.BackupPassword = "wrong"; await vm.OpenBackupCommand.ExecuteAsync(null);
        Assert.Contains("Unable to open", vm.BackupStatus); Assert.Empty(vm.BackupProfiles);
        vm.BackupPassword = "correct horse battery"; await vm.OpenBackupCommand.ExecuteAsync(null);
        Assert.False(vm.NeedsUnlock); Assert.Single(vm.BackupProfiles); Assert.Equal(string.Empty, vm.BackupPassword);   // the typed password is cleared once used
        Assert.True(vm.CompareCommand.CanExecute(null));
        vm.SourceIsBackup = false; Assert.Empty(vm.Rows); Assert.False(vm.CompareCommand.CanExecute(null) && vm.Source is null);
    }
}
