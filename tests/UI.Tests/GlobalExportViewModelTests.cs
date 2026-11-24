using BraveBackup.Backup.Discovery;
using BraveBackup.UI.ViewModels;
using Xunit;

namespace BraveBackup.UI.Tests;

public sealed class GlobalExportViewModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "GlobalExportVm_" + Guid.NewGuid().ToString("N"));
    public void Dispose() => Directory.Delete(_root, true);

    private InstallationViewModel Installation(string name, params string[] profiles)
    {
        var data = Path.Combine(_root, name); var app = new BraveAppInfo(BraveAppChannel.Stable, "1", Path.Combine(_root, "brave"), data);
        var installation = new InstallationViewModel(app, string.Empty, _ => { });
        foreach (var directory in profiles)
        {
            var path = Path.Combine(data, directory); Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "Bookmarks"), File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Bookmarks.sample.json")));
            installation.Profiles.Add(new ProfileSelectionViewModel(installation, new BraveProfileInfo(directory, path, Path.Combine(path, "Bookmarks")), new BraveProfileSummary(0, 0), _ => { }));
        }
        return installation;
    }

    [Fact]
    public async Task ExportsOnlyChosenProfilesToTheFolderAndKeepsChoicesAcrossReload()
    {
        var a = Installation("Stable", "Default", "Profile 1"); var b = Installation("Beta", "Default");
        var vm = new GlobalExportViewModel { Folder = Path.Combine(_root, "out") };
        vm.Load([a, b]);
        Assert.Equal(3, vm.Rows.Count); Assert.False(vm.ExportCommand.CanExecute(null)); Assert.Contains("Choose at least one profile", vm.Availability);
        vm.Rows[0].IsSelected = true; vm.Rows[2].IsSelected = true;
        vm.Load([a, b]);                                                                     // a refresh keeps the choices
        Assert.Equal(new[] { true, false, true }, vm.Rows.Select(r => r.IsSelected).ToArray());
        vm.BookmarksHtml = false; Assert.False(vm.ExportCommand.CanExecute(null)); Assert.Contains("kind of export", vm.Availability);
        vm.BookmarksJson = true;
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Equal("2 saved, 0 skipped, 0 failed.", vm.Status); Assert.Equal(2, vm.Results.Count); Assert.True(vm.HasResults);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_root, "out"), "*bookmarks*.json").Length);

        await vm.ExportCommand.ExecuteAsync(null);                                           // same files again: skipped, not replaced
        Assert.Equal("0 saved, 2 skipped, 0 failed.", vm.Status);
    }

    [Fact]
    public async Task AFolderInsideBrowserDataIsExplainedAndWritesNothing()
    {
        var a = Installation("Stable", "Default");
        var vm = new GlobalExportViewModel { Folder = Path.Combine(a.AppInfo.UserDataDirectory, "exports") };
        vm.Load([a]); vm.Rows[0].IsSelected = true;
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Contains("outside Brave's data folders", vm.Status); Assert.False(Directory.Exists(vm.Folder));
    }
}
