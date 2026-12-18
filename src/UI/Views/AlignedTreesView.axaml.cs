using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using BraveBackup.UI.ViewModels;
using Avalonia.VisualTree;

namespace BraveBackup.UI.Views;

/// <summary>
/// The two aligned trees with the signs between them and synchronized vertical scrolling; the body of the Sync &amp; Merge window and of the bookmarks
/// window. Its data context is an <see cref="ViewModels.AlignedTreesViewModel"/>.
/// </summary>
public partial class AlignedTreesView : UserControl
{
    /// <summary>Creates the view.</summary>
    public AlignedTreesView()
    {
        InitializeComponent();
        var marks = this.FindControl<AlignmentMarks>("Marks")!;
        marks.LeftTree = this.FindControl<TreeView>("LeftTree");
        marks.RightTree = this.FindControl<TreeView>("RightTree");
        foreach (var (tree, left) in new[] { (marks.LeftTree!, true), (marks.RightTree!, false) }) Wire(tree, left);
        Loaded += (_, _) => SynchronizeScrolling(this.FindControl<TreeView>("LeftTree")!, this.FindControl<TreeView>("RightTree")!);
    }

    // Picked rows go to the view model; right-click picks the row under the pointer first; the menu offers Copy and Move (bookmarks window only).
    private void Wire(TreeView tree, bool left)
    {
        tree.SelectionChanged += (_, _) =>
        {
            if (DataContext is AlignedTreesViewModel model) model.SetMarked(left, tree.SelectedItems!.OfType<CompareTreeItem>().Where(i => !i.IsSpacer).ToList());
        };
        tree.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(tree).Properties.IsRightButtonPressed) return;
            if ((e.Source as Control)?.FindAncestorOfType<TreeViewItem>() is { DataContext: CompareTreeItem { IsSpacer: false } item } && !tree.SelectedItems!.Contains(item))
            { tree.SelectedItems.Clear(); tree.SelectedItems.Add(item); }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var copy = new MenuItem { Header = "Copy to the other side…" };
        var move = new MenuItem { Header = "Move to the other side…" };
        copy.Click += (_, _) => (DataContext as BookmarksCompareViewModel)?.Begin(left, false);
        move.Click += (_, _) => (DataContext as BookmarksCompareViewModel)?.Begin(left, true);
        var menu = new ContextMenu { ItemsSource = new[] { copy, move } };
        menu.Opening += (_, e) =>
        {
            if (DataContext is not BookmarksCompareViewModel model || !model.CanBegin(left, false)) { e.Cancel = true; return; }
            move.IsEnabled = model.CanBegin(left, true);
        };
        tree.ContextMenu = menu;
    }

    /// <summary>Keeps the vertical scroll position of the two trees equal, so facing rows stay side by side while scrolling.</summary>
    private static void SynchronizeScrolling(TreeView left, TreeView right)
    {
        var l = left.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        var r = right.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (l is null || r is null) return;
        var busy = false;
        void Follow(ScrollViewer from, ScrollViewer to)
        {
            if (busy || from.Offset.Y == to.Offset.Y) return;
            busy = true;
            to.Offset = new Vector(to.Offset.X, from.Offset.Y);
            busy = false;
        }
        l.ScrollChanged += (_, _) => Follow(l, r);
        r.ScrollChanged += (_, _) => Follow(r, l);
    }
}
