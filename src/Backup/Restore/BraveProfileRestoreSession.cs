using System.Security.Cryptography;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Categories.Extensions;
using BraveBackup.Backup.Categories.Settings;
using BraveBackup.Backup.Discovery;
using BraveBackup.Core.Restore;
using BraveBackup.Platform.Files;
using BraveBackup.Platform.Processes;
using BraveBackup.Platform.Recovery;
using BraveBackup.Platform.Recovery.Linux;

namespace BraveBackup.Backup.Restore;

/// <summary>
/// One explicit source-profile to destination-profile mapping and the categories to restore into it (archive profile identity, never a
/// directory name). Without <paramref name="Categories"/> only bookmarks are restored.
/// </summary>
public sealed record BraveProfileRestoreItem(Guid SourceProfileId, BraveAppInfo Installation, BraveProfileInfo Profile, IReadOnlyList<string>? Categories = null)
{
    /// <summary>The categories to restore, in order and without duplicates.</summary>
    public IReadOnlyList<string> EffectiveCategories => (Categories ?? ["bookmarks"]).Distinct(StringComparer.Ordinal).ToArray();
}

/// <summary>
/// Owns everything for one explicit restore of the supported categories (today Bookmarks and Settings): frozen context, recovery artifacts, retained
/// targets and the transaction. Creating it writes nothing; the host must call <see cref="Transaction"/> Prepare/Run only after the user presses Restore.
/// </summary>
/// <remarks>Each profile and category becomes one mutation in the order given; the file written is <c>Bookmarks</c> or <c>Preferences</c>.</remarks>
public sealed class BraveProfileRestoreSession : IDisposable
{
    private readonly IDisposable _artifacts;
    private readonly RestoreTransactionStore _store;
    public RestoreTransaction Transaction { get; }
    /// <summary>Full path of the safety artifact that Prepare will create.</summary>
    public string SafetyPath { get; }
    /// <summary>Full path of the journal artifact.</summary>
    public string JournalPath { get; }
    /// <summary>For every mutation, the index of the (item, category) step it belongs to; a step is one checklist row.</summary>
    public IReadOnlyList<int> MutationSteps { get; }
    /// <summary>Full path of the authenticated restart record that allows rollback after an app restart; null when this restore cannot offer it (plain safety backup, folder targets or a non-Linux host).</summary>
    public string? RestartRecordPath { get; private init; }
    /// <summary>Plain-language lines about what the plan skips (for example extensions that are not installed in the destination).</summary>
    public IReadOnlyList<string> Notes { get; }

    private readonly Action? _cleanup;
    internal BraveProfileRestoreSession(RestoreTransaction transaction, RestoreTransactionStore store, IDisposable artifacts, RestoreArtifactScope scope,
        IReadOnlyList<int> mutationSteps, IReadOnlyList<string> notes, Action? cleanup = null)
    { Transaction = transaction; _store = store; _artifacts = artifacts; SafetyPath = scope.SafetyPath; JournalPath = scope.JournalPath; MutationSteps = mutationSteps; Notes = notes; _cleanup = cleanup; }

    /// <summary>File inside a profile directory that the category writes, or null for an unsupported category.</summary>
    public static string? TargetFileName(string category) => category switch
    {
        "bookmarks" => BraveBookmarksRestore.FileName,
        BraveSettingsRestore.CategoryId => BraveSettingsRestore.FileName,
        BraveExtensionsRestore.CategoryId => string.Empty,   // folders, not one file; see the mutation list
        _ => null
    };

    /// <summary>Validates the archive and every mapping, freezes the context and retains targets. Throws without writing on any problem.</summary>
    /// <param name="safetyPassword">Encrypts the safety backup and journal in <paramref name="recoveryDirectory"/>. Null selects the automatic, unprotected safety backup (plain framing, owner-only files); pass it only for the app-managed folder.</param>
    public static BraveProfileRestoreSession Create(string archivePath, string? archivePassword, IReadOnlyList<BraveProfileRestoreItem> items,
        string recoveryDirectory, string? safetyPassword, Func<ProcessPresence>? observe = null, CancellationToken token = default)
    {
        if (items.Count == 0) throw new InvalidDataException("Select at least one restore mapping.");
        var steps = items.SelectMany(item => item.EffectiveCategories.Select(category => (Item: item, Category: category))).ToArray();
        if (steps.Length == 0 || steps.Any(step => TargetFileName(step.Category) is null))
            throw new InvalidDataException("Select at least one supported data category for every mapping.");
        var inspection = BraveArchiveInspection.Read(archivePath, archivePassword, token);
        var manifest = inspection.Manifest ?? throw new InvalidDataException("Unlock the archive first.");
        // One planned write: a file in the profile directory, or a whole folder (extension storage) below it.
        var writes = new List<(int Step, string Category, string Directory, string Name, bool Folder, RestoreFileImage Image)>();
        var notes = new List<string>();
        try
        {
            using (var source = SnapshotFileAccess.OpenRead(inspection.SourcePath))
                for (var index = 0; index < steps.Length; index++)
                {
                    var (item, category) = steps[index]; var directory = item.Profile.ProfileDirectory;
                    if (category == BraveExtensionsRestore.CategoryId)
                    {
                        if (!BraveExtensionsRestore.IsSupportedHost) throw new InvalidDataException("Extension data restore is not available on this platform yet.");
                        using var plan = BraveExtensionsRestore.ReadPlan(source, archivePassword, manifest, item.SourceProfileId, directory, token);
                        foreach (var target in plan.Targets)
                            writes.Add((index, category, target.ParentDirectory, target.ExtensionId, true, target.Image.Clone()));
                        notes.AddRange(plan.Skipped.Select(skip => $"{Path.GetFileName(Path.TrimEndingDirectorySeparator(directory))}: {skip.Label} skipped. {skip.Reason}"));
                        notes.Add($"{Path.GetFileName(Path.TrimEndingDirectorySeparator(directory))}: restoring data of {plan.Targets.Select(t => t.ExtensionId).Distinct().Count()} installed extension(s); package files are not restored.");
                    }
                    else if (category == "bookmarks")
                    {
                        var bytes = BraveBookmarksRestore.ReadSource(source, archivePassword, manifest, item.SourceProfileId, token);
                        try { writes.Add((index, category, directory, TargetFileName(category)!, false, BraveBookmarksRestore.BuildImage(bytes, directory))); }
                        finally { CryptographicOperations.ZeroMemory(bytes); }
                    }
                    else
                    {
                        var bytes = BraveSettingsRestore.ReadSource(source, archivePassword, manifest, item.SourceProfileId, token);
                        try { writes.Add((index, category, directory, TargetFileName(category)!, false, BraveSettingsRestore.BuildImage(bytes, directory))); }
                        finally { CryptographicOperations.ZeroMemory(bytes); }
                    }
                }
            var context = BraveRestoreContext.Capture(inspection.SourcePath, items.Select(i => (i.Installation, i.Profile)).ToArray(), observe, token);
            var operation = Guid.NewGuid();   // names the artifacts and identifies the transaction, so a restart record can find its own operation
            var scope = new RestoreArtifactScope(operation, recoveryDirectory, inspection.SourcePath,
                items.Select(i => Path.GetFullPath(i.Installation.UserDataDirectory)).Distinct(), unprotected: safetyPassword is null);
            var artifacts = RecoveryPlatform.AcquireArtifacts(scope);
            RestoreTransactionStore? store = null;
            try
            {
                var ids = writes.Select(_ => Guid.NewGuid()).ToArray();
                var folders = writes.Where(w => w.Folder).Select(w => (Path.GetFullPath(w.Directory), w.Name)).ToHashSet();
                var map = writes.Select((w, index) => (ids[index], (Path.GetFullPath(w.Directory), w.Name))).ToDictionary(pair => pair.Item1, pair => pair.Item2);
                Func<string, string, CancellationToken, IRestoreTargetState> open = (directory, name, cancel) =>
                    folders.Contains((Path.GetFullPath(directory), name)) ? new DirectoryRestoreTarget(directory, name, cancel) : RecoveryPlatform.OpenTarget(directory, name, cancel);
                // Restart rollback needs an authenticated (encrypted) safety backup and file targets that can describe their directory chain.
                if (safetyPassword is not null && artifacts is RestoreArtifactLease lease && folders.Count == 0)
                {
                    var owners = writes.Select((w, index) => (ids[index], (Path.GetFullPath(steps[w.Step].Item.Installation.UserDataDirectory), Path.TrimEndingDirectorySeparator(Path.GetFullPath(w.Directory))))).ToDictionary(pair => pair.Item1, pair => pair.Item2);
                    store = new RestartRestoreStore(context, lease, map, owners, open, token);
                }
                else store = new RestoreTransactionStore(context, artifacts, map, open, token);
                var mutations = writes.Select((w, index) => new RestoreMutation(ids[index],
                    manifest.Installations.First(i => i.Profiles.Any(p => p.Id == steps[w.Step].Item.SourceProfileId)).Id, steps[w.Step].Item.SourceProfileId,
                    w.Category, w.Image)).ToArray();
                var transaction = safetyPassword is null ? RestoreTransaction.Unprotected(mutations, store, operation) : new RestoreTransaction(mutations, store, safetyPassword, operation);
                return new(transaction, store, (IDisposable)artifacts, scope, writes.Select(w => w.Step).ToArray(), notes) { RestartRecordPath = store is RestartRestoreStore ? scope.RestartRecordPath : null };
            }
            catch { store?.Dispose(); (artifacts as IDisposable)?.Dispose(); throw; }
        }
        finally { foreach (var write in writes) write.Image.Dispose(); }
    }

    /// <summary>Disposes the transaction, retained targets and artifact ownership; recovery artifacts stay on disk.</summary>
    public void Dispose() { Transaction.Dispose(); _store.Dispose(); _artifacts.Dispose(); _cleanup?.Invoke(); }
}
