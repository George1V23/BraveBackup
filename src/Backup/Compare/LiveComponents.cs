using System.Globalization;
using System.Text.Json;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Extensions;
using BraveBackup.Backup.Categories.Passwords.Capture;
using BraveBackup.Backup.Categories.Sessions;
using BraveBackup.Backup.Categories.Settings;
using BraveBackup.Backup.Categories.TabManagerPlus;
using BraveBackup.Backup.Discovery;
using BraveBackup.Platform.Files;
using BraveBackup.Platform.Processes;

namespace BraveBackup.Backup.Compare;

/// <summary>What reading one component produced: its items (null when it could not be read), a short text for the Summary column and, for Settings, the staged payload.</summary>
internal sealed record ComponentRead(CompareNode? Leaves, string Summary, StagedFile? Staged = null)
{
    /// <summary>A component that was not read; <paramref name="reason"/> says why in a few words.</summary>
    public static ComponentRead NotRead(string reason) => new(null, reason);
}

/// <summary>
/// Reads the components of an installed Brave profile that Sync &amp; Merge compares besides Bookmarks. It only reads: Settings, Extensions and Sessions can be
/// read while Brave runs; Tab Manager Plus and Passwords need Brave closed, as for a backup, and are reported as "close Brave to read" otherwise.
/// Saved passwords are only read as site and user name; the encrypted values are never decoded here.
/// </summary>
internal static class LiveComponents
{
    /// <summary>Reads one component of a profile, or reports why it was not read. Never throws for unreadable data.</summary>
    public static ComponentRead Read(string category, BraveProfileInfo profile, CompareWorkspace workspace, Func<ProcessPresence>? observe)
    {
        try
        {
            return category switch
            {
                "settings" => Settings(profile, workspace),
                "extensions" => Extensions(profile),
                "sessions" => Sessions(profile),
                "tabmanagerplus" => Stopped(observe) ? TabManagerPlus(profile, observe) : ComponentRead.NotRead("close Brave to read"),
                "passwords" => Stopped(observe) ? Passwords(profile, observe) : ComponentRead.NotRead("close Brave to read"),
                _ => ComponentRead.NotRead("not compared")
            };
        }
        catch (Exception error) when (error is BackupOperationException or IOException or UnauthorizedAccessException or InvalidDataException or JsonException or FormatException)
        {
            return ComponentRead.NotRead("unreadable"); // the exceptions carry no file content, and nothing from them is shown
        }
    }

    private static bool Stopped(Func<ProcessPresence>? observe) => (observe ?? (() => ProcessPresenceProbe.Observe(["brave"])))() == ProcessPresence.Stopped;

    private static ComponentRead Settings(BraveProfileInfo profile, CompareWorkspace workspace)
    {
        var payload = BraveSettingsBackup.Capture(profile.ProfileDirectory);
        var leaves = ComponentLeaves.Settings(BraveSettingsBackup.ParsePayload(payload, CancellationToken.None));
        return new(leaves, ComponentLeaves.Describe("settings", leaves), workspace.StageBytes(payload, "Settings"));
    }

    private static ComponentRead Extensions(BraveProfileInfo profile)
    {
        var installed = BraveExtensionsExport.Read(profile.ProfileDirectory, out _);
        var leaves = ComponentLeaves.Extensions(installed.Select(e => (e.Id, e.Name, e.Version)));
        return new(leaves, ComponentLeaves.Describe("extensions", leaves));
    }

    // The newest persisted modern session file, decoded like a backup does (without keeping the raw file).
    private static ComponentRead Sessions(BraveProfileInfo profile)
    {
        var folder = Path.Combine(profile.ProfileDirectory, "Sessions");
        if (!Directory.Exists(folder)) return ComponentRead.NotRead("no saved session");
        var newest = Directory.EnumerateFiles(folder, "Session_*").Select(Path.GetFileName)
            .Where(name => name is not null && BraveSessionBackup.ModernName(name, true))
            .OrderByDescending(name => long.Parse(name![8..], CultureInfo.InvariantCulture)).FirstOrDefault();
        if (newest is null) return ComponentRead.NotRead("no saved session");
        using var stream = new FileStream(Path.Combine(folder, newest), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > 64L * 1024 * 1024) return ComponentRead.NotRead("too large");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        var session = BraveSessionDecoder.Decode(bytes, "Sessions/" + newest, DateTimeOffset.UtcNow, false, CancellationToken.None);
        var leaves = ComponentLeaves.Sessions(session);
        return new(leaves, ComponentLeaves.Describe("sessions", leaves));
    }

    private static ComponentRead TabManagerPlus(BraveProfileInfo profile, Func<ProcessPresence>? observe)
    {
        using var capture = BraveTabManagerPlusCapture.Read(profile.ProfileDirectory, observe);
        var leaves = ComponentLeaves.SavedWindows(capture.Data);
        return new(leaves, ComponentLeaves.Describe("tabmanagerplus", leaves));
    }

    private static ComponentRead Passwords(BraveProfileInfo profile, Func<ProcessPresence>? observe)
    {
        using var snapshot = BravePasswordSnapshot.Read(profile.ProfileDirectory, observe);
        var leaves = ComponentLeaves.Passwords(snapshot.Databases.Values.SelectMany(db => db.Rows).Select(row => (row.Origin, row.Username)));
        return new(leaves, ComponentLeaves.Describe("passwords", leaves));
    }
}
