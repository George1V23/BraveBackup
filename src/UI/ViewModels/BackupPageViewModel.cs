using System;
using System.Collections.Generic;
using System.IO;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using BraveBackup.Application.Backup;
using BraveBackup.Core;
using BraveBackup.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BraveBackup.Core.Portable;
using BraveBackup.Platform.Files;
using BraveBackup.Platform.Host;
using BraveBackup.Platform.Processes;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Extensions;
using BraveBackup.Backup.Categories.Passwords.Capture;
using BraveBackup.Backup.Categories.Passwords.Crypto;
using BraveBackup.Backup.Categories.Passwords.Csv;
using BraveBackup.Backup.Categories.Sessions;
using BraveBackup.Backup.Categories.TabManagerPlus;
using BraveBackup.Backup.Discovery;

namespace BraveBackup.UI.ViewModels;

/// <summary>What the Backup page needs from the shell that owns installation discovery and navigation.</summary>
public interface IBackupHost
{
    IReadOnlyList<InstallationViewModel> Installations { get; }
    InstallationViewModel? ActiveInstallation { get; }
    /// <summary>True on the global Backup page (every installation), false on an installation's own Backup tab.</summary>
    bool IsAllInstallationsScope { get; }
    /// <summary>True while discovery, an export or another operation owns the workspace.</summary>
    bool IsOtherWorkBusy { get; }
    bool IsRefreshing { get; }
    string DiscoveryMessage { get; }
}

/// <summary>The custom-backup page: scope, form choices, validation and the running backup operation. It reads installations through <see cref="IBackupHost"/>.</summary>
public sealed partial class BackupPageViewModel : ViewModelBase, IDisposable
{
    /// <summary>Gets the installation groups currently shown in the backup form.</summary>
    public ObservableCollection<InstallationViewModel> BackupInstallations { get; } = new();


    /// <summary>Gets form choices, independent from the existing JSON exporter.</summary>
    public BackupOptionsViewModel Options { get; }


    /// <summary>Gets whether the backup form has an individual or bulk installation scope.</summary>
    public bool HasBackupScope => _host.IsAllInstallationsScope ? _host.Installations.Count > 0 : _host.ActiveInstallation is not null;

    /// <summary>Gets whether the currently scoped installations have any discovered profiles.</summary>
    public bool HasBackupProfiles => BackupInstallations.Any(item => item.Profiles.Count > 0);


    /// <summary>Gets an explicit explanation of the selection scope.</summary>
    public string ScopeDescription => _host.IsAllInstallationsScope
        ? "Choose whole installations below; every profile of a selected installation is backed up."
        : "Choose profiles from the active installation.";
    /// <summary>Heading and select-all label follow the scope: installations as a whole on the all-installations page, profiles otherwise.</summary>
    public string SelectStepTitle => IsBulkMode ? "1   Select installations" : "1   Select profiles";
    public string SelectAllLabel => IsBulkMode ? "Select all installations" : "Select all profiles";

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
                .ToArray(), anyProfileSuffices: IsBulkMode);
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
                NotifyBackupValidation();
    }

    private void OnOptionsChanged(object? sender, PropertyChangedEventArgs args) => NotifyBackupSummary();


    /// <summary>Restores form defaults and clears profile checkboxes, preserving activation and scope.</summary>
    [RelayCommand]
    public void ResetBackupForm()
    {
        if (!IsWorkspaceEnabled) return;
        Options.Reset();
        foreach (var profile in _host.Installations.SelectMany(item => item.Profiles)) profile.IsSelected = false;
    }

    /// <summary>Chooses the future archive destination without writing data.</summary>
    [RelayCommand]
    public async Task BrowseBackupPathAsync()
    {
        if (!IsWorkspaceEnabled || _pickBackupPath == null) return;
        var path = await _pickBackupPath(Options.BackupPath);
        if (!string.IsNullOrWhiteSpace(path)) Options.BackupPath = path;
    }


    /// <summary>Recomputes the profiles shown in the form (the active installation, or all of them) without altering stored profile selections.</summary>
    public void UpdateScope()
    {
        var previousScope = BackupInstallations.ToArray();
        BackupInstallations.Clear();
        if (_host.IsAllInstallationsScope) foreach (var item in _host.Installations) BackupInstallations.Add(item);
        else if (_host.ActiveInstallation != null) BackupInstallations.Add(_host.ActiveInstallation);
        foreach (var item in _host.Installations) item.IsWholeSelection = _host.IsAllInstallationsScope;
        if (!previousScope.SequenceEqual(BackupInstallations)) Options.SelectedPasswordSource = null;
        NotifyHostChanged();
        OnPropertyChanged(nameof(HasBackupScope)); OnPropertyChanged(nameof(HasBackupProfiles));
        OnPropertyChanged(nameof(AllProfilesSelected)); OnPropertyChanged(nameof(ScopeDescription));
        NotifyBackupSummary();
    }

    /// <summary>Called by the shell when discovery, other work or the scope flag changed state this page shows.</summary>
    public void NotifyHostChanged()
    {
        OnPropertyChanged(nameof(IsRefreshing)); OnPropertyChanged(nameof(DiscoveryMessage)); OnPropertyChanged(nameof(IsBulkMode)); OnPropertyChanged(nameof(SelectStepTitle)); OnPropertyChanged(nameof(SelectAllLabel)); OnPropertyChanged(nameof(ScopeDescription));
        OnPropertyChanged(nameof(ActiveDataDirectory)); OnPropertyChanged(nameof(IsWorkspaceEnabled));
        NotifyBackupValidation();
    }

    /// <summary>Called by the shell when one profile's backup checkbox changed.</summary>
    public void NotifyProfileSelectionChanged() { OnPropertyChanged(nameof(AllProfilesSelected)); NotifyBackupSummary(); }

    // Shell state the form's bindings read; the shell stays the owner.
    public bool IsRefreshing => _host.IsRefreshing;
    public string DiscoveryMessage => _host.DiscoveryMessage;
    public bool IsBulkMode => _host.IsAllInstallationsScope;
    public string ActiveDataDirectory => _host.ActiveInstallation?.AppInfo.UserDataDirectory ?? string.Empty;
    /// <summary>Raised when backup progress or feedback changed state the shell's status bar and gating depend on.</summary>
    public event Action? StateChanged;
    private bool _disposed;

    /// <summary>Creates the page over the shell's installations. <paramref name="pickBackupPath"/> is the host's save picker.</summary>
    public BackupPageViewModel(IBackupHost host, Func<DateTime>? clock = null, Func<string, Task<string?>>? pickBackupPath = null)
    {
        _host = host; _pickBackupPath = pickBackupPath;
        Options = new BackupOptionsViewModel(clock);
        Options.PropertyChanged += OnOptionsChanged;
    }

    /// <summary>Cancels a running backup, drops host callbacks and clears secret form text.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _backupCancellation?.Cancel();
        ConfirmBackupOverwrite = null; ConfirmUnencryptedExtensionData = null; ConfirmUnencryptedNativeSessions = null; ConfirmUnencryptedTabManagerPlus = null;
        ConfirmPasswordCsvArchiveSave = null; ConfirmRawPasswordPreservation = null; PasswordKeyUnlocker = null; PasswordBrowserState = null; ExtensionBrowserState = null;
        Options.PropertyChanged -= OnOptionsChanged;
        Options.ClearSecrets();
    }

    private readonly IBackupHost _host;
    private readonly Func<string, Task<string?>>? _pickBackupPath;

    private CancellationTokenSource? _backupCancellation;
    private string? _completedBackupPath;

    /// <summary>Gets or sets the host's explicit overwrite confirmation; no callback means replacement is declined.</summary>
    public Func<string, Task<bool>>? ConfirmBackupOverwrite { get; set; }

    /// <summary>Gets or sets explicit per-operation confirmation before saving raw extension data unencrypted.</summary>
    public Func<string, Task<bool>>? ConfirmUnencryptedExtensionData { get; set; }

    /// <summary>Gets or sets controlled process observation for alternate hosts/tests; null uses the actual host.</summary>
    public Func<ProcessPresence>? ExtensionBrowserState { get; set; }

    /// <summary>Gets or sets explicit confirmation before each unencrypted native-session save.</summary>
    public Func<string, Task<bool>>? ConfirmUnencryptedNativeSessions { get; set; }

    /// <summary>Gets per-save confirmation that unencrypted saved windows expose URLs, titles and private records.</summary>
    public Func<string, Task<bool>>? ConfirmUnencryptedTabManagerPlus { get; set; }

    /// <summary>Fresh raw-or-cancel choice. Called from the archive worker; the host must dispatch its UI.</summary>
    public Func<PasswordRawFallbackWarning, CancellationToken, Task<bool>>? ConfirmRawPasswordPreservation { get; set; }
    private Func<PasswordCsvArchiveWarning, CancellationToken, Task<bool>>? _confirmPasswordCsvArchiveSave;
    /// <summary>Fresh destination-specific approval for CSV entries, including encrypted archives. Missing host consent blocks CSV.</summary>
    public Func<PasswordCsvArchiveWarning, CancellationToken, Task<bool>>? ConfirmPasswordCsvArchiveSave
    {
        get => _confirmPasswordCsvArchiveSave;
        set { _confirmPasswordCsvArchiveSave = value; NotifyBackupValidation(); }
    }
    /// <summary>Controlled host/test observation; null uses the native browser process probe.</summary>
    public Func<ProcessPresence>? PasswordBrowserState { get; set; }
    /// <summary>Optional host/test owned-key adapter; the UI's default uses native key access only on an explicit operation.</summary>
    public Func<BraveProfileInfo, ReadOnlyMemory<byte>, CancellationToken, PasswordKeyMaterial>? PasswordKeyUnlocker { get; set; }

    /// <summary>Gets whether one frozen archive request is currently running.</summary>
    [ObservableProperty] private bool _isBackupRunning;

    /// <summary>Gets actual stage/profile progress; no estimated byte percentage is fabricated.</summary>
    [ObservableProperty] private string _backupStage = string.Empty;

    /// <summary>Gets the current outcome or actionable validation error.</summary>
    [ObservableProperty] private string _backupMessage = string.Empty;

    /// <summary>Gets a report without credentials, bookmark contents, paths or profile names.</summary>
    [ObservableProperty] private string _backupReport = string.Empty;

    /// <summary>Gets whether the in-app report is expanded.</summary>
    [ObservableProperty] private bool _showBackupReport;

    /// <summary>Gets whether the latest operation published a verified archive.</summary>
    [ObservableProperty] private bool _backupSucceeded;

    /// <summary>Gets whether profile/navigation controls may change while no backup is running.</summary>
    public bool IsWorkspaceEnabled => !_host.IsOtherWorkBusy && !IsBackupRunning;

    /// <summary>Gets whether operation feedback is present.</summary>
    public bool HasBackupFeedback => !string.IsNullOrEmpty(BackupMessage);

    /// <summary>Gets whether a sanitized report is available.</summary>
    public bool HasBackupReport => !string.IsNullOrEmpty(BackupReport);

    /// <summary>Gets the validation result for the supported-category archive action.</summary>
    public string BackupAvailability => IsBackupRunning
        ? "Backup in progress; the current selection is frozen."
        : !HasBackupScope || !BackupInstallations.Any(item => item.Profiles.Any(profile => profile.IsSelected))
            ? "Select at least one profile for backup."
            : !Options.Categories.Any(item => item.IsSelected)
                ? "Select supported Bookmarks, Settings, Extensions, Sessions and/or TabManagerPlus."
                : !string.IsNullOrEmpty(Options.PasswordModeValidation)
                    ? Options.PasswordModeValidation
                : !string.IsNullOrEmpty(PasswordCsvArchiveValidation)
                    ? PasswordCsvArchiveValidation
                : Options.Categories.Any(item => item.IsSelected && !BackupRules.IsSupportedCategory(item.Id))
                    ? "Bookmarks, Settings, Extensions, persisted Sessions and supported TabManagerPlus saved windows are available. Deselect other categories to create an archive."
                    : Options.EncryptBackup && !string.IsNullOrEmpty(Options.PasswordValidation)
                        ? Options.PasswordValidation
                        : !string.IsNullOrEmpty(BackupDestinationValidation)
                            ? BackupDestinationValidation
                            : "Ready to create a backup. Passwords, Extensions and TabManagerPlus require Brave closed. Restore is not available yet.";

    /// <summary>Checks metadata and host consent availability only; never probes password sources.</summary>
    private string PasswordCsvArchiveValidation => !Options.PasswordsSelected || Options.ProtectPasswords ? string.Empty
        : BackupInstallations.Any(item => item.Profiles.Any(profile => profile.IsSelected) &&
            !BravePasswordCsvExport.SupportsVersion(item.AppInfo.Version))
            ? "Password CSV backup supports only the researched Brave 1.102.13 version profile. Use Protect passwords for other versions."
        : ConfirmPasswordCsvArchiveSave is null ? "A plaintext password CSV confirmation dialog is required before backup."
        : string.Empty;

    private string BackupDestinationValidation => BackupRules.DestinationProblem(Options.BackupPath);

    private bool CanCreateBackup() => !_disposed && IsWorkspaceEnabled &&
                                      BackupInstallations.Any(item =>
                                          item.Profiles.Any(profile => profile.IsSelected)) &&
                                      Options.Categories.Any(item => item.IsSelected) &&
                                      Options.Categories.All(item => !item.IsSelected || BackupRules.IsSupportedCategory(item.Id)) &&
                                      string.IsNullOrEmpty(Options.PasswordModeValidation) &&
                                      string.IsNullOrEmpty(PasswordCsvArchiveValidation) &&
                                      (!Options.EncryptBackup || string.IsNullOrEmpty(Options.PasswordValidation)) &&
                                      string.IsNullOrEmpty(BackupDestinationValidation);

    private void NotifyBackupValidation()
    {
        OnPropertyChanged(nameof(BackupAvailability));
        CreateBackupCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Creates a verified supported-category archive from an immutable copy of the current form choices.</summary>
    [RelayCommand(CanExecute = nameof(CanCreateBackup))]
    public async Task CreateBackupAsync()
    {
        if (!CanCreateBackup()) return;
        var selections = BackupInstallations.Select(item => new BraveBackupSelection(item.AppInfo,
                item.Profiles.Where(profile => profile.IsSelected).Select(profile => profile.ProfileInfo).ToArray()) { SkipMissingCategories = IsBulkMode })
            .Where(item => item.Profiles.Count > 0).ToArray();
        var categories = Options.Categories.Where(item => item.IsSelected).Select(item => item.Id).ToArray();
        var includeNativeSessions = Options.IncludeNativeSessionFiles;
        var destination = Options.BackupPath;
        var password = Options.EncryptBackup ? Options.Password : null;
        var selectedPasswordSource = Options.SelectedPasswordSource;
        var protectPasswords = Options.ProtectPasswords;
        var consents = new BackupConsents
        {
            ConfirmOverwrite = ConfirmBackupOverwrite,
            ConfirmUnencryptedExtensionData = ConfirmUnencryptedExtensionData,
            ConfirmUnencryptedNativeSessions = ConfirmUnencryptedNativeSessions,
            ConfirmUnencryptedTabManagerPlus = ConfirmUnencryptedTabManagerPlus,
            ConfirmRawPasswordPreservation = ConfirmRawPasswordPreservation,
            ConfirmPasswordCsvArchiveSave = ConfirmPasswordCsvArchiveSave
        };
        var passwordChoice = categories.Contains("passwords")
            ? new BackupPasswordChoice(protectPasswords, selectedPasswordSource!.Provider, PasswordBrowserState, PasswordKeyUnlocker)
            : null;
        var request = new BackupRequest(selections, categories, includeNativeSessions, destination, password,
            Options.Compression.ToLowerInvariant(), _host.Installations.Select(item => item.AppInfo.UserDataDirectory).ToArray(),
            typeof(BackupPageViewModel).Assembly.GetName().Version?.ToString() ?? "Unknown", passwordChoice, ExtensionBrowserState);
        _backupCancellation = new CancellationTokenSource();
        var operationCancellation = _backupCancellation;
        var token = operationCancellation.Token;
        IsBackupRunning = true;
        BackupSucceeded = false;
        _completedBackupPath = null;
        BackupMessage = string.Empty;
        BackupReport = string.Empty;
        ShowBackupReport = false;
        BackupStage = "Validating";
        var progress = new Progress<BackupProgress>(value =>
        {
            if (!_disposed && IsBackupRunning && ReferenceEquals(_backupCancellation, operationCancellation))
                BackupStage = $"{value.Stage} · profiles {value.CompletedProfiles}/{value.TotalProfiles}";
        });
        try
        {
            var outcome = await BackupOperation.RunAsync(request, consents, progress, token);
            if (_disposed) return;
            _completedBackupPath = outcome.Destination;
            BackupSucceeded = outcome.Kind == BackupOutcomeKind.Succeeded;
            BackupMessage = outcome.Message;
            BackupReport = outcome.Report;
        }
        finally
        {
            password = null;
            Options.ClearSecrets();
            _backupCancellation.Dispose();
            _backupCancellation = null;
            IsBackupRunning = false;
        }
    }

    /// <summary>Requests cancellation before publication; the writer removes incomplete output.</summary>
    [RelayCommand]
    public void CancelBackup() => _backupCancellation?.Cancel();

    /// <summary>Shows or hides the latest sanitized operation report within the application.</summary>
    [RelayCommand]
    public void ToggleBackupReport() => ShowBackupReport = !ShowBackupReport;

    /// <summary>Opens the actual completed archive's folder through Platform.</summary>
    [RelayCommand]
    public void OpenBackupFolder()
    {
        if (!BackupSucceeded || _completedBackupPath == null) return;
        try
        {
            BackupFileOperations.OpenFolder(Path.GetDirectoryName(_completedBackupPath)!);
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception
                                          or UnauthorizedAccessException)
        {
            BackupMessage = "The backup was saved, but its destination folder could not be opened.";
        }
    }

    partial void OnIsBackupRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowBackupActions));
        StateChanged?.Invoke();
    }

    partial void OnBackupStageChanged(string value) => StateChanged?.Invoke();

    partial void OnBackupMessageChanged(string value)
    {
        OnPropertyChanged(nameof(HasBackupFeedback));
        OnPropertyChanged(nameof(ShowBackupActions));
        StateChanged?.Invoke();
    }

    partial void OnBackupReportChanged(string value) => OnPropertyChanged(nameof(HasBackupReport));

}
