using System.Security.Cryptography;
using BraveBackup.Backup.Restore;
using BraveBackup.Core.Archive;
using BraveBackup.Extensions.TabManagerPlus;

namespace BraveBackup.Backup.Categories.TabManagerPlus;

/// <summary>Reads the verified saved windows of one archived profile for export in Tab Manager Plus's own file format.</summary>
public static class BraveTabManagerPlusRestore
{
    public const string CategoryId = "tabmanagerplus";

    /// <summary>True when the profile's backup holds a saved-windows payload.</summary>
    public static bool HasPayload(ArchiveProfile profile) =>
        profile.Categories.Any(c => c.Id == CategoryId && c.Version == 1 && c.Files.Any(f => f.Role == "portable-extension-windows"));

    /// <summary>Reads, hash-checks and validates the saved windows of <paramref name="sourceProfileId"/>. Throws on any inconsistency.</summary>
    public static SavedWindowCollection ReadCollection(Stream archive, string? password, ArchiveManifest manifest, Guid sourceProfileId, CancellationToken token)
    {
        var bytes = BraveArchivePayload.Read(archive, password, manifest, sourceProfileId, CategoryId, 1, "portable-extension-windows",
            SavedWindowPayload.MaximumBytes, "Tab Manager Plus saved windows", token);
        try { return SavedWindowPayload.Parse(bytes, token).Data; }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
