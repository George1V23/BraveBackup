using System.Text.Json;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Restore;
using BraveBackup.Core.Archive;
using BraveBackup.Core.Portable;

namespace BraveBackup.Backup.Categories.Sessions;

/// <summary>Result of turning a backed-up session into a bookmarks file: what was written and what had to be left out.</summary>
public sealed record SessionBookmarks(BraveBookmarksFile File, int Windows, int Tabs, int SkippedScripts);

/// <summary>
/// Reads a profile's backed-up persisted session and turns it into a bookmarks tree (one folder per window, one subfolder per open tab group) that Brave's own
/// "Import bookmarks" reads. The session itself cannot be written back: Brave's session files are native, version-specific and rewritten by the browser.
/// </summary>
public static class BraveSessionsExport
{
    public const string CategoryId = "sessions";

    /// <summary>True when the profile's backup holds a portable session.</summary>
    public static bool HasPayload(ArchiveProfile profile) =>
        profile.Categories.Any(c => c.Id == CategoryId && c.Version == 1 && c.Files.Any(f => f.Role == "portable-session"));

    /// <summary>Reads, hash-checks and validates the portable session of <paramref name="sourceProfileId"/>.</summary>
    public static PortableSession ReadSession(Stream archive, string? password, ArchiveManifest manifest, Guid sourceProfileId, CancellationToken token)
    {
        var bytes = BraveArchivePayload.Read(archive, password, manifest, sourceProfileId, CategoryId, 1, "portable-session",
            PortableSessionFormat.MaxPortableBytes, "persisted session", token);
        try { using var document = JsonDocument.Parse(bytes); return PortableSessionFormat.Parse(document.RootElement); }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
    }

    /// <summary>
    /// Builds the bookmarks tree: root folder → "Window n" → tabs in visual order (pinned tabs keep their place), tab groups as subfolders named by the group title.
    /// <c>javascript:</c> URLs are left out (a bookmark would run as a script) and counted.
    /// </summary>
    public static SessionBookmarks ToBookmarks(PortableSession session, DateTimeOffset when)
    {
        var skipped = 0; var tabs = 0; var windows = new List<BraveBookmark>();
        var added = ((when.ToUnixTimeMilliseconds() * 1000) + 11644473600000000).ToString(System.Globalization.CultureInfo.InvariantCulture);
        BraveBookmark Folder(string name, List<BraveBookmark> children) => new(BraveBookmarkType.Folder, name, null, null, added, added, null, children);
        var number = 0;
        foreach (var window in session.Windows)
        {
            number++; var children = new List<BraveBookmark>(); var groups = new Dictionary<string, List<BraveBookmark>>(StringComparer.Ordinal);
            foreach (var tab in window.Tabs.OrderBy(t => t.VisualIndex))
            {
                if (tab.Url.TrimStart().StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)) { skipped++; continue; }
                tabs++;
                var node = new BraveBookmark(BraveBookmarkType.Url, tab.Title.Length == 0 ? tab.Url : tab.Title, null, null, added, null, tab.Url, []);
                if (tab.GroupId is { } id)
                {
                    if (!groups.TryGetValue(id, out var list)) { groups[id] = list = []; children.Add(Folder(window.Groups.FirstOrDefault(g => g.Id == id)?.Title is { Length: > 0 } title ? title : "Tab group", list)); }
                    list.Add(node);
                }
                else children.Add(node);
            }
            windows.Add(Folder($"Window {number}", children));
        }
        var root = new BraveBookmarkRoot("sessions", $"BraveBackup session {when:yyyy-MM-dd}", null, null, windows) { DateAdded = added, DateModified = added };
        return new(new BraveBookmarksFile(1, [root]), session.Windows.Length, tabs, skipped);
    }
}
