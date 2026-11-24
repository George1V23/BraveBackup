using BraveBackup.Backup.Categories.Bookmarks;
using Xunit;

namespace BraveBackup.Backup.Tests;

public sealed class BookmarksCompareTests
{
    private static BraveBookmark Url(string name, string url) => new(BraveBookmarkType.Url, name, null, null, null, null, url, []);
    private static BraveBookmark Folder(string name, params BraveBookmark[] children) => new(BraveBookmarkType.Folder, name, null, null, null, null, null, children);
    private static BraveBookmarksFile File(params BraveBookmark[] bar) => new(1, [new BraveBookmarkRoot("bookmark_bar", "Bookmarks bar", null, null, bar)]);

    [Fact]
    public void ClassifiesSameDiffersAndOneSidedAndNeverChangesInput()
    {
        var source = File(Url("Home", "https://a.test/"), Folder("Work", Url("Docs", "https://b.test/"), Url("Wiki", "https://c.test/")), Url("New", "https://only-source.test/"));
        var target = File(Url("Home", "https://a.test/"), Folder("Work", Url("Docs renamed", "https://b.test/")), Url("Wiki", "https://c.test/"), Url("Old", "https://only-target.test/"));
        var result = BraveBookmarksCompare.Compare(source, target);

        Assert.Equal((1, 2, 1, 1), (result.Count(BookmarkDifference.Same), result.Count(BookmarkDifference.Differs), result.Count(BookmarkDifference.OnlyInSource), result.Count(BookmarkDifference.OnlyInTarget)));
        var title = result.Items.Single(i => i.Source?.Url == "https://b.test/");
        Assert.Equal(("Docs", "Docs renamed"), (title.Source!.Title, title.Target!.Title));
        var moved = result.Items.Single(i => i.Source?.Url == "https://c.test/");               // same title, different folder
        Assert.Equal(BookmarkDifference.Differs, moved.Kind);
        Assert.Equal("Bookmarks bar › Work", moved.Source!.Place(result.RootNames)); Assert.Equal("Bookmarks bar", moved.Target!.Place(result.RootNames));
    }

    [Fact]
    public void DuplicateAddressesAreMatchedOncePerOccurrence()
    {
        var source = File(Url("A", "https://x.test/"), Url("A", "https://x.test/"));
        var target = File(Url("A", "https://x.test/"));
        var result = BraveBookmarksCompare.Compare(source, target);
        Assert.Equal((1, 1), (result.Count(BookmarkDifference.Same), result.Count(BookmarkDifference.OnlyInSource)));
    }

    [Fact]
    public void IdenticalTreesAndEmptyTreesCompareCleanly()
    {
        var file = File(Folder("F", Url("T", "https://t.test/")));
        Assert.All(BraveBookmarksCompare.Compare(file, file).Items, i => Assert.Equal(BookmarkDifference.Same, i.Kind));
        Assert.Empty(BraveBookmarksCompare.Compare(File(), File()).Items);
    }
}
