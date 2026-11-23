using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BraveBackup.Backup.Categories.Settings;
using BraveBackup.Core.Archive;
using Xunit;

namespace BraveBackup.Backup.Tests;

/// <summary>The pure settings writer: backed-up values in, a destination Preferences image out, nothing else changed.</summary>
public sealed class BraveSettingsRestoreTests
{
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private static readonly string[] SevenKeys =
    [
        "bookmark_bar.show_on_all_tabs", "bookmark_bar.visibility_state", "browser.show_home_button", "homepage_is_newtabpage",
        "homepage", "session.restore_on_startup", "session.startup_urls"
    ];
    private static readonly string[] TrackedKeys = ["browser.show_home_button", "homepage_is_newtabpage", "homepage", "session.restore_on_startup", "session.startup_urls"];

    private static byte[] Destination() => File.ReadAllBytes(Path.Combine(Fixtures, "Preferences.restore-destination.json"));
    private static byte[] Payload(string preferencesJson) => BraveSettingsBackup.Extract(Encoding.UTF8.GetBytes(preferencesJson));
    private static byte[] FullPayload() => BraveSettingsBackup.Extract(File.ReadAllBytes(Path.Combine(Fixtures, "Preferences.settings.json")));
    private static JsonNode Parse(byte[] bytes) => JsonNode.Parse(bytes)!;
    private static JsonNode? At(JsonNode root, string path) => path.Split('.').Aggregate((JsonNode?)root, (node, part) => node?[part]);

    [Fact]
    public void EverySettingIsReplacedAndNothingElseChanges()
    {
        var before = Destination();
        var after = BraveSettingsRestore.Apply(before, FullPayload(), restrictedPlatform: false);
        var result = Parse(after); var original = Parse(before); var source = Parse(File.ReadAllBytes(Path.Combine(Fixtures, "Preferences.settings.json")));
        foreach (var key in SevenKeys) Assert.True(JsonNode.DeepEquals(At(source, key), At(result, key)), key);
        // Put the seven values back and the document must equal the original: nothing else moved.
        var expected = Parse(before);
        foreach (var key in SevenKeys) Set(expected, key, At(source, key)!);
        Assert.True(JsonNode.DeepEquals(expected, result));
        Assert.Equal(original.AsObject().Select(p => p.Key), result.AsObject().Select(p => p.Key));   // member order is kept
        Assert.True(JsonNode.DeepEquals(At(original, "protection"), At(result, "protection")));          // Brave's integrity data is untouched
    }

    private static void Set(JsonNode root, string path, JsonNode value)
    {
        var parts = path.Split('.'); var current = root;
        for (var i = 0; i < parts.Length - 1; i++) current = current[parts[i]]!;
        current[parts[^1]] = value.DeepClone();
    }

    [Fact]
    public void KeysRecordedAsAbsentAreRemovedFromTheDestination()
    {
        var payload = Payload("""{"homepage":"https://only.example.invalid/"}""");     // the other six keys are recorded as absent
        var result = Parse(BraveSettingsRestore.Apply(Destination(), payload, false));
        Assert.Equal("https://only.example.invalid/", (string?)At(result, "homepage"));
        foreach (var key in SevenKeys.Where(key => key != "homepage")) Assert.Null(At(result, key));
        Assert.NotNull(At(result, "bookmark_bar"));                                      // an emptied parent object stays
        Assert.Equal("Synthetic destination", (string?)At(result, "profile.name"));
        Assert.NotNull(At(result, "protection.macs"));
    }

    [Fact]
    public void MissingParentObjectsAreCreated()
    {
        var result = Parse(BraveSettingsRestore.Apply("{\"keep\":1}"u8, FullPayload(), false));
        Assert.Equal(1, (int?)result["keep"]);
        Assert.Equal(1, (int?)At(result, "bookmark_bar.visibility_state")); Assert.Equal(4, (int?)At(result, "session.restore_on_startup"));
        Assert.Equal(2, At(result, "session.startup_urls")!.AsArray().Count);
    }

    [Fact]
    public void RestrictedPlatformsWriteOnlyTheUntrackedBookmarkBarKeys()
    {
        var before = Destination();
        var emptyPayload = Payload("{}");                                                  // every key is recorded as absent
        var result = Parse(BraveSettingsRestore.Apply(before, emptyPayload, restrictedPlatform: true));
        var original = Parse(before);
        foreach (var key in TrackedKeys) Assert.True(JsonNode.DeepEquals(At(original, key), At(result, key)), key + " must stay exactly as it was");
        Assert.Null(At(result, "bookmark_bar.show_on_all_tabs")); Assert.Null(At(result, "bookmark_bar.visibility_state"));   // the two untracked keys follow the backup
        var full = Parse(BraveSettingsRestore.Apply(before, FullPayload(), restrictedPlatform: true));
        Assert.Equal(1, (int?)At(full, "bookmark_bar.visibility_state"));
        Assert.Equal("https://old.example.invalid/", (string?)At(full, "homepage"));          // not overwritten
        Assert.Equal(5, (int?)At(full, "session.restore_on_startup"));
    }

    [Fact]
    public void WritabilityFollowsTheTrackingTable()
    {
        foreach (var key in SevenKeys) Assert.True(BraveSettingsRestore.IsWritable(key, restrictedPlatform: false));
        Assert.Equal(["bookmark_bar.show_on_all_tabs", "bookmark_bar.visibility_state"], SevenKeys.Where(key => BraveSettingsRestore.IsWritable(key, true)));
    }

    [Fact]
    public void NumbersTextAndUnicodeSurviveTheRewrite()
    {
        var text = Encoding.UTF8.GetString(BraveSettingsRestore.Apply(Destination(), FullPayload(), false));
        Assert.Contains("9007199254740991", text); Assert.Contains("0.375", text); Assert.Contains("Zażółć gęślą jaźń", text);
        Assert.DoesNotContain("\n", text); Assert.DoesNotContain("  ", text);                  // compact, like Brave's own output
    }

    [Fact]
    public void ApplyingTwiceGivesTheSameResultAndALeadingBomIsKept()
    {
        var once = BraveSettingsRestore.Apply(Destination(), FullPayload(), false);
        Assert.Equal(once, BraveSettingsRestore.Apply(once, FullPayload(), false));
        var withBom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Destination()).ToArray();
        var result = BraveSettingsRestore.Apply(withBom, FullPayload(), false);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, result[..3]); Assert.Equal(once, result[3..]);
    }

    [Theory]
    [InlineData("""{"a":1,"a":2}""")]                       // duplicate member names are ambiguous
    [InlineData("""[1,2,3]""")]                              // not an object
    [InlineData("""{"bookmark_bar":5}""")]                   // a destination value where an object must be
    [InlineData("""{"session":"text"}""")]
    [InlineData("not json")]
    [InlineData("")]
    public void UnusablePreferencesAreRejected(string json) => Assert.ThrowsAny<Exception>(() => BraveSettingsRestore.Apply(Encoding.UTF8.GetBytes(json), FullPayload(), false));

    [Fact]
    public void InvalidOrTamperedPayloadsAreRejectedBeforeAnythingIsBuilt()
    {
        Assert.ThrowsAny<Exception>(() => BraveSettingsRestore.Apply(Destination(), "{}"u8, false));
        Assert.ThrowsAny<Exception>(() => BraveSettingsRestore.Apply(Destination(), """{"schemaVersion":1,"values":{"homepage":5},"absentKeys":[]}"""u8, false));
        Assert.ThrowsAny<Exception>(() => BraveSettingsRestore.Apply(Destination(), """{"schemaVersion":1,"values":{"extensions.settings":{}},"absentKeys":[]}"""u8, false));
    }

    [Fact]
    public void OversizedPreferencesAreRejectedWithoutParsing()
    {
        var huge = new byte[ArchiveLimits.MaxPreferencesBytes + 1];
        Assert.Throws<InvalidDataException>(() => BraveSettingsRestore.Apply(huge, FullPayload(), false));
    }

    [Fact]
    public void CancellationStopsTheRestore()
    {
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => BraveSettingsRestore.Apply(Destination(), FullPayload(), false, cancellation.Token));
    }
}
