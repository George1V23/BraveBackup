using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Discovery;
using BraveBackup.Core.Restore;
using BraveBackup.Platform.Files;
using BraveBackup.Platform.Host;
using BraveBackup.Platform.Processes;
using BraveBackup.Platform.Recovery;

namespace BraveBackup.Backup.Restore;

/// <summary>
/// Writes an already merged Bookmarks file into one target profile through the same safety engine as a restore (the guarded engine on Linux): Brave must be stopped, a safety backup and journal are made
/// first, the write is verified and can be rolled back exactly. The merged bytes are frozen in an owner-only temporary file (the engine's verified "source"), deleted when the session is disposed.
/// </summary>
public static class BraveBookmarksMergeSession
{
    /// <param name="mergedBookmarks">The complete new Bookmarks file; it must be valid Chromium bookmarks.</param>
    /// <param name="safetyPassword">Null selects the automatic, unprotected safety backup (plain framing); otherwise the artifacts are encrypted with it.</param>
    public static BraveProfileRestoreSession Create(BraveAppInfo installation, BraveProfileInfo profile, byte[] mergedBookmarks, string recoveryDirectory,
        string? safetyPassword, Func<ProcessPresence>? observe = null, CancellationToken token = default)
    {
        BraveBookmarksRestore.CheckSupported(mergedBookmarks);
        return BraveFileWriteSession.Create(installation, profile, "bookmarks", BraveBookmarksRestore.FileName, mergedBookmarks,
            directory => BraveBookmarksRestore.BuildImage(mergedBookmarks, directory), recoveryDirectory, safetyPassword, observe, token, BraveBookmarksRestore.StaleCopies);
    }
}

/// <summary>
/// The guarded write of one file of one profile that is not taken from a backup (a merged Bookmarks file, a settings copy): the new content is frozen in an
/// owner-only temporary source file, and the write runs through the guarded engine on Linux or the transaction store elsewhere, so it has the safety backup,
/// journal, verification and exact rollback of a restore.
/// </summary>
public static class BraveFileWriteSession
{
    /// <param name="category">The category id the journal and report show ("bookmarks", "settings").</param>
    /// <param name="fileName">The file inside the profile directory that is replaced.</param>
    /// <param name="sourceBytes">The bytes frozen as the engine's verified source.</param>
    /// <param name="buildImage">Builds the replacement image of the destination file for the profile directory (reads that file's metadata).</param>
    /// <param name="removeAlso">Files of the same profile that are deleted in the same transaction when they exist (a stale copy Brave would trust over the new file); the safety backup holds them and a rollback puts them back.</param>
    public static BraveProfileRestoreSession Create(BraveAppInfo installation, BraveProfileInfo profile, string category, string fileName, byte[] sourceBytes,
        Func<string, RestoreFileImage> buildImage, string recoveryDirectory, string? safetyPassword, Func<ProcessPresence>? observe = null, CancellationToken token = default, IReadOnlyList<string>? removeAlso = null)
    {
        var folder = CompareWorkspace.CreateMergeFolder();
        var source = Path.Combine(folder, "source." + category + ".bin");
        void Cleanup() { try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        RestoreFileImage? image = null; RestoreTransactionStore? store = null; IRestoreArtifacts? artifacts = null;
        try
        {
            using (var output = BackupFileOperations.CreatePrivateFile(source)) output.Write(sourceBytes);
            image = buildImage(profile.ProfileDirectory);
            var stale = (removeAlso ?? []).Where(name => File.Exists(Path.Combine(profile.ProfileDirectory, name))).ToArray();
            var steps = new int[stale.Length + 1];
            RestoreMutation Removal(string _) => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), category, new RestoreFileImage(false, []));
            if (HostEnvironment.IsLinux)
            {
                // Linux: the guarded engine (directory lock, last-moment re-checks, rollback without the source, restart record when encrypted).
                var guardedOperation = Guid.NewGuid();
                var mutation1 = new RestoreMutation(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), category, image);
                var linux = LinuxRestoreSession.Open(guardedOperation, source, recoveryDirectory,
                    [new LinuxRestoreDestination(mutation1, installation, profile, fileName), .. stale.Select(name => new LinuxRestoreDestination(Removal(name), installation, profile, name))], safetyPassword,
                    [Path.GetFullPath(installation.UserDataDirectory)], observe, token);
                return new BraveProfileRestoreSession(linux.Transaction, linux, null, linux.Artifacts, steps, [], Cleanup)
                { RestartRecordPath = safetyPassword is null ? null : linux.Artifacts.RestartRecordPath };
            }
            var context = BraveRestoreContext.Capture(source, [(installation, profile)], observe, token);
            var operation = Guid.NewGuid();
            var scope = new RestoreArtifactScope(operation, recoveryDirectory, source, [Path.GetFullPath(installation.UserDataDirectory)], unprotected: safetyPassword is null);
            artifacts = RecoveryPlatform.AcquireArtifacts(scope);
            var directory = Path.GetFullPath(profile.ProfileDirectory);
            var mutations = new List<RestoreMutation> { new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), category, image) };
            mutations.AddRange(stale.Select(Removal));
            var targets = mutations.Zip([fileName, .. stale]).ToDictionary(pair => pair.First.Id, pair => (directory, pair.Second));
            store = RestoreTransactionStore.Create(context, artifacts, targets, token);
            var transaction = safetyPassword is null ? RestoreTransaction.Unprotected(mutations, store, operation) : new RestoreTransaction(mutations, store, safetyPassword, operation);
            return new BraveProfileRestoreSession(transaction, store, (IDisposable)artifacts, scope, steps, [], Cleanup);
        }
        catch { store?.Dispose(); (artifacts as IDisposable)?.Dispose(); Cleanup(); throw; }
        finally { image?.Dispose(); }
    }
}
