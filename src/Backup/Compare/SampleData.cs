using BraveBackup.Backup.Discovery;

namespace BraveBackup.Backup.Compare;

/// <summary>
/// Testing aid: synthetic Brave installations, backups and exports (<c>tests/Fixtures/SampleBrave</c>) offered next to the real ones in Sync &amp; Merge.
/// The sample is copied to a temporary folder first, so nothing in the repository or in a real browser can be modified through it.
/// <para>
/// <b>Switch:</b> <see cref="Enabled"/> is true only in Debug builds (and can be turned off there with <c>BRAVEBACKUP_SAMPLE_DATA=0</c>). In a Release build
/// the switch is off and <see cref="Create"/> returns null, so the sample entries never appear for users.
/// </para>
/// </summary>
public sealed class SampleData : IDisposable
{
    /// <summary>The password of the encrypted sample backup (synthetic; the backup holds no real data).</summary>
    public const string BackupPassword = "sample-password";

    /// <summary>Gets whether sample data may be offered. False in Release builds.</summary>
    public static bool Enabled
    {
        get
        {
#if DEBUG
            return Environment.GetEnvironmentVariable("BRAVEBACKUP_SAMPLE_DATA") != "0";
#else
            return false;
#endif
        }
    }

    /// <summary>Gets or sets whether only the sample is offered and the real installations are hidden (<c>--sample</c> of the stand-alone window). Debug builds only.</summary>
    public static bool OnlySamples { get; set; }

    private readonly string _root;

    private SampleData(string root, IReadOnlyList<BraveAppInfo> installations)
    {
        _root = root; Installations = installations;
    }

    /// <summary>Gets the sample installations (a Stable and a Beta), living in the temporary copy.</summary>
    public IReadOnlyList<BraveAppInfo> Installations { get; }

    /// <summary>Gets the sample <c>.bravebackup</c> files (one plain, one encrypted with <see cref="BackupPassword"/>).</summary>
    public IReadOnlyList<string> Backups => Files(Path.Combine(_root, "Backups"), "*.bravebackup");

    /// <summary>Gets the sample export folders, each holding exports of one profile.</summary>
    public IReadOnlyList<string> ExportFolders => Directory.Exists(Path.Combine(_root, "Exports"))
        ? Directory.GetDirectories(Path.Combine(_root, "Exports")).Order().ToList() : [];

    /// <summary>Copies the sample to a private temporary folder and describes it; null when the switch is off or the sample folder cannot be found.</summary>
    public static SampleData? Create()
    {
        if (!Enabled || FindSampleFolder() is not { } source) return null;
        var root = Path.Combine(Path.GetTempPath(), "BraveBackup-sample-" + Guid.NewGuid().ToString("N"));
        CopyDirectory(source, root);
        var installations = Directory.GetDirectories(root)
            .Select(d => (Folder: d, Ok: Enum.TryParse<BraveAppChannel>(Path.GetFileName(d), true, out var channel), Channel: channel))
            .Where(x => x.Ok).Select(x => new BraveAppInfo(x.Channel, "sample", "sample", x.Folder)).ToList();
        return new SampleData(root, installations);
    }

    /// <summary>Deletes the temporary copy.</summary>
    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static IReadOnlyList<string> Files(string folder, string pattern) =>
        Directory.Exists(folder) ? Directory.GetFiles(folder, pattern).Order().ToList() : [];

    private static string? FindSampleFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "Fixtures", "SampleBrave");
            if (Directory.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (var directory in Directory.GetDirectories(from)) CopyDirectory(directory, Path.Combine(to, Path.GetFileName(directory)));
    }
}
