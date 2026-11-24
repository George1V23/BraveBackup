using BraveBackup.Core.Restore;
using Xunit;

namespace BraveBackup.Core.Tests;

public sealed class RestoreDirectoryPackTests
{
    private static RestoreDirectoryPack.Entry File(string path, string text) => new(path, System.Text.Encoding.UTF8.GetBytes(text));

    [Fact]
    public void PackIsCanonicalAndRoundTripsFilesAndEmptyDirectories()
    {
        var a = RestoreDirectoryPack.Pack([File("b/x.log", "1"), new("empty", null), File("a.ldb", "22")]);
        var b = RestoreDirectoryPack.Pack([File("a.ldb", "22"), new("empty", null), File("b/x.log", "1")]);
        Assert.Equal(a, b);
        var back = RestoreDirectoryPack.Unpack(a);
        Assert.Equal(new[] { "a.ldb", "b/x.log", "empty" }, back.Select(e => e.Path).ToArray());
        Assert.Null(back[2].Content);
    }

    [Theory]
    [InlineData("../x"), InlineData("a/../x"), InlineData("/abs"), InlineData("a//b"), InlineData("a\\b"), InlineData("")]
    public void UnsafePathsAreRejected(string path) => Assert.Throws<InvalidDataException>(() => RestoreDirectoryPack.Pack([File(path, "x")]));

    [Fact]
    public void DuplicateAndFileUnderFilePathsAreRejected()
    {
        Assert.Throws<InvalidDataException>(() => RestoreDirectoryPack.Pack([File("a", "1"), File("a", "2")]));
        Assert.Throws<InvalidDataException>(() => RestoreDirectoryPack.Pack([File("a", "1"), File("a/b", "2")]));
    }

    [Fact]
    public void TamperedOrNonCanonicalImagesAreRejected()
    {
        var image = RestoreDirectoryPack.Pack([File("a", "1")]);
        Assert.Throws<InvalidDataException>(() => RestoreDirectoryPack.Unpack(image[..^1]));
        Assert.Throws<InvalidDataException>(() => RestoreDirectoryPack.Unpack([.. image, 0]));
        var bad = image.ToArray(); bad[0] ^= 1; Assert.Throws<InvalidDataException>(() => RestoreDirectoryPack.Unpack(bad));
    }
}
