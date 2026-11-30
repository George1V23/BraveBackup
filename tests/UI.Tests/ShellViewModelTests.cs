using BraveBackup.Core;
using BraveBackup.UI.ViewModels;
using Xunit;
using BraveBackup.Backup.Discovery;

namespace BraveBackup.UI.Tests;

/// <summary>Tests shell choices with injected discovery; no installed browser or real profile is required.</summary>
public sealed class ShellViewModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "BraveShellTests_" + Guid.NewGuid().ToString("N"));
    private readonly List<BraveAppInfo> _apps;
    private bool _failDetection;
    private bool _failBetaProfiles;
    private bool _includeNewProfile;

    public ShellViewModelTests()
    {
        Directory.CreateDirectory(_root);
        _apps = new()
        {
            new(BraveAppChannel.Stable, "1.0", Path.Combine(_root, "stable", "brave"),
                Path.Combine(_root, "stable-data")),
            new(BraveAppChannel.Beta, "2.0", Path.Combine(_root, "beta", "brave"), Path.Combine(_root, "beta-data"))
        };
    }

    /// <summary>Creates minimal data for every backup category so fixture profiles list all of them (existence only).</summary>
    private static void AddAllCategoryData(string profile)
    {
        if (File.Exists(Path.Combine(profile, "Bookmarks"))) return;
        Directory.CreateDirectory(Path.Combine(profile, "Extensions", "synthetic")); Directory.CreateDirectory(Path.Combine(profile, "Sessions"));
        Directory.CreateDirectory(Path.Combine(profile, "Local Extension Settings", BraveBackup.Extensions.TabManagerPlus.SavedWindows.OfficialExtensionId));
        foreach (var file in new[] { "Bookmarks", "Preferences", "Login Data", Path.Combine("Sessions", "Session_1"), Path.Combine("Extensions", "synthetic", "x"),
                     Path.Combine("Local Extension Settings", BraveBackup.Extensions.TabManagerPlus.SavedWindows.OfficialExtensionId, "000003.log") })
            File.WriteAllText(Path.Combine(profile, file), "synthetic");
    }

    private ShellViewModel CreateShell(Func<string, Task<string?>>? picker = null) => new(
        detect: () => _failDetection ? throw new IOException("fixture failure") : _apps.ToArray(),
        findProfiles: app =>
        {
            foreach (var name in new[] { "Default", "Profile 1", "Profile 2" }) AddAllCategoryData(Path.Combine(app.UserDataDirectory, name));
            if (_failBetaProfiles && app.Channel == BraveAppChannel.Beta) throw new IOException("fixture failure");
            var profiles = new List<BraveProfileInfo>
            {
                new("Personal", Path.Combine(app.UserDataDirectory, "Default"),
                    Path.Combine(app.UserDataDirectory, "Default", "Bookmarks")),
                new("Work", Path.Combine(app.UserDataDirectory, "Profile 1"),
                    Path.Combine(app.UserDataDirectory, "Profile 1", "Bookmarks"))
            };
            if (_includeNewProfile)
                profiles.Add(new("New", Path.Combine(app.UserDataDirectory, "Profile 2"),
                    Path.Combine(app.UserDataDirectory, "Profile 2", "Bookmarks")));
            return profiles;
        },
        summarize: _ => new BraveProfileSummary(3, 2), pickBackupPath: picker,
        clock: () => new DateTime(2026, 11, 16, 10, 30, 0));

    [Fact]
    public async Task BackupSummary_FollowsScopeSelectionOptionsRefreshAndReset()
    {
        using var shell = CreateShell();
        await shell.RefreshAsync();
        var stable = shell.Installations[0];
        var beta = shell.Installations[1];
        shell.Activate(stable);
        Assert.Contains("No profiles selected", shell.Backup.BackupSelectionSummary);
        var changed = new List<string?>();
        shell.Backup.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        stable.Profiles[0].IsSelected = true;
        Assert.Contains("Personal", shell.Backup.BackupSelectionSummary);
        Assert.Contains(nameof(shell.Backup.BackupSelectionSummary), changed);
        Assert.DoesNotContain("Beta", shell.Backup.BackupSelectionSummary);
        beta.Profiles[1].IsSelected = true;
        shell.ShowGlobalBackup();
        Assert.Contains("Beta: Work", shell.Backup.BackupSelectionSummary);
        shell.Backup.Options.Categories.Single(item => item.Id == "sessions").IsSelected = true;
        shell.Backup.Options.IncludeNativeSessionFiles = true;
        Assert.Contains("native session files", shell.Backup.BackupCategorySummary);
        await shell.RefreshAsync();
        Assert.Contains("Beta: Work", shell.Backup.BackupSelectionSummary);
        Assert.True(shell.Backup.Options.IncludeNativeSessionFiles);
        shell.Backup.ResetBackupForm();
        Assert.DoesNotContain("Personal", shell.Backup.BackupSelectionSummary);
        Assert.Equal("Bookmarks", shell.Backup.BackupCategorySummary);
        Assert.Contains("Unavailable", shell.Backup.BackupSizeEstimate);
        Assert.Contains("Select at least one profile", shell.Backup.BackupAvailability);
    }

    [Fact]
    public async Task Status_UsesRealDiscoveryExportAndActiveVersionState()
    {
        using var shell = CreateShell();
        await shell.RefreshAsync();
        Assert.Equal("Ready", shell.StatusText);
        shell.Activate(shell.Installations[1]);
        Assert.Equal("v2.0", shell.ActiveVersionText);
        Assert.False(string.IsNullOrWhiteSpace(shell.OperatingSystemText));
        shell.SelectedTabIndex = ShellViewModel.ExportTabIndex;
        shell.ExportViewModel.IsBusy = true;
        Assert.Contains("Exporting", shell.StatusText);
        shell.ExportViewModel.IsBusy = false;
        shell.ExportViewModel.IsStatusError = true;
        Assert.Contains("attention", shell.StatusText);
        shell.SelectedTabIndex = ShellViewModel.BackupTabIndex;
        Assert.Equal("Ready", shell.StatusText);
        _failDetection = true;
        await shell.RefreshAsync();
        Assert.Contains("Could not refresh", shell.StatusText);
    }

    [Fact]
    public async Task ActivationAndExpansion_AreIndependent()
    {
        using var shell = CreateShell();
        Assert.Empty(shell.Installations);
        await shell.RefreshAsync();
        Assert.Equal(2, shell.Installations.Count);
        Assert.Null(shell.ActiveInstallation);
        Assert.False(shell.Backup.HasBackupScope);
        Assert.Empty(shell.ActiveDataDirectory);
        Assert.Empty(shell.ActiveProfiles);
        var stable = shell.Installations[0];
        var beta = shell.Installations[1];
        stable.ActivateCommand.Execute(null);
        Assert.Same(stable, shell.ActiveInstallation);
        Assert.True(stable.IsActive);
        Assert.Equal(stable.AppInfo.UserDataDirectory, shell.ActiveDataDirectory);
        Assert.Equal(stable.Profiles, shell.ActiveProfiles);
        Assert.False(stable.IsExpanded);
        stable.IsExpanded = true;
        beta.ActivateCommand.Execute(null);
        Assert.Same(beta, shell.ActiveInstallation);
        Assert.False(stable.IsActive);
        Assert.True(stable.IsExpanded);
        Assert.Same(beta, Assert.Single(shell.Backup.BackupInstallations));
    }

    [Fact]
    public async Task GlobalBackup_CoversAllInstallationsAndProfileSelectAllUsesOnlyCurrentScope()
    {
        using var shell = CreateShell();
        await shell.RefreshAsync();
        var fixtureEntries = Directory.GetFileSystemEntries(_root, "*", SearchOption.AllDirectories).Order().ToArray();
        var stable = shell.Installations[0];
        var beta = shell.Installations[1];
        shell.ShowGlobalBackupCommand.Execute(null);
        Assert.True(shell.IsBulkMode);
        Assert.Equal(GlobalPage.Backup, shell.GlobalPage); Assert.False(shell.ShowInstallationTabs);
        Assert.Equal(2, shell.Backup.BackupInstallations.Count);
        Assert.Equal(false, shell.Backup.AllProfilesSelected);
        stable.Profiles[0].IsSelected = true;
        Assert.Null(shell.Backup.AllProfilesSelected);
        shell.Backup.AllProfilesSelected = true;
        Assert.All(shell.Backup.BackupInstallations.SelectMany(app => app.Profiles),
            profile => Assert.True(profile.IsSelected));
        stable.ActivateCommand.Execute(null);
        Assert.False(shell.IsBulkMode);
        Assert.Equal(GlobalPage.None, shell.GlobalPage); Assert.True(shell.ShowInstallationTabs);   // choosing an installation returns to its tabs
        shell.Backup.AllProfilesSelected = false;
        Assert.All(stable.Profiles, profile => Assert.False(profile.IsSelected));
        Assert.All(beta.Profiles, profile => Assert.True(profile.IsSelected));
        Assert.Equal(fixtureEntries, Directory.GetFileSystemEntries(_root, "*", SearchOption.AllDirectories).Order().ToArray()); // selection creates nothing
    }

    [Fact]
    public async Task GlobalActions_ReplaceTheTabsUntilAnInstallationIsChosenAgain()
    {
        using var shell = CreateShell();
        await shell.RefreshAsync();
        shell.ShowGlobalExportCommand.Execute(null);
        Assert.True(shell.IsGlobalExportPage); Assert.False(shell.IsGlobalBackupPage); Assert.False(shell.IsBulkMode);
        Assert.Equal(4, shell.GlobalExport.Rows.Count);                                   // every profile of every installation
        shell.ShowGlobalSyncMergeCommand.Execute(null);
        Assert.True(shell.IsGlobalSyncMergePage); Assert.Equal(4, shell.SyncMerge.Profiles.Count); Assert.False(shell.ShowInstallationTabs);
        shell.Installations[1].ActivateCommand.Execute(null);
        Assert.Equal(GlobalPage.None, shell.GlobalPage); Assert.True(shell.ShowInstallationTabs); Assert.False(shell.IsGlobalSyncMergePage);
    }

    [Fact]
    public async Task SidebarProfile_OpensProfilesTabWithoutSelectingForBackup()
    {
        using var shell = CreateShell();
        await shell.RefreshAsync();
        var profile = shell.Installations[1].Profiles[1];
        profile.OpenDetailsCommand.Execute(null);
        Assert.Same(profile.Installation, shell.ActiveInstallation);
        Assert.Same(profile, shell.FocusedProfile);
        Assert.Equal(ShellViewModel.ProfilesTabIndex, shell.SelectedTabIndex);
        Assert.False(profile.IsSelected);
        Assert.Equal("3", profile.BookmarkCountText);
        Assert.Equal("2", profile.ExtensionCountText);
        Assert.Equal("Unavailable", profile.LastUsedText);
        Assert.True(profile.Installation.Profiles[0].IsDefaultDirectory);
        Assert.False(profile.IsDefaultDirectory);
    }

    [Fact]
    public async Task OpeningAGlobalPageMovesTheSidebarHighlightOffTheInstallationAndBack()
    {
        using var shell = CreateShell(); await shell.RefreshAsync();
        var stable = shell.Installations[0]; stable.ActivateCommand.Execute(null); Assert.True(stable.IsActive);
        shell.ShowGlobalExportCommand.Execute(null); Assert.False(stable.IsActive); Assert.True(shell.IsGlobalExportPage);
        shell.ShowGlobalSyncMergeCommand.Execute(null); Assert.False(stable.IsActive); Assert.True(shell.IsGlobalSyncMergePage); Assert.False(shell.IsGlobalExportPage);
        stable.ActivateCommand.Execute(null); Assert.True(stable.IsActive); Assert.False(shell.IsGlobalSyncMergePage);
    }

    [Fact]
    public async Task Refresh_PreservesMatchingStateAndFormChoicesWhileAddingUnselectedProfiles()
    {
        using var shell = CreateShell();
        await shell.RefreshAsync();
        var stable = shell.Installations[0];
        stable.IsExpanded = true;
        stable.ActivateCommand.Execute(null);
        stable.Profiles[1].OpenDetailsCommand.Execute(null);
        stable.Profiles[1].IsSelected = true;
        shell.Backup.Options.BackupPath = "chosen.bravebackup";
        shell.Backup.Options.Compression = "High";
        shell.ShowGlobalBackupCommand.Execute(null);
        _apps[0] = _apps[0] with { Version = "1.1" };
        _includeNewProfile = true;
        await shell.RefreshAsync();
        var refreshed = shell.Installations[0];
        Assert.NotSame(stable, refreshed);
        Assert.Equal("1.1", refreshed.AppInfo.Version);
        Assert.Same(refreshed, shell.ActiveInstallation);
        Assert.False(refreshed.IsActive);                                                          // the open ALL INSTALLATIONS page owns the highlight
        Assert.True(refreshed.IsExpanded);
        Assert.True(refreshed.Profiles[1].IsSelected);
        Assert.False(refreshed.Profiles[2].IsSelected);
        Assert.Same(refreshed.Profiles[1], shell.FocusedProfile);
        Assert.True(shell.IsBulkMode);
        Assert.Equal("chosen.bravebackup", shell.Backup.Options.BackupPath);
        Assert.Equal("High", shell.Backup.Options.Compression);
    }

    [Fact]
    public async Task Refresh_RemovesMissingActiveInstallationButRetainsRemainingGlobalScope()
    {
        using var shell = CreateShell();
        await shell.RefreshAsync();
        shell.ShowGlobalBackupCommand.Execute(null);                    // activates the first installation
        _apps.RemoveAt(0);
        await shell.RefreshAsync();
        Assert.Null(shell.ActiveInstallation);
        Assert.Null(shell.FocusedProfile);
        Assert.True(shell.Backup.HasBackupScope);
        Assert.Single(shell.Backup.BackupInstallations);
        Assert.True(shell.IsBulkMode); Assert.Equal(GlobalPage.Backup, shell.GlobalPage);
        _apps.Clear();
        await shell.RefreshAsync();
        Assert.False(shell.IsBulkMode); Assert.Equal(GlobalPage.None, shell.GlobalPage);              // nothing left to back up
        Assert.False(shell.Backup.HasBackupScope);
    }

    [Fact]
    public async Task FailedRefresh_RetainsExistingSnapshotAndProfileReadErrorsAreIsolated()
    {
        using var shell = CreateShell();
        await shell.RefreshAsync();
        var stable = shell.Installations[0];
        stable.ActivateCommand.Execute(null);
        _failDetection = true;
        await shell.RefreshAsync();
        Assert.Same(stable, shell.Installations[0]);
        Assert.Same(stable, shell.ActiveInstallation);
        Assert.False(shell.IsRefreshing);
        Assert.Contains("retained", shell.DiscoveryMessage);
        _failDetection = false;
        _failBetaProfiles = true;
        await shell.RefreshAsync();
        Assert.Equal(2, shell.Installations[0].Profiles.Count);
        Assert.Empty(shell.Installations[1].Profiles);
        Assert.Contains("could not be read", shell.Installations[1].DiscoveryMessage);
    }

    [Fact]
    public async Task Reset_ClearsFormAndProfileChoicesWhilePreservingSidebarStateAndGlobalMode()
    {
        using var shell = CreateShell();
        await shell.RefreshAsync();
        shell.ShowGlobalBackupCommand.Execute(null);
        shell.Backup.AllProfilesSelected = true;
        shell.Backup.Options.AllCategoriesSelected = true;
        shell.Backup.Options.BackupPath = "custom.bravebackup";
        shell.Backup.Options.Compression = "None";
        shell.Backup.Options.Password = "fixture-password";
        shell.Backup.Options.PasswordConfirmation = "fixture-password";
        shell.Backup.Options.RevealPassword = true;
        var active = shell.ActiveInstallation;
        shell.Backup.ResetBackupFormCommand.Execute(null);
        Assert.Same(active, shell.ActiveInstallation);
        Assert.True(shell.IsBulkMode);
        Assert.All(shell.Installations.SelectMany(app => app.Profiles), profile => Assert.False(profile.IsSelected));
        Assert.Equal("BraveBackup_2026-11-16_103000.bravebackup", shell.Backup.Options.BackupPath);
        Assert.True(shell.Backup.Options.EncryptBackup);
        Assert.Equal("Balanced", shell.Backup.Options.Compression);
        Assert.Equal(string.Empty, shell.Backup.Options.Password);
        Assert.Equal(string.Empty, shell.Backup.Options.PasswordConfirmation);
        Assert.False(shell.Backup.Options.RevealPassword);
        Assert.Equal("bookmarks", Assert.Single(shell.Backup.Options.Categories.Where(item => item.IsSelected)).Id);
    }

    [Fact]
    public async Task Browse_UsesSuggestedFilenameAndCancellationKeepsPreviousChoice()
    {
        string? response = null;
        string? suggestion = null;
        using var shell = CreateShell(path =>
        {
            suggestion = path;
            return Task.FromResult(response);
        });
        var original = shell.Backup.Options.BackupPath;
        await shell.Backup.BrowseBackupPathAsync();
        Assert.Equal(original, suggestion);
        Assert.Equal(original, shell.Backup.Options.BackupPath);
        response = Path.Combine(_root, "chosen.bravebackup");
        await shell.Backup.BrowseBackupPathAsync();
        Assert.Equal(response, shell.Backup.Options.BackupPath);
        Assert.False(File.Exists(response));
    }

    [Fact]
    public async Task DisposedShell_CannotRepopulateFromAnInFlightScan()
    {
        using var gate = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var shell = new ShellViewModel(detect: () =>
        {
            entered.SetResult();
            gate.Wait();
            return _apps;
        });
        var pending = shell.RefreshAsync();
        await entered.Task;
        try
        {
            await shell.RefreshAsync();
            shell.Backup.Options.Password = "fixture-secret";
            shell.Dispose();
            Assert.Empty(shell.Backup.Options.Password);
        }
        finally
        {
            gate.Set();
        }

        await pending;
        Assert.Empty(shell.Installations);
        Assert.False(shell.IsRefreshing);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}