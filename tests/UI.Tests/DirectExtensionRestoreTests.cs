using System.Text.Json;
using BraveBackup.Application.Restore;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Extensions;
using BraveBackup.Backup.Discovery;
using BraveBackup.Backup.Restore;
using BraveBackup.Platform.Processes;
using BraveBackup.UI.ViewModels;
using Xunit;

namespace BraveBackup.UI.Tests;

/// <summary>
/// Extension Local-store restore from the Restore tab end to end: only extensions whose registered package matches the backup are offered, and of
/// those only a Local store that validates is replaced (whole directory, atomically), the rest of the profile is untouched, rollback is exact.
/// </summary>
public sealed class DirectExtensionRestoreTests : IDisposable
{
    private const string Version = "1.96.61";
    private const string Password = "synthetic-archive-key";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "DirectExt_" + Guid.NewGuid().ToString("N"));
    private ProcessPresence _presence = ProcessPresence.Stopped;

    private sealed record Setup(string Recovery, string TargetProfile, RestorePlanningViewModel Planning, RestoreExecutionViewModel Execution, RestoreProfileChoice Row);

    private static string LevelDb => Path.Combine(AppContext.BaseDirectory, "Fixtures", "TabManagerPlus", "storage", "table-and-wal");
    private static string Id(char c) => new(c, 32);
    private static string Local(string profile, char id) => Path.Combine(profile, "Local Extension Settings", Id(id));

    private (BraveAppInfo App, BraveProfileInfo Profile) CreateProfile(string folder)
    {
        var root = Path.Combine(_root, folder);
        var profile = Directory.CreateDirectory(Path.Combine(root, "Default")).FullName;
        File.WriteAllText(Path.Combine(profile, "Preferences"), "{}");
        return (new(BraveAppChannel.Stable, Version, "synthetic", root), new("Synthetic", profile, Path.Combine(profile, "Bookmarks")));
    }

    private static void WritePackage(string profile, char id)
    {
        var directory = Directory.CreateDirectory(Path.Combine(profile, "Extensions", Id(id), "10.0_0")).FullName;
        File.WriteAllText(Path.Combine(directory, "manifest.json"), JsonSerializer.Serialize(new { name = "Synthetic package", version = "10.0", manifest_version = 3 }));
        File.WriteAllText(Path.Combine(directory, "script.js"), "// X");
    }

    private static object Registration(char id) => new { location = 1, path = $"{Id(id)}/10.0_0", manifest = new { version = "10.0" } };

    private async Task<Setup> Open(Action<string>? changeTarget = null)
    {
        var source = CreateProfile("source"); var target = CreateProfile("target");
        foreach (var id in "abc")
        {
            WritePackage(source.Profile.ProfileDirectory, id); WritePackage(target.Profile.ProfileDirectory, id);
            var local = Directory.CreateDirectory(Local(source.Profile.ProfileDirectory, id)).FullName;
            foreach (var file in Directory.GetFiles(LevelDb)) File.Copy(file, Path.Combine(local, Path.GetFileName(file)));
        }
        File.WriteAllText(Path.Combine(Local(source.Profile.ProfileDirectory, 'c'), "CURRENT"), "corrupt");     // c's archived store cannot be validated
        var profile = target.Profile.ProfileDirectory;
        File.WriteAllText(Path.Combine(profile, "Secure Preferences"), JsonSerializer.Serialize(new { extensions = new { settings = "abc".ToDictionary(c => Id(c), Registration) } }));
        foreach (var (id, marker) in new[] { ('a', "first"), ('b', "second"), ('c', "leave this") })
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Local(profile, id)).FullName, "old.marker"), marker);
        Directory.CreateDirectory(Path.Combine(profile, "Sync Extension Settings", Id('a')));
        File.WriteAllText(Path.Combine(profile, "Sync Extension Settings", Id('a'), "sync.marker"), "target-sync");
        changeTarget?.Invoke(profile);

        var archive = Path.Combine(_root, "extensions.bravebackup");
        await BraveArchiveBackup.CreateAsync([new(source.App, [source.Profile])], ["extensions"], archive, Password, "balanced", [source.App.UserDataDirectory], "synthetic",
            _ => Task.FromResult(false), progress: null, cancellationToken: default, extensionOptions: new ExtensionBackupOptions { ObserveBrowserState = () => ProcessPresence.Stopped });
        var recovery = Directory.CreateDirectory(Path.Combine(_root, "recovery")).FullName;

        var planning = new RestorePlanningViewModel();
        planning.SetTargets([new RestoreTargetInstallation(target.App, [new RestoreTargetProfile(target.Profile)])]);
        planning.ObserveBrowserState = _ => _presence;
        planning.LoadInspected(BraveArchiveInspection.Read(archive, Password));
        var safety = new RestoreSafetyOptionsViewModel { UseCustomLocation = true, Folder = recovery, Password = "synthetic-safety", Confirmation = "synthetic-safety" };
        var execution = new RestoreExecutionViewModel(planning, safety, () => Password, () => { })
        {
            Post = action => action(),
            CreateSession = (a, p, items, folder, sp, token) => BraveProfileRestoreSession.Create(a, p, items, folder, sp, () => _presence, token)
        };
        var row = planning.Groups.Single().Profiles.Single();
        row.IsSelected = true; row.SelectedInstallation = Assert.Single(row.TargetInstallations); row.SelectedProfile = Assert.Single(row.TargetProfiles);
        await planning.RecheckAsync();
        return new(recovery, profile, planning, execution, row);
    }

    private static void AssertFixtureStore(string directory)
    {
        Assert.Equal(Directory.GetFiles(LevelDb).Select(Path.GetFileName).Order(), Directory.GetFiles(directory).Select(Path.GetFileName).Order());
        foreach (var file in Directory.GetFiles(LevelDb)) Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(Path.Combine(directory, Path.GetFileName(file))));
    }

    [Fact]
    public async Task RecheckOffersOnlyValidatedLocalStoresAndRestoreReplacesThemWholeThenRollbackReturnsThem()
    {
        if (!OperatingSystem.IsLinux()) return;
        var s = await Open();
        Assert.Contains("Local stores eligible for restore: 2", s.Row.ExtensionCheckResult);
        Assert.Contains("Archived Local store could not be validated", s.Row.ExtensionCheckResult);
        var choice = Assert.Single(s.Row.Categories);
        Assert.True(choice.IsSupported); Assert.False(choice.IsSelected);
        choice.IsSelected = true;

        await s.Execution.ReviewCommand.ExecuteAsync(null);
        Assert.True(s.Execution.Phase == RestorePhase.Reviewing, s.Execution.Message);
        Assert.Equal("first", File.ReadAllText(Path.Combine(Local(s.TargetProfile, 'a'), "old.marker")));        // review writes nothing
        await s.Execution.ConfirmCommand.ExecuteAsync(null);
        Assert.True(s.Execution.Phase == RestorePhase.Completed, s.Execution.Message);

        AssertFixtureStore(Local(s.TargetProfile, 'a')); AssertFixtureStore(Local(s.TargetProfile, 'b'));         // replaced as a whole: the old marker is gone
        Assert.Equal("leave this", File.ReadAllText(Path.Combine(Local(s.TargetProfile, 'c'), "old.marker")));    // not eligible: untouched
        Assert.Equal("target-sync", File.ReadAllText(Path.Combine(s.TargetProfile, "Sync Extension Settings", Id('a'), "sync.marker")));   // Sync data is never restored here

        s.Execution.OfferRollbackCommand.Execute(null);
        await s.Execution.RollBackCommand.ExecuteAsync(null);
        Assert.Equal(RestorePhase.RolledBack, s.Execution.Phase);
        Assert.Equal("first", File.ReadAllText(Path.Combine(Local(s.TargetProfile, 'a'), "old.marker")));
        Assert.Equal("second", File.ReadAllText(Path.Combine(Local(s.TargetProfile, 'b'), "old.marker")));
        Assert.Empty(Directory.EnumerateDirectories(Path.GetDirectoryName(Local(s.TargetProfile, 'a'))!, ".restore-directory-*"));
    }

    [Fact]
    public async Task AChangedRegistrationAfterReviewStopsTheRestoreAndLeavesEveryStoreAsItWas()
    {
        if (!OperatingSystem.IsLinux()) return;
        var s = await Open(); Assert.Single(s.Row.Categories).IsSelected = true;
        await s.Execution.ReviewCommand.ExecuteAsync(null);
        File.WriteAllText(Path.Combine(s.TargetProfile, "Secure Preferences"), JsonSerializer.Serialize(new { extensions = new { settings = new Dictionary<string, object>() } }));

        await s.Execution.ConfirmCommand.ExecuteAsync(null);

        Assert.NotEqual(RestorePhase.Completed, s.Execution.Phase);
        Assert.Equal("first", File.ReadAllText(Path.Combine(Local(s.TargetProfile, 'a'), "old.marker")));
        Assert.Equal("second", File.ReadAllText(Path.Combine(Local(s.TargetProfile, 'b'), "old.marker")));
    }

    [Fact]
    public async Task NothingIsOfferedWhenTheDestinationRegistersNoMatchingPackage()
    {
        if (!OperatingSystem.IsLinux()) return;
        var s = await Open(profile => File.WriteAllText(Path.Combine(profile, "Secure Preferences"), "{}"));
        Assert.False(Assert.Single(s.Row.Categories).IsSupported);
        Assert.False(s.Execution.ReviewCommand.CanExecute(null));
        Assert.Empty(Directory.GetFileSystemEntries(s.Recovery));
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* temp cleanup */ } }
}
