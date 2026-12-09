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

var pause = args.Contains("--pause"); // leave the window open at the end so the result can be checked by hand
var repo = Path.GetFullPath(args.FirstOrDefault(a => a != "--pause") ?? Directory.GetCurrentDirectory());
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

    // Only whole installations are offered for installed Brave (profiles are children), never a single profile as a root.
    Check(model.RootChoices.All(c => c.Label.Contains("(all profiles)")), "installed Brave can only be picked as a whole installation");

    // Alignments accumulate: aligning another category keeps the earlier one.
    await Load("Brave Stable  (all", "Brave Beta  (all");
    var (sDefault, bDefault) = (Profile(model.LeftRoots, "Default"), Profile(model.RightRoots, "Default"));
    var (sSettings, bSettings) = (Part(sDefault, "Settings"), Part(bDefault, "Settings"));
    var (sMarks, bMarks) = (Part(sDefault, "Bookmarks"), Part(bDefault, "Bookmarks"));
    await Align(sSettings, bSettings);
    await Align(sMarks, bMarks);
    Check(Row(model.LeftRoots, sSettings) == Row(model.RightRoots, bSettings), "the earlier alignment (Settings) is kept");
    Check(Row(model.LeftRoots, sMarks) == Row(model.RightRoots, bMarks), "and the new one (Bookmarks) is aligned too");
    var (sOne, bTwo) = (Profile(model.LeftRoots, "Profile 1"), Profile(model.RightRoots, "Profile 2"));
    await Align(Part(sOne, "Bookmarks"), Part(bTwo, "Bookmarks"));
    Check(Row(model.LeftRoots, sSettings) == Row(model.RightRoots, bSettings) && Row(model.LeftRoots, sMarks) == Row(model.RightRoots, bMarks)
          && Row(model.LeftRoots, Part(sOne, "Bookmarks")) == Row(model.RightRoots, Part(bTwo, "Bookmarks")), "three alignments hold at the same time");
    Check(Rows(model.LeftRoots).Concat(Rows(model.RightRoots)).Count(r => r.IsSpacer) == 2, "no blank rows beyond the ones needed (" + Rows(model.LeftRoots).Concat(Rows(model.RightRoots)).Count(r => r.IsSpacer) + ")");
    model.ClearAlignmentCommand.Execute(null); await Task.Delay(100);
    Check(Rows(model.LeftRoots).Concat(Rows(model.RightRoots)).All(r => !r.IsSpacer), "Clear alignment removes every blank row");

    // Cross alignment: components of different profiles can be lined up; the new alignment wins over an earlier one it crosses.
    await Align(Part(sDefault, "Bookmarks"), Part(Profile(model.RightRoots, "Profile 2"), "Bookmarks"));
    var (crossL, crossR) = (Part(Profile(model.LeftRoots, "Profile 1"), "Bookmarks"), bMarks);
    await Align(crossL, crossR);
    Check(Row(model.LeftRoots, crossL) == Row(model.RightRoots, crossR), "Bookmarks of different profiles can be cross-aligned (the newest alignment holds)");

    // Earlier alignments are kept when their parents (or children) are aligned afterwards (recorded example 3).
    model.ClearAlignmentCommand.Execute(null); await Task.Delay(100);
    await Align(sSettings, bSettings);
    Check(sDefault.Children.Select(c => c.Name).SequenceEqual(["Bookmarks", "Settings", "Sessions", "Passwords"]), "example 3: Settings moved up beside the other Settings");
    await Align(sDefault, bDefault);
    Check(Row(model.LeftRoots, sDefault) == Row(model.RightRoots, bDefault), "the two profiles line up");
    Check(model.Alignments.Count == 2 && Row(model.LeftRoots, sSettings) == Row(model.RightRoots, bSettings), "example 3: the first alignment was not cleared");

    // Recorded example 4: children of two profiles that cannot be brought together by reordering get blank rows above the higher one.
    model.ClearAlignmentCommand.Execute(null); await Task.Delay(100);
    await Align(sSettings, bSettings);
    var (p1Marks, p2Marks) = (Part(Profile(model.LeftRoots, "Profile 1"), "Bookmarks"), Part(Profile(model.RightRoots, "Profile 2"), "Bookmarks"));
    await Align(p1Marks, p2Marks);
    Check(Row(model.LeftRoots, p1Marks) == Row(model.RightRoots, p2Marks) && Row(model.LeftRoots, sSettings) == Row(model.RightRoots, bSettings), "example 4: both alignments hold");
    Check(Rows(model.RightRoots).Count(r => r.IsSpacer) == 2 && Rows(model.LeftRoots).All(r => !r.IsSpacer), "example 4: two blank rows above the right Bookmarks, none on the left");

    // Recorded examples (docs/alignment-examples): nodes switch places among their siblings instead of blank rows.
    model.ClearAlignmentCommand.Execute(null); await Task.Delay(100);
    var bProfile2 = Profile(model.RightRoots, "Profile 2");
    await Align(sDefault, bProfile2);
    Check(Row(model.LeftRoots, sDefault) == Row(model.RightRoots, bProfile2), "example 1: the profiles line up");
    Check(Rows(model.RightRoots)[1] == bProfile2, "example 1: Profile 2 switched places with Default and moved to the top");
    Check(Rows(model.LeftRoots).Concat(Rows(model.RightRoots)).All(r => !r.IsSpacer), "example 1: no blank rows");
    var (xMarks, yMarks) = (Part(sDefault, "Bookmarks"), Part(bDefault, "Bookmarks"));
    await Align(xMarks, yMarks);
    Check(Row(model.LeftRoots, xMarks) == Row(model.RightRoots, yMarks), "example 2: the two Bookmarks line up");
    Check(Row(model.LeftRoots, sDefault) == Row(model.RightRoots, bProfile2), "example 2: the profiles stay lined up");
    Check(sDefault.Children.Select(c => c.Name).SequenceEqual(["Sessions", "Passwords", "Bookmarks", "Settings"]), "example 2: Bookmarks switched places downward among its siblings");
    Check(Rows(model.LeftRoots).Concat(Rows(model.RightRoots)).All(r => !r.IsSpacer), "example 2: no blank rows");

    // Bookmarks leaf window: compare, abort leaves the target untouched, apply writes through the restore engine, rollback restores it exactly.
    model.ClearAlignmentCommand.Execute(null); await Task.Delay(100);
    var (aMarks, cMarks) = (Part(sDefault, "Bookmarks"), Part(bDefault, "Bookmarks"));
    model.LeftSelected = aMarks; model.RightSelected = cMarks; await Task.Delay(100);
    Check(model.CompareBookmarksCommand.CanExecute(null), "Compare bookmarks is available for two Bookmarks components");
    model.LeftSelected = Part(sDefault, "Settings"); await Task.Delay(100);
    Check(!model.CompareBookmarksCommand.CanExecute(null), "Compare bookmarks is not available for other components");
    string HashOf(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
    var safety = Path.Combine(Path.GetTempPath(), "sync-merge-smoke-safety-" + Guid.NewGuid().ToString("N"));
    var live = cMarks.Node!.LivePath!;
    var hashBefore = HashOf(live);
    var leaf = new BookmarksCompareViewModel(aMarks.Node!, cMarks.Node!, "Stable › Default", "Beta › Default", safety) { ObserveBrowserState = () => BraveBackup.Platform.Processes.ProcessPresence.Stopped };
    Check(leaf.Rows.Count > 0 && leaf.HasSummary, "the leaf window lists the differences (" + leaf.Rows.Count + ")");
    leaf.LeftToRight = false;
    Check(leaf.Rows.Count >= 0 && leaf.DirectionText.Contains('←'), "the direction can be reversed");
    leaf.LeftToRight = true;
    var leafClosed = false; leaf.Close = () => leafClosed = true;
    leaf.AbortCommand.Execute(null);
    Check(leafClosed && HashOf(live) == hashBefore, "Abort closes and leaves the target file byte-identical");
    Check(leaf.ApplyCommand.CanExecute(null), "Apply is available for a live profile with differences");
    foreach (var row in leaf.Rows) row.Selected = row.Options.First(o => o.Value is BraveBackup.Backup.Categories.Bookmarks.BookmarkResolution.Add or BraveBackup.Backup.Categories.Bookmarks.BookmarkResolution.TakeSource);
    await leaf.ApplyCommand.ExecuteAsync(null);
    for (var i = 0; i < 100 && !leaf.IsFinished; i++) await Task.Delay(200);
    Console.WriteLine("APPLY: " + leaf.Title + " | " + leaf.Message);
    Check(leaf.IsFinished && HashOf(live) != hashBefore, "Apply wrote the merged bookmarks into the target");
    leaf.OfferRollbackCommand.Execute(null); await Task.Delay(200);
    await leaf.RollBackCommand.ExecuteAsync(null);
    for (var i = 0; i < 100 && leaf.Phase != BraveBackup.Application.Restore.RestorePhase.RolledBack; i++) await Task.Delay(200);
    Check(HashOf(live) == hashBefore, "Rollback restores the target byte-identical");
    leaf.Dispose();
    // A target that changed after it was compared is refused and nothing is written.
    var stale = new BookmarksCompareViewModel(aMarks.Node!, cMarks.Node!, "a", "b", safety) { ObserveBrowserState = () => BraveBackup.Platform.Processes.ProcessPresence.Stopped };
    var original = File.ReadAllBytes(live);
    File.WriteAllBytes(live, [.. original, (byte)'\n']);
    foreach (var row in stale.Rows) row.Selected = row.Options.First(o => o.Value is BraveBackup.Backup.Categories.Bookmarks.BookmarkResolution.Add or BraveBackup.Backup.Categories.Bookmarks.BookmarkResolution.TakeSource);
    var changedHash = HashOf(live);
    await stale.ApplyCommand.ExecuteAsync(null);
    Check(stale.Message.Contains("changed since") && HashOf(live) == changedHash && !stale.IsOperationOpen, "a target changed after the comparison is refused and not written");
    File.WriteAllBytes(live, original);
    stale.Dispose();
    try { Directory.Delete(safety, true); } catch (IOException) { }

    // Hand-arrange mode: blank rows by hand, then record the example to a file.
    model.ClearAlignmentCommand.Execute(null); await Task.Delay(100);
    model.LeftSelected = sDefault; model.RightSelected = bDefault;
    model.IsTeaching = true;
    var before = Rows(model.LeftRoots).Count;
    model.TeachInsertBlank(sDefault);
    Check(Rows(model.LeftRoots).Count == before + 1, "hand-arrange: a blank row can be inserted above the selected row");
    model.TeachPlaceSign();
    Check(model.Alignments.Count == 1 && model.Alignments[0].Left == sDefault, "hand-arrange: the sign can be placed between the selected rows");
    model.TeachNote = "smoke";
    model.RecordAlignmentBehaviourCommand.Execute(null);
    var recorded = model.Status.Replace("Recorded alignment example: ", "");
    Check(File.Exists(recorded) && File.ReadAllText(recorded).Contains("## After") && File.ReadAllText(recorded).Contains("⇄"), "the example was recorded: " + recorded);
    File.Delete(recorded);
    model.IsTeaching = false;
    Check(Rows(model.LeftRoots).All(r => !r.IsSpacer), "leaving hand-arrange mode restores the automatic rows");
    if (pause)
    {
        // Show the last example again and wait for the user: Arrange by hand + Record alignment behaviour writes docs/alignment-examples.
        model.ClearAlignmentCommand.Execute(null); await Task.Delay(100);
        await Align(sSettings, bSettings);
        await Align(p1Marks, p2Marks);
        window.Width = 1150; window.Height = 700;
        Console.WriteLine("PAUSED: the window is open; close it when done.");
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        await closed.Task;
        return;
    }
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
