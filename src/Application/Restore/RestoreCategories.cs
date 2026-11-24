using BraveBackup.Backup.Categories.Settings;

namespace BraveBackup.Application.Restore;

/// <summary>How a restorable category is named and described to the user.</summary>
public static class RestoreCategories
{
    /// <summary>Display name of a category identifier.</summary>
    public static string Label(string category) => category switch
    {
        "bookmarks" => "Bookmarks",
        "settings" => "Settings",
        "extensions" => "Extensions",
        _ => category
    };

    /// <summary>The line the review and report use to say exactly what this category does to its destination.</summary>
    public static string ReviewLine(string category) => category switch
    {
        "bookmarks" => "Bookmarks: REPLACES the destination's current Bookmarks (created if the profile has none).",
        "settings" => BraveSettingsRestore.RestrictedPlatform
            ? "Settings: REPLACES the bookmark bar settings in the destination's Preferences. Brave protects the homepage and startup settings on this platform, so they are not changed."
            : "Settings: REPLACES the seven supported settings (homepage, startup and bookmark bar) in the destination's Preferences; settings the backup does not have are removed. Other preferences are unchanged.",
        "extensions" => "Extensions: REPLACES the stored data (Local and Sync Extension Settings folders) of backed-up extensions that are already installed in the destination. Package files are not restored; extensions that are not installed are skipped.",
        _ => Label(category)
    };
}
