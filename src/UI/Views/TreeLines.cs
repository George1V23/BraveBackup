using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;
using BraveBackup.UI.ViewModels;

namespace BraveBackup.UI.Views;

/// <summary>
/// Draws the dotted connector lines of one Sync &amp; Merge tree row, to the left of its expander. It sits inside the row template and paints outside its
/// own bounds into the indentation. Blank (aligned) rows only carry the vertical lines passing through them.
/// </summary>
public sealed class TreeLines : Control
{
    private const double Indent = 16;

    // Distance from this control to the expander centre of its own row; the same for every level, measured from the first visible expander.
    private static double _expanderOffset = -14;

    private static readonly Pen Pen = new(new SolidColorBrush(Color.Parse("#909090")), 1, new DashStyle([1, 2], 0));

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        LayoutUpdated += Redraw;
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        LayoutUpdated -= Redraw;
        base.OnDetachedFromVisualTree(e);
    }

    private void Redraw(object? sender, System.EventArgs e) => InvalidateVisual();

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        if (DataContext is not CompareTreeItem item) return;
        var chevron = this.FindAncestorOfType<TreeViewItem>()?.GetVisualDescendants().OfType<ToggleButton>().FirstOrDefault(b => b.Name == "PART_ExpandCollapseChevron");
        if (chevron is { IsEffectivelyVisible: true, Bounds.Width: > 0 } && chevron.TranslatePoint(new Point(chevron.Bounds.Width / 2, 0), this) is { } centre)
            _expanderOffset = centre.X;

        var level = 0;
        for (var p = item.Parent; p is not null; p = p.Parent) level++;
        if (level == 0) return;

        var (top, middle, bottom) = (-4d, Bounds.Height / 2, Bounds.Height + 4);
        // Column of the line joining the children of a node at depth k-1 to their parent's expander.
        double Column(int k) => _expanderOffset - (level - k + 1) * Indent;
        void Vertical(double x, double to) => context.DrawLine(Pen, new Point(x, top), new Point(x, to));

        if (item.IsSpacer)
        {
            if (HasLaterSibling(item)) Vertical(Column(level), bottom);
        }
        else
        {
            Vertical(Column(level), HasLaterSibling(item) ? bottom : middle);
            var end = item.Children.Any(c => !c.IsSpacer) ? _expanderOffset - 7 : _expanderOffset + 7;
            context.DrawLine(Pen, new Point(Column(level), middle), new Point(end, middle));
        }

        var depth = level - 1;
        for (var ancestor = item.Parent; ancestor is not null && depth > 0; ancestor = ancestor.Parent, depth--)
            if (HasLaterSibling(ancestor)) Vertical(Column(depth), bottom);
    }

    private static bool HasLaterSibling(CompareTreeItem item) => item.Siblings.Skip(item.Siblings.IndexOf(item) + 1).Any(s => !s.IsSpacer);
}
