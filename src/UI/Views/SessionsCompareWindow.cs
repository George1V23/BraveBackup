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
    private readonly List<(Border Cell, SessionItem? Item, bool Left)> _cells = [];
    private readonly HashSet<SessionItem> _pickedLeft = [], _pickedRight = [];
    private SessionItem? _anchor;
    private readonly TextBlock _status = new() { Opacity = 0.8, Margin = new(6, 4), TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _log = new() { Height = 90 };
    /// <summary>Creates the window for the model.</summary>
    public SessionsCompareWindow(SessionsCompareViewModel model)
    {
        _model = model;
        Title = "Compare sessions"; Width = 1150; Height = 700; MinWidth = 720; MinHeight = 400; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new(6) };
        void Add(string text, Action action, string tip)
        {
            var b = new Button { Content = text }; ToolTip.SetTip(b, tip); b.Click += (_, _) => action(); bar.Children.Add(b);
        }
        Add("Copy to other side", () => model.SendToOtherSide(Picked(), false), "Copies the selected tabs, groups or windows to the facing window or group of the other session");
        Add("Move to other side", () => model.SendToOtherSide(Picked(), true), "Moves them: they are removed here");
        Add("Copy", () => model.Copy(Picked(), false), "Remembers the selection; choose a place on the other side and paste there");
        Add("Cut", () => model.Copy(Picked(), true), "Like Copy, and the items are removed here when pasted");
        Add("Paste on the other side", Paste, "Pastes after the selected tab, into the selected group or window; picked on the source side it goes to the facing item of the other side");
        Add("Clear", () => model.Clear(Picked()), "Removes the selected tabs, groups or windows, or empties a selected session");
        Add("Align", AlignPicked, "Aligns the selected window or group on the left with the one on the right (a group only inside windows that face each other)");
        Add("Unpair", () => { foreach (var n in _pickedLeft.Concat(_pickedRight).ToList()) model.Unpair(n); }, "Ends an alignment made by hand for the selected items");
        Add("Clear alignment", model.ClearAlignment, "Removes every alignment made by hand");
        Add("Undo", model.Undo, "Takes back the last change"); Add("Redo", model.Redo, "Repeats the change that was taken back");

        _scroll.Content = _rows;
        var body = new Border { BorderThickness = new(1), BorderBrush = new SolidColorBrush(Color.Parse("#40808080")), Margin = new(4), Child = _scroll };
        var note = new TextBlock
        {
            Text = "The middle column compares the facing rows: = same   ≠ differs   ◀ only on the left   ▶ only on the right; a blank row faces what the other side lacks.   Ctrl/Shift+click selects several; right-click for the menu. To align two windows (or two groups of aligned windows) by hand, select one on each side and press Align.\n"
                 + "Reordering, pinning and grouping are done in the browser. These changes stay in this window: writing a session into Brave is not supported yet, closing the window discards them.",
            Opacity = 0.65, FontSize = 11, Margin = new(6, 0), TextWrapping = TextWrapping.Wrap
        };
        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top); DockPanel.SetDock(_log, Dock.Bottom); DockPanel.SetDock(_status, Dock.Bottom); DockPanel.SetDock(note, Dock.Bottom);
        dock.Children.Add(bar); dock.Children.Add(_log); dock.Children.Add(_status); dock.Children.Add(note); dock.Children.Add(body);
        Content = dock;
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
        return new ContextMenu { ItemsSource = new object[]
        {
            Item(left ? "Copy to right session" : "Copy to left session", () => _model.SendToOtherSide(Picked(), false)),
            Item(left ? "Move to right session" : "Move to left session", () => _model.SendToOtherSide(Picked(), true)), new Separator(),
            Item("Copy", () => _model.Copy(Picked(), false)), Item("Cut", () => _model.Copy(Picked(), true)), Item("Paste here", Paste), new Separator(),
            Item("Clear", () => _model.Clear(Picked()))
        } };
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
            case SessionItemKind.Session: row.Children.Add(T("🗂")); row.Children.Add(T(n.Title + "  (" + n.Tabs().Count() + " tabs)")); break;
            case SessionItemKind.Window: row.Children.Add(T("🪟")); row.Children.Add(T(n.Title + "  — " + n.Tabs().Count() + " tabs")); break;
            case SessionItemKind.Group:
                var colour = new SolidColorBrush(Color.Parse(Palette[n.Color % Palette.Length]));
                row.Children.Add(new Border { Width = 12, Height = 12, CornerRadius = new(6), Background = colour, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(T(n.Title, brush: colour)); break;
            default:
                row.Children.Add(T(n.Pinned ? "📌" : "·")); row.Children.Add(T(n.Title.Length == 0 ? "(no title)" : n.Title, n.Title.Length == 0 ? 0.5 : 1)); row.Children.Add(T(n.Url, 0.5, size: 11)); break;
        }
        return row;
    }

    private Border Cell(SessionRow r, bool left)
    {
        var item = left ? r.Left : r.Right;
        var tint = item is null ? "#14808080" : r.Sign == "≠" ? "#33D9534F" : r.Sign is "◀" or "▶" ? "#335B8DEF" : "#00000000";
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(r.Depth * 18, 0, 0, 0), Spacing = 4 };
        if (item is { Children.Count: > 0 })
        {
            var arrow = new TextBlock { Text = item.IsExpanded ? "▾" : "▸", Width = 14, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
            arrow.PointerPressed += (_, e) => { var open = !item.IsExpanded; foreach (var side in new[] { r.Left, r.Right }) if (side is not null) side.IsExpanded = open; e.Handled = true; Refresh(); };
            line.Children.Add(arrow);
        }
        else line.Children.Add(new Border { Width = 14 });
        if (item is not null) line.Children.Add(CellContent(item));
        var cell = new Border { Background = new SolidColorBrush(Color.Parse(tint)), Height = 24, BorderThickness = new(1), BorderBrush = Brushes.Transparent, ClipToBounds = true, Child = line, ContextMenu = Menu(left) };
        cell.PointerPressed += (_, e) => Pressed(r, left, e);
        _cells.Add((cell, item, left));
        return cell;
    }

    private void Pressed(SessionRow r, bool left, Avalonia.Input.PointerPressedEventArgs e)
    {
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

    private void ShowPicked()
    {
        var accent = new SolidColorBrush(Color.Parse("#3B82F6"));
        foreach (var (cell, item, _) in _cells) cell.BorderBrush = item is not null && (_pickedLeft.Contains(item) || _pickedRight.Contains(item)) ? accent : Brushes.Transparent;
    }

    private void Refresh()
    {
        var offset = _scroll.Offset; // a rebuild must not jump back to the top
        _rows.Children.Clear(); _cells.Clear(); _pickedLeft.Clear(); _pickedRight.Clear(); _anchor = null;
        foreach (var r in SessionAlignment.Align(_model))
        {
            var grid = new Grid { ColumnDefinitions = new("*,40,*") };
            var sign = new TextBlock
            {
                Text = r.Sign, VerticalAlignment = VerticalAlignment.Center, FontSize = 14,
                Foreground = new SolidColorBrush(Color.Parse(r.Sign switch { "=" => "#909090", "≠" => "#E5534B", _ => "#3FB950" }))
            };
            var middle = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            middle.Children.Add(sign);
            if (r.Manual) { var link = new TextBlock { Text = "🔗", FontSize = 9, VerticalAlignment = VerticalAlignment.Center }; ToolTip.SetTip(link, "Aligned by hand"); middle.Children.Add(link); }
            Grid.SetColumn(middle, 1);
            var rightCell = Cell(r, false); Grid.SetColumn(rightCell, 2);
            grid.Children.Add(Cell(r, true)); grid.Children.Add(middle); grid.Children.Add(rightCell);
            _rows.Children.Add(grid);
        }
        var log = _model.Log.ToList(); _log.ItemsSource = log; _log.IsVisible = log.Count > 0;
        _status.Text = _model.Status;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _scroll.Offset = offset, Avalonia.Threading.DispatcherPriority.Loaded);
    }
}
