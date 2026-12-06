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
SampleData.OnlySamples = true; // the window offers the sample installations itself (Debug builds)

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
finally { }

async Task RunAsync()
{
    var window = new SyncMergeWindow([]) { Width = 1000, Height = 520 };
    window.Show();
    var model = (CompareWindowViewModel)window.DataContext!;
    CompareRootChoice Choice(string text) => model.RootChoices.First(c => c.Label.Contains(text, StringComparison.Ordinal));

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

    Check(model.RootChoices.Any(c => c.Label.Contains("[sample]")), "the sample installations are offered in the root pickers");

    // Installation against installation.
    await Load("Brave Stable  (all", "Brave Beta  (all");
    var (leftDefault, rightDefault) = (Profile(model.LeftRoots, "Default"), Profile(model.RightRoots, "Default"));
    Check(Rows(model.LeftRoots).Any(r => r.Status == CompareStatus.Differs), "differing bookmarks are flagged");
    model.LeftSelected = Part(leftDefault, "Bookmarks"); await Task.Delay(100);
    Check(model.RightSelected is null, "selecting on one side leaves the other side unselected");
    Check(!model.AlignCommand.CanExecute(null), "Align needs a node selected on each side");
    model.RightSelected = Part(rightDefault, "Settings"); await Task.Delay(100);
    Check(!model.AlignCommand.CanExecute(null), "different components (Bookmarks and Settings) cannot be aligned");
    model.RightSelected = rightDefault; await Task.Delay(100);
    Check(!model.AlignCommand.CanExecute(null), "a component cannot be aligned with a profile");
    var settingsLeft = Part(leftDefault, "Settings"); var settingsRight = Part(rightDefault, "Settings");
    await Align(settingsLeft, settingsRight);
    Check(Row(model.LeftRoots, settingsLeft) == Row(model.RightRoots, settingsRight), "the chosen Settings line up");
    leftDefault.IsExpanded = false; await Task.Delay(100);
    Check(!rightDefault.IsExpanded, "while aligned, collapsing a node collapses its counterpart");
    await Task.Delay(200); Save(window, Path.Combine(Path.GetTempPath(), "sync-merge-collapsed.png"));
    leftDefault.IsExpanded = true; await Task.Delay(300);
    Check(rightDefault.IsExpanded, "expanding it again expands the counterpart");
    var shot = Path.Combine(repo, "docs", "screenshots", "sync-merge-window.png");
    Save(window, shot);
    window.FindControl<TreeView>("LeftTree")!.MaxHeight = 100; window.FindControl<TreeView>("RightTree")!.MaxHeight = 100; await Task.Delay(400);
    var scrollers = window.GetVisualDescendants().OfType<ScrollViewer>().Where(v => v.Extent.Height > v.Viewport.Height).ToList();
    Check(scrollers.Count == 2, "both trees scroll when they are short");
    scrollers[0].Offset = new Vector(0, 40); await Task.Delay(200);
    Check(Math.Abs(scrollers[1].Offset.Y - scrollers[0].Offset.Y) < 1, "scrolling one tree scrolls the other");
    window.FindControl<TreeView>("LeftTree")!.MaxHeight = double.PositiveInfinity; window.FindControl<TreeView>("RightTree")!.MaxHeight = double.PositiveInfinity;

    // Aligning Bookmarks moves only that Bookmarks and what follows it on one side; nothing else gets blank rows.
    await Load("Brave Stable  (all", "Brave Beta / Default");
    var stableDefault = Profile(model.LeftRoots, "Default"); var betaRoot = model.RightRoots[0];
    var (lMarks, rMarks) = (Part(stableDefault, "Bookmarks"), Part(betaRoot, "Bookmarks"));
    var (before, beforeRight) = (Row(model.LeftRoots, lMarks), Row(model.RightRoots, rMarks));
    await Align(lMarks, rMarks);
    Check(Row(model.LeftRoots, lMarks) == Row(model.RightRoots, rMarks), "the chosen Bookmarks share a row");
    var spacers = Rows(model.LeftRoots).Count(r => r.IsSpacer) + Rows(model.RightRoots).Count(r => r.IsSpacer);
    Check(spacers == Math.Abs(before - beforeRight), "only the rows needed to line them up were added (" + spacers + ")");
    var rightRows = Rows(model.RightRoots);
    Check(rightRows.IndexOf(Part(betaRoot, "Settings")) == rightRows.IndexOf(rMarks) + 1, "the next component stays right under the aligned one");
    Check(Rows(model.LeftRoots).Take(Row(model.LeftRoots, lMarks)).All(r => !r.IsSpacer), "rows above the chosen ones are untouched");

    // A profile of an installation against a profile root: only rows above the root are added.
    await Load("Brave Stable  (all", "Brave Beta / Default");
    var (profileOne, profileRoot) = (Profile(model.LeftRoots, "Profile 1"), model.RightRoots[0]);
    await Align(profileOne, profileRoot);
    Check(Row(model.LeftRoots, profileOne) == Row(model.RightRoots, profileRoot), "a profile lines up with a profile root");
    Check(Rows(model.LeftRoots).All(r => !r.IsSpacer), "only the root's side got blank rows (above it)");

    // Crossing profiles.
    await Load("Brave Beta  (all", "Brave Stable  (all");
    var betaMarks = Part(Profile(model.LeftRoots, "Default"), "Bookmarks");
    var otherMarks = Part(Profile(model.RightRoots, "Profile 1"), "Bookmarks");
    await Align(betaMarks, otherMarks);
    Check(Row(model.LeftRoots, betaMarks) == Row(model.RightRoots, otherMarks), "Bookmarks of different profiles can be lined up");
    Check(Rows(model.LeftRoots)[Row(model.LeftRoots, betaMarks) + 1].Name == "Settings", "Settings stays right under its Bookmarks");
    model.ClearAlignmentCommand.Execute(null); await Task.Delay(100);
    Check(Rows(model.LeftRoots).Concat(Rows(model.RightRoots)).All(r => !r.IsSpacer), "Clear alignment removes every blank row");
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
