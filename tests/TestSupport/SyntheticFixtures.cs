using BraveBackup.Extensions.TabManagerPlus;

namespace BraveBackup.TestSupport;

/// <summary>
/// Synthetic-profile helpers shared by several test projects. They read the shared <c>tests/Fixtures</c> files that
/// each test project copies next to its assembly, and write only into directories the caller supplies.
/// </summary>
public static class SyntheticFixtures
{
    /// <summary>Reads a synthetic persisted-session fixture (default: the valid format-3 session).</summary>
    public static byte[] Session(string name = "Session_10") =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Sessions", name));

    /// <summary>
    /// Creates a profile directory with a synthetic Tab Manager Plus package and LevelDB storage (table and WAL),
    /// plus a bookmarks file, an empty Preferences file and one session file.
    /// </summary>
    public static void PrepareTabManagerPlusProfile(string profile)
    {
        var package = Path.Combine(profile, "Extensions", SavedWindows.OfficialExtensionId, "7.0.0_0");
        var storage = Path.Combine(profile, "Local Extension Settings", SavedWindows.OfficialExtensionId);
        Directory.CreateDirectory(package);
        Directory.CreateDirectory(storage);
        File.WriteAllText(Path.Combine(package, "manifest.json"), "{\"name\":\"Fixture\",\"version\":\"7.0.0\",\"manifest_version\":3}");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "TabManagerPlus", "storage", "table-and-wal")))
            File.Copy(file, Path.Combine(storage, Path.GetFileName(file)), overwrite: true);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Bookmarks.sample.json"), Path.Combine(profile, "Bookmarks"), overwrite: true);
        File.WriteAllText(Path.Combine(profile, "Preferences"), "{}");
        Directory.CreateDirectory(Path.Combine(profile, "Sessions"));
        File.WriteAllBytes(Path.Combine(profile, "Sessions", "Session_10"), Session());
    }
}
