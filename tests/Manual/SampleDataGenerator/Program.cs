// Rebuilds the sample backups and exports under tests/Fixtures/SampleBrave from its sample user-data folders, with the application's own writers.
// Run from the repository root: dotnet run --project tests/Manual/SampleDataGenerator
using BraveBackup.Application.Export;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Discovery;

var repo = Path.GetFullPath(args.Length == 1 ? args[0] : Directory.GetCurrentDirectory());
var sample = Path.Combine(repo, "tests", "Fixtures", "SampleBrave");
if (!Directory.Exists(Path.Combine(sample, "Stable"))) throw new ArgumentException("Run from the repository root or pass its absolute path.");
const string Password = "sample-password"; // synthetic; documented in the README

var work = Path.Combine(Path.GetTempPath(), "bravebackup-sample-generator-" + Guid.NewGuid().ToString("N"));
try
{
    CopyDirectory(sample, work, skip: ["Backups", "Exports"]);
    BraveAppInfo App(BraveAppChannel channel) => new(channel, "sample", "sample", Path.Combine(work, channel.ToString()));
    BraveBackupSelection Selection(BraveAppChannel channel)
    {
        var app = App(channel);
        return new BraveBackupSelection(app, BraveProfileFinder.FindProfiles(app)) { SkipMissingCategories = true };
    }

    var backups = Path.Combine(sample, "Backups"); var exports = Path.Combine(sample, "Exports");
    foreach (var folder in new[] { backups, exports }) { if (Directory.Exists(folder)) Directory.Delete(folder, true); Directory.CreateDirectory(folder); }

    await Backup("Stable.bravebackup", BraveAppChannel.Stable, ["bookmarks", "settings"], null);
    // Session comparison cases: Stable/Default and Beta/Default get the synthetic sessions A and B only inside the temporary copy.
    foreach (var (channel, set) in new[] { (BraveAppChannel.Stable, "A"), (BraveAppChannel.Beta, "B") })
    {
        var sessions = Path.Combine(work, channel.ToString(), "Default", "Sessions");
        if (Directory.Exists(sessions)) Directory.Delete(sessions, true);
        CopyDirectory(Path.Combine(repo, "tests", "Fixtures", "SampleBraveSessions", set, "Sessions"), sessions, []);
        await Backup("Sessions-" + set + ".bravebackup", channel, ["sessions"], null);
    }
    await Backup("Beta-protected.bravebackup", BraveAppChannel.Beta, ["bookmarks"], Password);

    foreach (var (channel, name) in new[] { (BraveAppChannel.Stable, "Default"), (BraveAppChannel.Beta, "Default") })
    {
        var profile = BraveProfileFinder.FindProfiles(App(channel)).First(p => p.ProfileName == name);
        var folder = Path.Combine(exports, channel + "-" + name);
        Directory.CreateDirectory(folder);
        await BookmarkExport.ExportAsync(profile, Path.Combine(folder, "Bookmarks.html"), BookmarkExportFormat.BrowserHtml, [work]);
        await BookmarkExport.ExportAsync(profile, Path.Combine(folder, "Bookmarks.json"), BookmarkExportFormat.Json, [work]);
    }
    Console.WriteLine("Wrote " + Directory.GetFiles(backups).Length + " backups and " + Directory.GetFiles(exports, "*", SearchOption.AllDirectories).Length + " export files under " + sample);

    async Task Backup(string name, BraveAppChannel channel, string[] categories, string? password) =>
        await BraveArchiveBackup.CreateAsync([Selection(channel)], categories, Path.Combine(backups, name), password, "balanced", [work], "sample",
            _ => Task.FromResult(true));
}
finally { if (Directory.Exists(work)) Directory.Delete(work, true); }

static void CopyDirectory(string from, string to, string[] skip)
{
    Directory.CreateDirectory(to);
    foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
    foreach (var directory in Directory.GetDirectories(from).Where(d => !skip.Contains(Path.GetFileName(d))))
        CopyDirectory(directory, Path.Combine(to, Path.GetFileName(directory)), []);
}
