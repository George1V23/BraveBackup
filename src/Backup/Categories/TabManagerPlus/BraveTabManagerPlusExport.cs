using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Export;
using BraveBackup.Extensions.TabManagerPlus;
using BraveBackup.Platform.Processes;

namespace BraveBackup.Backup.Categories.TabManagerPlus;

/// <summary>What a live-profile Tab Manager Plus export wrote.</summary>
public sealed record TabManagerPlusExportResult(string Path, int Windows, int Tabs, int SkippedWithoutTabs);

/// <summary>
/// Exports a profile's Tab Manager Plus saved windows as the extension's own sessions file (the file its Options → Export writes and Options → Import reads).
/// The profile is only read, with Brave observed stopped and the sources rechecked before the file is created.
/// </summary>
public static class BraveTabManagerPlusExport
{
    /// <param name="profileDirectory">The profile to read (never written).</param>
    /// <param name="destination">A new file outside browser data; an existing file is never replaced.</param>
    /// <param name="protectedDirectories">Browser data roots the destination must stay out of, besides the profile itself.</param>
    public static TabManagerPlusExportResult Export(string profileDirectory, string destination, IEnumerable<string>? protectedDirectories = null,
        Func<ProcessPresence>? observeBrowserState = null, CancellationToken token = default)
    {
        var full = ExportDestinationGuard.Validate(destination, new[] { profileDirectory }.Concat(protectedDirectories ?? []).ToList());
        if (File.Exists(full)) throw new BackupOperationException("export-destination-exists", "The destination file already exists.");
        using var capture = BraveTabManagerPlusCapture.Read(profileDirectory, observeBrowserState, token);
        var bytes = SavedWindowsExport.Build(capture.Data, out var windows, out var skipped);
        if (windows == 0) throw new InvalidDataException("The profile has no saved windows with tabs to export.");
        capture.VerifyUnchanged();
        using (var output = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None)) output.Write(bytes);
        return new(full, windows, capture.Data.Windows.Where(w => w.Tabs.Length > 0).Sum(w => w.Tabs.Length), skipped);
    }
}
