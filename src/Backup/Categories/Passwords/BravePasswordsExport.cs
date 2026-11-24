using System.Security.Cryptography;
using System.Text;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Passwords.Csv;
using BraveBackup.Backup.Restore;
using BraveBackup.Core.Archive;
using BraveBackup.Core.Portable;
using BraveBackup.Core.Security;
using BraveBackup.Platform.Files;
using BraveBackup.Platform.Host;

namespace BraveBackup.Backup.Categories.Passwords;

/// <summary>Counts of what a passwords export wrote or left out; never contains credential values.</summary>
public sealed record PasswordsExportSummary(string Destination, int Rows, int WithoutPassword, int Duplicates, int ExtraNotesDropped);

/// <summary>
/// Turns a profile's protected portable password backup into the plain CSV that Brave's own password import reads
/// (<c>name,url,username,password,note</c>). Brave's password database is encrypted with a key tied to the destination machine and profile, so the
/// credentials are imported by the browser, never written into <c>Login Data</c> by this application. The save needs the same fresh plaintext warning
/// and confirmation as every other CSV export (AGENTS.md rule 10), and nothing is written without it.
/// </summary>
public static class BravePasswordsExport
{
    public const string CategoryId = "passwords";

    /// <summary>True when the profile's backup holds the protected portable password payload (not CSV or raw preservation).</summary>
    public static bool HasPayload(ArchiveProfile profile) =>
        profile.Categories.Any(c => c.Id == CategoryId && c.Version == 1 && c.Files.Any(f => f.Role == "portable-passwords"));

    /// <summary>
    /// Reads the verified portable payload and saves one CSV row per distinct login to <paramref name="destination"/> (a new or replaceable <c>.csv</c> outside
    /// browser data) after <paramref name="confirmPlaintextSave"/> approves the warning for that exact destination.
    /// </summary>
    public static async Task<PasswordsExportSummary> ExportAsync(string archivePath, string? archivePassword, Guid sourceProfileId, string destination,
        Func<PasswordCsvExportWarning, CancellationToken, Task<bool>> confirmPlaintextSave, CancellationToken token = default)
    {
        var inspection = BraveArchiveInspection.Read(archivePath, archivePassword, token);
        var manifest = inspection.Manifest ?? throw new InvalidDataException("Unlock the archive first.");
        var bytes = ReadPayload(inspection.SourcePath, archivePassword, manifest, sourceProfileId, token);
        PortablePasswordDocument? document = null; var owned = new List<SensitiveUtf8>();
        try
        {
            document = PasswordPayloadFormat.Decode(bytes, token);
            var rows = new List<PasswordCsvRow>(); var seen = new HashSet<string>(StringComparer.Ordinal);
            int missing = 0, duplicates = 0, notes = 0;
            foreach (var login in document.Stores.SelectMany(s => s.Logins))
            {
                token.ThrowIfCancellationRequested();
                if (login.Password.Utf8.IsEmpty) { missing++; continue; }
                var url = login.Origin.Length > 0 ? login.Origin : login.Realm;
                var key = url + "\n" + (login.Username ?? "") + "\n" + Convert.ToHexString(SHA256.HashData(login.Password.Utf8.Span));
                if (!seen.Add(key)) { duplicates++; continue; }
                var note = login.Notes.FirstOrDefault(n => n.Name.Length == 0);        // Chromium's single note is the unnamed one
                notes += login.Notes.Count - (note is null ? 0 : 1);
                var empty = new SensitiveUtf8(ReadOnlySpan<byte>.Empty); owned.Add(empty);
                rows.Add(new PasswordCsvRow(Label(login, url), url, login.Username, login.Password, note?.Value ?? empty));
            }
            var result = await PasswordCsvFileExport.SaveAsync(rows, HostEnvironment.IsWindows ? PasswordCsvLineEnding.WindowsCrLf : PasswordCsvLineEnding.LinuxLf,
                destination, csvExplicitlyChosen: true, protectedDirectories: [], verifySources: () => { }, confirmPlaintextSave, token);
            return new(result.Destination, result.RowCount, missing, duplicates, notes);
        }
        finally { foreach (var value in owned) value.Dispose(); document?.Dispose(); CryptographicOperations.ZeroMemory(bytes); }
    }

    private static string Label(PortablePasswordLogin login, string url)
    {
        if (!string.IsNullOrWhiteSpace(login.DisplayName)) return login.DisplayName!;
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : url;
    }

    private static byte[] ReadPayload(string sourcePath, string? password, ArchiveManifest manifest, Guid sourceProfileId, CancellationToken token)
    {
        using var source = SnapshotFileAccess.OpenRead(sourcePath);
        return BraveArchivePayload.Read(source, password, manifest, sourceProfileId, CategoryId, 1, "portable-passwords",
            PasswordPayloadFormat.MaximumBytes, "portable passwords", token);
    }
}
