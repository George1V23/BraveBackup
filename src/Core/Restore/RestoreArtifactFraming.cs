using BraveBackup.Core.Archive;

namespace BraveBackup.Core.Restore;

/// <summary>
/// The two ways a recovery artifact (safety backup or journal) is framed on disk.
/// <list type="bullet">
/// <item><b>Encrypted</b>: the authenticated <c>BBKENC1</c> envelope, used when the user chooses their own safety location and password.</item>
/// <item><b>Plain</b>: the 8-byte marker <c>BBKSAF1\n</c> followed by the unmodified payload, used for the automatic safety backup kept in an
/// app-managed folder. It holds the same raw bytes the profile already contains, is created readable by its owner only, and is never
/// accepted where an encrypted artifact is required (and vice versa).</item>
/// </list>
/// </summary>
public static class RestoreArtifactFraming
{
    /// <summary>Length of the plain marker.</summary>
    public const int PlainMarkerLength = 8;
    private static ReadOnlySpan<byte> PlainMarker => "BBKSAF1\n"u8;
    private static ReadOnlySpan<byte> EncryptedMarker => "BBKENC1\n"u8;

    /// <summary>True for a plain artifact: the marker followed by at least one payload byte.</summary>
    public static bool IsPlain(ReadOnlySpan<byte> bytes) => bytes.Length > PlainMarkerLength && bytes[..PlainMarkerLength].SequenceEqual(PlainMarker);

    /// <summary>True for an encrypted artifact: the envelope marker and at least a complete header.</summary>
    public static bool IsEncrypted(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= ArchiveEncryption.HeaderSize && bytes[..PlainMarkerLength].SequenceEqual(EncryptedMarker);

    /// <summary>True when the bytes are either framing; the payload itself is not examined.</summary>
    public static bool IsValid(ReadOnlySpan<byte> bytes) => IsPlain(bytes) || IsEncrypted(bytes);

    /// <summary>The same check for a seekable file stream; the position is restored to the start.</summary>
    public static bool IsValid(Stream source)
    {
        if (source.Length <= PlainMarkerLength) return false;
        Span<byte> marker = stackalloc byte[PlainMarkerLength];
        source.Position = 0;
        try { source.ReadExactly(marker); }
        finally { source.Position = 0; }
        var plain = marker.SequenceEqual(PlainMarker);
        return plain || (marker.SequenceEqual(EncryptedMarker) && source.Length >= ArchiveEncryption.HeaderSize);
    }

    /// <summary>Frames a payload as a plain artifact.</summary>
    public static byte[] WrapPlain(ReadOnlySpan<byte> payload)
    {
        var framed = new byte[PlainMarkerLength + payload.Length];
        PlainMarker.CopyTo(framed);
        payload.CopyTo(framed.AsSpan(PlainMarkerLength));
        return framed;
    }

    /// <summary>Returns the payload of a plain artifact, or throws when the bytes are not one.</summary>
    public static ReadOnlySpan<byte> UnwrapPlain(ReadOnlySpan<byte> bytes) =>
        IsPlain(bytes) ? bytes[PlainMarkerLength..] : throw new InvalidDataException("Recovery artifact must use the plain framing.");
}
