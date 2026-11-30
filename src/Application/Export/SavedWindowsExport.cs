using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.TabManagerPlus;
using BraveBackup.Backup.Export;
using BraveBackup.Extensions.TabManagerPlus;
using BraveBackup.Platform.Files;

namespace BraveBackup.Application.Export;

/// <summary>What an export wrote, for the message shown to the user.</summary>
public sealed record SavedWindowsExportResult(string Path, int Windows, int Tabs, int SkippedWithoutTabs);

/// <summary>
/// Writes one archived profile's Tab Manager Plus saved windows as the extension's own sessions file. The user imports it in the extension
/// (Options → Import) while Brave is open; BraveBackup writes nothing into a browser profile, so no safety backup is involved.
/// </summary>
public static class SavedWindowsExportOperation
{
    /// <summary>Reads and verifies the saved windows from the backup and creates <paramref name="destination"/> (never overwrites; outside browser data).</summary>
    public static SavedWindowsExportResult Export(string archivePath, string? password, Guid sourceProfileId, string destination, CancellationToken token = default)
    {
        var full = ExportDestinationGuard.Validate(destination);
        var inspection = BraveArchiveInspection.Read(archivePath, password, token);
        var manifest = inspection.Manifest ?? throw new InvalidDataException("Unlock the archive first.");
        SavedWindowCollection collection;
        using (var source = SnapshotFileAccess.OpenRead(inspection.SourcePath))
            collection = BraveTabManagerPlusRestore.ReadCollection(source, password, manifest, sourceProfileId, token);
        var bytes = SavedWindowsExport.Build(collection, out var exported, out var skipped);
        if (exported == 0) throw new InvalidDataException("The backup holds no saved windows with tabs to export.");
        using (var output = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None)) output.Write(bytes);
        return new(full, exported, collection.Windows.Where(w => w.Tabs.Length > 0).Sum(w => w.Tabs.Length), skipped);
    }
}

/// <summary>What a session export wrote.</summary>
public sealed record SessionExportResult(string Path, int Windows, int Tabs, int SkippedScripts);

/// <summary>
/// Writes one archived profile's last persisted session as a bookmarks HTML file (a folder per window) that Brave's "Import bookmarks" reads. Brave's own
/// session files are native and cannot be written back safely, so nothing is written into a browser profile.
/// </summary>
public static class SessionsExportOperation
{
    public static async Task<SessionExportResult> ExportAsync(string archivePath, string? password, Guid sourceProfileId, string destination, CancellationToken token = default)
    {
        var full = ExportDestinationGuard.Validate(destination);
        if (File.Exists(full)) throw new BackupOperationException("export-destination-exists", "The destination file already exists.");
        var inspection = BraveArchiveInspection.Read(archivePath, password, token);
        var manifest = inspection.Manifest ?? throw new InvalidDataException("Unlock the archive first.");
        BraveBackup.Core.Portable.PortableSession session;
        using (var source = SnapshotFileAccess.OpenRead(inspection.SourcePath))
            session = BraveBackup.Backup.Categories.Sessions.BraveSessionsExport.ReadSession(source, password, manifest, sourceProfileId, token);
        var result = BraveBackup.Backup.Categories.Sessions.BraveSessionsExport.ToBookmarks(session, DateTimeOffset.Now);
        if (result.Tabs == 0) throw new InvalidDataException("The backed-up session has no tabs to export.");
        await BraveBackup.Backup.Categories.Bookmarks.BraveBookmarksHtmlExporter.ExportToFileAsync(result.File, full, token);
        return new(full, result.Windows, result.Tabs, result.SkippedScripts);
    }
}
