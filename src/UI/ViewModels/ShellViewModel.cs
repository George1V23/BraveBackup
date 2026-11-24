using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using BraveBackup.Core;
using BraveBackup.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BraveBackup.Platform.Host;
using BraveBackup.Backup.Discovery;

namespace BraveBackup.UI.ViewModels;

/// <summary>Coordinates installation navigation, read-only discovery and the custom-backup selection form.</summary>
public partial class ShellViewModel : ViewModelBase, IDisposable
{
    private readonly Func<IReadOnlyList<BraveAppInfo>> _detect;
    private readonly Func<BraveAppInfo, IReadOnlyList<BraveProfileInfo>> _findProfiles;
    private readonly Func<BraveProfileInfo, BraveProfileSummary> _summarize;
    private readonly Func<string, Task<string?>>? _pickBackupPath;
    private bool _disposed;

    private static StringComparer PathComparer =>
        HostEnvironment.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Gets the Backup tab position.</summary>
    public const int BackupTabIndex = 0;
    /// <summary>Gets the Restore tab position.</summary>
    public const int RestoreTabIndex = 1;
    /// <summary>Read-only archive inspection, independent from backup and live profile selections.</summary>
    public RestorePreviewViewModel RestorePreview { get; } = new();

    /// <summary>Gets the Export tab position.</summary>
    public const int ExportTabIndex = 2;

    /// <summary>Gets the Profiles tab position after the dedicated Export and Import tabs.</summary>
    public const int ProfilesTabIndex = 4;

    /// <summary>Gets the embedded JSON exporter, scoped to the active sidebar installation.</summary>
    public MainViewModel ExportViewModel { get; }
    /// <summary>Standalone CSV workflow, sharing the profile selected in the existing bookmark export section.</summary>
    public PasswordCsvExportViewModel PasswordCsvExport { get; } = new();
    public bool CanUseBookmarkExport => !IsRefreshing && !IsBackupRunning && !PasswordCsvExport.IsBusy;
    public bool CanUsePasswordCsv => !IsRefreshing && !IsBackupRunning && !ExportViewModel.IsBusy;

    /// <summary>Gets or sets the native JSON save-picker callback supplied by the shell view.</summary>
    public Func<Task<IStorageFile?>>? ExportFilePicker { get; set; }

    /// <summary>Gets the application's approved display name.</summary>
    public string ApplicationName => "Brave browsers Backup & Restore custom data";

    /// <summary>Gets the sidebar installations.</summary>
    public ObservableCollection<InstallationViewModel> Installations { get; } = new();

    /// <summary>Gets the installation groups currently shown in the backup form.</summary>
    public ObservableCollection<InstallationViewModel> BackupInstallations { get; } = new();

    /// <summary>Gets form choices, independent from the existing JSON exporter.</summary>
    public BackupOptionsViewModel Options { get; }

    /// <summary>Gets or sets the active installation; command handlers coordinate its presentation state.</summary>
    [ObservableProperty] private InstallationViewModel? _activeInstallation;

    /// <summary>Gets or sets the profile being inspected, separate from backup checkboxes.</summary>
    [ObservableProperty] private ProfileSelectionViewModel? _focusedProfile;

    /// <summary>Gets or sets the selected workspace tab.</summary>
    [ObservableProperty] private int _selectedTabIndex;

    /// <summary>Gets whether discovery is running.</summary>
    [ObservableProperty] private bool _isRefreshing;

    /// <summary>Gets a discovery-only empty/error message, independent from the deferred status bar.</summary>
    [ObservableProperty] private string _discoveryMessage = "Searching for Brave installations…";

    /// <summary>Gets whether the backup form covers checked installations rather than only the active one.</summary>
    [ObservableProperty] private bool _isBulkMode;

    /// <summary>The app-wide page shown instead of the active installation's tabs, or None.</summary>
    [ObservableProperty] private GlobalPage _globalPage;
    public bool ShowInstallationTabs => HasActiveInstallation && GlobalPage == GlobalPage.None;
    public bool IsGlobalBackupPage => GlobalPage == GlobalPage.Backup;
    public bool IsGlobalPlaceholderPage => GlobalPage is GlobalPage.Export or GlobalPage.SyncMerge;
    public string GlobalPlaceholderTitle => GlobalPage == GlobalPage.Export ? "Export all installations" : "Sync & Merge";
    public string GlobalPlaceholderText => GlobalPage == GlobalPage.Export
        ? "Exporting from several installations at once arrives with the global Export page (F3). Per-installation exports are on each installation's Export tab."
        : "Sync & Merge (Compare, then Apply) arrives in F4, following docs/diff-merge-future.md.";
    partial void OnGlobalPageChanged(GlobalPage value)
    {
        OnPropertyChanged(nameof(ShowInstallationTabs)); OnPropertyChanged(nameof(IsGlobalBackupPage)); OnPropertyChanged(nameof(IsGlobalPlaceholderPage));
        OnPropertyChanged(nameof(GlobalPlaceholderTitle)); OnPropertyChanged(nameof(GlobalPlaceholderText)); OnPropertyChanged(nameof(WorkspaceTitle));
    }

    /// <summary>Gets whether an installation can provide a workspace.</summary>
    /// <summary>
    /// Restore always writes into the installation selected in the sidebar, so it is the only restore target. Skipped while a restore is
    /// open so a running or finished operation keeps its frozen plan.
    /// </summary>
    private void UpdateRestoreTargets()
    {
        if (RestorePreview.Execution.IsOperationOpen) return;
        var active = ActiveInstallation;
        RestorePreview.Planning.SetTargets(active is null ? [] : [new RestoreTargetInstallation(active.AppInfo,
            active.Profiles.Select(profile => new RestoreTargetProfile(profile.ProfileInfo)).ToArray())]);
    }

    public bool HasActiveInstallation => ActiveInstallation != null;

    /// <summary>Gets a safe empty value when no installation is active, avoiding null-path bindings.</summary>
    public string ActiveDataDirectory => ActiveInstallation?.AppInfo.UserDataDirectory ?? string.Empty;

    /// <summary>Gets the active profile list or an empty sequence for the initial/disappeared-installation state.</summary>
    public IEnumerable<ProfileSelectionViewModel> ActiveProfiles => ActiveInstallation?.Profiles.AsEnumerable() ??
                                                                    Enumerable.Empty<ProfileSelectionViewModel>();

    /// <summary>Gets whether the backup form has an individual or bulk installation scope.</summary>
    public bool HasBackupScope => IsBulkMode ? Installations.Count > 0 : HasActiveInstallation;

    /// <summary>Gets whether the currently scoped installations have any discovered profiles.</summary>
    public bool HasBackupProfiles => BackupInstallations.Any(item => item.Profiles.Count > 0);

    /// <summary>Gets a title showing the active installation or bulk scope.</summary>
    public string WorkspaceTitle => IsBulkMode && GlobalPage == GlobalPage.Backup
        ? "Backup · all installations"
        : ActiveInstallation?.DisplayName ?? "Choose a Brave installation";

    /// <summary>Gets an explicit explanation of the selection scope.</summary>
    public string ScopeDescription => IsBulkMode
        ? "Choose profiles from any installation below."
        : "Choose profiles from the active installation.";

    /// <summary>Gets or sets the combined checkbox for all profiles currently in scope.</summary>
    public bool? AllProfilesSelected
    {
        get
        {
            var profiles = BackupInstallations.SelectMany(item => item.Profiles).ToArray();
            return profiles.Length == 0 || profiles.All(item => !item.IsSelected) ? false :
                profiles.All(item => item.IsSelected) ? true : null;
        }
        set
        {
            if (!value.HasValue) return;
            foreach (var profile in BackupInstallations.SelectMany(item => item.Profiles))
                profile.IsSelected = value.Value;
        }
    }

    /// <summary>Gets the selected installation and profile names within the current scope.</summary>
    public string BackupSelectionSummary => string.Join("\n", BackupInstallations.Select(installation =>
        $"{installation.DisplayName}: " + (installation.Profiles.Any(profile => profile.IsSelected)
            ? string.Join(", ",
                installation.Profiles.Where(profile => profile.IsSelected).Select(profile => profile.DisplayName))
            : "No profiles selected")));

    /// <summary>Gets selected categories and the optional session-file choice without secret values.</summary>
    public string BackupCategorySummary => Options.Categories.Any(item => item.IsSelected)
        ? string.Join(", ", Options.Categories.Where(item => item.IsSelected).Select(item => item.Name)) +
          (Options.IncludeNativeSessionFiles ? " (including native session files)" : string.Empty)
        : "No data categories selected";

    /// <summary>Gets why a reliable archive size cannot yet be calculated.</summary>
    public string BackupSizeEstimate => "Unavailable — compressed archive size depends on the captured profile data.";

    /// <summary>Gets actual discovery or export state without copying paths or secrets into the status bar.</summary>
    public string StatusText => IsBackupRunning
        ? BackupStage
        :
        HasBackupFeedback && !BackupSucceeded
            ? "Backup needs attention — see the Backup tab."
            :
            IsRefreshing
                ? "Searching for Brave installations…"
                :
                !string.IsNullOrEmpty(DiscoveryMessage)
                    ? DiscoveryMessage
                    :
                    SelectedTabIndex == ExportTabIndex && PasswordCsvExport.IsBusy
                        ? "Exporting password CSV…"
                        : SelectedTabIndex == ExportTabIndex && ExportViewModel.IsBusy
                        ? "Exporting bookmarks…"
                        :
                        SelectedTabIndex == ExportTabIndex && ExportViewModel.IsStatusError
                            ?
                            "Export needs attention — see the Export tab."
                            : "Ready";

    /// <summary>Gets the active browser version, separate from bulk scope.</summary>
    public string ActiveVersionText => ActiveInstallation?.VersionText ?? "No active Brave installation";

    /// <summary>Gets the actual host OS through the Platform project.</summary>
    public string OperatingSystemText => HostEnvironment.OperatingSystemDescription;

    private bool _updatingCategoryAvailability;

    /// <summary>Lists and allows only categories that exist in the selected profiles, using read-only existence checks.</summary>
    private void UpdateCategoryAvailability()
    {
        if (_updatingCategoryAvailability) return;
        _updatingCategoryAvailability = true;
        try
        {
            Options.ApplyAvailability(BackupInstallations.SelectMany(item => item.Profiles).Where(profile => profile.IsSelected)
                .Select(profile => (profile.DisplayName, BraveProfileCategoryAvailability.Detect(profile.ProfileInfo.ProfileDirectory, profile.ProfileInfo.BookmarksPath)))
                .ToArray());
        }
        finally { _updatingCategoryAvailability = false; }
    }

    /// <summary>Gets whether at least one backup profile is selected; steps 2 and later appear only then.</summary>
    public bool HasSelectedBackupProfiles => BackupInstallations.Any(item => item.Profiles.Any(profile => profile.IsSelected));

    /// <summary>Gets whether the final action panel shows: with a selection, or while a result or progress is on screen.</summary>
    public bool ShowBackupActions => HasSelectedBackupProfiles || IsBackupRunning || HasBackupFeedback;

    private void NotifyBackupSummary()
    {
        UpdateCategoryAvailability();
        OnPropertyChanged(nameof(HasSelectedBackupProfiles));
        OnPropertyChanged(nameof(ShowBackupActions));
        OnPropertyChanged(nameof(BackupSelectionSummary));
        OnPropertyChanged(nameof(BackupCategorySummary));
        OnPropertyChanged(nameof(ActiveVersionText));
        NotifyBackupValidation();
    }

    private void OnOptionsChanged(object? sender, PropertyChangedEventArgs args) => NotifyBackupSummary();

    private void OnExportStateChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainViewModel.SelectedApp) or nameof(MainViewModel.SelectedProfile))
            SynchronizePasswordCsvContext();
        NotifyExportAvailability();
    }
    private void OnPasswordCsvStateChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(PasswordCsvExportViewModel.IsBusy))
        {
            if (!PasswordCsvExport.IsBusy) SynchronizePasswordCsvContext();
            NotifyExportAvailability();
        }
    }
    private void SynchronizePasswordCsvContext()
    {
        if (!PasswordCsvExport.IsBusy)
            PasswordCsvExport.SetContext(ExportViewModel.SelectedApp?.AppInfo, ExportViewModel.SelectedProfile?.ProfileInfo);
    }
    private void NotifyExportAvailability()
    {
        PasswordCsvExport.IsHostAvailable = CanUsePasswordCsv;
        OnPropertyChanged(nameof(StatusText)); OnPropertyChanged(nameof(IsWorkspaceEnabled));
        OnPropertyChanged(nameof(CanUseBookmarkExport)); OnPropertyChanged(nameof(CanUsePasswordCsv));
        NotifyBackupValidation();
    }

    partial void OnIsRefreshingChanged(bool value)
    {
        NotifyExportAvailability();
    }

    partial void OnDiscoveryMessageChanged(string value) => OnPropertyChanged(nameof(StatusText));

    /// <summary>Creates a shell with injectable read-only discovery, clock and destination picker.</summary>
    /// <remarks>Construction does not scan the machine. The window invokes RefreshAsync when opened.</remarks>
    public ShellViewModel(Func<IReadOnlyList<BraveAppInfo>>? detect = null,
        Func<BraveAppInfo, IReadOnlyList<BraveProfileInfo>>? findProfiles = null,
        Func<BraveProfileInfo, BraveProfileSummary>? summarize = null,
        Func<string, Task<string?>>? pickBackupPath = null, Func<DateTime>? clock = null)
    {
        _detect = detect ?? BraveAppDetector.DetectInstalledApps;
        _findProfiles = findProfiles ?? BraveProfileFinder.FindProfiles;
        _summarize = summarize ?? BraveProfileSummaryReader.Read;
        _pickBackupPath = pickBackupPath;
        Options = new BackupOptionsViewModel(clock);
        Options.PropertyChanged += OnOptionsChanged;
        ExportViewModel = new MainViewModel(
            () => ExportFilePicker?.Invoke() ?? Task.FromResult<IStorageFile?>(null),
            () => Installations.Select(item => item.AppInfo).ToArray(),
            app => Installations
                .FirstOrDefault(item => PathComparer.Equals(InstallationKey(item.AppInfo), InstallationKey(app)))
                ?.Profiles.Select(profile => profile.ProfileInfo).ToArray() ?? Array.Empty<BraveProfileInfo>());
        ExportViewModel.PropertyChanged += OnExportStateChanged;
        PasswordCsvExport.PropertyChanged += OnPasswordCsvStateChanged;
    }

    /// <summary>Rescans off the UI thread, preserving matching active, expanded, bulk and profile selections.</summary>
    /// <remarks>A failed scan leaves the existing snapshot available. A profile-read failure is isolated to its installation.</remarks>
    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (_disposed || IsRefreshing || IsBackupRunning || PasswordCsvExport.IsBusy || ExportViewModel.IsBusy) return;
        IsRefreshing = true;
        DiscoveryMessage = "Searching for Brave installations…";
        try
        {
            var snapshots = await Task.Run(ReadSnapshots);
            if (_disposed) return;
            var previousActiveKey = ActiveInstallation == null ? null : InstallationKey(ActiveInstallation.AppInfo);
            var previousProfilePath = FocusedProfile?.ProfileInfo.ProfileDirectory;
            var previous = Installations.ToDictionary(item => InstallationKey(item.AppInfo), item =>
                (item.IsExpanded, Selected: item.Profiles.Where(profile => profile.IsSelected)
                    .Select(profile => profile.ProfileInfo.ProfileDirectory).ToHashSet(PathComparer)), PathComparer);
            // Build the replacement before touching the currently displayed snapshot.
            var replacements = new List<InstallationViewModel>();
            InstallationViewModel? replacementActive = null;
            ProfileSelectionViewModel? replacementFocus = null;
            try
            {
                foreach (var snapshot in snapshots)
                {
                    var installation =
                        new InstallationViewModel(snapshot.App, snapshot.Message, Activate);
                    replacements.Add(installation);
                    previous.TryGetValue(InstallationKey(snapshot.App), out var state);
                    installation.IsExpanded = state.IsExpanded;
                    foreach (var profile in snapshot.Profiles)
                    {
                        var item = new ProfileSelectionViewModel(installation, profile.Info, profile.Summary,
                            OpenProfile);
                        item.IsSelected = state.Selected?.Contains(profile.Info.ProfileDirectory) == true;
                        installation.Profiles.Add(item);
                    }

                    if (PathComparer.Equals(InstallationKey(snapshot.App), previousActiveKey))
                    {
                        installation.IsActive = true;
                        replacementActive = installation;
                        replacementFocus = installation.Profiles.FirstOrDefault(profile =>
                            PathComparer.Equals(profile.ProfileInfo.ProfileDirectory, previousProfilePath));
                    }
                }
            }
            catch
            {
                foreach (var replacement in replacements) replacement.Dispose();
                throw;
            }

            var oldInstallations = Installations.ToArray();
            foreach (var old in oldInstallations) Unsubscribe(old);
            Installations.Clear();
            foreach (var installation in replacements)
            {
                foreach (var profile in installation.Profiles) profile.PropertyChanged += OnProfileChanged;
                Installations.Add(installation);
            }

            ActiveInstallation = replacementActive;
            UpdateRestoreTargets();
            FocusedProfile = replacementFocus;
            SynchronizeExportContext();
            if (Installations.Count == 0) { IsBulkMode = false; GlobalPage = GlobalPage.None; }
            UpdateBackupScope();
            foreach (var old in oldInstallations) old.Dispose();
            DiscoveryMessage = Installations.Count == 0 ? "No supported Brave installations found." : string.Empty;
        }
        catch (Exception)
        {
            DiscoveryMessage =
                "Could not refresh Brave installations. Existing results have been retained; try Refresh again.";
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>Activates an installation and returns from bulk to its individual workspace.</summary>
    public void Activate(InstallationViewModel installation)
    {
        if (IsBackupRunning || PasswordCsvExport.IsBusy || ExportViewModel.IsBusy || !Installations.Contains(installation)) return;
        foreach (var item in Installations) item.IsActive = ReferenceEquals(item, installation);
        var changed = !ReferenceEquals(ActiveInstallation, installation);
        if (changed) FocusedProfile = installation.Profiles.FirstOrDefault();
        ActiveInstallation = installation;
        UpdateRestoreTargets();
        if (changed) SynchronizeExportContext();
        IsBulkMode = false; GlobalPage = GlobalPage.None;
        UpdateBackupScope();
    }

    /// <summary>Opens a profile in the Profiles tab without checking it for backup.</summary>
    public void OpenProfile(ProfileSelectionViewModel profile)
    {
        Activate(profile.Installation);
        FocusedProfile = profile;
        SelectedTabIndex = ProfilesTabIndex;
    }

    private bool IsBusyForNavigation => IsBackupRunning || PasswordCsvExport.IsBusy || ExportViewModel.IsBusy;

    /// <summary>Sidebar action: the backup form over every installation; the page picks installations' profiles itself.</summary>
    [RelayCommand]
    public void ShowGlobalBackup()
    {
        if (IsBusyForNavigation || Installations.Count == 0) return;
        if (ActiveInstallation == null) Activate(Installations.First());
        IsBulkMode = true; GlobalPage = GlobalPage.Backup;
        UpdateBackupScope();
    }

    /// <summary>Sidebar action: the app-wide Export page (placeholder until F3).</summary>
    [RelayCommand] public void ShowGlobalExport() { if (!IsBusyForNavigation) { IsBulkMode = false; GlobalPage = GlobalPage.Export; UpdateBackupScope(); } }

    /// <summary>Sidebar action: Sync &amp; Merge (placeholder until F4).</summary>
    [RelayCommand] public void ShowGlobalSyncMerge() { if (!IsBusyForNavigation) { IsBulkMode = false; GlobalPage = GlobalPage.SyncMerge; UpdateBackupScope(); } }

    /// <summary>Restores form defaults and clears profile checkboxes, preserving activation and scope.</summary>
    [RelayCommand]
    public void ResetBackupForm()
    {
        if (IsBackupRunning || PasswordCsvExport.IsBusy || ExportViewModel.IsBusy) return;
        Options.Reset();
        foreach (var profile in Installations.SelectMany(item => item.Profiles)) profile.IsSelected = false;
    }

    /// <summary>Chooses the future archive destination without writing data.</summary>
    [RelayCommand]
    public async Task BrowseBackupPathAsync()
    {
        if (IsBackupRunning || PasswordCsvExport.IsBusy || ExportViewModel.IsBusy || _pickBackupPath == null) return;
        var path = await _pickBackupPath(Options.BackupPath);
        if (!string.IsNullOrWhiteSpace(path)) Options.BackupPath = path;
    }

    /// <summary>Releases owned avatars and clears secret form text; an in-flight scan cannot repopulate a closed shell.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _backupCancellation?.Cancel();
        ConfirmBackupOverwrite = null;
        ConfirmUnencryptedExtensionData = null;
        ConfirmUnencryptedNativeSessions = null;
        ConfirmUnencryptedTabManagerPlus = null;
        ConfirmPasswordCsvArchiveSave = null;
        ConfirmRawPasswordPreservation = null; PasswordKeyUnlocker = null; PasswordBrowserState = null;
        ExtensionBrowserState = null;
        Options.PropertyChanged -= OnOptionsChanged;
        ExportViewModel.PropertyChanged -= OnExportStateChanged;
        PasswordCsvExport.PropertyChanged -= OnPasswordCsvStateChanged;
        PasswordCsvExport.Dispose();
        RestorePreview.Dispose();
        Options.ClearSecrets();
        ExportViewModel.Dispose();
        ExportFilePicker = null;
        foreach (var item in Installations)
        {
            Unsubscribe(item);
            item.Dispose();
        }
    }

    /// <summary>Keeps the embedded exporter on the active installation, preserving a surviving profile and custom output path.</summary>
    private void SynchronizeExportContext()
    {
        var previousApp = ExportViewModel.SelectedApp?.AppInfo;
        var previousProfile = ExportViewModel.SelectedProfile?.ProfileInfo?.ProfileDirectory;
        ExportViewModel.LoadInstalledApps();
        if (ActiveInstallation == null) return;
        var app = ActiveInstallation.AppInfo;
        ExportViewModel.SelectedApp = ExportViewModel.DetectedApps.FirstOrDefault(item =>
            PathComparer.Equals(InstallationKey(item.AppInfo), InstallationKey(app)));
        if (previousApp != null && previousProfile != null &&
            PathComparer.Equals(InstallationKey(previousApp), InstallationKey(app)))
        {
            var matchingProfile = ExportViewModel.Profiles.FirstOrDefault(item =>
                PathComparer.Equals(item.ProfileInfo?.ProfileDirectory, previousProfile));
            if (matchingProfile != null) ExportViewModel.SelectedProfile = matchingProfile;
        }
    }

    /// <summary>Reads browser metadata only; creates no Avalonia objects on the worker thread.</summary>
    private List<InstallationSnapshot> ReadSnapshots()
    {
        var result = new List<InstallationSnapshot>();
        foreach (var app in _detect())
        {
            try
            {
                var profiles = _findProfiles(app).Select(profile => new ProfileSnapshot(profile, _summarize(profile)))
                    .ToArray();
                result.Add(new InstallationSnapshot(app, profiles,
                    profiles.Length == 0 ? "No profiles found." : string.Empty));
            }
            catch (Exception)
            {
                result.Add(new InstallationSnapshot(app, Array.Empty<ProfileSnapshot>(),
                    "Profiles could not be read. Try Refresh again."));
            }
        }

        return result;
    }

    /// <summary>Updates displayed groups without altering stored profile selections outside the current scope.</summary>
    private void UpdateBackupScope()
    {
        var previousScope = BackupInstallations.ToArray();
        BackupInstallations.Clear();
        if (IsBulkMode)
        {
            foreach (var item in Installations) BackupInstallations.Add(item);
        }
        else if (ActiveInstallation != null) BackupInstallations.Add(ActiveInstallation);
        if (!previousScope.SequenceEqual(BackupInstallations)) Options.SelectedPasswordSource = null;

        OnPropertyChanged(nameof(HasActiveInstallation)); OnPropertyChanged(nameof(ShowInstallationTabs));
        OnPropertyChanged(nameof(ActiveDataDirectory));
        OnPropertyChanged(nameof(ActiveProfiles));
        OnPropertyChanged(nameof(HasBackupScope));
        OnPropertyChanged(nameof(HasBackupProfiles));
        OnPropertyChanged(nameof(AllProfilesSelected));
        OnPropertyChanged(nameof(WorkspaceTitle));
        OnPropertyChanged(nameof(ScopeDescription));
        NotifyBackupSummary();
    }

    partial void OnActiveInstallationChanged(InstallationViewModel? value)
    {
        if (value is null) RestorePreview.Leave();
        else if (SelectedTabIndex == RestoreTabIndex) _ = RestorePreview.EnterAsync();
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        if (value == RestoreTabIndex) _ = RestorePreview.EnterAsync();
        else RestorePreview.Leave();
        OnPropertyChanged(nameof(WorkspaceTitle));
        OnPropertyChanged(nameof(StatusText));
    }

    private void OnProfileChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ProfileSelectionViewModel.IsSelected))
        {
            OnPropertyChanged(nameof(AllProfilesSelected));
            NotifyBackupSummary();
        }
    }

    private void Unsubscribe(InstallationViewModel installation)
    {
        foreach (var profile in installation.Profiles) profile.PropertyChanged -= OnProfileChanged;
    }

    private static string InstallationKey(BraveAppInfo app) =>
        $"{app.Product}\0{app.Channel}\0{Path.GetFullPath(app.ProgramPath)}\0{Path.GetFullPath(app.UserDataDirectory)}";

    private sealed record ProfileSnapshot(BraveProfileInfo Info, BraveProfileSummary Summary);

    private sealed record InstallationSnapshot(
        BraveAppInfo App,
        IReadOnlyList<ProfileSnapshot> Profiles,
        string Message);
}
/// <summary>App-wide pages shown instead of the active installation's tabs.</summary>
public enum GlobalPage { None, Backup, Export, SyncMerge }
