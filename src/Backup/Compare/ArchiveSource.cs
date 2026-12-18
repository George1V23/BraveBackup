using System.Security.Cryptography;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Core.Archive;
using BraveBackup.Platform.Files;

namespace BraveBackup.Backup.Compare;

/// <summary>
/// A <c>.bravebackup</c> file (plain or encrypted) as a compare source: its installation(s), profiles and categories as the same tree an installed Brave gives.
/// The bookmarks of each profile are staged (a verified copy of the archived native file); Settings, Extensions, Sessions, Tab Manager Plus and Passwords are
/// read into comparable items (<see cref="ComponentLeaves"/>). The archive is never modified here (a write-back is a separate, explicit step, see
/// <see cref="ArchiveWriteBack"/>), and the password is used only to open it and is not kept.
/// </summary>
public sealed class ArchiveSource : ICompareSource
{
    private static readonly Dictionary<string, string> Names = new()
    {
        ["bookmarks"] = "Bookmarks", ["sessions"] = "Sessions", ["passwords"] = "Passwords",
        ["settings"] = "Settings", ["extensions"] = "Extensions", ["tabmanagerplus"] = "Tab Manager Plus"
    };

    private ArchiveSource(string title, CompareNode root)
    {
        Title = title;
        Root = root;
    }

    /// <inheritdoc />
    public string Title { get; }

    /// <inheritdoc />
    public bool CanWrite => true;

    /// <inheritdoc />
    public CompareNode Root { get; }

    /// <summary>Opens the archive and copies each profile's bookmarks into the working area; the other components are read into comparable items.</summary>
    /// <param name="password">The password of an encrypted archive; null for a plain one.</param>
    /// <exception cref="InvalidDataException">The file is not a valid backup, or it is encrypted and the password is missing or wrong (the message never contains data from the file).</exception>
    public static ArchiveSource Open(string path, string? password, CompareWorkspace workspace)
    {
        try
        {
            var inspection = BraveArchiveInspection.Read(path, password);
            if (inspection.Manifest is not { } manifest) throw new InvalidDataException("This backup is encrypted: enter its password.");
            using var reader = ArchiveReader.Open(inspection.SourcePath, password);
            var installations = manifest.Installations.Select(i => Installation(reader, i, workspace, inspection.SourcePath)).ToList();
            var name = Path.GetFileName(inspection.SourcePath);
            // One installation: it is the root (so it pairs with an installed Brave); several: one root holding all their profiles.
            var root = installations.Count == 1 ? installations[0]
                : new CompareNode(CompareNodeKind.Installation, "backup", name, installations.Count + " installations", null, null, installations.SelectMany(i => i.Children).ToList());
            return new ArchiveSource(name, root);
        }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw error is InvalidDataException { Message: "This backup is encrypted: enter its password." } ? error
                : new InvalidDataException("The backup could not be opened. Check the file and, for an encrypted backup, the password.");
        }
    }

    private static CompareNode Installation(ArchiveReader reader, ArchiveInstallation installation, CompareWorkspace workspace, string path)
    {
        var profiles = installation.Profiles.Select(profile => Profile(reader, profile, workspace, path)).ToList();
        var name = "Brave " + installation.Channel + (installation.Product.Contains("Origin", StringComparison.OrdinalIgnoreCase) ? " (Origin)" : "");
        return new CompareNode(CompareNodeKind.Installation, installation.Product + "/" + installation.Channel, name, installation.BrowserVersion, null, null, profiles);
    }

    private static CompareNode Profile(ArchiveReader reader, ArchiveProfile profile, CompareWorkspace workspace, string path)
    {
        var components = new List<CompareNode>();
        foreach (var category in profile.Categories)
        {
            var name = Names.GetValueOrDefault(category.Id, category.Id);
            var node = new CompareNode(CompareNodeKind.Component, category.Id, name, "in backup", null, category.Id, []);
            if (category.Id == "bookmarks")
            {
                byte[]? bytes = null;
                try
                {
                    bytes = reader.Read(category, "native-source", BraveBookmarksRestore.MaximumBytes);
                    BraveBookmarksRestore.CheckSupported(bytes);
                    var staged = workspace.StageBytes(bytes, "Bookmarks");
                    node = node with { Summary = FormatSize(staged.Length), Digest = staged.Sha256, Staged = staged };
                }
                finally { if (bytes is not null) CryptographicOperations.ZeroMemory(bytes); }
            }
            else
            {
                var read = ArchiveComponents.Read(reader, category, workspace);
                node = node with { Summary = read.Summary, Leaves = read.Leaves, Staged = read.Staged, Digest = read.Leaves is null ? null : ComponentLeaves.Digest(read.Leaves) };
            }
            if (category.Id is "bookmarks" or "settings") node = node with { WriteBack = new ArchiveTarget(path, profile.Id, category.Id, ArchiveWriteBack.DigestOf(category), reader.Encrypted) }; // the only categories a compare window can write back
            components.Add(node);
        }
        return new CompareNode(CompareNodeKind.Profile, profile.DisplayName, profile.DisplayName, profile.DirectoryName, null, null, components);
    }

    private static string FormatSize(long bytes) => bytes < 1024 ? bytes + " B" : bytes < 1024 * 1024 ? (bytes / 1024.0).ToString("0.#") + " KB" : (bytes / 1048576.0).ToString("0.#") + " MB";

    /// <inheritdoc />
    public void Dispose() { }
}
