namespace BraveBackup.Backup.Compare;

/// <summary>
/// Where the data of a compared component lives when it is not an installed profile, and what Apply needs to write a new version back safely.
/// Installed profiles are written through the restore engine instead (see <see cref="CompareNode.LivePath"/>).
/// </summary>
public abstract record WriteBackTarget;

/// <summary>One category of one profile inside a <c>.bravebackup</c> file.</summary>
/// <param name="Path">The backup file.</param>
/// <param name="ProfileId">The archive-local id of the profile.</param>
/// <param name="Category">The category id (<c>bookmarks</c> or <c>settings</c>).</param>
/// <param name="FilesDigest">Identifies the category's files as they were when compared (see <see cref="ArchiveWriteBack.DigestOf"/>); a different digest at Apply means the backup changed.</param>
/// <param name="Encrypted">Whether the backup is encrypted (its password is asked for again at Apply and is not kept).</param>
public sealed record ArchiveTarget(string Path, Guid ProfileId, string Category, string FilesDigest, bool Encrypted) : WriteBackTarget;

/// <summary>The bookmarks export (<c>Bookmarks.json</c>) of an export folder.</summary>
/// <param name="Folder">The export folder.</param>
/// <param name="FileSha256">The SHA-256 of the file as it was when compared; a different hash at Apply means the file changed.</param>
public sealed record ExportTarget(string Folder, string FileSha256) : WriteBackTarget;
