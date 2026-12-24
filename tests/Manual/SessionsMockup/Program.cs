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
    private List<Node> _clip = []; private List<Node> _cutSources = []; private Node? _clipFrom;
    private bool _leftActive = true;

    public MockWindow()
    {
        Title = "Compare sessions - mockup (in memory, nothing is written)"; Width = 1250; Height = 760;
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new(6) };
        void Button(string text, Action action, string? tip = null) { var b = new Button { Content = text }; if (tip is not null) ToolTip.SetTip(b, tip); b.Click += (_, _) => action(); bar.Children.Add(b); }
        Button("Copy", () => Copy(false)); Button("Cut", () => Copy(true)); Button("Paste on the other side", Paste);
        Button("Copy to other side", () => ToOther(false), "Pastes into a new window of the other session"); Button("Move to other side", () => ToOther(true));
        Button("Clear", Remove, "Removes the selected tabs, groups, windows or the whole session");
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

    // Every kind of component and comparison case, the same as the sample backups Sessions-A / Sessions-B (tests/Fixtures/SampleBrave/README.md):
    // pinned tabs, titled groups of different colours (one collapsed), an untitled group, a tab without title, normal / popup / app windows,
    // identical tabs, tabs on one side only, same address with another title, a group renamed or recoloured, a tab grouped on one side and loose on the other.
    private static Node Sample(bool left)
    {
        var session = new Node(Kind.Session, left ? "Session A" : "Session B");
        Node Group(string title, int color, bool expanded, params Node[] tabs) { var g = new Node(Kind.Group, title, color: color) { IsExpanded = expanded }; foreach (var t in tabs) g.Add(t); return g; }
        Node Window(string title, params Node[] items) { var w = new Node(Kind.Window, title); foreach (var i in items) w.Add(i); return w; }
        var site = (string name) => "https://" + name + ".example.test/";

        var w1 = Window("Window 1", Tab("Mail", site("mail"), true), left ? Tab("Calendar", site("calendar"), true) : Tab("Chat", site("chat"), true));
        w1.Add(Group("Work", 1, true, Tab("Docs", site("docs")), Tab("Tracker", site("tracker")), left ? Tab("Wiki", site("wiki")) : Tab("Reports", site("reports"))));
        w1.Add(Group("Reading", left ? 4 : 2, !left, Tab("News", site("news")), Tab("Blog", site("blog"))));
        w1.Add(Tab("Search", site("search"))).Add(Tab(left ? "Shop - basket" : "Shop - deals", site("shop"))).Add(left ? Tab("Only in A", site("only-a")) : Tab("Only in B", site("only-b")));
        session.Add(w1);

        var w2 = Window("Window 2", Tab("Videos", site("videos")), Tab("Music", site("music")));
        if (left) w2.Add(Group("Travel", 6, true, Tab("Flights", site("flights")), Tab("Hotels", site("hotels"))));
        else w2.Add(Group("Trip", 6, true, Tab("Flights", site("flights")))).Add(Tab("Hotels", site("hotels")));
        session.Add(w2);

        session.Add(Window("Window 3 (popup)", Tab("Chat popup", site("chat-popup"))));
        if (left) session.Add(Window("Window 4 (app)", Tab("Notes app", site("notes"))));
        else session.Add(Window("Window 4 (app popup)", Tab("App popup only in B", site("only-b-app"))));
        if (left)
        {
            // only in A: a group the source stored without title, a tab without title, and groups of the remaining colours
            session.Add(Window("Window 5", Group("Group", 0, true, Tab("", site("untitled"))), Tab("Lonely", site("lonely"))));
            session.Add(Window("Window 6 (all group colours)", Group("Grey", 0, true, Tab("Grey tab", site("grey"))), Group("Red", 2, true, Tab("Red tab", site("red"))), Group("Yellow", 3, true, Tab("Yellow tab", site("yellow"))),
                Group("Pink", 5, true, Tab("Pink tab", site("pink"))), Group("Cyan", 7, true, Tab("Cyan tab", site("cyan"))), Group("Orange", 8, true, Tab("Orange tab", site("orange")))));
        }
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
        TextBlock T(string text, double opacity = 1, IBrush? brush = null, double size = 13)
        {
            var block = new TextBlock { Text = text.Length == 0 ? "(no title)" : text, Opacity = text.Length == 0 ? 0.5 : opacity, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
            if (brush is not null) block.Foreground = brush; // a local null would hide the text
            return block;
        }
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
        var all = (Active.SelectedItems ?? new ArrayList()).Cast<Node>().ToList();
        return all.Where(n => !all.Any(o => !ReferenceEquals(o, n) && n.Within(o))).ToList(); // an item inside a selected item travels with it
    }

    private ContextMenu Menu(bool left)
    {
        MenuItem Item(string text, Action action) { var i = new MenuItem { Header = text }; i.Click += (_, _) => { _leftActive = left; action(); }; return i; }
        return new ContextMenu { ItemsSource = new object[]
        {
            Item("Copy", () => Copy(false)), Item("Cut", () => Copy(true)), Item("Paste", Paste), Item("Clear", Remove), new Separator(),
            Item(left ? "Copy to right session" : "Copy to left session", () => ToOther(false)), Item(left ? "Move to right session" : "Move to left session", () => ToOther(true))
        } };
    }

    // ---- operations -------------------------------------------------------------------------------------------------------------------------------------
    private void Snapshot() { _undo.Push((_left.Clone(), _right.Clone())); _redo.Clear(); }
    private void Undo() { if (_undo.Count == 0) return; _redo.Push((_left, _right)); (_left, _right) = _undo.Pop(); _clip = []; _cutSources = []; Log("Undo"); }
    private void Redo() { if (_redo.Count == 0) return; _undo.Push((_left, _right)); (_left, _right) = _redo.Pop(); _clip = []; _cutSources = []; Log("Redo"); }

    private void Copy(bool cut)
    {
        var picked = Selected(); if (picked.Count == 0) { _status.Text = "Select something first."; return; }
        picked = Carried(picked); _clip = picked.Select(n => n.Clone()).ToList(); _cutSources = cut ? picked : []; _clipFrom = picked[0].Root;
        Log((cut ? "Cut " : "Copied ") + Describe(picked));
    }

    // A session travels as its windows.
    private static List<Node> Carried(List<Node> picked) => picked.SelectMany(n => n.Kind == Kind.Session ? n.Children.ToList() : [n]).ToList();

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
        picked = Carried(picked); _clip = picked.Select(n => n.Clone()).ToList(); _cutSources = cut ? picked : []; _clipFrom = picked[0].Root;
        PasteAt(_leftActive ? _right : _left);
    }

    private void PasteAt(Node target)
    {
        if (ReferenceEquals(target.Root, _clipFrom)) { _status.Text = "Copy and Cut go to the other session (select where to put it there). Reordering and regrouping are done in the browser; use Clear to remove."; return; }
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
        Snapshot(); foreach (var n in picked) { if (n.Kind == Kind.Session) n.Children.Clear(); else n.Parent?.Children.Remove(n); } Log("Cleared " + Describe(picked));
    }
}

