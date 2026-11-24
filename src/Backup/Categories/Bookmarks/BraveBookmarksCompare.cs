namespace BraveBackup.Backup.Categories.Bookmarks;

/// <summary>One bookmark with its place: the root it lives under, the folder names down to it, its title and address.</summary>
public sealed record BookmarkEntry(string Root, IReadOnlyList<string> Folders, string Title, string Url)
{
    /// <summary>Readable place, for example <c>Bookmarks bar › Work › Docs</c>.</summary>
    public string Place(IReadOnlyDictionary<string, string> rootNames) =>
        string.Join(" › ", new[] { rootNames.GetValueOrDefault(Root, Root) }.Concat(Folders));
    public string LocationKey => Root + "\u0001" + string.Join("\u0001", Folders);
}

public enum BookmarkDifference
{
    /// <summary>Same address, same folder and same title on both sides.</summary>
    Same,
    /// <summary>The address exists on both sides but the title or the folder differs.</summary>
    Differs,
    /// <summary>Only the source has it (a merge would add it to the target).</summary>
    OnlyInSource,
    /// <summary>Only the target has it (a merge never removes it).</summary>
    OnlyInTarget
}

/// <summary>One matched or unmatched bookmark; <see cref="Source"/> or <see cref="Target"/> is null for the one-sided kinds.</summary>
public sealed record BookmarkComparisonItem(BookmarkDifference Kind, BookmarkEntry? Source, BookmarkEntry? Target);

/// <summary>The typed, read-only result of comparing two bookmark trees.</summary>
public sealed record BookmarkComparison(IReadOnlyList<BookmarkComparisonItem> Items, IReadOnlyDictionary<string, string> RootNames)
{
    public int Count(BookmarkDifference kind) => Items.Count(i => i.Kind == kind);
}

/// <summary>
/// Compares two Brave bookmark trees by address. A bookmark is identified by its URL; occurrences are paired first by identical folder and title (Same),
/// then in order (Differs); leftovers are one-sided. The comparison reads parsed data only and never changes either side.
/// </summary>
public static class BraveBookmarksCompare
{
    public static BookmarkComparison Compare(BraveBookmarksFile source, BraveBookmarksFile target)
    {
        var names = source.Roots.Concat(target.Roots).GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First().Name);
        var order = source.Roots.Select(r => r.Key).Concat(target.Roots.Select(r => r.Key)).Distinct().ToList();
        var items = new List<BookmarkComparisonItem>();
        var s = Flatten(source).GroupBy(e => e.Url, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var t = Flatten(target).GroupBy(e => e.Url, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        foreach (var url in s.Keys.Concat(t.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var left = s.GetValueOrDefault(url) ?? []; var right = t.GetValueOrDefault(url) ?? [];
            foreach (var a in left.ToArray())
            {
                var match = right.FirstOrDefault(b => b.LocationKey == a.LocationKey && b.Title == a.Title);
                if (match is null) continue;
                items.Add(new(BookmarkDifference.Same, a, match)); left.Remove(a); right.Remove(match);
            }
            while (left.Count > 0 && right.Count > 0) { items.Add(new(BookmarkDifference.Differs, left[0], right[0])); left.RemoveAt(0); right.RemoveAt(0); }
            items.AddRange(left.Select(a => new BookmarkComparisonItem(BookmarkDifference.OnlyInSource, a, null)));
            items.AddRange(right.Select(b => new BookmarkComparisonItem(BookmarkDifference.OnlyInTarget, null, b)));
        }
        var rank = order.Select((key, index) => (key, index)).ToDictionary(x => x.key, x => x.index);
        var sorted = items.OrderBy(i => (i.Source ?? i.Target)!.Root is var r && rank.TryGetValue(r, out var n) ? n : int.MaxValue)
            .ThenBy(i => string.Join("/", (i.Source ?? i.Target)!.Folders), StringComparer.Ordinal).ThenBy(i => (i.Source ?? i.Target)!.Title, StringComparer.Ordinal).ToList();
        return new(sorted, names);
    }

    /// <summary>Every URL bookmark with its folder path; folders themselves are not compared (an empty folder carries no data to merge).</summary>
    public static IReadOnlyList<BookmarkEntry> Flatten(BraveBookmarksFile file)
    {
        var list = new List<BookmarkEntry>();
        foreach (var root in file.Roots) Walk(root.Key, [], root.Children);
        return list;

        void Walk(string rootKey, string[] folders, IReadOnlyList<BraveBookmark> children)
        {
            foreach (var child in children)
                if (child.Type == BraveBookmarkType.Folder) Walk(rootKey, [.. folders, child.Name], child.Children);
                else if (!string.IsNullOrEmpty(child.Url)) list.Add(new(rootKey, folders, child.Name, child.Url));
        }
    }
}
