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
public partial class ShellViewModel : ViewModelBase, IDisposable, IBackupHost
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
    /// <summary>Tab Manager Plus and extensions exports for the profile selected in the Export tab.</summary>
    public ProfileExportsViewModel ProfileExports { get; } = new();
    /// <summary>The app-wide Export page (profiles from every installation, one folder).</summary>
    public GlobalExportViewModel GlobalExport { get; } = new();
    /// <summary>The Sync &amp; Merge page: read-only bookmark comparison between two profiles.</summary>
    public SyncMergeViewModel SyncMerge { get; } = new();
    public bool CanUseBookmarkExport => !IsRefreshing && !Backup.IsBackupRunning && !PasswordCsvExport.IsBusy;
    public bool CanUsePasswordCsv => !IsRefreshing && !Backup.IsBackupRunning && !ExportViewModel.IsBusy;

    /// <summary>Gets or sets the native JSON save-picker callback supplied by the shell view.</summary>
    public Func<Task<IStorageFile?>>? ExportFilePicker { get; set; }

    /// <summary>Gets the application's approved display name.</summary>
    public string ApplicationName => "Brave browsers Backup & Restore custom data";

    /// <summary>Gets the sidebar installations.</summary>
    public ObservableCollection<InstallationViewModel> Installations { get; } = new();

    /// <summary>The Backup page: form, scope and running backup. Both the installation tab and the global page show it.</summary>
    public BackupPageViewModel Backup { get; }

    IReadOnlyList<InstallationViewModel> IBackupHost.Installations => Installations;
    bool IBackupHost.IsAllInstallationsScope => IsBulkMode;
    bool IBackupHost.IsOtherWorkBusy => IsRefreshing || PasswordCsvExport.IsBusy || ExportViewModel.IsBusy;
    string IBackupHost.DiscoveryMessage => DiscoveryMessage;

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
    public bool IsGlobalExportPage => GlobalPage == GlobalPage.Export;
    public bool IsGlobalSyncMergePage => GlobalPage == GlobalPage.SyncMerge;
    partial void OnGlobalPageChanged(GlobalPage value)
    {
        OnPropertyChanged(nameof(ShowInstallationTabs)); OnPropertyChanged(nameof(IsGlobalBackupPage)); OnPropertyChanged(nameof(IsGlobalExportPage)); OnPropertyChanged(nameof(IsGlobalSyncMergePage));
        OnPropertyChanged(nameof(WorkspaceTitle));
        SyncActiveHighlight();
    }

    /// <summary>The sidebar highlights either the active installation or the open ALL INSTALLATIONS page, never both.</summary>
    private void SyncActiveHighlight() { foreach (var item in Installations) item.IsActive = GlobalPage == GlobalPage.None && ReferenceEquals(item, ActiveInstallation); }

    /// <summary>Gets whether an installation can provide a workspace.</summary>
    /// <summary>
    /// Restore always writes into the installation selected in the sidebar, so it is the only restore target. Skipped while a restore is
    /// open so a running or finished operation keeps its frozen plan.
    /// </summary>
    private void UpdateRestoreTargets()
    {
        if (RestorePreview.Execution.IsOperationOpen) return;
        // Any detected Brave can be the destination; the planning model preselects the one matching the backup's type.
        RestorePreview.Planning.SetTargets(Installations.Select(item => new RestoreTargetInstallation(item.AppInfo,
            item.Profiles.Select(profile => new RestoreTargetProfile(profile.ProfileInfo)).ToArray())));
    }

    public bool HasActiveInstallation => ActiveInstallation != null;

    /// <summary>Gets a safe empty value when no installation is active, avoiding null-path bindings.</summary>
    public string ActiveDataDirectory => ActiveInstallation?.AppInfo.UserDataDirectory ?? string.Empty;

    /// <summary>Gets the active profile list or an empty sequence for the initial/disappeared-installation state.</summary>
    public IEnumerable<ProfileSelectionViewModel> ActiveProfiles => ActiveInstallation?.Profiles.AsEnumerable() ??
                                                                    Enumerable.Empty<ProfileSelectionViewModel>();

    /// <summary>Gets a title showing the active installation or bulk scope.</summary>
    public string WorkspaceTitle => IsBulkMode && GlobalPage == GlobalPage.Backup
        ? "Backup · all installations"
        : ActiveInstallation?.DisplayName ?? "Choose a Brave installation";

    /// <summary>Gets actual discovery or export state without copying paths or secrets into the status bar.</summary>
    public string StatusText => Backup.IsBackupRunning
        ? Backup.BackupStage
        :
        Backup.HasBackupFeedback && !Backup.BackupSucceeded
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
        ProfileExports.SetContext(ExportViewModel.SelectedApp?.AppInfo, ExportViewModel.SelectedProfile?.ProfileInfo);
    }
    private void NotifyExportAvailability()
    {
        PasswordCsvExport.IsHostAvailable = CanUsePasswordCsv;
        OnPropertyChanged(nameof(StatusText)); OnPropertyChanged(nameof(IsWorkspaceEnabled));
        OnPropertyChanged(nameof(CanUseBookmarkExport)); OnPropertyChanged(nameof(CanUsePasswordCsv));
        Backup.NotifyHostChanged();
    }

    /// <summary>Gets whether profile/navigation controls may change while no backup is running.</summary>
    public bool IsWorkspaceEnabled => !IsRefreshing && !Backup.IsBackupRunning && !PasswordCsvExport.IsBusy && !ExportViewModel.IsBusy;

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
        Backup = new BackupPageViewModel(this, clock, pickBackupPath);
        Backup.StateChanged += NotifyExportAvailability;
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
        if (_disposed || IsRefreshing || Backup.IsBackupRunning || PasswordCsvExport.IsBusy || ExportViewModel.IsBusy) return;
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

            ActiveInstallation = replacementActive; SyncActiveHighlight();
            UpdateRestoreTargets();
            FocusedProfile = replacementFocus;
            SynchronizeExportContext();
            GlobalExport.Load(Installations); SyncMerge.Load(Installations);
            if (Installations.Count == 0) { IsBulkMode = false; GlobalPage = GlobalPage.None; }
            UpdateScope();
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
        if (RestorePreview.Execution.IsOperationOpen || SyncMerge.IsOperationOpen || Backup.IsBackupRunning || PasswordCsvExport.IsBusy || ExportViewModel.IsBusy || !Installations.Contains(installation)) return;
        foreach (var item in Installations) item.IsActive = ReferenceEquals(item, installation);
        var changed = !ReferenceEquals(ActiveInstallation, installation);
        if (changed) FocusedProfile = installation.Profiles.FirstOrDefault();
        ActiveInstallation = installation;
        UpdateRestoreTargets();
        if (changed) SynchronizeExportContext();
        IsBulkMode = false; GlobalPage = GlobalPage.None;
        UpdateScope();
    }

    /// <summary>Opens a profile in the Profiles tab without checking it for backup.</summary>
    public void OpenProfile(ProfileSelectionViewModel profile)
    {
        Activate(profile.Installation);
        FocusedProfile = profile;
        SelectedTabIndex = ProfilesTabIndex;
    }

    private bool IsBusyForNavigation => RestorePreview.Execution.IsOperationOpen || SyncMerge.IsOperationOpen || SyncMerge.IsBusy || Backup.IsBackupRunning || PasswordCsvExport.IsBusy || ExportViewModel.IsBusy;

    /// <summary>Sidebar action: the backup form over every installation; the page picks installations' profiles itself.</summary>
    [RelayCommand]
    public void ShowGlobalBackup()
    {
        if (IsBusyForNavigation || Installations.Count == 0) return;
        if (ActiveInstallation == null) Activate(Installations.First());
        IsBulkMode = true; GlobalPage = GlobalPage.Backup;
        UpdateScope();
    }

    /// <summary>Sidebar action: the app-wide Export page (placeholder until F3).</summary>
    [RelayCommand] public void ShowGlobalExport() { if (!IsBusyForNavigation) { IsBulkMode = false; GlobalExport.Load(Installations); GlobalPage = GlobalPage.Export; UpdateScope(); } }

    /// <summary>Sidebar action: Sync &amp; Merge (placeholder until F4).</summary>
    /// <summary>Set by the main window: opens (or focuses) the Sync &amp; Merge window for the given installations.</summary>
    public Action<IReadOnlyList<BraveAppInfo>>? OpenSyncMergeWindow { get; set; }

    /// <summary>Opens the Sync &amp; Merge window; it works on private copies, so it does not need the shell to be idle.</summary>
    [RelayCommand] public void ShowGlobalSyncMerge() => OpenSyncMergeWindow?.Invoke(Installations.Select(i => i.AppInfo).ToList());

    /// <summary>Releases owned avatars and clears secret form text; an in-flight scan cannot repopulate a closed shell.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SyncMerge.Dispose();
        Backup.StateChanged -= NotifyExportAvailability;
        Backup.Dispose();
        ExportViewModel.PropertyChanged -= OnExportStateChanged;
        PasswordCsvExport.PropertyChanged -= OnPasswordCsvStateChanged;
        PasswordCsvExport.Dispose();
        RestorePreview.Dispose();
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

    /// <summary>Recomputes what the shell and the Backup page show after activation, refresh or a scope change.</summary>
    private void UpdateScope()
    {
        Backup.UpdateScope();
        OnPropertyChanged(nameof(HasActiveInstallation)); OnPropertyChanged(nameof(ShowInstallationTabs));
        OnPropertyChanged(nameof(ActiveDataDirectory)); OnPropertyChanged(nameof(ActiveProfiles));
        OnPropertyChanged(nameof(WorkspaceTitle)); OnPropertyChanged(nameof(ActiveVersionText));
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
            (sender as ProfileSelectionViewModel)?.Installation.NotifyBackupSelectionChanged();
            Backup.NotifyProfileSelectionChanged(); OnPropertyChanged(nameof(ActiveVersionText));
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
