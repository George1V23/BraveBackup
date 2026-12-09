using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using System.Linq;
using BraveBackup.Backup.Discovery;
using BraveBackup.UI.ViewModels;

namespace BraveBackup.UI.Views;

/// <summary>The Sync &amp; Merge window: two Brave sources compared as one aligned tree. Closing it deletes the working copies.</summary>
public partial class SyncMergeWindow : Window
{
    /// <summary>Creates the designer instance with no installations.</summary>
    public SyncMergeWindow() : this([]) { }

    /// <summary>Creates the window for the discovered installations.</summary>
    public SyncMergeWindow(IReadOnlyList<BraveAppInfo> installations)
    {
        InitializeComponent();
        var model = new CompareWindowViewModel(installations);
        DataContext = model;
        model.OpenBookmarks = (left, right, leftTitle, rightTitle) =>
            new BookmarksCompareWindow(new BookmarksCompareViewModel(left, right, leftTitle, rightTitle)).Show(this);
        Closed += (_, _) => model.Dispose();
        Opened += (_, _) => SynchronizeScrolling(this.FindControl<TreeView>("LeftTree")!, this.FindControl<TreeView>("RightTree")!);
        var marks = this.FindControl<AlignmentMarks>("Marks")!;
        marks.LeftTree = this.FindControl<TreeView>("LeftTree");
        marks.RightTree = this.FindControl<TreeView>("RightTree");
    }

    private CompareWindowViewModel Model => (CompareWindowViewModel)DataContext!;
    private void PlaceSign(object? s, Avalonia.Interactivity.RoutedEventArgs e) => Model.TeachPlaceSign();
    private void RemoveSign(object? s, Avalonia.Interactivity.RoutedEventArgs e) => Model.TeachRemoveSign();
    private void LeftBlank(object? s, Avalonia.Interactivity.RoutedEventArgs e) => Model.TeachInsertBlank(Model.LeftSelected);
    private void RightBlank(object? s, Avalonia.Interactivity.RoutedEventArgs e) => Model.TeachInsertBlank(Model.RightSelected);
    private void LeftUnblank(object? s, Avalonia.Interactivity.RoutedEventArgs e) => Model.TeachRemoveBlank(Model.LeftSelected);
    private void RightUnblank(object? s, Avalonia.Interactivity.RoutedEventArgs e) => Model.TeachRemoveBlank(Model.RightSelected);
    private void LeftUp(object? s, Avalonia.Interactivity.RoutedEventArgs e) => Model.TeachMove(Model.LeftSelected, -1);
    private void RightUp(object? s, Avalonia.Interactivity.RoutedEventArgs e) => Model.TeachMove(Model.RightSelected, -1);
    private void LeftDown(object? s, Avalonia.Interactivity.RoutedEventArgs e) => Model.TeachMove(Model.LeftSelected, 1);
    private void RightDown(object? s, Avalonia.Interactivity.RoutedEventArgs e) => Model.TeachMove(Model.RightSelected, 1);

    /// <summary>Keeps the vertical scroll position of the two trees equal, so aligned rows stay side by side while scrolling.</summary>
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
