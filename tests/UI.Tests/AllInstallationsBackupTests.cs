using BraveBackup.Backup.Discovery;
using BraveBackup.UI.ViewModels;
using Xunit;

namespace BraveBackup.UI.Tests;

/// <summary>ALL INSTALLATIONS → Backup: installations are selected as a whole; a category is selectable when at least one selected installation has it.</summary>
public sealed class AllInstallationsBackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "AllInstallationsBackup_" + Guid.NewGuid().ToString("N"));

    private (BraveAppInfo App, BraveProfileInfo[] Profiles) Installation(BraveAppChannel channel, params (string Name, string[] Files)[] profiles)
    {
        var data = Path.Combine(_root, channel.ToString());
        var infos = profiles.Select(p =>
        {
            var directory = Path.Combine(data, p.Name); Directory.CreateDirectory(directory);
            foreach (var file in p.Files) File.WriteAllText(Path.Combine(directory, file), "{\"roots\":{},\"version\":1}");
            return new BraveProfileInfo(p.Name, directory, Path.Combine(directory, "Bookmarks"));
        }).ToArray();
        return (new(channel, "1.0", Path.Combine(_root, "brave"), data), infos);
    }

    private static async Task<ShellViewModel> Open(params (BraveAppInfo App, BraveProfileInfo[] Profiles)[] installations)
    {
        var shell = new ShellViewModel(() => installations.Select(i => i.App).ToArray(), app => installations.Single(i => i.App == app).Profiles, _ => new BraveProfileSummary(0, 0));
        await shell.RefreshAsync(); shell.ShowGlobalBackupCommand.Execute(null); return shell;
    }

    [Fact]
    public async Task OnlyWholeInstallationsAreSelectableAndTheirProfilesFollow()
    {
        var stable = Installation(BraveAppChannel.Stable, ("Default", ["Bookmarks"]), ("Work", ["Bookmarks"]));
        var beta = Installation(BraveAppChannel.Beta, ("Default", ["Bookmarks"]));
        using var shell = await Open(stable, beta);
        Assert.True(shell.Backup.IsBulkMode); Assert.All(shell.Installations, i => Assert.True(i.IsWholeSelection));
        Assert.Equal("Select all installations", shell.Backup.SelectAllLabel);

        var first = shell.Installations.Single(i => i.AppInfo.Channel == BraveAppChannel.Stable);
        first.IsBackupSelected = true;
        Assert.All(first.Profiles, p => Assert.True(p.IsSelected));                                        // every profile of the installation, never a subset
        Assert.False(shell.Installations.Single(i => i.AppInfo.Channel == BraveAppChannel.Beta).IsBackupSelected);
        first.Profiles[0].IsSelected = false;
        Assert.False(first.IsBackupSelected);                                                              // the whole-installation box follows its profiles

        shell.Backup.AllProfilesSelected = true;
        Assert.All(shell.Installations, i => Assert.True(i.IsBackupSelected));

        shell.ShowGlobalExportCommand.Execute(null); shell.Activate(shell.Installations[0]);
        Assert.All(shell.Installations, i => Assert.False(i.IsWholeSelection));                            // the per-profile checkboxes return outside this page
    }

    [Fact]
    public async Task ACategoryIsSelectableWhenAnySelectedInstallationHasItAndNotWhenNoneDoes()
    {
        var stable = Installation(BraveAppChannel.Stable, ("Default", ["Bookmarks", "Preferences"]));
        var beta = Installation(BraveAppChannel.Beta, ("Default", ["Bookmarks"]));
        using var shell = await Open(stable, beta);
        var options = shell.Backup.Options;
        BackupCategoryItem Item(string id) => options.Categories.Single(c => c.Id == id);

        shell.Installations.Single(i => i.AppInfo.Channel == BraveAppChannel.Beta).IsBackupSelected = true;
        Assert.True(Item("bookmarks").IsAvailable); Assert.False(Item("settings").IsAvailable);           // Beta has no Preferences
        Assert.True(Item("settings").IsShown);                                                            // still listed, just not selectable
        Assert.False(Item("sessions").IsAvailable);

        shell.Installations.Single(i => i.AppInfo.Channel == BraveAppChannel.Stable).IsBackupSelected = true;
        Assert.True(Item("settings").IsAvailable);                                                         // found in one of the two: selectable
        Assert.Contains("Backed up only where found", Item("settings").AvailabilityNote);
        Item("settings").IsSelected = true; Assert.True(Item("settings").IsSelected);
        Assert.False(Item("passwords").IsAvailable); Item("passwords").IsSelected = true; Assert.False(Item("passwords").IsSelected);

        shell.Installations.Single(i => i.AppInfo.Channel == BraveAppChannel.Stable).IsBackupSelected = false;
        Assert.False(Item("settings").IsAvailable); Assert.False(Item("settings").IsSelected);             // no selected installation has it any more
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* temp cleanup */ } }
}
