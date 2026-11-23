using System.IO.Compression;
using System.Security.Cryptography;
using BraveBackup.Core.Archive;

namespace BraveBackup.Backup.Restore;

/// <summary>Reads one verified payload of one archived profile category. The caller owns, uses and clears the returned bytes.</summary>
internal static class BraveArchivePayload
{
    /// <summary>
    /// Finds the single payload with <paramref name="role"/> in the profile's <paramref name="categoryId"/> version <paramref name="categoryVersion"/>,
    /// rejects it when larger than <paramref name="maximumBytes"/>, and returns its bytes only when the stored length and SHA-256 match the manifest.
    /// </summary>
    public static byte[] Read(Stream archive, string? password, ArchiveManifest manifest, Guid sourceProfileId, string categoryId, int categoryVersion,
        string role, long maximumBytes, string label, CancellationToken token)
    {
        var profile = manifest.Installations.SelectMany(i => i.Profiles).FirstOrDefault(p => p.Id == sourceProfileId)
            ?? throw new InvalidDataException("The archive does not contain the selected source profile.");
        var category = profile.Categories.FirstOrDefault(c => c.Id == categoryId && c.Version == categoryVersion)
            ?? throw new InvalidDataException($"The selected source profile has no supported {label} backup.");
        var file = category.Files.SingleOrDefault(f => f.Role == role)
            ?? throw new InvalidDataException($"The archive has no {label} payload for this profile.");
        if (file.Length > maximumBytes) throw new InvalidDataException($"The {label} payload exceeds its restore limit.");
        archive.Position = 0;
        using var decrypted = ArchiveEncryption.IsEncrypted(archive) ? ArchiveEncryption.OpenReader(archive, password ?? string.Empty, token) : null;
        var content = decrypted ?? archive; content.Position = 0;
        using var zip = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
        var bytes = new byte[checked((int)file.Length)];
        try
        {
            using (var input = zip.GetEntry(file.Path)?.Open() ?? throw new InvalidDataException($"Archive {label} payload is missing."))
            {
                input.ReadExactly(bytes);
                if (input.ReadByte() != -1) throw new InvalidDataException($"Archive {label} payload length differs from its manifest.");
            }
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != file.Sha256.ToLowerInvariant())
                throw new InvalidDataException($"Archive {label} payload hash mismatch.");
            return bytes;
        }
        catch { CryptographicOperations.ZeroMemory(bytes); throw; }
    }
}
