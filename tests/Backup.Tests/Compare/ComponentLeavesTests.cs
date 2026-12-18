using System.Text.Json;
using BraveBackup.Backup.Compare;
using BraveBackup.Core.Portable;
using BraveBackup.Extensions.TabManagerPlus;
using Xunit;

namespace BraveBackup.Backup.Tests.Compare;

public sealed class ComponentLeavesTests
{
    private static PortableSettings Settings(params (string Key, string Json)[] values) =>
        new(1, values.ToDictionary(v => v.Key, v => JsonDocument.Parse(v.Json).RootElement.Clone()), []);

    [Fact]
    public void SettingsAlwaysListTheSevenKeysAndMarkAbsentOnesNotSet()
    {
        var root = ComponentLeaves.Settings(Settings(("homepage", "\"https://a.test/\""), ("session.restore_on_startup", "4")));
        Assert.Equal(7, root.Children.Count);
        Assert.Equal("https://a.test/", root.Children.Single(c => c.Key == "homepage").Summary);
        Assert.Equal("not set", root.Children.Single(c => c.Key == "browser.show_home_button").Summary);
        Assert.Equal("2 settings", ComponentLeaves.Describe("settings", ComponentLeaves.Settings(Settings(("homepage", "\"x\""), ("session.restore_on_startup", "4"))) with { Children = root.Children.Where(c => c.Summary != "not set").ToList() }));
    }

    [Fact]
    public void TheDigestChangesWithTheContentAndNotWithTheOrderItWasBuiltIn()
    {
        var one = ComponentLeaves.Digest(ComponentLeaves.Settings(Settings(("homepage", "\"a\""), ("session.restore_on_startup", "4"))));
        var same = ComponentLeaves.Digest(ComponentLeaves.Settings(Settings(("session.restore_on_startup", "4"), ("homepage", "\"a\""))));
        var other = ComponentLeaves.Digest(ComponentLeaves.Settings(Settings(("homepage", "\"b\""), ("session.restore_on_startup", "4"))));
        Assert.Equal(one, same); Assert.NotEqual(one, other);
    }

    [Fact]
    public void AListSettingIsShownOnOneLineAndTheWhitespaceInItNeverMakesTwoSidesDiffer()
    {
        var compact = ComponentLeaves.Settings(Settings(("session.startup_urls", "[\"https://a.test/\",\"https://b.test/\"]"))).Children.Single(c => c.Key == "session.startup_urls");
        var indented = ComponentLeaves.Settings(Settings(("session.startup_urls", "[\n  \"https://a.test/\",\n  \"https://b.test/\"\n]"))).Children.Single(c => c.Key == "session.startup_urls");
        Assert.Equal("[\"https://a.test/\",\"https://b.test/\"]", indented.Summary);          // one line, not just the "[" of the first one
        Assert.Equal(compact.Summary, indented.Summary); Assert.Equal(compact.Digest, indented.Digest);
    }

    [Fact]
    public void ExtensionsAreListedByIdWithTheirNameAndVersion()
    {
        var root = ComponentLeaves.Extensions([("bbb", "Beta", "2.0"), ("aaa", "", "1.0")]);
        Assert.Equal(["aaa", "bbb"], root.Children.Select(c => c.Key));
        Assert.Equal("aaa", root.Children[0].Name);           // no name: the id is shown
        Assert.Equal("2.0", root.Children[1].Summary);
        Assert.Equal("2 extensions", ComponentLeaves.Describe("extensions", root));
    }

    [Fact]
    public void PasswordsListOnlySiteAndUserNameAndNeverAValue()
    {
        var root = ComponentLeaves.Passwords([("https://a.test", "ann"), ("https://a.test", "bob"), ("https://b.test", null), ("https://a.test", "ann")]);
        Assert.Equal(2, root.Children.Count);
        Assert.Equal(["ann", "bob"], root.Children[0].Children.Select(c => c.Name));
        Assert.Equal("(no user name)", root.Children[1].Children.Single().Name);
        Assert.All(root.Children.SelectMany(c => c.Children), c => Assert.Equal("", c.Summary));
        Assert.Equal("3 logins on 2 sites", ComponentLeaves.Describe("passwords", root));
    }

    [Fact]
    public void ATabIsTheSameWhenTitleAndPinnedStateMatch()
    {
        static CompareNode Tabs(string title, bool pinned) => ComponentLeaves.SavedWindows(new SavedWindowCollection("7.0.0",
            [new SavedWindow("id", "Work", "blue", 0, 0, null, null, false, false, new SavedWindowGeometry(null, null, null, null, null, null, null, null, null, null),
                [new SavedTab(0, "https://t.test/", title, pinned, null, null)])]));
        Assert.Equal(ComponentLeaves.Digest(Tabs("T", false)), ComponentLeaves.Digest(Tabs("T", false)));
        Assert.NotEqual(ComponentLeaves.Digest(Tabs("T", false)), ComponentLeaves.Digest(Tabs("T", true)));
        Assert.Equal("1 window, 1 tab", ComponentLeaves.Describe("tabmanagerplus", Tabs("T", false)));
    }
}
