using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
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
    private readonly TreeView _leftTree = NewTree(), _rightTree = NewTree();
    private readonly TextBlock _status = new() { Opacity = 0.8, Margin = new(6, 4), TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _log = new() { Height = 90 };
    private bool _leftActive = true;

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
        Add("Copy to other side", () => model.SendToOtherSide(Picked(), false), "Copies the selected tabs, groups or windows into a new window of the other session");
        Add("Move to other side", () => model.SendToOtherSide(Picked(), true), "Moves them: they are removed here");
        Add("Copy", () => model.Copy(Picked(), false), "Remembers the selection; choose a place on the other side and paste there");
        Add("Cut", () => model.Copy(Picked(), true), "Like Copy, and the items are removed here when pasted");
        Add("Paste on the other side", Paste, "Pastes after the selected tab, into the selected group or window, or into a new window of a selected session");
        Add("Clear", () => model.Clear(Picked()), "Removes the selected tabs, groups or windows, or empties a selected session");
        Add("Undo", model.Undo, "Takes back the last change"); Add("Redo", model.Redo, "Repeats the change that was taken back");

        foreach (var (tree, left) in new[] { (_leftTree, true), (_rightTree, false) })
        {
            tree.ContextMenu = Menu(left);
            tree.SelectionChanged += (_, _) => { if (tree.SelectedItems?.Count > 0) { _leftActive = left; (left ? _rightTree : _leftTree).SelectedItems?.Clear(); } };
        }
        var grid = new Grid { ColumnDefinitions = new("*,*") };
        grid.Children.Add(Pane(_leftTree)); var right = Pane(_rightTree); Grid.SetColumn(right, 1); grid.Children.Add(right);
        var note = new TextBlock
        {
            Text = "= same tab   ≠ same address, other title, pin or group   ◀ only on the left   ▶ only on the right.   Ctrl/Shift+click selects several; right-click for the menu.\n"
                 + "Reordering, pinning and grouping are done in the browser. These changes stay in this window: writing a session into Brave is not supported yet, closing the window discards them.",
            Opacity = 0.65, FontSize = 11, Margin = new(6, 0), TextWrapping = TextWrapping.Wrap
        };
        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top); DockPanel.SetDock(_log, Dock.Bottom); DockPanel.SetDock(_status, Dock.Bottom); DockPanel.SetDock(note, Dock.Bottom);
        dock.Children.Add(bar); dock.Children.Add(_log); dock.Children.Add(_status); dock.Children.Add(note); dock.Children.Add(grid);
        Content = dock;
        model.Changed += Refresh; Closed += (_, _) => model.Changed -= Refresh;
        Refresh();
    }

    private static Control Pane(TreeView tree) => new Border { BorderThickness = new(1), BorderBrush = new SolidColorBrush(Color.Parse("#40808080")), Margin = new(4), Child = tree };

    private static TreeView NewTree()
    {
        var tree = new TreeView { SelectionMode = SelectionMode.Multiple };
        tree.Styles.Add(new Style(x => x.OfType<TreeViewItem>()) { Setters = { new Setter(TreeViewItem.IsExpandedProperty, new Binding("IsExpanded") { Mode = BindingMode.TwoWay }) } });
        return tree;
    }

    private TreeView Active => _leftActive ? _leftTree : _rightTree;

    private List<SessionItem> Picked() => (Active.SelectedItems ?? new ArrayList()).Cast<SessionItem>().ToList();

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

    private Control Row(SessionItem n)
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
                var mark = _model.MarkOf(n);
                row.Children.Add(T(mark, brush: new SolidColorBrush(Color.Parse(mark switch { "=" => "#909090", "≠" => "#E5534B", _ => "#3FB950" })), size: 14));
                row.Children.Add(T(n.Pinned ? "📌" : "·")); row.Children.Add(T(n.Title)); row.Children.Add(T(n.Url, 0.5, size: 11)); break;
        }
        return row;
    }

    private void Refresh()
    {
        foreach (var (tree, root) in new[] { (_leftTree, _model.Left), (_rightTree, _model.Right) })
        {
            tree.DataTemplates.Clear();
            tree.DataTemplates.Add(new FuncTreeDataTemplate<SessionItem>((n, _) => Row(n), n => n.Children));
            tree.ItemsSource = new[] { root };
        }
        _log.ItemsSource = _model.Log.ToList();
        _status.Text = _model.Status;
    }
}
