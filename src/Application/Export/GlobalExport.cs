using BraveBackup.Backup.Categories.Extensions;
using BraveBackup.Backup.Categories.TabManagerPlus;
using BraveBackup.Backup.Discovery;
using BraveBackup.Backup.Export;
using BraveBackup.Platform.Processes;

namespace BraveBackup.Application.Export;

/// <summary>What the global Export page can write for each chosen profile.</summary>
[Flags]
public enum GlobalExportKinds
{
    None = 0,
    BookmarksHtml = 1,
    BookmarksJson = 2,
    ExtensionsList = 4,
    TabManagerPlus = 8
}

/// <summary>One profile of one installation chosen for the global export.</summary>
public sealed record GlobalExportProfile(BraveAppInfo Installation, BraveProfileInfo Profile, string InstallationName);

public enum GlobalExportOutcome { Saved, Skipped, Failed }

/// <summary>One profile and kind result, free of file contents; <see cref="Detail"/> is the saved path or a plain reason.</summary>
public sealed record GlobalExportLine(string Installation, string Profile, GlobalExportKinds Kind, GlobalExportOutcome Outcome, string Detail);

/// <summary>
/// Writes the chosen exports for many profiles across installations into one folder, one file per profile and kind, named
/// <c>&lt;installation&gt;_&lt;profile folder&gt;_&lt;kind&gt;.&lt;ext&gt;</c>. Profiles are only read; an existing file is never replaced (it is reported as skipped); one failing
/// item does not stop the others. Password CSV is not offered here because every file needs its own plaintext confirmation (Export tab).
/// </summary>
public static class GlobalExport
{
    public static IReadOnlyList<GlobalExportLine> Run(IReadOnlyList<GlobalExportProfile> profiles, GlobalExportKinds kinds, string folder,
        Func<ProcessPresence>? observeBrowserState = null, IProgress<string>? progress = null, CancellationToken token = default)
    {
        if (profiles.Count == 0 || kinds == GlobalExportKinds.None) throw new InvalidDataException("Choose at least one profile and one kind of export.");
        var protectedRoots = profiles.Select(p => p.Installation.UserDataDirectory).Distinct().ToList();
        var root = ExportDestinationGuard.Validate(Path.Combine(folder, ".bravebackup-check"), protectedRoots); // folder must be outside browser data
        Directory.CreateDirectory(Path.GetDirectoryName(root)!);
        var lines = new List<GlobalExportLine>(); var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in profiles)
        {
            var profileDir = Path.GetFileName(Path.TrimEndingDirectorySeparator(item.Profile.ProfileDirectory));
            string Name(string kind, string extension)
            {
                // Two chosen profiles can share names (same channel, same folder name); number the later one instead of skipping it.
                var stem = $"{Safe(item.InstallationName)}_{Safe(profileDir)}_{kind}"; var path = Path.Combine(folder, $"{stem}.{extension}");
                for (var n = 2; !used.Add(path); n++) path = Path.Combine(folder, $"{stem}_{n}.{extension}");
                return path;
            }
            foreach (var kind in Enum.GetValues<GlobalExportKinds>().Where(k => k != GlobalExportKinds.None && kinds.HasFlag(k)))
            {
                token.ThrowIfCancellationRequested();
                progress?.Report($"{item.InstallationName} › {item.Profile.ProfileName}");
                lines.Add(One(item, kind, kind switch
                {
                    GlobalExportKinds.BookmarksHtml => Name("bookmarks", "html"),
                    GlobalExportKinds.BookmarksJson => Name("bookmarks", "json"),
                    GlobalExportKinds.ExtensionsList => Name("extensions", "txt"),
                    _ => Name("tab-manager-plus", "json")
                }, protectedRoots, observeBrowserState, token));
            }
        }
        return lines;
    }

    private static GlobalExportLine One(GlobalExportProfile item, GlobalExportKinds kind, string path, List<string> protectedRoots,
        Func<ProcessPresence>? observe, CancellationToken token)
    {
        GlobalExportLine Line(GlobalExportOutcome outcome, string detail) => new(item.InstallationName, item.Profile.ProfileName, kind, outcome, detail);
        if (File.Exists(path)) return Line(GlobalExportOutcome.Skipped, "A file with this name already exists and was left alone.");
        try
        {
            switch (kind)
            {
                case GlobalExportKinds.BookmarksHtml or GlobalExportKinds.BookmarksJson:
                    if (!File.Exists(item.Profile.BookmarksPath)) return Line(GlobalExportOutcome.Skipped, "The profile has no Bookmarks file.");
                    BookmarkExport.ExportAsync(item.Profile, path, kind == GlobalExportKinds.BookmarksHtml ? BookmarkExportFormat.BrowserHtml : BookmarkExportFormat.Json, protectedRoots)
                        .GetAwaiter().GetResult();
                    break;
                case GlobalExportKinds.ExtensionsList:
                    var list = BraveExtensionsExport.Read(item.Profile.ProfileDirectory, out var skipped);
                    if (list.Count == 0) return Line(GlobalExportOutcome.Skipped, "No installed extensions.");
                    BraveExtensionsExport.WriteList(list, skipped, item.Profile.ProfileDirectory, path, protectedRoots);
                    break;
                default:
                    BraveTabManagerPlusExport.Export(item.Profile.ProfileDirectory, path, protectedRoots, observe, token);
                    break;
            }
            return Line(GlobalExportOutcome.Saved, path);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // Own messages (Close Brave…, no saved windows…) are content-free; anything else is summarized.
            return Line(GlobalExportOutcome.Failed,
                error is InvalidDataException or BraveBackup.Backup.Archive.BackupOperationException ? error.Message
                : error is InvalidOperationException ? "The destination must be outside Brave's data folders." : "Could not be exported.");
        }
    }

    private static string Safe(string name)
    {
        var clean = new string(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' ? c : '_').ToArray()).Trim('_', '.');
        return clean.Length == 0 ? "item" : clean[..Math.Min(clean.Length, 40)];
    }
}
