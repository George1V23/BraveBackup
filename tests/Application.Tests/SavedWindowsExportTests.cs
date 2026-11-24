using System.Text.Json.Nodes;
using BraveBackup.Application.Export;
using Xunit;

namespace BraveBackup.Application.Tests;

public sealed class SavedWindowsExportTests : IDisposable
{
    private static readonly Guid Profile = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static string Fixture => Path.Combine(AppContext.BaseDirectory, "Fixtures", "TabManagerPlus", "Archive.v5.tabmanagerplus.bravebackup");
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SavedWindowsExport_" + Guid.NewGuid().ToString("N"));

    public SavedWindowsExportTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void WritesTheExtensionsOwnSessionsFileFromTheBackup()
    {
        var path = Path.Combine(_root, "sessions.json");
        var result = SavedWindowsExportOperation.Export(Fixture, null, Profile, path);
        Assert.Equal((1, 1, 0), (result.Windows, result.Tabs, result.SkippedWithoutTabs));

        var file = JsonNode.Parse(File.ReadAllBytes(path))!;
        Assert.Equal("tab-manager-plus-export", (string?)file["format"]); Assert.Equal(1, (int?)file["version"]); Assert.Equal("sessions", (string?)file["kind"]);
        var window = Assert.Single(file["sessions"]!.AsArray())!;
        Assert.Equal("fixture-window", (string?)window["id"]); Assert.Equal("Synthetic work", (string?)window["name"]);
        Assert.Equal(1200, (int?)window["windowsInfo"]!["width"]); Assert.Equal("normal", (string?)window["windowsInfo"]!["type"]);
        Assert.Null(window["windowsInfo"]!["left"]);                                               // absent fields stay absent
        Assert.Null(window["updated"]);
        var tab = Assert.Single(window["tabs"]!.AsArray())!;
        Assert.Equal("https://example.invalid/current", (string?)tab["url"]); Assert.True((bool?)tab["pinned"]); Assert.Equal(0, (int?)tab["index"]);
    }

    [Fact]
    public void NeverOverwritesAnExistingFile()
    {
        var path = Path.Combine(_root, "exists.json"); File.WriteAllText(path, "keep");
        Assert.ThrowsAny<IOException>(() => SavedWindowsExportOperation.Export(Fixture, null, Profile, path));
        Assert.Equal("keep", File.ReadAllText(path));
    }

    [Fact]
    public void AProfileWithoutSavedWindowsIsRejectedWithoutCreatingAFile()
    {
        var path = Path.Combine(_root, "none.json");
        Assert.Throws<InvalidDataException>(() => SavedWindowsExportOperation.Export(Fixture, null, Guid.NewGuid(), path));
        Assert.False(File.Exists(path));
    }
}
