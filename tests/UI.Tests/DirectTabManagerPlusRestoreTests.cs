using System.Text.Json;
using BraveBackup.Application.Restore;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Extensions;
using BraveBackup.Backup.Categories.Sessions;
using BraveBackup.Backup.Categories.TabManagerPlus;
using BraveBackup.Backup.Discovery;
using BraveBackup.Backup.Restore;
using BraveBackup.Extensions.TabManagerPlus;
using BraveBackup.Extensions.TabManagerPlus.Storage;
using BraveBackup.Platform.Processes;
using BraveBackup.UI.ViewModels;
using Xunit;

namespace BraveBackup.UI.Tests;

/// <summary>
/// Tab Manager Plus saved windows restored from the Restore tab, end to end on synthetic stores: Recheck, restore into the extension's Local store,
/// rollback to the exact original files, refusal when the package or store changed after review, and the overlap rule with the Extensions category.
/// </summary>
public sealed class DirectTabManagerPlusRestoreTests : IDisposable
{
    private const string ArchivePassword = "synthetic-archive-key";
    private const string ExtensionId = SavedWindows.OfficialExtensionId;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "DirectTmp_" + Guid.NewGuid().ToString("N"));
    private ProcessPresence _presence = ProcessPresence.Stopped;

    private sealed record Setup(string Recovery, BraveAppInfo App, BraveProfileInfo Target, RestorePlanningViewModel Planning, RestoreExecutionViewModel Execution, RestoreProfileChoice Row);

    private BraveAppInfo Installation(string name) => new(BraveAppChannel.Stable, "1.96.61", "synthetic", Path.Combine(_root, name));
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "TabManagerPlus", "storage", name);
    private static string Store(BraveProfileInfo p) => Path.Combine(p.ProfileDirectory, "Local Extension Settings", ExtensionId);
    private static string Package(BraveProfileInfo p) => Path.Combine(p.ProfileDirectory, "Extensions", ExtensionId, "7.0.0_0");

    private static BraveProfileInfo Profile(BraveAppInfo app, string name, string fixture)
    {
        var path = Path.Combine(app.UserDataDirectory, name);
        var profile = new BraveProfileInfo(name, path, Path.Combine(path, "Bookmarks"));
        Directory.CreateDirectory(Package(profile));
        File.WriteAllText(Path.Combine(Package(profile), "manifest.json"), """{"name":"Synthetic","version":"7.0.0","manifest_version":3}""");
        var registration = new Dictionary<string, object> { [ExtensionId] = new { location = 1, path = ExtensionId + "/7.0.0_0", manifest = new { version = "7.0.0" } } };
        File.WriteAllText(Path.Combine(path, "Preferences"), JsonSerializer.Serialize(new { extensions = new { settings = registration } }));
        Directory.CreateDirectory(Store(profile));
        foreach (var file in Directory.GetFiles(Fixture(fixture))) File.Copy(file, Path.Combine(Store(profile), Path.GetFileName(file)));
        return profile;
    }

    private static Dictionary<string, byte[]> ReadStore(string directory) =>
        Directory.GetFiles(directory).ToDictionary(Path.GetFileName, File.ReadAllBytes, StringComparer.Ordinal)!;

    private async Task<Setup> Open(bool includeExtensions = false, Action<BraveProfileInfo>? prepare = null)
    {
        var source = Installation("source"); var target = Installation("target");
        var sourceProfile = Profile(source, "Default", "table-and-wal");
        var targetProfile = Profile(target, "Default", "empty");
        prepare?.Invoke(targetProfile);
        var archive = Path.Combine(_root, "saved-windows.bravebackup");
        var recovery = Directory.CreateDirectory(Path.Combine(_root, "recovery")).FullName;
        await BraveArchiveBackup.CreateAsync([new(source, [sourceProfile])], includeExtensions ? ["extensions", "tabmanagerplus"] : ["tabmanagerplus"], archive, ArchivePassword,
            "balanced", [source.UserDataDirectory], "synthetic", _ => Task.FromResult(false), null, default,
            new ExtensionBackupOptions { ObserveBrowserState = () => ProcessPresence.Stopped }, new SessionBackupOptions(),
            new TabManagerPlusBackupOptions { ObserveBrowserState = () => ProcessPresence.Stopped });

        var planning = new RestorePlanningViewModel();
        planning.SetTargets([new RestoreTargetInstallation(target, [new RestoreTargetProfile(targetProfile)])]);
        planning.ObserveBrowserState = _ => _presence;
        planning.LoadInspected(BraveArchiveInspection.Read(archive, ArchivePassword));
        var safety = new RestoreSafetyOptionsViewModel { UseCustomLocation = true, Folder = recovery, Password = "synthetic-safety", Confirmation = "synthetic-safety" };
        var execution = new RestoreExecutionViewModel(planning, safety, () => ArchivePassword, () => { })
        {
            Post = action => action(),
            CreateSession = (a, p, items, folder, sp, token) => BraveProfileRestoreSession.Create(a, p, items, folder, sp, () => _presence, token)
        };
        var row = planning.Groups.Single().Profiles.Single();
        row.IsSelected = true; row.SelectedInstallation = Assert.Single(row.TargetInstallations); row.SelectedProfile = row.TargetProfiles[0];
        await planning.RecheckAsync();
        return new(recovery, target, targetProfile, planning, execution, row);
    }

    [Fact]
    public async Task RestoreAddsTheSavedWindowsToTheStoreKeepsEveryOriginalFileAndRollbackRestoresThemExactly()
    {
        if (!OperatingSystem.IsLinux()) return;
        var s = await Open();
        var original = ReadStore(Store(s.Target));
        var choice = s.Row.Categories.Single(c => c.Id == "tabmanagerplus");
        Assert.True(choice.IsSupported, s.Row.TabManagerPlusCheckResult); Assert.False(choice.IsSelected);
        choice.IsSelected = true;
        Assert.Empty(Directory.GetFileSystemEntries(s.Recovery));

        await s.Execution.ReviewCommand.ExecuteAsync(null);
        Assert.True(s.Execution.Phase == RestorePhase.Reviewing, s.Execution.Message);
        Assert.Equal(original.Count, ReadStore(Store(s.Target)).Count);                               // review writes nothing
        await s.Execution.ConfirmCommand.ExecuteAsync(null);
        Assert.True(s.Execution.Phase == RestorePhase.Completed, s.Execution.Message);

        var restored = ReadStore(Store(s.Target));
        Assert.EndsWith(".log", Assert.Single(restored.Keys.Except(original.Keys)));                   // one new recovery log, nothing else added
        foreach (var (name, bytes) in original) Assert.Equal(bytes, restored[name]);                    // every original file untouched
        var windows = SavedWindows.Parse(OfflineLevelDb.ReadValue(restored.ToDictionary(p => p.Key, p => (ReadOnlyMemory<byte>)p.Value), "sessions")!, SavedWindows.SupportedVersion);
        Assert.Single(windows.Windows);

        s.Execution.OfferRollbackCommand.Execute(null);
        await s.Execution.RollBackCommand.ExecuteAsync(null);
        Assert.Equal(RestorePhase.RolledBack, s.Execution.Phase);
        var after = ReadStore(Store(s.Target));
        Assert.Equal(original.Count, after.Count);
        foreach (var (name, bytes) in original) Assert.Equal(bytes, after[name]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConfirmRefusesAChangedPackageOrStoreAfterReview(bool packageChanged)
    {
        if (!OperatingSystem.IsLinux()) return;
        var s = await Open(); s.Row.Categories.Single(c => c.Id == "tabmanagerplus").IsSelected = true;
        await s.Execution.ReviewCommand.ExecuteAsync(null);
        File.WriteAllText(packageChanged ? Path.Combine(Package(s.Target), "changed.js") : Path.Combine(Store(s.Target), "LOG"), "synthetic change");
        var before = ReadStore(Store(s.Target));

        await s.Execution.ConfirmCommand.ExecuteAsync(null);

        Assert.NotEqual(RestorePhase.Completed, s.Execution.Phase);
        var after = ReadStore(Store(s.Target));
        Assert.Equal(before.Keys.Order(), after.Keys.Order());                                          // nothing added or removed
        foreach (var (name, bytes) in before) Assert.Equal(bytes, after[name]);
    }

    [Theory]
    [InlineData("registration")]
    [InlineData("temporary file")]
    [InlineData("running")]
    public async Task RecheckKeepsUnsupportedDestinationsUnavailable(string problem)
    {
        if (!OperatingSystem.IsLinux()) return;
        if (problem == "running") _presence = ProcessPresence.Running;
        var s = await Open(prepare: target =>
        {
            if (problem == "registration") File.WriteAllText(Path.Combine(target.ProfileDirectory, "Preferences"), "{}");
            if (problem == "temporary file") File.WriteAllText(Path.Combine(Store(target), "000012.dbtmp"), "");
        });
        Assert.False(Assert.Single(s.Row.Categories).IsSupported);
        if (problem == "running") Assert.Contains("Close Brave", s.Row.CheckResult);
        else Assert.Contains("Unable to verify", s.Row.TabManagerPlusCheckResult);
        Assert.False(s.Execution.ReviewCommand.CanExecute(null));
        Assert.Empty(Directory.GetFileSystemEntries(s.Recovery));
    }

    [Fact]
    public async Task ExtensionsAndTabManagerPlusCannotBothReplaceTheSameLocalStore()
    {
        if (!OperatingSystem.IsLinux()) return;
        var s = await Open(includeExtensions: true);
        var extensions = s.Row.Categories.Single(c => c.Id == "extensions");
        Assert.True(extensions.IsSupported, s.Row.ExtensionCheckResult);
        extensions.IsSelected = true; s.Row.Categories.Single(c => c.Id == "tabmanagerplus").IsSelected = true;

        Assert.Contains("same Local store", s.Planning.Availability);
        Assert.False(s.Execution.ReviewCommand.CanExecute(null));
        Assert.Empty(Directory.GetFileSystemEntries(s.Recovery));
        extensions.IsSelected = false;
        Assert.Equal(AvailabilityReady, s.Planning.Availability);
    }
    private const string AvailabilityReady = RestorePlanningViewModel.ReadyText;

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* temp cleanup */ } }
}
