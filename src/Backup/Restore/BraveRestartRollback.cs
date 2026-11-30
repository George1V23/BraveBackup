using BraveBackup.Backup.Discovery;
using BraveBackup.Core.Restore;
using BraveBackup.Platform.Processes;

namespace BraveBackup.Backup.Restore;

/// <summary>One destination of a persisted restore and what a rollback would do to it.</summary>
public sealed record RestartRollbackLine(string Category, string Path, string Action, bool Eligible);

/// <summary>What a review of a persisted restore found; pass it back to <see cref="BraveRestartRollback.Roll"/> to confirm exactly this.</summary>
public sealed class RestartRollbackPlan
{
    internal RestartRollbackPlan(RestartRollbackReview review)
    {
        Review = review;
        Lines = review.Targets.Select(t => new RestartRollbackLine(t.Category, t.Path, Describe(t.Decision),
            t.Decision is RestoreRollbackDecision.RestoreOriginal or RestoreRollbackDecision.AlreadyOriginal)).ToArray();
    }
    internal RestartRollbackReview Review { get; }
    /// <summary>The exact destinations and the action for each.</summary>
    public IReadOnlyList<RestartRollbackLine> Lines { get; }
    /// <summary>True when at least one destination can be recovered or is already original.</summary>
    public bool CanRollBack => Lines.Any(line => line.Eligible);
    private static string Describe(RestoreRollbackDecision decision) => decision switch
    {
        RestoreRollbackDecision.Skip => "No change required",
        RestoreRollbackDecision.AlreadyOriginal => "Original already present",
        RestoreRollbackDecision.RestoreOriginal => "Recover original",
        _ => "Conflict · left unchanged"
    };
}

/// <summary>Outcome of a confirmed rollback.</summary>
public sealed record RestartRollbackResult(bool Complete, IReadOnlyList<(string Category, string Path, bool Resolved)> Targets);

/// <summary>
/// Rolls back a restore after the app was closed, from its authenticated <c>.restart.encrypted</c> record and the encrypted safety backup beside it.
/// No source archive is needed. Linux only; the browser must be closed. Review writes nothing; <see cref="Roll"/> re-verifies everything first.
/// </summary>
public static class BraveRestartRollback
{
    /// <summary>True on hosts where restart rollback is available.</summary>
    public static bool IsSupported => OperatingSystem.IsLinux();

    /// <summary>Authenticates the artifacts and reports each destination without changing anything.</summary>
    /// <exception cref="System.Security.Cryptography.CryptographicException">The password is wrong or the artifacts are damaged.</exception>
    public static RestartRollbackPlan Review(string record, string password, IReadOnlyList<(BraveAppInfo Installation, BraveProfileInfo Profile)> profiles,
        Func<ProcessPresence>? observe = null, CancellationToken token = default)
    {
        using var operation = LinuxRestartRollback.Open(record, password, profiles, observe, token);
        return new(operation.Review);
    }

    /// <summary>Reopens the operation, requires it to match <paramref name="reviewed"/> exactly, and recovers the eligible destinations.</summary>
    public static RestartRollbackResult Roll(string record, string password, IReadOnlyList<(BraveAppInfo Installation, BraveProfileInfo Profile)> profiles,
        RestartRollbackPlan reviewed, Func<ProcessPresence>? observe = null, CancellationToken token = default)
    {
        using var operation = LinuxRestartRollback.Open(record, password, profiles, observe, token);
        var state = operation.Rollback(reviewed.Review);
        return new(state == RestoreTransactionState.RolledBack, operation.TargetResults().Select(r => (r.Target.Category, r.Target.Path, r.Resolved)).ToArray());
    }
}
