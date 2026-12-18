using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using BraveBackup.Backup.Export;
using BraveBackup.Core.Archive;
using BraveBackup.Platform.Files;

namespace BraveBackup.Backup.Compare;

/// <summary>
/// Writes a new version of one category of one profile into an existing <c>.bravebackup</c> file. The archive is rewritten as a new file next to the old one
/// (same encryption and password, same entries, new files and manifest descriptors for that category only), checked completely with
/// <see cref="BackupArchive.Validate(Stream, string?, CancellationToken)"/>, and only then swapped in: the old file stays next to it as <c>&lt;name&gt;.previous</c>
/// (a <c>.previous</c> from an earlier write-back is replaced). The archive format version does not change, so only categories the archive already has can be
/// replaced. Nothing is written when the archive differs from the one that was compared.
/// </summary>
public static class ArchiveWriteBack
{
    /// <summary>The digest that identifies a category's files (paths, roles, lengths and hashes) in a manifest.</summary>
    public static string DigestOf(ArchiveCategory category) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",
            category.Files.Select(f => $"{f.Path}|{f.Role}|{f.Length}|{f.Sha256}")))));

    /// <summary>Replaces the payloads of the target category; <paramref name="payloads"/> holds the new bytes by role (every role of the category).</summary>
    /// <param name="password">The password of an encrypted backup; null for a plain one. Not kept.</param>
    /// <exception cref="InvalidOperationException">The backup changed since it was compared ("Changed since compared").</exception>
    /// <exception cref="InvalidDataException">The backup cannot be opened (the message never contains data from the file), or the new content is not valid for it.</exception>
    public static void Replace(ArchiveTarget target, IReadOnlyDictionary<string, byte[]> payloads, string? password,
        CancellationToken token = default)
    {
        var path = ExportDestinationGuard.Validate(target.Path);
        var temp = Path.Combine(Path.GetDirectoryName(path)!, $".bravebackup-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                input.Position = 0;
                var encrypted = ArchiveEncryption.IsEncrypted(input);
                if (encrypted != target.Encrypted) throw new InvalidOperationException("Changed since compared");
                if (encrypted && string.IsNullOrEmpty(password))
                    throw new InvalidDataException("This backup is encrypted: enter its password.");
                ArchiveManifest manifest;
                try
                {
                    manifest = BackupArchive.Validate(input, password, token);
                }
                catch (Exception error) when (error is CryptographicException or IOException or InvalidDataException)
                {
                    throw new InvalidDataException(
                        "The backup could not be opened. Check the file and, for an encrypted backup, the password.");
                }

                var category = manifest.Installations.SelectMany(i => i.Profiles).Where(p => p.Id == target.ProfileId)
                    .SelectMany(p => p.Categories).FirstOrDefault(c => c.Id == target.Category);
                if (category is null || DigestOf(category) != target.FilesDigest)
                    throw new InvalidOperationException("Changed since compared");
                if (category.Files.Any(f => !payloads.ContainsKey(f.Role)) || payloads.Count != category.Files.Length)
                    throw new InvalidDataException("The new content does not match the backup's layout.");

                input.Position = 0;
                using var decrypted = encrypted ? ArchiveEncryption.OpenReader(input, password!, token) : null;
                using var old = new ZipArchive(decrypted ?? input, ZipArchiveMode.Read, leaveOpen: true);
                using (var output = BackupFileOperations.CreatePrivateFile(temp))
                {
                    created = true;
                    using (var sealedOutput =
                           encrypted ? ArchiveEncryption.CreateWriter(output, password!, token) : null)
                    using (var zip = new ZipArchive(sealedOutput ?? output, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        var replaced = category.Files.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
                        var level = BackupArchive.Compression(manifest.Compression);
                        foreach (var entry in old.Entries.Where(e =>
                                     e.FullName != "manifest.json" && !replaced.Contains(e.FullName)))
                        {
                            token.ThrowIfCancellationRequested();
                            using var from = entry.Open();
                            using var to = zip.CreateEntry(entry.FullName, level).Open();
                            from.CopyTo(to);
                        }

                        var files = category.Files.Select(f =>
                                BackupArchive.WriteFile(zip, f.Path, f.Role, payloads[f.Role], manifest.Compression,
                                    token))
                            .ToArray();
                        BackupArchive.WriteManifest(zip, manifest with
                        {
                            Installations = manifest.Installations.Select(i => i with
                            {
                                Profiles = i.Profiles.Select(p => p.Id != target.ProfileId
                                    ? p
                                    : p with
                                    {
                                        Categories = p.Categories.Select(c =>
                                            c.Id == target.Category ? c with { Files = files } : c).ToArray()
                                    }).ToArray()
                            }).ToArray()
                        });
                    }

                    output.Flush(flushToDisk: true);
                }
            }

            token.ThrowIfCancellationRequested();
            using (var verify = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.None))
                BackupArchive.Validate(verify, password, token);
            ExportDestinationGuard.Validate(path);
            File.Replace(temp, path, path + ".previous");
            created = false;
        }
        finally
        {
            if (created)
                try
                {
                    File.Delete(temp);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    /* a leftover temporary file next to the backup is harmless; the backup itself is untouched */
                }
        }
    }
}