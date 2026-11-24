using BraveBackup.Backup.Discovery;
using BraveBackup.UI.ViewModels;
using Xunit;

namespace BraveBackup.UI.Tests;

public sealed class ProfileExportsViewModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ProfileExports_" + Guid.NewGuid().ToString("N"));
    private const string Id = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    public void Dispose() => Directory.Delete(_root, true);

    private (BraveAppInfo App, BraveProfileInfo Profile) Profile()
    {
        var data = Path.Combine(_root, "data"); var profile = Path.Combine(data, "Default");
        Directory.CreateDirectory(Path.Combine(profile, "Extensions", Id, "1.0_0"));
        File.WriteAllText(Path.Combine(profile, "Extensions", Id, "1.0_0", "manifest.json"), """{"manifest_version":3,"name":"Tool","version":"1.0","update_url":"https://clients2.google.com/service/update2/crx"}""");
        return (new(BraveAppChannel.Stable, "fixture", Path.Combine(_root, "brave"), data), new("Profile", profile, Path.Combine(profile, "Bookmarks")));
    }

    [Fact]
    public async Task ListsExtensionsOnlyForAChosenNewFileAndNothingWithoutAProfile()
    {
        var vm = new ProfileExportsViewModel(); var path = Path.Combine(_root, "out", "list.txt"); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string? offered = null; vm.PickDestination = (name, extension) => { offered = name + "|" + extension; return Task.FromResult<string?>(path); };
        Assert.False(vm.ExportExtensionsListCommand.CanExecute(null));                         // no profile selected yet
        var (app, profile) = Profile(); vm.SetContext(app, profile);
        Assert.True(vm.ExportExtensionsListCommand.CanExecute(null));
        await vm.ExportExtensionsListCommand.ExecuteAsync(null);
        Assert.EndsWith("|txt", offered); Assert.Contains("Listed 1 extension", vm.Status);
        Assert.Contains("chromewebstore.google.com/detail/" + Id, File.ReadAllText(path));

        await vm.ExportExtensionsListCommand.ExecuteAsync(null);                               // same file again: refused, not replaced
        Assert.Contains("already exists", vm.Status);
        vm.PickDestination = (_, _) => Task.FromResult<string?>(null);                          // user cancels the picker
        vm.SetContext(app, profile with { }); await vm.ExportExtensionsZipCommand.ExecuteAsync(null);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task ZipExportReportsTheUnpackedLoadingCaveat()
    {
        var vm = new ProfileExportsViewModel(); var path = Path.Combine(_root, "out", "x.zip"); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        vm.PickDestination = (_, _) => Task.FromResult<string?>(path);
        var (app, profile) = Profile(); vm.SetContext(app, profile);
        await vm.ExportExtensionsZipCommand.ExecuteAsync(null);
        Assert.Contains("Load unpacked", vm.Status); Assert.Contains("new ID", vm.Status); Assert.True(File.Exists(path));
    }
}
