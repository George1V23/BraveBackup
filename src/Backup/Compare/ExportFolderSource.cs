using System.Text.Json;
using System.Text.Json.Nodes;
using BraveBackup.Core.Portable;
using BraveBackup.Platform.Files;

namespace BraveBackup.Backup.Compare;

/// <summary>
/// A folder of exports made by this app as a compare source: one profile holding the components it finds. Only <c>Bookmarks.json</c> (the app's portable
/// bookmarks export, <see cref="BackupModel"/>) is read, because the other export files (the HTML page, the extension list, the Tab Manager Plus import
/// file, the password CSV) do not hold what a comparison needs; it is converted in memory to the Chromium bookmarks layout and staged, so the bookmarks
/// window can compare it with an installed profile or a backup. Reading never changes the folder; a write-back is a separate, explicit step
/// (see <see cref="ExportWriteBack"/>).
/// </summary>
public sealed class ExportFolderSource : ICompareSource
{
    /// <summary>The file of the portable bookmarks export.</summary>
    public const string BookmarksFile = "Bookmarks.json";

    private static readonly Dictionary<string, string> RootKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Bookmarks bar"] = "bookmark_bar", ["Other bookmarks"] = "other", ["Mobile bookmarks"] = "synced"
    };

    private ExportFolderSource(string title, CompareNode root)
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

    /// <summary>Reads the folder. It is shown as an installation-level root holding one profile named after the folder, so it can be paired with an installed profile by hand.</summary>
    /// <exception cref="InvalidDataException">The folder holds no export this app can read, or a file is not valid.</exception>
    public static ExportFolderSource Open(string folder, CompareWorkspace workspace)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
        var components = new List<CompareNode>();
        var file = Path.Combine(folder, BookmarksFile);
        if (File.Exists(file))
        {
            try
            {
                var model = JsonSerializer.Deserialize<BackupModel>(File.ReadAllBytes(file), JsonOptions) ?? throw new InvalidDataException();
                var staged = workspace.StageBytes(ToChromiumJson(model), "Bookmarks");
                components.Add(new CompareNode(CompareNodeKind.Component, "bookmarks", "Bookmarks", FormatSize(staged.Length), staged.Sha256, "bookmarks", [])
                    { Staged = staged, WriteBack = new ExportTarget(Path.GetFullPath(folder), ExportWriteBack.HashOf(folder)!) });
            }
            catch (Exception error) when (error is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
                throw new InvalidDataException("The bookmarks export in this folder is not valid.");
            }
        }
        if (components.Count == 0) throw new InvalidDataException("This folder holds no export this app can read yet (Bookmarks.json).");
        var profile = new CompareNode(CompareNodeKind.Profile, name, name, "export", null, null, components);
        var root = new CompareNode(CompareNodeKind.Installation, "exports", "Exports", "folder", null, null, [profile]);
        return new ExportFolderSource(name, root);
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    // The portable export has no root keys, only names; the three main folders map to Chromium's roots.
    private static byte[] ToChromiumJson(BackupModel model)
    {
        JsonObject Node(BackupBookmark bookmark) => bookmark.Type == BackupBookmarkType.Folder
            ? new JsonObject { ["type"] = "folder", ["name"] = bookmark.Name, ["children"] = new JsonArray(bookmark.Children.Select(c => (JsonNode)Node(c)).ToArray()) }
            : new JsonObject { ["type"] = "url", ["name"] = bookmark.Name, ["url"] = bookmark.Url };
        var roots = new JsonObject();
        foreach (var root in model.Bookmarks)
            roots[RootKeys.GetValueOrDefault(root.Name, root.Name)] = new JsonObject { ["type"] = "folder", ["name"] = root.Name, ["children"] = new JsonArray(root.Children.Select(c => (JsonNode)Node(c)).ToArray()) };
        return System.Text.Encoding.UTF8.GetBytes(new JsonObject { ["version"] = 1, ["roots"] = roots }.ToJsonString());
    }

    private static string FormatSize(long bytes) => bytes < 1024 ? bytes + " B" : (bytes / 1024.0).ToString("0.#") + " KB";

    /// <inheritdoc />
    public void Dispose() { }
}
