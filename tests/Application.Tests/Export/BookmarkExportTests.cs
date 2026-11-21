using BraveBackup.Application.Export;
using BraveBackup.Backup.Discovery;
using Xunit;

namespace BraveBackup.Application.Tests.Export;

/// <summary>Standalone bookmark export: it writes the chosen format outside browser data and never modifies the profile.</summary>
public sealed class BookmarkExportTests : IDisposable
{
    private const string Bookmarks = """
        {"roots":{"bookmark_bar":{"children":[{"date_added":"13300000000000000","guid":"11111111-1111-4111-8111-111111111111","id":"5","name":"Synthetic site","type":"url","url":"https://example.invalid/"}],"date_added":"13300000000000000","date_modified":"0","guid":"00000000-4000-4000-a000-000000000002","id":"1","name":"Bookmarks bar","type":"folder"}},"version":1}
        """;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "BookmarkExport_" + Guid.NewGuid().ToString("N"));
    private readonly BraveProfileInfo _profile;
    private readonly string _dataDirectory;

    public BookmarkExportTests()
    {
        _dataDirectory = Path.Combine(_root, "browser");
        var directory = Path.Combine(_dataDirectory, "Default");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "Bookmarks"), Bookmarks);
        Directory.CreateDirectory(Path.Combine(_root, "out"));
        _profile = new BraveProfileInfo("Synthetic", directory, Path.Combine(directory, "Bookmarks"));
    }

    public void Dispose() => Directory.Delete(_root, true);

    private string Out(string name) => Path.Combine(_root, "out", name);

    [Fact]
    public async Task Html_WritesTheBrowserFormatAndLeavesTheProfileUntouched()
    {
        var before = File.ReadAllBytes(_profile.BookmarksPath);
        await BookmarkExport.ExportAsync(_profile, Out("bookmarks.html"), BookmarkExportFormat.BrowserHtml, [_dataDirectory]);
        var html = File.ReadAllText(Out("bookmarks.html"));
        Assert.Contains("<!DOCTYPE NETSCAPE-Bookmark-file-1>", html);
        Assert.Contains("https://example.invalid/", html);
        Assert.Equal(before, File.ReadAllBytes(_profile.BookmarksPath));
    }

    [Fact]
    public async Task Json_WritesBraveBackupSchemaOne()
    {
        await BookmarkExport.ExportAsync(_profile, Out("bookmarks.json"), BookmarkExportFormat.Json, [_dataDirectory]);
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Out("bookmarks.json")));
        Assert.Equal(1, document.RootElement.GetProperty("SchemaVersion").GetInt32());
        Assert.Contains("https://example.invalid/", File.ReadAllText(Out("bookmarks.json")));
    }

    [Theory]
    [InlineData(BookmarkExportFormat.BrowserHtml)]
    [InlineData(BookmarkExportFormat.Json)]
    public async Task ADestinationInsideTheProfileOrBrowserData_IsRefusedAndNothingIsWritten(BookmarkExportFormat format)
    {
        var inProfile = Path.Combine(_profile.ProfileDirectory, "export.out");
        await Assert.ThrowsAnyAsync<Exception>(() => BookmarkExport.ExportAsync(_profile, inProfile, format, [_dataDirectory]));
        Assert.False(File.Exists(inProfile));
        var inData = Path.Combine(_dataDirectory, "export.out");
        await Assert.ThrowsAnyAsync<Exception>(() => BookmarkExport.ExportAsync(_profile, inData, format, [_dataDirectory]));
        Assert.False(File.Exists(inData));
    }

    [Fact]
    public async Task MalformedBookmarks_FailWithoutCreatingTheDestination()
    {
        File.WriteAllText(_profile.BookmarksPath, "not json");
        await Assert.ThrowsAnyAsync<Exception>(() => BookmarkExport.ExportAsync(_profile, Out("bad.html"), BookmarkExportFormat.BrowserHtml, [_dataDirectory]));
        Assert.False(File.Exists(Out("bad.html")));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(Out("x"))!, "*.tmp"));
    }
}
