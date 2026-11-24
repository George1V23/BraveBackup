using System.Text.Json.Nodes;
using BraveBackup.Extensions.TabManagerPlus;
using Xunit;

namespace BraveBackup.Backup.Tests;

public sealed class SavedWindowsExportFormatTests
{
    private static SavedWindow Window(string id, params SavedTab[] tabs) => new(id, "Name " + id, "blue", 1700000000000, 1700000000000, null, null, false, false,
        new SavedWindowGeometry(null, "normal", null, null, null, 800, 600, null, null, null), tabs);

    [Fact]
    public void FileNameFollowsTheExtensionsOwnPattern() =>
        Assert.Equal("tab-manager-plus-sessions-2030-01-02-03-04-05.json", SavedWindowsExport.FileName(new DateTime(2030, 1, 2, 3, 4, 5)));

    [Fact]
    public void WindowsWithoutTabsAreLeftOutLikeTheExtensionsImporterDoes()
    {
        var data = new SavedWindowCollection("7.0.0", [Window("a", new SavedTab(0, "https://a.test/?x=1&y=2", "A", null, null, null)), Window("empty")]);
        var json = JsonNode.Parse(SavedWindowsExport.Build(data, out var exported, out var skipped))!;
        Assert.Equal((1, 1), (exported, skipped));
        var session = Assert.Single(json["sessions"]!.AsArray())!;
        Assert.Equal("a", (string?)session["id"]);
        Assert.Equal("https://a.test/?x=1&y=2", (string?)session["tabs"]![0]!["url"]);
        Assert.Null(session["tabs"]![0]!["pinned"]);
        Assert.Equal(800, (int?)session["windowsInfo"]!["width"]);
    }
}
