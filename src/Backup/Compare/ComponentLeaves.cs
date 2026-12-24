using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BraveBackup.Core.Archive.Formats;
using BraveBackup.Core.Portable;
using BraveBackup.Extensions.TabManagerPlus;

namespace BraveBackup.Backup.Compare;

/// <summary>
/// Turns what a component holds (settings, extensions, sessions, Tab Manager Plus windows, saved logins) into a small tree of comparable
/// <see cref="CompareNode"/>s, the same shape whether it was read from an installed profile or from a backup, so that two sources can be compared with
/// each other. Items pair by key; a folder (a window, a site) pairs by name. An item's digest covers what the user would call "the same":
/// settings by value, extensions by version, tabs by title and pinned state, logins by site and user name only (a saved password is never read into the tree).
/// </summary>
public static class ComponentLeaves
{
    /// <summary>The seven settings the app backs up, in display order.</summary>
    private static readonly string[] SettingKeys =
    [
        "homepage", "homepage_is_newtabpage", "browser.show_home_button", "session.restore_on_startup", "session.startup_urls",
        "bookmark_bar.show_on_all_tabs", "bookmark_bar.visibility_state"
    ];

    /// <summary>Gets the display name of a component category.</summary>
    public static string Label(string category) => category switch
    {
        "settings" => "Settings", "extensions" => "Extensions", "sessions" => "Sessions", "tabmanagerplus" => "Tab Manager Plus", "passwords" => "Passwords",
        "bookmarks" => "Bookmarks", _ => category
    };

    /// <summary>One setting per supported key; an absent key is listed as "not set" so both sides always show the same keys.</summary>
    public static CompareNode Settings(PortableSettings settings)
    {
        var items = SettingKeys.Select(key =>
        {
            var text = settings.Values.TryGetValue(key, out var value) ? Display(value) : "not set";
            return Item(key, key, text, text);
        }).ToList();
        return Root("settings", items);
    }

    // A list is written on one line without the whitespace of the file it came from, so the same list reads the same on both sides.
    private static string Display(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()! : JsonSerializer.Serialize(value);

    /// <summary>One item per installed extension (pairing by id), showing its name and highest version.</summary>
    public static CompareNode Extensions(IEnumerable<(string Id, string Name, string Version)> extensions)
    {
        var items = extensions.OrderBy(e => e.Id, StringComparer.Ordinal).Select(e => Item(e.Id, string.IsNullOrWhiteSpace(e.Name) ? e.Id : e.Name, e.Version, e.Version)).ToList();
        return Root("extensions", items);
    }

    /// <summary>The extensions of a backup's inventory; only the highest version of each is listed, as for an installed profile.</summary>
    public static CompareNode Extensions(IEnumerable<ExtensionSnapshotItem> inventory) =>
        Extensions(inventory.Where(e => e.Versions.Length > 0).Select(e =>
        {
            var best = e.Versions.OrderByDescending(v => System.Version.TryParse(v.Version, out var parsed) ? parsed : new Version(0, 0)).First();
            return (e.Id, best.Name, best.Version);
        }));

    /// <summary>The persisted windows of a session (paired by their position) with their tabs (paired by address).</summary>
    public static CompareNode Sessions(PortableSession session)
    {
        var windows = new List<CompareNode>();
        for (var i = 0; i < session.Windows.Length; i++)
        {
            var window = session.Windows[i];
            var groups = window.Groups.ToDictionary(g => g.Id);
            CompareNode Tab(SessionTabData t) =>
                Item(t.Url, string.IsNullOrWhiteSpace(t.Title) ? t.Url : t.Title, t.Url, t.Title + "\u0001" + t.Pinned) with { Category = t.Pinned ? PinnedTab : null };
            var children = new List<CompareNode>();
            foreach (var tab in window.Tabs.OrderBy(t => t.VisualIndex))
            {
                if (tab.GroupId is not null && groups.TryGetValue(tab.GroupId, out var group))
                {
                    // a tab group: its tabs are kept together at the place of its first tab; the colour is in the summary ("color 3")
                    var node = children.FirstOrDefault(c => c.Kind == CompareNodeKind.Folder && c.Key == "group:" + group.Id);
                    if (node is null) children.Add(new(CompareNodeKind.Folder, "group:" + group.Id, string.IsNullOrWhiteSpace(group.Title) ? "Group" : group.Title, "color " + (group.Color ?? 0), null, null, new List<CompareNode>()));
                    ((List<CompareNode>)(node ?? children[^1]).Children).Add(Tab(tab));
                }
                else children.Add(Tab(tab));
            }
            windows.Add(Group("window-" + (i + 1), "Window " + (i + 1), children));
        }
        return Root("sessions", windows);
    }

    /// <summary>The <see cref="CompareNode.Category"/> of a pinned tab in a session's items.</summary>
    public const string PinnedTab = "pinned";

    /// <summary>The windows saved by Tab Manager Plus (paired by name) with their tabs (paired by address).</summary>
    public static CompareNode SavedWindows(SavedWindowCollection windows)
    {
        var groups = new List<CompareNode>();
        foreach (var window in windows.Windows)
        {
            var name = string.IsNullOrWhiteSpace(window.Name) ? "Window" : window.Name;
            var tabs = window.Tabs.OrderBy(t => t.Index).Select(t => Item(t.Url, string.IsNullOrWhiteSpace(t.Title) ? t.Url : t.Title!, t.Url, (t.Title ?? "") + "\u0001" + t.Pinned)).ToList();
            groups.Add(Group(name, name, tabs));
        }
        return Root("tabmanagerplus", groups);
    }

    /// <summary>Saved logins grouped by site, one item per user name. Only the site and the user name are taken; no password or note value is ever passed in.</summary>
    public static CompareNode Passwords(IEnumerable<(string Site, string? UserName)> logins)
    {
        var sites = logins.GroupBy(l => l.Site, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, NaturalOrder.Instance).Select(g =>
        {
            var users = g.Select(l => string.IsNullOrEmpty(l.UserName) ? "(no user name)" : l.UserName!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Select(u => Item(u, u, "", "login")).ToList();
            return Group(g.Key, g.Key, users);
        }).ToList();
        return Root("passwords", sites);
    }

    /// <summary>The digest of a component: a hash over the keys and digests of all its items, in a fixed order.</summary>
    public static string Digest(CompareNode root)
    {
        var text = new StringBuilder();
        void Walk(CompareNode node, int depth)
        {
            foreach (var child in node.Children.OrderBy(c => c.Key, StringComparer.Ordinal))
            {
                text.Append(depth).Append('|').Append(child.Key).Append('|').Append(child.Digest).Append('\n');
                Walk(child, depth + 1);
            }
        }
        Walk(root, 0);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>A short description of the content for the Summary column, for example "3 windows, 17 tabs".</summary>
    public static string Describe(string category, CompareNode root)
    {
        static string Plural(int n, string one, string many) => n + " " + (n == 1 ? one : many);
        var items = root.Children.SelectMany(Flatten).Count(n => n.Kind == CompareNodeKind.Item);
        var groups = root.Children.Count(c => c.Kind == CompareNodeKind.Folder);
        return category switch
        {
            "settings" => Plural(items, "setting", "settings"),
            "extensions" => Plural(items, "extension", "extensions"),
            "sessions" or "tabmanagerplus" => Plural(groups, "window", "windows") + ", " + Plural(items, "tab", "tabs"),
            "passwords" => Plural(items, "login", "logins") + " on " + Plural(groups, "site", "sites"),
            _ => Plural(items, "item", "items")
        };
    }

    private static IEnumerable<CompareNode> Flatten(CompareNode node) => new[] { node }.Concat(node.Children.SelectMany(Flatten));

    private static CompareNode Item(string key, string name, string summary, string digestSource) =>
        new(CompareNodeKind.Item, key, name, summary, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(digestSource))), null, []);

    private static CompareNode Group(string key, string name, List<CompareNode> children) =>
        new(CompareNodeKind.Folder, key, name, children.Count + (children.Count == 1 ? " item" : " items"), null, null, children);

    private static CompareNode Root(string category, List<CompareNode> children) =>
        new(CompareNodeKind.Folder, category, Label(category), "", null, category, children);
}
