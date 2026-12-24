// Opens the Compare Sessions window on the two sample session backups and saves /tmp/sessions-compare.png.
// Run from the repository root: dotnet run --project tests/Manual/SessionsCompareShot
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using BraveBackup.Backup.Compare;
using BraveBackup.Platform.Files;
using BraveBackup.UI;
using BraveBackup.UI.ViewModels;
using BraveBackup.UI.Views;

var repo = Directory.GetCurrentDirectory();
return AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont()
    .With(new X11PlatformOptions { RenderingMode = [X11RenderingMode.Software] })
    .AfterSetup(_ => ((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Startup += (_, _) =>
    {
        var desktop = (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
        desktop.MainWindow!.IsVisible = false;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                using var workspace = CompareWorkspace.Create();
                CompareNode Read(string name) => ArchiveSource.Open(Path.Combine(repo, "tests", "Fixtures", "SampleBrave", "Backups", name), null, workspace).Root.Children.Single().Children.Single(c => c.Key == "sessions");
                var window = new SessionsCompareWindow(new SessionsCompareViewModel(Read("Sessions-A.bravebackup"), Read("Sessions-B.bravebackup"), "Session A", "Session B")) { Width = 1100, Height = 700 };
                window.Show(); await Task.Delay(800);
                using var bitmap = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96));
                bitmap.Render(window); bitmap.Save("/tmp/sessions-compare.png", PngBitmapEncoderOptions.Default);
                desktop.Shutdown();
            }
            catch (Exception error) { Console.Error.WriteLine(error); desktop.Shutdown(1); }
        });
    }).StartWithClassicDesktopLifetime([]);
