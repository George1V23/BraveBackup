using System.Security.Cryptography;
using System.Text.Json;
using BraveBackup.Backup.Export;
using BraveBackup.Core.Portable;
using BraveBackup.Platform.Files;

namespace BraveBackup.Backup.Compare;

/// <summary>
/// Writes a new <c>Bookmarks.json</c> into an export folder: a new file next to the old one, then swapped in, with the old file kept as
/// <c>Bookmarks.json.previous</c>. Nothing is written when the file differs from the one that was compared.
/// </summary>
public static class ExportWriteBack
{
    /// <summary>The SHA-256 (lowercase hex) of the folder's bookmarks export, or null when it has none.</summary>
    public static string? HashOf(string folder)
    {
        var file = Path.Combine(folder, ExportFolderSource.BookmarksFile);
        return File.Exists(file) ? Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))) : null;
    }

    /// <summary>Replaces the folder's bookmarks export with <paramref name="portableJson"/> (a serialized <see cref="BackupModel"/>).</summary>
    /// <exception cref="InvalidOperationException">The file changed since it was compared ("Changed since compared").</exception>
    /// <exception cref="InvalidDataException">The new content is not a bookmarks export.</exception>
    public static void Replace(ExportTarget target, byte[] portableJson)
    {
        var file = ExportDestinationGuard.Validate(Path.Combine(target.Folder, ExportFolderSource.BookmarksFile));
        if (HashOf(target.Folder) != target.FileSha256) throw new InvalidOperationException("Changed since compared");
        try { if (JsonSerializer.Deserialize<BackupModel>(portableJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) is not { SchemaVersion: 1 }) throw new InvalidDataException("The new bookmarks are not a valid export."); }
        catch (JsonException) { throw new InvalidDataException("The new bookmarks are not a valid export."); }
        var temp = Path.Combine(Path.GetDirectoryName(file)!, $".bravebackup-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            using (var output = BackupFileOperations.CreatePrivateFile(temp)) { created = true; output.Write(portableJson); output.Flush(flushToDisk: true); }
            File.Replace(temp, file, file + ".previous");
            created = false;
        }
        finally
        {
            if (created) try { File.Delete(temp); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* a leftover temporary file is harmless */ }
        }
    }
}
