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
            directory => BraveBookmarksRestore.BuildImage(mergedBookmarks, directory), recoveryDirectory, safetyPassword, observe, token);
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
    public static BraveProfileRestoreSession Create(BraveAppInfo installation, BraveProfileInfo profile, string category, string fileName, byte[] sourceBytes,
        Func<string, RestoreFileImage> buildImage, string recoveryDirectory, string? safetyPassword, Func<ProcessPresence>? observe = null, CancellationToken token = default)
    {
        var folder = Path.Combine(Path.GetTempPath(), "BraveBackup-merge-" + Guid.NewGuid().ToString("N"));
        BackupFileOperations.CreatePrivateDirectory(folder);
        var source = Path.Combine(folder, "source." + category + ".bin");
        void Cleanup() { try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        RestoreFileImage? image = null; RestoreTransactionStore? store = null; IRestoreArtifacts? artifacts = null;
        try
        {
            using (var output = BackupFileOperations.CreatePrivateFile(source)) output.Write(sourceBytes);
            image = buildImage(profile.ProfileDirectory);
            if (HostEnvironment.IsLinux)
            {
                // Linux: the guarded engine (directory lock, last-moment re-checks, rollback without the source, restart record when encrypted).
                var guardedOperation = Guid.NewGuid();
                var mutation1 = new RestoreMutation(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), category, image);
                var linux = LinuxRestoreSession.Open(guardedOperation, source, recoveryDirectory,
                    [new LinuxRestoreDestination(mutation1, installation, profile, fileName)], safetyPassword,
                    [Path.GetFullPath(installation.UserDataDirectory)], observe, token);
                return new BraveProfileRestoreSession(linux.Transaction, linux, null, linux.Artifacts, [0], [], Cleanup)
                { RestartRecordPath = safetyPassword is null ? null : linux.Artifacts.RestartRecordPath };
            }
            var context = BraveRestoreContext.Capture(source, [(installation, profile)], observe, token);
            var operation = Guid.NewGuid();
            var scope = new RestoreArtifactScope(operation, recoveryDirectory, source, [Path.GetFullPath(installation.UserDataDirectory)], unprotected: safetyPassword is null);
            artifacts = RecoveryPlatform.AcquireArtifacts(scope);
            var id = Guid.NewGuid();
            store = RestoreTransactionStore.Create(context, artifacts, new Dictionary<Guid, (string, string)> { [id] = (Path.GetFullPath(profile.ProfileDirectory), fileName) }, token);
            var mutation = new RestoreMutation(id, Guid.NewGuid(), Guid.NewGuid(), category, image);
            var transaction = safetyPassword is null ? RestoreTransaction.Unprotected([mutation], store, operation) : new RestoreTransaction([mutation], store, safetyPassword, operation);
            return new BraveProfileRestoreSession(transaction, store, (IDisposable)artifacts, scope, [0], [], Cleanup);
        }
        catch { store?.Dispose(); (artifacts as IDisposable)?.Dispose(); Cleanup(); throw; }
        finally { image?.Dispose(); }
    }
}
