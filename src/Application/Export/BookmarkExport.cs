using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Discovery;
using BraveBackup.Backup.Export;

namespace BraveBackup.Application.Export;

/// <summary>Identifies the user-selected bookmark export format independently of the backup archive.</summary>
public enum BookmarkExportFormat
{
    /// <summary>Netscape bookmark HTML, as used by Brave's manual bookmark export.</summary>
    BrowserHtml,

    /// <summary>The existing BraveBackup schema-version-1 bookmark JSON.</summary>
    Json
}

/// <summary>Exports one profile's bookmarks to a standalone file. It reads the profile and never modifies it.</summary>
public static class BookmarkExport
{
    /// <summary>
    /// Validates <paramref name="destination"/> against the protected browser data directories, parses the profile's Bookmarks file and
    /// writes it in <paramref name="format"/>. Failures (protected or unsafe destination, unreadable or malformed bookmarks, I/O) propagate
    /// to the caller, which reports them.
    /// </summary>
    /// <param name="profile">The source profile; its Bookmarks file is read.</param>
    /// <param name="destination">Full output path; must be outside every protected directory and profile.</param>
    /// <param name="format">Browser HTML or BraveBackup JSON (schema version 1).</param>
    /// <param name="protectedDirectories">Additional directories the output must stay out of; the profile's own directory is always protected.</param>
    public static async Task ExportAsync(BraveProfileInfo profile, string destination, BookmarkExportFormat format,
        IEnumerable<string> protectedDirectories)
    {
        ExportDestinationGuard.Validate(destination, new[] { profile.ProfileDirectory }.Concat(protectedDirectories).ToList());
        var bookmarksJson = await File.ReadAllTextAsync(profile.BookmarksPath);
        var bookmarks = BraveBookmarksParser.Parse(bookmarksJson);
        if (format == BookmarkExportFormat.BrowserHtml)
            await BraveBookmarksHtmlExporter.ExportToFileAsync(bookmarks, destination);
        else
            await BraveBookmarksExporter.ExportToFileAsync(BraveBookmarksExporter.Export(bookmarks), destination);
    }
}
