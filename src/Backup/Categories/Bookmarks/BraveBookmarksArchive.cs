using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Discovery;
using BraveBackup.Core.Archive;

namespace BraveBackup.Backup.Categories.Bookmarks;

/// <summary>Writes one profile's bookmarks category: the exact native <c>Bookmarks</c> bytes plus the portable schema-1 JSON.</summary>
internal static class BraveBookmarksArchive
{
    /// <param name="prefix">Category directory in the archive, ending in <c>/</c>.</param>
    public static ArchiveCategory Capture(BraveProfileInfo profile, string prefix, ZipArchive zip, string compression,
        CaptureTotals totals, IProgress<BackupProgress>? progress, int done, int total, CancellationToken token)
    {
        var snapshot = BraveArchiveBackup.ReadSnapshot(profile.BookmarksPath, token);
        byte[]? portable = null;
        try
        {
            var parsed = BraveBookmarksParser.Parse(new UTF8Encoding(false, true).GetString(snapshot).TrimStart('﻿'));
            portable = JsonSerializer.SerializeToUtf8Bytes(BraveBookmarksExporter.Export(parsed), new JsonSerializerOptions { WriteIndented = true });
            totals.Expanded += snapshot.LongLength + portable.LongLength;
            if (portable.Length > ArchiveLimits.MaxBookmarkBytes || totals.Expanded > ArchiveLimits.MaxBytes - ArchiveLimits.MaxManifestBytes)
                throw new BackupOperationException("size-limit", "Selected data exceeds the archive size limit.");
            progress?.Report(new BackupProgress("Writing", done, total));
            var files = new[]
            {
                BackupArchive.WriteFile(zip, prefix + "source.json", "native-source", snapshot, compression, token),
                BackupArchive.WriteFile(zip, prefix + "portable-v1.json", "portable-v1", portable, compression, token)
            };
            return new ArchiveCategory("bookmarks", 1, files);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(snapshot);
            if (portable != null) CryptographicOperations.ZeroMemory(portable);
        }
    }
}
