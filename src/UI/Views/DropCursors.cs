using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace BraveBackup.UI.Views;

/// <summary>The pointer shapes of a bookmark drag. The "into a folder" shape is drawn here because no system has a standard one.</summary>
internal static class DropCursors
{
    private static Cursor? _into;

    /// <summary>Gets the shape while dragging with no folder under the pointer.</summary>
    public static Cursor Move { get; } = new(StandardCursorType.DragMove);

    /// <summary>Gets the shape over a place that refuses the drop.</summary>
    public static Cursor No { get; } = new(StandardCursorType.No);

    /// <summary>Gets the arrow with a folder, shown over a folder the drop would go into.</summary>
    public static Cursor Into => _into ??= new Cursor(Draw(), new PixelPoint(1, 1));

    /// <summary>Draws the "into a folder" pointer: an arrow with its tip at the top left and a folder below it.</summary>
    internal static RenderTargetBitmap Draw()
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(32, 32));
        using var context = bitmap.CreateDrawingContext();
        context.DrawGeometry(Brushes.White, new Pen(Brushes.Black, 1.5), Geometry.Parse("M1,1 L1,18 L5,14 L8,21 L11,20 L8,13 L14,13 Z"));
        using (context.PushTransform(Matrix.CreateTranslation(9, 9)))
            context.DrawGeometry(new SolidColorBrush(Color.Parse("#F2B230")), new Pen(Brushes.Black, 1), Geometry.Parse("M2,6 L9,6 L11,8 L21,8 L21,19 L2,19 Z"));
        return bitmap;
    }
}
