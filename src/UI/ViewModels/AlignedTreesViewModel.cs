using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using BraveBackup.Backup.Compare;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BraveBackup.UI.ViewModels;

/// <summary>Which nodes the trees show.</summary>
public enum CompareRowFilter { All, Diffs, Same }

/// <summary>Two rows that face each other with a sign between them: how they compare, and whether the user paired them by hand.</summary>
public sealed record RowPair(CompareTreeItem Left, CompareTreeItem Right, CompareStatus Status, bool Manual);

/// <summary>
/// Two trees with aligned rows, like the folder compare of Beyond Compare, WinMerge, Meld and KDiff3: below a pair of folders the children are matched by
/// name (folders with folders, leaves with leaves), rows run folders first then leaves, each by name, and an item with no partner faces a blank
/// placeholder as tall as its subtree. <see cref="AlignCommand"/> ("Align With") pairs two nodes of the same kind and level by hand. Shared by the
/// Sync &amp; Merge window (installations) and the bookmarks window (bookmark folders). See <c>docs/sync-merge-alignment.md</c>.
/// </summary>
public abstract partial class AlignedTreesViewModel : ViewModelBase
{
    private readonly HashSet<string> _collapsedLeft = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedRight = new(StringComparer.Ordinal);
    private bool _mirroring;
    private List<(CompareNode Left, CompareNode Right)> _overrides = new();
    private List<CompareTreeItem> _ghosts = new();
    private List<CompareTreeItem> _fillers = new();
    private bool _crossLevel;
    private Dictionary<CompareNode, PairedNode> _pairs = new(ReferenceEqualityComparer.Instance);
    private Dictionary<CompareNode, CompareTreeItem> _leftItems = new(ReferenceEqualityComparer.Instance);
    private Dictionary<CompareNode, CompareTreeItem> _rightItems = new(ReferenceEqualityComparer.Instance);

    /// <summary>Gets the left tree (the first-level items).</summary>
    public ObservableCollection<CompareTreeItem> LeftRoots { get; } = new();

    /// <summary>Gets the right tree (the first-level items).</summary>
    public ObservableCollection<CompareTreeItem> RightRoots { get; } = new();

    /// <summary>Gets the rows that face each other with a sign between them (a real row on each side).</summary>
    public IReadOnlyList<RowPair> RowPairs { get; private set; } = [];

    /// <summary>Gets the root node of the left tree, or null.</summary>
    protected abstract CompareNode? LeftRootNode { get; }

    /// <summary>Gets the root node of the right tree, or null.</summary>
    protected abstract CompareNode? RightRootNode { get; }

    /// <summary>Gets whether the root nodes themselves are hidden and their children are the first level (the bookmarks windows show the main folders).</summary>
    protected virtual bool HideRoot => false;

    /// <summary>Gets or sets the row selected in the left tree; independent of the right tree.</summary>
    [ObservableProperty] private CompareTreeItem? _leftSelected;

    /// <summary>Gets or sets the row selected in the right tree; independent of the left tree.</summary>
    [ObservableProperty] private CompareTreeItem? _rightSelected;

    /// <summary>Gets the real rows picked in the left tree (click, Ctrl+click); the first one is <see cref="LeftSelected"/>.</summary>
    public IReadOnlyList<CompareTreeItem> MarkedLeft { get; private set; } = [];

    /// <summary>Gets the real rows picked in the right tree (click, Ctrl+click); the first one is <see cref="RightSelected"/>.</summary>
    public IReadOnlyList<CompareTreeItem> MarkedRight { get; private set; } = [];

    /// <summary>Replaces the picks of one side by <paramref name="items"/> (and what they contain).</summary>
    public void SetMarked(bool left, IReadOnlyList<CompareTreeItem> items)
    {
        foreach (var row in (left ? LeftRoots : RightRoots).SelectMany(Flatten)) row.IsMarked = false;
        foreach (var item in items.Where(i => !i.IsSpacer)) Pick(item, true);
        Refresh(left);
    }

    /// <summary>
    /// Picks or unpicks a row (Ctrl+click). A picked folder shows all its content as picked; unpicking something inside a picked folder unpicks the folder.
    /// Picking the last unpicked row of a folder does not pick the folder.
    /// </summary>
    public void TogglePick(bool left, CompareTreeItem item)
    {
        if (item.IsSpacer) return;
        Pick(item, !item.IsMarked); Refresh(left);
    }

    /// <summary>Picks everything inside a folder (not the folder itself) like Ctrl+click on each row, and opens the folder so the picks can be seen.</summary>
    public void SelectContent(bool left, CompareTreeItem folder)
    {
        if (folder.IsSpacer) return;
        foreach (var child in folder.Children.Where(c => !c.IsSpacer)) Pick(child, true);
        folder.IsExpanded = true;
        Refresh(left);
    }

    /// <summary>Removes every pick (the outlined rows) of both sides.</summary>
    public void ClearPicks() { SetMarked(true, []); SetMarked(false, []); }

    private static void Pick(CompareTreeItem item, bool on)
    {
        foreach (var row in Flatten(item).Where(r => !r.IsSpacer)) row.IsMarked = on;
        if (!on) for (var parent = item.Parent; parent is not null; parent = parent.Parent) parent.IsMarked = false;
    }

    private void Refresh(bool left)
    {
        var picked = (left ? LeftRoots : RightRoots).SelectMany(Flatten).Where(r => r.IsMarked && !r.IsSpacer).ToList();
        if (left) MarkedLeft = picked; else MarkedRight = picked;
        OnPropertyChanged(left ? nameof(LeftPickedText) : nameof(RightPickedText));
        foreach (var row in (left ? LeftRoots : RightRoots).SelectMany(Flatten).Where(r => !r.IsSpacer && r.Node?.Kind == CompareNodeKind.Folder))
            row.PickText = picked.Count == 0 ? "" : row.IsMarked ? "picked" : IsContentPicked(row) ? "content picked" : PickedText(picked.Where(p => IsBelow(row, p)).ToList());
        OnSelectionChanged();
    }

    private static bool IsBelow(CompareTreeItem folder, CompareTreeItem row)
    {
        for (var p = row.Parent; p is not null; p = p.Parent) if (ReferenceEquals(p, folder)) return true;
        return false;
    }

    /// <summary>Gets what is picked in the left tree, e.g. "2 folders · 3 URLs picked"; empty when nothing is.</summary>
    public string LeftPickedText => PickedText(MarkedLeft);

    /// <summary>Gets what is picked in the right tree; empty when nothing is.</summary>
    public string RightPickedText => PickedText(MarkedRight);

    // Folders count with everything inside them; URLs count only when no picked folder holds them.
    private static string PickedText(IReadOnlyList<CompareTreeItem> picked)
    {
        var top = picked.Where(p => p.Parent is not { IsMarked: true }).ToList();
        var folders = top.Count(p => p.Node?.Kind == CompareNodeKind.Folder);
        var urls = top.Count - folders;
        if (top.Count == 0) return "";
        return string.Join(" · ", new[] { folders > 0 ? folders + (folders == 1 ? " folder" : " folders") : null, urls > 0 ? urls + (urls == 1 ? " URL" : " URLs") : null }.OfType<string>()) + " picked";
    }

    /// <summary>Gets whether the folder is picked or everything inside it is (the menu then offers to clear instead of select).</summary>
    public static bool IsContentPicked(CompareTreeItem folder) =>
        folder.IsMarked || folder.Children.Where(c => !c.IsSpacer).ToList() is { Count: > 0 } kids && kids.All(k => k.IsMarked);

    /// <summary>Unpicks a folder and everything inside it (the folders above it stay unpicked too).</summary>
    public void ClearContent(bool left, CompareTreeItem folder)
    {
        if (folder.IsSpacer) return;
        Pick(folder, false); Refresh(left);
    }

    /// <summary>Gets or sets the node filter.</summary>
    [ObservableProperty] private CompareRowFilter _filter = CompareRowFilter.All;

    /// <summary>Gets the status bar text.</summary>
    [ObservableProperty] private string _status = "";

    partial void OnStatusChanged(string value) => StatusChanged();

    /// <summary>Called after <see cref="Status"/> changed.</summary>
    protected virtual void StatusChanged() { }

    /// <summary>Gets the explanation of the Align button: what is selected and whether the two can be paired.</summary>
    public string AlignText => LeftSelected is null || RightSelected is null ? "Select a node on each side to pair them."
        : AlreadyAligned() ? "Already aligned."
        : !HasAnchorPair() ? "Only nodes of the same kind (and component) can be paired."
        : !ParentsFace() && !AllowsCrossLevel ? "Not at the same level: pair their parents first."
        : !ParentsFace() ? "Different levels: " + LeftSelected.Name + " is shown beside " + RightSelected.Name + "  ⇄"
        : LeftSelected.Name + "  ⇄  " + RightSelected.Name;

    /// <summary>Gets whether every node is shown (filter buttons).</summary>
    public bool IsFilterAll => Filter == CompareRowFilter.All;

    /// <summary>Gets whether only differing nodes are shown.</summary>
    public bool IsFilterDiffs => Filter == CompareRowFilter.Diffs;

    /// <summary>Gets whether only identical nodes are shown.</summary>
    public bool IsFilterSame => Filter == CompareRowFilter.Same;

    partial void OnFilterChanged(CompareRowFilter value)
    {
        OnPropertyChanged(nameof(IsFilterAll)); OnPropertyChanged(nameof(IsFilterDiffs)); OnPropertyChanged(nameof(IsFilterSame));
        Rebuild();
    }
    partial void OnLeftSelectedChanged(CompareTreeItem? value) => SelectionChanged();
    partial void OnRightSelectedChanged(CompareTreeItem? value) => SelectionChanged();

    private void SelectionChanged()
    {
        OnPropertyChanged(nameof(AlignText));
        AlignCommand.NotifyCanExecuteChanged(); UnpairCommand.NotifyCanExecuteChanged();
        OnSelectionChanged();
    }

    /// <summary>Removes the highlighted row of one side (the picks stay).</summary>
    public void ClearSelection(bool left) { if (left) LeftSelected = null; else RightSelected = null; }

    /// <summary>Called after the selection of either tree changed; derived models refresh their own commands.</summary>
    protected virtual void OnSelectionChanged() { }

    /// <summary>Called after the trees were rebuilt (and the selection cleared).</summary>
    protected virtual void OnRebuilt() { }

    /// <summary>Text for the status bar after a rebuild; empty keeps the status unchanged.</summary>
    protected virtual string Summarize(IReadOnlyList<PairedNode> pairs) => "";

    /// <summary>Shows every node.</summary>
    [RelayCommand] private void ShowAll() => Filter = CompareRowFilter.All;

    /// <summary>Shows only differing (or not yet comparable) nodes and their parents.</summary>
    [RelayCommand] private void ShowDiffs() => Filter = CompareRowFilter.Diffs;

    /// <summary>Shows only identical nodes.</summary>
    [RelayCommand] private void ShowSame() => Filter = CompareRowFilter.Same;

    /// <summary>Expands every node on both sides.</summary>
    [RelayCommand] private void ExpandAll() { _collapsedLeft.Clear(); _collapsedRight.Clear(); Rebuild(); }

    /// <summary>Collapses everything on both sides that has children.</summary>
    [RelayCommand]
    private void CollapseAll()
    {
        foreach (var item in LeftRoots.SelectMany(Flatten).Where(i => i.Children.Count > 0)) _collapsedLeft.Add(item.Path);
        foreach (var item in RightRoots.SelectMany(Flatten).Where(i => i.Children.Count > 0)) _collapsedRight.Add(item.Path);
        Rebuild();
    }

    /// <summary>Collapses every folder, so only the first level shows (the starting view of the bookmarks windows).</summary>
    protected void CollapseAllNow() => CollapseAll();

    /// <summary>Exchanges the remembered expansion and manual pairings of the two sides; the derived model swaps its own data and then calls <see cref="Rebuild"/>.</summary>
    protected void SwapSideState()
    {
        var swapped = _collapsedLeft.ToList(); _collapsedLeft.Clear(); _collapsedLeft.UnionWith(_collapsedRight); _collapsedRight.Clear(); _collapsedRight.UnionWith(swapped);
        _overrides = _overrides.Select(o => (o.Right, o.Left)).ToList();
    }

    /// <summary>Closes the rows at these paths on both sides when the rows are built next (rows that arrive somewhere new start closed when they were closed before).</summary>
    protected void CollapsePaths(IEnumerable<string> paths)
    {
        foreach (var path in paths) { _collapsedLeft.Add(path); _collapsedRight.Add(path); }
    }

    /// <summary>Forgets the manual pairings (the sources changed).</summary>
    protected void ForgetPairings() => _overrides.Clear();

    /// <summary>Whether the two selected nodes are the same kind (and, for components, the same category), the only nodes that may be paired by hand.</summary>
    private bool HasAnchorPair() =>
        LeftSelected?.Node is { } l && RightSelected?.Node is { } r && l.Kind == r.Kind && l.Category == r.Category;

    /// <summary>Whether the parents of the two selected nodes face each other (or both are first-level), i.e. the nodes are at the same level of one folder pair.</summary>
    private bool ParentsFace()
    {
        if (LeftSelected is not { } l || RightSelected is not { } r) return false;
        if (l.Parent is null || r.Parent is null) return l.Parent is null && r.Parent is null;
        return l.Parent.Node is { } lp && r.Parent.Node is { } rp && Faces(lp, rp);
    }

    /// <summary>Whether the two nodes are paired, i.e. their rows face each other.</summary>
    protected bool Faces(CompareNode left, CompareNode right) =>
        _pairs.TryGetValue(left, out var pair) && ReferenceEquals(pair.Left, left) && ReferenceEquals(pair.Right, right);

    private bool AlreadyAligned() => LeftSelected?.Node is { } l && RightSelected?.Node is { } r && Faces(l, r);

    /// <summary>Gets whether two nodes whose parents do not face each other can be paired (the deeper one is then shown beside the other).</summary>
    protected virtual bool AllowsCrossLevel => false;

    private bool CanAlign() => HasAnchorPair() && (ParentsFace() || AllowsCrossLevel && LeftSelected?.Node is { } && RightSelected?.Node is { }) && !AlreadyAligned();

    /// <summary>
    /// Pairs the two selected nodes by hand, overriding the name matching ("Align With" of Beyond Compare): same kind (and component), same level. The
    /// two rows then face each other, are compared with each other, and their children are matched by name. A node has one partner at a time.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAlign))]
    private void Align()
    {
        AlignmentChanging();
        var (left, right) = (LeftSelected!, RightSelected!);
        var (ln, rn) = (left.Node!, right.Node!);
        // Whoever faced these two before is left without a partner; when both leftovers are alike (and this is not a pairing across levels) they are paired with each other instead of facing blank rows.
        var acrossLevels = !ParentsFace(); // then the old partners are not paired with each other: they would end up across levels without the user asking
        var oldRight = _pairs.TryGetValue(ln, out var lp) && ReferenceEquals(lp.Left, ln) ? lp.Right : null;
        var oldLeft = _pairs.TryGetValue(rn, out var rp) && ReferenceEquals(rp.Right, rn) ? rp.Left : null;
        _overrides.RemoveAll(o => ReferenceEquals(o.Left, ln) || ReferenceEquals(o.Right, rn));
        _overrides.Add((ln, rn));
        if (!acrossLevels && oldLeft is not null && oldRight is not null && !ReferenceEquals(oldLeft, ln) && !ReferenceEquals(oldRight, rn) && oldLeft.Kind == oldRight.Kind && oldLeft.Category == oldRight.Category)
        {
            _overrides.RemoveAll(o => ReferenceEquals(o.Left, oldLeft) || ReferenceEquals(o.Right, oldRight));
            _overrides.Add((oldLeft, oldRight));
        }
        Rebuild(statusKept: true);
        if (!Faces(ln, rn)) // the pair has no place to be shown (the parent of the shallower node has no partner)
        {
            _overrides.RemoveAll(o => ReferenceEquals(o.Left, ln) && ReferenceEquals(o.Right, rn));
            Rebuild(statusKept: true);
            AlignmentFailed();
            Status = "Cannot align " + ln.Name + " with " + rn.Name + ": the folder holding the shallower one has no partner. Align that folder first.";
            return;
        }
        if (ln.Kind == CompareNodeKind.Folder) // aligned folders end closed, both rows (the paired row's path changes, so its old open/closed state does not carry over)
        {
            if (_leftItems.GetValueOrDefault(ln) is { } l) l.IsExpanded = false;
            if (_rightItems.GetValueOrDefault(rn) is { } r) r.IsExpanded = false;
        }
        Status = "Paired " + ln.Name + " ⇄ " + rn.Name + ".";
        AlignmentChanged();
    }

    /// <summary>The manual pairings (left node, right node) as they are now.</summary>
    protected (CompareNode Left, CompareNode Right)[] Pairings() => _overrides.ToArray();

    /// <summary>Replaces the manual pairings; the caller rebuilds.</summary>
    protected void SetPairings(IEnumerable<(CompareNode Left, CompareNode Right)> pairs) => _overrides = pairs.ToList();

    /// <summary>Called before the manual pairings change (a history step is taken here).</summary>
    protected virtual void AlignmentChanging() { }

    /// <summary>Called after the manual pairings changed.</summary>
    protected virtual void AlignmentChanged() { }

    /// <summary>Called when the change announced by <see cref="AlignmentChanging"/> did not happen.</summary>
    protected virtual void AlignmentFailed() { }

    private bool CanUnpair() => (LeftSelected?.Node is { } l && _overrides.Any(o => ReferenceEquals(o.Left, l))) || (RightSelected?.Node is { } r && _overrides.Any(o => ReferenceEquals(o.Right, r)));

    /// <summary>Removes the manual pairing of the selected nodes; they go back to name matching.</summary>
    [RelayCommand(CanExecute = nameof(CanUnpair))]
    private void Unpair()
    {
        var (l, r) = (LeftSelected?.Node, RightSelected?.Node);
        AlignmentChanging();
        _overrides.RemoveAll(o => ReferenceEquals(o.Left, l) || ReferenceEquals(o.Right, r));
        Rebuild(statusKept: true);
        Status = "Back to matching by name.";
        AlignmentChanged();
    }

    /// <summary>Removes every manual pairing.</summary>
    [RelayCommand(CanExecute = nameof(HasManualPairs))]
    private void ClearAlignment()
    {
        AlignmentChanging();
        _overrides.Clear();
        Rebuild();
        AlignmentChanged();
    }

    private bool HasManualPairs() => _overrides.Count > 0;

    /// <summary>The left row of <paramref name="node"/>, if shown.</summary>
    protected CompareTreeItem? LeftItemOf(CompareNode node) => _leftItems.GetValueOrDefault(node);

    /// <summary>The right row of <paramref name="node"/>, if shown.</summary>
    protected CompareTreeItem? RightItemOf(CompareNode node) => _rightItems.GetValueOrDefault(node);

    /// <summary>Pairs the two trees and rebuilds both item trees; expansion is kept, the selection is cleared.</summary>
    protected void Rebuild(bool statusKept = false)
    {
        _ghosts = new(); _fillers = new(); _crossLevel = false;
        _leftItems = new(ReferenceEqualityComparer.Instance); _rightItems = new(ReferenceEqualityComparer.Instance);
        LeftSelected = null; RightSelected = null; MarkedLeft = []; MarkedRight = []; OnPropertyChanged(nameof(LeftPickedText)); OnPropertyChanged(nameof(RightPickedText));
        LeftRoots.Clear(); RightRoots.Clear();
        var pairs = NodeComparer.PairRoots(LeftRootNode, RightRootNode, _overrides);
        _pairs = new(ReferenceEqualityComparer.Instance);
        foreach (var pair in pairs.SelectMany(FlattenPairs))
        {
            if (pair.Left is not null) _pairs[pair.Left] = pair;
            if (pair.Right is not null) _pairs[pair.Right] = pair;
        }
        var rowPairs = new List<RowPair>();
        foreach (var pair in pairs)
        {
            if (HideRoot) foreach (var child in pair.Children) BuildPair(child, "", LeftRoots, RightRoots, null, null, rowPairs);
            else BuildPair(pair, "", LeftRoots, RightRoots, null, null, rowPairs);
        }
        RowPairs = rowPairs;
        _crossLevel = KeepFoldersInTheirParents();
        if (_crossLevel) UseOwnPaths();
        RefreshGhosts();
        AlignCommand.NotifyCanExecuteChanged(); UnpairCommand.NotifyCanExecuteChanged(); ClearAlignmentCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(AlignText)); OnPropertyChanged(nameof(RowPairs));
        OnRebuilt();
        if (!statusKept && Summarize(pairs) is { Length: > 0 } text) Status = text;
    }

    private bool Passes(PairedNode pair) =>
        Filter switch
        {
            CompareRowFilter.All => true,
            CompareRowFilter.Diffs => pair.Status != CompareStatus.Same,
            _ => pair.Status == CompareStatus.Same
        } || pair.Children.Any(Passes); // a node stays when a descendant matches, so the path to a match is never hidden

    private CompareTreeItem Item(CompareNode node, CompareStatus status, string path, bool left, ObservableCollection<CompareTreeItem> into, CompareTreeItem? parent)
    {
        var collapsed = left ? _collapsedLeft : _collapsedRight;
        var item = new CompareTreeItem(node, status, path, into, !collapsed.Contains(path), changed => OnExpansionChanged(left, changed)) { Parent = parent };
        (left ? _leftItems : _rightItems)[node] = item;
        return item;
    }

    /// <summary>Adds the rows of one pair: a row on each side, with a blank placeholder on the side that has no partner. Children are built under the rows.</summary>
    private void BuildPair(PairedNode pair, string parentPath, ObservableCollection<CompareTreeItem> leftInto, ObservableCollection<CompareTreeItem> rightInto,
        CompareTreeItem? leftParent, CompareTreeItem? rightParent, List<RowPair> rowPairs)
    {
        if (!Passes(pair)) return;
        var key = (pair.Left ?? pair.Right)!.Key;
        var path = parentPath + "/" + key;
        if (pair.Left is not null && pair.Right is not null)
        {
            // Rows side by side are open or closed together; each side remembers its own, e.g. a one-sided folder that just got a partner.
            if (_collapsedLeft.Contains(path) || _collapsedRight.Contains(path)) { _collapsedLeft.Add(path); _collapsedRight.Add(path); }
            var (li, ri) = (Item(pair.Left, pair.Status, path, true, leftInto, leftParent), Item(pair.Right, pair.Status, path, false, rightInto, rightParent));
            leftInto.Add(li); rightInto.Add(ri);
            rowPairs.Add(new RowPair(li, ri, pair.Status, pair.Manual));
            foreach (var child in pair.Children) BuildPair(child, path, li.Children, ri.Children, li, ri, rowPairs);
        }
        else if (pair.Left is not null)
        {
            var li = Item(pair.Left, pair.Status, path, true, leftInto, leftParent);
            leftInto.Add(li);
            foreach (var child in pair.Children) BuildSolo(child, path, true, li);
            var ghost = CompareTreeItem.Ghost(rightInto, rightParent, li);
            rightInto.Add(ghost); _ghosts.Add(ghost);
        }
        else
        {
            var ri = Item(pair.Right!, pair.Status, path, false, rightInto, rightParent);
            rightInto.Add(ri);
            foreach (var child in pair.Children) BuildSolo(child, path, false, ri);
            var ghost = CompareTreeItem.Ghost(leftInto, leftParent, ri);
            leftInto.Add(ghost); _ghosts.Add(ghost);
        }
    }

    /// <summary>Builds the rows of a subtree that exists on one side only; the opposite side shows one tall placeholder for all of it.</summary>
    private void BuildSolo(PairedNode pair, string parentPath, bool left, CompareTreeItem parent)
    {
        if (!Passes(pair)) return;
        var node = (pair.Left ?? pair.Right)!;
        var path = parentPath + "/" + node.Key;
        var item = Item(node, pair.Status, path, left, parent.Children, parent);
        parent.Children.Add(item);
        foreach (var child in pair.Children) BuildSolo(child, path, left, item);
    }

    /// <summary>Number of rows a row takes while its subtree is shown.</summary>
    private static int Size(CompareTreeItem item) => 1 + (item.IsExpanded ? item.Children.Sum(Size) : 0);

    /// <summary>
    /// Pairs by hand across levels put the deeper node in the shallower node's container; this puts every such node back under its real parent (in the
    /// folder order) and swaps the one-sided placeholders for the fillers of <see cref="Relayout"/>. Returns whether anything was moved back.
    /// </summary>
    private bool KeepFoldersInTheirParents()
    {
        var moves = new List<(CompareTreeItem Item, CompareTreeItem To)>();
        foreach (var (root, items) in new[] { (LeftRootNode, _leftItems), (RightRootNode, _rightItems) })
        {
            if (root is null) continue;
            var parentOf = new Dictionary<CompareNode, CompareNode>(ReferenceEqualityComparer.Instance);
            void Walk(CompareNode n) { foreach (var c in n.Children) { parentOf[c] = n; Walk(c); } }
            Walk(root);
            foreach (var (node, item) in items)
                if (parentOf.TryGetValue(node, out var p) && items.TryGetValue(p, out var to) && !ReferenceEquals(item.Parent, to)) moves.Add((item, to));
        }
        if (moves.Count == 0) return false;
        foreach (var ghost in _ghosts) ghost.Siblings.Remove(ghost);
        _ghosts.Clear();
        foreach (var (item, to) in moves)
        {
            item.Siblings.Remove(item);
            item.Siblings = to.Children; item.Parent = to;
            var order = NodeComparer.Order(to.Children.Where(c => !c.IsSpacer).Select(c => c.Node!).Append(item.Node!));
            var before = order.SkipWhile(n => !ReferenceEquals(n, item.Node)).Skip(1).FirstOrDefault();
            to.Children.Insert(before is null ? to.Children.Count : to.Children.IndexOf(to.Children.First(c => ReferenceEquals(c.Node, before))), item);
        }
        return true;
    }

    /// <summary>
    /// Rows of a hand pairing across levels are built under one shared path (the pair's), so their open/closed state would not follow the folders that were
    /// open or closed before pairing them. Here every row takes the path of its own place in its own tree again, rows facing each other are opened or closed
    /// together (closed when either was), and every row opens as its path says.
    /// </summary>
    private void UseOwnPaths()
    {
        void Name(IEnumerable<CompareTreeItem> items, string parent) { foreach (var item in items.Where(i => !i.IsSpacer)) { item.Path = parent + "/" + item.Node!.Key; Name(item.Children, item.Path); } }
        Name(LeftRoots, ""); Name(RightRoots, "");
        foreach (var pair in RowPairs)
            if (_collapsedLeft.Contains(pair.Left.Path) || _collapsedRight.Contains(pair.Right.Path)) { _collapsedLeft.Add(pair.Left.Path); _collapsedRight.Add(pair.Right.Path); }
        _mirroring = true;
        try
        {
            foreach (var (roots, collapsed) in new[] { (LeftRoots, _collapsedLeft), (RightRoots, _collapsedRight) })
                foreach (var item in roots.SelectMany(Flatten).Where(i => !i.IsSpacer)) item.IsExpanded = !collapsed.Contains(item.Path);
        }
        finally { _mirroring = false; }
    }

    private static void VisibleRows(IEnumerable<CompareTreeItem> items, List<CompareTreeItem> into)
    {
        foreach (var item in items.Where(i => !i.IsSpacer)) { into.Add(item); if (item.IsExpanded) VisibleRows(item.Children, into); }
    }

    /// <summary>
    /// Levels the paired rows when folders were paired across levels: neither folder leaves its parent, so blank filler rows are put before rows until the
    /// two rows of each pair share a line (rows only one side has stack: the left ones first, then the right ones). Pairs whose order is reversed on the
    /// two sides cannot all share a line: the hand pairings are kept first, then the name pairings that still fit.
    /// </summary>
    private void Relayout()
    {
        List<CompareTreeItem> left = new(), right = new();
        VisibleRows(LeftRoots, left); VisibleRows(RightRoots, right);
        var (leftAt, rightAt) = (new Dictionary<CompareTreeItem, int>(), new Dictionary<CompareTreeItem, int>());
        for (var i = 0; i < left.Count; i++) leftAt[left[i]] = i;
        for (var i = 0; i < right.Count; i++) rightAt[right[i]] = i;
        var anchors = RowPairs.Where(p => leftAt.ContainsKey(p.Left) && rightAt.ContainsKey(p.Right)).Select(p => (L: leftAt[p.Left], R: rightAt[p.Right], p.Manual)).OrderBy(a => a.L).ToList();
        var chain = new List<(int L, int R)>();
        foreach (var manual in new[] { true, false })
            foreach (var a in anchors.Where(a => a.Manual == manual))
            {
                var i = chain.FindIndex(c => c.L > a.L);
                if (i < 0) i = chain.Count;
                if ((i > 0 && chain[i - 1].R > a.R) || (i < chain.Count && chain[i].R < a.R)) continue;
                chain.Insert(i, (a.L, a.R));
            }
        var want = new Dictionary<CompareTreeItem, int>();
        void Gap(List<CompareTreeItem> rows, int at, int count) { if (count > 0 && at < rows.Count) want[rows[at]] = count; }
        int pl = -1, pr = -1;
        foreach (var (l, r) in chain) { Gap(right, pr + 1, l - pl - 1); Gap(left, l, r - pr - 1); (pl, pr) = (l, r); }
        Gap(right, pr + 1, left.Count - pl - 1);
        foreach (var filler in _fillers.ToList()) // keep a filler that is still where it is wanted, drop the others
        {
            var at = filler.Siblings.IndexOf(filler);
            if (at >= 0 && at + 1 < filler.Siblings.Count && want.Remove(filler.Siblings[at + 1], out var rows)) { filler.GhostRows = rows; continue; }
            if (at >= 0) filler.Siblings.RemoveAt(at);
            _fillers.Remove(filler);
        }
        foreach (var (next, rows) in want)
        {
            var filler = CompareTreeItem.Ghost(next.Siblings, next.Parent, null);
            filler.GhostRows = rows;
            next.Siblings.Insert(next.Siblings.IndexOf(next), filler);
            _fillers.Add(filler);
        }
    }

    /// <summary>Makes every blank placeholder as tall as the rows it faces (they change when the partner is expanded or collapsed).</summary>
    private void RefreshGhosts()
    {
        if (_crossLevel) { Relayout(); return; }
        foreach (var ghost in _ghosts) ghost.GhostRows = ghost.Partner is null ? 1 : Size(ghost.Partner);
    }

    private CompareTreeItem? CounterpartOf(CompareTreeItem item, bool itemIsLeft)
    {
        if (item.Node is not { } node || !_pairs.TryGetValue(node, out var pair)) return null;
        var other = ReferenceEquals(pair.Left, node) ? pair.Right : pair.Left;
        return other is not null && (itemIsLeft ? _rightItems : _leftItems).TryGetValue(other, out var found) ? found : null;
    }

    /// <summary>Expanding or collapsing a row does the same to the row facing it (so the rows stay level) and resizes the placeholders.</summary>
    private void OnExpansionChanged(bool left, CompareTreeItem item)
    {
        var collapsed = left ? _collapsedLeft : _collapsedRight;
        if (item.IsExpanded) collapsed.Remove(item.Path); else collapsed.Add(item.Path);
        if (_mirroring) return;
        _mirroring = true;
        try
        {
            if (CounterpartOf(item, left) is { } counterpart) counterpart.IsExpanded = item.IsExpanded;
            RefreshGhosts();
        }
        finally { _mirroring = false; }
    }

    private static IEnumerable<CompareTreeItem> Flatten(CompareTreeItem item) => new[] { item }.Concat(item.Children.SelectMany(Flatten));

    /// <summary>The pair and all its descendant pairs.</summary>
    protected static IEnumerable<PairedNode> FlattenPairs(PairedNode node) => new[] { node }.Concat(node.Children.SelectMany(FlattenPairs));
}
