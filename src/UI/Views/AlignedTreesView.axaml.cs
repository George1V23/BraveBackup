using System.Linq;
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
    }

    // Ctrl+click picks (or unpicks) a row without changing the selection; right-click picks the row under the pointer when it is not picked yet and opens
    // the Copy / Move menu (bookmarks window only).
    private void Wire(TreeView tree, bool left)
    {
        tree.AddHandler(PointerPressedEvent, (_, e) =>
        {
            var point = e.GetCurrentPoint(tree).Properties;
            if (DataContext is not AlignedTreesViewModel model || (e.Source as Control)?.FindAncestorOfType<TreeViewItem>() is not { DataContext: CompareTreeItem { IsSpacer: false } item }) return;
            if (point.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { model.TogglePick(left, item); e.Handled = true; }
            else if (point.IsRightButtonPressed && !item.IsMarked) model.SetMarked(left, [item]);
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
}
