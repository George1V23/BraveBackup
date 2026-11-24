using System.IO.Compression;
using System.Text.Json.Nodes;
using BraveBackup.Backup.Categories.Extensions;
using BraveBackup.Backup.Categories.TabManagerPlus;
using BraveBackup.Platform.Processes;
using BraveBackup.TestSupport;
using Xunit;

namespace BraveBackup.Backup.Tests;

public sealed class NativeExportsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "NativeExports_" + Guid.NewGuid().ToString("N"));
    private string Profile => Path.Combine(_root, "browser", "Default");
    private string Out(string name) { var dir = Path.Combine(_root, "out"); Directory.CreateDirectory(dir); return Path.Combine(dir, name); }
    public void Dispose() => Directory.Delete(_root, true);

    private static void Put(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }

    private void Extension(string id, string manifest, string version = "1.0_0", params (string Path, string Text)[] files)
    {
        Put(Path.Combine(Profile, "Extensions", id, version, "manifest.json"), manifest);
        foreach (var (path, text) in files) Put(Path.Combine(Profile, "Extensions", id, version, path), text);
    }

    private const string StoreId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", SideId = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", BrokenId = "cccccccccccccccccccccccccccccccc";

    private void Profiles()
    {
        Extension(StoreId, """{"manifest_version":3,"name":"__MSG_appName__","version":"2.0","default_locale":"en","update_url":"https://clients2.google.com/service/update2/crx"}""",
            "2.0_0", ("_locales/en/messages.json", """{"appName":{"message":"Store Tool"}}"""), ("js/app.js", "code"), ("_metadata/verified_contents.json", "sig"));
        Extension(StoreId, """{"manifest_version":3,"name":"__MSG_appName__","version":"1.0","default_locale":"en"}""", "1.0_0");            // an older version folder
        Extension(SideId, """{"manifest_version":3,"name":"Side Loaded","version":"0.5"}""");
        Put(Path.Combine(Profile, "Extensions", BrokenId, "1.0_0", "manifest.json"), "{ not json");
        Directory.CreateDirectory(Path.Combine(Profile, "Extensions", "Temp"));                                                              // Chromium's own folder
    }

    [Fact]
    public void ReadsTheHighestVersionResolvesLocalizedNamesAndCountsBrokenOnes()
    {
        Profiles();
        var list = BraveExtensionsExport.Read(Profile, out var skipped);
        Assert.Equal(1, skipped);
        Assert.Equal(new[] { "Side Loaded", "Store Tool" }, list.Select(e => e.Name).Order().ToArray());
        var store = list.Single(e => e.Id == StoreId);
        Assert.Equal("2.0", store.Version); Assert.True(store.FromWebStore); Assert.False(list.Single(e => e.Id == SideId).FromWebStore);
    }

    [Fact]
    public void WritesAReadableListAndNeverOverwrites()
    {
        Profiles();
        var list = BraveExtensionsExport.Read(Profile, out var skipped);
        var path = Out("list.txt");
        var result = BraveExtensionsExport.WriteList(list, skipped, Profile, path);
        var text = File.ReadAllText(path);
        Assert.Equal((2, 1), (result.Extensions, result.SkippedUnreadable));
        Assert.Contains("Store Tool · 2.0 · https://chromewebstore.google.com/detail/" + StoreId, text);
        Assert.Contains("Side Loaded · 0.5 · not from the Chrome Web Store", text);
        Assert.ThrowsAny<IOException>(() => BraveExtensionsExport.WriteList(list, skipped, Profile, path));
    }

    [Fact]
    public void TheUnpackedZipHoldsEachPackageWithoutTheReservedMetadataFolder()
    {
        Profiles();
        var list = BraveExtensionsExport.Read(Profile, out var skipped);
        var path = Out("unpacked.zip");
        BraveExtensionsExport.WriteUnpackedZip(list, skipped, Profile, path);
        using var zip = ZipFile.OpenRead(path);
        var names = zip.Entries.Select(e => e.FullName).Order().ToArray();
        Assert.Contains($"Store_Tool_{StoreId}/manifest.json", names);
        Assert.Contains($"Store_Tool_{StoreId}/js/app.js", names);
        Assert.Contains($"Store_Tool_{StoreId}/_locales/en/messages.json", names);
        Assert.Contains($"Side_Loaded_{SideId}/manifest.json", names);
        Assert.DoesNotContain(names, n => n.Contains("_metadata"));
        Assert.DoesNotContain(names, n => n.Contains("1.0_0"));                      // only the highest version
    }

    [Fact]
    public void ALinkInsideAPackageStopsTheZipAndLeavesNoFile()
    {
        if (!OperatingSystem.IsLinux()) return;
        Profiles();
        File.CreateSymbolicLink(Path.Combine(Profile, "Extensions", StoreId, "2.0_0", "evil"), "/etc/passwd");
        var list = BraveExtensionsExport.Read(Profile, out var skipped);
        var path = Out("bad.zip");
        Assert.ThrowsAny<IOException>(() => BraveExtensionsExport.WriteUnpackedZip(list, skipped, Profile, path));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void ExportsTabManagerPlusSavedWindowsInTheExtensionsOwnFormat()
    {
        SyntheticFixtures.PrepareTabManagerPlusProfile(Profile);
        var path = Out("tmp.json");
        var result = BraveTabManagerPlusExport.Export(Profile, path, observeBrowserState: () => ProcessPresence.Stopped);
        Assert.True(result.Windows > 0 && result.Tabs > 0);
        var file = JsonNode.Parse(File.ReadAllBytes(path))!;
        Assert.Equal("tab-manager-plus-export", (string?)file["format"]); Assert.Equal("sessions", (string?)file["kind"]);
        Assert.Equal(result.Windows, file["sessions"]!.AsArray().Count);
        Assert.All(file["sessions"]!.AsArray(), s => { Assert.NotNull(s!["windowsInfo"]); Assert.NotEmpty(s["tabs"]!.AsArray()); Assert.False(string.IsNullOrEmpty((string?)s["id"])); });
        Assert.ThrowsAny<IOException>(() => BraveTabManagerPlusExport.Export(Profile, path, observeBrowserState: () => ProcessPresence.Stopped));   // never overwrites
    }

    [Fact]
    public void ARunningBrowserBlocksTheTabManagerPlusExportBeforeAnyFileExists()
    {
        SyntheticFixtures.PrepareTabManagerPlusProfile(Profile);
        var path = Out("running.json");
        Assert.ThrowsAny<Exception>(() => BraveTabManagerPlusExport.Export(Profile, path, observeBrowserState: () => ProcessPresence.Running));
        Assert.False(File.Exists(path));
    }
}
