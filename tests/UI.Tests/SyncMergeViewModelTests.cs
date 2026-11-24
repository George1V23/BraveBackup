using BraveBackup.Backup.Discovery;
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
        Assert.Contains(vm.Differences, d => d.StartsWith("Only in source — Only A") && d.Contains("https://oa.test/"));
        Assert.Contains(vm.Differences, d => d.StartsWith("Only in target — Only B"));
        Assert.Equal(before, File.ReadAllBytes(b.Profiles[0].ProfileInfo.BookmarksPath));        // read-only
    }

    [Fact]
    public async Task AnInvalidBookmarksFileIsReportedWithoutDetails()
    {
        var a = Installation("Stable", ("Default", "{ nope"), ("Profile 1", Marks(("X", "https://x.test/"))));
        var vm = new SyncMergeViewModel(); vm.Load([a]); vm.Source = vm.Profiles[0]; vm.Target = vm.Profiles[1];
        await vm.CompareCommand.ExecuteAsync(null);
        Assert.Equal("A Bookmarks file is not valid.", vm.Summary); Assert.Empty(vm.Differences);
    }
}
