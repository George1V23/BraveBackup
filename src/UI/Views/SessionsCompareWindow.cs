using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using BraveBackup.UI.ViewModels;

namespace BraveBackup.UI.Views;

/// <summary>
/// The Compare Sessions window: two sessions as window, tab group and tab trees. It offers only what a browser cannot do: copy or move windows, groups and tabs to
/// the other session and clear them. The edits are a working copy in memory (see <see cref="SessionsCompareViewModel"/>); nothing is written to Brave.
/// </summary>
public sealed class SessionsCompareWindow : Window
{
    private static readonly string[] Palette = ["#8E8E93", "#3B82F6", "#EF4444", "#F59E0B", "#10B981", "#EC4899", "#8B5CF6", "#06B6D4", "#F97316"];
    private readonly SessionsCompareViewModel _model;
    private readonly StackPanel _rows = new();
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private readonly List<(Border Cell, SessionItem? Item, bool Left, SessionItem? Facing)> _cells = [];
    private readonly HashSet<SessionItem> _pickedLeft = [], _pickedRight = [];
    private SessionItem? _anchor;
    private readonly Button _undo, _redo, _discard;
    private readonly TextBlock _status = new() { Opacity = 0.8, Margin = new(6, 4), TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _log = new() { Height = 90 };
    /// <summary>Creates the window for the model.</summary>
    public SessionsCompareWindow(SessionsCompareViewModel model)
    {
        _model = model;
        Title = "Compare sessions"; Width = 1150; Height = 700; MinWidth = 720; MinHeight = 400; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _scroll.Content = _rows;
        Button Tool(string text, Action action, string tip) { var b = new Button { Content = text }; ToolTip.SetTip(b, tip); b.Click += (_, _) => action(); return b; }
        _undo = Tool("Undo", model.Undo, "Takes back the last change (Ctrl+Z)"); _redo = Tool("Redo", model.Redo, "Repeats the change that was taken back (Ctrl+Y)");
        _discard = Tool("Discard changes", model.Discard, "Drops every change and alignment by hand, and the undo history");
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new(6), Children = { _undo, _redo, _discard } };
        DockPanel.SetDock(bar, Dock.Top);
        Content = new DockPanel { Children = { bar, new Border { BorderThickness = new(1), BorderBrush = new SolidColorBrush(Color.Parse("#40808080")), Child = _scroll } } };
        KeyDown += (_, e) =>
        {
            if (e.KeyModifiers == Avalonia.Input.KeyModifiers.Control && e.Key == Avalonia.Input.Key.Z) model.Undo();
            else if (e.KeyModifiers == Avalonia.Input.KeyModifiers.Control && e.Key == Avalonia.Input.Key.Y) model.Redo();
            else return;
            e.Handled = true;
        };
        model.Changed += Refresh; Closed += (_, _) => model.Changed -= Refresh;
        Refresh();
    }

    private HashSet<SessionItem> Side(bool left) => left ? _pickedLeft : _pickedRight;

    private List<SessionItem> Picked() => Side(_leftActive).ToList();

    private bool _leftActive = true;

    private void AlignPicked()
    {
        if (_pickedLeft.Count != 1 || _pickedRight.Count != 1) { _status.Text = "Select one window or group on each side to align them."; return; }
        _model.AlignPair(_pickedLeft.Single(), _pickedRight.Single());
    }

    private void Paste() { if (Picked().FirstOrDefault() is { } target) _model.Paste(target); else _status.Text = "Select the place on the other side first."; }

    private ContextMenu Menu(bool left)
    {
        MenuItem Item(string text, Action action) { var i = new MenuItem { Header = text }; i.Click += (_, _) => { _leftActive = left; action(); }; return i; }
        var align = Item("Align with the selected item on the other side", AlignPicked);
        var merge = Item(left ? "Merge to right" : "Merge to left", () => { if (Picked().FirstOrDefault() is { } n) _model.MergeToOtherSide(n); });
        var menu = new ContextMenu { ItemsSource = new object[]
        {
            Item(left ? "Copy to right session" : "Copy to left session", () => _model.SendToOtherSide(Picked(), false)),
            Item(left ? "Move to right session" : "Move to left session", () => _model.SendToOtherSide(Picked(), true)),
            merge, new Separator(),
            align, Item("Unpair", () => { foreach (var n in Picked()) _model.Unpair(n); }), new Separator(),
            Item("Remove", () => _model.Clear(Picked()))
        } };
        menu.Opening += (_, _) => // an alignment needs one window or group picked on each side
        {
            var ok = _pickedLeft.Count == 1 && _pickedRight.Count == 1 && _model.CanAlign(_pickedLeft.Single(), _pickedRight.Single(), out var why);
            align.IsEnabled = ok;
            merge.IsVisible = _leftActive == left && Side(left).Count == 1 && _model.CanMerge(Side(left).Single());   // hidden without a partner, and on a blank row
            ToolTip.SetTip(align, ok ? null : _pickedLeft.Count == 1 && _pickedRight.Count == 1 ? (_model.CanAlign(_pickedLeft.Single(), _pickedRight.Single(), out var reason) ? null : reason) : "Pick one window or group on each side first.");
        };
        return menu;
    }

    /// <summary>A small drawn icon: unlike an emoji it looks the same at every redraw, whatever font is found for it.</summary>
    private static Control Icon(string path, string colour, bool filled)
    {
        var brush = new SolidColorBrush(Color.Parse(colour));
        return new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(path), Stroke = brush, StrokeThickness = 1.3, Fill = filled ? new SolidColorBrush(Color.Parse(colour), 0.35) : null,
            Width = 14, Height = 14, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center
        };
    }

    private static string PinOrder(SessionItem tab)
    {
        const string digits = "₀₁₂₃₄₅₆₇₈₉";
        var place = (tab.Up(SessionItemKind.Window)?.Tabs().TakeWhile(t => !ReferenceEquals(t, tab)).Count(t => t.Pinned) ?? 0) + 1;
        return string.Concat(place.ToString().Select(c => digits[c - '0']));
    }

    private Control CellContent(SessionItem n)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Opacity = _model.IsCut(n) ? 0.4 : 1 };
        TextBlock T(string text, double opacity = 1, IBrush? brush = null, double size = 13)
        {
            var block = new TextBlock { Text = text, Opacity = opacity, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
            if (brush is not null) block.Foreground = brush; // a local null would hide the text instead of inheriting the theme colour
            return block;
        }
        switch (n.Kind)
        {
            case SessionItemKind.Session: row.Children.Add(Icon("M1,4 L6,4 L7.5,5.5 L15,5.5 L15,13 L1,13 Z", "#E0A030", true)); row.Children.Add(T(n.Title + "  (" + n.Tabs().Count() + " tabs)")); break;
            case SessionItemKind.Window: row.Children.Add(Icon("M1.5,2.5 L14.5,2.5 L14.5,13.5 L1.5,13.5 Z M1.5,5.5 L14.5,5.5", "#5B8DEF", false)); row.Children.Add(T(n.Title + "  — " + n.Tabs().Count() + " tabs")); break;
            case SessionItemKind.Group:
                var colour = new SolidColorBrush(Color.Parse(Palette[n.Color % Palette.Length]));
                row.Children.Add(new Border { Width = 12, Height = 12, CornerRadius = new(6), Background = colour, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(T(n.Title, brush: colour)); break;
            default:
                row.Children.Add(n.Pinned ? Icon("M8,1 L11,4 L9.5,5.5 L10,9 L6,9 L6.5,5.5 L5,4 Z M8,9 L8,15", "#EF4444", true) : T("·"));
                if (n.Pinned) row.Children.Add(T(PinOrder(n), 0.8, size: 10)); // the place among the window's pinned tabs, as the browser keeps them
                row.Children.Add(T(n.Title.Length == 0 ? "(no title)" : n.Title, n.Title.Length == 0 ? 0.5 : 1)); row.Children.Add(T(n.Url, 0.5, size: 11)); break;
        }
        return row;
    }

    private Border Cell(SessionRow r, bool left)
    {
        var item = left ? r.Left : r.Right;
        var tint = item is null ? "#14808080" : r.Sign == "≠" ? "#33D9534F" : r.Sign == "≅" ? "#33D29922" : r.Sign is "◀" or "▶" ? "#335B8DEF" : "#00000000";
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new((left ? r.Depth : r.RightDepth ?? r.Depth) * 18, 0, 0, 0), Spacing = 4 };
        if (item is { Children.Count: > 0 })
        {
            var arrow = new TextBlock { Text = item.IsExpanded ? "▾" : "▸", Width = 14, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
            arrow.PointerPressed += (_, e) => { Toggle(r, item); e.Handled = true; };
            line.Children.Add(arrow);
        }
        else line.Children.Add(new Border { Width = 14 });
        if (item is not null) line.Children.Add(CellContent(item));
        var cell = new Border { Background = new SolidColorBrush(Color.Parse(tint)), Height = 24, BorderThickness = new(1), BorderBrush = Brushes.Transparent, ClipToBounds = true, Child = line, ContextMenu = Menu(left) };
        cell.PointerPressed += (_, e) =>
        {
            Pressed(r, left, e);
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.ClickCount == 1 && item is not null) { _dragFrom = item; _pressAt = e.GetPosition(this); _dragging = false; }
        };
        cell.PointerMoved += (_, e) => Dragged(cell, e);
        cell.PointerReleased += (_, e) => Dropped(e);
        _cells.Add((cell, item, left, left ? r.Right : r.Left));
        return cell;
    }

    /// <summary>Expands or collapses <paramref name="item"/> and the item facing it, so both sides stay in step.</summary>
    private void Toggle(SessionRow r, SessionItem item)
    {
        var open = !item.IsExpanded;
        foreach (var side in new[] { r.Left, r.Right }) if (side is not null) side.IsExpanded = open;
        Refresh();
    }

    private void Pressed(SessionRow r, bool left, Avalonia.Input.PointerPressedEventArgs e)
    {
        if (e.ClickCount == 2 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && (left ? r.Left : r.Right) is { Children.Count: > 0 } twice) { Toggle(r, twice); e.Handled = true; return; } // double-click expands or collapses
        var item = (left ? r.Left : r.Right) ?? (left ? r.Right : r.Left); // a blank row stands for the item that faces it
        if (item is null) return;
        var onLeft = (left ? r.Left : r.Right) is not null ? left : !left;
        var right = e.GetCurrentPoint(this).Properties.IsRightButtonPressed;
        var modifiers = e.KeyModifiers;
        _leftActive = onLeft;
        var picked = Side(onLeft);
        if (right && picked.Contains(item)) { }
        else if (modifiers.HasFlag(Avalonia.Input.KeyModifiers.Control)) { if (!picked.Remove(item)) picked.Add(item); _anchor = item; }
        else if (modifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift) && _anchor is not null)
        {
            var side = _cells.Where(c => c.Left == onLeft && c.Item is not null).Select(c => c.Item!).ToList();
            var a = side.IndexOf(_anchor); var b = side.IndexOf(item);
            if (a >= 0 && b >= 0) { picked.Clear(); foreach (var x in side.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1)) picked.Add(x); }
        }
        else { picked.Clear(); picked.Add(item); _anchor = item; }
        ShowPicked();
    }

    // Drag and drop by hand (pointer capture): a left press on an item, moved a few pixels, then released over another row.
    private SessionItem? _dragFrom;
    private Avalonia.Point _pressAt;
    private bool _dragging;

    /// <summary>The cell under the window position and the item it stands for (a blank cell: its session, so the drop makes a new window there).</summary>
    private (Border Cell, SessionItem Target, SessionItem? Facing, bool Left)? CellAt(Avalonia.Point at)
    {
        foreach (var (cell, item, left, facing) in _cells)
        {
            if (Avalonia.VisualExtensions.TranslatePoint(cell, default, this) is not { } origin || !new Avalonia.Rect(origin, cell.Bounds.Size).Contains(at)) continue;
            return (cell, item ?? (left ? _model.Left : _model.Right), item is null ? facing : null, left);   // a blank cell: Facing is the item beside it
        }
        return null;
    }

    private List<SessionItem> Dragging() => _dragFrom is null ? [] : (_pickedLeft.Contains(_dragFrom) ? _pickedLeft : _pickedRight.Contains(_dragFrom) ? _pickedRight : [_dragFrom]).ToList();

    private void Dragged(Border source, Avalonia.Input.PointerEventArgs e)
    {
        if (_dragFrom is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var at = e.GetPosition(this);
        if (!_dragging && Math.Abs(at.X - _pressAt.X) + Math.Abs(at.Y - _pressAt.Y) < 8) return;
        if (!_dragging) { _dragging = true; e.Pointer.Capture(source); }
        ShowPicked();   // clears the previous drop mark
        if (CellAt(at) is not { } hit) return;
        var ok = _model.DropRefusal(Dragging(), hit.Target).Length == 0;
        hit.Cell.BorderBrush = new SolidColorBrush(Color.Parse(ok ? "#3FB950" : "#E5534B"));
        _status.Text = ok ? "Drop to move into “" + hit.Target.Title + "”" : _model.DropRefusal(Dragging(), hit.Target);
    }

    private void Dropped(Avalonia.Input.PointerReleasedEventArgs e)
    {
        var wasDragging = _dragging; var items = Dragging();
        _dragFrom = null; _dragging = false; e.Pointer.Capture(null);
        if (!wasDragging) return;
        if (CellAt(e.GetPosition(this)) is { } hit) { if (hit.Facing is not null) _model.DropOnBlank(items, hit.Facing, hit.Left); else _model.Drop(items, hit.Target); }
        else ShowPicked();
    }

    private void ShowPicked()
    {
        var accent = new SolidColorBrush(Color.Parse("#3B82F6"));
        foreach (var (cell, item, _, _) in _cells) cell.BorderBrush = item is not null && (_pickedLeft.Contains(item) || _pickedRight.Contains(item)) ? accent : Brushes.Transparent;
    }

    private void Refresh()
    {
        _undo.IsEnabled = _model.CanUndo; _redo.IsEnabled = _model.CanRedo; _discard.IsEnabled = _model.HasChanges;
        var offset = _scroll.Offset; // a rebuild must not jump back to the top
        _rows.Children.Clear(); _cells.Clear(); _pickedLeft.Clear(); _pickedRight.Clear(); _anchor = null;
        foreach (var r in SessionAlignment.Align(_model))
        {
            var grid = new Grid { ColumnDefinitions = new("*,40,*") };
            var sign = new TextBlock
            {
                Text = r.Sign, VerticalAlignment = VerticalAlignment.Center, FontSize = 14,
                Foreground = new SolidColorBrush(Color.Parse(r.Sign switch { "=" or "≃" => "#909090", "≡" => "#2EA8A8", "≅" => "#D29922", ">" or "<" => "#58A6FF", "≠" => "#E5534B", _ => "#3FB950" }))
            };
            var middle = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            middle.Children.Add(sign);
            if (r.Manual) { var link = new TextBlock { Text = "🔗", FontSize = 9, VerticalAlignment = VerticalAlignment.Center }; ToolTip.SetTip(link, "Aligned by hand"); middle.Children.Add(link); }
            Grid.SetColumn(middle, 1);
            var rightCell = Cell(r, false); Grid.SetColumn(rightCell, 2);
            grid.Children.Add(Cell(r, true)); grid.Children.Add(middle); grid.Children.Add(rightCell);
            // a thin line above every window separates the windows from each other and from the session row
            var isWindow = (r.Left ?? r.Right)?.Kind == SessionItemKind.Window;
            _rows.Children.Add(isWindow ? new Border { BorderBrush = new SolidColorBrush(Color.Parse("#60808080")), BorderThickness = new(0, 1, 0, 0), Child = grid } : grid);
        }
        _rows.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.Parse("#60808080")) });   // and one below the last row
        var log = _model.Log.ToList(); _log.ItemsSource = log; _log.IsVisible = log.Count > 0;
        _status.Text = _model.Status;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _scroll.Offset = offset, Avalonia.Threading.DispatcherPriority.Loaded);
    }
}
