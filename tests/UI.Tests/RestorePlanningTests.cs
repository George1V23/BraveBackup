using BraveBackup.Platform;
using BraveBackup.UI.ViewModels;
using Xunit;
using BraveBackup.Core.Archive;
using BraveBackup.Platform.Processes;
using BraveBackup.Backup.Discovery;
using BraveBackup.Backup.Restore;

namespace BraveBackup.UI.Tests;

public sealed class RestorePlanningTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "RestorePlanning_" + Guid.NewGuid().ToString("N"));
    private string Source => Path.Combine(_root, "source.bravebackup");
    private RestoreTargetInstallation Target(string installation, string profile = "Default")
    {
        var data = Path.Combine(_root, installation); var directory = Path.Combine(data, profile);
        Directory.CreateDirectory(directory);
        return new(new(BraveAppChannel.Stable, "1.102.13", "synthetic", data),
            [new(new("Same name", directory, Path.Combine(directory, "Bookmarks")))]);
    }
    private static ArchiveManifest Manifest() => new("BraveBackupArchive", 2, Guid.NewGuid(), DateTimeOffset.UtcNow,
        "synthetic", ["bookmarks-v1", "settings-v1"], "balanced",
        [new(Guid.NewGuid(), "Brave", "Stable", "1.102.13", Enumerable.Range(0, 2).Select(_ => new ArchiveProfile(
            Guid.NewGuid(), "Same name", "Default", [new("bookmarks", 1, []), new("settings", 1, [])])).ToArray())]);
    private RestorePlanningViewModel Create()
    {
        var planning = new RestorePlanningViewModel(); planning.SetTargets([Target("browser-a"), Target("browser-b")]);
        File.WriteAllText(Source, "synthetic archive metadata source"); planning.Load(Manifest(), Source); return planning;
    }

    private static ArchiveManifest TwoInstallations() => new("BraveBackupArchive", 2, Guid.NewGuid(), DateTimeOffset.UtcNow,
        "synthetic", ["bookmarks-v1", "settings-v1"], "balanced",
        [Installation("Stable", "Work"), Installation("Beta", "Play")]);
    private static ArchiveInstallation Installation(string channel, string profile) => new(Guid.NewGuid(), "Brave", channel, "1.102.13",
        [new ArchiveProfile(Guid.NewGuid(), profile, "Default", [new("bookmarks", 1, []), new("settings", 1, [])])]);
    private RestorePlanningViewModel CreateWith(ArchiveManifest manifest, params RestoreTargetInstallation[] targets)
    {
        var planning = new RestorePlanningViewModel(); planning.SetTargets(targets);
        Directory.CreateDirectory(_root); File.WriteAllText(Source, "synthetic archive metadata source"); planning.Load(manifest, Source); return planning;
    }

    private static ArchiveManifest WithPayloads(bool settingsPayload) => new("BraveBackupArchive", 2, Guid.NewGuid(), DateTimeOffset.UtcNow,
        "synthetic", ["bookmarks-v1", "settings-v1"], "balanced",
        [new(Guid.NewGuid(), "Brave", "Stable", "1.102.13", [new ArchiveProfile(Guid.NewGuid(), "Work", "Default",
        [
            new("bookmarks", 1, [new ArchiveFile("b/source.json", "native-source", 10, new string('a', 64))]),
            new("settings", 1, settingsPayload ? [new ArchiveFile("s/allowlisted-v1.json", "portable-settings", 10, new string('b', 64))] : [])
        ])])]);

    [Fact]
    public void SettingsAreRestorableOnlyWhenTheBackupHoldsTheirPayload()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var with = CreateWith(WithPayloads(true), Target("a")); var settings = with.Groups[0].Profiles[0].Categories.Single(c => c.Id == "settings");
        Assert.True(settings.IsSupported); Assert.Contains("seven backed-up settings", settings.SupportReason);
        settings.IsSelected = true; Assert.True(settings.IsSelected);
        using var without = CreateWith(WithPayloads(false), Target("b")); var missing = without.Groups[0].Profiles[0].Categories.Single(c => c.Id == "settings");
        Assert.False(missing.IsSupported); Assert.Contains("no restorable settings payload", missing.SupportReason);
        missing.IsSelected = true; Assert.False(missing.IsSelected);
    }

    [Fact]
    public void ExtensionsAreRestorableOnlyWhenTheBackupHoldsTheirInventory()
    {
        if (!OperatingSystem.IsLinux()) return;
        ArchiveManifest Manifest(bool inventory) => new("BraveBackupArchive", 3, Guid.NewGuid(), DateTimeOffset.UtcNow, "synthetic", ["bookmarks-v1", "extensions-v1"], "balanced",
            [new(Guid.NewGuid(), "Brave", "Stable", "1.102.13", [new ArchiveProfile(Guid.NewGuid(), "Work", "Default",
            [new("extensions", 1, inventory ? [new ArchiveFile("e/inventory-v1.json", "extension-inventory", 10, new string('c', 64))] : [])])])]);
        using var with = CreateWith(Manifest(true), Target("a")); var row = with.Groups[0].Profiles[0].Categories.Single(c => c.Id == "extensions");
        Assert.True(row.IsSupported); Assert.Contains("already installed", row.SupportReason); Assert.Contains("package files are not restored", row.SupportReason);
        using var without = CreateWith(Manifest(false), Target("b")); Assert.False(without.Groups[0].Profiles[0].Categories.Single(c => c.Id == "extensions").IsSupported);
    }

    [Fact]
    public void SavedWindowsAreOfferedForExportNotSelectableForTheEngine()
    {
        ArchiveManifest Manifest(bool payload) => new("BraveBackupArchive", 5, Guid.NewGuid(), DateTimeOffset.UtcNow, "synthetic", ["bookmarks-v1", "tabmanagerplus-v1"], "balanced",
            [new(Guid.NewGuid(), "Brave", "Stable", "1.102.13", [new ArchiveProfile(Guid.NewGuid(), "Work", "Default",
            [new("tabmanagerplus", 1, payload ? [new ArchiveFile("t/saved-windows-v1.json", "portable-extension-windows", 10, new string('d', 64))] : [])])])]);
        using var with = CreateWith(Manifest(true), Target("a")); var profile = with.Groups[0].Profiles[0];
        var row = profile.Categories.Single(c => c.Id == "tabmanagerplus");
        Assert.False(row.IsSupported); Assert.True(row.HasPayload); Assert.Contains("Export saved windows file", row.SupportReason);
        Assert.Empty(with.SavedWindowSources); profile.IsSelected = true; Assert.Same(profile, Assert.Single(with.SavedWindowSources));
        using var without = CreateWith(Manifest(false), Target("b")); without.Groups[0].Profiles[0].IsSelected = true; Assert.Empty(without.SavedWindowSources);
    }

    [Fact]
    public void SessionsAreOfferedAsABookmarksExportNotSelectableForTheEngine()
    {
        ArchiveManifest Manifest(bool payload) => new("BraveBackupArchive", 4, Guid.NewGuid(), DateTimeOffset.UtcNow, "synthetic", ["bookmarks-v1", "sessions-v1"], "balanced",
            [new(Guid.NewGuid(), "Brave", "Stable", "1.102.13", [new ArchiveProfile(Guid.NewGuid(), "Work", "Default",
            [new("sessions", 1, payload ? [new ArchiveFile("s/portable-v1.json", "portable-session", 10, new string('e', 64))] : [])])])]);
        using var with = CreateWith(Manifest(true), Target("a")); var profile = with.Groups[0].Profiles[0];
        var row = profile.Categories.Single(c => c.Id == "sessions");
        Assert.False(row.IsSupported); Assert.True(row.HasSessionPayload); Assert.Contains("Export tabs as bookmarks file", row.SupportReason);
        Assert.Empty(with.SessionSources); profile.IsSelected = true; Assert.Same(profile, Assert.Single(with.SessionSources));
        using var without = CreateWith(Manifest(false), Target("b")); without.Groups[0].Profiles[0].IsSelected = true; Assert.Empty(without.SessionSources);
    }

    [Fact]
    public void ProtectedPasswordsAreOfferedAsACsvExportNotSelectableForTheEngine()
    {
        ArchiveManifest Manifest(string role) => new("BraveBackupArchive", 6, Guid.NewGuid(), DateTimeOffset.UtcNow, "synthetic", ["bookmarks-v1", "passwords-v1"], "balanced",
            [new(Guid.NewGuid(), "Brave", "Stable", "1.102.13", [new ArchiveProfile(Guid.NewGuid(), "Work", "Default",
            [new("passwords", 1, [new ArchiveFile("p/portable-v1.bin", role, 10, new string('f', 64))])])])]);
        using var with = CreateWith(Manifest("portable-passwords"), Target("a")); var profile = with.Groups[0].Profiles[0];
        var row = profile.Categories.Single(c => c.Id == "passwords");
        Assert.False(row.IsSupported); Assert.True(row.HasPasswordPayload); Assert.Contains("Export passwords as CSV", row.SupportReason);
        Assert.Empty(with.PasswordSources); profile.IsSelected = true; Assert.Same(profile, Assert.Single(with.PasswordSources));
        using var csv = CreateWith(Manifest("plaintext-password-csv"), Target("b")); csv.Groups[0].Profiles[0].IsSelected = true;
        Assert.Empty(csv.PasswordSources);                                                     // CSV and raw backups have no decodable payload to export
    }

    [Fact]
    public async Task TheFrozenSelectionCarriesTheTickedCategoriesInArchiveOrder()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var planning = CreateWith(WithPayloads(true), Target("a")); var row = planning.Groups[0].Profiles[0];
        row.IsSelected = true; row.SelectedProfile = row.TargetProfiles[0];
        row.Categories.Single(c => c.Id == "settings").IsSelected = true;
        planning.ObserveBrowserState = _ => ProcessPresence.Stopped; await planning.RecheckAsync();
        var settingsOnly = Assert.Single(planning.FreezeSelection()); Assert.Equal(["settings"], settingsOnly.EffectiveCategories);
        row.SelectAllSupportedCommand.Execute(null); await planning.RecheckAsync();
        var both = Assert.Single(planning.FreezeSelection()); Assert.Equal(["bookmarks", "settings"], both.EffectiveCategories);
        Assert.Contains("bookmarks, settings", planning.Overview);
        row.ClearCategoriesCommand.Execute(null); await planning.RecheckAsync();
        Assert.Empty(planning.FreezeSelection());
    }

    [Fact]
    public void ASingleDestinationInstallationIsPreselectedForEveryProfile()
    {
        using var planning = CreateWith(Manifest(), Target("browser-a"));
        Assert.Equal(planning.Groups.Single().Profiles[0].TargetInstallations.Single().Name, planning.DestinationInstallationName);
        Assert.All(planning.Groups.Single().Profiles, row =>
        {
            Assert.Same(row.TargetInstallations.Single(), row.SelectedInstallation);
            Assert.Single(row.TargetProfiles); // choices are limited to the selected installation's profiles
        });
    }

    [Fact]
    public void WithoutAnActiveInstallationThereIsNothingToRestoreInto()
    {
        using var planning = CreateWith(Manifest());
        Assert.Equal(string.Empty, planning.DestinationInstallationName);
        Assert.All(planning.Groups.Single().Profiles, row => Assert.Null(row.SelectedInstallation));
    }

    [Fact]
    public void ABackupWithOneInstallationNeedsNoChoice()
    {
        using var planning = CreateWith(Manifest(), Target("browser-a"));
        Assert.False(planning.HasMultipleGroups);
        Assert.Same(planning.Groups.Single(), planning.VisibleGroups.Single());
    }

    [Fact]
    public void ABackupWithSeveralInstallationsShowsOneAtATimeAndSwitchingDeselectsTheRest()
    {
        using var planning = CreateWith(TwoInstallations(), Target("browser-a"));
        Assert.True(planning.HasMultipleGroups);
        Assert.Same(planning.Groups[0], planning.SelectedGroup);
        Assert.Same(planning.Groups[0], planning.VisibleGroups.Single());
        planning.Groups[0].Profiles[0].IsSelected = true;
        planning.SelectedGroup = planning.Groups[1];
        Assert.Same(planning.Groups[1], planning.VisibleGroups.Single());
        Assert.False(planning.Groups[0].Profiles[0].IsSelected); // a selection never survives in a hidden installation
        planning.Groups[1].Profiles[0].IsSelected = true;
        Assert.True(planning.Groups[1].Profiles[0].IsSelected);
    }

    [Fact]
    public void InitiallyUnselectedSourcesAndUnsupportedCategoriesStayIndependent()
    {
        using var planning = Create(); var rows = planning.Groups.Single().Profiles;
        Assert.All(rows, row => { Assert.False(row.IsSelected); Assert.Null(row.SelectedInstallation); Assert.Null(row.SelectedProfile); });
        planning.SelectAllProfilesCommand.Execute(null); Assert.All(rows, row => Assert.True(row.IsSelected));
        Assert.NotEqual(rows[0].SourceId, rows[1].SourceId);
        foreach (var category in rows[0].Categories)
        { Assert.False(category.IsSupported); category.IsSelected = true; Assert.False(category.IsSelected); Assert.NotEmpty(category.SupportReason); }
        rows[0].SelectAllSupportedCommand.Execute(null); Assert.All(rows[0].Categories, category => Assert.False(category.IsSelected));
        planning.ClearProfilesCommand.Execute(null); Assert.All(rows, row => Assert.False(row.IsSelected));
    }

    [Fact]
    public void ExplicitMappingShowsFullPathAndInstallationChangeClearsProfile()
    {
        using var planning = Create(); var row = planning.Groups[0].Profiles[0]; row.IsSelected = true;
        row.SelectedInstallation = row.TargetInstallations[0]; Assert.Null(row.SelectedProfile);
        row.SelectedProfile = row.TargetProfiles[0]; Assert.Equal(row.SelectedProfile.FullPath, row.DestinationPath);
        Assert.Contains(row.DestinationPath, planning.PlanSummary); Assert.Contains("None of the selected profiles", planning.Availability);
        row.SelectedInstallation = row.TargetInstallations[1]; Assert.Null(row.SelectedProfile);
        Assert.Contains("Choose a destination", planning.Availability);
    }

    [Fact]
    public void DuplicateNormalizedTargetsAndForeignProfileMappingsAreRejected()
    {
        using var planning = Create(); var rows = planning.Groups[0].Profiles;
        foreach (var row in rows) { row.IsSelected = true; row.SelectedInstallation = row.TargetInstallations[0]; row.SelectedProfile = row.TargetProfiles[0]; }
        Assert.Contains("same destination", planning.Availability);
        var alias = Target("browser-a", "sub/../Default");
        planning.SetTargets([Target("browser-a"), alias]); rows = planning.Groups[0].Profiles;
        for (var index = 0; index < rows.Length; index++)
        { rows[index].IsSelected = true; rows[index].SelectedInstallation = rows[index].TargetInstallations[index]; rows[index].SelectedProfile = rows[index].TargetProfiles[0]; }
        Assert.Contains("same destination", planning.Availability);
        rows[1].SelectedProfile = Target("foreign").Profiles[0]; Assert.Contains("no longer part", planning.Availability);
    }

    [Theory]
    [InlineData(ProcessPresence.Stopped, "Closed")]
    [InlineData(ProcessPresence.Running, "Running")]
    [InlineData(ProcessPresence.Unknown, "Unable to verify")]
    public async Task RecheckReportsRealObservationWithoutWrites(ProcessPresence state, string label)
    {
        using var planning = Create(); var row = planning.Groups[0].Profiles[0];
        row.IsSelected = true; row.SelectedInstallation = row.TargetInstallations[0]; row.SelectedProfile = row.TargetProfiles[0];
        var before = Directory.GetFiles(_root, "*", SearchOption.AllDirectories).ToDictionary(p => p, File.ReadAllBytes);
        planning.ObserveBrowserState = _ => state; await planning.RecheckAsync();
        Assert.Contains(label, row.CheckResult); Assert.Contains(label, planning.PlanSummary);
        Assert.Contains("None of the selected profiles", planning.Availability);
        foreach (var file in before) Assert.Equal(file.Value, File.ReadAllBytes(file.Key));
        Assert.Equal(before.Count, Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task UnsafeOrMissingDestinationAndObserverFailuresStayBlocked()
    {
        using var planning = Create(); var row = planning.Groups[0].Profiles[0];
        row.IsSelected = true; row.SelectedInstallation = row.TargetInstallations[0]; row.SelectedProfile = row.TargetProfiles[0];
        planning.ObserveBrowserState = _ => throw new InvalidOperationException("secret error detail");
        await planning.RecheckAsync(); Assert.Contains("Unable to verify", row.CheckResult); Assert.DoesNotContain("secret", row.CheckResult);
        Directory.Delete(row.SelectedProfile.FullPath); await planning.RecheckAsync(); Assert.Contains("Unable to verify", row.CheckResult);
    }

    [Fact]
    public void GuardRejectsForeignProfilesSourceOverlapAndLinkedDirectories()
    {
        var target = Target("browser"); var profile = target.Profiles[0].Info;
        Assert.Equal(Path.GetFullPath(profile.ProfileDirectory), BraveRestoreTargetGuard.Validate(target.Info, profile, Source));
        Assert.Throws<InvalidDataException>(() => BraveRestoreTargetGuard.Validate(target.Info, Target("foreign").Profiles[0].Info, Source));
        Assert.Throws<InvalidDataException>(() => BraveRestoreTargetGuard.Validate(target.Info, profile, Path.Combine(target.Info.UserDataDirectory, "source.bravebackup")));
        if (OperatingSystem.IsLinux())
        {
            var linked = Path.Combine(target.Info.UserDataDirectory, "Linked"); Directory.CreateSymbolicLink(linked, profile.ProfileDirectory);
            Assert.Throws<InvalidDataException>(() => BraveRestoreTargetGuard.Validate(target.Info, new("Linked", linked, "unused"), Source));
        }
    }

    [Fact]
    public async Task RediscoveryAndLateRechecksCannotRepopulateOldMappings()
    {
        using var planning = Create(); var row = planning.Groups[0].Profiles[0];
        row.IsSelected = true; row.SelectedInstallation = row.TargetInstallations[0]; row.SelectedProfile = row.TargetProfiles[0];
        var entered = new TaskCompletionSource(); using var release = new ManualResetEventSlim();
        planning.ObserveBrowserState = _ => { entered.SetResult(); release.Wait(TimeSpan.FromSeconds(10)); return ProcessPresence.Stopped; };
        var checking = planning.RecheckAsync(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            planning.SetTargets([Target("replacement")]); release.Set(); await checking;
            Assert.All(planning.Groups[0].Profiles, profile => { Assert.False(profile.IsSelected); Assert.Null(profile.SelectedProfile); });
            Assert.False(planning.IsChecking); Assert.DoesNotContain("Closed", planning.PlanSummary);
            planning.Reset(); Assert.Empty(planning.Groups); Assert.False(planning.HasSource);
        }
        finally { release.Set(); }
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
