using BraveBackup.Backup.Categories.Settings;

namespace BraveBackup.Application.Restore;

/// <summary>How a restorable category is named and described to the user.</summary>
public static class RestoreCategories
{
    /// <summary>Category id of a Sync &amp; Merge bookmark write; it uses the restore flow but adds to the destination instead of replacing it.</summary>
    public const string MergeBookmarks = "bookmarks-merge";

    /// <summary>Category id of a Sync &amp; Merge settings copy; it uses the restore flow but writes only the chosen settings.</summary>
    public const string CopySettings = "settings-copy";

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
        CopySettings => "Settings (copy)",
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
        CopySettings => "Settings: sets only the chosen settings in the destination's Preferences to the values you picked (a setting the source does not have is removed). Every other preference is unchanged.",
        "extensions" => "Extensions: REPLACES the Local stored data of backed-up extensions whose registered package matches the backup, whole store at a time. Package files and Sync Extension Settings are not restored; other extensions are left alone.",
        "sessions" => "Sessions: REPLACES the destination's newest saved session file with the backed-up one; Brave reopens those windows and tabs the next time it starts.",
        "tabmanagerplus" => "Tab Manager Plus: REPLACES the saved windows stored by the extension in the destination profile.",
        "passwords" => "Passwords: REPLACES the destination's saved logins with the backed-up ones. The previous password store is kept only in the encrypted safety backup.",
        _ => Label(category)
    };
}
