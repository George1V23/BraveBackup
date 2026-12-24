using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using BraveBackup.Platform;
using BraveBackup.Core.Archive;
using BraveBackup.Core.Restore;
using BraveBackup.Platform.Files;
using BraveBackup.Platform.Processes;
using BraveBackup.Platform.Recovery;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Discovery;
using BraveBackup.Backup.Restore;

namespace BraveBackup.Backup.Categories.Bookmarks;

/// <summary>
/// Bookmarks-only restore: the archive's exact native <c>Bookmarks</c> byte snapshot (<c>native-source</c>) becomes the destination
/// profile's <c>Bookmarks</c> file. No format is converted or invented. Nothing else in the profile is read or written.
/// </summary>
/// <remarks>
/// Only snapshots that parse as Chromium bookmarks <c>version</c> 1 and are at most 64 MiB are restorable. Existing destinations keep
/// their permissions (modified time becomes the restore time). Absent destinations (Linux only) borrow the permissions of the same
/// profile's existing <c>Preferences</c> file; without it the profile has never been used and Brave must create it first.
/// <c>Bookmarks.bak</c>, sync state and favicons are not touched; Brave regenerates them. Windows is not natively validated.
/// </remarks>
public static class BraveBookmarksRestore
{
    public const string FileName = "Bookmarks";
    public const int MaximumBytes = 64 * 1024 * 1024;

    /// <summary>
    /// Brave keeps an encrypted copy of the bookmarks next to the file. Brave Nightly 160 loads that copy and discards a newer plain <c>Bookmarks</c> file
    /// (measured: a file with an added folder was overwritten with the copy's content at the next start; without the copy Brave keeps the file and writes a new copy).
    /// The copy is deleted together with a written <c>Bookmarks</c> so that Brave reads the file. Its format is not read or written here.
    /// </summary>
    public static readonly IReadOnlyList<string> StaleCopies = ["EncryptedBookmarks2"];

    /// <summary>Reads and verifies the native bookmark snapshot of one archived profile; the caller clears the returned bytes.</summary>
    public static byte[] ReadSource(Stream archive, string? password, ArchiveManifest manifest, Guid sourceProfileId, CancellationToken token = default)
    {
        var bytes = BraveArchivePayload.Read(archive, password, manifest, sourceProfileId, "bookmarks", 1, "native-source", MaximumBytes, "bookmarks", token);
        try { CheckSupported(bytes); return bytes; }
        catch { CryptographicOperations.ZeroMemory(bytes); throw; }
    }

    /// <summary>Requires strict UTF-8 JSON that parses as Chromium bookmarks <c>version</c> 1 (a leading BOM is tolerated, as in capture).</summary>
    public static void CheckSupported(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("The bookmarks snapshot exceeds the 64 MiB restore limit.");
        var parsed = BraveBookmarksParser.Parse(new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿'));
        if (parsed.Version != 1) throw new InvalidDataException("Only Chromium bookmarks version 1 can be restored.");
    }

    /// <summary>Builds the replacement image for a destination profile directory, with metadata taken from that profile's existing files.</summary>
    public static RestoreFileImage BuildImage(ReadOnlySpan<byte> sourceBytes, string profileDirectory, DateTime? nowUtc = null)
    {
        CheckSupported(sourceBytes);
        var now = (nowUtc ?? DateTime.UtcNow).Ticks;
        var directory = Path.GetFullPath(profileDirectory);
        var existing = Path.Combine(directory, FileName);
        var exists = SnapshotFileAccess.Kind(existing) == SnapshotNodeKind.RegularFile;
        string donor;
        if (exists) donor = existing;
        else if (RecoveryPlatform.CanCreateFromSibling && SnapshotFileAccess.Kind(Path.Combine(directory, "Preferences")) == SnapshotNodeKind.RegularFile)
            donor = Path.Combine(directory, "Preferences");
        else throw new InvalidDataException(RecoveryPlatform.CanCreateFromSibling
            ? "The destination profile has no Bookmarks or Preferences file; open it in Brave once first."
            : "Restoring into a destination without a Bookmarks file is not supported on this platform yet.");
        using var handle = File.OpenHandle(donor, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // The modified time becomes the restore time.
        var metadata = RecoveryPlatform.CaptureMetadata(handle, now);
        try { return new RestoreFileImage(true, sourceBytes, metadata); }
        finally { CryptographicOperations.ZeroMemory(metadata); }
    }
}
