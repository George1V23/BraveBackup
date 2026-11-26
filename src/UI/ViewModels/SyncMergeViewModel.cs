using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using BraveBackup.Application.Restore;
using BraveBackup.Backup.Archive;
using BraveBackup.Core.Archive;
using BraveBackup.Backup.Restore;
using BraveBackup.Platform.Files;
using System.Threading.Tasks;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Discovery;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BraveBackup.UI.ViewModels;

/// <summary>One choice for a comparison item.</summary>
public sealed record ResolutionOption(BookmarkResolution Value, string Label) { public override string ToString() => Label; }

/// <summary>A difference the user can decide on: a source-only bookmark (add or skip) or a conflict (keep target, take source, keep both).</summary>
public partial class MergeRow : ObservableObject
{
    public BookmarkComparisonItem Item { get; }
    public string Text { get; }
    public IReadOnlyList<ResolutionOption> Options { get; }
    [ObservableProperty] private ResolutionOption _selected;
    public bool HasChoice => Options.Count > 1;
    public MergeRow(BookmarkComparisonItem item, string text)
    {
        Item = item; Text = text;
        Options = item.Kind == BookmarkDifference.OnlyInSource
            ? [new(BookmarkResolution.Add, "Add to target"), new(BookmarkResolution.Skip, "Leave out")]
            : item.Kind == BookmarkDifference.Differs
                ? [new(BookmarkResolution.KeepTarget, "Keep target"), new(BookmarkResolution.TakeSource, "Take source's title and folder"), new(BookmarkResolution.KeepBoth, "Keep both")]
                : [new(BookmarkResolution.Skip, "Kept (not touched)")];
        _selected = Options.First(o => o.Value == BraveBookmarksMerge.DefaultFor(item.Kind) || Options.Count == 1);
    }
}

/// <summary>A profile stored in a backup file, offered as a source when the backup holds its bookmarks.</summary>
public sealed record BackupProfileChoice(Guid ProfileId, string Label) { public override string ToString() => Label; }

/// <summary>A profile that can be a source or a target, labelled with its installation.</summary>
public sealed record SyncProfileChoice(BraveAppInfo Installation, BraveProfileInfo Profile, string Label, string InstallationName = "", string ProfileName = "")
{
    public override string ToString() => Label;
}

/// <summary>
/// Sync &amp; Merge for bookmarks. Step 1 compares two profiles' Bookmarks files by address (read-only, a running browser is fine). Step 2 merges the source into the target: the user chooses what
/// happens to each difference, then one click writes the merged file through the restore engine (Brave closed, automatic safety backup first, exact rollback). Nothing is ever removed from the target.
/// </summary>
public partial class SyncMergeViewModel : ViewModelBase, IDisposable
{
    private const int MaximumRows = 500;
    private const long MaximumBytes = 64L * 1024 * 1024;
    private readonly RestoreSafetyOptionsViewModel _safety;
    private BookmarkComparison? _comparison; private string _comparedTargetHash = string.Empty; private SyncProfileChoice? _comparedTarget;
    private RestoreOperation? _operation; private bool _disposed;

    /// <param name="safetyFolder">App-managed folder for the automatic safety backup; null uses the default in the user's local data.</param>
    public SyncMergeViewModel(string? safetyFolder = null) => _safety = new RestoreSafetyOptionsViewModel(safetyFolder);

    public ObservableCollection<SyncProfileChoice> Profiles { get; } = [];
    public ObservableCollection<MergeRow> Rows { get; } = [];
    public ObservableCollection<string> Checklist { get; } = [];
    /// <summary>Marshals engine callbacks to the UI thread; replaceable in tests.</summary>
    public Action<Action> Post { get; set; } = action => Avalonia.Threading.Dispatcher.UIThread.Post(action);
    /// <summary>Test/host process observation for the merge; null uses the actual host.</summary>
    public Func<BraveBackup.Platform.Processes.ProcessPresence>? ObserveBrowserState { get; set; }

    /// <summary>Chooses an existing backup file; set by the window.</summary>
    public Func<Task<string?>>? PickBackupFile { get; set; }
    public ObservableCollection<BackupProfileChoice> BackupProfiles { get; } = [];
    private string? _unlockedPassword;
    [ObservableProperty] private bool _sourceIsBackup;
    [ObservableProperty] private string _backupPath = string.Empty;
    [ObservableProperty] private string _backupPassword = string.Empty;
    [ObservableProperty] private bool _needsUnlock;
    [ObservableProperty] private string _backupStatus = string.Empty;
    [ObservableProperty] private BackupProfileChoice? _selectedBackupProfile;
    public bool HasBackupStatus => BackupStatus.Length != 0;
    public bool SourceIsProfile => !SourceIsBackup;
    [ObservableProperty] private SyncProfileChoice? _source;
    [ObservableProperty] private SyncProfileChoice? _target;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _summary = string.Empty;
    [ObservableProperty] private RestorePhase _phase;
    [ObservableProperty] private string _message = string.Empty;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private bool _rollbackPromptVisible;
    [ObservableProperty] private string _report = string.Empty;

    private string SourceLabel => SourceIsBackup ? $"{Path.GetFileName(BackupPath)} › {SelectedBackupProfile?.Label}" : Source?.Label ?? string.Empty;
    public bool HasSummary => Summary.Length != 0;
    public bool HasRows => Rows.Count > 0;
    public bool HasMessage => Message.Length != 0;
    public bool IsOperationOpen => Phase >= RestorePhase.Preparing;
    public bool IsFinished => Phase is RestorePhase.Completed or RestorePhase.RolledBack or RestorePhase.Failed or RestorePhase.RecoveryIncomplete;
    public bool CanOfferRollback => _operation?.CanOfferRollback == true;
    public bool CanDeleteSafetyBackup => _operation?.CanDeleteSafetyBackup == true;
    /// <summary>True while closing the application would interrupt a write.</summary>
    public bool IsCloseBlocked => _operation?.IsCloseBlocked == true;
    public bool CanChangeScope => !IsBusy && !IsOperationOpen;
    public string Title => Phase switch
    {
        RestorePhase.Preparing => "Preparing safety backup", RestorePhase.Running => "Merging", RestorePhase.Completed => "Merged", RestorePhase.RollingBack => "Rolling back",
        RestorePhase.RolledBack => "Rolled back", RestorePhase.Failed => "Merge failed", RestorePhase.RecoveryIncomplete => "Recovery incomplete", RestorePhase.Pausing => "Pausing…", RestorePhase.Paused => "Paused", _ => string.Empty
    };
    private bool HasSource => SourceIsBackup ? SelectedBackupProfile is not null : Source is not null;
    public string Availability => IsBusy ? "Working…" : !HasSource || Target is null ? (SourceIsBackup ? "Open a backup, choose its profile and a target profile." : "Choose a source and a target profile.") :
        SameProfile ? "Choose two different profiles." : "Ready. Comparing only reads the source and the target's Bookmarks files.";
    private bool SameProfile => !SourceIsBackup && Source is not null && Target is not null && Source.Profile.ProfileDirectory == Target.Profile.ProfileDirectory;
    private bool CanCompare() => CanChangeScope && HasSource && Target is not null && !SameProfile;
    private bool CanMerge() => CanChangeScope && _comparison is not null && _comparedTarget is not null && ReferenceEquals(_comparedTarget, Target) && Rows.Any(r => r.Item.Kind != BookmarkDifference.Same && r.Item.Kind != BookmarkDifference.OnlyInTarget);

    partial void OnSummaryChanged(string value) => OnPropertyChanged(nameof(HasSummary));
    partial void OnMessageChanged(string value) => OnPropertyChanged(nameof(HasMessage));
    partial void OnSourceChanged(SyncProfileChoice? value) => ScopeChanged();
    partial void OnSourceIsBackupChanged(bool value) { OnPropertyChanged(nameof(SourceIsProfile)); ClearComparison(); ScopeChanged(); }
    partial void OnSelectedBackupProfileChanged(BackupProfileChoice? value) { if (CanChangeScope) ClearComparison(); ScopeChanged(); }
    partial void OnBackupStatusChanged(string value) => OnPropertyChanged(nameof(HasBackupStatus));
    partial void OnBackupPathChanged(string value) { ForgetBackup(); OpenBackupCommand.NotifyCanExecuteChanged(); }
    partial void OnBackupPasswordChanged(string value) => OpenBackupCommand.NotifyCanExecuteChanged();
    partial void OnTargetChanged(SyncProfileChoice? value) => ScopeChanged();
    partial void OnIsBusyChanged(bool value) => ScopeChanged();
    partial void OnPhaseChanged(RestorePhase value) { foreach (var n in new[] { nameof(IsOperationOpen), nameof(IsFinished), nameof(Title), nameof(CanOfferRollback), nameof(CanDeleteSafetyBackup), nameof(IsCloseBlocked), nameof(CanChangeScope) }) OnPropertyChanged(n); ScopeChanged(); }
    private void ScopeChanged() { OnPropertyChanged(nameof(Availability)); OnPropertyChanged(nameof(CanChangeScope)); CompareCommand.NotifyCanExecuteChanged(); MergeCommand.NotifyCanExecuteChanged(); }

    /// <summary>Rebuilds the choices from the discovered installations; keeps a choice that still exists, clears the comparison.</summary>
    public void Load(IEnumerable<InstallationViewModel> installations)
    {
        if (!CanChangeScope) return;
        var keepSource = Source?.Profile.ProfileDirectory; var keepTarget = Target?.Profile.ProfileDirectory;
        Profiles.Clear();
        foreach (var installation in installations)
            foreach (var profile in installation.Profiles)
                Profiles.Add(new(installation.AppInfo, profile.ProfileInfo, $"{installation.DisplayName} › {profile.DisplayName}", installation.DisplayName, profile.DisplayName));
        Source = Profiles.FirstOrDefault(p => p.Profile.ProfileDirectory == keepSource); Target = Profiles.FirstOrDefault(p => p.Profile.ProfileDirectory == keepTarget);
        ClearComparison();
    }

    private void ClearComparison() { _comparison = null; _comparedTarget = null; Rows.Clear(); Summary = string.Empty; OnPropertyChanged(nameof(HasRows)); MergeCommand.NotifyCanExecuteChanged(); }

    /// <summary>Reads both Bookmarks files and lists what a merge of source into target would add or has to ask about.</summary>
    [RelayCommand(CanExecute = nameof(CanCompare))]
    private async Task CompareAsync()
    {
        var source = Source; var target = Target!;
        IsBusy = true; ClearComparison(); Message = string.Empty;
        try
        {
            var backupProfile = SelectedBackupProfile; var fromBackup = SourceIsBackup; var path = BackupPath; var secret = _unlockedPassword;
            var (comparison, hash) = await Task.Run(() => { var bytes = ReadBytes(target); var sourceFile = fromBackup ? Parse(ReadFromBackup(path, secret, backupProfile!.ProfileId)) : Read(source!); return (BraveBookmarksCompare.Compare(sourceFile, Parse(bytes)), Hash(bytes)); });
            _comparison = comparison; _comparedTargetHash = hash; _comparedTarget = target;
            var names = comparison.RootNames; var actionable = comparison.Items.Where(i => i.Kind is BookmarkDifference.OnlyInSource or BookmarkDifference.Differs).ToList();
            foreach (var item in actionable.Take(MaximumRows)) Rows.Add(new(item, item.Kind == BookmarkDifference.OnlyInSource
                ? $"Only in source — {item.Source!.Title} · {item.Source.Url} · {item.Source.Place(names)}"
                : $"Differs — {item.Source!.Url} · source: “{item.Source.Title}” in {item.Source.Place(names)} · target: “{item.Target!.Title}” in {item.Target.Place(names)}"));
            Summary = $"{comparison.Count(BookmarkDifference.Same)} the same · {comparison.Count(BookmarkDifference.Differs)} differ · " +
                      $"{comparison.Count(BookmarkDifference.OnlyInSource)} only in the source (a merge adds them) · {comparison.Count(BookmarkDifference.OnlyInTarget)} only in the target (kept)." +
                      (actionable.Count > MaximumRows ? $" The first {MaximumRows} differences are listed; the others keep their defaults (add source-only items, keep the target)." : string.Empty);
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        { Summary = error is IOException or UnauthorizedAccessException ? "A Bookmarks file could not be read." : "A Bookmarks file is not valid."; }
        finally { IsBusy = false; OnPropertyChanged(nameof(HasRows)); MergeCommand.NotifyCanExecuteChanged(); }
    }

    /// <summary>Merges the source into the target with the chosen resolutions: safety backup, write, verification, with exact rollback available afterwards.</summary>
    [RelayCommand(CanExecute = nameof(CanMerge))]
    private async Task MergeAsync()
    {
        var comparison = _comparison!; var target = _comparedTarget!; var choices = Rows.ToDictionary<MergeRow, object, BookmarkResolution>(r => r.Item, r => r.Selected.Value, ReferenceEqualityComparer.Instance);
        Message = string.Empty; IsBusy = true; byte[] merged;
        try
        {
            merged = await Task.Run(() =>
            {
                var bytes = ReadBytes(target);
                if (Hash(bytes) != _comparedTargetHash) throw new InvalidOperationException("changed");
                var result = BraveBookmarksMerge.Merge(bytes, comparison, item => choices.TryGetValue(item, out var r) ? r : null, DateTimeOffset.Now);
                if (result.Added + result.Retitled + result.Moved == 0) throw new InvalidDataException("nothing");
                return result.Json;
            });
        }
        catch (InvalidOperationException) { Message = "The target's bookmarks changed since the comparison. Compare again before merging."; ClearComparison(); return; }
        catch (InvalidDataException error) when (error.Message == "nothing") { Message = "Nothing to merge with these choices."; return; }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException or UnauthorizedAccessException) { Message = "The target's Bookmarks file could not be read."; return; }
        finally { IsBusy = false; }

        _operation?.Dispose();
        _operation = new RestoreOperation((_, _, _, folder, safetyPassword, token) =>
        {
            if (safetyPassword is null) BackupFileOperations.CreatePrivateDirectory(folder);
            return BraveBookmarksMergeSession.Create(target.Installation, target.Profile, merged, folder, safetyPassword, ObserveBrowserState, token);
        }, action => Post(action), () => { }, "Merging into");
        _operation.Changed += Sync;
        var item = new RestorePlannedItem(Guid.NewGuid(), "Sync & Merge source", target.InstallationName, target.ProfileName, target.Installation, target.Profile, [RestoreCategories.MergeBookmarks]);
        await _operation.ReviewAsync($"{target.Label} (from {SourceLabel})", null, [item], _safety.EffectiveFolder, null);
        if (_operation.Phase == RestorePhase.Reviewing) await _operation.ConfirmAsync();
    }

    private bool CanOpenBackup() => CanChangeScope && !string.IsNullOrWhiteSpace(BackupPath) && (!NeedsUnlock || BackupPassword.Length != 0);

    /// <summary>Chooses a backup file with the host's picker and opens it.</summary>
    [RelayCommand]
    private async Task BrowseBackupAsync()
    {
        if (!CanChangeScope || PickBackupFile is null) return;
        var path = await PickBackupFile(); if (string.IsNullOrWhiteSpace(path)) return;
        BackupPath = path; await OpenBackupAsync();
    }

    /// <summary>Validates the backup (asking for its password when encrypted) and lists the profiles whose bookmarks it holds.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenBackup))]
    private async Task OpenBackupAsync()
    {
        var path = BackupPath; var secret = NeedsUnlock ? BackupPassword : null;
        IsBusy = true; BackupProfiles.Clear(); SelectedBackupProfile = null;
        try
        {
            var result = await Task.Run(() => BraveArchiveInspection.Read(path, secret));
            NeedsUnlock = result.Encrypted;
            if (result.Manifest is not { } manifest) { BackupStatus = "Encrypted backup. Enter its password and choose Open backup."; return; }
            foreach (var installation in manifest.Installations)
                foreach (var profile in installation.Profiles.Where(HoldsBookmarks))
                    BackupProfiles.Add(new(profile.Id, $"{installation.Product} {installation.Channel} › {profile.DisplayName}"));
            _unlockedPassword = secret; BackupPassword = string.Empty; NeedsUnlock = false;
            BackupStatus = BackupProfiles.Count == 0 ? "This backup holds no bookmarks to compare." : "Backup validated. Choose the profile to bring bookmarks from.";
            SelectedBackupProfile = BackupProfiles.FirstOrDefault();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        { BackupStatus = "Unable to open the backup. Check the file, the format and the password. Nothing was changed."; }
        finally { IsBusy = false; OpenBackupCommand.NotifyCanExecuteChanged(); }
    }

    private static bool HoldsBookmarks(ArchiveProfile profile) => profile.Categories.Any(c => c.Id == "bookmarks" && c.Version == 1 && c.Files.Any(f => f.Role == "native-source"));

    private void ForgetBackup()
    {
        _unlockedPassword = null; BackupProfiles.Clear(); SelectedBackupProfile = null; NeedsUnlock = false; BackupPassword = string.Empty; BackupStatus = string.Empty;
        if (CanChangeScope) ClearComparison();
    }

    private static byte[] ReadFromBackup(string path, string? password, Guid profileId)
    {
        var inspection = BraveArchiveInspection.Read(path, password);
        var manifest = inspection.Manifest ?? throw new InvalidDataException("Unlock the backup first.");
        using var stream = SnapshotFileAccess.OpenRead(inspection.SourcePath);
        return BraveBookmarksRestore.ReadSource(stream, password, manifest, profileId);
    }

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
    /// <summary>Dismisses the result and keeps the safety backup.</summary>
    [RelayCommand] private void Done() { _operation?.Done(); Finish(); }
    /// <summary>Dismisses the result and deletes the automatic safety backup (ends the ability to undo).</summary>
    [RelayCommand] private void DoneAndDelete() { _operation?.Done(deleteSafetyBackup: true); Finish(); }
    private void Finish() { _operation?.Dispose(); _operation = null; _unlockedPassword = null; Checklist.Clear(); Report = string.Empty; Message = string.Empty; Phase = RestorePhase.Idle; ClearComparison(); }

    public void Dispose() { if (_disposed) return; _disposed = true; _unlockedPassword = null; BackupPassword = string.Empty; _operation?.Dispose(); _operation = null; _safety.Dispose(); }

    private static byte[] ReadBytes(SyncProfileChoice choice)
    {
        var path = choice.Profile.BookmarksPath;
        if (!File.Exists(path)) return """{"version":1,"roots":{}}"""u8.ToArray();                      // a profile without bookmarks compares as empty
        if (new FileInfo(path).Length > MaximumBytes) throw new InvalidDataException("Bookmarks file too large.");
        return File.ReadAllBytes(path);
    }
    private static BraveBookmarksFile Read(SyncProfileChoice choice) => Parse(ReadBytes(choice));
    private static BraveBookmarksFile Parse(byte[] bytes) => BraveBookmarksParser.Parse(System.Text.Encoding.UTF8.GetString(bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? bytes[3..] : bytes));
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
