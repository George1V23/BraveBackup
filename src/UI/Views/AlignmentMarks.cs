using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using BraveBackup.UI.ViewModels;

namespace BraveBackup.UI.Views;

/// <summary>
/// The strip between the two Sync &amp; Merge trees. For every established alignment it draws a connector with a ⇄ sign at the row where the two
/// aligned nodes sit side by side. It repaints on every layout pass, so it follows scrolling, expanding and collapsing.
/// </summary>
public sealed class AlignmentMarks : Control
{
    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#5B8DEF"));
    private static readonly Pen Line = new(Accent, 1.5);

    /// <summary>Gets or sets the left tree whose rows are marked.</summary>
    public TreeView? LeftTree { get; set; }

    /// <summary>Gets or sets the right tree whose rows are marked.</summary>
    public TreeView? RightTree { get; set; }

    public AlignmentMarks() => ClipToBounds = true;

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
        if (DataContext is not CompareWindowViewModel model || LeftTree is null || RightTree is null || model.Alignments.Count == 0) return;
        var left = RowCentres(LeftTree);
        var right = RowCentres(RightTree);
        var glyph = new FormattedText("⇄", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 14, Accent);
        foreach (var (l, r) in model.Alignments)
        {
            if (!left.TryGetValue(l, out var ly) || !right.TryGetValue(r, out var ry)) continue;
            context.DrawLine(Line, new Point(0, ly), new Point(Bounds.Width, ry));
            var middle = new Point(Bounds.Width / 2, (ly + ry) / 2);
            context.DrawRectangle(Background(), null, new Rect(middle.X - 9, middle.Y - 9, 18, 18));
            context.DrawText(glyph, new Point(middle.X - glyph.Width / 2, middle.Y - glyph.Height / 2));
        }
    }

    private static IBrush Background() => new SolidColorBrush(Color.Parse("#FF2B3A55"));

    /// <summary>Vertical centre (in this control's coordinates) of every visible row of <paramref name="tree"/>, keyed by its item.</summary>
    private System.Collections.Generic.Dictionary<CompareTreeItem, double> RowCentres(TreeView tree)
    {
        var centres = new System.Collections.Generic.Dictionary<CompareTreeItem, double>();
        foreach (var row in tree.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("row") && b.DataContext is CompareTreeItem))
            if (row.IsEffectivelyVisible && row.TranslatePoint(new Point(0, row.Bounds.Height / 2), this) is { } p)
                centres[(CompareTreeItem)row.DataContext!] = p.Y;
        return centres;
    }
}
