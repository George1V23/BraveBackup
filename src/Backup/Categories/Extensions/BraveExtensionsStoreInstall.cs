using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Discovery;
using BraveBackup.Core.Archive;
using BraveBackup.Core.Archive.Formats;
using BraveBackup.Platform.Files;
using BraveBackup.Platform.Host;
using BraveBackup.Platform.Processes;

namespace BraveBackup.Backup.Categories.Extensions;

/// <summary>Outcome of preparing a Web Store install.</summary>
/// <param name="Prepared">Extensions whose install file was written (label and backed-up version).</param>
/// <param name="Skipped">Backed-up extensions not prepared, each with the reason (already installed, not from the Web Store).</param>
public sealed record StoreInstallResult(IReadOnlyList<(string Label, string BackedUpVersion)> Prepared, IReadOnlyList<ExtensionRestoreSkip> Skipped);

/// <summary>
/// Asks Brave to install backed-up Web Store extensions itself on its next start. It writes one small file per extension into the installation's
/// <c>External Extensions</c> folder (Chromium's documented external-extension mechanism) and edits no browser file. Brave then downloads the
/// <b>current</b> Store version (the backed-up version cannot be requested), verifies and registers it. The files are created
/// exclusively and never overwrite anything.
/// </summary>
/// <remarks>
/// The files must stay: verified on Brave 154, deleting one makes Brave <b>uninstall</b> the extension it installed from it (and delete its data) on the next start.
/// The drop-in applies to every profile of the installation that does not have the extension. Linux only (verified on Brave 154); Windows uses the registry and is not implemented.
/// </remarks>
public static partial class BraveExtensionsStoreInstall
{
    public const string StoreUpdateUrl = "https://clients2.google.com/service/update2/crx";
    private const string Content = "{\"external_update_url\":\"" + StoreUpdateUrl + "\"}";

    [GeneratedRegex("^[a-p]{32}$")] private static partial Regex IdPattern();

    public static bool IsSupportedHost => HostEnvironment.IsLinux;

    public static string DropInFolder(string userDataDirectory) => Path.Combine(Path.GetFullPath(userDataDirectory), "External Extensions");

    /// <summary>Prepares the install files for the backed-up Store extensions that are missing in <paramref name="profile"/>. Brave must be stopped.</summary>
    public static StoreInstallResult Prepare(string archivePath, string? password, Guid sourceProfileId, BraveAppInfo installation, BraveProfileInfo profile,
        Func<ProcessPresence>? observe = null, CancellationToken token = default)
    {
        if (!IsSupportedHost) throw new InvalidDataException("Installing extensions from the Web Store is not available on this platform yet.");
        if ((observe ?? (() => ProcessPresenceProbe.Observe(["brave"], token)))() != ProcessPresence.Stopped)
            throw new BackupOperationException("extensions-close-brave", "Close Brave before preparing the install.");
        var inspection = BraveArchiveInspection.Read(archivePath, password, token);
        var manifest = inspection.Manifest ?? throw new InvalidDataException("Unlock the archive first.");
        using var archive = SnapshotFileAccess.OpenRead(inspection.SourcePath);
        var inventoryBytes = Restore.BraveArchivePayload.Read(archive, password, manifest, sourceProfileId, BraveExtensionsRestore.CategoryId, 1,
            "extension-inventory", ArchiveLimits.MaxManifestBytes, "extensions", token);
        ExtensionSnapshotInventory inventory;
        try { inventory = JsonSerializer.Deserialize<ExtensionSnapshotInventory>(inventoryBytes, ArchiveManifest.JsonOptions) ?? throw new InvalidDataException("Invalid extension inventory."); }
        finally { CryptographicOperations.ZeroMemory(inventoryBytes); }

        var prepared = new List<(string, string)>(); var skipped = new List<ExtensionRestoreSkip>();
        var candidates = new List<(string Id, string Label, string Version)>();
        var source = archive;
            foreach (var item in inventory.Extensions)
            {
                var label = item.Versions.Select(v => v.Name).FirstOrDefault(n => !n.StartsWith("__MSG_", StringComparison.Ordinal)) ?? item.Id;
                if (item.Versions.Length == 0) { skipped.Add(new(item.Id, label, "The backup holds only its data, no package to identify it.")); continue; }
                if (BraveExtensionsRestore.IsInstalled(profile.ProfileDirectory, item.Id)) { skipped.Add(new(item.Id, label, "Already installed in the destination profile.")); continue; }
                if (!IdPattern().IsMatch(item.Id) || !IsStoreExtension(source, password, manifest, sourceProfileId, item, token)) { skipped.Add(new(item.Id, label, "Not from the Chrome Web Store (sideloaded or unpacked); install it manually.")); continue; }
                candidates.Add((item.Id, label, item.Versions.Select(v => v.Version).Max()!));
            }
        if (candidates.Count == 0) return new([], skipped);

        var folder = DropInFolder(installation.UserDataDirectory);
        if (SnapshotFileAccess.Kind(folder) is not (SnapshotNodeKind.Directory or SnapshotNodeKind.Missing)) throw new IOException("The External Extensions folder is not a plain directory.");
        Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach (var (id, label, version) in candidates)
        {
            var path = Path.Combine(folder, id + ".json");
            if (SnapshotFileAccess.Kind(path) != SnapshotNodeKind.Missing)
            { skipped.Add(new(id, label, File.Exists(path) && File.ReadAllText(path) == Content ? "Install already prepared." : "An install file for it already exists and was left alone.")); continue; }
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.None)) stream.Write(Encoding.UTF8.GetBytes(Content));
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            prepared.Add((label, version));
        }
        return new(prepared, skipped);
    }

    private static bool IsStoreExtension(Stream source, string? password, ArchiveManifest manifest, Guid sourceProfileId, ExtensionSnapshotItem item, CancellationToken token)
    {
        using var zip = BraveExtensionsRestore.OpenZip(source, password, token);
        foreach (var version in item.Versions)
        {
            var file = item.Files.FirstOrDefault(f => f.Area == "package" && f.RelativePath == version.Directory + "/manifest.json");
            if (file is null) continue;
            var bytes = BraveExtensionsRestore.ReadVerified(zip.Archive, file);
            try
            {
                using var document = JsonDocument.Parse(bytes);
                if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("update_url", out var url) &&
                    url.ValueKind == JsonValueKind.String && string.Equals(url.GetString(), StoreUpdateUrl, StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch (JsonException) { }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        return false;
    }
}
