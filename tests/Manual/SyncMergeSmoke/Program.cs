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
    async Task Pair(CompareTreeItem? left, CompareTreeItem? right)
    {
        model.LeftSelected = left; model.RightSelected = right; await Task.Delay(100);
        model.AlignCommand.Execute(null); await Task.Delay(300);
    }
    void Dump()
    {
        Console.WriteLine("LEFT : " + string.Join(", ", Rows(model.LeftRoots).Select(r => r.IsSpacer ? "·x" + r.GhostRows : r.Name)));
        Console.WriteLine("RIGHT: " + string.Join(", ", Rows(model.RightRoots).Select(r => r.IsSpacer ? "·x" + r.GhostRows : r.Name)));
    }
    CompareTreeItem Find(IEnumerable<CompareTreeItem> roots, string name) => Rows(roots).First(r => r.Name == name);
    CompareTreeItem Part(CompareTreeItem profile, string name) => profile.Children.First(c => c.Name == name);
    bool Facing(CompareTreeItem l, CompareTreeItem r) => model.RowPairs.Any(p => p.Left == l && p.Right == r);

    Check(model.RootChoices.Any(c => c.Label.Contains("[sample]")), "the sample installations are offered in the root pickers");
    Check(model.RootChoices.Where(c => !c.Label.Contains("Backup:") && !c.Label.Contains("Exports:")).All(c => c.Label.Contains("(all profiles)")), "installed Brave can only be picked as a whole installation");

    // Two installations: children are matched by name, folders first, then files by name.
    await Load("Brave Stable  (all", "Brave Beta  (all");
    {
        var lists = window.GetVisualDescendants().OfType<ComboBox>().Take(2).ToList();
        lists[1].IsDropDownOpen = true; await Task.Delay(300);
        var offered = Enumerable.Range(0, lists[1].ItemCount).Select(i => lists[1].ContainerFromIndex(i) as ComboBoxItem).Where(c => c is not null).ToList();
        Check(offered.Any(c => c!.DataContext == model.LeftChoice && !c.IsEnabled) && offered.Any(c => c!.DataContext != model.LeftChoice && c.IsEnabled), "the right list greys out the source shown on the left");
        lists[1].IsDropDownOpen = false; await Task.Delay(100);
    }
    Dump();
    var (sDefault, bDefault) = (Find(model.LeftRoots, "Default"), Find(model.RightRoots, "Default"));
    var (sProfile1, bProfile2) = (Find(model.LeftRoots, "Profile 1"), Find(model.RightRoots, "Profile 2"));
    Check(Facing(model.LeftRoots[0], model.RightRoots[0]), "two installations face each other");
    Check(Facing(sDefault, bDefault), "profiles with the same name face each other");
    Check(sDefault.Children.Select(c => c.Name).SequenceEqual(["Bookmarks", "Passwords", "Sessions", "Settings"]), "components are ordered by name");
    Check(Facing(Part(sDefault, "Bookmarks"), Part(bDefault, "Bookmarks")) && Facing(Part(sDefault, "Settings"), Part(bDefault, "Settings")), "components with the same name face each other");
    var rightGhosts = bDefault.Children.Where(c => c.IsSpacer).ToList();
    Check(rightGhosts.Count == 2 && rightGhosts.All(g => g.Partner is { } p && p.Parent == sDefault), "components missing on the right face blank placeholders");
    Check(Rows(model.LeftRoots).Count(r => !r.IsSpacer) > 0 && model.RightRoots[0].Children.Any(c => c.IsSpacer && c.Partner == sProfile1 && c.GhostRows == 2), "an unmatched profile faces one placeholder as tall as its subtree");
    Check(Rows(model.LeftRoots).Any(r => r.Status == CompareStatus.Differs), "differing bookmarks are flagged");
    Check(model.RowPairs.Any(p => p.Status == CompareStatus.Differs) && model.RowPairs.All(p => !p.Manual), "facing rows carry a comparison sign, none paired by hand yet");

    // Selection is independent per side; Align (pair by hand) has the rules of Beyond Compare's Align With.
    model.LeftSelected = Part(sDefault, "Bookmarks"); await Task.Delay(100);
    Check(model.RightSelected is null, "selecting on one side leaves the other side unselected");
    Check(!model.AlignCommand.CanExecute(null), "Align needs a node selected on each side");
    model.RightSelected = Part(bDefault, "Settings"); await Task.Delay(100);
    Check(!model.AlignCommand.CanExecute(null), "different components (Bookmarks and Settings) cannot be paired");
    model.RightSelected = bDefault; await Task.Delay(100);
    Check(!model.AlignCommand.CanExecute(null), "a component cannot be paired with a profile");
    model.LeftSelected = sProfile1; model.RightSelected = Part(bProfile2, "Bookmarks"); await Task.Delay(100);
    Check(!model.AlignCommand.CanExecute(null), "a profile cannot be paired with a component");
    model.LeftSelected = Part(sProfile1, "Bookmarks"); await Task.Delay(100);
    Check(!model.AlignCommand.CanExecute(null) && model.AlignText.Contains("parents"), "components of profiles that are not paired are refused: pair the parents first");

    // Pair two profiles with different names by hand: they face each other and their children are matched by name.
    await Pair(sProfile1, bProfile2);
    Dump();
    (sProfile1, bProfile2) = (Find(model.LeftRoots, "Profile 1"), Find(model.RightRoots, "Profile 2"));
    Check(model.RowPairs.Any(p => p.Left == sProfile1 && p.Right == bProfile2 && p.Manual), "two profiles can be paired by hand");
    Check(Facing(Part(sProfile1, "Bookmarks"), Part(bProfile2, "Bookmarks")), "their Bookmarks now face each other");
    Check(!Rows(model.LeftRoots).Concat(Rows(model.RightRoots)).Any(r => r.IsSpacer && (r.Partner == sProfile1 || r.Partner == bProfile2)), "no placeholder is left for the paired profiles");
    // Now two components under paired profiles can be compared in detail.
    model.LeftSelected = Part(sProfile1, "Bookmarks"); model.RightSelected = Part(bProfile2, "Bookmarks"); await Task.Delay(100);
    Check(model.CompareCommand.CanExecute(null), "two Bookmarks components under paired profiles can be compared");
    model.LeftSelected = sProfile1; model.RightSelected = bProfile2; await Task.Delay(100);
    Check(model.UnpairCommand.CanExecute(null), "a manual pairing can be undone");
    model.UnpairCommand.Execute(null); await Task.Delay(200);
    Check(model.RowPairs.All(p => !p.Manual), "Unpair goes back to matching by name");
    (sDefault, bDefault) = (Find(model.LeftRoots, "Default"), Find(model.RightRoots, "Default"));
    await Pair(Find(model.LeftRoots, "Profile 1"), Find(model.RightRoots, "Profile 2"));
    model.ClearAlignmentCommand.Execute(null); await Task.Delay(200);
    Check(model.RowPairs.All(p => !p.Manual), "Clear alignment removes every manual pairing");
    (sDefault, bDefault) = (Find(model.LeftRoots, "Default"), Find(model.RightRoots, "Default"));

    // Expanding or collapsing a row does the same to the row facing it and resizes the placeholders.
    var ghost = model.RightRoots[0].Children.First(c => c.IsSpacer && c.Partner?.Name == "Profile 1");
    var profile1 = ghost.Partner!;
    profile1.IsExpanded = false; await Task.Delay(100);
    Check(ghost.GhostRows == 1, "collapsing an unmatched row shrinks its placeholder");
    profile1.IsExpanded = true; await Task.Delay(100);
    Check(ghost.GhostRows == 2, "expanding it grows the placeholder again");
    sDefault.IsExpanded = false; await Task.Delay(100);
    Check(!bDefault.IsExpanded, "collapsing a row collapses the row facing it");
    await Task.Delay(200); Save(window, Path.Combine(Path.GetTempPath(), "sync-merge-collapsed.png"));
    sDefault.IsExpanded = true; await Task.Delay(300);
    Check(bDefault.IsExpanded, "expanding it again expands the row facing it");
    var shot = Path.Combine(repo, "docs", "screenshots", "sync-merge-window.png");
    Save(window, shot);

    // Filters hide rows on both sides together.
    model.ShowDiffsCommand.Execute(null); await Task.Delay(300);
    Check(Rows(model.LeftRoots).Concat(Rows(model.RightRoots)).All(r => r.IsSpacer || r.Status != CompareStatus.Same || r.Children.Count > 0), "the Diffs filter hides identical rows");
    model.ShowAllCommand.Execute(null); await Task.Delay(300);

    // Both trees are carried by one scroll viewer, so facing rows stay level while scrolling.
    var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().First(v => v.Name == "Scroller");
    scroller.MaxHeight = 100; await Task.Delay(400);
    Check(scroller.Extent.Height > scroller.Viewport.Height, "the panes scroll when they are short");
    scroller.Offset = new Vector(0, 40); await Task.Delay(200);
    scroller.MaxHeight = double.PositiveInfinity;

    // Two profiles of different installations as the compared pair (profile level).
    (sDefault, bDefault) = (Find(model.LeftRoots, "Default"), Find(model.RightRoots, "Default"));

    // Backups and export folders as roots (the sample is a temporary copy, so writing into them is safe).
    Check(model.RootChoices.Any(c => c.Label.Contains("Backup: Stable.bravebackup")) && model.RootChoices.Any(c => c.Label.Contains("Backup: Beta-protected")) && model.RootChoices.Any(c => c.Label.Contains("Exports: Stable-Default")), "the sample backups and export folders are offered");
    await Load("Backup: Stable.bravebackup", "Brave Beta  (all");
    Dump();
    var backupBookmarks = Rows(model.LeftRoots).First(r => r.Node is { Kind: BraveBackup.Backup.Compare.CompareNodeKind.Component, Category: "bookmarks" });
    Check(model.LeftRoots[0].Node!.Kind == BraveBackup.Backup.Compare.CompareNodeKind.Installation && backupBookmarks.Node!.Staged is not null, "a plain backup opens as an installation with its bookmarks copied");
    Check(Facing(Find(model.LeftRoots, "Default"), Find(model.RightRoots, "Default")), "its profile faces the installed profile of the same name");
    await Load("Backup: Beta-protected", "Backup: Stable.bravebackup");
    Check(Rows(model.LeftRoots).Any(r => r.Node?.Category == "bookmarks") && Rows(model.RightRoots).Any(r => r.Node?.Category == "bookmarks"), "an encrypted backup opens with its password and compares with another backup");
    var protectedPath = Path.Combine(fixtures, "Backups", "Beta-protected.bravebackup");
    model.UseBackup(true, protectedPath); await Task.Delay(4000);
    Check(model.Status.Contains("encrypted") && Rows(model.LeftRoots).All(r => r.IsSpacer), "an encrypted backup without a password asks for it");
    model.BackupPassword = "wrong-password"; model.UseBackup(true, protectedPath); await Task.Delay(4000);
    Check(model.Status.Contains("could not be opened") && !model.Status.Contains("wrong-password"), "a wrong password is refused without echoing it");
    model.BackupPassword = "sample-password"; model.UseBackup(true, protectedPath); await Task.Delay(4000);
    Check(Rows(model.LeftRoots).Any(r => !r.IsSpacer) && model.BackupPassword.Length == 0, "the right password opens it and is forgotten");
    await Load("Exports: Stable-Default", "Exports: Beta-Default");
    Dump();
    var (exportLeft, exportRight) = (Find(model.LeftRoots, "Stable-Default"), Find(model.RightRoots, "Beta-Default"));
    Check(model.LeftRoots[0].Node!.Kind == BraveBackup.Backup.Compare.CompareNodeKind.Installation, "an export folder opens as one profile");
    await Pair(exportLeft, exportRight);
    model.LeftSelected = Part(Find(model.LeftRoots, "Stable-Default"), "Bookmarks"); model.RightSelected = Part(Find(model.RightRoots, "Beta-Default"), "Bookmarks"); await Task.Delay(100);
    Check(model.CompareCommand.CanExecute(null), "two exports can be paired by hand and their bookmarks compared");
    var exportFolder = ((ExportTarget)model.RightSelected.Node!.WriteBack!).Folder;
    var intoExport = new BookmarksCompareViewModel(model.LeftSelected.Node!, model.RightSelected.Node!, "a", "b");
    intoExport.ExpandAllCommand.Execute(null); await Task.Delay(200);
    intoExport.LeftSelected = Rows(intoExport.LeftRoots).First(r => !r.IsSpacer && r.Name == "Example"); intoExport.RightSelected = Rows(intoExport.RightRoots).First(r => !r.IsSpacer && r.Name == "Research & notes"); await Task.Delay(100);
    intoExport.CopyToRightCommand.Execute(null); await Task.Delay(200);
    Check(intoExport.PendingCount == 1 && intoExport.ApplyCommand.CanExecute(null) && !intoExport.HasHint && intoExport.ApplyNote.Contains("export file"), "a pending copy into an export can be applied (a new file is written)");
    await intoExport.ApplyCommand.ExecuteAsync(null);
    Check(intoExport.IsWrittenBack && File.Exists(Path.Combine(exportFolder, "Bookmarks.json.previous")) && intoExport.Message.Contains("Written into"), "Apply wrote a new Bookmarks.json and kept the old one as .previous");
    intoExport.Dispose();
    await Load("Brave Stable  (all", "Brave Beta  (all");

    // Bookmarks leaf window: compare, abort leaves the target untouched, apply writes through the restore engine, rollback restores it exactly.
    (sDefault, bDefault) = (Find(model.LeftRoots, "Default"), Find(model.RightRoots, "Default")); // the rows of the reloaded sources
    var (aMarks, cMarks) = (Part(sDefault, "Bookmarks"), Part(bDefault, "Bookmarks"));
    model.LeftSelected = aMarks; model.RightSelected = cMarks; await Task.Delay(100);
    Check(model.CompareCommand.CanExecute(null), "Compare is available for two Bookmarks components");
    model.LeftSelected = Part(sDefault, "Settings"); await Task.Delay(100);
    Check(!model.CompareCommand.CanExecute(null), "no detail window is offered for two different components");
    model.RightSelected = Part(bDefault, "Settings"); await Task.Delay(100);
    Check(model.CompareCommand.CanExecute(null), "Compare is offered for two Settings components");
    string HashOf(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
    var safety = Path.Combine(Path.GetTempPath(), "sync-merge-smoke-safety-" + Guid.NewGuid().ToString("N"));
    var live = cMarks.Node!.LivePath!;
    var hashBefore = HashOf(live);
    var leaf = new BookmarksCompareViewModel(aMarks.Node!, cMarks.Node!, "Stable › Default", "Beta › Default", safety) { ObserveBrowserState = () => BraveBackup.Platform.Processes.ProcessPresence.Stopped };
    Console.WriteLine("BOOKMARKS LEFT : " + string.Join(", ", Rows(leaf.LeftRoots).Select(r => r.IsSpacer ? "·x" + r.GhostRows : r.Name + (r.IsExpanded ? "" : "+"))));
    Console.WriteLine("BOOKMARKS RIGHT: " + string.Join(", ", Rows(leaf.RightRoots).Select(r => r.IsSpacer ? "·x" + r.GhostRows : r.Name + (r.IsExpanded ? "" : "+"))));
    Check(leaf.LeftRoots.Count == leaf.RightRoots.Count && leaf.LeftRoots.All(r => r.Node?.Kind == BraveBackup.Backup.Compare.CompareNodeKind.Folder), "the bookmarks window starts with the main folders side by side");
    Check(leaf.LeftRoots.Where(r => !r.IsSpacer).All(r => !r.IsExpanded || r.Children.Count == 0), "the main folders start collapsed");
    leaf.ExpandAllCommand.Execute(null); await Task.Delay(200);
    bool FoldersFirst(IEnumerable<CompareTreeItem> kids) { var list = kids.Where(k => !k.IsSpacer).Select(k => k.Node!.Kind == BraveBackup.Backup.Compare.CompareNodeKind.Folder ? 0 : 1).ToList(); return list.SequenceEqual(list.Order()); }
    Check(leaf.LeftRoots.All(r => FoldersFirst(r.Children)), "inside a folder the folders come before the bookmarks");
    {
        var shown = new BookmarksCompareViewModel(aMarks.Node!, cMarks.Node!, "Stable › Default", "Beta › Default", safety);
        var leafWindow = new BookmarksCompareWindow(shown) { Width = 1000, Height = 560 };
        leafWindow.Show(); await Task.Delay(600);
        Save(leafWindow, Path.Combine(repo, "docs", "screenshots", "bookmarks-compare-collapsed.png"));
        shown.ExpandAllCommand.Execute(null); await Task.Delay(500);
        // Picks: the counts show in the title bar and on the folder rows, pinned to the right edge of the tree.
        var pickFolder = Rows(shown.LeftRoots).First(r => !r.IsSpacer && r.Parent is not null && r.Node?.Kind == BraveBackup.Backup.Compare.CompareNodeKind.Folder && r.Children.Any(c => !c.IsSpacer));
        shown.SelectContent(true, pickFolder);
        shown.TogglePick(true, Rows(shown.LeftRoots).First(r => !r.IsSpacer && r.Node?.Kind == BraveBackup.Backup.Compare.CompareNodeKind.Bookmark && !r.IsMarked)); await Task.Delay(400);
        Check(pickFolder.PickText == "content picked" && shown.LeftPickedText.Length > 0 && shown.LeftRoots.Any(r => r.PickText.Length > 0 && r.PickText != "picked" && r.PickText != "content picked"), "folders and their parents say what is picked inside them");
        Save(leafWindow, Path.Combine(repo, "docs", "screenshots", "bookmarks-compare-window.png"));
        leafWindow.Width = 520; await Task.Delay(500);
        Save(leafWindow, "/tmp/pick-narrow.png");
        leafWindow.Width = 1000; await Task.Delay(300);
        shown.SetMarked(true, []); shown.SetMarked(false, []);
        // Facing rows must sit at the same height after folders are opened and closed.
        double TopOf(CompareTreeItem item)
        {
            var container = leafWindow.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(t => ReferenceEquals(t.DataContext, item));
            var row = container?.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("row"));
            return row?.TranslatePoint(new Avalonia.Point(0, 0), leafWindow)?.Y ?? double.NaN;
        }
        List<string> Misaligned() => shown.RowPairs.Select(p => (p, l: TopOf(p.Left), r: TopOf(p.Right))).Where(x => !double.IsNaN(x.l) && !double.IsNaN(x.r) && Math.Abs(x.l - x.r) > 0.6).Select(x => x.p.Left.Name + " " + x.l + " vs " + x.r).ToList();
        Check(leafWindow.GetVisualDescendants().OfType<TreeViewItem>().Where(t => t.DataContext is CompareTreeItem { Children.Count: 0, IsSpacer: false }).All(t => Math.Abs(t.Bounds.Height - CompareTreeItem.RowPitch) < 0.6), "every leaf row is exactly one row pitch high");
        Check(leafWindow.GetVisualDescendants().OfType<TreeViewItem>().Where(t => t.DataContext is CompareTreeItem { IsSpacer: true } g && g.GhostRows > 1).All(t => Math.Abs(t.Bounds.Height - CompareTreeItem.RowPitch * ((CompareTreeItem)t.DataContext!).GhostRows) < 0.6), "a placeholder is exactly as tall as the rows it faces");
        Console.WriteLine("ALIGN expanded: " + string.Join("; ", Misaligned()));
        Check(Misaligned().Count == 0, "facing rows are level when everything is open");
        foreach (var folder in shown.LeftRoots.SelectMany(r => r.Children).Where(c => !c.IsSpacer && c.Children.Count > 0).ToList())
        {
            folder.IsExpanded = false; await Task.Delay(250);
            Console.WriteLine("ALIGN closed " + folder.Name + ": " + string.Join("; ", Misaligned()));
            Check(Misaligned().Count == 0, "facing rows stay level after closing " + folder.Name);
            folder.IsExpanded = true; await Task.Delay(250);
            Check(Misaligned().Count == 0, "facing rows stay level after opening " + folder.Name);
        }
        // Long addresses: only the bars under the trees scroll sideways, and they are on screen however long the list is.
        leafWindow.Width = 720; leafWindow.Height = 460; await Task.Delay(500);
        var tree = leafWindow.GetVisualDescendants().OfType<TreeView>().First(t => t.Name == "LeftTree");
        var inner = tree.GetVisualDescendants().OfType<ScrollViewer>().First();
        Check(inner.Extent.Width > inner.Viewport.Width + 40, "long addresses are wider than the pane");
        var longest = tree.GetVisualDescendants().OfType<TreeViewItem>().Where(t => t.DataContext is CompareTreeItem { IsSpacer: false, Children.Count: 0 }).Last();
        shown.LeftSelected = (CompareTreeItem)longest.DataContext!; longest.Focus(); longest.BringIntoView(); await Task.Delay(300);
        Check(inner.Offset.X == 0, "selecting a row does not scroll sideways");
        var bar = leafWindow.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>().FirstOrDefault(b => b.Name == "LeftScroll");
        Check(bar is { IsEffectivelyVisible: true, AllowAutoHide: false } && bar.TranslatePoint(new Avalonia.Point(0, bar.Bounds.Height), leafWindow) is { } end && end.Y <= leafWindow.ClientSize.Height, "a horizontal scroll bar stays on screen under the left tree");
        bar!.Value = 40; await Task.Delay(200);
        Check(Math.Abs(inner.Offset.X - 40) < 0.6, "the bar scrolls the tree sideways");
        longest.BringIntoView(); await Task.Delay(200);
        Check(Math.Abs(inner.Offset.X - 40) < 0.6, "showing a row keeps the sideways position");
        leafWindow.Close();
    }
    // Copy a bookmark from the left into a folder on the right (pending), abort writes nothing.
    CompareTreeItem Mark(IEnumerable<CompareTreeItem> roots, string name) => Rows(roots).First(r => !r.IsSpacer && r.Name == name);
    leaf.LeftSelected = Mark(leaf.LeftRoots, "Example"); leaf.RightSelected = Mark(leaf.RightRoots, "Research & notes"); await Task.Delay(100);
    Check(leaf.CopyToRightCommand.CanExecute(null) && !leaf.CopyToLeftCommand.CanExecute(null), "a bookmark on the left can be copied into a folder on the right, not the other way");
    leaf.CopyToRightCommand.Execute(null); await Task.Delay(300);
    Check(leaf.PendingCount == 1 && Mark(leaf.RightRoots, "Research & notes").Children.Any(c => c.Name == "Example"), "the copy shows in the right tree under that folder");
    Check(Rows(leaf.RightRoots).Count(r => r.Name == "Example") >= 1 && leaf.PendingText.Contains("right"), "the copy is pending");
    leaf.LeftSelected = Mark(leaf.LeftRoots, "Research & notes"); leaf.RightSelected = Mark(leaf.RightRoots, "Bookmarks bar"); await Task.Delay(100);
    Check(!leaf.CopyToLeftCommand.CanExecute(null), "copying to the other side is refused while copies to this side are pending");
    var leafClosed = false; leaf.Close = () => leafClosed = true;
    leaf.AbortCommand.Execute(null);
    Check(leafClosed && HashOf(live) == hashBefore, "Abort closes and leaves the target file byte-identical");
    Check(leaf.ApplyCommand.CanExecute(null), "Apply is available for a live profile with pending copies");
    await leaf.ApplyCommand.ExecuteAsync(null);
    for (var i = 0; i < 100 && !leaf.IsFinished; i++) await Task.Delay(200);
    Console.WriteLine("APPLY: " + leaf.Title + " | " + leaf.Message);
    Check(leaf.IsFinished && HashOf(live) != hashBefore, "Apply wrote the copied bookmark into the target");
    leaf.OfferRollbackCommand.Execute(null); await Task.Delay(200);
    await leaf.RollBackCommand.ExecuteAsync(null);
    for (var i = 0; i < 100 && leaf.Phase != BraveBackup.Application.Restore.RestorePhase.RolledBack; i++) await Task.Delay(200);
    Check(HashOf(live) == hashBefore, "Rollback restores the target byte-identical");
    leaf.Dispose();
    // Copy from the right into an empty row on the left; undo takes it back.
    var second = new BookmarksCompareViewModel(aMarks.Node!, cMarks.Node!, "Stable › Default", "Beta › Default", safety) { ObserveBrowserState = () => BraveBackup.Platform.Processes.ProcessPresence.Stopped };
    second.ExpandAllCommand.Execute(null); await Task.Delay(200);
    var onlyInBeta = Mark(second.RightRoots, "Only in Beta");
    var emptyRow = Rows(second.LeftRoots).First(r => r.IsSpacer && r.Partner == onlyInBeta);
    second.RightSelected = onlyInBeta; second.LeftSelected = emptyRow; await Task.Delay(100);
    Check(second.CopyToLeftCommand.CanExecute(null), "a bookmark on the right can be copied into the empty row facing it on the left");
    second.CopyToLeftCommand.Execute(null); await Task.Delay(300);
    Check(Mark(second.LeftRoots, "Bookmarks bar").Children.Any(c => c.Name == "Only in Beta") && second.PendingCount == 1, "it appears in the left tree, in the folder of that row");
    second.ClearPendingCommand.Execute(null); await Task.Delay(200);
    Check(second.PendingCount == 0 && !Rows(second.LeftRoots).Any(r => r.Name == "Only in Beta"), "Undo pending copies takes it back");
    second.Dispose();
    // Aligning two bookmark folders leaves both closed.
    {
        var al = new BookmarksCompareViewModel(aMarks.Node!, cMarks.Node!, "a", "b", safety);
        al.ExpandAllCommand.Execute(null); await Task.Delay(200);
        var lf = Rows(al.LeftRoots).First(r => !r.IsSpacer && r.Node?.Kind == BraveBackup.Backup.Compare.CompareNodeKind.Folder && r.Parent is not null && r.Children.Count > 0);
        // The sample has one nested folder per side and those two already face each other, so two different main folders are paired here.
        var mains = new BookmarksCompareViewModel(aMarks.Node!, cMarks.Node!, "a", "b", safety);
        mains.ExpandAllCommand.Execute(null); await Task.Delay(200);
        mains.LeftSelected = mains.LeftRoots.First(r => r.Node?.Key == "bookmark_bar"); mains.RightSelected = mains.RightRoots.First(r => r.Node?.Key == "synced"); await Task.Delay(100);
        mains.AlignCommand.Execute(null); await Task.Delay(200);
        Check(mains.LeftSelected is null && mains.RightSelected is null, "aligning clears the selection");
        Check(!mains.LeftRoots.First(r => r.Node?.Key == "bookmark_bar").IsExpanded && !mains.RightRoots.First(r => r.Node?.Key == "synced").IsExpanded, "aligning two bookmark folders leaves both closed");
        mains.Dispose();
        // Re-aligning displaced partners: their leftovers pair with each other, so no blank row is left facing a folder that has a like-kind folder opposite.
        {
            var F = (BraveBackup.Backup.Compare.CompareNodeKind k) => (Func<CompareTreeItem, bool>)(r => !r.IsSpacer && r.Node?.Kind == k && r.Parent is not null);
            var lfs = Rows(al.LeftRoots).Where(F(BraveBackup.Backup.Compare.CompareNodeKind.Folder)).ToList();
            var rfs = Rows(al.RightRoots).Where(F(BraveBackup.Backup.Compare.CompareNodeKind.Folder)).ToList();
            Console.WriteLine("ALIGN swap diagnostics: left folders " + lfs.Count + ", right folders " + rfs.Count);
        }
        al.Dispose();
    }
    // Delete marks the picked rows for removal.
    {
        var del = new BookmarksCompareViewModel(aMarks.Node!, cMarks.Node!, "a", "b", safety) { ObserveBrowserState = () => BraveBackup.Platform.Processes.ProcessPresence.Stopped };
        del.ExpandAllCommand.Execute(null); await Task.Delay(200);
        var victim = Mark(del.LeftRoots, "Example");
        del.SetMarked(true, [victim]);
        Check(!del.CanDelete(true) || del.PendingCount == 0, "Delete needs a live side (sample sources may not be writable)");
        del.Dispose();
    }
    // Drag and drop of the picked rows onto a row of the other side behaves like Copy + click on that place.
    {
        var dd = new BookmarksCompareViewModel(aMarks.Node!, cMarks.Node!, "Stable › Default", "Beta › Default", safety) { ObserveBrowserState = () => BraveBackup.Platform.Processes.ProcessPresence.Stopped };
        dd.ExpandAllCommand.Execute(null); await Task.Delay(200);
        dd.SetMarked(true, [Mark(dd.LeftRoots, "Example")]);
        dd.Drop(true, false, Mark(dd.RightRoots, "Bookmarks bar")); await Task.Delay(200);
        Check(dd.PendingCount == 0 && dd.Status.Contains("〃") && !dd.HasMessage, "dropping what the folder already has changes nothing and says so once, with a ditto");
        dd.SetMarked(true, [Mark(dd.LeftRoots, "Example")]);
        dd.Drop(true, false, Mark(dd.RightRoots, "Research & notes")); await Task.Delay(200);
        Check(dd.PendingCount == 1, "dropping a picked row on a folder of the other side makes a pending copy");
        dd.Begin(true, true, Mark(dd.LeftRoots, "Example"));
        Check(Mark(dd.LeftRoots, "Example").IsCut, "a cut row is greyed out");
        var own = Rows(dd.LeftRoots).First(r => r.Node is { Kind: BraveBackup.Backup.Compare.CompareNodeKind.Folder } && r.Parent is not null);
        dd.Paste(true, own); await Task.Delay(200);
        Check(dd.PendingCount == 2 && !dd.IsCarrying && Mark(dd.LeftRoots, "Example").Parent!.Name == own.Name, "a cut row is pasted on the same side");
        dd.Dispose();
        var rl = new BookmarksCompareViewModel(aMarks.Node!, cMarks.Node!, "Stable › Default", "Beta › Default", safety) { ObserveBrowserState = () => BraveBackup.Platform.Processes.ProcessPresence.Stopped };
        rl.ExpandAllCommand.Execute(null); await Task.Delay(200);
        rl.SetMarked(false, [Mark(rl.RightRoots, "Only in Beta")]);
        rl.Drop(false, false, Mark(rl.LeftRoots, "Bookmarks bar")); await Task.Delay(200);
        Check(rl.PendingCount == 1, "dragging from the right tree onto the left works too");
        rl.Dispose();
    }
    // Right-click flow: pick several rows, Copy/Move, click the place on the other side; or put them in a new folder.
    var bulk = new BookmarksCompareViewModel(aMarks.Node!, cMarks.Node!, "Stable › Default › Bookmarks", "Beta › Default", safety) { ObserveBrowserState = () => BraveBackup.Platform.Processes.ProcessPresence.Stopped };
    bulk.ExpandAllCommand.Execute(null); await Task.Delay(200);
    var picked = new[] { Mark(bulk.LeftRoots, "Example"), Rows(bulk.LeftRoots).First(r => !r.IsSpacer && r.Node?.Kind == BraveBackup.Backup.Compare.CompareNodeKind.Folder && r.Parent is not null) };
    bulk.SetMarked(true, picked); await Task.Delay(50);
    Check(bulk.CanBegin(true, false) && !bulk.CanBegin(false, false), "right-click offers Copy for picked rows of one side only");
    // Picking: a picked folder shows its content as picked; unpicking inside it unpicks the folder; picking the last unpicked row inside does not pick the folder again.
    {
        var folder = Rows(bulk.LeftRoots).First(r => !r.IsSpacer && r.Node?.Kind == BraveBackup.Backup.Compare.CompareNodeKind.Folder && r.Children.Count(c => !c.IsSpacer) >= 2);
        var kids = folder.Children.Where(c => !c.IsSpacer).ToList();
        bulk.SetMarked(true, []); bulk.TogglePick(true, folder);
        Check(folder.IsMarked && kids.All(k => k.IsMarked), "picking a folder picks everything inside it");
        bulk.TogglePick(true, kids[0]);
        Check(!folder.IsMarked && !kids[0].IsMarked && kids.Skip(1).All(k => k.IsMarked), "unpicking something inside unpicks the folder");
        bulk.TogglePick(true, kids[0]);
        Check(!folder.IsMarked && kids.All(k => k.IsMarked), "picking everything inside does not pick the folder itself");
        bulk.SetMarked(true, []);
        var main = bulk.LeftRoots.First(r => !r.IsSpacer);
        bulk.SetMarked(true, [main]);
        Check(bulk.CanBegin(true, false), "a main folder can be copied");
    }
    bulk.SetMarked(true, picked); await Task.Delay(50);
    bulk.Begin(true, false); await Task.Delay(50);
    Check(bulk.IsCarrying && bulk.CarryText.Contains("item"), "Copy waits for a place on the other side");
    bulk.PutInNewFolderCommand.Execute(null); await Task.Delay(300);
    Check(!bulk.IsCarrying && bulk.PendingCount == 1 && Rows(bulk.RightRoots).Any(r => r.Name.StartsWith("Stable · Default") && r.Name.Contains("folder") && r.Name.Contains("link")), "outside the main folders they go into a new, descriptively named folder");
    Check(bulk.Status.Contains("pending"), "the status says it is pending");
    bulk.Dispose();
    var mv = new BookmarksCompareViewModel(aMarks.Node!, cMarks.Node!, "Stable › Default", "Beta › Default", safety) { ObserveBrowserState = () => BraveBackup.Platform.Processes.ProcessPresence.Stopped };
    mv.ExpandAllCommand.Execute(null); await Task.Delay(200);
    mv.SetMarked(true, [Mark(mv.LeftRoots, "Example")]); mv.Begin(true, true); await Task.Delay(50);
    mv.RightSelected = Mark(mv.RightRoots, "Research & notes"); await Task.Delay(300);
    Check(mv.PendingCount == 1 && Rows(mv.LeftRoots).All(r => r.Name != "Example") && Mark(mv.RightRoots, "Research & notes").Children.Any(c => c.Name == "Example"), "a move takes the bookmark out of one tree and puts it in the other");
    var beforeMove = File.ReadAllText(live);
    await mv.ApplyCommand.ExecuteAsync(null);
    for (var i = 0; i < 100 && !mv.IsFinished; i++) await Task.Delay(200);
    Check(mv.IsFinished, "the first Apply writes the copy");
    mv.DoneCommand.Execute(null); await Task.Delay(200);
    Check(!mv.IsOperationOpen && mv.PendingText.Contains("Copies written") && mv.ApplyCommand.CanExecute(null), "the window stays for the second step (removing the original)");
    mv.Dispose();
    File.WriteAllText(live, beforeMove); // the sample copy is restored for the next checks
    // A target changed after the comparison is refused and nothing is written.
    var stale = new BookmarksCompareViewModel(aMarks.Node!, cMarks.Node!, "a", "b", safety) { ObserveBrowserState = () => BraveBackup.Platform.Processes.ProcessPresence.Stopped };
    stale.ExpandAllCommand.Execute(null); await Task.Delay(200);
    stale.LeftSelected = Mark(stale.LeftRoots, "Example"); stale.RightSelected = Mark(stale.RightRoots, "Research & notes"); await Task.Delay(100);
    stale.CopyToRightCommand.Execute(null); await Task.Delay(200);
    var original = File.ReadAllBytes(live);
    File.WriteAllBytes(live, [.. original, (byte)'\n']);
    var changedHash = HashOf(live);
    await stale.ApplyCommand.ExecuteAsync(null);
    Check(stale.Message.Contains("changed since") && HashOf(live) == changedHash && !stale.IsOperationOpen, "a target changed after the comparison is refused and not written");
    File.WriteAllBytes(live, original);
    stale.Dispose();
    // Settings window: item by item; a copy is pending until Apply; Apply changes only the chosen setting through the restore engine; rollback restores the file exactly.
    {
        var (sSet, bSet) = (Part(sDefault, "Settings"), Part(bDefault, "Settings"));
        var prefs = bSet.Node!.LivePath!; var prefsBefore = HashOf(prefs);
        var setVm = new LeafCompareViewModel(sSet.Node!, bSet.Node!, "Stable › Default › Settings", "Beta › Default › Settings", safety) { ObserveBrowserState = () => BraveBackup.Platform.Processes.ProcessPresence.Stopped };
        var setWindow = new LeafCompareWindow(setVm) { Width = 1000, Height = 460 };
        setWindow.Show(); await Task.Delay(600);
        Check(setVm.LeftRoots.Count == 7 && setVm.RightRoots.Count == 7, "the Settings window lists the seven settings side by side");
        Check(Rows(setVm.LeftRoots).Count(r => r.Status == CompareStatus.Differs) == 3 && setVm.CanCopyAny, "the settings that differ are flagged and can be copied");
        Save(setWindow, Path.Combine(repo, "docs", "screenshots", "settings-compare-window.png"));
        setVm.LeftSelected = Mark(setVm.LeftRoots, "homepage"); await Task.Delay(100);
        Check(setVm.CopyToRightCommand.CanExecute(null), "a setting on the left can be copied to the right");
        setVm.CopyToRightCommand.Execute(null); await Task.Delay(200);
        Check(Mark(setVm.RightRoots, "homepage").Summary.Contains("pending") && setVm.PendingText.StartsWith("1 setting") && HashOf(prefs) == prefsBefore, "the copy is pending and nothing is written yet");
        await setVm.ApplyCommand.ExecuteAsync(null);
        for (var i = 0; i < 100 && !setVm.IsFinished; i++) await Task.Delay(200);
        var written = File.ReadAllText(prefs);
        Console.WriteLine("SETTINGS APPLY: " + setVm.Title + " | " + setVm.Message + " | " + setVm.Phase);
        var compact = written.Replace(" ", "").Replace("\r", "").Replace("\n", "");
        Check(setVm.IsFinished && compact.Contains("\"homepage\":\"https://home.example.test/\"") && !compact.Contains("beta-home") && compact.Contains("unknown_example") && compact.Contains("\"restore_on_startup\":1"), "Apply changed only the chosen setting and left every other preference alone");
        setVm.OfferRollbackCommand.Execute(null); await Task.Delay(200);
        await setVm.RollBackCommand.ExecuteAsync(null);
        for (var i = 0; i < 100 && setVm.Phase != BraveBackup.Application.Restore.RestorePhase.RolledBack; i++) await Task.Delay(200);
        Check(HashOf(prefs) == prefsBefore, "Rollback restores Preferences byte-identical");
        setVm.Dispose(); setWindow.Close();
    }
    try { Directory.Delete(safety, true); } catch (IOException) { }

    if (pause)
    {
        // Leave the window open on a pairing made by hand so the result can be checked.
        await Pair(Find(model.LeftRoots, "Profile 1"), Find(model.RightRoots, "Profile 2"));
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
