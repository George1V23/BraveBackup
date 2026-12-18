using System.IO.Compression;
using System.Security.Cryptography;
using BraveBackup.Core.Archive;
using BraveBackup.Platform.Files;

namespace BraveBackup.Backup.Compare;

/// <summary>
/// An opened backup archive for reading several payloads: it is authenticated and decrypted once (an encrypted archive costs a key derivation and a pass over
/// the file each time it is opened), then each payload is read by the descriptor of the manifest and checked against its length and SHA-256. Read-only.
/// </summary>
internal sealed class ArchiveReader : IDisposable
{
    private readonly Stream _file;
    private readonly Stream? _decrypted;
    private readonly ZipArchive _zip;

    private ArchiveReader(Stream file, Stream? decrypted, ZipArchive zip) { _file = file; _decrypted = decrypted; _zip = zip; }

    /// <summary>Opens the archive; <paramref name="password"/> is needed for an encrypted one and is not kept.</summary>
    public static ArchiveReader Open(string path, string? password)
    {
        var file = SnapshotFileAccess.OpenRead(path);
        Stream? decrypted = null;
        try
        {
            file.Position = 0;
            if (ArchiveEncryption.IsEncrypted(file)) decrypted = ArchiveEncryption.OpenReader(file, password ?? string.Empty);
            var content = decrypted ?? file;
            content.Position = 0;
            return new ArchiveReader(file, decrypted, new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true));
        }
        catch { decrypted?.Dispose(); file.Dispose(); throw; }
    }

    /// <summary>Gets whether the archive is encrypted.</summary>
    public bool Encrypted => _decrypted is not null;

    /// <summary>Reads one payload of a category; the caller clears the returned bytes when they are sensitive.</summary>
    /// <exception cref="InvalidDataException">The category has no such payload, it is larger than <paramref name="maximumBytes"/>, or it does not match the manifest.</exception>
    public byte[] Read(ArchiveCategory category, string role, long maximumBytes)
    {
        var file = category.Files.FirstOrDefault(f => f.Role == role) ?? throw new InvalidDataException("The backup has no such data.");
        if (file.Length > maximumBytes) throw new InvalidDataException("The backup data is too large to compare.");
        var bytes = new byte[checked((int)file.Length)];
        try
        {
            using (var input = _zip.GetEntry(file.Path)?.Open() ?? throw new InvalidDataException("The backup data is missing."))
            {
                input.ReadExactly(bytes);
                if (input.ReadByte() != -1) throw new InvalidDataException("The backup data differs from its manifest.");
            }
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != file.Sha256.ToLowerInvariant()) throw new InvalidDataException("The backup data differs from its manifest.");
            return bytes;
        }
        catch { CryptographicOperations.ZeroMemory(bytes); throw; }
    }

    /// <inheritdoc />
    public void Dispose() { _zip.Dispose(); _decrypted?.Dispose(); _file.Dispose(); }
}
