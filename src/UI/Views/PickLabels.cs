using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using BraveBackup.UI.ViewModels;

namespace BraveBackup.UI.Views;

/// <summary>
/// Laid over one tree: writes <see cref="CompareTreeItem.PickText"/> of every visible folder row at the right edge of the visible tree, so the counts stand in
/// one column under the total above the tree and never scroll away sideways. It repaints on every layout pass and does not take the pointer.
/// </summary>
public sealed class PickLabels : Control
{
    /// <summary>Gets or sets the tree whose rows are labelled.</summary>
    public TreeView? Tree { get; set; }

    public PickLabels() { ClipToBounds = true; IsHitTestVisible = false; }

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
        if (Tree is null) return;
        IBrush accent = this.TryFindResource("SystemAccentColor", ActualThemeVariant, out var c) && c is Color color ? new SolidColorBrush(color) : Brushes.DodgerBlue;
        var back = this.TryFindResource("SystemControlBackgroundAltHighBrush", ActualThemeVariant, out var b) && b is IBrush brush ? brush : Brushes.Transparent;
        foreach (var row in Tree.GetVisualDescendants().OfType<Border>().Where(r => r.Classes.Contains("row") && r.DataContext is CompareTreeItem { PickText.Length: > 0 }))
        {
            if (!row.IsEffectivelyVisible || row.TranslatePoint(new Point(0, row.Bounds.Height / 2), this) is not { } at) continue;
            var text = new FormattedText(((CompareTreeItem)row.DataContext!).PickText, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 11, accent);
            var left = Bounds.Width - 6 - text.Width;
            context.DrawRectangle(back, null, new Rect(left - 4, at.Y - text.Height / 2 - 1, text.Width + 8, text.Height + 2));
            context.DrawText(text, new Point(left, at.Y - text.Height / 2));
        }
    }
}
