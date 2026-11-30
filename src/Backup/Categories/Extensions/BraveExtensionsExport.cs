using BraveBackup.Backup.Archive;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using BraveBackup.Backup.Export;
using BraveBackup.Platform.Files;

namespace BraveBackup.Backup.Categories.Extensions;

/// <summary>One installed extension found under a profile's <c>Extensions</c> folder (its highest version folder).</summary>
public sealed record InstalledExtension(string Id, string Name, string Version, string Directory, bool FromWebStore);

/// <summary>What an extensions export wrote.</summary>
public sealed record ExtensionsExportResult(string Path, int Extensions, int SkippedUnreadable, long Bytes);

/// <summary>
/// Read-only exports of the extensions installed in one profile: a plain list (name, version, Web Store link) and an "unpacked" ZIP with each extension's package
/// folder that Brave can load through <i>Load unpacked</i>. Nothing in the profile is written; output goes to a new file outside browser data.
/// </summary>
/// <remarks>Loading unpacked gives the extension a new ID and no stored data; the list is the way back to the same Store extension.</remarks>
public static class BraveExtensionsExport
{
    public const long ZipLimit = 512L * 1024 * 1024;
    public const string StoreUpdateUrl = BraveExtensionsStoreInstall.StoreUpdateUrl;

    /// <summary>Lists the installed extensions of a profile; unreadable or invalid entries are skipped and counted.</summary>
    public static IReadOnlyList<InstalledExtension> Read(string profileDirectory, out int skipped)
    {
        skipped = 0; var list = new List<InstalledExtension>();
        var root = Path.Combine(Path.GetFullPath(profileDirectory), "Extensions");
        if (SnapshotFileAccess.Kind(root) != SnapshotNodeKind.Directory) return list;
        foreach (var idDirectory in Directory.EnumerateDirectories(root).OrderBy(Path.GetFileName, StringComparer.Ordinal))
        {
            var id = Path.GetFileName(idDirectory);
            if (!BraveExtensionBackup.ValidId(id)) continue;                                   // Chromium's "Temp" and other non-extension folders
            try
            {
                var version = Directory.EnumerateDirectories(idDirectory).Where(d => SnapshotFileAccess.Kind(d) == SnapshotNodeKind.Directory)
                    .OrderByDescending(d => VersionKey(Path.GetFileName(d)), Comparer<Version>.Default).ThenByDescending(Path.GetFileName, StringComparer.Ordinal).FirstOrDefault();
                if (version is null) { skipped++; continue; }
                var manifest = Path.Combine(version, "manifest.json");
                if (SnapshotFileAccess.Kind(manifest) != SnapshotNodeKind.RegularFile || new FileInfo(manifest).Length > 1024 * 1024) { skipped++; continue; }
                using var document = JsonDocument.Parse(File.ReadAllBytes(manifest), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                var rootElement = document.RootElement;
                var name = Text(rootElement, "name") ?? id; var number = Text(rootElement, "version") ?? Path.GetFileName(version);
                var store = string.Equals(Text(rootElement, "update_url"), StoreUpdateUrl, StringComparison.OrdinalIgnoreCase);
                list.Add(new(id, ResolveName(name, rootElement, version), number, version, store));
            }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { skipped++; }
        }
        return list;
    }

    /// <summary>Writes the plain-text list: one line per extension with a Web Store link when it came from there.</summary>
    public static ExtensionsExportResult WriteList(IReadOnlyList<InstalledExtension> extensions, int skipped, string profileDirectory, string destination,
        IEnumerable<string>? protectedDirectories = null)
    {
        var full = Destination(profileDirectory, destination, protectedDirectories);
        var text = new StringBuilder("Extensions installed in the Brave profile (name · version · where to get it)\n\n");
        foreach (var extension in extensions)
            text.Append(extension.Name).Append(" · ").Append(extension.Version).Append(" · ")
                .AppendLine(extension.FromWebStore ? "https://chromewebstore.google.com/detail/" + extension.Id : "not from the Chrome Web Store (id " + extension.Id + ")");
        var bytes = new UTF8Encoding(false).GetBytes(text.ToString());
        using (var output = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None)) output.Write(bytes);
        return new(full, extensions.Count, skipped, bytes.Length);
    }

    /// <summary>
    /// Writes the unpacked ZIP: <c>&lt;name&gt;_&lt;id&gt;/…</c> per extension with its package files. The reserved <c>_metadata</c> folder is left out, links and special files
    /// are refused, and the total is capped. A partly written ZIP is deleted on failure.
    /// </summary>
    public static ExtensionsExportResult WriteUnpackedZip(IReadOnlyList<InstalledExtension> extensions, int skipped, string profileDirectory, string destination,
        IEnumerable<string>? protectedDirectories = null, CancellationToken token = default)
    {
        var full = Destination(profileDirectory, destination, protectedDirectories);
        long total = 0; var created = false;
        try
        {
            using (var stream = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
                foreach (var extension in extensions)
                {
                    var prefix = SafeName(extension.Name) + "_" + extension.Id + "/";
                    foreach (var file in Files(extension.Directory, token))
                    {
                        var relative = Path.GetRelativePath(extension.Directory, file).Replace(Path.DirectorySeparatorChar, '/');
                        total += new FileInfo(file).Length;
                        if (total > ZipLimit) throw new InvalidDataException("The extensions exceed the 512 MiB export limit.");
                        var entry = zip.CreateEntry(prefix + relative, CompressionLevel.Optimal);
                        using var input = SnapshotFileAccess.OpenRead(file); using var output = entry.Open(); input.CopyTo(output);
                    }
                }
            }
            return new(full, extensions.Count, skipped, new FileInfo(full).Length);
        }
        catch { if (created) File.Delete(full); throw; }
    }

    private static IEnumerable<string> Files(string directory, CancellationToken token)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory).OrderBy(e => e, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            switch (SnapshotFileAccess.Kind(entry))
            {
                case SnapshotNodeKind.RegularFile: yield return entry; break;
                case SnapshotNodeKind.Directory:
                    if (Path.GetFileName(entry) == "_metadata") break;
                    foreach (var nested in Files(entry, token)) yield return nested;
                    break;
                default: throw new IOException("An extension folder contains a link or special file and cannot be exported safely.");
            }
        }
    }

    private static string Destination(string profileDirectory, string destination, IEnumerable<string>? protectedDirectories)
    {
        var full = ExportDestinationGuard.Validate(destination, new[] { profileDirectory }.Concat(protectedDirectories ?? []).ToList());
        if (File.Exists(full)) throw new BackupOperationException("export-destination-exists", "The destination file already exists.");
        return full;
    }

    private static string? Text(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static Version VersionKey(string? folder)
    {
        var number = folder?.Split('_')[0];
        return Version.TryParse(number, out var version) ? version : new Version(0, 0);
    }

    /// <summary>Resolves a <c>__MSG_key__</c> name from the default locale's messages file; falls back to the raw text.</summary>
    private static string ResolveName(string name, JsonElement manifest, string versionDirectory)
    {
        if (!name.StartsWith("__MSG_", StringComparison.Ordinal) || !name.EndsWith("__", StringComparison.Ordinal)) return name;
        var key = name[6..^2]; var locale = Text(manifest, "default_locale");
        if (locale is null || locale.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))) return name;
        try
        {
            var path = Path.Combine(versionDirectory, "_locales", locale, "messages.json");
            if (SnapshotFileAccess.Kind(path) != SnapshotNodeKind.RegularFile || new FileInfo(path).Length > 4 * 1024 * 1024) return name;
            using var document = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            foreach (var property in document.RootElement.EnumerateObject())
                if (string.Equals(property.Name, key, StringComparison.OrdinalIgnoreCase) && Text(property.Value, "message") is { Length: > 0 } message) return message;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { }
        return name;
    }

    private static string SafeName(string name)
    {
        var clean = new string(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' ? c : '_').ToArray()).Trim('_', '.');
        return clean.Length == 0 ? "extension" : clean[..Math.Min(clean.Length, 40)];
    }
}
