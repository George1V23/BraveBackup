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
        var folder = Path.Combine(Path.GetTempPath(), "BraveBackup-merge-" + Guid.NewGuid().ToString("N"));
        BackupFileOperations.CreatePrivateDirectory(folder);
        var source = Path.Combine(folder, "merged.Bookmarks.json");
        void Cleanup() { try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        RestoreFileImage? image = null; RestoreTransactionStore? store = null; IRestoreArtifacts? artifacts = null;
        try
        {
            using (var output = BackupFileOperations.CreatePrivateFile(source)) output.Write(mergedBookmarks);
            image = BraveBookmarksRestore.BuildImage(mergedBookmarks, profile.ProfileDirectory);
            if (HostEnvironment.IsLinux)
            {
                // Linux: the guarded engine (directory lock, last-moment re-checks, rollback without the source, restart record when encrypted).
                var guardedOperation = Guid.NewGuid();
                var mutation1 = new RestoreMutation(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "bookmarks", image);
                var linux = LinuxRestoreSession.Open(guardedOperation, source, recoveryDirectory,
                    [new LinuxRestoreDestination(mutation1, installation, profile, BraveBookmarksRestore.FileName)], safetyPassword,
                    [Path.GetFullPath(installation.UserDataDirectory)], observe, token);
                return new BraveProfileRestoreSession(linux.Transaction, linux, null, linux.Artifacts, [0], [], Cleanup)
                { RestartRecordPath = safetyPassword is null ? null : linux.Artifacts.RestartRecordPath };
            }
            var context = BraveRestoreContext.Capture(source, [(installation, profile)], observe, token);
            var operation = Guid.NewGuid();
            var scope = new RestoreArtifactScope(operation, recoveryDirectory, source, [Path.GetFullPath(installation.UserDataDirectory)], unprotected: safetyPassword is null);
            artifacts = RecoveryPlatform.AcquireArtifacts(scope);
            var id = Guid.NewGuid();
            store = RestoreTransactionStore.Create(context, artifacts, new Dictionary<Guid, (string, string)> { [id] = (Path.GetFullPath(profile.ProfileDirectory), BraveBookmarksRestore.FileName) }, token);
            var mutation = new RestoreMutation(id, Guid.NewGuid(), Guid.NewGuid(), "bookmarks", image);
            var transaction = safetyPassword is null ? RestoreTransaction.Unprotected([mutation], store, operation) : new RestoreTransaction([mutation], store, safetyPassword, operation);
            return new BraveProfileRestoreSession(transaction, store, (IDisposable)artifacts, scope, [0], [], Cleanup);
        }
        catch { store?.Dispose(); (artifacts as IDisposable)?.Dispose(); Cleanup(); throw; }
        finally { image?.Dispose(); }
    }
}
