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
        KeyDown += (_, e) => // Ctrl+C / Ctrl+X / Delete act on the side that has picked rows
        {
            if (DataContext is not BookmarksCompareViewModel model) return;
            var left = model.MarkedLeft.Count > 0;
            if (e.Key == Key.Delete) model.Delete(left);
            else if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is Key.C or Key.X) model.Begin(left, e.Key == Key.X);
            else return;
            e.Handled = true;
        };
        foreach (var (tree, left) in new[] { (marks.LeftTree!, true), (marks.RightTree!, false) }) Wire(tree, left);
    }

    // Ctrl+click picks (or unpicks) a row without changing the selection; right-click picks the row under the pointer when it is not picked yet and opens
    // the Copy / Cut / Delete menu (bookmarks window only).
    private void Wire(TreeView tree, bool left)
    {
        tree.AddHandler(PointerPressedEvent, (_, e) =>
        {
            var point = e.GetCurrentPoint(tree).Properties;
            if (DataContext is not AlignedTreesViewModel model || (e.Source as Control)?.FindAncestorOfType<TreeViewItem>() is not { DataContext: CompareTreeItem { IsSpacer: false } item }) return;
            if (point.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { model.TogglePick(left, item); e.Handled = true; }
            else if (point.IsRightButtonPressed)
            {
                if (!item.IsMarked) model.SetMarked(left, [item]);
                model.ClearSelection(!left); // the menu acts on the picked rows; the other side's highlight would only confuse
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        WireDrag(tree, left);
        var copy = new MenuItem { Header = "Copy", InputGesture = new KeyGesture(Key.C, KeyModifiers.Control) };
        var cut = new MenuItem { Header = "Cut", InputGesture = new KeyGesture(Key.X, KeyModifiers.Control) };
        var delete = new MenuItem { Header = "Delete", InputGesture = new KeyGesture(Key.Delete) };
        copy.Click += (_, _) => (DataContext as BookmarksCompareViewModel)?.Begin(left, false);
        cut.Click += (_, _) => (DataContext as BookmarksCompareViewModel)?.Begin(left, true);
        delete.Click += (_, _) => (DataContext as BookmarksCompareViewModel)?.Delete(left);
        var menu = new ContextMenu { ItemsSource = new[] { copy, cut, delete } };
        menu.Opening += (_, e) =>
        {
            if (DataContext is not BookmarksCompareViewModel model || !(model.CanBegin(left, false) || model.CanDelete(left))) { e.Cancel = true; return; }
            copy.IsEnabled = model.CanBegin(left, false);
            cut.IsEnabled = model.CanBegin(left, true);
            delete.IsEnabled = model.CanDelete(left);
        };
        tree.ContextMenu = menu;
    }

    private static readonly DataFormat<string> DragFormat = DataFormat.CreateStringApplicationFormat("bravebackup-bookmarks-side");

    // Drag the picked rows (or the row under the pointer) to the other tree: Copy by default, Shift moves, like dragging between drives in a file manager.
    private void WireDrag(TreeView tree, bool left)
    {
        PointerPressedEventArgs? pressed = null;
        tree.AddHandler(PointerPressedEvent, (_, e) =>
        {
            pressed = e.GetCurrentPoint(tree).Properties.IsLeftButtonPressed && !e.KeyModifiers.HasFlag(KeyModifiers.Control)
                && (e.Source as Control)?.FindAncestorOfType<TreeViewItem>() is { DataContext: CompareTreeItem { IsSpacer: false } } ? e : null;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        tree.PointerReleased += (_, _) => pressed = null;
        tree.PointerMoved += async (_, e) =>
        {
            if (pressed is not { } start || DataContext is not BookmarksCompareViewModel model) return;
            if (!e.GetCurrentPoint(tree).Properties.IsLeftButtonPressed) { pressed = null; return; }
            var d = e.GetPosition(tree) - start.GetPosition(tree);
            if (d.X * d.X + d.Y * d.Y < 64) return;
            pressed = null;
            if ((start.Source as Control)?.FindAncestorOfType<TreeViewItem>()?.DataContext is CompareTreeItem { IsMarked: false } item) model.SetMarked(left, [item]);
            if (!model.CanBegin(left, false)) return;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(DragFormat, left ? "L" : "R"));
            await DragDrop.DoDragDropAsync(start, data, DragDropEffects.Copy | DragDropEffects.Move);
        };
        DragDrop.SetAllowDrop(tree, true);
        tree.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            var move = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            var ok = DropTarget(e, left) is { } t && DataContext is BookmarksCompareViewModel model && (model.WhyNot(t.FromLeft, move) is not { } why || Say(model, why));
            e.DragEffects = ok ? (move ? DragDropEffects.Move : DragDropEffects.Copy) : DragDropEffects.None;
            e.Handled = true;
        });
        tree.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (DropTarget(e, left) is { } t && DataContext is BookmarksCompareViewModel model) model.Drop(t.FromLeft, e.KeyModifiers.HasFlag(KeyModifiers.Shift), t.Place);
            e.Handled = true;
        });
    }

    private static bool Say(BookmarksCompareViewModel model, string why) { model.Status = why; return false; }

    // The row under the pointer and the side the drag came from; null when the drag is not from the other tree.
    private static (bool FromLeft, CompareTreeItem Place)? DropTarget(DragEventArgs e, bool dropLeft) =>
        e.DataTransfer.TryGetValue(DragFormat) is { } from && (from == "L") != dropLeft
        && (e.Source as Control)?.FindAncestorOfType<TreeViewItem>()?.DataContext is CompareTreeItem place ? (from == "L", place) : null;
}
