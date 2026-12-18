using BraveBackup.Backup.Compare;
using Xunit;

namespace BraveBackup.Backup.Tests.Compare;

public sealed class NodeComparerTests
{
    private static CompareNode Item(string key, string? digest, string? name = null) => new(CompareNodeKind.Item, key, name ?? key, "", digest, null, []);
    private static CompareNode Folder(string key, params CompareNode[] children) => new(CompareNodeKind.Folder, key, key, "", null, null, children);

    [Fact]
    public void ItemsPairByKeyAndAreComparedByDigest()
    {
        var pair = NodeComparer.Pair(Folder("r", Item("a", "1"), Item("b", "1"), Item("c", "1")), Folder("r", Item("a", "1"), Item("b", "2"), Item("d", "1")));
        Assert.Equal(CompareStatus.Differs, pair.Status);
        Assert.Equal([CompareStatus.Same, CompareStatus.Differs, CompareStatus.OnlyLeft, CompareStatus.OnlyRight], pair.Children.Select(c => c.Status));
    }

    [Fact]
    public void FoldersComeFirstThenItemsAndNamesAreInNaturalOrder()
    {
        var rows = NodeComparer.Pair(Folder("r", Item("z", "1"), Folder("Window 10"), Folder("Window 2"), Item("a", "1")), null).Children;
        Assert.Equal(["Window 2", "Window 10", "a", "z"], rows.Select(r => r.Left!.Name));
    }

    [Fact]
    public void AFolderIsOnlyTheSameWhenEverythingInsideIs()
    {
        Assert.Equal(CompareStatus.Same, NodeComparer.Pair(Folder("r", Item("a", "1")), Folder("r", Item("a", "1"))).Status);
        Assert.Equal(CompareStatus.Unknown, NodeComparer.Pair(Folder("r", Item("a", null)), Folder("r", Item("a", null))).Children[0].Status);
    }

    [Fact]
    public void AManualPairOverridesNameMatching()
    {
        var (a, b) = (Item("a", "1"), Item("b", "1"));
        var pair = NodeComparer.Pair(Folder("r", a), Folder("r", b), [(a, b)]);
        var row = Assert.Single(pair.Children);
        Assert.True(row.Manual); Assert.Equal(CompareStatus.Same, row.Status);
    }

    [Theory]
    [InlineData("file2", "file10", -1)]
    [InlineData("File2", "file2", 0)]
    [InlineData("a007", "a7", 0)]
    [InlineData("b", "a", 1)]
    [InlineData("a", "a1", -1)]
    public void NaturalOrderComparesNumbersByValueAndIgnoresCase(string x, string y, int expected) =>
        Assert.Equal(expected, Math.Sign(NaturalOrder.Instance.Compare(x, y)));
}
