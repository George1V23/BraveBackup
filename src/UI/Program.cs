using Avalonia;
using System;

namespace BraveBackup.UI;

/// <summary>
/// Bootstrap class for the Avalonia UI desktop application.
/// </summary>
internal sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    /// <summary>
    /// Application entry point.
    /// </summary>
    /// <param name="args">Command line arguments passed to the application.</param>
    [STAThread]
    public static void Main(string[] args)
    {
        BraveBackup.Platform.Files.CompareWorkspace.CleanStale();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => BraveBackup.Platform.Files.CompareWorkspace.CleanOwn();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>
    /// Configures and builds the Avalonia application instance.
    /// </summary>
    /// <returns>A configured <see cref="AppBuilder"/> instance.</returns>
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
