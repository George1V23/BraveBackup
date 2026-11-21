using System.Security.Cryptography;
using System.IO.Compression;
using System.Text.Json;
using BraveBackup.Core.Portable;

namespace BraveBackup.Core.Archive.Formats;

/// <summary>
/// Validates the two categories whose payloads are small JSON documents: bookmarks (native source plus portable schema 1) and
/// the allowlisted portable settings. Payloads are length- and hash-checked before they are parsed, and each is removed from the
/// unclaimed-entry set. Moved unchanged out of <see cref="BackupArchive.Validate"/>.
/// </summary>
internal static class PortableJsonArchiveFormat
{
    /// <param name="entries">Unclaimed ZIP entries; the category's payloads are removed from it.</param>
    /// <param name="prefix">Category directory, ending in <c>/</c>.</param>
    /// <param name="category">The manifest category: <c>bookmarks</c> or <c>settings</c>.</param>
    public static void ValidateCategory(Dictionary<string, ZipArchiveEntry> entries, string prefix, ArchiveCategory category,
        CancellationToken token)
    {
        var settings = category.Id == "settings";
        if (category.Files.Length != (settings ? 1 : 2))
            throw new InvalidDataException("Invalid category payload count.");
        var roles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in category.Files)
        {
            token.ThrowIfCancellationRequested();
            if (file is null || !roles.Add(file.Role) || (settings
                    ? file.Role != "portable-settings"
                    : file.Role is not ("native-source" or "portable-v1")))
                throw new InvalidDataException("Invalid category payload role.");
            var name = settings ? "allowlisted-v1.json" :
                file.Role == "native-source" ? "source.json" : "portable-v1.json";
            var expected =
                prefix + name;
            if (file.Path != expected || file.Length < 0 || file.Length >
                (settings ? ArchiveLimits.MaxSettingsBytes : ArchiveLimits.MaxBookmarkBytes) ||
                file.Sha256 is null || file.Sha256.Length != 64 ||
                file.Sha256.Any(character =>
                    character is not (>= '0' and <= '9') and not (>= 'a' and <= 'f')) ||
                !entries.Remove(expected, out var entry) || entry.Length != file.Length)
                throw new InvalidDataException("Missing or invalid payload metadata.");
            using var stream = entry.Open();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            long read = 0;
            try
            {
                int count;
                while ((count = stream.Read(buffer)) != 0)
                {
                    token.ThrowIfCancellationRequested();
                    read += count;
                    if (read > file.Length)
                        throw new InvalidDataException("Payload exceeds declared length.");
                    hash.AppendData(buffer, 0, count);
                }

                if (read != file.Length || Convert.ToHexStringLower(hash.GetHashAndReset()) != file.Sha256)
                    throw new InvalidDataException("Payload integrity check failed.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(buffer);
            }

            // Parse only after length/hash verification. Allocation is bounded by the category limit.
            using var jsonStream = entry.Open();
            var jsonBytes = BackupArchive.ReadBounded(jsonStream, checked((int)file.Length), token);
            try
            {
                var jsonContent = jsonBytes.AsMemory();
                if (jsonContent.Span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
                    jsonContent = jsonContent[3..];
                using var payloadJson = JsonDocument.Parse(jsonContent);
                if (payloadJson.RootElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("Invalid JSON payload.");
                if (file.Role == "portable-settings")
                {
                    BackupArchive.RejectDuplicateProperties(payloadJson.RootElement);
                    PortableSettings.Parse(payloadJson.RootElement);
                }

                if (file.Role == "portable-v1")
                {
                    var model = payloadJson.Deserialize<BackupModel>(new JsonSerializerOptions
                        { RespectRequiredConstructorParameters = true });
                    if (model is null || model.SchemaVersion != 1 || model.Bookmarks is null)
                        throw new InvalidDataException("Unsupported portable bookmark payload.");
                    foreach (var bookmark in model.Bookmarks) ValidateBookmark(bookmark);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(jsonBytes);
            }
        }

    }

    internal static void ValidateBookmark(BackupBookmark item)
    {
        if (item is null || item.Name is null || item.Children is null ||
            item.Type is not (BackupBookmarkType.Folder or BackupBookmarkType.Url) ||
            (item.Type == BackupBookmarkType.Url && (item.Url is null || item.Children.Count != 0)) ||
            (item.Type == BackupBookmarkType.Folder && item.Url is not null))
            throw new InvalidDataException("Invalid portable bookmark tree.");
        foreach (var child in item.Children) ValidateBookmark(child);
    }
}
