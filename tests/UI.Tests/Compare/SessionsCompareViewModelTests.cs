using BraveBackup.Backup.Compare;
using BraveBackup.Core.Portable;
using BraveBackup.UI.ViewModels;
using Xunit;

namespace BraveBackup.UI.Tests.Compare;

/// <summary>Compare Sessions: copy, move and clear between two sessions, and what is refused.</summary>
public sealed class SessionsCompareViewModelTests
{
    private static SessionTabData Tab(int id, int index, string url, string title, bool pinned = false, string? group = null) => new(id, index, url, title, pinned, group);

    private static CompareNode Component(params SessionWindowData[] windows)
    {
        var session = new PortableSession(1, "last-persisted", DateTimeOffset.UtcNow, new SessionSource("Sessions/Session_1", 1, 100, new string('a', 64)), false, null, windows);
        return new(CompareNodeKind.Component, "sessions", "Sessions", "", null, "sessions", []) { Leaves = ComponentLeaves.Sessions(session) };
    }

    private static SessionsCompareViewModel Open()
    {
        var left = Component(new SessionWindowData(1, 1, null,
            [Tab(1, 0, "https://pin.test/", "Pin", true), Tab(2, 1, "https://a.test/", "A", group: "g"), Tab(3, 2, "https://b.test/", "B", group: "g"), Tab(4, 3, "https://c.test/", "C")],
            [new SessionGroupData("g", "Work", 1, false)]),
            new SessionWindowData(2, 1, null, [Tab(5, 0, "https://d.test/", "D")], []));
        var right = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://a.test/", "A other"), Tab(2, 1, "https://e.test/", "E")], []));
        return new(left, right, "Left", "Right");
    }

    private static SessionItem Find(SessionItem root, string title) => Enumerate(root).First(n => n.Title == title);
    private static string Mark(SessionsCompareViewModel vm, SessionItem item) => SessionAlignment.Align(vm).First(r => ReferenceEquals(r.Left, item) || ReferenceEquals(r.Right, item)).Sign;
    private static IEnumerable<SessionItem> Enumerate(SessionItem n) => new[] { n }.Concat(n.Children.SelectMany(Enumerate));

    [Fact]
    public void PinnedTabsInAnotherPinOrderStillFaceEachOther()
    {
        var left = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://a.test/", "Pin A", true), Tab(2, 1, "https://b.test/", "Pin B", true), Tab(3, 2, "https://c.test/", "Pin C")], []));
        var right = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://b.test/", "Pin B", true), Tab(2, 1, "https://a.test/", "Pin A", true), Tab(3, 2, "https://c.test/", "Pin C")], []));
        var vm = new SessionsCompareViewModel(left, right, "L", "R");
        var rows = SessionAlignment.Align(vm).Where(r => r.Left?.Kind == SessionItemKind.Tab).ToList();
        Assert.Equal(["Pin A|=|Pin A", "Pin B|=|Pin B", "Pin C|=|Pin C"], rows.Select(r => $"{r.Left!.Title}|{r.Sign}|{r.Right!.Title}"));
    }

    [Fact]
    public void DraggingAlwaysMovesAndIsOneUndoStep()
    {
        var vm = Open();
        vm.Drop([Find(vm.Left, "C")], Find(vm.Left, "Work"));                  // moved into the group
        Assert.Equal(["A", "B", "C"], Find(vm.Left, "Work").Children.Select(c => c.Title));
        Assert.Equal(1, Enumerate(vm.Left).Count(n => n.Title == "C"));

        vm.Drop([Find(vm.Left, "Work")], vm.Left.Children[1]);                 // a group into the other window
        Assert.Equal(["D", "Work"], vm.Left.Children[1].Children.Select(c => c.Title));

        vm.Drop([Find(vm.Left, "D")], Find(vm.Right, "E"));                    // to the other session: moved after E
        Assert.Equal(["A other", "E", "D"], vm.Right.Children[0].Children.Select(c => c.Title)); Assert.DoesNotContain(Enumerate(vm.Left), n => n.Title == "D");

        vm.Undo(); Assert.Contains(Enumerate(vm.Left), n => n.Title == "D"); Assert.DoesNotContain(Enumerate(vm.Right), n => n.Title == "D");
    }

    [Fact]
    public void DroppingIntoItselfOrReorderingWindowsIsRefused()
    {
        var vm = Open();
        Assert.NotEqual("", vm.DropRefusal([Find(vm.Left, "Work")], Find(vm.Left, "A")));
        Assert.NotEqual("", vm.DropRefusal([vm.Left.Children[0]], vm.Left.Children[1]));
        Assert.Equal("", vm.DropRefusal([vm.Left.Children[0]], vm.Right.Children[0]));
        vm.Drop([vm.Left.Children[0]], vm.Left.Children[1]);
        Assert.False(vm.CanUndo);
    }

    [Fact]
    public void UnpairedItemsOfPairedWindowsShareRowsAndTheRestShiftUp()
    {
        var left = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://v.test/", "Videos"), Tab(2, 1, "https://m.test/", "Music")], []));
        var right = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://a.test/", "Mail"), Tab(2, 1, "https://b.test/", "Chat"), Tab(3, 2, "https://c.test/", "Search")], []));
        var rows = SessionAlignment.Align(new SessionsCompareViewModel(left, right, "L", "R")).Where(r => r.Left?.Kind == SessionItemKind.Tab || r.Right?.Kind == SessionItemKind.Tab);
        Assert.Equal(["Videos|≠|Mail", "Music|≠|Chat", "-|▶|Search"], rows.Select(r => $"{r.Left?.Title ?? "-"}|{r.Sign}|{r.Right?.Title ?? "-"}"));
    }

    [Fact]
    public void LeftoverTabsFaceEachOtherWhateverTheirGroupOrPin()
    {
        var left = Component(new SessionWindowData(1, 1, null,
            [Tab(1, 0, "https://v.test/", "Videos"), Tab(2, 1, "https://f.test/", "Flights", group: "g"), Tab(3, 2, "https://h.test/", "Hotels", group: "g"), Tab(4, 3, "https://x.test/", "Only A", true)],
            [new SessionGroupData("g", "Travel", 1, false)]));
        var right = Component(new SessionWindowData(1, 1, null,
            [Tab(1, 0, "https://p.test/", "Photos", true), Tab(2, 1, "https://v.test/", "Videos"), Tab(3, 2, "https://f.test/", "Flights", group: "h"), Tab(4, 3, "https://h.test/", "Hotels")],
            [new SessionGroupData("h", "Trip", 1, false)]));
        var rows = SessionAlignment.Align(new SessionsCompareViewModel(left, right, "L", "R")).Where(r => r.Left?.Kind == SessionItemKind.Tab || r.Right?.Kind == SessionItemKind.Tab).Select(r => $"{r.Left?.Title ?? "-"}|{r.Sign}|{r.Right?.Title ?? "-"}").ToList();
        Assert.Contains("Hotels|≃|Hotels", rows);          // one in the group, the other loose
        Assert.Contains("Only A|≠|Photos", rows);          // pinned and unmatched on both sides: they still share a row
        Assert.DoesNotContain(rows, r => r.EndsWith("|-") || r.StartsWith("-|"));
    }

    [Fact]
    public void ATabMovedIntoAGroupTakesTheRowBeforeTheLooseTabsBelowIt()
    {
        var left = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://n.test/", "News", group: "g"), Tab(2, 1, "https://b.test/", "Blog", group: "g"), Tab(3, 2, "https://s.test/", "Search"), Tab(4, 3, "https://o.test/", "Shop")], [new SessionGroupData("g", "Reading", 1, false)]));
        var right = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://f.test/", "Flights", group: "h"), Tab(2, 1, "https://h.test/", "Hotels")], [new SessionGroupData("h", "Trip", 2, false)]));
        var vm = new SessionsCompareViewModel(left, right, "L", "R");
        vm.SendToOtherSide([Find(vm.Left, "Blog")], move: true);
        var rows = SessionAlignment.Align(vm).Where(r => r.Left?.Kind == SessionItemKind.Tab || r.Right?.Kind == SessionItemKind.Tab).Select(r => $"{r.Left?.Title ?? "-"}|{r.Right?.Title ?? "-"}");
        Assert.Equal(["News|Flights", "Search|Blog", "Shop|Hotels"], rows);   // Hotels keeps its place after the group's tabs
    }

    [Fact]
    public void DroppingOnABlankRowTakesThatRowAndNotTheEnd()
    {
        SessionWindowData W(int id, params string[] names) => new(id, 1, null, names.Select((n, i) => Tab(id * 10 + i, i, $"https://{n}.test/", n)).ToArray(), []);
        var vm = new SessionsCompareViewModel(Component(W(1, "a"), W(2, "b"), W(3, "c", "d")), Component(W(1, "b"), W(2, "x", "y", "z")), "L", "R");
        // rows: a | blank, b | b, c d | blank, blank | x y z
        vm.DropOnBlank([vm.Left.Children[2]], vm.Left.Children[0], onLeft: false);   // Window 3 onto the blank row beside Window 1
        Assert.Equal(["c", "d"], vm.Right.Children[0].Tabs().Select(t => t.Title)); // lands first, where the blank row was, not last
        Assert.Equal(3, vm.Right.Children.Count); Assert.Equal(2, vm.Left.Children.Count);
    }

    [Fact]
    public void ATabDroppedOnABlankRowGoesIntoTheFacingWindowAtThatRow()
    {
        var left = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://a.test/", "A"), Tab(2, 1, "https://b.test/", "B"), Tab(3, 2, "https://c.test/", "C")], []));
        var right = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://a.test/", "A"), Tab(2, 1, "https://c.test/", "C")], []));
        var vm = new SessionsCompareViewModel(left, right, "L", "R");
        vm.DropOnBlank([Find(vm.Left, "B")], Find(vm.Left, "B"), onLeft: false);   // the blank row beside B on the right
        Assert.Equal(["A", "B", "C"], vm.Right.Children[0].Children.Select(c => c.Title));
        Assert.Equal(["A", "C"], vm.Left.Children[0].Children.Select(c => c.Title));   // moved
    }

    [Fact]
    public void ATabDroppedAboveTheOtherSidesFirstWindowMakesANewWindowThere()
    {
        var left = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://a.test/", "A"), Tab(2, 1, "https://b.test/", "B")], []),
            new SessionWindowData(2, 1, null, [Tab(3, 0, "https://m.test/", "M")], []));
        var right = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://m.test/", "M")], []));
        var vm = new SessionsCompareViewModel(left, right, "L", "R");   // Window 1 (A, B) has no partner: its rows face blank rows above Right's Window 1
        vm.DropOnBlank([Find(vm.Left, "A")], Find(vm.Left, "A"), onLeft: false);
        Assert.Equal(2, vm.Right.Children.Count);
        Assert.Equal(["A"], vm.Right.Children[0].Tabs().Select(t => t.Title));   // first, not last
        Assert.Equal(["M"], vm.Right.Children[1].Tabs().Select(t => t.Title));
    }

    [Fact]
    public void MergingAWindowKeepsTheTargetGroupAndMovesTheDifferentParts()
    {
        var left = Component(new SessionWindowData(1, 1, null,
            [Tab(1, 0, "https://a.test/", "A", group: "g"), Tab(2, 1, "https://b.test/", "B", group: "g"), Tab(3, 2, "https://c.test/", "C")],
            [new SessionGroupData("g", "Left name", 1, false)]));
        var right = Component(new SessionWindowData(1, 1, null,
            [Tab(1, 0, "https://a.test/", "A", group: "h"), Tab(2, 1, "https://c.test/", "C")],
            [new SessionGroupData("h", "Right name", 2, false)]));
        var vm = new SessionsCompareViewModel(left, right, "L", "R");
        vm.MergeToOtherSide(vm.Left);
        Assert.Empty(vm.Left.Children);
        var window = Assert.Single(vm.Right.Children);
        var group = window.Children.Single(x => x.Kind == SessionItemKind.Group);
        Assert.Equal("Right name", group.Title);
        Assert.Equal(["A", "B"], group.Children.Select(x => x.Title));   // A absorbed, B moved in
        Assert.Single(window.Tabs(), x => x.Title == "C");              // C absorbed, not doubled
        vm.Undo();
        Assert.Single(vm.Left.Children);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MergingASessionKeepsTheWindowsInTheOrderTheRowsShowedThem(bool expanded)
    {
        static SessionWindowData Window(int id, params string[] names) => new(id, 1, null, names.Select((n, i) => Tab(id * 10 + i, i, $"https://{n}.test/", n)).ToArray(), []);
        var left = Component(Window(1, "x"), Window(2, "y"), Window(3, "z"), Window(4, "p"), Window(5, "q"));
        var right = Component(Window(1, "q"), Window(2, "r"), Window(3, "z"), Window(4, "s"), Window(5, "x"), Window(6, "t"));   // x, z and q pair by content in another order
        var vm = new SessionsCompareViewModel(left, right, "L", "R");
        foreach (var w in vm.Left.Children.Concat(vm.Right.Children)) w.IsExpanded = expanded;
        var shown = SessionAlignment.Align(vm).Where(r => (r.Left ?? r.Right)!.Kind == SessionItemKind.Window)
            .Select(r => string.Join("+", new[] { r.Right, r.Left }.Where(w => w is not null).SelectMany(w => w!.Tabs()).Select(t => t.Title).Distinct())).ToList();
        vm.MergeToOtherSide(vm.Left);
        Assert.Equal(shown, vm.Right.Children.Select(w => string.Join("+", w.Tabs().Select(t => t.Title))));   // same order, and nothing doubled when collapsed
        Assert.Empty(vm.Left.Children);
    }

    [Fact]
    public void AnAlignedGroupMergesAloneAndItemsWithoutAPartnerCannotMerge()
    {
        var left = Component(new SessionWindowData(1, 1, null,
            [Tab(1, 0, "https://a.test/", "A", group: "g"), Tab(2, 1, "https://b.test/", "B", group: "g"), Tab(3, 2, "https://c.test/", "C", group: "x"), Tab(4, 3, "https://d.test/", "D")],
            [new SessionGroupData("g", "Work", 1, false), new SessionGroupData("x", "Alone", 1, false)]),
            new SessionWindowData(2, 1, null, [Tab(5, 0, "https://e.test/", "E")], []));
        var right = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://a.test/", "A", group: "h")], [new SessionGroupData("h", "Work", 2, false)]));
        var vm = new SessionsCompareViewModel(left, right, "L", "R");
        Assert.False(vm.CanMerge(Find(vm.Left, "Alone")));
        Assert.False(vm.CanMerge(vm.Left.Children[1]));
        Assert.False(vm.CanMerge(Find(vm.Left, "D")));
        Assert.True(vm.CanMerge(vm.Left.Children[0]));
        vm.MergeToOtherSide(Find(vm.Left, "Work"));
        var group = Find(vm.Right, "Work");
        Assert.Equal(2, group.Color);
        Assert.Equal(["A", "B"], group.Children.Select(t => t.Title));
        Assert.Equal(["C", "D"], vm.Left.Children[0].Tabs().Select(t => t.Title));   // the rest of the window stays
    }

    [Fact]
    public void GroupsAndPinnedTabsAreReadAndTabsAreMarkedAgainstTheOtherSide()
    {
        var vm = Open();
        var group = Find(vm.Left, "Work");
        Assert.Equal(["A", "B"], group.Children.Select(c => c.Title)); Assert.Equal(1, group.Color);
        Assert.True(Find(vm.Left, "Pin").Pinned);
        Assert.Equal("◀", Mark(vm, Find(vm.Left, "A")));               // same address, but the tab sits in a group that faces nothing: no partner row
        Assert.Equal("◀", Mark(vm, Find(vm.Left, "B"))); Assert.Equal("≠", Mark(vm, Find(vm.Right, "E")));   // E shares its row with the unpaired C
    }

    [Fact]
    public void CopyAndMoveGoToTheOtherSessionAndAGroupTravelsWithItsTabs()
    {
        var vm = Open();
        vm.SendToOtherSide([Find(vm.Left, "Work")], move: false);
        Assert.Single(vm.Right.Children); Assert.Equal(["A", "B"], Find(vm.Right, "Work").Children.Select(c => c.Title));         // the facing window holds the group, no new window
        Assert.NotNull(Find(vm.Left, "Work"));                                                                                      // copy keeps it

        vm.SendToOtherSide([Find(vm.Left, "C")], move: true);
        Assert.DoesNotContain(Enumerate(vm.Left), n => n.Title == "C"); Assert.Contains(Enumerate(vm.Right), n => n.Title == "C");
        vm.SendToOtherSide([vm.Left.Children[^1]], move: true);                                                                     // a window
        Assert.Equal("Window 1", vm.Left.Children[0].Title); Assert.Contains(Enumerate(vm.Right), n => n.Title == "D");
    }

    [Fact]
    public void ACopySentToTheOtherSideLandsOnTheSameLine()
    {
        var left = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://x.test/", "X"), Tab(2, 1, "https://y.test/", "Y"), Tab(3, 2, "https://z.test/", "Z"), Tab(4, 3, "https://w.test/", "W")], []));
        var right = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://x.test/", "X"), Tab(2, 1, "https://z.test/", "Z")], []));
        var vm = new SessionsCompareViewModel(left, right, "Left", "Right");
        vm.SendToOtherSide([Find(vm.Left, "Y"), Find(vm.Left, "W")], move: false);
        Assert.Equal(["X", "Y", "Z", "W"], vm.Right.Children[0].Children.Select(c => c.Title));
        Assert.All(SessionAlignment.Align(vm).Where(r => r.Left is { Kind: SessionItemKind.Tab }), r => Assert.Equal("=", r.Sign));  // every row now faces its copy
    }

    [Fact]
    public void TwoGroupsWithTheSameTitleInOneWindowPairInOrderAndTheExtraOneFacesBlankRows()
    {
        var g1 = new SessionGroupData("g1", "Dupe", 3, false); var g2 = new SessionGroupData("g2", "Dupe", 3, false);
        var left = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://a.test/", "A", group: "g1"), Tab(2, 1, "https://b.test/", "B", group: "g2")], [g1, g2]));
        var right = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://a.test/", "A", group: "g1")], [g1]));
        var map = SessionAlignment.Align(new SessionsCompareViewModel(left, right, "L", "R")).Select(r => $"{r.Left?.Title ?? "-"}|{r.Sign}|{r.Right?.Title ?? "-"}").ToList();
        Assert.Equal(["L|>|R", "Window 1|>|Window 1", "Dupe|=|Dupe", "A|=|A", "Dupe|◀|-", "B|◀|-"], map);
    }

    private static string WindowSign(SessionsCompareViewModel vm, int leftWindow = 0) => SessionAlignment.Align(vm).First(r => ReferenceEquals(r.Left, vm.Left.Children[leftWindow]) && r.Right is not null).Sign;

    private static SessionsCompareViewModel OneWindowEach(SessionWindowData left, SessionWindowData right) => new(Component(left), Component(right), "L", "R");

    [Fact]
    public void WindowsAndGroupsShowIdenticalIsomorphicOrDifferent()
    {
        SessionTabData[] Tabs(string g1, string g2) => [Tab(1, 0, "https://a.test/", "A", group: g1), Tab(2, 1, "https://b.test/", "B", group: g1), Tab(3, 2, "https://c.test/", "C", group: g2)];
        var work = new SessionGroupData("g", "Work", 1, false);
        var baseline = new SessionWindowData(1, 1, null, Tabs("g", "g"), [work]);
        Assert.Equal("=", WindowSign(OneWindowEach(baseline, baseline)));
        // same tabs, the group only has another name and colour: identical arrangement
        Assert.Equal("≡", WindowSign(OneWindowEach(baseline, new SessionWindowData(1, 1, null, Tabs("g", "g"), [new SessionGroupData("g", "Play", 5, false)]))));
        // the order inside a group does not count
        Assert.Equal("=", WindowSign(OneWindowEach(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://a.test/", "A", group: "g"), Tab(2, 1, "https://b.test/", "B", group: "g")], [work]),
                                                   new SessionWindowData(1, 1, null, [Tab(1, 0, "https://b.test/", "B", group: "g"), Tab(2, 1, "https://a.test/", "A", group: "g")], [work]))));
        // same addresses grouped differently, or loose: isomorphic
        Assert.Equal("≅", WindowSign(OneWindowEach(baseline, new SessionWindowData(1, 1, null, Tabs("g", null!), [work]))));
        // the other side lacks some addresses: the left side has more
        Assert.Equal(">", WindowSign(OneWindowEach(baseline, new SessionWindowData(1, 1, null, [Tab(1, 0, "https://a.test/", "A")], []))));
        // another address: different
        Assert.Equal("≠", WindowSign(OneWindowEach(baseline, new SessionWindowData(1, 1, null, [Tab(1, 0, "https://z.test/", "Z")], []))));
    }

    [Fact]
    public void AGroupWithAnotherNameStillPairsWithTheGroupHoldingTheSameAddressesAndAligningByHandReevaluatesEverySign()
    {
        var left = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://a.test/", "A", group: "g")], [new SessionGroupData("g", "Work", 1, false)]),
                             new SessionWindowData(2, 1, null, [Tab(2, 0, "https://z.test/", "Z")], []));
        var right = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://y.test/", "Y")], []),
                              new SessionWindowData(2, 1, null, [Tab(2, 0, "https://a.test/", "A", group: "g")], [new SessionGroupData("g", "Play", 2, false)]));
        var vm = new SessionsCompareViewModel(left, right, "L", "R");
        Assert.Equal("≡", WindowSign(vm));                                                        // windows pair by content first: window 1 faces the window holding A, not the one at its position
        Assert.Equal("=", SessionAlignment.Align(vm).First(r => r.Left?.Title == "Work").Sign);   // the groups pair by content and name and colour do not count for a group
        Assert.Equal("=", Mark(vm, Find(vm.Left, "A")));
        vm.AlignPair(vm.Left.Children[0], vm.Right.Children[0]);                                  // by hand with the window holding Y: every sign is re-evaluated
        Assert.Equal("≠", WindowSign(vm)); Assert.Equal("◀", Mark(vm, Find(vm.Left, "A")));      // tabs match only inside the aligned window
        Assert.Contains(SessionAlignment.Align(vm), r => r.Left?.Title == "Window 2" && r.Right?.Title == "Window 2");   // and the windows left over pair again
        vm.Unpair(vm.Left.Children[0]);
        Assert.Equal("=", Mark(vm, Find(vm.Left, "A")));
    }

    [Fact]
    public void AGroupHoldingAllAddressesOfAnotherAndMorePairsWithItAndShowsWhichSideHasMore()
    {
        var left = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://f.test/", "Flights", group: "g"), Tab(2, 1, "https://h.test/", "Hotels", group: "g")], [new SessionGroupData("g", "Travel", 1, false)]));
        var right = Component(new SessionWindowData(1, 1, null, [Tab(1, 0, "https://f.test/", "Flights", group: "g"), Tab(2, 1, "https://h.test/", "Hotels")], [new SessionGroupData("g", "Trip", 2, false)]));
        var rows = SessionAlignment.Align(new SessionsCompareViewModel(left, right, "L", "R"));
        Assert.Contains(rows, r => r.Left?.Title == "Hotels" && r.Right?.Title == "Hotels" && r.Sign == "≃");   // one in the group, the other loose: same row
        Assert.Contains(rows, r => r.Left?.Title == "Travel" && r.Right?.Title == "Trip" && r.Sign == ">");
        Assert.Contains(rows, r => r.Left?.Title == "Window 1" && r.Right?.Title == "Window 1" && r.Sign == "≅");   // same addresses, grouped differently
        var vm = new SessionsCompareViewModel(left, right, "L", "R");
        vm.SendToOtherSide([Find(vm.Left, "Hotels")], move: false);   // a copy of Hotels lands in Trip: same addresses, so "=" although the group name and colour differ
        Assert.Contains(SessionAlignment.Align(vm), r => r.Left?.Title == "Travel" && r.Right?.Title == "Trip" && r.Sign == "=");
        var swapped = SessionAlignment.Align(new SessionsCompareViewModel(right, left, "R", "L"));
        Assert.Contains(swapped, r => r.Left?.Title == "Trip" && r.Right?.Title == "Travel" && r.Sign == "<");
    }

    [Fact]
    public void DiscardRestoresWhatWasReadAndAnAlignmentByHandCanBeUndone()
    {
        var vm = Open();
        Assert.False(vm.HasChanges);
        vm.AlignPair(vm.Left.Children[1], vm.Right.Children[0]);
        Assert.True(vm.HasManualAlignment); vm.Undo(); Assert.False(vm.HasManualAlignment); vm.Redo(); Assert.True(vm.HasManualAlignment);
        vm.Clear([Find(vm.Left, "C")]); vm.SendToOtherSide([Find(vm.Left, "A")], move: true);
        Assert.True(vm.HasChanges);
        vm.Discard();
        Assert.False(vm.HasChanges); Assert.False(vm.CanUndo); Assert.False(vm.CanRedo); Assert.False(vm.HasManualAlignment);
        Assert.NotNull(Find(vm.Left, "C")); Assert.NotNull(Find(vm.Left, "A")); Assert.Equal(["A other", "E"], vm.Right.Children[0].Children.Select(c => c.Title));
    }

    [Fact]
    public void PasteOnATabPutsTheCopyAfterItAndAPickOnTheSourceSideMeansTheFacingItem()
    {
        var vm = Open();
        vm.Copy([Find(vm.Left, "C")], cut: false);
        vm.Paste(Find(vm.Left, "A"));                                                                            // A is in the group Work, which faces nothing: its window's counterpart gets it
        Assert.Single(Enumerate(vm.Left), n => n.Title == "C"); Assert.Equal(["A other", "E", "C"], vm.Right.Children[0].Children.Select(c => c.Title));
        vm.Paste(Find(vm.Right, "A other"));
        Assert.Equal(["A other", "C", "E", "C"], vm.Right.Children[0].Children.Select(c => c.Title));
    }

    [Fact]
    public void ClearRemovesItemsEmptiesASessionAndUndoRedoStepThroughTheChanges()
    {
        var vm = Open();
        vm.Clear([Find(vm.Left, "A"), Find(vm.Left, "B")]);
        Assert.DoesNotContain(Enumerate(vm.Left), n => n.Title == "Work");                                                          // no empty group stays
        vm.Clear([vm.Right]); Assert.Empty(vm.Right.Children);
        vm.Undo(); Assert.NotEmpty(vm.Right.Children); vm.Undo(); Assert.Contains(Enumerate(vm.Left), n => n.Title == "Work");
        Assert.True(vm.CanRedo); vm.Redo(); Assert.DoesNotContain(Enumerate(vm.Left), n => n.Title == "Work");
    }

    [Fact]
    public void FacingRowsAreTheSameThingWithABlankWhereTheOtherSideLacksIt()
    {
        var vm = Open();
        var rows = SessionAlignment.Align(vm);
        string Name(SessionItem? n) => n?.Title ?? "-";
        var map = rows.Select(r => $"{Name(r.Left)}|{r.Sign}|{Name(r.Right)}").ToList();
        Assert.Contains("A|◀|-", map); Assert.Contains("B|◀|-", map);       // inside a group that faces nothing: a blank row
        Assert.Contains("Pin|≠|A other", map); Assert.Contains("C|≠|E", map);   // loose tabs nobody pairs share rows instead of each facing a blank one
        Assert.Contains("Window 1|≠|Window 1", map); Assert.Contains("Window 2|◀|-", map);
        Assert.All(rows, r => Assert.True(r.Left is not null || r.Right is not null));
        Assert.All(rows.Where(r => r.Left is not null && r.Right is not null), r => Assert.Equal(r.Left!.Kind, r.Right!.Kind));
        // the left order is kept and a collapsed window hides its rows
        vm.Left.Children[0].IsExpanded = false;
        Assert.DoesNotContain(SessionAlignment.Align(vm), r => r.Left?.Title == "Pin");
    }

    [Fact]
    public void WindowsAndGroupsCanBeAlignedByHandAndAGroupOnlyInsideAlignedWindows()
    {
        var vm = Open();
        var (w1, w2) = (vm.Left.Children[0], vm.Left.Children[1]);
        Assert.False(vm.CanAlign(w1, w2, out _));                                                            // two items on one side
        Assert.False(vm.CanAlign(w1, Find(vm.Right, "A other"), out _));                                      // a window with a tab

        vm.AlignPair(w2, vm.Right.Children[0]);                                                               // left Window 2 with right Window 1
        var map = SessionAlignment.Align(vm).Select(r => $"{r.Left?.Title ?? "-"}|{r.Right?.Title ?? "-"}|{r.Manual}").ToList();
        Assert.Contains("Window 2|Window 1|True", map); Assert.Contains("Window 1|-|False", map);             // the old partner is left without one
        Assert.True(vm.HasManualAlignment);

        vm.SendToOtherSide([Find(vm.Left, "Work")], move: false);                                              // the right side gets a group in a new window
        var (leftGroup, rightGroup) = (Find(vm.Left, "Work"), Find(vm.Right, "Work"));
        Assert.False(vm.CanAlign(leftGroup, rightGroup, out var why)); Assert.Contains("windows first", why);
        vm.AlignPair(vm.Left.Children[0], vm.Right.Children[1]);
        Assert.True(vm.CanAlign(leftGroup, rightGroup, out _));
        vm.AlignPair(leftGroup, rightGroup);
        Assert.Contains(SessionAlignment.Align(vm), r => ReferenceEquals(r.Left, leftGroup) && ReferenceEquals(r.Right, rightGroup) && r.Manual);

        vm.Undo();                                                                                            // the alignment travels with the snapshot
        Assert.True(vm.HasManualAlignment);
        vm.ClearAlignment(); Assert.False(vm.HasManualAlignment);
        Assert.Contains("Window 1|Window 1|False", SessionAlignment.Align(vm).Select(r => $"{r.Left?.Title}|{r.Right?.Title}|{r.Manual}"));
    }
}
