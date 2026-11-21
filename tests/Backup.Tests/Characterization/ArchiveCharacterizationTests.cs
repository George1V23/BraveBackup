using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BraveBackup.Core;
using BraveBackup.Extensions.TabManagerPlus;
using BraveBackup.Platform;
using Xunit;
using BraveBackup.Core.Archive;
using BraveBackup.Core.Portable;
using BraveBackup.Platform.Processes;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Extensions;
using BraveBackup.Backup.Categories.Passwords.Affiliation;
using BraveBackup.Backup.Categories.Passwords.Capture;
using BraveBackup.Backup.Categories.Passwords.Crypto;
using BraveBackup.Backup.Categories.Sessions;
using BraveBackup.Backup.Categories.Settings;
using BraveBackup.Backup.Categories.TabManagerPlus;
using BraveBackup.Backup.Discovery;

namespace BraveBackup.Backup.Tests.Characterization;

/// <summary>
/// Freezes what the archive writer and validator do today, so the restructure (R7: per-category writer and
/// validator) can prove it changes nothing. Each case writes a real archive from synthetic profiles covering
/// one archive format version (v1–v8), then compares a normalized description (manifest, ZIP entries, report,
/// summaries and validator verdicts for fixed tampering) with an approved snapshot in <c>Snapshots/</c>.
/// Archive-local GUIDs, timestamps and the temporary root are replaced by stable placeholders.
/// Set <c>BRAVEBACKUP_UPDATE_SNAPSHOTS=1</c> to rewrite snapshots after an intended, reviewed change.
/// </summary>
public sealed partial class ArchiveCharacterizationTests : IDisposable
{
    private const string ArchivePassword = "synthetic-characterization-key";
    private const string ExtensionId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ArchiveCharacterization_" + Guid.NewGuid().ToString("N"));
    private readonly BraveBackupSelection[] _scope;
    private string Destination => Path.Combine(_root, "output", "backup.bravebackup");

    public ArchiveCharacterizationTests()
    {
        _scope = Enumerable.Range(0, 2).Select(index =>
        {
            var data = Path.Combine(_root, "browser" + index);
            var profile = Path.Combine(data, "Default");
            PrepareProfile(profile);
            // 1.102.13 is the researched version the CSV mode requires.
            var app = new BraveAppInfo(BraveAppChannel.Stable, "1.102.13", Path.Combine(_root, "brave"), data);
            return new BraveBackupSelection(app, [new BraveProfileInfo("Synthetic " + index, profile, Path.Combine(profile, "Bookmarks"))]);
        }).ToArray();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    /// <summary>One rich synthetic profile that has data for every category.</summary>
    private static void PrepareProfile(string profile)
    {
        TabManagerPlusBackupTests.PrepareProfile(profile);
        File.Copy(Path.Combine(Fixtures, "Preferences.settings.json"), Path.Combine(profile, "Preferences"), overwrite: true);
        foreach (var version in new[] { "9.0", "10.0" })
        {
            var directory = Path.Combine(profile, "Extensions", ExtensionId, version + "_0");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "manifest.json"),
                JsonSerializer.Serialize(new { name = "Synthetic", version, manifest_version = 3 }));
            File.WriteAllText(Path.Combine(directory, "script.js"), "// synthetic, never executed");
        }
        var local = Path.Combine(profile, "Local Extension Settings", ExtensionId);
        Directory.CreateDirectory(local);
        File.WriteAllBytes(Path.Combine(local, "opaque-test.bin"), [0, 255, 128, 13, 10, 0, 5]);
        File.WriteAllBytes(Path.Combine(profile, "Sessions", "Session_9"), BraveSessionDecoderTests.Fixture("Session.empty-v3.bin"));
        File.WriteAllBytes(Path.Combine(profile, "Sessions", "Tabs_10"), [0, 255, 1]);
        File.Copy(Path.Combine(Fixtures, "Passwords", "LoginData.v43.linux.sqlite"), Path.Combine(profile, "Login Data"));
        File.Copy(Path.Combine(Fixtures, "Affiliations", "Affiliation.v7.synthetic.sqlite"),
            Path.Combine(profile, BraveAffiliationSnapshot.DatabaseFileName));
    }

    public enum PasswordMode { None, Protected, Raw, CsvLf, CsvCrLf }

    public static TheoryData<string, string[], bool, string, bool, PasswordMode> Cases => new()
    {
        { "v1-bookmarks-plain", ["bookmarks"], false, "balanced", false, PasswordMode.None },
        { "v1-bookmarks-encrypted-none", ["bookmarks"], true, "none", false, PasswordMode.None },
        { "v2-settings-plain", ["settings"], false, "balanced", false, PasswordMode.None },
        { "v2-bookmarks-settings-encrypted", ["bookmarks", "settings"], true, "high", false, PasswordMode.None },
        { "v3-extensions-encrypted", ["extensions"], true, "fast", false, PasswordMode.None },
        { "v4-sessions-plain", ["sessions"], false, "balanced", false, PasswordMode.None },
        { "v4-sessions-native-encrypted", ["sessions"], true, "balanced", true, PasswordMode.None },
        { "v5-tabmanagerplus-encrypted", ["tabmanagerplus"], true, "balanced", false, PasswordMode.None },
        { "v5-all-but-passwords-plain", ["bookmarks", "settings", "extensions", "sessions", "tabmanagerplus"], false, "balanced", true, PasswordMode.None },
        { "v6-passwords-protected", ["passwords"], true, "balanced", false, PasswordMode.Protected },
        { "v6-all-protected", ["bookmarks", "settings", "extensions", "sessions", "tabmanagerplus", "passwords"], true, "balanced", true, PasswordMode.Protected },
        { "v7-passwords-raw", ["passwords"], true, "balanced", false, PasswordMode.Raw },
        { "v8-passwords-csv-plain-lf", ["passwords"], false, "balanced", false, PasswordMode.CsvLf },
        { "v8-all-csv-encrypted-crlf", ["bookmarks", "settings", "extensions", "sessions", "tabmanagerplus", "passwords"], true, "none", false, PasswordMode.CsvCrLf },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task ArchiveMatchesApprovedSnapshot(string name, string[] categories, bool encrypted, string compression,
        bool nativeSessions, PasswordMode mode)
    {
        if (mode == PasswordMode.Raw)
        {
            // An unreadable database in the second profile makes portable capture fail, offering raw preservation.
            var profile = _scope[1].Profiles[0].ProfileDirectory;
            File.WriteAllBytes(Path.Combine(profile, "Login Data"), "synthetic-corrupt-password-file"u8.ToArray());
            File.WriteAllBytes(Path.Combine(profile, "Login Data-journal"), "synthetic-journal"u8.ToArray());
        }
        var password = encrypted ? ArchivePassword : null;
        var result = await BraveArchiveBackup.CreateAsync(_scope, categories, Destination, password, compression,
            _scope.Select(item => item.Installation.UserDataDirectory).ToArray(), "characterization",
            _ => Task.FromResult(true), null, CancellationToken.None,
            new ExtensionBackupOptions { ObserveBrowserState = () => ProcessPresence.Stopped, ConfirmUnencryptedData = _ => Task.FromResult(true) },
            new SessionBackupOptions { IncludeNativeFiles = nativeSessions, ConfirmUnencryptedNativeFiles = _ => Task.FromResult(true) },
            new TabManagerPlusBackupOptions { ObserveBrowserState = () => ProcessPresence.Stopped, ConfirmUnencryptedData = _ => Task.FromResult(true) },
            PasswordOptions(mode));

        var normalizer = new Normalizer(_root);
        var text = new StringBuilder();
        text.Append("case: ").Append(name).Append('\n');
        text.Append("encrypted: ").Append(encrypted ? "yes" : "no").Append('\n');
        var bytes = File.ReadAllBytes(Destination);
        var entries = ReadEntries(bytes, password);
        // Text payloads that embed archive GUIDs or timestamps are described by the hash of their normalized text.
        // manifest.json embeds those run-specific hashes; its content is captured in the manifest section instead.
        var described = entries.Select(entry => (entry.Name, Description: entry.Name == "manifest.json"
            ? "(see manifest section)" : normalizer.Describe(entry.Content))).ToList();
        var normalized = described.Where(entry => entry.Description.StartsWith("normalized", StringComparison.Ordinal))
            .ToDictionary(entry => entry.Name, entry => entry.Description);
        using (var input = new MemoryStream(bytes))
        {
            var manifest = BraveSettingsBackup.ValidateArchive(input, password);
            manifest = manifest with
            {
                Installations = manifest.Installations.Select(installation => installation with
                {
                    Profiles = installation.Profiles.Select(profile => profile with
                    {
                        Categories = profile.Categories.Select(category => category with
                        {
                            Files = category.Files.Select(file => normalized.TryGetValue(file.Path, out var description)
                                ? file with { Length = -1, Sha256 = description } : file).ToArray()
                        }).ToArray()
                    }).ToArray()
                }).ToArray()
            };
            text.Append("\n## manifest\n").Append(normalizer.Text(JsonSerializer.Serialize(manifest, ArchiveManifest.JsonOptions))).Append('\n');
        }
        text.Append("\n## entries (order, name, length sha256 | normalized sha256)\n");
        foreach (var (entryName, description) in described)
            text.Append(normalizer.Text(entryName)).Append(' ').Append(description).Append('\n');
        text.Append("\n## report\n").Append(normalizer.Text(result.Report)).Append('\n');
        text.Append("\n## summaries\n");
        foreach (var (label, value) in new[] { ("settings", result.SettingsSummary), ("extensions", result.ExtensionsSummary),
                     ("sessions", result.SessionsSummary), ("tabmanagerplus", result.TabManagerPlusSummary), ("passwords", result.PasswordsSummary) })
            text.Append(label).Append(": ").Append(normalizer.Text(value)).Append('\n');
        text.Append("\n## validator verdicts for tampered copies\n");
        foreach (var (label, tampered) in Tamperings(entries))
            text.Append(label).Append(": ").Append(normalizer.Text(Verdict(Rebuild(tampered, password), password))).Append('\n');
        if (encrypted)
            text.Append("wrong-password: ").Append(normalizer.Text(Verdict(bytes, "wrong-" + ArchivePassword))).Append('\n');

        AssertSnapshot(name, text.ToString());
    }

    private PasswordBackupOptions? PasswordOptions(PasswordMode mode)
    {
        if (mode == PasswordMode.None) return null;
        PasswordKeyMaterial Unlock(BraveProfileInfo _, ReadOnlyMemory<byte> __, CancellationToken ___)
        {
            using var vector = JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures, "Passwords", "Crypto.synthetic.json")));
            return new PasswordKeyMaterial(PasswordEncryptionProvider.LinuxKeyringV11,
                Convert.FromHexString(vector.RootElement.GetProperty("linuxKeyHex").GetString()!));
        }
        var csv = mode is PasswordMode.CsvLf or PasswordMode.CsvCrLf;
        return new PasswordBackupOptions
        {
            ProtectPasswords = !csv,
            CsvLineEnding = mode switch
            {
                PasswordMode.CsvLf => PasswordCsvLineEnding.LinuxLf,
                PasswordMode.CsvCrLf => PasswordCsvLineEnding.WindowsCrLf,
                _ => null
            },
            ConfirmCsvArchiveSave = csv ? (_, _) => Task.FromResult(true) : null,
            ChooseRawPreservation = mode == PasswordMode.Raw ? (_, _) => Task.FromResult(true) : null,
            GetProvider = (_, _) => PasswordEncryptionProvider.LinuxKeyringV11,
            ObserveBrowserState = () => ProcessPresence.Stopped,
            Unlock = Unlock
        };
    }

    /// <summary>Fixed tampering cases; each must keep the validator's current verdict (accepted or exact error).</summary>
    private static IEnumerable<(string, List<(string Name, byte[] Content)>)> Tamperings(List<(string Name, byte[] Content)> entries)
    {
        var manifestIndex = entries.FindIndex(entry => entry.Name == "manifest.json");
        var payloadIndex = entries.FindIndex(entry => entry.Name != "manifest.json" && entry.Content.Length > 0);
        List<(string, byte[])> Copy() => entries.Select(entry => (entry.Name, entry.Content.ToArray())).ToList();
        List<(string, byte[])> EditManifest(Action<Dictionary<string, JsonElement>, JsonSerializerOptions, Dictionary<string, object?>> edit)
        {
            var copy = Copy();
            var manifest = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(copy[manifestIndex].Item2)!;
            var changes = new Dictionary<string, object?>();
            edit(manifest, ArchiveManifest.JsonOptions, changes);
            var merged = manifest.ToDictionary(pair => pair.Key, pair => changes.TryGetValue(pair.Key, out var value) ? value : pair.Value);
            copy[manifestIndex] = (copy[manifestIndex].Item1, JsonSerializer.SerializeToUtf8Bytes(merged, ArchiveManifest.JsonOptions));
            return copy;
        }

        yield return ("untouched-rebuild", Copy());
        if (payloadIndex >= 0)
        {
            var flipped = Copy();
            flipped[payloadIndex].Item2[0] ^= 0x01;
            yield return ("payload-byte-flipped", flipped);
            var removed = Copy();
            removed.RemoveAt(payloadIndex);
            yield return ("payload-entry-removed", removed);
        }
        var extra = Copy();
        extra.Add(("unreferenced.bin", [1, 2, 3]));
        yield return ("unreferenced-entry-added", extra);
        yield return ("format-version-incremented", EditManifest((manifest, _, changes) =>
            changes["formatVersion"] = manifest["formatVersion"].GetInt32() + 1));
        yield return ("format-version-decremented", EditManifest((manifest, _, changes) =>
            changes["formatVersion"] = manifest["formatVersion"].GetInt32() - 1));
        yield return ("capability-unknown-added", EditManifest((manifest, _, changes) =>
            changes["requiredCapabilities"] = manifest["requiredCapabilities"].EnumerateArray().Select(item => item.GetString()).Append("unknown-v1").ToArray()));
        yield return ("capabilities-reversed", EditManifest((manifest, _, changes) =>
            changes["requiredCapabilities"] = manifest["requiredCapabilities"].EnumerateArray().Select(item => item.GetString()).Reverse().ToArray()));
        yield return ("capabilities-emptied", EditManifest((_, _, changes) => changes["requiredCapabilities"] = Array.Empty<string>()));
    }

    private static List<(string Name, byte[] Content)> ReadEntries(byte[] archive, string? password)
    {
        using var input = new MemoryStream(archive);
        using var decrypted = password is null ? null : ArchiveEncryption.OpenReader(input, password);
        using var zip = new ZipArchive(decrypted ?? input, ZipArchiveMode.Read);
        return zip.Entries.Select(entry =>
        {
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return (entry.FullName, buffer.ToArray());
        }).ToList();
    }

    private static byte[] Rebuild(List<(string Name, byte[] Content)> entries, string? password)
    {
        using var output = new MemoryStream();
        using (var encrypted = password is null ? null : ArchiveEncryption.CreateWriter(output, password))
        using (var zip = new ZipArchive(encrypted ?? output, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in entries)
            {
                using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                stream.Write(content);
            }
        return output.ToArray();
    }

    private static string Verdict(byte[] archive, string? password)
    {
        try
        {
            using var input = new MemoryStream(archive);
            BraveSettingsBackup.ValidateArchive(input, password);
            return "accepted";
        }
        catch (Exception error)
        {
            return error.GetType().Name + ": " + error.Message;
        }
    }

    private static void AssertSnapshot(string name, string actual, [CallerFilePath] string source = "")
    {
        var path = Path.Combine(Path.GetDirectoryName(source)!, "Snapshots", name + ".txt");
        if (Environment.GetEnvironmentVariable("BRAVEBACKUP_UPDATE_SNAPSHOTS") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, actual, new UTF8Encoding(false));
            return;
        }
        Assert.True(File.Exists(path), $"Missing approved snapshot {path}. Run with BRAVEBACKUP_UPDATE_SNAPSHOTS=1 and review it.");
        Assert.Equal(File.ReadAllText(path).Replace("\r\n", "\n"), actual);
    }

    /// <summary>Replaces run-specific values with stable placeholders, numbering GUIDs by first appearance.</summary>
    private sealed partial class Normalizer(string root)
    {
        private readonly Dictionary<string, string> _guids = new(StringComparer.OrdinalIgnoreCase);
        private static readonly UTF8Encoding Strict = new(false, true);

        /// <summary>"length sha256" for stable content, or "normalized sha256-of-normalized-text" for text with run-specific values.</summary>
        public string Describe(byte[] content)
        {
            string? decoded = null;
            try { decoded = Strict.GetString(content); } catch (DecoderFallbackException) { }
            if (decoded is not null)
            {
                var stable = Values(decoded);
                if (stable != decoded)
                    return "normalized " + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(stable)));
            }
            return content.Length + " " + Convert.ToHexStringLower(SHA256.HashData(content));
        }

        /// <summary>Normalizes text written into the snapshot (also line endings, archive size and durations).</summary>
        public string Text(string value)
        {
            value = Values(value).Replace("\r\n", "\n");
            value = BytesPattern().Replace(value, "Bytes: {bytes}");
            return DurationPattern().Replace(value, "{duration}");
        }

        /// <summary>Replaces only run-specific values (root path, GUIDs, timestamps); payload bytes otherwise stay exact.</summary>
        private string Values(string value)
        {
            value = value.Replace(root, "{root}", StringComparison.Ordinal);
            value = GuidPattern().Replace(value, match =>
            {
                var key = match.Value.Replace("-", "");
                if (!_guids.TryGetValue(key, out var placeholder)) _guids[key] = placeholder = "{guid" + (_guids.Count + 1) + "}";
                return placeholder;
            });
            return TimestampPattern().Replace(value, "{timestamp}");
        }

        [GeneratedRegex(@"\b[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}\b")]
        private static partial Regex GuidPattern();

        [GeneratedRegex(@"\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}(\.\d+)?(Z|[+-]\d{2}:\d{2})?")]
        private static partial Regex TimestampPattern();

        [GeneratedRegex(@"Bytes: \d+")]
        private static partial Regex BytesPattern();

        [GeneratedRegex(@"\b\d+(\.\d+)?\s?(ms|s)\b")]
        private static partial Regex DurationPattern();
    }
}
