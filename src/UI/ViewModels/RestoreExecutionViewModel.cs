using System.IO;
using BraveBackup.Backup.Restore;
using BraveBackup.Application.Export;
using BraveBackup.Backup.Categories.Passwords;
using BraveBackup.Backup.Categories.Passwords.Csv;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Extensions;
using BraveBackup.Extensions.TabManagerPlus;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BraveBackup.Application.Restore;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Platform.Files;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BraveBackup.UI.ViewModels;

/// <summary>One restored component shown in the checklist. Mirrors a <see cref="RestoreChecklistEntry"/>.</summary>
public sealed partial class RestoreChecklistItem : ObservableObject
{
    public string Installation { get; }
    public string Profile { get; }
    public string Category { get; }
    public string Label => $"{Installation} › {Profile} › {Category}";
    [ObservableProperty] private bool _isDone;
    public RestoreChecklistItem(string installation, string profile, string category) { Installation = installation; Profile = profile; Category = category; }
}

/// <summary>
/// Presentation of the reviewed restore flow (accepted controls 10–14). The flow itself — phases, engine calls, pause/rollback/resume,
/// report — lives in <see cref="RestoreOperation"/> (Application); this model mirrors its state into bindable properties, gates the commands
/// on the planning and safety models, and supplies the UI-thread dispatcher and pickers.
/// </summary>
public sealed partial class RestoreExecutionViewModel : ViewModelBase, IDisposable
{
    public delegate BraveProfileRestoreSession SessionFactory(string archive, string? archivePassword,
        IReadOnlyList<BraveProfileRestoreItem> items, string recoveryDirectory, string? safetyPassword, CancellationToken token);

    private readonly RestorePlanningViewModel _planning;
    private readonly RestoreSafetyOptionsViewModel _safety;
    private readonly Func<string?> _archivePassword;
    private readonly RestoreOperation _operation;

    /// <summary>Creates the session; replaceable so tests can supply a stopped-browser observer.</summary>
    public SessionFactory CreateSession { get; set; } = (archive, password, items, folder, safety, token) =>
        BraveProfileRestoreSession.Create(archive, password, items, folder, safety, null, token);
    /// <summary>Marshals engine callbacks to the UI thread.</summary>
    public Action<Action> Post { get; set; } = action => Avalonia.Threading.Dispatcher.UIThread.Post(action);
    public Action<string> OpenFolder { get; set; } = BackupFileOperations.OpenFolder;
    /// <summary>Chooses a new report file; null cancels.</summary>
    public Func<Task<string?>>? PickReportFile { get; set; }

    public ObservableCollection<RestoreChecklistItem> Checklist { get; } = [];
    [ObservableProperty] private RestorePhase _phase;
    [ObservableProperty] private string _reviewText = string.Empty;
    [ObservableProperty] private string _message = string.Empty;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private bool _isIndeterminate;
    [ObservableProperty] private bool _rollbackPromptVisible;
    [ObservableProperty] private string _report = string.Empty;
    [ObservableProperty] private string _closeNotice = string.Empty;

    public RestoreExecutionViewModel(RestorePlanningViewModel planning, RestoreSafetyOptionsViewModel safety, Func<string?> archivePassword, Action clearArchivePassword)
    {
        _planning = planning; _safety = safety; _archivePassword = archivePassword;
        _operation = new RestoreOperation(
            (archive, password, items, folder, safetyPassword, token) =>
            {
                // The automatic safety backup lives in an app-managed folder that may not exist yet; it is created owner-only.
                if (safetyPassword is null) BackupFileOperations.CreatePrivateDirectory(folder);
                return CreateSession(archive, password, items, folder, safetyPassword, token);
            },
            action => Post(action),
            () => { _safety.ClearSecrets(); clearArchivePassword(); });
        _operation.Changed += Sync;
        planning.PropertyChanged += (_, _) => { ReviewCommand.NotifyCanExecuteChanged(); RestoreCommand.NotifyCanExecuteChanged(); PrepareStoreInstallCommand.NotifyCanExecuteChanged(); ExportSavedWindowsCommand.NotifyCanExecuteChanged(); ExportSessionCommand.NotifyCanExecuteChanged(); ExportPasswordsCommand.NotifyCanExecuteChanged(); OnPropertyChanged(nameof(CanExportPasswords)); OnPropertyChanged(nameof(CanExportSession)); OnPropertyChanged(nameof(CanExportSavedWindows)); OnPropertyChanged(nameof(CanPrepareStoreInstall)); };
        safety.PropertyChanged += (_, _) => { ReviewCommand.NotifyCanExecuteChanged(); RestoreCommand.NotifyCanExecuteChanged(); };
    }

    public bool HasMessage => Message.Length != 0;
    public bool HasCloseNotice => CloseNotice.Length != 0;
    partial void OnMessageChanged(string value) => OnPropertyChanged(nameof(HasMessage));
    partial void OnCloseNoticeChanged(string value) => OnPropertyChanged(nameof(HasCloseNotice));
    public bool IsIdle => _operation.IsIdle;
    public bool CanReviewNow => _operation.IsIdle && _planning.IsReadyForReview && _safety.IsValid;
    public bool IsReviewing => Phase == RestorePhase.Reviewing;
    /// <summary>The bar stays visible with its final value after a result so the outcome can be read at a glance.</summary>
    public bool ShowProgress => IsOperationOpen;
    public bool ShowChecklist => Checklist.Count > 0 && Phase > RestorePhase.Reviewing;
    public bool IsPaused => _operation.IsPaused;
    public bool CanRequestPause => _operation.CanRequestPause;
    public bool IsFinished => _operation.IsFinished;
    /// <summary>True when the safety backup is the automatic one the user may keep or delete when the restore ends.</summary>
    public bool IsSafetyAutomatic => _safety.IsAutomatic;
    /// <summary>True when the finished restore's automatic safety backup can be deleted.</summary>
    public bool CanDeleteSafetyBackup => _operation.CanDeleteSafetyBackup && _safety.IsAutomatic;
    /// <summary>A restore that finished or failed may still be rolled back from its safety backup while its session is kept.</summary>
    public bool CanOfferRollback => _operation.CanOfferRollback;
    /// <summary>True while the page must keep its state: the session is writing, paused, or its result is still shown.</summary>
    public bool IsOperationOpen => _operation.IsOperationOpen;
    /// <summary>True while closing the application would interrupt a write.</summary>
    public bool IsCloseBlocked => _operation.IsCloseBlocked;
    public string Title => Phase switch
    {
        RestorePhase.Preparing => "Preparing safety backup", RestorePhase.Running => "Restoring", RestorePhase.Pausing => "Pausing…",
        RestorePhase.Paused => "Restoration paused", RestorePhase.RollingBack => "Rolling back", RestorePhase.Completed => "Restored",
        RestorePhase.RolledBack => "Rolled back", RestorePhase.RecoveryIncomplete => "Recovery incomplete", RestorePhase.Failed => "Restore failed", _ => string.Empty
    };
    /// <summary>Folder that holds the retained encrypted safety backup and journal.</summary>
    public string? SafetyFolder => _operation.SafetyFolder;

    /// <summary>Copies the operation's state into the bindable properties; runs on the thread that changed the state.</summary>
    private void Sync()
    {
        SyncChecklist();
        Message = _operation.Message; ReviewText = _operation.ReviewText; Progress = _operation.Progress; IsIndeterminate = _operation.IsIndeterminate;
        RollbackPromptVisible = _operation.RollbackPromptVisible; Report = _operation.Report;
        var phaseChanged = Phase != _operation.Phase;
        Phase = _operation.Phase;
        // Derived values can change without the phase changing (for example once a session is released).
        OnPropertyChanged(nameof(CanOfferRollback));
        if (!phaseChanged) OnPropertyChanged(nameof(ShowChecklist));
    }

    private void SyncChecklist()
    {
        var entries = _operation.Checklist;
        var same = entries.Count == Checklist.Count && entries.Select((e, i) => Checklist[i].Installation == e.Installation && Checklist[i].Profile == e.Profile && Checklist[i].Category == e.Category).All(x => x);
        if (!same)
        {
            Checklist.Clear();
            foreach (var entry in entries) Checklist.Add(new(entry.Installation, entry.Profile, entry.Category));
        }
        for (var i = 0; i < entries.Count; i++) Checklist[i].IsDone = entries[i].IsDone;
    }

    partial void OnPhaseChanged(RestorePhase value)
    {
        foreach (var name in new[] { nameof(IsIdle), nameof(CanReviewNow), nameof(IsReviewing), nameof(ShowProgress), nameof(ShowChecklist), nameof(IsPaused),
                     nameof(CanRequestPause), nameof(IsFinished), nameof(IsSafetyAutomatic), nameof(CanDeleteSafetyBackup), nameof(CanOfferRollback), nameof(IsOperationOpen), nameof(IsCloseBlocked), nameof(Title), nameof(SafetyFolder) })
            OnPropertyChanged(name);
        ReviewCommand.NotifyCanExecuteChanged(); RestoreCommand.NotifyCanExecuteChanged(); DoneAndDeleteSafetyBackupCommand.NotifyCanExecuteChanged(); CancelRestoreCommand.NotifyCanExecuteChanged(); ResumeCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Creates and validates the frozen restore; nothing is written. The result is shown for confirmation.</summary>
    [RelayCommand(CanExecute = nameof(CanReviewNow))]
    private async Task ReviewAsync()
    {
        if (!CanReviewNow) return;
        var items = _planning.FreezeSelection();
        if (items.Count == 0) return;
        await _operation.ReviewAsync(_planning.SourcePath, _archivePassword(), items, _safety.EffectiveFolder, _safety.EffectivePassword);
    }

    /// <summary>
    /// The one action on the page: freezes the selection (validating everything, writing nothing), then creates the safety backup and
    /// restores. The summary beside the selection is the review, so there is no second confirmation step. Any validation failure
    /// stops after the first step with nothing changed.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanReviewNow))]
    private async Task RestoreAsync()
    {
        await ReviewAsync();
        if (Phase == RestorePhase.Reviewing) await ConfirmAsync();
    }

    /// <summary>Chooses a new file for the saved-windows export; set by the window.</summary>
    public Func<string, Task<string?>>? PickSavedWindowsFile { get; set; }
    [ObservableProperty] private string _savedWindowsText = string.Empty;
    public bool HasSavedWindowsText => SavedWindowsText.Length != 0;
    partial void OnSavedWindowsTextChanged(string value) => OnPropertyChanged(nameof(HasSavedWindowsText));
    /// <summary>True when exactly one selected backed-up profile holds Tab Manager Plus saved windows.</summary>
    public bool CanExportSavedWindows => _operation.IsIdle && _planning.SavedWindowSources.Count == 1;

    /// <summary>
    /// Writes the profile's saved windows as Tab Manager Plus's own sessions file for its Options → Import. Nothing in Brave or its profiles is touched, so
    /// Brave may stay open (the import needs it open).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExportSavedWindows))]
    private async Task ExportSavedWindowsAsync()
    {
        if (_planning.SavedWindowSources is not [var source] || PickSavedWindowsFile is null) return;
        var archive = _planning.SourcePath; var password = _archivePassword();
        try
        {
            var path = await PickSavedWindowsFile(SavedWindowsExport.FileName(DateTime.Now)); if (string.IsNullOrWhiteSpace(path)) return;
            var result = await Task.Run(() => SavedWindowsExportOperation.Export(archive, password, source.SourceId, path));
            SavedWindowsText = $"Saved {result.Windows} window(s) with {result.Tabs} tab(s) to {result.Path}" +
                               (result.SkippedWithoutTabs > 0 ? $" ({result.SkippedWithoutTabs} without tabs left out)" : string.Empty) +
                               ". In Brave open Tab Manager Plus → Options → Import and choose this file; windows it already has are skipped.";
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        { SavedWindowsText = exception is IOException ? "The file could not be created. Choose a new file outside browser data." : exception.Message; }
    }

    /// <summary>Fresh plaintext-save confirmation for the exact destination; set by the window. Without it nothing is saved.</summary>
    public Func<PasswordCsvExportWarning, CancellationToken, Task<bool>>? ConfirmPasswordsSave { get; set; }
    [ObservableProperty] private string _passwordsExportText = string.Empty;
    public bool HasPasswordsExportText => PasswordsExportText.Length != 0;
    partial void OnPasswordsExportTextChanged(string value) => OnPropertyChanged(nameof(HasPasswordsExportText));
    /// <summary>True when exactly one selected backed-up profile holds protected portable passwords.</summary>
    public bool CanExportPasswords => _operation.IsIdle && _planning.PasswordSources.Count == 1;

    /// <summary>
    /// Saves the profile's backed-up passwords as the CSV Brave's password manager imports. The file is plaintext, so the save only happens after the
    /// window shows the warning for the exact destination and the user approves it; nothing in Brave or its profiles is touched.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExportPasswords))]
    private async Task ExportPasswordsAsync()
    {
        if (_planning.PasswordSources is not [var source] || PickSavedWindowsFile is null || ConfirmPasswordsSave is null) return;
        var archive = _planning.SourcePath; var password = _archivePassword();
        try
        {
            var path = await PickSavedWindowsFile("brave-passwords.csv"); if (string.IsNullOrWhiteSpace(path)) return;
            var result = await BravePasswordsExport.ExportAsync(archive, password, source.SourceId, path, ConfirmPasswordsSave);
            PasswordsExportText = $"Saved {result.Rows} login(s) to {result.Destination}" +
                                  (result.Duplicates > 0 ? $" ({result.Duplicates} duplicate(s) left out)" : string.Empty) +
                                  ". This file is readable by anyone with access to it: import it in Brave (Passwords → Settings → Import passwords), then delete it securely.";
        }
        catch (OperationCanceledException) { PasswordsExportText = "Nothing was saved."; }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        { PasswordsExportText = exception is BackupOperationException ? exception.Message : "The passwords could not be exported. Check the file location and the backup password."; }
    }

    [ObservableProperty] private string _sessionExportText = string.Empty;
    public bool HasSessionExportText => SessionExportText.Length != 0;
    partial void OnSessionExportTextChanged(string value) => OnPropertyChanged(nameof(HasSessionExportText));
    /// <summary>True when exactly one selected backed-up profile holds a portable session.</summary>
    public bool CanExportSession => _operation.IsIdle && _planning.SessionSources.Count == 1;

    /// <summary>Writes the profile's backed-up session as a bookmarks HTML file (a folder per window) for Brave's Import bookmarks; nothing in Brave is touched.</summary>
    [RelayCommand(CanExecute = nameof(CanExportSession))]
    private async Task ExportSessionAsync()
    {
        if (_planning.SessionSources is not [var source] || PickSavedWindowsFile is null) return;
        var archive = _planning.SourcePath; var password = _archivePassword();
        try
        {
            var path = await PickSavedWindowsFile($"brave-session-{DateTime.Now:yyyy-MM-dd}.html"); if (string.IsNullOrWhiteSpace(path)) return;
            var result = await SessionsExportOperation.ExportAsync(archive, password, source.SourceId, path);
            SessionExportText = $"Saved {result.Windows} window(s) with {result.Tabs} tab(s) to {result.Path}" +
                                (result.SkippedScripts > 0 ? $" ({result.SkippedScripts} script link(s) left out)" : string.Empty) +
                                ". In Brave choose Bookmarks → Import bookmarks and settings → Bookmarks HTML file; each window becomes a folder you can open with \"Open all\".";
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        { SessionExportText = exception is IOException ? "The file could not be created. Choose a new file outside browser data." : exception.Message; }
    }

    [ObservableProperty] private string _storeInstallText = string.Empty;
    public bool HasStoreInstallText => StoreInstallText.Length != 0;
    partial void OnStoreInstallTextChanged(string value) => OnPropertyChanged(nameof(HasStoreInstallText));
    private RestorePlannedItem? StoreInstallItem => _planning.FreezeSelection().FirstOrDefault(i => i.EffectiveCategories.Contains(BraveExtensionsRestore.CategoryId));
    /// <summary>True when Extensions is selected, Brave is closed and the host supports the Web Store install step.</summary>
    public bool CanPrepareStoreInstall => BraveExtensionsStoreInstall.IsSupportedHost && _operation.IsIdle && StoreInstallItem is not null;

    /// <summary>
    /// Writes the install files that make Brave install the backed-up Web Store extensions on its next start (current Store version; the backed-up version
    /// cannot be requested). Only writes new files into the installation's External Extensions folder; nothing else is changed.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanPrepareStoreInstall))]
    private async Task PrepareStoreInstallAsync()
    {
        if (StoreInstallItem is not { } item) return;
        var archive = _planning.SourcePath; var password = _archivePassword();
        try
        {
            var result = await Task.Run(() => BraveExtensionsStoreInstall.Prepare(archive, password, item.SourceId, item.Installation, item.Profile));
            var lines = result.Prepared.Select(p => $"• {p.Label} (backed up as version {p.BackedUpVersion}; Brave installs the current Store version)")
                .Concat(result.Skipped.Select(x => $"• {x.Label}: {x.Reason}"));
            StoreInstallText = result.Prepared.Count == 0
                ? "Nothing to install.\n" + string.Join("\n", lines)
                : "Prepared. Now start Brave and wait until the extensions appear (internet needed), then close Brave and restore the data. Keep the install files: Brave would uninstall the extensions if they were removed. The install applies to every profile of this installation that lacks the extension.\n" + string.Join("\n", lines);
        }
        catch (IOException) { StoreInstallText = "Close Brave first, then try again. Nothing was written."; }
        catch (Exception exception) when (exception is InvalidDataException or UnauthorizedAccessException) { StoreInstallText = exception.Message; }
    }

    /// <summary>Discards the review and any retained targets; nothing was written.</summary>
    [RelayCommand]
    private void CancelReview() => _operation.CancelReview();

    /// <summary>Explicit approval: creates and verifies the safety backup, then restores.</summary>
    [RelayCommand]
    private Task ConfirmAsync() => _operation.ConfirmAsync();

    /// <summary>Requests a pause at the next safe write boundary; it does not roll back or end the restore.</summary>
    [RelayCommand(CanExecute = nameof(CanRequestPause))]
    private void CancelRestore() => _operation.RequestPause();

    /// <summary>Leaves the paused restore paused: no rollback, no resume.</summary>
    [RelayCommand]
    private void NotNow() => _operation.DeclineRollback();

    /// <summary>Offers rollback of a finished or failed restore, using the same confirmation as after a pause.</summary>
    [RelayCommand]
    private void OfferRollback() => _operation.OfferRollback();

    /// <summary>Continues only after the engine revalidates source, destinations and stopped-browser state.</summary>
    [RelayCommand(CanExecute = nameof(IsPaused))]
    private Task ResumeAsync() => _operation.ResumeAsync();

    /// <summary>Explicitly approved rollback from the verified safety backup.</summary>
    [RelayCommand]
    private Task RollBackAsync() => _operation.RollBackAsync();

    [RelayCommand]
    private void OpenSafetyFolder() => _operation.OpenSafetyFolder(OpenFolder);

    /// <summary>Saves the value-free report to a new file chosen by the user; never overwrites.</summary>
    [RelayCommand]
    private Task SaveReportAsync() => _operation.SaveReportAsync(PickReportFile);

    /// <summary>Dismisses a finished result, keeping the safety backup: releases the session, clears secrets and returns to the idle page.</summary>
    [RelayCommand]
    private void Done() => _operation.Done();

    /// <summary>Dismisses a finished result and deletes the automatic safety backup, which ends the ability to roll this restore back.</summary>
    [RelayCommand(CanExecute = nameof(CanDeleteSafetyBackup))]
    private void DoneAndDeleteSafetyBackup() => _operation.Done(deleteSafetyBackup: true);

    /// <summary>Called by the window when it is asked to close; tells the user why closing is blocked while writing.</summary>
    public bool TryClose()
    {
        if (!IsCloseBlocked) { CloseNotice = string.Empty; return true; }
        CloseNotice = "Restoration is in progress. Pause or let it finish before closing BraveBackup.";
        return false;
    }

    /// <summary>Requests a pause and releases the session; recovery artifacts stay on disk. A running write finishes first.</summary>
    public void Dispose() { ConfirmPasswordsSave = null; _operation.Dispose(); }
}
