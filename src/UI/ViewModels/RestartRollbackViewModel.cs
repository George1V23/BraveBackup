using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using BraveBackup.Backup.Discovery;
using BraveBackup.Backup.Restore;
using BraveBackup.Platform.Processes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BraveBackup.UI.ViewModels;

/// <summary>
/// "Roll back a previous restore": pick the <c>.restart.encrypted</c> record of an earlier restore, enter its safety password, review the exact
/// destinations, then confirm. Works after the app was closed and without the backup file. Review never writes.
/// </summary>
public partial class RestartRollbackViewModel : ViewModelBase, IDisposable
{
    private readonly Func<IReadOnlyList<(BraveAppInfo, BraveProfileInfo)>> _profiles;
    private readonly Func<Func<ProcessPresence>?> _observer;
    private RestartRollbackPlan? _plan;
    private bool _disposed;

    /// <summary>Native file picker supplied by the window.</summary>
    public Func<Task<string?>>? PickRecord { get; set; }
    [ObservableProperty] private string _recordPath = string.Empty;
    [ObservableProperty] private string _password = string.Empty;
    [ObservableProperty] private string _reviewText = string.Empty;
    [ObservableProperty] private string _status = string.Empty;
    [ObservableProperty] private bool _isBusy;

    /// <param name="profiles">The detected destination profiles (rollback only touches profiles it recognises).</param>
    /// <param name="observer">Supplies a browser-state probe, or null for the default.</param>
    public RestartRollbackViewModel(Func<IReadOnlyList<(BraveAppInfo, BraveProfileInfo)>> profiles, Func<Func<ProcessPresence>?>? observer = null)
    { _profiles = profiles; _observer = observer ?? (() => null); }

    /// <summary>True on hosts that support restart rollback; the panel is hidden elsewhere.</summary>
    public bool IsSupported => BraveRestartRollback.IsSupported;
    /// <summary>True while a review is shown and can be confirmed.</summary>
    public bool HasReview => _plan is not null;
    /// <summary>True when the reviewed operation has something to recover.</summary>
    public bool CanConfirmNow => !_disposed && !IsBusy && _plan is { CanRollBack: true };

    partial void OnRecordPathChanged(string value) => Invalidate();
    partial void OnPasswordChanged(string value) => Invalidate();
    partial void OnIsBusyChanged(bool value) => Notify();

    private void Invalidate() { _plan = null; ReviewText = string.Empty; OnPropertyChanged(nameof(HasReview)); Notify(); }
    private void Notify() { ReviewCommand.NotifyCanExecuteChanged(); ConfirmCommand.NotifyCanExecuteChanged(); OnPropertyChanged(nameof(CanConfirmNow)); }
    private bool CanReview() => !_disposed && IsSupported && !IsBusy && !string.IsNullOrWhiteSpace(RecordPath) && Password.Length != 0;

    [RelayCommand]
    private async Task BrowseAsync()
    {
        if (_disposed || IsBusy || PickRecord is null) return;
        try { var picked = await PickRecord(); if (!_disposed && !string.IsNullOrWhiteSpace(picked)) RecordPath = picked; }
        catch { Status = "The file picker could not be opened."; }
    }

    /// <summary>Authenticates the artifacts and lists what a rollback would do. Nothing is written.</summary>
    [RelayCommand(CanExecute = nameof(CanReview))]
    private async Task ReviewAsync()
    {
        var (path, password, profiles, observe) = (RecordPath, Password, _profiles(), _observer());
        IsBusy = true; Status = "Checking the saved restore…";
        try
        {
            var plan = await Task.Run(() => BraveRestartRollback.Review(path, password, profiles, observe));
            if (_disposed || RecordPath != path || Password != password) return;
            _plan = plan; OnPropertyChanged(nameof(HasReview));
            ReviewText = string.Join("\n", plan.Lines.Select(l => $"{l.Category} · {l.Path} · {l.Action}"));
            Status = plan.CanRollBack ? "Review the list, then confirm to roll back." : "Nothing can be rolled back safely; the destinations were left unchanged.";
        }
        catch (Exception error) when (IsExpected(error)) { Status = Describe(error); }
        finally { IsBusy = false; }
    }

    /// <summary>Re-verifies everything against the review and recovers the eligible destinations.</summary>
    [RelayCommand(CanExecute = nameof(CanConfirmNow))]
    private async Task ConfirmAsync()
    {
        var plan = _plan!; var (path, password, profiles, observe) = (RecordPath, Password, _profiles(), _observer());
        IsBusy = true; Status = "Rolling back…";
        try
        {
            var result = await Task.Run(() => BraveRestartRollback.Roll(path, password, profiles, plan, observe));
            if (_disposed) return;
            Status = result.Complete ? "Rollback complete." : "Rollback incomplete. Conflicting or inaccessible destinations were left unchanged.";
            ReviewText = string.Join("\n", result.Targets.Select(t => $"{t.Category} · {t.Path} · {(t.Resolved ? "Original state present" : "Unresolved")}"));
            _plan = null; OnPropertyChanged(nameof(HasReview));
        }
        catch (Exception error) when (IsExpected(error)) { Status = "Rollback stopped. Review again to see the current state."; _plan = null; OnPropertyChanged(nameof(HasReview)); }
        finally { IsBusy = false; Password = string.Empty; }
    }

    /// <summary>Discards the review and clears the password.</summary>
    [RelayCommand]
    private void Cancel() { Password = string.Empty; Invalidate(); Status = string.Empty; }

    private static bool IsExpected(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException or PlatformNotSupportedException;
    private static string Describe(Exception error) => error is CryptographicException
        ? "The safety password is incorrect or the saved restore is damaged."
        : error is PlatformNotSupportedException ? "Rolling back after a restart is available on Linux only."
        : "The saved restore could not be verified. Close Brave, check the selected file and try again.";

    public void Dispose() { if (_disposed) return; _disposed = true; Password = string.Empty; PickRecord = null; }
}
