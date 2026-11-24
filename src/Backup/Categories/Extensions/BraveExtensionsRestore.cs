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

/// <summary>One extension storage folder to replace in the destination profile.</summary>
/// <param name="ExtensionId">Chromium extension ID.</param>
/// <param name="Label">Manifest name, or the ID when the name is a localized placeholder.</param>
/// <param name="Area">"local" (<c>Local Extension Settings</c>) or "sync" (<c>Sync Extension Settings</c>, plain extension data, not Brave Sync).</param>
/// <param name="ParentDirectory">Full path of the folder that holds the extension's storage folder.</param>
/// <param name="Image">Owned folder image; the caller disposes it.</param>
public sealed record ExtensionStorageTarget(string ExtensionId, string Label, string Area, string ParentDirectory, RestoreFileImage Image);

/// <summary>Backed-up extension skipped by a restore, with the plain-language reason.</summary>
public sealed record ExtensionRestoreSkip(string ExtensionId, string Label, string Reason);

/// <summary>The planned storage replacements and the extensions that are skipped. Disposing clears the images.</summary>
public sealed class ExtensionRestorePlan(IReadOnlyList<ExtensionStorageTarget> targets, IReadOnlyList<ExtensionRestoreSkip> skipped) : IDisposable
{
    public IReadOnlyList<ExtensionStorageTarget> Targets { get; } = targets;
    public IReadOnlyList<ExtensionRestoreSkip> Skipped { get; } = skipped;
    public void Dispose() { foreach (var target in Targets) target.Image.Dispose(); }
}

/// <summary>
/// Restores the raw storage folders (<c>Local Extension Settings</c>, <c>Sync Extension Settings</c>) of extensions that are already installed in the
/// destination profile. It never copies package files and never edits <c>Preferences</c>: Chromium deletes package folders it has no registration for.
/// An area the backup holds as present replaces the destination's folder as a whole; absent or empty areas leave the destination alone.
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

    /// <summary>Reads the verified inventory and builds the plan for <paramref name="profileDirectory"/>. Throws when nothing can be restored.</summary>
    public static ExtensionRestorePlan ReadPlan(Stream archive, string? password, ArchiveManifest manifest, Guid sourceProfileId,
        string profileDirectory, CancellationToken token)
    {
        var inventoryBytes = BraveArchivePayload.Read(archive, password, manifest, sourceProfileId, CategoryId, 1, "extension-inventory", ArchiveLimits.MaxManifestBytes, "extensions", token);
        ExtensionSnapshotInventory inventory;
        try { inventory = JsonSerializer.Deserialize<ExtensionSnapshotInventory>(inventoryBytes, ArchiveManifest.JsonOptions) ?? throw new InvalidDataException("Invalid extension inventory."); }
        finally { CryptographicOperations.ZeroMemory(inventoryBytes); }

        using var opened = OpenZip(archive, password, token); var zip = opened.Archive;

        var targets = new List<ExtensionStorageTarget>(); var skipped = new List<ExtensionRestoreSkip>(); long total = 0;
        try
        {
            foreach (var item in inventory.Extensions)
            {
                var label = item.Versions.Select(v => v.Name).FirstOrDefault(n => !n.StartsWith("__MSG_", StringComparison.Ordinal)) ?? item.Id;
                var areas = new[] { ("local", item.LocalStorage), ("sync", item.SyncStorage) }.Where(a => a.Item2 == "present").Select(a => a.Item1).ToArray();
                if (areas.Length == 0) { skipped.Add(new(item.Id, label, "The backup has no extension data for it.")); continue; }
                if (!IsInstalled(profileDirectory, item.Id)) { skipped.Add(new(item.Id, label, "Not installed in the destination profile; install it first.")); continue; }
                foreach (var area in areas)
                {
                    var entries = new List<RestoreDirectoryPack.Entry>();
                    var prefix = area + "/";
                    foreach (var directory in item.Directories.Where(d => d.StartsWith(prefix, StringComparison.Ordinal)))
                    {
                        var relative = directory[prefix.Length..];
                        if (!item.Files.Any(f => f.Area == area && f.RelativePath.StartsWith(relative + "/", StringComparison.Ordinal)) &&
                            !item.Directories.Any(d => d.StartsWith(directory + "/", StringComparison.Ordinal))) entries.Add(new(relative, null));
                    }
                    foreach (var file in item.Files.Where(f => f.Area == area))
                    {
                        token.ThrowIfCancellationRequested();
                        if (file.Length > RestoreDirectoryPack.MaximumBytes || (total += file.Length) > TotalLimit)
                            throw new InvalidDataException("The extension data to restore exceeds the size limit.");
                        entries.Add(new(file.RelativePath, ReadVerified(zip, file)));
                    }
                    var pack = RestoreDirectoryPack.Pack(entries);
                    targets.Add(new(item.Id, label, area, Path.Combine(Path.GetFullPath(profileDirectory), AreaFolder(area)), new RestoreFileImage(true, pack)));
                }
            }
            if (targets.Count == 0)
                throw new InvalidDataException("None of the backed-up extensions with data is installed in the destination profile. Install the extensions first, then restore again.");
            return new(targets, skipped);
        }
        catch { foreach (var target in targets) target.Image.Dispose(); throw; }
    }

    /// <summary>An opened (and, when needed, decrypted) archive; disposing closes only what it opened.</summary>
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
