using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BraveBackup.Backup.Categories.Bookmarks;

/// <summary>What to do with one comparison item. Defaults: add source-only items, keep the target on a difference.</summary>
public enum BookmarkResolution
{
    /// <summary>Do nothing for this item.</summary>
    Skip,
    /// <summary>Source-only: add it to the target at its source folder.</summary>
    Add,
    /// <summary>Differs: leave the target exactly as it is.</summary>
    KeepTarget,
    /// <summary>Differs: give the target's bookmark the source's title and move it to the source's folder.</summary>
    TakeSource,
    /// <summary>Differs: keep the target's bookmark and also add the source's one at its folder.</summary>
    KeepBoth
}

/// <summary>
/// One item to delete from a Bookmarks file after the user moved it elsewhere: the bookmark with <see cref="Url"/> and <see cref="Title"/> inside the folder
/// at <see cref="Folders"/> under <see cref="Root"/>, or, when <see cref="Url"/> is null, the folder named <see cref="Title"/> there with everything in it.
/// </summary>
public sealed record BookmarkRemoval(string Root, IReadOnlyList<string> Folders, string Title, string? Url);

/// <summary>One change to a Bookmarks file; steps are applied in the order the user made them.</summary>
public abstract record BookmarkStep
{
    /// <summary>Adds bookmarks at the root and folders each entry names; an entry without an address only creates that folder.</summary>
    public sealed record Add(IReadOnlyList<BookmarkEntry> Entries) : BookmarkStep;

    /// <summary>Deletes bookmarks and folders.</summary>
    public sealed record Remove(IReadOnlyList<BookmarkRemoval> Items) : BookmarkStep;

    /// <summary>Moves bookmarks and folders of the file into the folder at <see cref="Folders"/> under <see cref="Root"/> of the same file.</summary>
    public sealed record Move(IReadOnlyList<BookmarkRemoval> Items, string Root, IReadOnlyList<string> Folders) : BookmarkStep;
}

/// <summary>The merged Bookmarks file bytes and what changed; contains no bookmark contents.</summary>
public sealed record BookmarkMergeResult(byte[] Json, int Added, int Retitled, int Moved, int FoldersCreated);

/// <summary>
/// Additive merge into a target's own Bookmarks JSON. Nothing is ever removed from the target and unknown fields stay (the target tree is edited in place). New nodes get unique
/// ids above the current maximum, fresh GUIDs and the merge time. The <c>checksum</c> field is dropped because it no longer matches; Chromium recomputes it when it saves.
/// </summary>
public static class BraveBookmarksMerge
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static BookmarkResolution DefaultFor(BookmarkDifference kind) => kind switch
    {
        BookmarkDifference.OnlyInSource => BookmarkResolution.Add,
        BookmarkDifference.Differs => BookmarkResolution.KeepTarget,
        _ => BookmarkResolution.Skip
    };

    /// <param name="targetJson">The target's current Bookmarks file (a leading BOM is tolerated).</param>
    /// <param name="comparison">The comparison made from the same file contents.</param>
    /// <param name="choose">The resolution for an item; null or an invalid one for its kind falls back to <see cref="DefaultFor"/>.</param>
    public static BookmarkMergeResult Merge(ReadOnlySpan<byte> targetJson, BookmarkComparison comparison, Func<BookmarkComparisonItem, BookmarkResolution?>? choose, DateTimeOffset now)
    {
        if (targetJson.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) targetJson = targetJson[3..];
        var document = JsonNode.Parse(targetJson, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true }) as JsonObject
                       ?? throw new InvalidDataException("The target Bookmarks file is not an object.");
        var roots = document["roots"] as JsonObject ?? throw new InvalidDataException("The target Bookmarks file has no roots.");
        var nextId = MaxId(roots) + 1; var stamp = ((now.ToUnixTimeMilliseconds() * 1000L) + 11_644_473_600_000_000L).ToString(CultureInfo.InvariantCulture);
        int added = 0, retitled = 0, moved = 0, folders = 0; var used = new HashSet<JsonNode>(ReferenceEqualityComparer.Instance);

        JsonObject Folder(JsonObject root, IReadOnlyList<string> path) => Ensure(root, path, stamp, ref nextId, ref folders);
        JsonObject RootFor(string key) => roots[key] as JsonObject ?? roots["other"] as JsonObject ?? roots.Select(p => p.Value).OfType<JsonObject>().FirstOrDefault() ?? throw new InvalidDataException("The target has no bookmark roots.");
        void AddUrl(BookmarkEntry entry)
        {
            var folder = Folder(RootFor(entry.Root), entry.Folders);
            if (entry.Url.Length == 0) { added++; return; } // an empty folder
            ((JsonArray)(folder["children"] ??= new JsonArray())).Add(new JsonObject { ["date_added"] = stamp, ["guid"] = Guid.NewGuid().ToString(), ["id"] = (nextId++).ToString(CultureInfo.InvariantCulture), ["name"] = entry.Title, ["type"] = "url", ["url"] = entry.Url });
            added++;
        }
        (JsonObject Node, JsonArray Parent)? Find(BookmarkEntry entry)
        {
            var root = RootFor(entry.Root); var current = root;
            foreach (var name in entry.Folders)
                current = (current["children"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(c => (string?)c["type"] == "folder" && (string?)c["name"] == name)!;
            if (current?["children"] is not JsonArray list) return null;
            var node = list.OfType<JsonObject>().FirstOrDefault(c => (string?)c["type"] == "url" && (string?)c["url"] == entry.Url && (string?)c["name"] == entry.Title && !used.Contains(c));
            return node is null ? null : (node, list);
        }

        foreach (var item in comparison.Items)
        {
            var wanted = choose?.Invoke(item) ?? DefaultFor(item.Kind); var kind = item.Kind;
            if (kind == BookmarkDifference.OnlyInSource && wanted == BookmarkResolution.Add) AddUrl(item.Source!);
            else if (kind == BookmarkDifference.Differs)
            {
                if (wanted == BookmarkResolution.KeepBoth) AddUrl(item.Source!);
                else if (wanted == BookmarkResolution.TakeSource && Find(item.Target!) is { } found)
                {
                    used.Add(found.Node);
                    if ((string?)found.Node["name"] != item.Source!.Title) { found.Node["name"] = item.Source.Title; retitled++; }
                    if (item.Source.LocationKey != item.Target!.LocationKey)
                    {
                        found.Parent.Remove(found.Node);                                              // a move: the same node, new parent
                        ((JsonArray)(Folder(RootFor(item.Source.Root), item.Source.Folders)["children"] ??= new JsonArray())).Add(found.Node); moved++;
                    }
                }
            }
        }
        document.Remove("checksum");
        return new(Encoding.UTF8.GetBytes(document.ToJsonString(Options)), added, retitled, moved, folders);
    }

    /// <summary>
    /// Deletes the given bookmarks and folders (a user-approved move) from the Bookmarks JSON; everything else, including unknown fields, stays. Items that are not
    /// found are ignored. The <c>checksum</c> field is dropped like in <see cref="Merge"/>.
    /// </summary>
    /// <returns>The new file and how many items were deleted.</returns>
    public static (byte[] Json, int Removed) Remove(ReadOnlySpan<byte> json, IEnumerable<BookmarkRemoval> removals)
    {
        if (json.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) json = json[3..];
        var document = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true }) as JsonObject
                       ?? throw new InvalidDataException("The Bookmarks file is not an object.");
        var roots = document["roots"] as JsonObject ?? throw new InvalidDataException("The Bookmarks file has no roots.");
        var removed = 0;
        foreach (var item in removals)
        {
            if (Find(roots, item) is not { } found) continue;
            found.List.Remove(found.Node); removed++;
        }
        document.Remove("checksum");
        return (Encoding.UTF8.GetBytes(document.ToJsonString(Options)), removed);
    }

    /// <summary>
    /// Moves bookmarks and folders into another folder of the same file; the node itself moves, so its GUID, date and unknown fields stay. A folder that meets
    /// a folder of the same name is merged into it, and a bookmark with the same address and title as one already there is dropped. Items that are not found,
    /// and a folder whose destination lies inside itself, stay where they are.
    /// </summary>
    /// <returns>The new file and how many items moved.</returns>
    public static (byte[] Json, int Moved) Move(ReadOnlySpan<byte> json, IEnumerable<BookmarkRemoval> items, string root, IReadOnlyList<string> folders, DateTimeOffset now)
    {
        if (json.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) json = json[3..];
        var document = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true }) as JsonObject
                       ?? throw new InvalidDataException("The Bookmarks file is not an object.");
        var roots = document["roots"] as JsonObject ?? throw new InvalidDataException("The Bookmarks file has no roots.");
        var nextId = MaxId(roots) + 1; var created = 0; var moved = 0;
        var stamp = ((now.ToUnixTimeMilliseconds() * 1000L) + 11_644_473_600_000_000L).ToString(CultureInfo.InvariantCulture);
        foreach (var item in items)
        {
            if (Find(roots, item) is not { } found) continue;
            var destination = Ensure(roots[root] as JsonObject ?? throw new InvalidDataException("The file has no such bookmark root."), folders, stamp, ref nextId, ref created);
            var children = destination["children"] as JsonArray ?? (JsonArray)(destination["children"] = new JsonArray());
            if (ReferenceEquals(children, found.List)) continue;
            var inside = false;
            for (JsonNode? p = destination; p is not null; p = p.Parent) inside |= ReferenceEquals(p, found.Node);
            if (inside) continue;
            found.List.Remove(found.Node);
            Put(children, found.Node);
            moved++;
        }
        document.Remove("checksum");
        return (Encoding.UTF8.GetBytes(document.ToJsonString(Options)), moved);

        static void Put(JsonArray into, JsonObject node)
        {
            var same = into.OfType<JsonObject>().FirstOrDefault(c => (string?)c["type"] == (string?)node["type"] && (string?)c["name"] == (string?)node["name"]
                                                                  && (string?)c["url"] == (string?)node["url"]);
            if (same is null) { into.Add(node); return; }
            if ((string?)node["type"] != "folder" || node["children"] is not JsonArray list) return;
            var target = same["children"] as JsonArray ?? (JsonArray)(same["children"] = new JsonArray());
            foreach (var child in list.OfType<JsonObject>().ToList()) { list.Remove(child); Put(target, child); }
        }
    }

    // The folder at <path> below <root>, creating the folders that are missing.
    private static JsonObject Ensure(JsonObject root, IReadOnlyList<string> path, string stamp, ref long nextId, ref int created)
    {
        var current = root;
        foreach (var name in path)
        {
            var children = current["children"] as JsonArray ?? (JsonArray)(current["children"] = new JsonArray());
            var next = children.OfType<JsonObject>().FirstOrDefault(c => (string?)c["type"] == "folder" && (string?)c["name"] == name);
            if (next is null)
            {
                next = new JsonObject { ["children"] = new JsonArray(), ["date_added"] = stamp, ["date_modified"] = stamp, ["guid"] = Guid.NewGuid().ToString(), ["id"] = (nextId++).ToString(CultureInfo.InvariantCulture), ["name"] = name, ["type"] = "folder" };
                children.Add(next); created++;
            }
            current = next;
        }
        return current;
    }

    // The node a removal names and the list holding it.
    private static (JsonArray List, JsonObject Node)? Find(JsonObject roots, BookmarkRemoval item)
    {
        var current = roots[item.Root] as JsonObject;
        foreach (var name in item.Folders)
            current = (current?["children"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(c => (string?)c["type"] == "folder" && (string?)c["name"] == name);
        if (current?["children"] is not JsonArray list) return null;
        var node = list.OfType<JsonObject>().FirstOrDefault(c => item.Url is null
            ? (string?)c["type"] == "folder" && (string?)c["name"] == item.Title
            : (string?)c["type"] == "url" && (string?)c["url"] == item.Url && (string?)c["name"] == item.Title);
        return node is null ? null : (list, node);
    }

    private static long MaxId(JsonNode? node)
    {
        long max = 0;
        switch (node)
        {
            case JsonObject o:
                if (o["id"] is JsonValue v && long.TryParse((string?)v.GetValue<object>().ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var id)) max = id;
                foreach (var child in o) max = Math.Max(max, MaxId(child.Value)); break;
            case JsonArray a: foreach (var child in a) max = Math.Max(max, MaxId(child)); break;
        }
        return max;
    }
}
