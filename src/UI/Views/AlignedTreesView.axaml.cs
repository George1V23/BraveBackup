using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using BraveBackup.Backup.Compare;
using BraveBackup.UI.ViewModels;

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
        this.FindControl<PickLabels>("LeftPicks")!.Tree = marks.LeftTree;
        this.FindControl<PickLabels>("RightPicks")!.Tree = marks.RightTree;
        foreach (var (tree, left) in new[] { (marks.LeftTree!, true), (marks.RightTree!, false) })
        {
            Wire(tree, left);
            WireSideScroll(tree, this.FindControl<ScrollBar>(left ? "LeftScroll" : "RightScroll")!);
        }
    }

    // Ties the bar under a tree to the tree's own sideways scrolling, and keeps "bring the row into view" (every click and arrow key) vertical only:
    // sideways only the user scrolls, so the expanders and connector lines do not slide out of view.
    private static void WireSideScroll(TreeView tree, ScrollBar bar) =>
        tree.TemplateApplied += (_, t) =>
        {
            var scroller = tree.GetVisualDescendants().OfType<ScrollViewer>().First(); // the Fluent template does not name it
            var items = t.NameScope.Find<ItemsPresenter>("PART_ItemsPresenter")!;
            items.AddHandler(RequestBringIntoViewEvent, (_, e) => // here, below the scrolling presenter, so it sees the adjusted request
            {
                if (e.TargetObject is not Visual target || target.TranslatePoint(e.TargetRect.Position, items) is not { } at) return;
                e.TargetRect = new Rect(scroller.Offset.X, at.Y, 1, e.TargetRect.Height);
                e.TargetObject = items;
            });
            void Follow()
            {
                bar.Maximum = System.Math.Max(0, scroller.Extent.Width - scroller.Viewport.Width);
                bar.ViewportSize = scroller.Viewport.Width;
                bar.Value = scroller.Offset.X;
                bar.IsVisible = bar.Maximum > 0.5;
            }
            scroller.ScrollChanged += (_, _) => Follow();
            bar.ValueChanged += (_, e) => scroller.Offset = scroller.Offset.WithX(e.NewValue);
        };

    // The row under the pointer, placeholders included.
    private static CompareTreeItem? RowAt(object? source) => (source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext as CompareTreeItem;

    // Ctrl+click picks (or unpicks) a row, the only way to outline rows; right-click opens the Copy / Cut / Paste / Remove menu for the picked rows; a URL that is not picked
    // is picked alone first (the other picks of that side are dropped); a folder is only picked when Copy or Cut is chosen, in addition to the other picks (bookmarks window only).
    private void Wire(TreeView tree, bool left)
    {
        CompareTreeItem? pointed = null;
        tree.AddHandler(PointerPressedEvent, (_, e) =>
        {
            var point = e.GetCurrentPoint(tree).Properties;
            var bookmarks = DataContext as BookmarksCompareViewModel;
            pointed = null;
            if (bookmarks is not null) bookmarks.ActiveLeft = left;
            if (DataContext is not AlignedTreesViewModel model || RowAt(e.Source) is not { } item) return;
            if (point.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Control) && !item.IsSpacer) { model.TogglePick(left, item); e.Handled = true; }
            else if (point.IsRightButtonPressed)
            {
                pointed = item;
                if (bookmarks is not null) bookmarks.HoldPlacing = true; // selecting the row for the menu must not paste into it
                model.ClearSelection(!left); // the menu acts on this side; the other side's highlight would only confuse
                if (bookmarks is not null && item is { IsSpacer: false, IsMarked: false, Node.Kind: not CompareNodeKind.Folder }) model.SetMarked(left, [item]); // a URL outside the picks becomes the only pick, so the menu acts on what is tinted; folders work as before
            }
        }, RoutingStrategies.Tunnel);
        tree.AddHandler(PointerPressedEvent, (_, _) => { if (DataContext is BookmarksCompareViewModel model) model.HoldPlacing = false; }, RoutingStrategies.Bubble, handledEventsToo: true);
        WireDrag(tree, left);
        var content = new MenuItem { Header = "Select content" };
        var copy = new MenuItem { Header = "Copy", InputGesture = new KeyGesture(Key.C, KeyModifiers.Control) };
        var cut = new MenuItem { Header = "Cut", InputGesture = new KeyGesture(Key.X, KeyModifiers.Control) };
        var paste = new MenuItem { Header = "Paste", InputGesture = new KeyGesture(Key.V, KeyModifiers.Control) };
        var remove = new MenuItem { Header = "Remove", InputGesture = new KeyGesture(Key.Delete) };
        remove.TemplateApplied += (_, e) => { if (e.NameScope.Find<TextBlock>("PART_InputGestureText") is { } text) text.Text = "Del"; }; // Avalonia would print "Delete"
        content.Click += (_, _) =>
        {
            if (pointed is null || DataContext is not AlignedTreesViewModel model) return;
            if (AlignedTreesViewModel.IsContentPicked(pointed)) model.ClearContent(left, pointed); else model.SelectContent(left, pointed);
        };
        void Carry(bool move) // Copy / Cut on a row that is not picked adds it to the picks, so what is carried stays tinted
        {
            if (DataContext is not BookmarksCompareViewModel model) return;
            if (pointed is { IsSpacer: false, IsMarked: false } row && model.CanBegin(left, move, row)) model.TogglePick(left, row);
            model.Begin(left, move, pointed);
        }
        copy.Click += (_, _) => Carry(false);
        cut.Click += (_, _) => Carry(true);
        paste.Click += (_, _) => { if (pointed is not null) (DataContext as BookmarksCompareViewModel)?.Paste(left, pointed); };
        remove.Click += (_, _) => (DataContext as BookmarksCompareViewModel)?.Delete(left, pointed);
        var other = left ? "right" : "left";
        var moveHere = new MenuItem { Header = "Move from " + other }; // on a blank row (and only there): takes what faces it on the other side
        var copyHere = new MenuItem { Header = "Copy from " + other };
        moveHere.Click += (_, _) => { if (pointed is not null) (DataContext as BookmarksCompareViewModel)?.TakeFacing(left, pointed, true); };
        copyHere.Click += (_, _) => { if (pointed is not null) (DataContext as BookmarksCompareViewModel)?.TakeFacing(left, pointed, false); };
        var menu = new ContextMenu { ItemsSource = new[] { content, copy, cut, paste, remove, moveHere, copyHere } };
        menu.Opening += (_, e) => // in the bookmarks window the menu always opens: what cannot be done is greyed out and the status bar says why
        {
            if (DataContext is not BookmarksCompareViewModel model) { e.Cancel = true; return; }
            content.Header = pointed is not null && AlignedTreesViewModel.IsContentPicked(pointed) ? "Clear selection" : "Select content";
            content.IsEnabled = pointed is { IsSpacer: false, Node.Kind: CompareNodeKind.Folder } && pointed.Children.Any(c => !c.IsSpacer);
            copy.IsEnabled = model.CanBegin(left, false, pointed);
            cut.IsEnabled = model.CanBegin(left, true, pointed);
            paste.IsEnabled = pointed is not null && model.CanPaste(pointed);
            remove.IsEnabled = model.CanDelete(left, pointed);
            var blank = pointed is { IsSpacer: true };
            foreach (var item in new[] { content, copy, cut, paste, remove }) item.IsVisible = !blank;
            moveHere.IsVisible = copyHere.IsVisible = blank;
            moveHere.IsEnabled = blank && model.CanTakeFacing(left, pointed!, true);
            copyHere.IsEnabled = blank && model.CanTakeFacing(left, pointed!, false);
            if (!model.IsCarrying && model.WhyNot(left, false, pointed) is { } why) model.Status = why;
        };
        tree.ContextMenu = menu;
    }

    // Dragging a row (or the picked rows) with the left button moves it, to a folder of either tree. Handled with the captured pointer inside the window,
    // not with the system drag and drop, whose behaviour differs between desktops.
    private void WireDrag(TreeView tree, bool left)
    {
        (Point At, CompareTreeItem Row)? pressed = null;
        var dragging = false;
        var handle = this.FindControl<Border>("DittoHandle")!;
        void End() { pressed = null; dragging = false; tree.Cursor = null; handle.IsVisible = false; }
        CompareTreeItem? Under(PointerEventArgs e) =>
            this.InputHitTest(e.GetPosition(this)) is Visual under && under.FindAncestorOfType<TreeView>(includeSelf: true) is not null ? RowAt(under) : null;
        tree.AddHandler(PointerPressedEvent, (_, e) =>
        {
            End();
            if (e.GetCurrentPoint(tree).Properties.IsLeftButtonPressed && !e.KeyModifiers.HasFlag(KeyModifiers.Control) && RowAt(e.Source) is { IsSpacer: false } row
                && (e.Source as Visual)?.FindAncestorOfType<ToggleButton>(includeSelf: true) is null) pressed = (e.GetPosition(tree), row);
        }, RoutingStrategies.Tunnel);
        tree.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (pressed is not { } start || DataContext is not BookmarksCompareViewModel model) return;
            if (!e.GetCurrentPoint(tree).Properties.IsLeftButtonPressed) { End(); return; }
            var d = e.GetPosition(tree) - start.At;
            if (!dragging && d.X * d.X + d.Y * d.Y < 64) return;
            dragging = true;
            var why = model.WhyNot(left, true, start.Row);
            var place = Under(e) is { } under && !ReferenceEquals(under, start.Row) ? under : null;
            var there = why is null && place is not null && model.AlreadyAt(left, place, start.Row);
            string? into = null;
            if (why is null && !there && place is not null) (why, into) = model.DropTarget(left, place, start.Row);
            tree.Cursor = why is not null ? DropCursors.No : into is not null ? DropCursors.Into : DropCursors.Move;
            handle.IsVisible = there;
            var at = e.GetPosition(this);
            Canvas.SetLeft(handle, at.X + 14); Canvas.SetTop(handle, at.Y + 10);
            model.Status = why ?? (there ? "〃 Already there: releasing changes nothing."
                : into is not null ? "Release to move into " + into + "." : "Release on a folder, an empty row or a bookmark to move there.");
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        tree.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            var (start, moved) = (pressed, dragging);
            End();
            if (!moved || start is not { } from || DataContext is not BookmarksCompareViewModel model) return;
            if (Under(e) is not { } place || ReferenceEquals(place, from.Row)) { model.Status = "Nothing moved."; return; }
            model.Drop(left, true, place, from.Row);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        tree.PointerCaptureLost += (_, _) => End();
    }
}
