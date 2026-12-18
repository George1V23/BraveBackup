using System.Security.Cryptography;
using System.Text.Json;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Settings;
using BraveBackup.Core.Archive;
using BraveBackup.Core.Archive.Formats;
using BraveBackup.Core.Portable;
using BraveBackup.Extensions.TabManagerPlus;
using BraveBackup.Platform.Files;

namespace BraveBackup.Backup.Compare;

/// <summary>
/// Reads the components of a backup profile that Sync &amp; Merge compares besides Bookmarks, from the payloads the archive writer stored, into the same
/// items an installed profile gives (<see cref="LiveComponents"/>). Passwords are read only as site and user name from a protected (portable) payload;
/// the password and note values are cleared at once. Passwords kept as CSV or as raw database files are listed but not compared.
/// </summary>
internal static class ArchiveComponents
{
    /// <summary>Reads one category, or reports why it was not read. Never throws for unreadable data.</summary>
    public static ComponentRead Read(ArchiveReader reader, ArchiveCategory category, CompareWorkspace workspace)
    {
        try
        {
            return category.Id switch
            {
                "settings" => Settings(reader, category, workspace),
                "extensions" => Extensions(reader, category),
                "sessions" => Sessions(reader, category),
                "tabmanagerplus" => TabManagerPlus(reader, category),
                "passwords" => Passwords(reader, category),
                _ => ComponentRead.NotRead("not compared")
            };
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or FormatException or CryptographicException)
        {
            return ComponentRead.NotRead("unreadable");
        }
    }

    private static ComponentRead Settings(ArchiveReader reader, ArchiveCategory category, CompareWorkspace workspace)
    {
        var payload = reader.Read(category, "portable-settings", ArchiveLimits.MaxSettingsBytes);
        var leaves = ComponentLeaves.Settings(BraveSettingsBackup.ParsePayload(payload, CancellationToken.None));
        return new(leaves, ComponentLeaves.Describe("settings", leaves), workspace.StageBytes(payload, "Settings"));
    }

    private static ComponentRead Extensions(ArchiveReader reader, ArchiveCategory category)
    {
        var bytes = reader.Read(category, "extension-inventory", ArchiveLimits.MaxManifestBytes);
        var inventory = JsonSerializer.Deserialize<ExtensionSnapshotInventory>(bytes, ArchiveManifest.JsonOptions) ?? throw new InvalidDataException("Missing extension inventory.");
        var leaves = ComponentLeaves.Extensions(inventory.Extensions);
        return new(leaves, ComponentLeaves.Describe("extensions", leaves));
    }

    private static ComponentRead Sessions(ArchiveReader reader, ArchiveCategory category)
    {
        var bytes = reader.Read(category, "portable-session", PortableSessionFormat.MaxPortableBytes);
        using var document = JsonDocument.Parse(bytes);
        var leaves = ComponentLeaves.Sessions(PortableSessionFormat.Parse(document.RootElement));
        return new(leaves, ComponentLeaves.Describe("sessions", leaves));
    }

    private static ComponentRead TabManagerPlus(ArchiveReader reader, ArchiveCategory category)
    {
        var bytes = reader.Read(category, "portable-extension-windows", SavedWindowPayload.MaximumBytes);
        var leaves = ComponentLeaves.SavedWindows(SavedWindowPayload.Parse(bytes).Data);
        return new(leaves, ComponentLeaves.Describe("tabmanagerplus", leaves));
    }

    private static ComponentRead Passwords(ArchiveReader reader, ArchiveCategory category)
    {
        if (category.Files.Any(f => f.Role == "plaintext-password-csv")) return ComponentRead.NotRead("kept as CSV: not compared");
        if (!category.Files.Any(f => f.Role == "portable-passwords")) return ComponentRead.NotRead("kept as raw files: not compared");
        var bytes = reader.Read(category, "portable-passwords", PasswordPayloadFormat.MaximumBytes);
        try
        {
            using var document = PasswordPayloadFormat.Decode(bytes);
            var leaves = ComponentLeaves.Passwords(document.Stores.SelectMany(store => store.Logins).Select(login => (login.Origin, login.Username)));
            return new(leaves, ComponentLeaves.Describe("passwords", leaves));
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
