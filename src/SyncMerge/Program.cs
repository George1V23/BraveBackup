using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using BraveBackup.Backup.Compare;
using BraveBackup.Backup.Discovery;
using BraveBackup.Platform.Files;
using BraveBackup.UI.Views;

namespace BraveBackup.SyncMergeApp;

/// <summary>Stand-alone entry point that opens only the Sync &amp; Merge window, without the main BraveBackup window.</summary>
internal static class Program
{
    /// <summary>
    /// Starts the Sync &amp; Merge window. In Debug builds the sample installations (<see cref="SampleData"/>) are offered next to the real ones;
    /// <c>--sample</c> hides the real installations so only the sample is shown.
    /// </summary>
    [STAThread]
    public static void Main(string[] args)
    {
        CompareWorkspace.CleanStale();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => CompareWorkspace.CleanOwn();
        SampleData.OnlySamples = args.Contains("--sample");
        AppBuilder.Configure<SyncMergeApplication>().UsePlatformDetect().WithInterFont()
            .StartWithClassicDesktopLifetime(args);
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
            desktop.MainWindow = new SyncMergeWindow(BraveAppDetector.DetectInstalledApps());
        base.OnFrameworkInitializationCompleted();
    }
}
