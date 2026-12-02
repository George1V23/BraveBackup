using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using BraveBackup.Backup.Discovery;
using BraveBackup.Platform.Files;
using BraveBackup.UI.Views;

namespace BraveBackup.SyncMergeApp;

/// <summary>Stand-alone entry point that opens only the Sync &amp; Merge window, without the main BraveBackup window.</summary>
internal static class Program
{
    /// <summary>The installations the window opens with: the real ones, or a throw-away copy of the sample data with <c>--sample</c>.</summary>
    internal static IReadOnlyList<BraveAppInfo> Installations { get; private set; } = [];

    /// <summary>
    /// Starts the Sync &amp; Merge window for the Brave installations found on this computer. With <c>--sample [folder]</c> it instead uses a temporary
    /// copy of <c>tests/Fixtures/SampleBrave</c> (or the given folder), so manual testing never touches a real browser or the repository files.
    /// </summary>
    [STAThread]
    public static void Main(string[] args)
    {
        CompareWorkspace.CleanStale();
        string? sampleCopy = null;
        var sample = Array.IndexOf(args, "--sample");
        if (sample >= 0)
        {
            var folder = sample + 1 < args.Length ? args[sample + 1] : FindSampleFolder();
            if (folder is null || !Directory.Exists(folder)) { Console.Error.WriteLine("Sample data folder not found: tests/Fixtures/SampleBrave"); return; }
            sampleCopy = Path.Combine(Path.GetTempPath(), "BraveBackup-sample-" + Guid.NewGuid().ToString("N"));
            CopyDirectory(folder, sampleCopy);
            Installations = Directory.GetDirectories(sampleCopy)
                .Where(d => Enum.TryParse<BraveAppChannel>(Path.GetFileName(d), true, out _))
                .Select(d => new BraveAppInfo(Enum.Parse<BraveAppChannel>(Path.GetFileName(d), true), "sample", "sample", d)).ToList();
        }
        else Installations = BraveAppDetector.DetectInstalledApps();
        try
        {
            AppBuilder.Configure<SyncMergeApplication>().UsePlatformDetect().WithInterFont()
                .StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            if (sampleCopy is not null) try { Directory.Delete(sampleCopy, true); } catch (IOException) { }
        }
    }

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

/// <summary>Minimal Avalonia application: the dark Fluent theme and the Sync &amp; Merge window as the main window.</summary>
internal sealed class SyncMergeApplication : Avalonia.Application
{
    /// <inheritdoc />
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }

    /// <inheritdoc />
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new SyncMergeWindow(Program.Installations);
        base.OnFrameworkInitializationCompleted();
    }
}
