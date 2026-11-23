using BraveBackup.Core.Portable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BraveBackup.Backup.Restore;
using BraveBackup.Core.Archive;
using BraveBackup.Core.Restore;
using BraveBackup.Platform.Files;
using BraveBackup.Platform.Host;
using BraveBackup.Platform.Recovery;

namespace BraveBackup.Backup.Categories.Settings;

/// <summary>
/// Restores the seven backed-up settings into a destination profile's <c>Preferences</c> file. A stored value replaces the key (its parent
/// object is created when missing); a key the backup recorded as absent is removed, so the destination matches the backup. Every other member —
/// including Brave's integrity data under <c>protection</c> — is carried over unchanged and in order. Nothing else is read or written.
/// </summary>
/// <remarks>
/// On Windows and macOS Chromium enforces integrity on five of the seven keys and keeps them in <c>Secure Preferences</c>; see
/// <c>docs/settings-restore-research.md</c>. There only the two untracked <c>bookmark_bar.*</c> keys are written, and the other five are left
/// exactly as they are. On Linux all seven are written. The file is re-serialized compactly: whitespace and string escaping may differ from what
/// Brave wrote, the data does not. Brave must be closed; it rewrites <c>Preferences</c> on exit.
/// </remarks>
public static class BraveSettingsRestore
{
    public const string FileName = "Preferences";
    /// <summary>Archive category identifier.</summary>
    public const string CategoryId = "settings";

    /// <summary>True where Chromium enforces integrity on five of the seven keys (Windows, macOS): only the two untracked keys are written.</summary>
    public static bool RestrictedPlatform => !HostEnvironment.IsLinux;

    /// <summary>The two keys that are not integrity-tracked by Chromium, so they are safe to write on every platform.</summary>
    private static readonly string[] UntrackedKeys = ["bookmark_bar.show_on_all_tabs", "bookmark_bar.visibility_state"];

    private static readonly JsonSerializerOptions Output = new() { WriteIndented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Reads and verifies the portable settings payload of one archived profile; the caller clears the returned bytes.</summary>
    public static byte[] ReadSource(Stream archive, string? password, ArchiveManifest manifest, Guid sourceProfileId, CancellationToken token = default)
    {
        var bytes = BraveArchivePayload.Read(archive, password, manifest, sourceProfileId, CategoryId, 1, "portable-settings",
            ArchiveLimits.MaxSettingsBytes, "settings", token);
        try { BraveSettingsBackup.ValidatePayload(bytes); return bytes; }
        catch { CryptographicOperations.ZeroMemory(bytes); throw; }
    }

    /// <summary>True when the key may be written on the platform: all seven on Linux, only the untracked pair elsewhere.</summary>
    public static bool IsWritable(string key, bool restrictedPlatform) => !restrictedPlatform || UntrackedKeys.Contains(key, StringComparer.Ordinal);

    /// <summary>
    /// Returns the destination <paramref name="preferences"/> with the backed-up settings applied. Pure: no file is touched.
    /// </summary>
    /// <param name="restrictedPlatform">True on Windows (and macOS): only the untracked bookmark-bar keys are written or removed.</param>
    public static byte[] Apply(ReadOnlySpan<byte> preferences, ReadOnlySpan<byte> payload, bool restrictedPlatform, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (preferences.Length > ArchiveLimits.MaxPreferencesBytes) throw new InvalidDataException("Preferences exceeds the 32 MiB settings limit.");
        BraveSettingsBackup.ValidatePayload(payload.ToArray());
        using var payloadDocument = JsonDocument.Parse(payload.ToArray());
        var settings = PortableSettings.Parse(payloadDocument.RootElement);
        var hasBom = preferences.StartsWith("﻿"u8);
        var body = hasBom ? preferences[3..] : preferences;
        using (var document = JsonDocument.Parse(body.ToArray()))
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Preferences must contain a JSON object.");
            BraveSettingsBackup.RejectDuplicates(document.RootElement, token);
        }
        var root = JsonNode.Parse(body.ToArray())!.AsObject();
        foreach (var (key, value) in settings.Values.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            if (IsWritable(key, restrictedPlatform)) Set(root, key, JsonNode.Parse(value.GetRawText())!);
        foreach (var key in settings.AbsentKeys.OrderBy(key => key, StringComparer.Ordinal))
            if (IsWritable(key, restrictedPlatform)) Remove(root, key);
        token.ThrowIfCancellationRequested();
        var text = root.ToJsonString(Output);
        var bytes = new UTF8Encoding(false).GetBytes(text);
        if (hasBom) bytes = [.. "﻿"u8, .. bytes];
        if (bytes.Length > ArchiveLimits.MaxPreferencesBytes) throw new InvalidDataException("The restored Preferences would exceed the 32 MiB settings limit.");
        return bytes;
    }

    private static void Set(JsonObject root, string path, JsonNode value)
    {
        var parts = path.Split('.');
        var current = root;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (current[parts[i]] is null) current[parts[i]] = new JsonObject();
            current = current[parts[i]] as JsonObject ?? throw new InvalidDataException("A destination preference that must hold settings is not an object.");
        }
        current[parts[^1]] = value;
    }

    private static void Remove(JsonObject root, string path)
    {
        var parts = path.Split('.');
        var current = root;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (current[parts[i]] is null) return;           // nothing to remove below a missing parent
            current = current[parts[i]] as JsonObject ?? throw new InvalidDataException("A destination preference that must hold settings is not an object.");
        }
        current.Remove(parts[^1]);
    }

    /// <summary>
    /// Builds the replacement image for a destination profile: the existing <c>Preferences</c> with the settings applied, and that file's own
    /// permissions with the modified time set to the restore time. The destination must already exist; a profile that never ran has none.
    /// </summary>
    public static RestoreFileImage BuildImage(ReadOnlySpan<byte> payload, string profileDirectory, bool? restrictedPlatform = null, DateTime? nowUtc = null)
    {
        var path = Path.Combine(Path.GetFullPath(profileDirectory), FileName);
        if (SnapshotFileAccess.Kind(path) != SnapshotNodeKind.RegularFile)
            throw new InvalidDataException("The destination profile has no Preferences file; open it in Brave once first.");
        var now = (nowUtc ?? DateTime.UtcNow).Ticks;
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (RandomAccess.GetLength(handle) > ArchiveLimits.MaxPreferencesBytes) throw new InvalidDataException("Preferences exceeds the 32 MiB settings limit.");
        var current = new byte[(int)RandomAccess.GetLength(handle)];
        RandomAccess.Read(handle, current, 0);
        var metadata = RecoveryPlatform.CaptureMetadata(handle, now);
        try
        {
            var updated = Apply(current, payload, restrictedPlatform ?? RestrictedPlatform);
            return new RestoreFileImage(true, updated, metadata);
        }
        finally { CryptographicOperations.ZeroMemory(metadata); CryptographicOperations.ZeroMemory(current); }
    }
}
