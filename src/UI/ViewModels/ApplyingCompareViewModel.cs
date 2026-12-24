using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Linq;
using System.Threading.Tasks;
using BraveBackup.Application.Restore;
using BraveBackup.Platform.Processes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BraveBackup.UI.ViewModels;

/// <summary>
/// A compare window that can write what the user copied. Into an installed profile it hosts one <see cref="RestoreOperation"/> (Brave closed, automatic safety
/// backup, exact rollback) and shows its progress, report, rollback prompt and the Done / Abort buttons; into a backup or an export folder it runs
/// <see cref="WriteBackAsync"/> (a new file is swapped in, the old one is kept as <c>.previous</c>). The derived window decides what is pending and builds the
/// write; nothing is written before its Apply command runs one of them.
/// </summary>
public abstract partial class ApplyingCompareViewModel : AlignedTreesViewModel, IDisposable
{
    private bool _disposed;

    /// <summary>Creates the host; <paramref name="safetyFolder"/> is the app-managed folder for the automatic safety backup (null uses the default).</summary>
    protected ApplyingCompareViewModel(string? safetyFolder) => Safety = new RestoreSafetyOptionsViewModel(safetyFolder);

    /// <summary>Gets the safety-backup location options.</summary>
    protected RestoreSafetyOptionsViewModel Safety { get; }

    /// <summary>Gets the write that is running or whose result is shown; null when none.</summary>
    protected RestoreOperation? Operation { get; set; }

    /// <summary>Gets the progress list of the running write.</summary>
    public ObservableCollection<string> Checklist { get; } = [];

    /// <summary>Marshals engine callbacks to the UI thread; replaceable in tests.</summary>
    public Action<Action> Post { get; set; } = action => Avalonia.Threading.Dispatcher.UIThread.Post(action);

    /// <summary>Test/host process observation for the write; null uses the actual host.</summary>
    public Func<BraveBackup.Platform.Processes.ProcessPresence>? ObserveBrowserState { get; set; }

    /// <summary>Closes Brave for a write and opens it again afterwards; null (tests) leaves an open Brave to block the write.</summary>
    public IBrowserProcessControl? Browsers { get; set; }

    /// <summary>Closes the window; set by the window.</summary>
    public Action? Close { get; set; }

    [ObservableProperty] private string _message = string.Empty;
    [ObservableProperty] private RestorePhase _phase;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private bool _rollbackPromptVisible;
    [ObservableProperty] private string _report = string.Empty;
    [ObservableProperty] private bool _isBusy;

    /// <summary>Gets or sets the password of the encrypted backup that is about to be written into; asked for at Apply, used once and not kept.</summary>
    [ObservableProperty] private string _targetPassword = string.Empty;

    /// <summary>Gets whether a backup or an export folder was rewritten; the trees are older than the file now, so the window only shows the result and can be closed.</summary>
    [ObservableProperty] private bool _isWrittenBack;

    /// <summary>Gets whether the pending write goes into an encrypted backup, so its password is asked for.</summary>
    public virtual bool NeedsTargetPassword => false;

    /// <summary>Gets the sentence explaining what Apply does to the receiving side (an installed profile, a backup or an export folder).</summary>
    public virtual string ApplyNote => string.Empty;

    /// <summary>Gets whether there is a message to show (not when the status line already says the same).</summary>
    public bool HasMessage => Message.Length != 0 && Message != Status;

    /// <inheritdoc />
    protected override void StatusChanged() => OnPropertyChanged(nameof(HasMessage));

    /// <summary>Gets whether a write is running or its result is still shown.</summary>
    public bool IsOperationOpen => Phase >= RestorePhase.Preparing;

    /// <summary>Gets whether the write has ended (done, rolled back or failed).</summary>
    public bool IsFinished => Phase is RestorePhase.Completed or RestorePhase.RolledBack or RestorePhase.Failed or RestorePhase.RecoveryIncomplete;

    /// <summary>Gets whether the finished write can still be rolled back.</summary>
    public bool CanOfferRollback => Operation?.CanOfferRollback == true;

    /// <summary>Gets whether the automatic safety backup can be deleted now.</summary>
    public bool CanDeleteSafetyBackup => Operation?.CanDeleteSafetyBackup == true;

    /// <summary>True while closing the window would interrupt a write.</summary>
    public bool IsCloseBlocked => Operation?.IsCloseBlocked == true;

    /// <summary>Gets whether the user may change what is pending (not while a write is busy or its result is shown).</summary>
    public bool CanChange => !IsBusy && !IsOperationOpen && !IsWrittenBack && !IsAskingBrowser;

    /// <summary>Gets the question shown while the user decides whether an open Brave may be closed for the write; empty otherwise.</summary>
    [ObservableProperty] private string _browserQuestion = string.Empty;

    /// <summary>Gets whether the open-Brave question is shown.</summary>
    public bool IsAskingBrowser => BrowserQuestion.Length != 0;

    private TaskCompletionSource<bool>? _answer;
    private readonly List<BrowserInstallation> _closedBrowsers = [], _touchedBrowsers = [];

    partial void OnBrowserQuestionChanged(string value) { OnPropertyChanged(nameof(IsAskingBrowser)); Changed(); }

    /// <summary>Answers the open-Brave question: close it, apply, open it again.</summary>
    [RelayCommand] private void CloseBrowserAndApply() => _answer?.TrySetResult(true);

    /// <summary>Answers the open-Brave question: leave it open, write nothing.</summary>
    [RelayCommand] private void KeepBrowserOpen() => _answer?.TrySetResult(false);

    /// <summary>
    /// Makes sure the installation is not running. An open one is closed only after the user agrees (asked through <see cref="BrowserQuestion"/>) and only the
    /// way a user closes it, never killed; it is opened again by <see cref="ReopenBrowsers"/>. A refusal or a Brave that stays open writes nothing.
    /// </summary>
    /// <returns>True when the write may go on.</returns>
    protected Task<bool> EnsureBrowserClosedAsync(BrowserInstallation installation) => EnsureBrowsersClosedAsync([installation]);

    /// <summary>Like <see cref="EnsureBrowserClosedAsync"/> for several installations: one question covers all the open ones, which are then closed together.</summary>
    protected async Task<bool> EnsureBrowsersClosedAsync(IReadOnlyList<BrowserInstallation> installations)
    {
        if (Browsers is not { } browsers) return true;
        var running = new List<BrowserInstallation>();
        foreach (var installation in installations.Distinct())
            if (await Task.Run(() => browsers.Observe(installation)) == ProcessPresence.Running) running.Add(installation); // unknown: the engine refuses
        if (running.Count == 0) return true;
        _answer = new TaskCompletionSource<bool>();
        BrowserQuestion = running.Count == 1
            ? "Brave is open on the profile that receives the changes. It must be closed to apply them; its windows are restored when it is opened again. Close Brave, apply the changes and open it again?"
            : "Brave is open on the profiles that receive the changes. It must be closed to apply them; its windows are restored when it is opened again. Close both, apply the changes and open them again?";
        var agreed = await _answer.Task;
        _answer = null; BrowserQuestion = string.Empty;
        if (!agreed) { Message = "Brave was left open; nothing was written."; return false; }
        IsBusy = true;
        try
        {
            foreach (var installation in running)
            {
                if (!await browsers.CloseAsync(installation, TimeSpan.FromSeconds(30))) { Message = "Brave did not close in time. Close it yourself and press Apply again; nothing was written."; return false; }
                _closedBrowsers.Add(installation); if (!_touchedBrowsers.Contains(installation)) _touchedBrowsers.Add(installation);
            }
        }
        finally { IsBusy = false; }
        return true;
    }

    /// <summary>Opens again every Brave this window closed, as soon as its write is over (a rollback closes it again, after asking).</summary>
    protected void ReopenBrowsers()
    {
        var paths = _closedBrowsers.ToList(); _closedBrowsers.Clear();
        foreach (var installation in paths)
            try { Browsers?.Launch(installation); }
            catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { Message = "Brave could not be opened again; open it yourself."; }
    }

    /// <summary>Gets the heading of the running write.</summary>
    public string Title => Phase switch
    {
        RestorePhase.Preparing => "Preparing safety backup", RestorePhase.Running => "Copying", RestorePhase.Completed => "Copied", RestorePhase.RollingBack => "Rolling back",
        RestorePhase.RolledBack => "Rolled back", RestorePhase.Failed => "Copy failed", RestorePhase.RecoveryIncomplete => "Recovery incomplete", RestorePhase.Pausing => "Pausing…", RestorePhase.Paused => "Paused", _ => string.Empty
    };

    partial void OnMessageChanged(string value) => OnPropertyChanged(nameof(HasMessage));
    partial void OnIsWrittenBackChanged(bool value) => Changed();
    partial void OnIsBusyChanged(bool value) => Changed();
    partial void OnPhaseChanged(RestorePhase value)
    {
        foreach (var n in new[] { nameof(IsOperationOpen), nameof(IsFinished), nameof(Title), nameof(CanOfferRollback), nameof(CanDeleteSafetyBackup), nameof(IsCloseBlocked) }) OnPropertyChanged(n);
        Changed();
    }

    /// <summary>Tells the derived window that what can be done changed (refresh its pending text and command states).</summary>
    protected virtual void Changed()
    {
        OnPropertyChanged(nameof(CanChange));
        OnPropertyChanged(nameof(NeedsTargetPassword)); OnPropertyChanged(nameof(ApplyNote));
        AbortCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Writes into a backup or an export folder on a worker thread (no restore engine: nothing of Brave is touched, and the old file is kept as <c>.previous</c>).
    /// The typed <see cref="TargetPassword"/> is taken and cleared first. A refusal is shown in <see cref="Message"/> and nothing is written.
    /// </summary>
    /// <param name="write">Does the write; receives the password (null when none was typed).</param>
    /// <returns>True when the file was written.</returns>
    protected async Task<bool> WriteBackAsync(Action<string?> write)
    {
        var password = TargetPassword.Length == 0 ? null : TargetPassword;
        TargetPassword = string.Empty;
        Message = string.Empty; IsBusy = true;
        try { await Task.Run(() => write(password)); return true; }
        catch (InvalidOperationException error) when (error.Message == "Changed since compared") { Message = "The file changed since the comparison. Close this window and compare again; nothing was written."; }
        catch (InvalidOperationException) { Message = "That location cannot be written; nothing was changed."; }
        catch (InvalidDataException error) { Message = error.Message; } // the messages of the writers carry no file content
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { Message = "The file could not be written; nothing was changed."; }
        finally { IsBusy = false; }
        return false;
    }

    /// <summary>Shows the end of a successful write-back: the window can only be closed now.</summary>
    protected void FinishWriteBack(string text) { Status = text; Message = text; IsWrittenBack = true; }

    /// <summary>Runs a reviewed write: reviews it (nothing is written), then confirms it, which makes the safety backup first.</summary>
    /// <param name="createSession">Builds the guarded write session; runs on a worker thread.</param>
    /// <param name="verb">"Copying into", "Removing from": how the review names what happens to the profile.</param>
    /// <param name="sourceCaption">What the review shows as the source.</param>
    protected async Task RunAsync(RestoreSessionFactory createSession, string verb, string sourceCaption, RestorePlannedItem item)
    {
        Operation?.Dispose();
        Operation = new RestoreOperation(createSession, action => Post(action), () => { }, verb);
        Operation.Changed += Sync;
        await Operation.ReviewAsync(sourceCaption, null, [item], Safety.EffectiveFolder, null);
        if (Operation.Phase == RestorePhase.Reviewing) await Operation.ConfirmAsync();
    }

    private void Sync()
    {
        var op = Operation; if (op is null) return;
        Message = op.Message; Progress = op.Progress; RollbackPromptVisible = op.RollbackPromptVisible; Report = op.Report;
        Checklist.Clear(); foreach (var entry in op.Checklist) Checklist.Add((entry.IsDone ? "✓ " : "• ") + entry.Label);
        Phase = op.Phase; OnPropertyChanged(nameof(CanOfferRollback)); OnPropertyChanged(nameof(CanDeleteSafetyBackup)); OnPropertyChanged(nameof(IsCloseBlocked));
    }

    /// <summary>Forgets the finished write and returns the window to its idle state (used when a second step follows the first).</summary>
    protected void ResetOperation()
    {
        Operation?.Dispose(); Operation = null;
        Checklist.Clear(); Progress = 0; Report = ""; RollbackPromptVisible = false; Message = ""; Phase = RestorePhase.Idle;
    }

    /// <summary>Called after the user dismissed a finished write; closes the window unless the derived window has more to do.</summary>
    protected virtual void Finish() { ReopenBrowsers(); Close?.Invoke(); }

    /// <summary>Offers to undo the finished write from its safety backup.</summary>
    [RelayCommand] private void OfferRollback() => Operation?.OfferRollback();

    /// <summary>Keeps the result and declines the rollback.</summary>
    [RelayCommand] private void NotNow() => Operation?.DeclineRollback();

    /// <summary>Undoes the write from the verified safety backup.</summary>
    [RelayCommand]
    private async Task RollBackAsync()
    {
        if (Operation is null) return;
        if (!await EnsureBrowsersClosedAsync(_touchedBrowsers.ToList())) return; // Brave was opened again after the write
        await Operation.RollBackAsync();
        ReopenBrowsers();
        if (Operation.Phase != RestorePhase.RolledBack) return;
        Operation.Done(); ResetOperation(); // nothing is left to confirm after an undo: the safety backup is kept and the window is ready again
        Message = "Undone: the profile is back as it was. The safety backup is kept.";
    }

    /// <summary>Gets whether the last Apply can be undone (a derived window that writes more than one profile keeps what it needs).</summary>
    public virtual bool CanUndoWrite => false;

    /// <summary>Puts back what the last Apply wrote: every touched Brave is closed first (after asking) and opened again afterwards.</summary>
    [RelayCommand(CanExecute = nameof(CanUndoWrite))]
    private async Task UndoWriteAsync()
    {
        if (!await EnsureBrowsersClosedAsync(_touchedBrowsers.ToList())) return;
        await UndoWritesAsync();
        ReopenBrowsers();
    }

    /// <summary>Writes the files of the last Apply back; called with every touched Brave closed.</summary>
    protected virtual Task UndoWritesAsync() => Task.CompletedTask;

    /// <summary>Dismisses the result, keeps the safety backup and closes.</summary>
    [RelayCommand] private void Done() { Operation?.Done(); Finish(); }

    /// <summary>Dismisses the result, deletes the automatic safety backup (ends the ability to undo) and closes.</summary>
    [RelayCommand] private void DoneAndDelete() { Operation?.Done(deleteSafetyBackup: true); Finish(); }

    /// <summary>Discards the pending result and closes the window; nothing was written and the working copies are deleted with the main window's.</summary>
    [RelayCommand(CanExecute = nameof(CanAbort))]
    private void Abort() => Close?.Invoke();

    private bool CanAbort() => !IsBusy && !IsOperationOpen;

    /// <inheritdoc />
    public virtual void Dispose()
    {
        if (_disposed) return;
        _disposed = true; ReopenBrowsers(); Operation?.Dispose(); Operation = null; Safety.Dispose();
    }
}
