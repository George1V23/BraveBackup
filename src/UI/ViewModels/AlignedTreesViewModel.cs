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
    /// Picks or unpicks a row (Ctrl+click). A picked folder shows all its content as picked; unpicking something inside a picked folder unpicks the folder,
    /// and a folder whose content is entirely picked counts as picked.
    /// </summary>
    public void TogglePick(bool left, CompareTreeItem item)
    {
        if (item.IsSpacer) return;
        Pick(item, !item.IsMarked); Refresh(left);
    }

    private static void Pick(CompareTreeItem item, bool on)
    {
        foreach (var row in Flatten(item).Where(r => !r.IsSpacer)) row.IsMarked = on;
        for (var parent = item.Parent; parent is not null; parent = parent.Parent) parent.IsMarked = parent.Children.Where(c => !c.IsSpacer).All(c => c.IsMarked);
    }

    private void Refresh(bool left)
    {
        var picked = (left ? LeftRoots : RightRoots).SelectMany(Flatten).Where(r => r.IsMarked && !r.IsSpacer).ToList();
        if (left) MarkedLeft = picked; else MarkedRight = picked;
        OnSelectionChanged();
    }

    /// <summary>Gets or sets the node filter.</summary>
    [ObservableProperty] private CompareRowFilter _filter = CompareRowFilter.All;

    /// <summary>Gets the status bar text.</summary>
    [ObservableProperty] private string _status = "";

    /// <summary>Gets the explanation of the Align button: what is selected and whether the two can be paired.</summary>
    public string AlignText => LeftSelected is null || RightSelected is null ? "Select a node on each side to pair them."
        : !HasAnchorPair() ? "Only nodes of the same kind (and component) can be paired."
        : !ParentsFace() ? "Not at the same level: pair their parents first."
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
        return l.Parent.Node is { } lp && _pairs.TryGetValue(lp, out var pair) && ReferenceEquals(pair.Left, lp) && ReferenceEquals(pair.Right, r.Parent.Node);
    }

    private bool CanAlign() => HasAnchorPair() && ParentsFace();

    /// <summary>
    /// Pairs the two selected nodes by hand, overriding the name matching ("Align With" of Beyond Compare): same kind (and component), same level. The
    /// two rows then face each other, are compared with each other, and their children are matched by name. A node has one partner at a time.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAlign))]
    private void Align()
    {
        var (left, right) = (LeftSelected!, RightSelected!);
        var (ln, rn) = (left.Node!, right.Node!);
        // Whoever faced these two before is left without a partner; when both leftovers are alike they are paired with each other instead of facing blank rows.
        var oldRight = _pairs.TryGetValue(ln, out var lp) && ReferenceEquals(lp.Left, ln) ? lp.Right : null;
        var oldLeft = _pairs.TryGetValue(rn, out var rp) && ReferenceEquals(rp.Right, rn) ? rp.Left : null;
        _overrides.RemoveAll(o => ReferenceEquals(o.Left, ln) || ReferenceEquals(o.Right, rn));
        _overrides.Add((ln, rn));
        if (oldLeft is not null && oldRight is not null && !ReferenceEquals(oldLeft, ln) && !ReferenceEquals(oldRight, rn) && oldLeft.Kind == oldRight.Kind && oldLeft.Category == oldRight.Category)
        {
            _overrides.RemoveAll(o => ReferenceEquals(o.Left, oldLeft) || ReferenceEquals(o.Right, oldRight));
            _overrides.Add((oldLeft, oldRight));
        }
        Rebuild(statusKept: true);
        LeftSelected = _leftItems.GetValueOrDefault(ln); RightSelected = _rightItems.GetValueOrDefault(rn);
        if (ln.Kind == CompareNodeKind.Folder) // aligned folders end closed, both rows (the paired row's path changes, so its old open/closed state does not carry over)
        {
            if (LeftSelected is not null) LeftSelected.IsExpanded = false;
            if (RightSelected is not null) RightSelected.IsExpanded = false;
        }
        Status = "Paired " + ln.Name + " ⇄ " + rn.Name + ".";
    }

    private bool CanUnpair() => (LeftSelected?.Node is { } l && _overrides.Any(o => ReferenceEquals(o.Left, l))) || (RightSelected?.Node is { } r && _overrides.Any(o => ReferenceEquals(o.Right, r)));

    /// <summary>Removes the manual pairing of the selected nodes; they go back to name matching.</summary>
    [RelayCommand(CanExecute = nameof(CanUnpair))]
    private void Unpair()
    {
        var (l, r) = (LeftSelected?.Node, RightSelected?.Node);
        _overrides.RemoveAll(o => ReferenceEquals(o.Left, l) || ReferenceEquals(o.Right, r));
        Rebuild(statusKept: true);
        Status = "Back to matching by name.";
    }

    /// <summary>Removes every manual pairing.</summary>
    [RelayCommand]
    private void ClearAlignment()
    {
        _overrides.Clear();
        Rebuild();
    }

    /// <summary>The left row of <paramref name="node"/>, if shown.</summary>
    protected CompareTreeItem? LeftItemOf(CompareNode node) => _leftItems.GetValueOrDefault(node);

    /// <summary>The right row of <paramref name="node"/>, if shown.</summary>
    protected CompareTreeItem? RightItemOf(CompareNode node) => _rightItems.GetValueOrDefault(node);

    /// <summary>Pairs the two trees and rebuilds both item trees; expansion is kept, the selection is cleared.</summary>
    protected void Rebuild(bool statusKept = false)
    {
        _ghosts = new();
        _leftItems = new(ReferenceEqualityComparer.Instance); _rightItems = new(ReferenceEqualityComparer.Instance);
        LeftSelected = null; RightSelected = null; MarkedLeft = []; MarkedRight = [];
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
        RefreshGhosts();
        AlignCommand.NotifyCanExecuteChanged(); UnpairCommand.NotifyCanExecuteChanged();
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

    /// <summary>Makes every blank placeholder as tall as the rows it faces (they change when the partner is expanded or collapsed).</summary>
    private void RefreshGhosts()
    {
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
