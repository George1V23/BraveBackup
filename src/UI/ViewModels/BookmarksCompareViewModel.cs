using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BraveBackup.Application.Restore;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Compare;
using BraveBackup.Platform.Files;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BraveBackup.UI.ViewModels;

/// <summary>
/// The bookmarks window of Sync &amp; Merge: the working copies of two Bookmarks components as two aligned trees (main folders, folders, bookmarks;
/// folders first, then bookmarks, each by name) and a way to copy the differences one way or the other.
/// Choosing a direction and resolutions changes nothing; only <see cref="ApplyCommand"/> writes, and only into a live profile, through the restore engine
/// (Brave closed, automatic safety backup, exact rollback). <see cref="AbortCommand"/> discards the pending result and leaves everything untouched.
/// </summary>
public sealed partial class BookmarksCompareViewModel : AlignedTreesViewModel, IDisposable
{
    private const int MaximumRows = 500;
    private readonly CompareNode _left, _right;
    private readonly RestoreSafetyOptionsViewModel _safety;
    private readonly CompareNode _leftTree, _rightTree;
    private Dictionary<string, MergeRow> _decisions = new();
    private BookmarksCopyPlan? _plan;
    private RestoreOperation? _operation;
    private bool _disposed;

    /// <param name="left">The bookmarks component shown on the left.</param>
    /// <param name="right">The bookmarks component shown on the right.</param>
    /// <param name="leftTitle">Where the left bookmarks come from, for display.</param>
    /// <param name="rightTitle">Where the right bookmarks come from, for display.</param>
    /// <param name="safetyFolder">App-managed folder for the automatic safety backup; null uses the default.</param>
    public BookmarksCompareViewModel(CompareNode left, CompareNode right, string leftTitle, string rightTitle, string? safetyFolder = null)
    {
        _left = left; _right = right; LeftTitle = leftTitle; RightTitle = rightTitle;
        _safety = new RestoreSafetyOptionsViewModel(safetyFolder);
        (_leftTree, _rightTree) = (BookmarkTree.Build(BookmarksCopyPlan.Read(left), leftTitle), BookmarkTree.Build(BookmarksCopyPlan.Read(right), rightTitle));
        Rebuild();
        CollapseAllNow(); // starts as the main folders side by side
        Build();
    }

    /// <inheritdoc />
    protected override CompareNode? LeftRootNode => _leftTree;

    /// <inheritdoc />
    protected override CompareNode? RightRootNode => _rightTree;

    /// <inheritdoc />
    protected override bool HideRoot => true;

    /// <summary>Gets the decision (what a copy does) for the bookmark selected in either tree; null when the selection is not a difference.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasDecision))] private MergeRow? _selectedDecision;

    /// <summary>Gets whether the selected row is a difference the user can decide on.</summary>
    public bool HasDecision => SelectedDecision is not null;

    private static string KeyOf(BookmarkEntry e) => e.Root + "\u0002" + string.Join("\u0001", e.Folders) + "\u0002" + e.Title + "\u0002" + e.Url;

    private MergeRow? DecisionOf(CompareTreeItem? item) => item?.Node?.Entry is { } entry && _decisions.TryGetValue(KeyOf(entry), out var row) ? row : null;

    /// <inheritdoc />
    protected override void OnSelectionChanged() => SelectedDecision = DecisionOf(LeftSelected) ?? DecisionOf(RightSelected);

    /// <summary>Gets the left side's description.</summary>
    public string LeftTitle { get; }

    /// <summary>Gets the right side's description.</summary>
    public string RightTitle { get; }

    /// <summary>Gets the differences the user can decide on.</summary>
    public ObservableCollection<MergeRow> Rows { get; } = [];

    /// <summary>Gets the progress list of the running write.</summary>
    public ObservableCollection<string> Checklist { get; } = [];

    /// <summary>Marshals engine callbacks to the UI thread; replaceable in tests.</summary>
    public Action<Action> Post { get; set; } = action => Avalonia.Threading.Dispatcher.UIThread.Post(action);

    /// <summary>Test/host process observation for the write; null uses the actual host.</summary>
    public Func<BraveBackup.Platform.Processes.ProcessPresence>? ObserveBrowserState { get; set; }

    /// <summary>Closes the window; set by the window.</summary>
    public Action? Close { get; set; }

    /// <summary>Gets or sets the direction: true copies the left bookmarks into the right profile, false the right into the left.</summary>
    [ObservableProperty] private bool _leftToRight = true;

    [ObservableProperty] private string _summary = string.Empty;
    [ObservableProperty] private string _message = string.Empty;
    [ObservableProperty] private RestorePhase _phase;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private bool _rollbackPromptVisible;
    [ObservableProperty] private string _report = string.Empty;
    [ObservableProperty] private bool _isBusy;

    private CompareNode Source => LeftToRight ? _left : _right;
    private CompareNode Target => LeftToRight ? _right : _left;

    /// <summary>Gets the text naming what the buttons will do.</summary>
    public string DirectionText => (LeftToRight ? LeftTitle + "  →  " + RightTitle : LeftTitle + "  ←  " + RightTitle);

    /// <summary>Gets whether the current target is a live profile that can be written.</summary>
    public bool CanWriteTarget => _plan?.CanWrite == true;

    /// <summary>Gets the reason Apply is unavailable, or empty.</summary>
    public string ApplyHint => _plan is null ? "" : !_plan.CanWrite ? "This side cannot be written yet (only installed Brave profiles can)." : Rows.Count == 0 ? "Nothing to copy in this direction." : "";

    public bool HasSummary => Summary.Length != 0;
    public bool HasMessage => Message.Length != 0;
    public bool HasHint => ApplyHint.Length != 0;
    public bool IsOperationOpen => Phase >= RestorePhase.Preparing;
    public bool IsFinished => Phase is RestorePhase.Completed or RestorePhase.RolledBack or RestorePhase.Failed or RestorePhase.RecoveryIncomplete;
    public bool CanOfferRollback => _operation?.CanOfferRollback == true;
    public bool CanDeleteSafetyBackup => _operation?.CanDeleteSafetyBackup == true;

    /// <summary>True while closing the window would interrupt a write.</summary>
    public bool IsCloseBlocked => _operation?.IsCloseBlocked == true;

    public bool CanChange => !IsBusy && !IsOperationOpen;
    public string Title => Phase switch
    {
        RestorePhase.Preparing => "Preparing safety backup", RestorePhase.Running => "Copying", RestorePhase.Completed => "Copied", RestorePhase.RollingBack => "Rolling back",
        RestorePhase.RolledBack => "Rolled back", RestorePhase.Failed => "Copy failed", RestorePhase.RecoveryIncomplete => "Recovery incomplete", RestorePhase.Pausing => "Pausing…", RestorePhase.Paused => "Paused", _ => string.Empty
    };

    partial void OnLeftToRightChanged(bool value) { if (CanChange) Build(); OnPropertyChanged(nameof(DirectionText)); }
    partial void OnSummaryChanged(string value) => OnPropertyChanged(nameof(HasSummary));
    partial void OnMessageChanged(string value) => OnPropertyChanged(nameof(HasMessage));
    partial void OnIsBusyChanged(bool value) => Changed();
    partial void OnPhaseChanged(RestorePhase value)
    {
        foreach (var n in new[] { nameof(IsOperationOpen), nameof(IsFinished), nameof(Title), nameof(CanOfferRollback), nameof(CanDeleteSafetyBackup), nameof(IsCloseBlocked) }) OnPropertyChanged(n);
        Changed();
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(CanChange)); OnPropertyChanged(nameof(ApplyHint)); OnPropertyChanged(nameof(HasHint)); OnPropertyChanged(nameof(CanWriteTarget));
        ApplyCommand.NotifyCanExecuteChanged(); AbortCommand.NotifyCanExecuteChanged();
    }

    private bool CanApply() => CanChange && _plan is { CanWrite: true } && Rows.Count > 0;

    /// <summary>Compares the working copies in the current direction and lists what a copy would add or has to ask about. Reads only.</summary>
    private void Build()
    {
        Rows.Clear(); Summary = string.Empty; Message = string.Empty; _plan = null; _decisions = new();
        try
        {
            var plan = BookmarksCopyPlan.Build(Source, Target);
            var comparison = plan.Comparison;
            var names = comparison.RootNames;
            var actionable = comparison.Items.Where(i => i.Kind is BookmarkDifference.OnlyInSource or BookmarkDifference.Differs).ToList();
            foreach (var item in actionable.Take(MaximumRows)) Rows.Add(new(item, item.Kind == BookmarkDifference.OnlyInSource
                ? $"Only on the sending side — {item.Source!.Title} · {item.Source.Url} · {item.Source.Place(names)}"
                : $"Differs — {item.Source!.Url} · sending: “{item.Source.Title}” in {item.Source.Place(names)} · receiving: “{item.Target!.Title}” in {item.Target.Place(names)}"));
            Summary = $"{comparison.Count(BookmarkDifference.Same)} the same · {comparison.Count(BookmarkDifference.Differs)} differ · " +
                      $"{comparison.Count(BookmarkDifference.OnlyInSource)} only on the sending side (a copy adds them) · {comparison.Count(BookmarkDifference.OnlyInTarget)} only on the receiving side (kept)." +
                      (actionable.Count > MaximumRows ? $" The first {MaximumRows} differences are listed; the others keep their defaults (add, keep the receiving side)." : string.Empty);
            _plan = plan;
            _decisions = new();
            foreach (var row in Rows)
            {
                if (row.Item.Source is { } a) _decisions[KeyOf(a)] = row;
                if (row.Item.Target is { } b) _decisions[KeyOf(b)] = row;
            }
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        { Summary = "A Bookmarks working copy could not be read or is not valid."; }
        Changed();
        if (Summary.Length > 0) Status = Summary;
        SelectedDecision = DecisionOf(LeftSelected) ?? DecisionOf(RightSelected);
    }

    /// <summary>Copies the sending side's differences into the receiving live profile: safety backup, write, verification, exact rollback available afterwards.</summary>
    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        var plan = _plan!; var target = plan.To;
        var choices = Rows.ToDictionary<MergeRow, object, BookmarkResolution>(r => r.Item, r => r.Selected.Value, System.Collections.Generic.ReferenceEqualityComparer.Instance);
        Message = string.Empty; IsBusy = true; byte[] merged;
        try { merged = await Task.Run(() => plan.Merge(item => choices.TryGetValue(item, out var r) ? r : null, DateTimeOffset.Now)); }
        catch (InvalidOperationException) { Message = "The target's bookmarks changed since the comparison. Close this window and compare again; nothing was written."; return; }
        catch (InvalidDataException error) when (error.Message == "nothing") { Message = "Nothing to copy with these choices."; return; }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException or UnauthorizedAccessException) { Message = "The target's Bookmarks file could not be read."; return; }
        finally { IsBusy = false; }

        _operation?.Dispose();
        _operation = new RestoreOperation((_, _, _, folder, safetyPassword, token) =>
        {
            if (safetyPassword is null) BackupFileOperations.CreatePrivateDirectory(folder);
            return plan.CreateSession(merged, folder, safetyPassword, ObserveBrowserState, token);
        }, action => Post(action), () => { }, "Copying into");
        _operation.Changed += Sync;
        var item = new RestorePlannedItem(Guid.NewGuid(), "Sync & Merge", target.Name, target.Profile!.ProfileName, target.App!, target.Profile, [RestoreCategories.MergeBookmarks]);
        await _operation.ReviewAsync($"{target.Profile.ProfileName} (from {(LeftToRight ? LeftTitle : RightTitle)})", null, [item], _safety.EffectiveFolder, null);
        if (_operation.Phase == RestorePhase.Reviewing) await _operation.ConfirmAsync();
    }

    /// <summary>Discards the pending result and closes the window; nothing was written and the working copies are deleted with the main window's.</summary>
    [RelayCommand(CanExecute = nameof(CanChange))]
    private void Abort() => Close?.Invoke();

    private void Sync()
    {
        var op = _operation; if (op is null) return;
        Message = op.Message; Progress = op.Progress; RollbackPromptVisible = op.RollbackPromptVisible; Report = op.Report;
        Checklist.Clear(); foreach (var entry in op.Checklist) Checklist.Add((entry.IsDone ? "✓ " : "• ") + entry.Label);
        Phase = op.Phase; OnPropertyChanged(nameof(CanOfferRollback)); OnPropertyChanged(nameof(CanDeleteSafetyBackup)); OnPropertyChanged(nameof(IsCloseBlocked));
    }

    [RelayCommand] private void OfferRollback() => _operation?.OfferRollback();
    [RelayCommand] private void NotNow() => _operation?.DeclineRollback();
    [RelayCommand] private Task RollBackAsync() => _operation?.RollBackAsync() ?? Task.CompletedTask;

    /// <summary>Dismisses the result, keeps the safety backup and closes.</summary>
    [RelayCommand] private void Done() { _operation?.Done(); Close?.Invoke(); }

    /// <summary>Dismisses the result, deletes the automatic safety backup (ends the ability to undo) and closes.</summary>
    [RelayCommand] private void DoneAndDelete() { _operation?.Done(deleteSafetyBackup: true); Close?.Invoke(); }

    /// <inheritdoc />
    public void Dispose() { if (_disposed) return; _disposed = true; _operation?.Dispose(); _operation = null; _safety.Dispose(); }
}
