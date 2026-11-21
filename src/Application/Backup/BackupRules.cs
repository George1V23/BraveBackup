namespace BraveBackup.Application.Backup;

/// <summary>Request-independent validation rules for creating a <c>.bravebackup</c> archive.</summary>
public static class BackupRules
{
    /// <summary>Category identifiers the archive writer can currently capture.</summary>
    public static IReadOnlyList<string> SupportedCategories { get; } =
        ["bookmarks", "settings", "extensions", "sessions", "tabmanagerplus", "passwords"];

    /// <summary>True for a category the archive writer supports.</summary>
    public static bool IsSupportedCategory(string id) => SupportedCategories.Contains(id);

    /// <summary>
    /// Returns a user-facing problem with the chosen destination file, or an empty string when it is acceptable:
    /// it must be a non-empty valid path with a <c>.bravebackup</c> extension that does not name an existing folder.
    /// </summary>
    public static string DestinationProblem(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "Choose a .bravebackup destination.";
        try
        {
            var full = Path.GetFullPath(path);
            if (!string.Equals(Path.GetExtension(full), ".bravebackup", StringComparison.OrdinalIgnoreCase))
                return "Choose a destination ending in .bravebackup.";
            return Directory.Exists(full) ? "Choose a filename, not a folder." : string.Empty;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
        {
            return "Enter a valid .bravebackup destination path.";
        }
    }
}
