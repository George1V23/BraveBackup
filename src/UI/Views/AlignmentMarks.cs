using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using BraveBackup.Backup.Compare;
using BraveBackup.UI.ViewModels;

namespace BraveBackup.UI.Views;

/// <summary>
/// The strip between the two Sync &amp; Merge trees. For every pair of facing rows it draws the comparison sign (= same, ≠ differs, ? not compared yet), whether
/// they were paired by name or by hand. It repaints on every layout pass, so it follows scrolling, expanding and collapsing.
/// </summary>
public sealed class AlignmentMarks : Control
{
    private static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#909090"));
    private static readonly IBrush Red = new SolidColorBrush(Color.Parse("#E5534B"));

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

    /// <summary>A left-click on a pair's sign highlights both rows; a double-click also opens their comparison (the same as Compare…, which says why it cannot when it cannot).</summary>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.ClickCount is not (1 or 2) || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || DataContext is not CompareWindowViewModel model || LeftTree is null || RightTree is null) return;
        var (left, right, y) = (RowCentres(LeftTree), RowCentres(RightTree), e.GetPosition(this).Y);
        var hit = model.RowPairs.Where(p => left.ContainsKey(p.Left) && right.ContainsKey(p.Right))
            .Select(p => (Pair: p, Distance: System.Math.Abs((left[p.Left] + right[p.Right]) / 2 - y)))
            .Where(c => c.Distance <= 11).OrderBy(c => c.Distance).Select(c => c.Pair).FirstOrDefault();
        if (hit is null) return;
        model.LeftSelected = hit.Left; model.RightSelected = hit.Right;
        if (e.ClickCount == 2 && model.CompareCommand.CanExecute(null)) model.CompareCommand.Execute(null);
        e.Handled = true;
    }

    private void Redraw(object? sender, System.EventArgs e) => InvalidateVisual();

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size)); // so the strip receives clicks
        if (DataContext is not CompareWindowViewModel model || LeftTree is null || RightTree is null || model.RowPairs.Count == 0) return;
        var left = RowCentres(LeftTree);
        var right = RowCentres(RightTree);
        foreach (var pair in model.RowPairs)
        {
            if (!left.TryGetValue(pair.Left, out var ly) || !right.TryGetValue(pair.Right, out var ry)) continue;
            var (text, brush) = pair.Status switch
            {
                CompareStatus.Same => ("=", Muted),
                CompareStatus.Differs => ("≠", Red),
                _ => ("?", Muted)
            };
            var glyph = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 14, brush);
            var middle = new Point(Bounds.Width / 2, (ly + ry) / 2);
            context.DrawText(glyph, new Point(middle.X - glyph.Width / 2, middle.Y - glyph.Height / 2));
        }
    }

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
