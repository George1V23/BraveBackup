// Opens only the Sync & Merge window on a temporary copy of tests/Fixtures/SampleBrave, checks its behaviour and saves a screenshot.
// Run from the repository root: dotnet run --project tests/Manual/SyncMergeSmoke
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BraveBackup.Backup.Compare;
using BraveBackup.Backup.Discovery;
using BraveBackup.UI;
using BraveBackup.UI.ViewModels;
using BraveBackup.UI.Views;

var repo = Path.GetFullPath(args.Length == 1 ? args[0] : Directory.GetCurrentDirectory());
var fixtures = Path.Combine(repo, "tests", "Fixtures", "SampleBrave");
if (!Directory.Exists(fixtures)) throw new ArgumentException("Run from the repository root or pass its absolute path.");
var root = Path.Combine(Path.GetTempPath(), "bravebackup-syncmerge-smoke-" + Guid.NewGuid().ToString("N"));
foreach (var file in Directory.GetFiles(fixtures, "*", SearchOption.AllDirectories))
{
    var target = Path.Combine(root, Path.GetRelativePath(fixtures, file));
    Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target);
}
BraveAppInfo App(BraveAppChannel channel) => new(channel, "sample", "sample", Path.Combine(root, channel.ToString()));

try
{
    return AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont()
        .With(new X11PlatformOptions { RenderingMode = [X11RenderingMode.Software] })
        .AfterSetup(_ => ((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Startup += (_, _) =>
        {
            var desktop = (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
            desktop.MainWindow!.IsVisible = false;
            Dispatcher.UIThread.Post(async () =>
            {
                try { await RunAsync(); desktop.Shutdown(); }
                catch (Exception error) { Console.Error.WriteLine(error); desktop.Shutdown(1); }
            });
        }).StartWithClassicDesktopLifetime([]);
}
finally { Directory.Delete(root, true); }

async Task RunAsync()
{
    var window = new SyncMergeWindow([App(BraveAppChannel.Stable), App(BraveAppChannel.Beta)]) { Width = 1000, Height = 520 };
    window.Show();
    var model = (CompareWindowViewModel)window.DataContext!;
    CompareRootChoice Choice(string text) => model.RootChoices.First(c => c.Label.Trim().StartsWith(text, StringComparison.Ordinal));

    async Task Load(string left, string right)
    {
        model.LeftChoice = Choice(left); model.RightChoice = Choice(right);
        await Task.Delay(1200);
    }
    async Task Align(CompareTreeItem? left, CompareTreeItem? right)
    {
        model.LeftSelected = left; model.RightSelected = right; await Task.Delay(100);
        model.AlignCommand.Execute(null); await Task.Delay(300);
        Console.WriteLine("LEFT : " + string.Join(", ", Rows(model.LeftRoots).Select(r => r.IsSpacer ? "·" : r.Name)));
        Console.WriteLine("RIGHT: " + string.Join(", ", Rows(model.RightRoots).Select(r => r.IsSpacer ? "·" : r.Name)));
    }
    int Row(IEnumerable<CompareTreeItem> roots, CompareTreeItem item) => Rows(roots).IndexOf(item);
    CompareTreeItem Profile(IEnumerable<CompareTreeItem> roots, string name) => Rows(roots).First(r => r.Name == name);
    CompareTreeItem Part(CompareTreeItem profile, string name) => profile.Children.First(c => c.Name == name);

    // Installation against installation.
    await Load("Brave Stable  (all", "Brave Beta  (all");
    var (leftDefault, rightDefault) = (Profile(model.LeftRoots, "Default"), Profile(model.RightRoots, "Default"));
    Check(Rows(model.LeftRoots).Any(r => r.Status == CompareStatus.Differs), "differing bookmarks are flagged");
    model.LeftSelected = Part(leftDefault, "Bookmarks"); await Task.Delay(100);
    Check(model.RightSelected is null, "selecting on one side leaves the other side unselected");
    await Align(null, null);
    foreach (var name in new[] { "Bookmarks", "Settings" })
        Check(Row(model.LeftRoots, Part(leftDefault, name)) == Row(model.RightRoots, Part(rightDefault, name)), "Default " + name + " lines up");
    Check(Rows(model.LeftRoots).Count == Rows(model.RightRoots).Count, "both sides end with equal length");
    leftDefault.IsExpanded = false; await Task.Delay(100);
    Check(!rightDefault.IsExpanded, "while aligned, collapsing a node collapses its counterpart");
    var shot = Path.Combine(repo, "docs", "screenshots", "sync-merge-window.png");
    await Task.Delay(200); Save(window, Path.Combine(Path.GetTempPath(), "sync-merge-collapsed.png"));
    leftDefault.IsExpanded = true; await Task.Delay(300);
    Check(rightDefault.IsExpanded, "expanding it again expands the counterpart");
    Save(window, shot);
    window.FindControl<TreeView>("LeftTree")!.MaxHeight = 100; window.FindControl<TreeView>("RightTree")!.MaxHeight = 100; await Task.Delay(400);
    var scrollers = window.GetVisualDescendants().OfType<ScrollViewer>().Where(v => v.Extent.Height > v.Viewport.Height).ToList();
    Check(scrollers.Count == 2, "both trees scroll when they are short");
    scrollers[0].Offset = new Vector(0, 40); await Task.Delay(200);
    Check(Math.Abs(scrollers[1].Offset.Y - scrollers[0].Offset.Y) < 1, "scrolling one tree scrolls the other");
    window.FindControl<TreeView>("LeftTree")!.MaxHeight = double.PositiveInfinity; window.FindControl<TreeView>("RightTree")!.MaxHeight = double.PositiveInfinity;

    // Installation against a single profile.
    await Load("Brave Stable  (all", "Brave Beta / Default");
    var (profileOne, profileRoot) = (Profile(model.LeftRoots, "Profile 1"), model.RightRoots[0]);
    await Align(profileOne, profileRoot);
    Check(Row(model.LeftRoots, profileOne) == Row(model.RightRoots, profileRoot), "a profile lines up with a profile root");

    // A hand-picked pair that crosses profiles.
    await Load("Brave Beta  (all", "Brave Stable  (all");
    await Align(null, null);
    var betaMarks = Part(Profile(model.LeftRoots, "Default"), "Bookmarks");
    var otherMarks = Part(Profile(model.RightRoots, "Profile 1"), "Bookmarks");
    await Align(betaMarks, otherMarks);
    Check(Row(model.LeftRoots, betaMarks) == Row(model.RightRoots, otherMarks), "the two chosen Bookmarks share a row");
    Check(Rows(model.LeftRoots)[Row(model.LeftRoots, betaMarks) + 1].Name == "Settings", "Settings stays right under its Bookmarks");
    Check(Row(model.LeftRoots, Profile(model.LeftRoots, "Default")) == Row(model.RightRoots, Profile(model.RightRoots, "Default")), "rows above stay aligned");
    window.Close();
    Console.WriteLine("SCREENSHOT " + shot);
}

static List<CompareTreeItem> Rows(IEnumerable<CompareTreeItem> items) =>
    items.SelectMany(i => new[] { i }.Concat(i.IsExpanded ? Rows(i.Children) : [])).ToList();

static void Save(Window window, string path)
{
    using var bitmap = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96));
    bitmap.Render(window); bitmap.Save(path, PngBitmapEncoderOptions.Default);
}

static void Check(bool condition, string label)
{ if (!condition) throw new InvalidOperationException(label); Console.WriteLine("PASS " + label); }
