using System.Linq;
using Avalonia;
using Avalonia.Controls;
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
        Loaded += (_, _) => SynchronizeScrolling(this.FindControl<TreeView>("LeftTree")!, this.FindControl<TreeView>("RightTree")!);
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
