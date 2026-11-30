using BraveBackup.Backup.Categories.Settings;

namespace BraveBackup.Application.Restore;

/// <summary>How a restorable category is named and described to the user.</summary>
public static class RestoreCategories
{
    /// <summary>Category id of a Sync &amp; Merge bookmark write; it uses the restore flow but adds to the destination instead of replacing it.</summary>
    public const string MergeBookmarks = "bookmarks-merge";

    /// <summary>Display name of a category identifier.</summary>
    public static string Label(string category) => category switch
    {
        "bookmarks" => "Bookmarks",
        "settings" => "Settings",
        "extensions" => "Extensions",
        "sessions" => "Sessions",
        "tabmanagerplus" => "Tab Manager Plus",
        "passwords" => "Passwords",
        MergeBookmarks => "Bookmarks (merge)",
        _ => category
    };

    /// <summary>The line the review and report use to say exactly what this category does to its destination.</summary>
    public static string ReviewLine(string category) => category switch
    {
        "bookmarks" => "Bookmarks: REPLACES the destination's current Bookmarks (created if the profile has none).",
        "settings" => BraveSettingsRestore.RestrictedPlatform
            ? "Settings: REPLACES the bookmark bar settings in the destination's Preferences. Brave protects the homepage and startup settings on this platform, so they are not changed."
            : "Settings: REPLACES the seven supported settings (homepage, startup and bookmark bar) in the destination's Preferences; settings the backup does not have are removed. Other preferences are unchanged.",
        MergeBookmarks => "Bookmarks: MERGES the chosen bookmarks into the destination's Bookmarks. Nothing already there is removed; new items are added and the conflicts you resolved are applied.",
        "extensions" => "Extensions: REPLACES the stored data (Local and Sync Extension Settings folders) of backed-up extensions that are already installed in the destination. Package files are not restored; extensions that are not installed are skipped.",
        "sessions" => "Sessions: REPLACES the destination's newest saved session file with the backed-up one; Brave reopens those windows and tabs the next time it starts.",
        "tabmanagerplus" => "Tab Manager Plus: REPLACES the saved windows stored by the extension in the destination profile.",
        "passwords" => "Passwords: REPLACES the destination's saved logins with the backed-up ones. The previous password store is kept only in the encrypted safety backup.",
        _ => Label(category)
    };
}
