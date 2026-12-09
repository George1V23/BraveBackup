using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BraveBackup.Backup.Compare;
using BraveBackup.Backup.Discovery;
using BraveBackup.Platform.Files;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BraveBackup.UI.ViewModels;

/// <summary>A root the user can put on one side: an installed Brave or one of its profiles.</summary>
public sealed record CompareRootChoice(string Label, Func<CompareWorkspace, ICompareSource> Open)
{
    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>Which nodes the trees show.</summary>
public enum CompareRowFilter { All, Diffs, Same }

/// <summary>Two rows that face each other with a sign between them: how they compare, and whether the user paired them by hand.</summary>
public sealed record RowPair(CompareTreeItem Left, CompareTreeItem Right, CompareStatus Status, bool Manual);

/// <summary>
/// The Sync &amp; Merge window: two sources as two trees with aligned rows, like the folder compare of Beyond Compare, WinMerge, Meld and KDiff3.
/// Below a pair of folders the children are matched by name (folders with folders, files with files), rows run folders first then files, each by
/// name, and an item with no partner faces a blank placeholder as tall as its subtree. <see cref="AlignCommand"/> ("Align With") pairs two nodes of
/// the same kind and level by hand. Sources are copied into a private working area when chosen, so everything here is read-only against the real
/// browsers; the area is deleted when the window closes. See <c>docs/sync-merge-alignment.md</c>.
/// </summary>
public sealed partial class CompareWindowViewModel : ViewModelBase, IDisposable
{
    private readonly CompareWorkspace _workspace = CompareWorkspace.Create();
    private readonly HashSet<string> _collapsedLeft = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedRight = new(StringComparer.Ordinal);
    private bool _swapping;
    private bool _mirroring;
    private List<(CompareNode Left, CompareNode Right)> _overrides = new();
    private List<CompareTreeItem> _ghosts = new();
    private Dictionary<CompareNode, PairedNode> _pairs = new(ReferenceEqualityComparer.Instance);
    private Dictionary<CompareNode, CompareTreeItem> _leftItems = new(ReferenceEqualityComparer.Instance);
    private Dictionary<CompareNode, CompareTreeItem> _rightItems = new(ReferenceEqualityComparer.Instance);

    /// <summary>Creates the window model from the installations discovered by the shell.</summary>
    public CompareWindowViewModel(IReadOnlyList<BraveAppInfo> installations)
    {
        _sample = SampleData.Create();
        if (!SampleData.OnlySamples || _sample is null) AddInstallations(installations, "");
        if (_sample is not null) AddInstallations(_sample.Installations, SamplePrefix);
        Status = RootChoices.Count == 0 ? "No Brave installation was found." : "Choose a root on each side.";
    }

    private const string SamplePrefix = "[sample] ";
    private readonly SampleData? _sample;

    private void AddInstallations(IReadOnlyList<BraveAppInfo> installations, string prefix)
    {
        foreach (var app in installations)
            RootChoices.Add(new CompareRootChoice(prefix + InstalledBraveSource.Describe(app) + "  (all profiles)", ws => InstalledBraveSource.ForInstallation(app, ws)));
    }

    /// <summary>Gets the roots that can be picked for either side.</summary>
    public ObservableCollection<CompareRootChoice> RootChoices { get; } = new();

    /// <summary>Gets the left tree (one root item, or none).</summary>
    public ObservableCollection<CompareTreeItem> LeftRoots { get; } = new();

    /// <summary>Gets the right tree (one root item, or none).</summary>
    public ObservableCollection<CompareTreeItem> RightRoots { get; } = new();

    /// <summary>Gets the rows that face each other with a sign between them (a real row on each side).</summary>
    public IReadOnlyList<RowPair> RowPairs { get; private set; } = [];

    /// <summary>Gets the left source, if loaded.</summary>
    public ICompareSource? Left { get; private set; }

    /// <summary>Gets the right source, if loaded.</summary>
    public ICompareSource? Right { get; private set; }

    /// <summary>Gets or sets the left root choice.</summary>
    [ObservableProperty] private CompareRootChoice? _leftChoice;

    /// <summary>Gets or sets the right root choice.</summary>
    [ObservableProperty] private CompareRootChoice? _rightChoice;

    /// <summary>Gets or sets the row selected in the left tree; independent of the right tree.</summary>
    [ObservableProperty] private CompareTreeItem? _leftSelected;

    /// <summary>Gets or sets the row selected in the right tree; independent of the left tree.</summary>
    [ObservableProperty] private CompareTreeItem? _rightSelected;

    /// <summary>Gets or sets the node filter.</summary>
    [ObservableProperty] private CompareRowFilter _filter = CompareRowFilter.All;

    /// <summary>Gets the status bar text.</summary>
    [ObservableProperty] private string _status = "";

    /// <summary>Gets whether a source is being copied into the working area.</summary>
    [ObservableProperty] private bool _isLoading;

    /// <summary>Gets the explanation of the Align button: what is selected and whether the two can be paired.</summary>
    public string AlignText => LeftSelected is null || RightSelected is null ? "Select a node on each side to pair them."
        : !HasAnchorPair() ? "Only nodes of the same kind (and component) can be paired."
        : !ParentsFace() ? "Not at the same level: pair their parents first."
        : LeftSelected.Name + "  ⇄  " + RightSelected.Name;

    partial void OnLeftChoiceChanged(CompareRootChoice? value) { if (!_swapping) _ = LoadAsync(left: true, value); }
    partial void OnRightChoiceChanged(CompareRootChoice? value) { if (!_swapping) _ = LoadAsync(left: false, value); }
    partial void OnFilterChanged(CompareRowFilter value) => Rebuild();
    partial void OnLeftSelectedChanged(CompareTreeItem? value) { if (value?.IsSpacer == true) LeftSelected = null; SelectionChanged(); }
    partial void OnRightSelectedChanged(CompareTreeItem? value) { if (value?.IsSpacer == true) RightSelected = null; SelectionChanged(); }

    private void SelectionChanged()
    {
        OnPropertyChanged(nameof(AlignText));
        AlignCommand.NotifyCanExecuteChanged(); UnpairCommand.NotifyCanExecuteChanged(); CompareBookmarksCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Opens the bookmarks leaf window for two bookmarks components (left node, right node, left title, right title); set by the window.</summary>
    public Action<CompareNode, CompareNode, string, string>? OpenBookmarks { get; set; }

    private static bool IsStagedBookmarks(CompareTreeItem? item) => item?.Node is { Category: "bookmarks", Staged: not null };

    private static string PathOf(CompareTreeItem item)
    {
        var parts = new List<string>();
        for (var n = item; n is not null; n = n.Parent) parts.Insert(0, n.Name);
        return string.Join(" › ", parts);
    }

    /// <summary>Compares the two selected Bookmarks components in detail and lets the user copy differences either way.</summary>
    [RelayCommand(CanExecute = nameof(CanCompareBookmarks))]
    private void CompareBookmarks() => OpenBookmarks?.Invoke(LeftSelected!.Node!, RightSelected!.Node!, PathOf(LeftSelected), PathOf(RightSelected));

    private bool CanCompareBookmarks() => IsStagedBookmarks(LeftSelected) && IsStagedBookmarks(RightSelected);

    /// <summary>Shows every node.</summary>
    [RelayCommand] private void ShowAll() => Filter = CompareRowFilter.All;

    /// <summary>Shows only differing (or not yet comparable) nodes and their parents.</summary>
    [RelayCommand] private void ShowDiffs() => Filter = CompareRowFilter.Diffs;

    /// <summary>Shows only identical nodes.</summary>
    [RelayCommand] private void ShowSame() => Filter = CompareRowFilter.Same;

    /// <summary>Exchanges the left and right sides.</summary>
    [RelayCommand]
    private void Swap()
    {
        _swapping = true;
        (Left, Right) = (Right, Left);
        (LeftChoice, RightChoice) = (RightChoice, LeftChoice);
        var swapped = _collapsedLeft.ToList(); _collapsedLeft.Clear(); _collapsedLeft.UnionWith(_collapsedRight); _collapsedRight.Clear(); _collapsedRight.UnionWith(swapped);
        _overrides = _overrides.Select(o => (o.Right, o.Left)).ToList();
        _swapping = false;
        Rebuild();
    }

    /// <summary>Expands every node on both sides.</summary>
    [RelayCommand] private void ExpandAll() { _collapsedLeft.Clear(); _collapsedRight.Clear(); Rebuild(); }

    /// <summary>Collapses everything below the roots on both sides.</summary>
    [RelayCommand]
    private void CollapseAll()
    {
        foreach (var item in LeftRoots.SelectMany(Flatten).Where(i => i.Children.Count > 0)) _collapsedLeft.Add(item.Path);
        foreach (var item in RightRoots.SelectMany(Flatten).Where(i => i.Children.Count > 0)) _collapsedRight.Add(item.Path);
        Rebuild();
    }

    /// <summary>Copies both sources again from the real browsers.</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        var (left, right) = (LeftChoice, RightChoice);
        await LoadAsync(true, left); await LoadAsync(false, right);
    }

    /// <summary>Whether the two selected nodes are the same kind (and, for components, the same category), the only nodes that may be paired by hand.</summary>
    private bool HasAnchorPair() =>
        LeftSelected?.Node is { } l && RightSelected?.Node is { } r && l.Kind == r.Kind && l.Category == r.Category;

    /// <summary>Whether the parents of the two selected nodes face each other (or both are roots), i.e. the nodes are at the same level of one folder pair.</summary>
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
        _overrides.RemoveAll(o => ReferenceEquals(o.Left, ln) || ReferenceEquals(o.Right, rn));
        _overrides.Add((ln, rn));
        Rebuild(statusKept: true);
        LeftSelected = _leftItems.GetValueOrDefault(ln); RightSelected = _rightItems.GetValueOrDefault(rn);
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

    private async Task LoadAsync(bool left, CompareRootChoice? choice)
    {
        (left ? Left : Right)?.Dispose();
        if (left) Left = null; else Right = null;
        _overrides.Clear();
        if (choice is null) { Rebuild(); return; }
        IsLoading = true; Status = "Copying " + choice.Label.Trim() + "…";
        try
        {
            var source = await Task.Run(() => choice.Open(_workspace));
            if (left) Left = source; else Right = source;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Status = "Could not read " + choice.Label.Trim() + ".";
            IsLoading = false; Rebuild(statusKept: true); return;
        }
        IsLoading = false;
        Rebuild();
    }

    /// <summary>Pairs the two trees and rebuilds both item trees; expansion is kept, the selection is cleared.</summary>
    private void Rebuild(bool statusKept = false)
    {
        _ghosts = new();
        _leftItems = new(ReferenceEqualityComparer.Instance); _rightItems = new(ReferenceEqualityComparer.Instance);
        LeftSelected = null; RightSelected = null;
        LeftRoots.Clear(); RightRoots.Clear();
        var pairs = NodeComparer.PairRoots(Left?.Root, Right?.Root, _overrides);
        _pairs = new(ReferenceEqualityComparer.Instance);
        foreach (var pair in pairs.SelectMany(FlattenPairs))
        {
            if (pair.Left is not null) _pairs[pair.Left] = pair;
            if (pair.Right is not null) _pairs[pair.Right] = pair;
        }
        var rowPairs = new List<RowPair>();
        foreach (var pair in pairs) BuildPair(pair, "", LeftRoots, RightRoots, null, null, rowPairs);
        RowPairs = rowPairs;
        RefreshGhosts();
        AlignCommand.NotifyCanExecuteChanged(); UnpairCommand.NotifyCanExecuteChanged(); CompareBookmarksCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(AlignText)); OnPropertyChanged(nameof(RowPairs));
        if (!statusKept) Status = Left is null || Right is null ? "Choose a root on each side." : Summarize(pairs);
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

    private static IEnumerable<PairedNode> FlattenPairs(PairedNode node) => new[] { node }.Concat(node.Children.SelectMany(FlattenPairs));

    private static string Summarize(IReadOnlyList<PairedNode> pairs)
    {
        var components = pairs.SelectMany(FlattenPairs).Where(n => (n.Left ?? n.Right)!.Kind == CompareNodeKind.Component).ToList();
        int Count(CompareStatus s) => components.Count(n => n.Status == s);
        return $"{components.Count} components: {Count(CompareStatus.Differs)} differ, {Count(CompareStatus.OnlyLeft)} only left, {Count(CompareStatus.OnlyRight)} only right, {Count(CompareStatus.Same)} same, {Count(CompareStatus.Unknown)} not compared yet.";
    }

    /// <summary>Closes both sources and deletes the working area; nothing real was changed.</summary>
    public void Dispose()
    {
        Left?.Dispose(); Right?.Dispose();
        _workspace.Dispose();
        _sample?.Dispose();
    }
}
