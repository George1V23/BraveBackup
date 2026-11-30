using BraveBackup.Backup.Restore;
using System.Text;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Export;
using BraveBackup.Core.Restore;

namespace BraveBackup.Application.Restore;

/// <summary>Where the reviewed restore flow currently is. Only Running, Pausing, Preparing and RollingBack are mid-write.</summary>
public enum RestorePhase { Idle, Creating, Reviewing, Preparing, Running, Pausing, Paused, RollingBack, Completed, RolledBack, Failed, RecoveryIncomplete }

/// <summary>One restored component. <see cref="IsDone"/> means restored (or, while rolling back, recovered).</summary>
public sealed class RestoreChecklistEntry(string installation, string profile, string category = "bookmarks")
{
    public string Installation { get; } = installation;
    public string Profile { get; } = profile;
    /// <summary>Display name of the category ("Bookmarks", "Settings").</summary>
    public string Category { get; } = RestoreCategories.Label(category);
    public string Label => $"{Installation} › {Profile} › {Category}";
    public bool IsDone { get; internal set; }
}

/// <summary>
/// Creates the frozen restore session for the reviewed mappings. A null <c>safetyPassword</c> selects the automatic, unprotected safety
/// backup in the app-managed folder. Replaceable so tests can supply a stopped-browser observer.
/// </summary>
public delegate BraveProfileRestoreSession RestoreSessionFactory(string archive, string? archivePassword,
    IReadOnlyList<BraveProfileRestoreItem> items, string recoveryDirectory, string? safetyPassword, CancellationToken token);

/// <summary>
/// The review → confirm → progress → pause/rollback/resume → report state machine for a bookmarks restore (accepted controls 10–14),
/// independent of any user interface. Reviewing writes nothing; only <see cref="ConfirmAsync"/> starts the engine. The session stays in
/// memory until <see cref="Done"/> so a completed or failed restore can still be rolled back.
/// </summary>
/// <remarks>
/// <see cref="Changed"/> is raised after every state change, always on the thread that caused it: the caller's context for commands, and
/// the supplied <c>post</c> dispatcher for engine progress. Hosts mirror the properties into their own presentation models.
/// </remarks>
public sealed class RestoreOperation : IDisposable
{
    private readonly RestoreSessionFactory _createSession;
    private readonly Action<Action> _post;
    private readonly Action _clearSecrets;
    private readonly string _sourceCaption;
    private readonly List<RestoreChecklistEntry> _checklist = [];
    private BraveProfileRestoreSession? _session;
    private IReadOnlyList<RestorePlannedItem> _items = [];
    private string _archivePath = string.Empty;
    private string? _lastSafetyFolder;
    private string? _safetyPath, _journalPath;
    private bool _protectedSafety;
    private bool _disposed;

    /// <param name="createSession">Builds the frozen session; runs on a worker thread.</param>
    /// <param name="post">Marshals engine progress callbacks (raised on the engine thread) to the host's UI thread.</param>
    /// <param name="clearSecrets">Clears every secret the host holds (safety password fields, archive password); called when a result or failure is final.</param>
    public RestoreOperation(RestoreSessionFactory createSession, Action<Action> post, Action clearSecrets, string sourceCaption = "Source backup")
    {
        _createSession = createSession; _post = post; _clearSecrets = clearSecrets; _sourceCaption = sourceCaption;
    }

    /// <summary>Raised after any state change.</summary>
    public event Action? Changed;

    public RestorePhase Phase { get; private set; }
    public string ReviewText { get; private set; } = string.Empty;
    public string Message { get; private set; } = string.Empty;
    public double Progress { get; private set; }
    public bool IsIndeterminate { get; private set; }
    public bool RollbackPromptVisible { get; private set; }
    public string Report { get; private set; } = string.Empty;
    public IReadOnlyList<RestoreChecklistEntry> Checklist => _checklist;

    public bool IsIdle => Phase == RestorePhase.Idle;
    public bool IsPaused => Phase == RestorePhase.Paused;
    public bool CanRequestPause => Phase == RestorePhase.Running;
    public bool IsFinished => Phase is RestorePhase.Completed or RestorePhase.RolledBack or RestorePhase.Failed or RestorePhase.RecoveryIncomplete;
    /// <summary>True while the page must keep its state: the session is writing, paused, or its result is still shown.</summary>
    public bool IsOperationOpen => Phase >= RestorePhase.Preparing;
    /// <summary>True while closing the application would interrupt a write.</summary>
    public bool IsCloseBlocked => Phase is RestorePhase.Preparing or RestorePhase.Running or RestorePhase.Pausing or RestorePhase.RollingBack;
    /// <summary>A restore that finished or failed may still be rolled back from its safety backup while its session is kept.</summary>
    public bool CanOfferRollback => _session is not null && Phase is RestorePhase.Completed or RestorePhase.Failed or RestorePhase.RecoveryIncomplete && Touched;
    /// <summary>Folder that holds the retained encrypted safety backup and journal, or null when there is no session.</summary>
    public string? SafetyFolder => _session is null ? null : Path.GetDirectoryName(_session.SafetyPath);

    private bool Touched => _session is not null && _session.Transaction.EntryStates.Any(state => state != RestoreEntryState.Untouched);

    /// <summary>Creates and validates the frozen restore; nothing is written. On success the phase becomes Reviewing.</summary>
    public async Task ReviewAsync(string archivePath, string? archivePassword, IReadOnlyList<RestorePlannedItem> items,
        string recoveryDirectory, string? safetyPassword)
    {
        if (_disposed || Phase != RestorePhase.Idle || items.Count == 0) return;
        Message = string.Empty; Phase = RestorePhase.Creating; Raise();
        try
        {
            var mapped = items.Select(i => new BraveProfileRestoreItem(i.SourceId, i.Installation, i.Profile, i.EffectiveCategories, i.Selections)).ToArray();
            var session = await Task.Run(() => _createSession(archivePath, archivePassword, mapped, recoveryDirectory, safetyPassword, CancellationToken.None));
            if (_disposed) { session.Dispose(); return; }
            _session = session; _items = items; _archivePath = archivePath; _safetyPath = session.SafetyPath; _journalPath = session.JournalPath; _protectedSafety = safetyPassword is not null;
            _checklist.Clear();
            foreach (var item in items) foreach (var category in item.EffectiveCategories) _checklist.Add(new(item.InstallationName, item.ProfileName, category));
            ReviewText = BuildReview(items, archivePath, session, _protectedSafety);
            Phase = RestorePhase.Reviewing; Raise();
        }
        catch (Exception exception)
        {
            Message = Describe(exception, "The restore could not be reviewed. Nothing was changed.");
            Phase = RestorePhase.Idle; Raise();
        }
    }

    /// <summary>Discards the review and any retained targets; nothing was written.</summary>
    public void CancelReview()
    {
        if (Phase != RestorePhase.Reviewing) return;
        DisposeSession(); ReviewText = string.Empty; _checklist.Clear(); Phase = RestorePhase.Idle; Raise();
    }

    /// <summary>Explicit approval: creates and verifies the safety backup, then restores.</summary>
    public async Task ConfirmAsync()
    {
        if (Phase != RestorePhase.Reviewing || _session is not { } session) return;
        session.Transaction.Progress = OnProgress;
        Progress = 0; IsIndeterminate = true; Message = string.Empty; Phase = RestorePhase.Preparing; Raise();
        try { await Task.Run(() => session.Transaction.Prepare()); }
        catch (Exception exception) { Finish(RestorePhase.Failed, Describe(exception, "The safety backup could not be created or verified. Nothing was restored.")); return; }
        if (_disposed) return;
        await RunAsync();
    }

    private async Task RunAsync()
    {
        if (_session is not { } session) return;
        IsIndeterminate = false; Phase = RestorePhase.Running; Apply(session.Transaction.EntryStates.ToArray(), false);
        try { await Task.Run(() => session.Transaction.Run()); }
        catch (Exception exception)
        {
            RefreshChecklist(false);
            var state = session.Transaction.State;
            // A refused preflight leaves a paused operation paused, or a prepared one untouched; neither wrote anything new.
            if (state == RestoreTransactionState.Paused)
            { Phase = RestorePhase.Paused; Message = Describe(exception, "Resuming is not possible right now."); RollbackPromptVisible = false; Raise(); return; }
            Finish(RestorePhase.Failed, Describe(exception, Touched ? "Restoration stopped. Changes made so far can be rolled back." : "Restoration was stopped before any change was made."));
            RollbackPromptVisible = false; Raise(); return;
        }
        if (_disposed) return;
        RefreshChecklist(false);
        if (session.Transaction.State == RestoreTransactionState.Paused)
        { Phase = RestorePhase.Paused; RollbackPromptVisible = true; Message = "Restoration paused at a safe point."; Raise(); }
        else Finish(RestorePhase.Completed, "Restoration finished.");
    }

    /// <summary>Requests a pause at the next safe write boundary; it does not roll back or end the restore.</summary>
    public void RequestPause()
    {
        if (_session is null || Phase != RestorePhase.Running) return;
        _session.Transaction.RequestPause(); Phase = RestorePhase.Pausing; Raise();
    }

    /// <summary>Leaves the paused restore paused: no rollback, no resume.</summary>
    public void DeclineRollback() { RollbackPromptVisible = false; Raise(); }

    /// <summary>Offers rollback of a finished or failed restore, using the same confirmation as after a pause.</summary>
    public void OfferRollback() { if (CanOfferRollback) { RollbackPromptVisible = true; Raise(); } }

    /// <summary>Continues only after the engine revalidates source, destinations and stopped-browser state.</summary>
    public async Task ResumeAsync()
    {
        if (Phase != RestorePhase.Paused) return;
        RollbackPromptVisible = false; Message = string.Empty; Raise(); await RunAsync();
    }

    /// <summary>Explicitly approved rollback from the verified safety backup.</summary>
    public async Task RollBackAsync()
    {
        if (_session is not { } session || !(Phase == RestorePhase.Paused || CanOfferRollback)) return;
        RollbackPromptVisible = false; Message = string.Empty; Progress = 0; IsIndeterminate = false; Phase = RestorePhase.RollingBack;
        foreach (var item in _checklist) item.IsDone = false;
        Raise();
        try { await Task.Run(() => session.Transaction.Rollback(true)); }
        catch (Exception exception)
        { RefreshChecklist(true); Finish(RestorePhase.RecoveryIncomplete, Describe(exception, "Rollback could not complete. Your safety backup is kept; see its path below.")); return; }
        if (_disposed) return;
        RefreshChecklist(true);
        if (session.Transaction.State == RestoreTransactionState.RolledBack) Finish(RestorePhase.RolledBack, "All changes made by this restore were rolled back.");
        else Finish(RestorePhase.RecoveryIncomplete, "Some changes could not be rolled back. Your safety backup is kept; see its path below.");
    }

    /// <summary>True when the result is final and consistent, so the safety backup may be deleted instead of kept.</summary>
    public bool CanDeleteSafetyBackup => Phase is RestorePhase.Completed or RestorePhase.RolledBack;

    /// <summary>
    /// Dismisses a finished or paused result: releases the session, clears secrets and returns to idle. With
    /// <paramref name="deleteSafetyBackup"/> the safety backup and journal are deleted afterwards, which ends the ability to roll back this restore.
    /// Deletion happens only for a completed or rolled-back restore; after a failure or an incomplete recovery the files always stay.
    /// </summary>
    public void Done(bool deleteSafetyBackup = false)
    {
        if (!IsFinished && Phase != RestorePhase.Paused) return;
        var delete = deleteSafetyBackup && CanDeleteSafetyBackup;
        _lastSafetyFolder = SafetyFolder; DisposeSession(); _clearSecrets();
        _checklist.Clear(); ReviewText = string.Empty; Report = string.Empty; Message = string.Empty; RollbackPromptVisible = false; Phase = RestorePhase.Idle;
        if (delete && !TryDeleteRecoveryFiles()) Message = "The safety backup could not be deleted. It is still in " + _lastSafetyFolder + ".";
        Raise();
    }

    /// <summary>Deletes the safety backup and journal; true when neither file remains.</summary>
    private bool TryDeleteRecoveryFiles()
    {
        var ok = true;
        foreach (var path in new[] { _safetyPath, _journalPath })
        {
            if (path is null) continue;
            try { File.Delete(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { ok = false; }
        }
        return ok;
    }

    /// <summary>Opens the retained safety folder through <paramref name="open"/>; a failure only sets <see cref="Message"/>.</summary>
    public void OpenSafetyFolder(Action<string> open)
    {
        var folder = SafetyFolder ?? _lastSafetyFolder; if (folder is null) return;
        try { open(folder); } catch { Message = "The safety-backup folder could not be opened."; Raise(); }
    }

    /// <summary>
    /// Saves the value-free report to a new file chosen through <paramref name="pickPath"/> (null cancels); never overwrites.
    /// The outcome is reported through <see cref="Message"/>.
    /// </summary>
    public async Task SaveReportAsync(Func<Task<string?>>? pickPath)
    {
        if (pickPath is null || Report.Length == 0) return;
        try
        {
            var path = await pickPath(); if (string.IsNullOrWhiteSpace(path)) return;
            var full = Path.GetFullPath(path); ExportDestinationGuard.Validate(full);
            await using var output = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await output.WriteAsync(new UTF8Encoding(false).GetBytes(Report)); Message = "Report saved."; Raise();
        }
        catch { Message = "The report could not be saved. Choose a new file outside browser data."; Raise(); }
    }

    /// <summary>Requests a pause and releases the session; recovery artifacts stay on disk. A running write finishes first.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _session?.Transaction.RequestPause(); DisposeSession(); _clearSecrets();
    }

    private void OnProgress(RestoreTransactionProgress update)
    {
        var session = _session; if (session is null) return;
        // Called by the engine thread while it holds its lock; snapshot the states and update on the host's UI thread.
        var states = session.Transaction.EntryStates.ToArray(); var rolling = update.State == RestoreTransactionState.RollingBack;
        _post(() => { if (!_disposed) Apply(states, rolling); });
    }

    private void RefreshChecklist(bool rolling) { if (_session is { } session) Apply(session.Transaction.EntryStates.ToArray(), rolling); }

    private void Apply(RestoreEntryState[] states, bool rolling)
    {
        var done = 0; var inFlight = 0.0; var steps = _session?.MutationSteps;
        var rowDone = Enumerable.Repeat(true, _checklist.Count).ToArray(); var rowSeen = new bool[_checklist.Count];
        for (var i = 0; i < states.Length; i++)
        {
            var state = states[i]; var row = steps is not null && i < steps.Count ? steps[i] : i;
            // While restoring, Applied is done; while rolling back, Recovered or never-touched work counts as resolved.
            var resolved = rolling ? state is RestoreEntryState.Recovered or RestoreEntryState.Untouched : state == RestoreEntryState.Applied;
            if (row < _checklist.Count) { rowSeen[row] = true; rowDone[row] &= rolling ? state == RestoreEntryState.Recovered : state == RestoreEntryState.Applied; }
            if (resolved) done++; else if (!rolling && state == RestoreEntryState.Intent) inFlight = 0.5;
        }
        for (var row = 0; row < _checklist.Count; row++) _checklist[row].IsDone = rowSeen[row] && rowDone[row];
        Progress = states.Length == 0 ? 0 : Math.Min(100, (done + inFlight) * 100.0 / states.Length);
        Raise();
    }

    private void Finish(RestorePhase phase, string message)
    {
        Message = message; Report = BuildReport(phase); Phase = phase;
        if (phase == RestorePhase.Completed) Progress = 100;
        _clearSecrets();
        // Completed/Failed keep the session so rollback stays possible; Rolled back and recovery-incomplete runs are final here.
        if (phase == RestorePhase.RolledBack) DisposeSession();
        Raise();
    }

    private void DisposeSession() { _lastSafetyFolder ??= SafetyFolder; var session = _session; _session = null; session?.Dispose(); }

    private void Raise() => Changed?.Invoke();

    private string BuildReview(IReadOnlyList<RestorePlannedItem> items, string archive, BraveProfileRestoreSession session, bool protectedSafety)
    {
        var text = new StringBuilder(_sourceCaption + ": ").AppendLine(archive).AppendLine();
        foreach (var group in items.GroupBy(i => i.InstallationName))
        {
            text.AppendLine(group.Key);
            foreach (var item in group)
            {
                text.Append("  \"").Append(item.SourceName).Append("\"  →  ").Append(item.ProfileName).Append("  ").AppendLine(Path.GetFullPath(item.Profile.ProfileDirectory));
                foreach (var category in item.EffectiveCategories) text.Append("      ").AppendLine(RestoreCategories.ReviewLine(category));
            }
        }
        foreach (var note in session.Notes) text.AppendLine("Note: " + note);
        text.AppendLine().AppendLine("Not changed: all other categories and profiles. Nothing is merged.").AppendLine();
        return (protectedSafety
                ? text.AppendLine("Encrypted safety backup:").AppendLine("  " + session.SafetyPath)
                    .AppendLine("Keep Brave closed. A lost safety-backup password cannot be recovered by the application.")
                : text.AppendLine("Safety backup (kept until you choose to delete it):").AppendLine("  " + session.SafetyPath)
                    .AppendLine("Keep Brave closed."))
            .ToString();
    }

    private string BuildReport(RestorePhase phase)
    {
        var text = new StringBuilder();
        text.AppendLine("BraveBackup restore report").AppendLine("Outcome: " + phase).AppendLine(_sourceCaption + ": " + _archivePath);
        if (_session is { } session)
        {
            text.AppendLine("Engine state: " + session.Transaction.State).AppendLine("Safety backup: " + session.SafetyPath).AppendLine("Journal: " + session.JournalPath);
            var states = session.Transaction.EntryStates;
            text.AppendLine("Files restored: " + states.Count(s => s == RestoreEntryState.Applied) + " of " + states.Count + "; recovered: " + states.Count(s => s == RestoreEntryState.Recovered));
            var next = 0; var steps = session.MutationSteps;
            foreach (var group in _items.GroupBy(p => p.InstallationName))
            {
                text.AppendLine(group.Key);
                foreach (var item in group)
                    foreach (var category in item.EffectiveCategories)
                    {
                        var mine = Enumerable.Range(0, states.Count).Where(i => steps[i] == next).Select(i => states[i]).ToArray(); next++;
                        var state = mine.Length == 0 ? RestoreEntryState.Untouched : mine.All(x => x == mine[0]) ? mine[0] : mine.Min();
                        text.AppendLine($"  {item.ProfileName} › {RestoreCategories.Label(category)}: {state}" + (mine.Length > 1 ? $" ({mine.Length} folders)" : ""));
                    }
            }
            foreach (var note in session.Notes) text.AppendLine("Note: " + note);
        }
        return text.ToString();
    }

    private static string Describe(Exception exception, string fallback) => exception switch
    {
        IOException io when io.Message.StartsWith("Close Brave", StringComparison.Ordinal) || io.Message.Contains("browser state", StringComparison.Ordinal) =>
            "Brave appears to be running or cannot be verified. Close it and try again.",
        InvalidDataException invalid when invalid.Message.Contains("open it in Brave", StringComparison.Ordinal) => invalid.Message,
        IOException => fallback + " A file, folder or the source backup changed or is not accessible.",
        _ => fallback
    };
}
