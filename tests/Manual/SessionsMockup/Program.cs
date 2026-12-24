// Mockup of the "Compare Sessions" window: two sessions side by side as Window > (Group) > Tab trees, with copy / cut / paste, reorder, pin, group, ungroup,
// remove, undo and redo on made-up data, all in memory. Run: dotnet run --project tests/Manual/SessionsMockup
using System.Collections;
using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

AppBuilder.Configure<MockApp>().UsePlatformDetect().WithInterFont().StartWithClassicDesktopLifetime(args);

enum Kind { Session, Window, Group, Tab }

sealed class Node(Kind kind, string title, string url = "", bool pinned = false, int color = 0)
{
    public Kind Kind { get; } = kind;
    public string Title { get; set; } = title;
    public string Url { get; set; } = url;
    public bool Pinned { get; set; } = pinned;
    public int Color { get; set; } = color;
    public bool IsExpanded { get; set; } = true;
    public Node? Parent { get; set; }
    public ObservableCollection<Node> Children { get; } = [];

    public Node Add(Node child) { child.Parent = this; Children.Add(child); return this; }
    public void Insert(int index, Node child) { child.Parent = this; Children.Insert(Math.Clamp(index, 0, Children.Count), child); }
    public Node Root => Parent is null ? this : Parent.Root;
    public Node? Up(Kind kind) { for (var n = this; n is not null; n = n.Parent) if (n.Kind == kind) return n; return null; }
    public bool Within(Node other) { for (var n = this; n is not null; n = n.Parent) if (ReferenceEquals(n, other)) return true; return false; }
    public IEnumerable<Node> Tabs() => Kind == Kind.Tab ? [this] : Children.SelectMany(c => c.Tabs());
    public Node Clone()
    {
        var copy = new Node(Kind, Title, Url, Pinned, Color) { IsExpanded = IsExpanded };
        foreach (var c in Children) copy.Add(c.Clone());
        return copy;
    }
}

sealed class MockApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.MainWindow = new MockWindow();
        base.OnFrameworkInitializationCompleted();
    }
}

sealed class MockWindow : Window
{
    private static readonly string[] Palette = ["#8E8E93", "#3B82F6", "#EF4444", "#F59E0B", "#10B981", "#EC4899", "#8B5CF6", "#06B6D4", "#F97316"];
    private Node _left = Sample(true), _right = Sample(false);
    private readonly TreeView _leftTree = NewTree(), _rightTree = NewTree();
    private readonly ObservableCollection<string> _log = [];
    private readonly TextBlock _status = new() { Opacity = 0.8, Margin = new(6, 4) };
    private readonly Stack<(Node L, Node R)> _undo = new(), _redo = new();
    private List<Node> _clip = []; private List<Node> _cutSources = [];
    private bool _leftActive = true;

    public MockWindow()
    {
        Title = "Compare sessions - mockup (in memory, nothing is written)"; Width = 1250; Height = 760;
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new(6) };
        void Button(string text, Action action, string? tip = null) { var b = new Button { Content = text }; if (tip is not null) ToolTip.SetTip(b, tip); b.Click += (_, _) => action(); bar.Children.Add(b); }
        Button("Copy", () => Copy(false)); Button("Cut", () => Copy(true)); Button("Paste", Paste);
        Button("Copy to other side", () => ToOther(false), "Pastes into a new window of the other session"); Button("Move to other side", () => ToOther(true));
        Button("Remove", Remove); Button("▲", () => Shift(-1)); Button("▼", () => Shift(1));
        Button("Pin / Unpin", Pin); Button("Group tabs", GroupTabs, "Puts the selected tabs of one window into a new group"); Button("Ungroup", Ungroup);
        Button("Undo", Undo); Button("Redo", Redo); Button("Reset sample", () => { Snapshot(); (_left, _right) = (Sample(true), Sample(false)); _clip = []; _cutSources = []; Log("Sample data restored"); });
        foreach (var (tree, left) in new[] { (_leftTree, true), (_rightTree, false) })
        {
            tree.ContextMenu = Menu(left);
            tree.SelectionChanged += (_, _) => { if (tree.SelectedItems?.Count > 0) { _leftActive = left; (left ? _rightTree : _leftTree).SelectedItems?.Clear(); Status(); } };
        }
        var grid = new Grid { ColumnDefinitions = new("*,*") };
        grid.Children.Add(Pane(_leftTree)); var right = Pane(_rightTree); Grid.SetColumn(right, 1); grid.Children.Add(right);
        var log = new ListBox { ItemsSource = _log, Height = 120 };
        var legend = new TextBlock { Text = "= same tab (address, title, pin, group)   ≠ same address, different title/pin/group   ◀ only on the left   ▶ only on the right   |   Ctrl/Shift+click selects several   |   right-click for the menu", Opacity = 0.6, FontSize = 11, Margin = new(6, 0) };
        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top); DockPanel.SetDock(log, Dock.Bottom); DockPanel.SetDock(_status, Dock.Bottom); DockPanel.SetDock(legend, Dock.Bottom);
        dock.Children.Add(bar); dock.Children.Add(log); dock.Children.Add(_status); dock.Children.Add(legend); dock.Children.Add(grid);
        Content = dock; Refresh();
    }

    private static Control Pane(TreeView tree) => new Border { BorderThickness = new(1), BorderBrush = new SolidColorBrush(Color.Parse("#40808080")), Margin = new(4), Child = tree };

    private static TreeView NewTree()
    {
        var tree = new TreeView { SelectionMode = SelectionMode.Multiple };
        tree.Styles.Add(new Style(x => x.OfType<TreeViewItem>()) { Setters = { new Setter(TreeViewItem.IsExpandedProperty, new Binding("IsExpanded") { Mode = BindingMode.TwoWay }) } });
        return tree;
    }

    // ---- data -------------------------------------------------------------------------------------------------------------------------------------------
    private static Node Tab(string title, string url, bool pinned = false) => new(Kind.Tab, title, url, pinned);

    private static Node Sample(bool left)
    {
        var session = new Node(Kind.Session, left ? "Brave Stable · Personal — Session_13 (last persisted)" : "Brave Nightly · Personal — Session_7 (last persisted)");
        var w1 = new Node(Kind.Window, "Window 1");
        w1.Add(Tab("Gmail", "https://mail.google.com/", true)).Add(Tab("GitHub", "https://github.com/", true));
        var work = new Node(Kind.Group, "Work", color: 1);
        work.Add(Tab("Jira board", "https://jira.example.com/board")).Add(Tab("Pull requests", "https://github.com/pulls"));
        if (left) work.Add(Tab("Wiki", "https://wiki.example.com/"));
        w1.Add(work).Add(Tab("Docs: Avalonia", "https://docs.avaloniaui.net/"));
        var w2 = new Node(Kind.Window, "Window 2");
        var read = new Node(Kind.Group, "Reading", color: 4);
        read.Add(Tab("Hacker News", "https://news.ycombinator.com/")).Add(Tab(left ? "Lobsters" : "Lobste.rs", "https://lobste.rs/"));
        w2.Add(read).Add(Tab("YouTube", "https://youtube.com/", false));
        if (!left) w2.Add(Tab("Only on the right", "https://right-only.example/"));
        session.Add(w1).Add(w2);
        if (left) session.Add(new Node(Kind.Window, "Window 3").Add(Tab("Maps", "https://maps.example.com/")).Add(Tab("Weather", "https://weather.example.com/")));
        if (!left) w1.Children[3].Pinned = false;
        return session;
    }

    // ---- display ----------------------------------------------------------------------------------------------------------------------------------------
    private string StatusOf(Node tab, Node otherRoot)
    {
        var match = otherRoot.Tabs().FirstOrDefault(t => t.Url == tab.Url);
        if (match is null) return ReferenceEquals(tab.Root, _left) ? "◀" : "▶";
        var same = match.Title == tab.Title && match.Pinned == tab.Pinned && (match.Parent?.Kind == Kind.Group ? match.Parent.Title : "") == (tab.Parent?.Kind == Kind.Group ? tab.Parent.Title : "");
        return same ? "=" : "≠";
    }

    private Control Row(Node n)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Opacity = _cutSources.Any(c => ReferenceEquals(c, n)) ? 0.4 : 1 };
        TextBlock T(string text, double opacity = 1, IBrush? brush = null, double size = 13) => new() { Text = text, Opacity = opacity, Foreground = brush, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        switch (n.Kind)
        {
            case Kind.Session: row.Children.Add(T("🗂")); row.Children.Add(T(n.Title + "  (" + n.Tabs().Count() + " tabs)", brush: null)); break;
            case Kind.Window: row.Children.Add(T("🪟")); row.Children.Add(T(n.Title + "  — " + n.Tabs().Count() + " tabs")); break;
            case Kind.Group: row.Children.Add(new Border { Width = 12, Height = 12, CornerRadius = new(6), Background = new SolidColorBrush(Color.Parse(Palette[n.Color % Palette.Length])), VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(T(n.Title, brush: new SolidColorBrush(Color.Parse(Palette[n.Color % Palette.Length])))); break;
            default:
                var other = ReferenceEquals(n.Root, _left) ? _right : _left; var s = StatusOf(n, other);
                row.Children.Add(T(s, brush: new SolidColorBrush(Color.Parse(s switch { "=" => "#909090", "≠" => "#E5534B", _ => "#3FB950" })), size: 14));
                row.Children.Add(T(n.Pinned ? "📌" : "·")); row.Children.Add(T(n.Title)); row.Children.Add(T(n.Url, 0.5, size: 11)); break;
        }
        return row;
    }

    private void Refresh()
    {
        foreach (var node in new[] { _left, _right }) Normalize(node);
        foreach (var (tree, root) in new[] { (_leftTree, _left), (_rightTree, _right) })
        {
            tree.DataTemplates.Clear();
            tree.DataTemplates.Add(new FuncTreeDataTemplate<Node>((n, _) => Row(n), n => n.Children));
            tree.ItemsSource = new[] { root };
        }
        Status();
    }

    // A browser keeps pinned tabs first and has no empty groups or windows.
    private static void Normalize(Node session)
    {
        foreach (var window in session.Children.ToList())
        {
            foreach (var group in window.Children.Where(c => c.Kind == Kind.Group && c.Children.Count == 0).ToList()) window.Children.Remove(group);
            var pinned = window.Children.Where(c => c.Kind == Kind.Tab && c.Pinned).ToList();
            foreach (var tab in pinned) window.Children.Remove(tab);
            for (var i = 0; i < pinned.Count; i++) window.Children.Insert(i, pinned[i]);
            if (window.Children.Count == 0) session.Children.Remove(window);
        }
        var n = 1; foreach (var window in session.Children) window.Title = "Window " + n++;
    }

    private void Status() => _status.Text = Selected().Count == 0 ? "Nothing selected." : $"{Selected().Count} selected on the {(_leftActive ? "left" : "right")}" + (_clip.Count > 0 ? $"   |   clipboard: {_clip.Count} {_clip[0].Kind.ToString().ToLowerInvariant()}(s){(_cutSources.Count > 0 ? " (cut)" : "")}" : "");
    private void Log(string text) { _log.Insert(0, DateTime.Now.ToString("HH:mm:ss") + "  " + text); Refresh(); }

    private TreeView Active => _leftActive ? _leftTree : _rightTree;
    private List<Node> Selected()
    {
        var all = (Active.SelectedItems ?? new ArrayList()).Cast<Node>().Where(n => n.Kind != Kind.Session).ToList();
        return all.Where(n => !all.Any(o => !ReferenceEquals(o, n) && n.Within(o))).ToList(); // an item inside a selected item travels with it
    }

    private ContextMenu Menu(bool left)
    {
        MenuItem Item(string text, Action action) { var i = new MenuItem { Header = text }; i.Click += (_, _) => { _leftActive = left; action(); }; return i; }
        return new ContextMenu { ItemsSource = new object[]
        {
            Item("Copy", () => Copy(false)), Item("Cut", () => Copy(true)), Item("Paste", Paste), Item("Remove", Remove), new Separator(),
            Item(left ? "Copy to right session" : "Copy to left session", () => ToOther(false)), Item(left ? "Move to right session" : "Move to left session", () => ToOther(true)), new Separator(),
            Item("Pin / Unpin", Pin), Item("Group tabs", GroupTabs), Item("Ungroup", Ungroup), Item("Move up", () => Shift(-1)), Item("Move down", () => Shift(1))
        } };
    }

    // ---- operations -------------------------------------------------------------------------------------------------------------------------------------
    private void Snapshot() { _undo.Push((_left.Clone(), _right.Clone())); _redo.Clear(); }
    private void Undo() { if (_undo.Count == 0) return; _redo.Push((_left, _right)); (_left, _right) = _undo.Pop(); _clip = []; _cutSources = []; Log("Undo"); }
    private void Redo() { if (_redo.Count == 0) return; _undo.Push((_left, _right)); (_left, _right) = _redo.Pop(); _clip = []; _cutSources = []; Log("Redo"); }

    private void Copy(bool cut)
    {
        var picked = Selected(); if (picked.Count == 0) { _status.Text = "Select something first."; return; }
        _clip = picked.Select(n => n.Clone()).ToList(); _cutSources = cut ? picked : [];
        Log((cut ? "Cut " : "Copied ") + Describe(picked));
    }

    private static string Describe(List<Node> nodes) => nodes.Count == 1 ? nodes[0].Kind.ToString().ToLowerInvariant() + " “" + nodes[0].Title + "”" : nodes.Count + " items";

    private void Paste()
    {
        if (_clip.Count == 0) { _status.Text = "Nothing to paste: use Copy or Cut first."; return; }
        var target = Selected().FirstOrDefault() ?? (Active.ItemsSource as IEnumerable<Node>)?.First();
        if (target is null) return;
        PasteAt(target);
    }

    private void ToOther(bool cut)
    {
        var picked = Selected(); if (picked.Count == 0) { _status.Text = "Select something first."; return; }
        _clip = picked.Select(n => n.Clone()).ToList(); _cutSources = cut ? picked : [];
        PasteAt(_leftActive ? _right : _left);
    }

    private void PasteAt(Node target)
    {
        if (_cutSources.Any(c => target.Within(c))) { _status.Text = "A cut item cannot be pasted into itself."; return; }
        Snapshot();
        var session = target.Root; var sessionTarget = target.Kind == Kind.Session;
        foreach (var piece in _clip.Select(n => n.Clone()))
        {
            Node container; var index = int.MaxValue;
            switch (piece.Kind)
            {
                case Kind.Window: container = session; index = sessionTarget ? int.MaxValue : session.Children.IndexOf(target.Up(Kind.Window)!) + 1; break;
                case Kind.Group when sessionTarget: container = NewWindow(session); break;
                case Kind.Tab when sessionTarget: container = NewWindow(session); break;
                case Kind.Group: container = target.Up(Kind.Window)!; index = target.Kind == Kind.Window ? int.MaxValue : container.Children.IndexOf(target.Up(Kind.Group) ?? target) + 1; break;
                default: // a tab goes after the tab it is pasted on, into the group or window it is pasted on
                    if (target.Kind == Kind.Tab) { container = target.Parent!; index = container.Children.IndexOf(target) + 1; }
                    else container = target;
                    break;
            }
            container.Insert(index == int.MaxValue ? container.Children.Count : index, piece);
        }
        foreach (var source in _cutSources) source.Parent?.Children.Remove(source);
        var text = (_cutSources.Count > 0 ? "Moved " : "Pasted ") + Describe(_clip) + " into “" + target.Title + "”";
        _cutSources = [];
        Log(text);
    }

    private static Node NewWindow(Node session) { var w = new Node(Kind.Window, "Window"); session.Add(w); return w; }

    private void Remove()
    {
        var picked = Selected(); if (picked.Count == 0) return;
        Snapshot(); foreach (var n in picked) n.Parent?.Children.Remove(n); Log("Removed " + Describe(picked));
    }

    private void Shift(int by)
    {
        var picked = Selected(); if (picked.Count != 1) { _status.Text = "Select one item to move it up or down."; return; }
        var n = picked[0]; var list = n.Parent!.Children; var at = list.IndexOf(n); var to = at + by;
        if (to < 0 || to >= list.Count) return;
        Snapshot(); list.Move(at, to); Log("Moved “" + n.Title + "” " + (by < 0 ? "up" : "down"));
    }

    private void Pin()
    {
        var tabs = Selected().SelectMany(n => n.Tabs()).ToList(); if (tabs.Count == 0) return;
        Snapshot(); var pin = tabs.Any(t => !t.Pinned);
        foreach (var t in tabs) { t.Pinned = pin; if (pin && t.Parent?.Kind == Kind.Group) { var window = t.Up(Kind.Window)!; t.Parent.Children.Remove(t); window.Add(t); } } // a pinned tab leaves its group
        Log((pin ? "Pinned " : "Unpinned ") + tabs.Count + " tab(s)");
    }

    private void GroupTabs()
    {
        var tabs = Selected().Where(n => n.Kind == Kind.Tab).ToList();
        if (tabs.Count == 0 || tabs.Select(t => t.Up(Kind.Window)).Distinct().Count() != 1 || tabs.Any(t => t.Pinned)) { _status.Text = "Select unpinned tabs of one window to group them."; return; }
        Snapshot(); var window = tabs[0].Up(Kind.Window)!; var first = tabs[0];
        var at = window.Children.IndexOf(first.Parent!.Kind == Kind.Group ? first.Parent : first);
        var group = new Node(Kind.Group, "New group", color: new Random().Next(1, Palette.Length));
        foreach (var t in tabs) { t.Parent!.Children.Remove(t); group.Add(t); }
        window.Insert(at, group); Log("Grouped " + tabs.Count + " tab(s)");
    }

    private void Ungroup()
    {
        var groups = Selected().Where(n => n.Kind == Kind.Group).ToList(); if (groups.Count == 0) { _status.Text = "Select a group to ungroup."; return; }
        Snapshot();
        foreach (var g in groups) { var window = g.Parent!; var at = window.Children.IndexOf(g); window.Children.Remove(g); foreach (var t in g.Children.ToList()) window.Insert(at++, t.Also(x => x.Parent = null)); }
        Log("Ungrouped " + groups.Count + " group(s)");
    }
}

static class Extensions { public static T Also<T>(this T value, Action<T> action) { action(value); return value; } }
