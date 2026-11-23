using BraveBackup.Core.Archive;
using BraveBackup.Core.Restore;
using Xunit;

namespace BraveBackup.Core.Tests;

public sealed class RestoreArtifactFramingTests
{
    private static byte[] Encrypted()
    {
        using var output = new MemoryStream();
        using (var writer = ArchiveEncryption.CreateWriter(output, "synthetic")) writer.Write("payload"u8);
        return output.ToArray();
    }

    private static byte[] Truncated() => Encrypted().AsSpan(0, ArchiveEncryption.HeaderSize - 1).ToArray();

    [Fact]
    public void PlainAndEncryptedFramesAreDistinguishedAndNeverConfused()
    {
        var plain = RestoreArtifactFraming.WrapPlain("payload"u8);
        var encrypted = Encrypted();
        Assert.True(RestoreArtifactFraming.IsPlain(plain)); Assert.False(RestoreArtifactFraming.IsEncrypted(plain));
        Assert.True(RestoreArtifactFraming.IsEncrypted(encrypted)); Assert.False(RestoreArtifactFraming.IsPlain(encrypted));
        Assert.True(RestoreArtifactFraming.IsValid(plain)); Assert.True(RestoreArtifactFraming.IsValid(encrypted));
        Assert.Equal("payload"u8.ToArray(), RestoreArtifactFraming.UnwrapPlain(plain).ToArray());
        Assert.Throws<InvalidDataException>(() => RestoreArtifactFraming.UnwrapPlain(encrypted));
    }

    [Theory]
    [InlineData("")]
    [InlineData("BBKSAF1\n")]          // marker without any payload
    [InlineData("BBKSAF2\nxyz")]
    [InlineData("garbage garbage garbage")]
    public void OtherBytesAreNotAnArtifact(string text) => Assert.False(RestoreArtifactFraming.IsValid(System.Text.Encoding.ASCII.GetBytes(text)));

    [Fact]
    public void ATruncatedEncryptedEnvelopeIsNotValid() => Assert.False(RestoreArtifactFraming.IsValid(Truncated()));

    [Fact]
    public void StreamsAreCheckedTheSameWayAndRewound()
    {
        using var plain = new MemoryStream(RestoreArtifactFraming.WrapPlain("payload"u8));
        Assert.True(RestoreArtifactFraming.IsValid(plain)); Assert.Equal(0, plain.Position);
        using var encrypted = new MemoryStream(Encrypted()); Assert.True(RestoreArtifactFraming.IsValid(encrypted)); Assert.Equal(0, encrypted.Position);
        using var truncated = new MemoryStream(Truncated()); Assert.False(RestoreArtifactFraming.IsValid(truncated));
        using var empty = new MemoryStream(); Assert.False(RestoreArtifactFraming.IsValid(empty));
    }

    [Fact]
    public void WrappingDoesNotModifyThePayload()
    {
        var payload = new byte[] { 0, 255, 128, 13, 10 };
        var framed = RestoreArtifactFraming.WrapPlain(payload);
        Assert.Equal(payload, RestoreArtifactFraming.UnwrapPlain(framed).ToArray());
        Assert.Equal(payload.Length + RestoreArtifactFraming.PlainMarkerLength, framed.Length);
    }
}
