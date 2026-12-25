using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using BraveBackup.Backup.Compare;

namespace BraveBackup.UI.ViewModels;

/// <summary>What a node of the Compare Sessions tree stands for.</summary>
public enum SessionItemKind
{
    /// <summary>A whole session: the windows of one profile or backup.</summary>
    Session,
    /// <summary>A browser window.</summary>
    Window,
    /// <summary>A tab group of a window.</summary>
    Group,
    /// <summary>A tab.</summary>
    Tab
}

/// <summary>One node of an editable session: the session, a window, a tab group or a tab.</summary>
public sealed class SessionItem(SessionItemKind kind, string title, string url = "", bool pinned = false, int color = 0)
{
    /// <summary>Gets what the node stands for.</summary>
    public SessionItemKind Kind { get; } = kind;
    /// <summary>Gets or sets the title (a window is renumbered by the model).</summary>
    public string Title { get; set; } = title;
    /// <summary>Gets the address of a tab.</summary>
    public string Url { get; } = url;
    /// <summary>Gets whether a tab is pinned.</summary>
    public bool Pinned { get; } = pinned;
    /// <summary>Gets the colour index of a group.</summary>
    public int Color { get; } = color;
    /// <summary>Gets or sets whether the node is shown open.</summary>
    public bool IsExpanded { get; set; } = true;
    /// <summary>Gets or sets the number that ties a window or group to the one aligned with it by hand on the other side (null: aligned automatically).</summary>
    public int? PairId { get; set; }
    /// <summary>Gets the parent node; null for a session.</summary>
    public SessionItem? Parent { get; private set; }
    /// <summary>Gets the child nodes in display order.</summary>
    public ObservableCollection<SessionItem> Children { get; } = [];

    internal void Add(SessionItem child) => Insert(Children.Count, child);
    internal void Insert(int index, SessionItem child) { child.Parent = this; Children.Insert(Math.Clamp(index, 0, Children.Count), child); }

    /// <summary>Gets the session this node belongs to.</summary>
    public SessionItem Root => Parent is null ? this : Parent.Root;

    /// <summary>Gets the closest node of the given kind at or above this one.</summary>
    public SessionItem? Up(SessionItemKind kind) { for (var n = this; n is not null; n = n.Parent) if (n.Kind == kind) return n; return null; }

    /// <summary>Whether this node is <paramref name="other"/> or inside it.</summary>
    public bool Within(SessionItem other) { for (var n = this; n is not null; n = n.Parent) if (ReferenceEquals(n, other)) return true; return false; }

    /// <summary>Gets every tab at or below this node.</summary>
    public IEnumerable<SessionItem> Tabs() => Kind == SessionItemKind.Tab ? [this] : Children.SelectMany(c => c.Tabs());

    internal SessionItem Clone(bool keepPair = true)
    {
        var copy = new SessionItem(Kind, Title, Url, Pinned, Color) { IsExpanded = IsExpanded, PairId = keepPair ? PairId : null };
        foreach (var c in Children) copy.Add(c.Clone(keepPair));
        return copy;
    }
}

/// <summary>
/// The Compare Sessions window: two sessions side by side as window, tab group and tab trees. Only what a browser cannot do is offered here: copy or move
/// windows, tab groups and tabs from one session to the other, and clear them from a session. Reordering, pinning and grouping are left to the browser.
/// The edits are made on a working copy in memory; undo and redo step through them. Nothing is written to a profile or a backup from this model.
/// </summary>
public sealed class SessionsCompareViewModel
{
    private static readonly int Colours = 9;
    private readonly Stack<(SessionItem L, SessionItem R)> _undo = new(), _redo = new();
    private List<SessionItem> _clip = [], _cutSources = [];
    private SessionItem? _clipFrom;
    private readonly (SessionItem L, SessionItem R) _original;

    /// <summary>Creates the model from two Sessions components (their items as read by Sync &amp; Merge).</summary>
    public SessionsCompareViewModel(CompareNode left, CompareNode right, string leftTitle, string rightTitle)
    {
        Left = FromLeaves(left, leftTitle); Right = FromLeaves(right, rightTitle);
        Normalize(Left); Normalize(Right);
        _original = (Left.Clone(), Right.Clone());
    }

    /// <summary>Gets the left session.</summary>
    public SessionItem Left { get; private set; }

    /// <summary>Gets the right session.</summary>
    public SessionItem Right { get; private set; }

    /// <summary>Gets what was done, newest first.</summary>
    public ObservableCollection<string> Log { get; } = [];

    /// <summary>Gets the text for the status line.</summary>
    public string Status { get; private set; } = "";

    /// <summary>Gets whether the waiting Copy or Cut holds something to paste.</summary>
    public bool HasClipboard => _clip.Count > 0;

    /// <summary>Raised after every change of the sessions or the status text.</summary>
    public event Action? Changed;

    /// <summary>Gets whether an undo is possible.</summary>
    public bool CanUndo => _undo.Count > 0;

    /// <summary>Gets whether a redo is possible.</summary>
    public bool CanRedo => _redo.Count > 0;

    private static SessionItem FromLeaves(CompareNode node, string title)
    {
        var session = new SessionItem(SessionItemKind.Session, title);
        foreach (var window in node.Leaves?.Children ?? [])
        {
            var w = new SessionItem(SessionItemKind.Window, window.Name);
            SessionItem? group = null; string? groupId = null;
            foreach (var tab in window.Children)
            {
                var info = tab.SessionTab;
                if (info?.Group is { } g)
                {
                    if (group is null || groupId != g.Id) { group = new SessionItem(SessionItemKind.Group, string.IsNullOrWhiteSpace(g.Title) ? "Group" : g.Title, color: (int)g.Color); groupId = g.Id; w.Add(group); }
                    group.Add(new SessionItem(SessionItemKind.Tab, tab.Name, tab.Summary, info.Pinned));
                }
                else { group = null; groupId = null; w.Add(new SessionItem(SessionItemKind.Tab, tab.Name, tab.Summary, info?.Pinned ?? false)); }
            }
            session.Add(w);
        }
        return session;
    }

    /// <summary>Gets whether the node was cut and waits to be pasted (shown dimmed).</summary>
    public bool IsCut(SessionItem node) => _cutSources.Any(c => ReferenceEquals(c, node));

    // A browser keeps pinned tabs first and has no empty groups or windows.
    private static void Normalize(SessionItem session)
    {
        foreach (var window in session.Children.ToList())
        {
            foreach (var group in window.Children.Where(c => c.Kind == SessionItemKind.Group && c.Children.Count == 0).ToList()) window.Children.Remove(group);
            var pinned = window.Children.Where(c => c.Kind == SessionItemKind.Tab && c.Pinned).ToList();
            foreach (var tab in pinned) window.Children.Remove(tab);
            for (var i = 0; i < pinned.Count; i++) window.Children.Insert(i, pinned[i]);
            if (window.Children.Count == 0) session.Children.Remove(window);
        }
        var n = 1; foreach (var window in session.Children) window.Title = "Window " + n++;
    }

    private void Report(string text, bool changed = true)
    {
        if (changed) { Normalize(Left); Normalize(Right); Log.Insert(0, DateTime.Now.ToString("HH:mm:ss") + "  " + text); }
        Status = text; Changed?.Invoke();
    }

    private void Snapshot() { _undo.Push((Left.Clone(), Right.Clone())); _redo.Clear(); }

    /// <summary>Gets whether there is anything to discard: a change made, or one taken back.</summary>
    public bool HasChanges => _undo.Count > 0 || _redo.Count > 0;

    /// <summary>Drops every change, alignment by hand and the undo and redo history: both sessions show what was read.</summary>
    public void Discard()
    {
        (Left, Right) = (_original.L.Clone(), _original.R.Clone());
        _undo.Clear(); _redo.Clear(); Forget(); Report("Changes discarded");
    }

    /// <summary>Takes back the last change.</summary>
    public void Undo() { if (_undo.Count == 0) return; _redo.Push((Left, Right)); (Left, Right) = _undo.Pop(); Forget(); Report("Undo"); }

    /// <summary>Repeats the change that was taken back.</summary>
    public void Redo() { if (_redo.Count == 0) return; _undo.Push((Left, Right)); (Left, Right) = _redo.Pop(); Forget(); Report("Redo"); }

    /// <summary>
    /// Whether the two items can be aligned by hand: one on each side, both windows or both groups, and a group only inside windows that are aligned with
    /// each other. <paramref name="why"/> says what is missing when not.
    /// </summary>
    public bool CanAlign(SessionItem a, SessionItem b, out string why)
    {
        why = "";
        var (l, r) = ReferenceEquals(a.Root, Left) ? (a, b) : (b, a);
        if (!ReferenceEquals(l.Root, Left) || !ReferenceEquals(r.Root, Right)) why = "Pick one item on each side.";
        else if (l.Kind != r.Kind || l.Kind is not (SessionItemKind.Window or SessionItemKind.Group)) why = "Only two windows or two groups can be aligned.";
        else if (l.Kind == SessionItemKind.Group && !SessionAlignment.Align(this).Any(row => ReferenceEquals(row.Left, l.Parent) && ReferenceEquals(row.Right, r.Parent)))
            why = "Align their windows first: a group can only be aligned with a group of the facing window.";
        return why.Length == 0;
    }

    /// <summary>Aligns two windows or two groups by hand (see <see cref="CanAlign"/>); what they were facing before is left without a partner.</summary>
    public void AlignPair(SessionItem a, SessionItem b)
    {
        if (!CanAlign(a, b, out var why)) { Report(why, false); return; }
        var (l, r) = ReferenceEquals(a.Root, Left) ? (a, b) : (b, a);
        Snapshot();
        Unpair(l, false); Unpair(r, false);
        var id = Enumerable.Range(0, 1).Concat(All(Left).Concat(All(Right)).Select(n => n.PairId ?? 0)).Max() + 1;
        l.PairId = r.PairId = id;
        Report($"Aligned \"{l.Title}\" with \"{r.Title}\"", false);
    }

    /// <summary>Ends an alignment made by hand for this item and its partner (they pair automatically again).</summary>
    public void Unpair(SessionItem item)
    {
        if (item.PairId is not null) Snapshot();
        Unpair(item, true);
    }

    private void Unpair(SessionItem item, bool report)
    {
        if (item.PairId is not { } id) { if (report) Report("That item is aligned automatically.", false); return; }
        foreach (var n in All(Left).Concat(All(Right)).Where(n => n.PairId == id)) n.PairId = null;
        if (report) Report("Alignment by hand removed", false);
    }

    /// <summary>Removes every alignment made by hand.</summary>
    public void ClearAlignment() { if (HasManualAlignment) Snapshot(); foreach (var n in All(Left).Concat(All(Right))) n.PairId = null; Report("Alignment by hand cleared", false); }

    /// <summary>Gets whether any alignment by hand exists.</summary>
    public bool HasManualAlignment => All(Left).Concat(All(Right)).Any(n => n.PairId is not null);

    private static IEnumerable<SessionItem> All(SessionItem n) => new[] { n }.Concat(n.Children.SelectMany(All));

    private void Forget() { _clip = []; _cutSources = []; _clipFrom = null; }

    // A session travels as its windows; an item inside a picked item travels with it.
    private static List<SessionItem> Carried(IEnumerable<SessionItem> picked)
    {
        var all = picked.SelectMany(n => n.Kind == SessionItemKind.Session ? n.Children.ToList() : [n]).ToList();
        return all.Where(n => !all.Any(o => !ReferenceEquals(o, n) && n.Within(o))).ToList();
    }

    private static string Describe(List<SessionItem> nodes) => nodes.Count == 1 ? nodes[0].Kind.ToString().ToLowerInvariant() + " “" + nodes[0].Title + "”" : nodes.Count + " items";

    /// <summary>Remembers the picked items for Paste on the other side; a cut item is dimmed until it is pasted.</summary>
    public void Copy(IEnumerable<SessionItem> picked, bool cut)
    {
        var items = Carried(picked);
        if (items.Count == 0) { Report("Select something first.", false); return; }
        _clip = items.Select(n => n.Clone(false)).ToList(); _cutSources = cut ? items : []; _clipFrom = items[0].Root;
        Report((cut ? "Cut " : "Copied ") + Describe(items) + ": paste it on the other side.");
    }

    /// <summary>
    /// The item on the other side where <paramref name="item"/> belongs: the facing window or group of the current alignment; a tab goes to the facing group of its
    /// group, else to the facing window of its window. Null when nothing faces it (then the other session is the target and a window is made).
    /// </summary>
    private SessionItem? Counterpart(SessionItem item)
    {
        if (item.Kind == SessionItemKind.Session) return ReferenceEquals(item, Left) ? Right : Left;
        if (item.Kind == SessionItemKind.Tab)
            return (item.Parent!.Kind == SessionItemKind.Group ? Counterpart(item.Parent) : null) ?? Counterpart(item.Up(SessionItemKind.Window)!);
        foreach (var r in SessionAlignment.Align(this))
        {
            var facing = ReferenceEquals(r.Left, item) ? r.Right : ReferenceEquals(r.Right, item) ? r.Left : null;
            if (facing is not null) return facing;
            if (ReferenceEquals(r.Left, item) || ReferenceEquals(r.Right, item)) break; // a blank row faces it
        }
        return item.Kind == SessionItemKind.Group ? Counterpart(item.Parent!) : null;
    }

    /// <summary>Copies or moves the picked items to the facing window or group of the other session; only what has no facing window becomes a new window.</summary>
    public void SendToOtherSide(IEnumerable<SessionItem> picked, bool move)
    {
        var items = Carried(picked);
        if (items.Count == 0) { Report("Select something first.", false); return; }
        Copy(items, move);
        Snapshot();
        var other = ReferenceEquals(items[0].Root, Left) ? Right : Left;
        var targets = items.Select(n => Counterpart(n) ?? other).ToList();
        var facing = new Dictionary<SessionItem, SessionItem>(ReferenceEqualityComparer.Instance);
        foreach (var r in SessionAlignment.Align(this)) if (r.Left is not null && r.Right is not null) { facing[r.Left] = r.Right; facing[r.Right] = r.Left; }
        for (var i = 0; i < items.Count; i++)
        {
            var piece = items[i].Clone(false);
            Place(piece, targets[i], SameLineIndex(items[i], targets[i], facing));
            facing[items[i]] = piece; // the next sibling sent follows this one
        }
        Finish(items.Count == 1 ? targets[0] : other);
    }

    /// <summary>
    /// Puts the waiting items into the other session at <paramref name="target"/>: on a tab after it, on a group or a window at its end, on the session in a new
    /// window (a window goes after the window it is pasted on). A cut item is removed from its session. A target on the session they came from stands for the
    /// facing item on the other side; without one the paste is refused.
    /// </summary>
    public void Paste(SessionItem target)
    {
        if (_clip.Count == 0) { Report("Nothing to paste: use Copy or Cut first.", false); return; }
        if (ReferenceEquals(target.Root, _clipFrom))
        {
            var facing = Counterpart(target);
            if (facing is null) { Report("Copy and Cut go to the other session. Reordering and regrouping are done in the browser; use Clear to remove.", false); return; }
            target = facing;
        }
        Snapshot();
        foreach (var piece in _clip.Select(n => n.Clone(false))) Place(piece, target);
        Finish(target);
    }

    /// <summary>
    /// Where in the target container the copy of <paramref name="item"/> must go to face it: a window keeps its position, anything else goes after the partner of
    /// its nearest earlier sibling that has one on the other side (first place when it is the first sibling, last when none has a partner). Null: no preference.
    /// </summary>
    private static int? SameLineIndex(SessionItem item, SessionItem target, Dictionary<SessionItem, SessionItem> facing)
    {
        var container = item.Kind switch { SessionItemKind.Window => target.Root, SessionItemKind.Group => target.Up(SessionItemKind.Window), _ => target };
        if (container is null || target.Kind == SessionItemKind.Session && item.Kind != SessionItemKind.Window) return null;
        var siblings = item.Parent!.Children;
        var at = siblings.IndexOf(item);
        if (item.Kind == SessionItemKind.Window) return Math.Min(at, container.Children.Count);
        for (var i = at - 1; i >= 0; i--)
            if (facing.TryGetValue(siblings[i], out var partner) && ReferenceEquals(partner.Parent, container)) return container.Children.IndexOf(partner) + 1;
        return at == 0 ? 0 : null;
    }

    private void Place(SessionItem piece, SessionItem target, int? at = null)
    {
        var session = target.Root; var onSession = target.Kind == SessionItemKind.Session;
        SessionItem container; var index = int.MaxValue;
        switch (piece.Kind)
        {
            case SessionItemKind.Window: container = session; index = onSession ? int.MaxValue : session.Children.IndexOf(target.Up(SessionItemKind.Window)!) + 1; break;
            case SessionItemKind.Group or SessionItemKind.Tab when onSession: container = new SessionItem(SessionItemKind.Window, "Window"); session.Add(container); break;
            case SessionItemKind.Group: container = target.Up(SessionItemKind.Window)!; index = target.Kind == SessionItemKind.Window ? int.MaxValue : container.Children.IndexOf(target.Up(SessionItemKind.Group) ?? target) + 1; break;
            default:
                if (target.Kind == SessionItemKind.Tab) { container = target.Parent!; index = container.Children.IndexOf(target) + 1; }
                else container = target;
                break;
        }
        if (at is { } preferred && !onSession) index = Math.Min(preferred, container.Children.Count);
        else if (at is { } w && piece.Kind == SessionItemKind.Window) index = w;
        container.Insert(index == int.MaxValue ? container.Children.Count : index, piece);
    }

    private void Finish(SessionItem target)
    {
        foreach (var source in _cutSources) source.Parent?.Children.Remove(source);
        var text = (_cutSources.Count > 0 ? "Moved " : "Copied ") + Describe(_clip) + " into “" + target.Title + "”";
        _clip = _cutSources.Count > 0 ? [] : _clip; _cutSources = [];
        Report(text);
    }

    /// <summary>Why <see cref="Drop"/> would refuse the drop, or "" when it is allowed.</summary>
    public string DropRefusal(IEnumerable<SessionItem> dragged, SessionItem target)
    {
        var items = Carried(dragged);
        if (items.Count == 0) return "Nothing to drop.";
        if (items.Any(n => target.Within(n))) return "An item cannot be dropped into itself.";
        if (ReferenceEquals(items[0].Root, target.Root) && items.Any(n => n.Kind == SessionItemKind.Window)) return "Reordering windows is done in the browser.";
        return "";
    }

    /// <summary>
    /// Drag and drop: tabs go into a window (end), a group (end) or after a tab; groups into a window or after a tab or group; windows to the other session
    /// (after the target window, or last on the session row). The items are always moved. One undo step.
    /// </summary>
    public void Drop(IEnumerable<SessionItem> dragged, SessionItem target)
    {
        var items = Carried(dragged);
        var why = DropRefusal(items, target);
        if (why.Length > 0) { Report(why, false); return; }
        var same = ReferenceEquals(items[0].Root, target.Root);
        Snapshot();
        var pieces = same ? items : items.Select(n => n.Clone(false)).ToList();
        if (same) foreach (var n in items) n.Parent!.Children.Remove(n);
        foreach (var piece in pieces)
        {
            Place(piece, target);
            if (target.Kind == SessionItemKind.Tab || piece.Kind == SessionItemKind.Window && target.Kind == SessionItemKind.Window) target = piece;   // keep their order
        }
        if (!same) foreach (var n in items) n.Parent?.Children.Remove(n);
        Forget();
        Report("Moved " + Describe(items) + " by drag and drop");
    }

    /// <summary>
    /// Drops onto a blank row: the dragged items take the place of that row on <paramref name="onLeft"/>'s side, so they end up facing <paramref name="facing"/>
    /// (the item on the other side of the row). A window goes in at its row position among the windows; a tab or group goes into the window (or group, for a tab)
    /// that faces the container of <paramref name="facing"/>, at its row position, or into a new window when that container has no partner. The items are moved.
    /// </summary>
    public void DropOnBlank(IEnumerable<SessionItem> dragged, SessionItem facing, bool onLeft)
    {
        var side = onLeft ? Left : Right;
        var items = Carried(dragged);
        var why = DropRefusal(items, side);
        if (why.Length > 0) { Report(why, false); return; }
        var rows = SessionAlignment.Align(this);
        int RowOf(SessionItem n) => rows.FindIndex(r => ReferenceEquals(r.Left, n) || ReferenceEquals(r.Right, n));
        SessionItem? PartnerOf(SessionItem n) => rows.Select(r => ReferenceEquals(r.Left, n) ? r.Right : ReferenceEquals(r.Right, n) ? r.Left : null).FirstOrDefault(x => x is not null);
        var at = RowOf(facing);
        SessionItem? container = null;
        if (items[0].Kind == SessionItemKind.Window) container = side;
        else
        {
            var window = facing.Up(SessionItemKind.Window);
            if (items[0].Kind == SessionItemKind.Tab && facing.Parent is { Kind: SessionItemKind.Group } g && PartnerOf(g) is { } pg) container = pg;
            else if (window is not null && PartnerOf(window) is { } pw) container = pw;
        }
        Snapshot();
        var same = ReferenceEquals(items[0].Root, side);
        var pieces = same ? items : items.Select(n => n.Clone(false)).ToList();
        if (same) foreach (var n in items) n.Parent!.Children.Remove(n);
        if (container is null)   // nothing faces it: a new window, at the position of the blank row among the windows
            {
                container = new SessionItem(SessionItemKind.Window, "Window");
                side.Insert(side.Children.Count(w => !items.Contains(w) && RowOf(w) is var r && r >= 0 && r < at), container);
            }
        var index = container.Children.Count(c => !items.Contains(c) && RowOf(c) is var r && r >= 0 && r < at);
        foreach (var piece in pieces) container.Insert(index++, piece);
        if (!same) foreach (var n in items) n.Parent?.Children.Remove(n);
        Forget();
        Report("Moved " + Describe(items) + " by drag and drop");
    }

    /// <summary>Whether <paramref name="item"/> can be merged into the other session: a session with windows, or a window or group that has a partner there.</summary>
    public bool CanMerge(SessionItem item) => item.Kind switch
    {
        SessionItemKind.Session => item.Children.Count > 0,
        SessionItemKind.Window or SessionItemKind.Group => SessionAlignment.Align(this, true).Any(r => r.Right is not null && ReferenceEquals(r.Left, item) || r.Left is not null && ReferenceEquals(r.Right, item)),
        _ => false
    };

    /// <summary>
    /// Merges a group, a window or a whole session into its partner in the other session. A group merges into the aligned group, which keeps its name and colour;
    /// a window merges its aligned groups the same way. Tabs with the same address as their facing tab are absorbed, and everything else (other tabs, groups with
    /// no partner) moves to the end of the target. A session merges every aligned window and moves the others over whole; the resulting windows keep the order in
    /// which the rows showed them before the merge. The merged source items are gone afterwards. One undo step.
    /// </summary>
    public void MergeToOtherSide(SessionItem item)
    {
        if (!CanMerge(item)) { Report("Merge needs a session, or a window or group aligned with one on the other side.", false); return; }
        var other = ReferenceEquals(item.Root, Left) ? Right : Left;
        var rows = SessionAlignment.Align(this, true);   // collapsed items too: their tabs must be matched as well
        var facing = new Dictionary<SessionItem, SessionItem>(ReferenceEqualityComparer.Instance);
        var rowOf = new Dictionary<SessionItem, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < rows.Count; i++)
        {
            var (l, r) = (rows[i].Left, rows[i].Right);
            if (l is not null) rowOf[l] = i;
            if (r is not null) rowOf[r] = i;
            if (l is not null && r is not null) { facing[l] = r; facing[r] = l; }
        }
        Snapshot();
        if (item.Kind == SessionItemKind.Session)
        {
            foreach (var w in item.Children.ToList())
            {
                if (facing.ContainsKey(w)) { MergeInto(w, facing[w]); continue; }
                var moved = w.Clone(false);
                rowOf[moved] = rowOf[w];
                other.Add(moved);
                item.Children.Remove(w);
            }
            var ordered = other.Children.OrderBy(w => rowOf[w]).ToList();
            other.Children.Clear();
            foreach (var w in ordered) other.Add(w);
        }
        else MergeInto(item, facing[item]);
        Forget();
        Report("Merged " + Describe([item]) + " into the other session");

        void MergeInto(SessionItem source, SessionItem target)
        {
            foreach (var c in source.Children.ToList())
            {
                if (c.Kind == SessionItemKind.Group && facing.TryGetValue(c, out var group)) MergeInto(c, group);
                else if (c.Kind != SessionItemKind.Tab || !facing.TryGetValue(c, out var twin) || twin.Url != c.Url) target.Add(c.Clone(false));
            }
            source.Parent!.Children.Remove(source);
        }
    }

    /// <summary>Removes the picked tabs, groups or windows; a picked session is emptied.</summary>
    public void Clear(IEnumerable<SessionItem> picked)
    {
        var items = picked.ToList();
        items = items.Where(n => !items.Any(o => !ReferenceEquals(o, n) && n.Within(o))).ToList();
        if (items.Count == 0) { Report("Select something first.", false); return; }
        Snapshot();
        foreach (var n in items) { if (n.Kind == SessionItemKind.Session) n.Children.Clear(); else n.Parent?.Children.Remove(n); }
        Forget();
        Report("Removed " + Describe(items));
    }

    /// <summary>The colour index range of a group (nine colours).</summary>
    public static int ColourCount => Colours;
}
