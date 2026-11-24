using System.Text;
using System.Text.Json.Nodes;
using BraveBackup.Backup.Categories.Bookmarks;
using Xunit;

namespace BraveBackup.Backup.Tests;

public sealed class BookmarksMergeTests
{
    private static readonly DateTimeOffset Now = new(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);

    private const string Target = """
    {"checksum":"deadbeef","sync_metadata":"keep-me","version":1,"roots":{
     "bookmark_bar":{"id":"1","name":"Bookmarks bar","type":"folder","guid":"00000000-0000-4000-a000-000000000002","children":[
        {"id":"5","name":"Home","type":"url","url":"https://a.test/","guid":"11111111-1111-4111-8111-111111111111","date_added":"1"},
        {"id":"6","name":"Docs old","type":"url","url":"https://b.test/","guid":"22222222-2222-4222-8222-222222222222","date_added":"1"},
        {"id":"7","name":"Mine","type":"url","url":"https://only-target.test/","guid":"33333333-3333-4333-8333-333333333333","date_added":"1","meta_info":{"x":"y"}}]},
     "other":{"id":"2","name":"Other bookmarks","type":"folder","guid":"00000000-0000-4000-a000-000000000003","children":[]},
     "synced":{"id":"3","name":"Mobile bookmarks","type":"folder","guid":"00000000-0000-4000-a000-000000000004","children":[]}}}
    """;

    private static BraveBookmark Url(string name, string url) => new(BraveBookmarkType.Url, name, null, null, null, null, url, []);
    private static BraveBookmark Folder(string name, params BraveBookmark[] children) => new(BraveBookmarkType.Folder, name, null, null, null, null, null, children);
    private static BraveBookmarksFile Source() => new(1, [new BraveBookmarkRoot("bookmark_bar", "Bookmarks bar", null, null,
        [Url("Home", "https://a.test/"), Folder("Work", Url("Docs", "https://b.test/")), Folder("Reading", Folder("Later", Url("Article", "https://new.test/")))])]);

    private static (BookmarkComparison Comparison, byte[] Bytes) Setup() { var bytes = Encoding.UTF8.GetBytes(Target); return (BraveBookmarksCompare.Compare(Source(), BraveBookmarksParser.Parse(Target)), bytes); }

    private static IEnumerable<JsonObject> Nodes(JsonNode n) => n is JsonObject o ? new[] { o }.Concat(((o["children"] as JsonArray) ?? []).SelectMany(c => Nodes(c!))) : [];

    [Fact]
    public void DefaultsAddSourceOnlyItemsKeepTheTargetOnDifferencesAndNeverRemoveAnything()
    {
        var (comparison, bytes) = Setup();
        var result = BraveBookmarksMerge.Merge(bytes, comparison, null, Now);
        Assert.Equal((1, 0, 0, 2), (result.Added, result.Retitled, result.Moved, result.FoldersCreated));      // Reading and Later are new folders
        var json = JsonNode.Parse(result.Json)!;
        Assert.Null(json["checksum"]); Assert.Equal("keep-me", (string?)json["sync_metadata"]);                // unknown fields stay, the stale checksum goes
        var all = Nodes(json["roots"]!["bookmark_bar"]!).ToList();
        Assert.Contains(all, n => (string?)n["name"] == "Mine" && n["meta_info"]!["x"]!.ToString() == "y");   // target-only item untouched, with its metadata
        Assert.Contains(all, n => (string?)n["name"] == "Docs old");                                           // KeepTarget by default
        var article = all.Single(n => (string?)n["url"] == "https://new.test/");
        Assert.False(string.IsNullOrEmpty((string?)article["id"])); Assert.True(Guid.TryParse((string?)article["guid"], out _));
        var ids = Nodes(json["roots"]!["bookmark_bar"]!).Select(n => (string?)n["id"]).Concat(["2", "3"]).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());                                                        // unique
        Assert.All(ids.Where(i => i is not ("1" or "2" or "3" or "5" or "6" or "7")), i => Assert.True(long.Parse(i!) > 7));
        Assert.Equal(((Now.ToUnixTimeMilliseconds() * 1000) + 11_644_473_600_000_000L).ToString(), (string?)article["date_added"]);
    }

    [Fact]
    public void ChosenResolutionsRetitleMoveOrKeepBoth()
    {
        var (comparison, bytes) = Setup();
        BookmarkResolution? Take(BookmarkComparisonItem i) => i.Kind == BookmarkDifference.Differs ? BookmarkResolution.TakeSource : BookmarkResolution.Skip;
        var taken = JsonNode.Parse(BraveBookmarksMerge.Merge(bytes, comparison, Take, Now).Json)!;
        var work = Nodes(taken["roots"]!["bookmark_bar"]!).Single(n => (string?)n["name"] == "Work");
        Assert.Equal("Docs", (string?)work["children"]![0]!["name"]);                                           // retitled and moved into Work
        Assert.DoesNotContain(taken["roots"]!["bookmark_bar"]!["children"]!.AsArray(), n => (string?)n!["name"] == "Docs old");
        Assert.DoesNotContain(Nodes(taken["roots"]!["bookmark_bar"]!), n => (string?)n["url"] == "https://new.test/");   // Skip: source-only not added

        var both = JsonNode.Parse(BraveBookmarksMerge.Merge(bytes, comparison, i => i.Kind == BookmarkDifference.Differs ? BookmarkResolution.KeepBoth : null, Now).Json)!;
        Assert.Equal(2, Nodes(both["roots"]!["bookmark_bar"]!).Count(n => (string?)n["url"] == "https://b.test/"));
    }

    [Fact]
    public void MergingTwiceAddsNothingTheSecondTimeAndABomIsTolerated()
    {
        var (comparison, bytes) = Setup();
        var first = BraveBookmarksMerge.Merge([.. new byte[] { 0xEF, 0xBB, 0xBF }, .. bytes], comparison, null, Now);
        var again = BraveBookmarksMerge.Merge(first.Json, BraveBookmarksCompare.Compare(Source(), BraveBookmarksParser.Parse(Encoding.UTF8.GetString(first.Json))), null, Now);
        Assert.Equal(0, again.Added); Assert.Equal(0, again.FoldersCreated);
    }

    [Fact]
    public void InvalidTargetsAreRejected()
    {
        var (comparison, _) = Setup();
        Assert.ThrowsAny<Exception>(() => BraveBookmarksMerge.Merge("[]"u8, comparison, null, Now));
        Assert.Throws<InvalidDataException>(() => BraveBookmarksMerge.Merge("""{"version":1}"""u8, comparison, null, Now));
    }
}
