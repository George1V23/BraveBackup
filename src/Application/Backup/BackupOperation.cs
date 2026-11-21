using System.Security.Cryptography;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Extensions;
using BraveBackup.Backup.Categories.Passwords.Capture;
using BraveBackup.Backup.Categories.Passwords.Crypto;
using BraveBackup.Backup.Categories.Passwords.Csv;
using BraveBackup.Backup.Categories.Sessions;
using BraveBackup.Backup.Categories.TabManagerPlus;
using BraveBackup.Backup.Discovery;
using BraveBackup.Core.Portable;
using BraveBackup.Platform.Host;
using BraveBackup.Platform.Processes;

namespace BraveBackup.Application.Backup;

/// <summary>
/// Per-operation confirmations a host supplies. A missing callback means "declined" for the unencrypted-data and overwrite questions
/// and blocks password CSV saving; no approval is cached between operations. Callbacks run on the archive worker, so a host must
/// dispatch its own UI.
/// </summary>
public sealed record BackupConsents
{
    /// <summary>Replace an existing archive at the path.</summary>
    public Func<string, Task<bool>>? ConfirmOverwrite { get; init; }
    /// <summary>Save raw extension data without archive encryption.</summary>
    public Func<string, Task<bool>>? ConfirmUnencryptedExtensionData { get; init; }
    /// <summary>Save native session files without archive encryption.</summary>
    public Func<string, Task<bool>>? ConfirmUnencryptedNativeSessions { get; init; }
    /// <summary>Save TabManagerPlus saved windows without archive encryption.</summary>
    public Func<string, Task<bool>>? ConfirmUnencryptedTabManagerPlus { get; init; }
    /// <summary>Fresh raw-or-cancel choice when portable password capture fails.</summary>
    public Func<PasswordRawFallbackWarning, CancellationToken, Task<bool>>? ConfirmRawPasswordPreservation { get; init; }
    /// <summary>Fresh destination-specific approval for plaintext password CSV entries.</summary>
    public Func<PasswordCsvArchiveWarning, CancellationToken, Task<bool>>? ConfirmPasswordCsvArchiveSave { get; init; }
}

/// <summary>How passwords are included: protected (default) or explicit plaintext CSV, with the provider and optional host adapters.</summary>
public sealed record BackupPasswordChoice(bool Protect, PasswordEncryptionProvider Provider, Func<ProcessPresence>? ObserveBrowserState,
    Func<BraveProfileInfo, ReadOnlyMemory<byte>, CancellationToken, PasswordKeyMaterial>? Unlock);

/// <summary>An immutable, frozen description of one archive creation. Secrets are held only for the duration of the call.</summary>
/// <param name="Selections">Installations with their selected profiles.</param>
/// <param name="Categories">Category identifiers to capture.</param>
/// <param name="IncludeNativeSessions">Also store native session files (only meaningful with sessions).</param>
/// <param name="Destination">The <c>.bravebackup</c> output file.</param>
/// <param name="Password">Archive encryption password, or null for an unencrypted archive.</param>
/// <param name="Compression">One of none, fast, balanced or high.</param>
/// <param name="ProtectedRoots">Browser data directories the output must stay out of.</param>
/// <param name="ApplicationVersion">Recorded in the archive.</param>
/// <param name="Passwords">Required when the passwords category is selected.</param>
/// <param name="ObserveBrowserState">Process observer for the categories that require a closed browser; null uses the host.</param>
public sealed record BackupRequest(IReadOnlyList<BraveBackupSelection> Selections, IReadOnlyList<string> Categories, bool IncludeNativeSessions,
    string Destination, string? Password, string Compression, IReadOnlyList<string> ProtectedRoots, string ApplicationVersion,
    BackupPasswordChoice? Passwords, Func<ProcessPresence>? ObserveBrowserState);

/// <summary>How an archive creation ended.</summary>
public enum BackupOutcomeKind { Succeeded, Cancelled, Failed }

/// <summary>The result of an archive creation: user-facing text without credentials, bookmark contents or profile names.</summary>
/// <param name="Destination">The published archive path; null unless the backup succeeded.</param>
public sealed record BackupOutcome(BackupOutcomeKind Kind, string Message, string Report, string? Destination);

/// <summary>Creates a verified archive and turns the result, cancellation or an expected failure into a <see cref="BackupOutcome"/>.</summary>
public static class BackupOperation
{
    /// <summary>
    /// Runs the archive writer for the frozen <paramref name="request"/>. Expected failures (I/O, access, authentication, invalid data) and
    /// cancellation become outcomes; unexpected exceptions propagate. The caller clears its own secret fields afterwards.
    /// </summary>
    public static async Task<BackupOutcome> RunAsync(BackupRequest request, BackupConsents consents, IProgress<BackupProgress>? progress,
        CancellationToken token)
    {
        var start = DateTimeOffset.UtcNow;
        var requestedProfiles = request.Selections.Sum(item => item.Profiles.Count);
        var passwordOptions = request.Categories.Contains("passwords") && request.Passwords is { } passwords
            ? new PasswordBackupOptions
            {
                ProtectPasswords = passwords.Protect,
                ConfirmCsvArchiveSave = consents.ConfirmPasswordCsvArchiveSave,
                CsvLineEnding = HostEnvironment.IsWindows ? PasswordCsvLineEnding.WindowsCrLf : PasswordCsvLineEnding.LinuxLf,
                GetProvider = (_, _) => passwords.Provider,
                ObserveBrowserState = passwords.ObserveBrowserState,
                Unlock = passwords.Unlock,
                ChooseRawPreservation = consents.ConfirmRawPasswordPreservation
            }
            : null;
        try
        {
            var result = await BraveArchiveBackup.CreateAsync(request.Selections, request.Categories, request.Destination, request.Password,
                request.Compression, request.ProtectedRoots, request.ApplicationVersion,
                path => consents.ConfirmOverwrite?.Invoke(path) ?? Task.FromResult(false), progress, token,
                new ExtensionBackupOptions
                {
                    ObserveBrowserState = request.ObserveBrowserState,
                    ConfirmUnencryptedData = path => consents.ConfirmUnencryptedExtensionData?.Invoke(path) ?? Task.FromResult(false)
                }, new SessionBackupOptions
                {
                    IncludeNativeFiles = request.IncludeNativeSessions,
                    ConfirmUnencryptedNativeFiles = path => consents.ConfirmUnencryptedNativeSessions?.Invoke(path) ?? Task.FromResult(false)
                }, new TabManagerPlusBackupOptions
                {
                    ObserveBrowserState = request.ObserveBrowserState,
                    ConfirmUnencryptedData = path => consents.ConfirmUnencryptedTabManagerPlus?.Invoke(path) ?? Task.FromResult(false)
                }, passwordOptions);
            var message = $"Backup created and verified: {result.Destination} ({result.Bytes:N0} bytes)";
            if (request.Categories.Contains("settings"))
                message += "\n" + result.SettingsSummary + "\nOnly the supported stored settings are included.";
            if (request.Categories.Contains("extensions"))
                message += "\n" + result.ExtensionsSummary + "\nRaw files were saved; extensions have not been installed or restored.";
            if (request.Categories.Contains("passwords")) message += "\n" + result.PasswordsSummary;
            if (request.Categories.Contains("sessions")) message += "\n" + result.SessionsSummary;
            if (request.Categories.Contains("tabmanagerplus")) message += "\n" + result.TabManagerPlusSummary;
            return new(BackupOutcomeKind.Succeeded, message, result.Report, result.Destination);
        }
        catch (OperationCanceledException)
        {
            return new(BackupOutcomeKind.Cancelled, "Backup cancelled. No new archive was published.",
                FailureReport(start, "Cancelled", "cancelled", requestedProfiles, request.Categories), null);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
                                          InvalidOperationException or CryptographicException or System.Text.Json.JsonException)
        {
            var code = error is BackupOperationException operation ? operation.Code :
                error is UnauthorizedAccessException ? "access-denied" :
                error is CryptographicException ? "authentication-failed" : "backup-failed";
            var message = error is BackupOperationException known
                ? known.Message
                : "Backup could not be completed. Check destination permissions, free disk space and profile availability, then try again.";
            return new(BackupOutcomeKind.Failed, message, FailureReport(start, "Failed", code, requestedProfiles, request.Categories), null);
        }
    }

    private static string FailureReport(DateTimeOffset start, string state, string code, int requestedProfiles, IReadOnlyList<string> categories) =>
        $"Started (UTC): {start:O}\nEnded (UTC): {DateTimeOffset.UtcNow:O}\nStatus: {state}\nError: {code}\nRequested profiles: {requestedProfiles}\nRequested categories: {string.Join(", ", categories)}\nPublished: no";
}
