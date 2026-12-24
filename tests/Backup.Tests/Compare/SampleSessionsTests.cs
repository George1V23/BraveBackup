using BraveBackup.Backup.Compare;
using Xunit;

namespace BraveBackup.Backup.Tests.Compare;

/// <summary>The two sample session backups (<c>SampleBrave/Backups/Sessions-A/B</c>) hold the cases listed in the sample README.</summary>
public sealed class SampleSessionsTests : IDisposable
{
    private readonly CompareFixture _fx = new();
    public void Dispose() => _fx.Dispose();

    private CompareNode Read(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "SampleBrave", "Backups", name);
        using var source = ArchiveSource.Open(path, null, _fx.Workspace);
        return source.Root.Children.Single().Children.Single(c => c.Key == "sessions").Leaves!;
    }

    private static IEnumerable<CompareNode> All(CompareNode n) => n.Children.SelectMany(c => new[] { c }.Concat(All(c)));

    [Fact]
    public void SessionAHasEveryKindOfSubcomponentAndSessionBDiffersFromItInEachWay()
    {
        var a = Read("Sessions-A.bravebackup"); var b = Read("Sessions-B.bravebackup");
        Assert.All(a.Children, w => Assert.All(w.Children, tab => Assert.Empty(tab.Children)));                // windows hold their tabs directly, groups do not add a level
        Assert.Equal(7, a.Children.Count); Assert.Equal(6, b.Children.Count);                                   // windows
        Assert.Equal(["Work", "Reading", "Travel", "Dupe", "Dupe", "Dupe", "Group"], All(a).Where(n => n.SessionTab?.Group is not null).Select(n => n.SessionTab!.Group!).DistinctBy(g => g.Id).Select(g => g.Title ?? "Group"));   // incl. one stored without title
        Assert.Equal(["Work", "Reading", "Trip", "Dupe", "Dupe"], All(b).Where(n => n.SessionTab?.Group is not null).Select(n => n.SessionTab!.Group!).DistinctBy(g => g.Id).Select(g => g.Title ?? "Group"));
        Assert.Equal(2, All(a).Count(n => n.SessionTab?.Pinned == true));
        Assert.Contains(All(a), n => n.Key == "https://only-a.example.test/"); Assert.DoesNotContain(All(b), n => n.Key == "https://only-a.example.test/");
        Assert.Contains(All(b), n => n.Key == "https://only-b.example.test/");
        Assert.Equal("Shop - basket", All(a).Single(n => n.Key == "https://shop.example.test/").Name);
        Assert.Equal("Shop - deals", All(b).Single(n => n.Key == "https://shop.example.test/").Name);
    }
}
