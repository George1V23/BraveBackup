using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Categories.Sessions;
using BraveBackup.Core.Portable;
using Xunit;

namespace BraveBackup.Backup.Tests;

public sealed class SessionsBookmarksTests
{
    private static PortableSession Session(params SessionWindowData[] windows) => new(1, "last-persisted", DateTimeOffset.UnixEpoch, new("Sessions/Session_1", 3, 100, new string('a', 64)), false, null, windows);

    [Fact]
    public void WindowsBecomeFoldersTabsKeepVisualOrderAndScriptLinksAreDropped()
    {
        var window = new SessionWindowData(1, 0, 0,
            [new(2, 1, "https://b.test/", "B", false, null), new(1, 0, "https://a.test/", "", true, null), new(3, 2, "javascript:alert(1)", "x", false, null)], []);
        var result = BraveSessionsExport.ToBookmarks(Session(window), new DateTimeOffset(2030, 1, 2, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal((1, 2, 1), (result.Windows, result.Tabs, result.SkippedScripts));
        var folder = Assert.Single(Assert.Single(result.File.Roots).Children);
        Assert.Equal("Window 1", folder.Name);
        Assert.Equal(new[] { "https://a.test/", "https://b.test/" }, folder.Children.Select(c => c.Url).ToArray());
        Assert.Equal("https://a.test/", folder.Children[0].Name);                       // an empty title falls back to the URL
        var html = BraveBookmarksHtmlExporter.Export(result.File);
        Assert.DoesNotContain("javascript:", html);
    }

    [Fact]
    public void TabGroupsBecomeNamedSubfoldersAndUntitledOnesAreLabelled()
    {
        var window = new SessionWindowData(1, 0, 0,
            [new(1, 0, "https://a.test/", "A", false, "g1"), new(2, 1, "https://b.test/", "B", false, "g2"), new(3, 2, "https://c.test/", "C", false, "g1")],
            [new("g1", "Work", 1, false), new("g2", null, null, null)]);
        var folder = Assert.Single(Assert.Single(BraveSessionsExport.ToBookmarks(Session(window), DateTimeOffset.UnixEpoch).File.Roots).Children);
        Assert.Equal(new[] { "Work", "Tab group" }, folder.Children.Select(c => c.Name).ToArray());
        Assert.Equal(2, folder.Children[0].Children.Count);
    }
}
