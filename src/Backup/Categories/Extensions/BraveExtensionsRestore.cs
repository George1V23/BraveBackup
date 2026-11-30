using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using BraveBackup.Backup.Restore;
using BraveBackup.Core.Archive;
using BraveBackup.Core.Archive.Formats;
using BraveBackup.Core.Restore;
using BraveBackup.Platform.Files;
using BraveBackup.Platform.Host;

namespace BraveBackup.Backup.Categories.Extensions;

/// <summary>Backed-up extension skipped by a restore, with the plain-language reason.</summary>
public sealed record ExtensionRestoreSkip(string ExtensionId, string Label, string Reason);

/// <summary>
/// Shared helpers for the extension restore steps: the installed-package check, the archive reader and the verified file reader used by the Web Store
/// install step. Extension data itself is restored by the guarded Linux engine (<c>BraveExtensionLocalRestore</c>): Local stores of extensions whose
/// registered package matches the backup, replaced as a whole. Sync Extension Settings are not restored.
/// </summary>
public static class BraveExtensionsRestore
{
    public const string CategoryId = "extensions";
    public const long TotalLimit = 100L * 1024 * 1024;

    /// <summary>Linux only for now; Windows is not natively validated.</summary>
    public static bool IsSupportedHost => HostEnvironment.IsLinux;

    public static string AreaFolder(string area) => area == "local" ? "Local Extension Settings" : "Sync Extension Settings";

    /// <summary>True when the destination has a package folder with at least one version for the extension.</summary>
    public static bool IsInstalled(string profileDirectory, string extensionId)
    {
        var path = Path.Combine(profileDirectory, "Extensions", extensionId);
        return SnapshotFileAccess.Kind(path) == SnapshotNodeKind.Directory && Directory.EnumerateDirectories(path).Any();
    }

    internal sealed class OpenedZip(ZipArchive archive, Stream? decrypted) : IDisposable
    {
        public ZipArchive Archive { get; } = archive;
        public void Dispose() { Archive.Dispose(); decrypted?.Dispose(); }
    }

    internal static OpenedZip OpenZip(Stream archive, string? password, CancellationToken token)
    {
        archive.Position = 0;
        var decrypted = ArchiveEncryption.IsEncrypted(archive) ? ArchiveEncryption.OpenReader(archive, password ?? string.Empty, token) : null;
        var content = decrypted ?? archive; content.Position = 0;
        return new(new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true), decrypted);
    }

    internal static byte[] ReadVerified(ZipArchive zip, ExtensionSnapshotFile file)
    {
        var bytes = new byte[checked((int)file.Length)];
        try
        {
            using (var input = zip.GetEntry(file.ArchivePath)?.Open() ?? throw new InvalidDataException("Archive extension payload is missing."))
            {
                input.ReadExactly(bytes);
                if (input.ReadByte() != -1) throw new InvalidDataException("Archive extension payload length differs from its manifest.");
            }
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != file.Sha256.ToLowerInvariant()) throw new InvalidDataException("Archive extension payload hash mismatch.");
            return bytes;
        }
        catch { CryptographicOperations.ZeroMemory(bytes); throw; }
    }
}
