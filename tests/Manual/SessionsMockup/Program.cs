// Opens the real "Compare Sessions" window on made-up sessions held in memory (nothing is read from or written to any profile or file), so every feature of the
// window can be tried by hand: aligned rows with signs in the middle, alignment by hand, copy / cut / paste / move, clear, undo and redo.
// The two sessions cover every kind of component and comparison case, the same as the sample backups Sessions-A / Sessions-B (tests/Fixtures/SampleBrave/README.md).
// Run: dotnet run --project tests/Manual/SessionsMockup
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using BraveBackup.Backup.Compare;
using BraveBackup.Core.Portable;
using BraveBackup.UI;
using BraveBackup.UI.ViewModels;
using BraveBackup.UI.Views;

return AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont()
    .AfterSetup(_ => ((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Startup += (_, _) =>
    {
        var desktop = (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
        // The app's own main window is replaced, so the lifetime shows only the comparison window and exits when it closes.
        desktop.MainWindow = new SessionsCompareWindow(new SessionsCompareViewModel(Component(Session(true)), Component(Session(false)), "Session A", "Session B"));
    }).StartWithClassicDesktopLifetime(args);

static CompareNode Component(PortableSession session) =>
    new(CompareNodeKind.Component, "sessions", "Sessions", "", null, "sessions", []) { Leaves = ComponentLeaves.Sessions(session) };

// A = left, B = right. Window types: 0 normal, 1 popup, 2 app, 4 app popup.
static PortableSession Session(bool a)
{
    var ids = 100;
    var groups = new Dictionary<string, SessionGroupData>();
    SessionGroupData Group(string key, string? title, uint color, bool collapsed = false) =>
        groups[key] = new(key.PadRight(32, '0'), title, title is null ? null : color, title is null ? null : collapsed);
    SessionTabData Tab(int index, string name, string title, bool pinned = false, string? group = null) =>
        new(++ids, index, "https://" + name + ".example.test/", title, pinned, group is null ? null : groups[group].Id);
    SessionWindowData Window(int id, int type, SessionTabData[] tabs, params string[] used) => new(id, type, 0, tabs, used.Select(k => groups[k]).ToArray());

    var windows = new List<SessionWindowData>();
    Group("work", "Work", 1); Group("read", "Reading", (uint)(a ? 4 : 2), a); Group("travel", a ? "Travel" : "Trip", 6);
    windows.Add(Window(1, 0,
    [
        Tab(0, "mail", "Mail", true), a ? Tab(1, "calendar", "Calendar", true) : Tab(1, "chat", "Chat", true),
        Tab(2, "docs", "Docs", group: "work"), Tab(3, "tracker", "Tracker", group: "work"), a ? Tab(4, "wiki", "Wiki", group: "work") : Tab(4, "reports", "Reports", group: "work"),
        Tab(5, "news", "News", group: "read"), Tab(6, "blog", "Blog", group: "read"),
        Tab(7, "search", "Search"), Tab(8, "shop", a ? "Shop - basket" : "Shop - deals"), a ? Tab(9, "only-a", "Only in A") : Tab(9, "only-b", "Only in B")
    ], "work", "read"));
    windows.Add(a
        ? Window(2, 0, [Tab(0, "videos", "Videos"), Tab(1, "music", "Music"), Tab(2, "flights", "Flights", group: "travel"), Tab(3, "hotels", "Hotels", group: "travel")], "travel")
        : Window(2, 0, [Tab(0, "videos", "Videos"), Tab(1, "music", "Music"), Tab(2, "flights", "Flights", group: "travel"), Tab(3, "hotels", "Hotels")], "travel"));
    windows.Add(Window(3, 1, [Tab(0, "chat-popup", "Chat popup")]));
    windows.Add(a ? Window(4, 2, [Tab(0, "notes", "Notes app")]) : Window(4, 4, [Tab(0, "only-b-app", "App popup only in B")]));
    // two groups with the same title and colour in one window (B has only the first), and the same title and colour in another window
    Group("dupe1", "Dupe", 3); Group("dupe2", "Dupe", 3); Group("dupe3", "Dupe", 3);
    windows.Add(a
        ? Window(8, 0, [Tab(0, "d1", "D1", group: "dupe1"), Tab(1, "d2", "D2", group: "dupe1"), Tab(2, "d3", "D3", group: "dupe2"), Tab(3, "d4", "D4", group: "dupe2")], "dupe1", "dupe2")
        : Window(8, 0, [Tab(0, "d1", "D1", group: "dupe1"), Tab(1, "d2", "D2", group: "dupe1")], "dupe1"));
    windows.Add(Window(9, 0, [Tab(0, "e1", "E1", group: "dupe3"), Tab(1, "e2", "E2", group: "dupe3")], "dupe3"));
    // pinned tabs: same on both sides, pinned on one side only, loose on the other side, and the same pins in another order
    windows.Add(a
        ? Window(10, 0, [Tab(0, "inbox", "Inbox", true), Tab(1, "drive", "Drive", true), Tab(2, "pin-only-a", "Pinned only in A", true), Tab(3, "home", "Home")])
        : Window(10, 0, [Tab(0, "inbox", "Inbox", true), Tab(1, "photos", "Photos (pinned only in B)", true), Tab(2, "home", "Home"), Tab(3, "drive", "Drive")]));
    windows.Add(a
        ? Window(11, 0, [Tab(0, "pin-a", "Pin A", true), Tab(1, "pin-b", "Pin B", true), Tab(2, "pin-c", "Pin C")])
        : Window(11, 0, [Tab(0, "pin-b", "Pin B", true), Tab(1, "pin-a", "Pin A", true), Tab(2, "pin-c", "Pin C")]));
    if (a)
    {
        // only in A: a group the source stored without title, a tab without title, and groups of the remaining colours
        Group("plain", null, 0);
        windows.Add(Window(5, 0, [Tab(0, "untitled", "", group: "plain"), Tab(1, "lonely", "Lonely")], "plain"));
        var colours = new[] { ("grey", 0u), ("red", 2u), ("yellow", 3u), ("pink", 5u), ("cyan", 7u), ("orange", 8u) };
        foreach (var (name, colour) in colours) Group(name, char.ToUpper(name[0]) + name[1..], colour);
        windows.Add(Window(6, 0, colours.Select((c, i) => Tab(i, c.Item1, c.Item1 + " tab", group: c.Item1)).ToArray(), colours.Select(c => c.Item1).ToArray()));
    }
    return new(1, "last-persisted", DateTimeOffset.UnixEpoch, new("Sessions/Session_1", 3, 100, new string('a', 64)), false, 1, windows.ToArray());
}
