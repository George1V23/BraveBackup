using BraveBackup.Backup.Archive;
using BraveBackup.Core.Restore;
using BraveBackup.Backup.Categories.Extensions;
using BraveBackup.Backup.Categories.Passwords.Restore;
using BraveBackup.Backup.Categories.Sessions;
using BraveBackup.Backup.Categories.TabManagerPlus;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace BraveBackup.UI.ViewModels;

/// <summary>
/// The destination-specific checks behind Recheck: each reads the real destination profile (read-only) and returns the selection the restore
/// will be bound to, or a plain explanation of why the category cannot be restored there.
/// </summary>
internal static class RestoreCategoryChecks
{
    internal sealed record PasswordCheck(string Description, PasswordRestoreSelection? Target)
    {
        internal static PasswordCheck Empty { get; } = new(string.Empty, null);
    }

    internal static PasswordCheck CheckPasswords(string path, PasswordRestoreChallenge? challenge, bool compatible, CancellationToken token)
    {
        if (challenge is null || !compatible) return PasswordCheck.Empty;
        try
        {
            return new("Verified the destination Secret Service v11 provider.", BravePasswordRestoreTarget.Review(path, challenge, token));
        }
        catch (BackupOperationException error) when (error.Code is "restore-password-destination" or "passwords-key-unlock-failed" or "passwords-stage-unsupported")
        {
            return new(error.Message, null);
        }
        catch (Exception error) when (error is BackupOperationException or IOException or UnauthorizedAccessException
            or InvalidDataException or System.Text.Json.JsonException)
        {
            return new("The destination password store or verification login could not be validated.", null);
        }
    }

    internal sealed record TabManagerPlusCheck(string Description, TabManagerPlusRestoreSelection? Target)
    {
        internal static TabManagerPlusCheck Empty { get; } = new(string.Empty, null);
    }

    internal static TabManagerPlusCheck CheckTabManagerPlus(string profilePath, bool included, bool compatible,
        CancellationToken token)
    {
        if (!included) return TabManagerPlusCheck.Empty;
        if (!compatible)
            return new("Tab Manager Plus restore requires a Linux destination with the same recorded Brave product and version.", null);
        try
        {
            var selection = BraveTabManagerPlusLocalRestore.Review(profilePath, token);
            return new("Tab Manager Plus saved-window restore is available for this destination.", selection);
        }
        catch (Exception error) when (error is BackupOperationException or IOException or UnauthorizedAccessException
            or InvalidDataException or System.Text.Json.JsonException)
        {
            return new("Unable to verify a registered Tab Manager Plus 7.0.0 package and supported Local store.", null);
        }
    }

    internal sealed record SessionCheck(string Description, NativeSessionRestoreSelection? Target)
    {
        internal static SessionCheck Empty { get; } = new(string.Empty, null);
    }

    internal static SessionCheck CheckSessions(string profilePath, ArchivedSessionInventory? sessions, bool compatible,
        CancellationToken token)
    {
        if (sessions is null) return SessionCheck.Empty;
        if (sessions.NativeSource is null)
            return new("This archive contains a portable session only. Native restore requires the archived Session file.", null);
        if (!sessions.CanRestore)
            return new("The archived native Session file exceeds the restore size limit.", null);
        if (!compatible)
            return new("Session restore requires a Linux destination with the same recorded Brave product and version.", null);
        try
        {
            var selection = BraveNativeSessionRestore.Review(profilePath, sessions.NativeSource, token);
            return new("Native Sessions restore is available for this destination.", selection);
        }
        catch (BackupOperationException error)
        {
            return new(error.Message, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or PlatformNotSupportedException)
        {
            return new("Unable to verify a supported existing Session file in the destination.", null);
        }
    }

    internal sealed record ExtensionCheck(string Description, IReadOnlyList<ExtensionLocalRestoreSelection> Targets)
    {
        internal static ExtensionCheck Empty { get; } = new(string.Empty, []);
    }

    internal static ExtensionCheck CompareExtensions(string profilePath, ArchivedExtensionInventory? archived, bool compatible,
        CancellationToken token)
    {
        if (archived is null) return ExtensionCheck.Empty;
        if (archived.Count == 0) return new("The archive contains no extension identities for this profile.", []);
        if (!compatible) return new("Extension comparison requires a Linux destination with the same recorded Brave product and version.", []);
        if (archived.Entries is null) return new("This archive exceeds the limit for extension comparison details.", []);
        try
        {
            var checks = BraveExtensionRestoreAssessment.Check(profilePath, archived.Entries, token);
            var eligible = new Dictionary<string, ExtensionLocalRestoreSelection>(StringComparer.Ordinal);
            long remainingBytes = RestoreSafetyFormat.MaximumBytes;
            foreach (var check in checks)
                if (BraveExtensionLocalRestore.Review(check, profilePath, ref remainingBytes, token) is { } target)
                    eligible.Add(target.Id, target);
            const int displayLimit = 50;
            var matches = checks.Count(check => check.Match == ExtensionRegistrationMatch.PackageMatches);
            var lines = checks.Take(displayLimit).Select(check =>
                $"{check.Archive.Id}  ·  {DescribeRegistration(check)}  ·  Local {check.Archive.LocalStorage}, Sync {check.Archive.SyncStorage}" +
                DescribeLocal(check, eligible.ContainsKey(check.Archive.Id)));
            var summary = $"Archived extensions with matching registered packages: {matches} of {checks.Length}. Local and Sync show archive contents. " +
                          $"Local stores eligible for restore: {eligible.Count}.";
            if (checks.Length > displayLimit) summary += $" Showing the first {displayLimit} identities.";
            return new(summary + "\n" + string.Join("\n", lines), eligible.Values.ToArray());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            return new("Unable to read the destination's extension registration.", []);
        }
    }

    internal static string DescribeLocal(ExtensionRegistrationCheck check, bool eligible)
    {
        if (eligible) return "  ·  Local restore available";
        if (check.Archive.LocalStorage != "present" || check.Match != ExtensionRegistrationMatch.PackageMatches) return string.Empty;
        if (check.Archive.Packages.Length != 1) return "  ·  Archive contains multiple package versions";
        return check.Archive.LocalValidated
            ? "  ·  Destination Local store is missing, unsafe, or exceeds the limit"
            : "  ·  Archived Local store could not be validated";
    }

    internal static string DescribeRegistration(ExtensionRegistrationCheck check) => check.Match switch
    {
        ExtensionRegistrationMatch.ArchiveHasNoPackage => "Archive contains storage only",
        ExtensionRegistrationMatch.RegistrationMissing => "No destination registration",
        ExtensionRegistrationMatch.UnsupportedRegistration => "Registration uses an unsupported location or format",
        ExtensionRegistrationMatch.VersionNotArchived => $"Registered version {check.RegisteredVersion} is absent from the archive",
        ExtensionRegistrationMatch.PackageDiffers => $"Registered version {check.RegisteredVersion} differs from the archived package",
        ExtensionRegistrationMatch.PackageMatches => $"Registered version {check.RegisteredVersion} matches the archived package",
        _ => "Registration or package could not be verified"
    };
}
