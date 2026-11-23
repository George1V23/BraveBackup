using System.Security.Cryptography;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Categories.Settings;
using BraveBackup.Backup.Discovery;
using BraveBackup.Core.Restore;
using BraveBackup.Platform.Files;
using BraveBackup.Platform.Processes;
using BraveBackup.Platform.Recovery;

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

    private BraveProfileRestoreSession(RestoreTransaction transaction, RestoreTransactionStore store, IDisposable artifacts, RestoreArtifactScope scope)
    { Transaction = transaction; _store = store; _artifacts = artifacts; SafetyPath = scope.SafetyPath; JournalPath = scope.JournalPath; }

    /// <summary>File inside a profile directory that the category writes, or null for an unsupported category.</summary>
    public static string? TargetFileName(string category) => category switch
    {
        "bookmarks" => BraveBookmarksRestore.FileName,
        BraveSettingsRestore.CategoryId => BraveSettingsRestore.FileName,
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
        var images = new List<RestoreFileImage>();
        try
        {
            using (var source = SnapshotFileAccess.OpenRead(inspection.SourcePath))
                foreach (var (item, category) in steps)
                {
                    var directory = item.Profile.ProfileDirectory;
                    if (category == "bookmarks")
                    {
                        var bytes = BraveBookmarksRestore.ReadSource(source, archivePassword, manifest, item.SourceProfileId, token);
                        try { images.Add(BraveBookmarksRestore.BuildImage(bytes, directory)); }
                        finally { CryptographicOperations.ZeroMemory(bytes); }
                    }
                    else
                    {
                        var bytes = BraveSettingsRestore.ReadSource(source, archivePassword, manifest, item.SourceProfileId, token);
                        try { images.Add(BraveSettingsRestore.BuildImage(bytes, directory)); }
                        finally { CryptographicOperations.ZeroMemory(bytes); }
                    }
                }
            var context = BraveRestoreContext.Capture(inspection.SourcePath, items.Select(i => (i.Installation, i.Profile)).ToArray(), observe, token);
            var scope = new RestoreArtifactScope(Guid.NewGuid(), recoveryDirectory, inspection.SourcePath,
                items.Select(i => Path.GetFullPath(i.Installation.UserDataDirectory)).Distinct(), unprotected: safetyPassword is null);
            var artifacts = RecoveryPlatform.AcquireArtifacts(scope);
            RestoreTransactionStore? store = null;
            try
            {
                var ids = steps.Select(_ => Guid.NewGuid()).ToArray();
                store = RestoreTransactionStore.Create(context, artifacts,
                    steps.Select((step, index) => (ids[index], (Path.GetFullPath(step.Item.Profile.ProfileDirectory), TargetFileName(step.Category)!)))
                        .ToDictionary(pair => pair.Item1, pair => pair.Item2), token);
                var mutations = steps.Select((step, index) => new RestoreMutation(ids[index],
                    manifest.Installations.First(i => i.Profiles.Any(p => p.Id == step.Item.SourceProfileId)).Id, step.Item.SourceProfileId,
                    step.Category, images[index])).ToArray();
                var transaction = safetyPassword is null ? RestoreTransaction.Unprotected(mutations, store) : new RestoreTransaction(mutations, store, safetyPassword);
                return new(transaction, store, (IDisposable)artifacts, scope);
            }
            catch { store?.Dispose(); (artifacts as IDisposable)?.Dispose(); throw; }
        }
        finally { foreach (var image in images) image.Dispose(); }
    }

    /// <summary>Disposes the transaction, retained targets and artifact ownership; recovery artifacts stay on disk.</summary>
    public void Dispose() { Transaction.Dispose(); _store.Dispose(); _artifacts.Dispose(); }
}
