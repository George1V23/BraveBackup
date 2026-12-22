using System.Security.Cryptography;
using System.Text;
using BraveBackup.Backup.Categories.Bookmarks;

namespace BraveBackup.Backup.Compare;

/// <summary>
/// Turns a parsed Bookmarks file into a <see cref="CompareNode"/> tree so two bookmark files can be shown side by side like the folder compare:
/// the main folders (Bookmarks bar, Other bookmarks, Mobile bookmarks) are the first level, below them folders and bookmarks. Folders pair by name,
/// bookmarks by address; a bookmark whose title differs is a difference. Reads parsed data only.
/// </summary>
public static class BookmarkTree
{
    /// <summary>Builds the tree; the returned node is a hidden container whose children are the main folders.</summary>
    public static CompareNode Build(BraveBookmarksFile file, string name)
    {
        var roots = file.Roots.Select(root => Folder(root.Key, root.Name, root.Key, [], root.Children)).ToList();
        return new CompareNode(CompareNodeKind.Folder, "bookmarks", name, "", null, null, roots);
    }

    private static CompareNode Folder(string rootKey, string name, string key, string[] folders, IReadOnlyList<BraveBookmark> children)
    {
        var nodes = new List<CompareNode>();
        foreach (var child in children)
        {
            if (child.Type == BraveBookmarkType.Folder) nodes.Add(Folder(rootKey, child.Name, child.Name, [.. folders, child.Name], child.Children));
            else if (!string.IsNullOrEmpty(child.Url))
                nodes.Add(new CompareNode(CompareNodeKind.Bookmark, child.Url, string.IsNullOrWhiteSpace(child.Name) ? child.Url : child.Name, child.Url,
                    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(child.Name))), null, [])
                { Entry = new BookmarkEntry(rootKey, folders, child.Name, child.Url) });
        }
        return new CompareNode(CompareNodeKind.Folder, key, name, CountText(nodes.Count), null, null, nodes);
    }

    /// <summary>The summary of a folder holding <paramref name="count"/> items.</summary>
    public static string CountText(int count) => count == 0 ? "empty" : count + (count == 1 ? " item" : " items");
}
