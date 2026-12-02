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

/// <summary>
/// The Sync &amp; Merge window: two sources as two independent trees. Clicking selects only on the clicked side; <see cref="AlignCommand"/> pads the
/// shorter side with blank rows so the two selected nodes sit on the same line. Sources are copied into a private working area when chosen, so
/// everything here is read-only against the real browsers; the area is deleted when the window closes.
/// </summary>
public sealed partial class CompareWindowViewModel : ViewModelBase, IDisposable
{
    private readonly CompareWorkspace _workspace = CompareWorkspace.Create();
    private readonly HashSet<string> _collapsedLeft = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedRight = new(StringComparer.Ordinal);
    private readonly List<CompareTreeItem> _spacers = new();
    private bool _swapping;
    private bool _mirroring;
    private bool _isAligned;
    private Dictionary<CompareNode, PairedNode> _pairs = new(ReferenceEqualityComparer.Instance);
    private Dictionary<CompareNode, CompareTreeItem> _leftItems = new(ReferenceEqualityComparer.Instance);
    private Dictionary<CompareNode, CompareTreeItem> _rightItems = new(ReferenceEqualityComparer.Instance);

    /// <summary>Creates the window model from the installations discovered by the shell.</summary>
    public CompareWindowViewModel(IReadOnlyList<BraveAppInfo> installations)
    {
        foreach (var app in installations)
        {
            RootChoices.Add(new CompareRootChoice(InstalledBraveSource.Describe(app) + "  (all profiles)", ws => InstalledBraveSource.ForInstallation(app, ws)));
            foreach (var profile in BraveProfileFinder.FindProfiles(app))
                RootChoices.Add(new CompareRootChoice("    " + InstalledBraveSource.Describe(app) + " / " + profile.ProfileName, ws => InstalledBraveSource.ForProfile(app, profile, ws)));
        }
        Status = RootChoices.Count == 0 ? "No Brave installation was found." : "Choose a root on each side.";
    }

    /// <summary>Gets the roots that can be picked for either side.</summary>
    public ObservableCollection<CompareRootChoice> RootChoices { get; } = new();

    /// <summary>Gets the left tree (one root item, or none).</summary>
    public ObservableCollection<CompareTreeItem> LeftRoots { get; } = new();

    /// <summary>Gets the right tree (one root item, or none).</summary>
    public ObservableCollection<CompareTreeItem> RightRoots { get; } = new();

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

    /// <summary>Gets the explanation under the Align button: what is selected and whether it can be aligned.</summary>
    public string AlignText => HasAnchorPair() ? "Lines up every matching row, and also " + LeftSelected!.Name + " ⇄ " + RightSelected!.Name + "."
        : "Lines up every matching row. Select two nodes of the same kind first to line those two up as well.";

    partial void OnLeftChoiceChanged(CompareRootChoice? value) { if (!_swapping) _ = LoadAsync(left: true, value); }
    partial void OnRightChoiceChanged(CompareRootChoice? value) { if (!_swapping) _ = LoadAsync(left: false, value); }
    partial void OnFilterChanged(CompareRowFilter value) => Rebuild();
    partial void OnLeftSelectedChanged(CompareTreeItem? value) { if (value?.IsSpacer == true) LeftSelected = null; SelectionChanged(); }
    partial void OnRightSelectedChanged(CompareTreeItem? value) { if (value?.IsSpacer == true) RightSelected = null; SelectionChanged(); }

    private void SelectionChanged() { OnPropertyChanged(nameof(AlignText)); AlignCommand.NotifyCanExecuteChanged(); }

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

    /// <summary>Align needs both sides loaded; selecting two nodes first is optional (see <see cref="Align"/>).</summary>
    private bool CanAlign() => LeftRoots.Count > 0 && RightRoots.Count > 0;

    /// <summary>Whether the two selected nodes are the same kind and category, so the user may line them up even when they are not counterparts.</summary>
    private bool HasAnchorPair() =>
        LeftSelected?.Node is { } l && RightSelected?.Node is { } r && l.Kind == r.Kind && l.Category == r.Category;

    /// <summary>
    /// Inserts blank rows so every pair of counterpart rows (same profile name, same component) sits on one line. If the user also selected two
    /// nodes of the same kind that are not counterparts, extra rows line those two up too (rows below them on the shorter side then shift).
    /// If the roots are different kinds (an installation against a profile) nothing lines up until two nodes are selected; those two are then paired by
    /// hand (including their children) and only the rows above the later one are padded, so the profile sits at the row of the one it is paired with.
    /// While aligned, expanding or collapsing a node on one side does the same to its counterpart and the blank rows are recomputed.
    /// Clear alignment (or choosing other roots) ends it.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAlign))]
    private void Align()
    {
        _isAligned = true;
        _alignLeft = HasAnchorPair() ? LeftSelected : null; _alignRight = HasAnchorPair() ? RightSelected : null;
        Realign();
        Status = !RootsPaired() && _alignLeft is null
            ? "The two roots are different kinds of item: select a profile (or component) on each side and press Align."
            : "Aligned: " + _spacers.Count + " blank rows added.";
    }

    private CompareTreeItem? _alignLeft;
    private CompareTreeItem? _alignRight;

    /// <summary>Removes the blank rows inserted by Align and stops mirroring expansion.</summary>
    [RelayCommand]
    private void ClearAlignment()
    {
        _isAligned = false; _alignLeft = _alignRight = null;
        RemoveSpacers();
        ApplyPairs(NodeComparer.PairRoots(Left?.Root, Right?.Root));
    }

    private void RemoveSpacers()
    {
        foreach (var spacer in _spacers) spacer.Siblings.Remove(spacer);
        _spacers.Clear();
    }

    private bool RootsPaired() => Left?.Root is { } l && Right?.Root is { } r && l.Kind == r.Kind;

    private void Realign()
    {
        RemoveSpacers();
        ApplyPairs(NodeComparer.PairRoots(Left?.Root, Right?.Root));
        if (!_isAligned) return;
        var anchored = _alignLeft is not null && _alignRight is not null;
        if (anchored) RePair(_alignLeft!, _alignRight!);
        if (RootsPaired()) AlignLists(LeftRoots, RightRoots);
        else if (anchored && _alignLeft!.IsExpanded && _alignRight!.IsExpanded) AlignLists(_alignLeft.Children, _alignRight.Children);
        if (!anchored) return;
        var (li, ri) = (RowIndex(LeftRoots, _alignLeft!), RowIndex(RightRoots, _alignRight!));
        if (li < 0 || ri < 0 || li == ri) return;
        var (shorter, count) = li < ri ? (_alignLeft!, ri - li) : (_alignRight!, li - ri);
        Pad(shorter.Siblings, shorter, count);
    }

    /// <summary>Replaces the default pairing with <paramref name="pairs"/> and refreshes every row's status and tint.</summary>
    private void ApplyPairs(IReadOnlyList<PairedNode> pairs)
    {
        _pairs = new(ReferenceEqualityComparer.Instance);
        Register(pairs.SelectMany(FlattenPairs));
        RefreshStatuses();
    }

    private void Register(IEnumerable<PairedNode> pairs)
    {
        foreach (var pair in pairs)
        {
            if (pair.Left is not null) _pairs[pair.Left] = pair;
            if (pair.Right is not null) _pairs[pair.Right] = pair;
        }
    }

    private void RefreshStatuses()
    {
        foreach (var item in _leftItems.Values.Concat(_rightItems.Values))
            item.Status = item.Node is { } node && _pairs.TryGetValue(node, out var pair) ? pair.Status : CompareStatus.Unknown;
    }

    /// <summary>
    /// Pairs two nodes by hand: each one's earlier partner (and that partner's subtree) becomes one-sided, and the two nodes and their subtrees are
    /// compared with each other instead.
    /// </summary>
    private void RePair(CompareTreeItem left, CompareTreeItem right)
    {
        if (left.Node is not { } a || right.Node is not { } b) return;
        foreach (var node in new[] { a, b })
        {
            if (!_pairs.TryGetValue(node, out var old)) continue;
            var partner = ReferenceEquals(old.Left, node) ? old.Right : old.Left;
            if (partner is null || ReferenceEquals(partner, a) || ReferenceEquals(partner, b)) continue;
            Register(FlattenPairs(_leftItems.ContainsKey(partner) ? NodeComparer.Pair(partner, null) : NodeComparer.Pair(null, partner)));
        }
        Register(FlattenPairs(NodeComparer.Pair(a, b)));
        RefreshStatuses();
    }

    /// <summary>
    /// Lines up two sibling lists: walks both in order, matches counterparts, and adds blank rows on the side that has fewer rows (including the rows of
    /// expanded children) so each matched pair starts on the same line. Matched pairs that are both expanded are aligned recursively first.
    /// </summary>
    private void AlignLists(ObservableCollection<CompareTreeItem> left, ObservableCollection<CompareTreeItem> right)
    {
        var ls = left.ToArray(); var rs = right.ToArray();
        var pads = new List<(ObservableCollection<CompareTreeItem> List, CompareTreeItem? Before, int Count)>();
        CompareTreeItem? NextOf(CompareTreeItem[] items, int index) => index + 1 < items.Length ? items[index + 1] : null;
        int i = 0, j = 0;
        while (i < ls.Length || j < rs.Length)
        {
            if (i >= ls.Length) { pads.Add((left, null, Rows(rs[j]))); j++; continue; }
            var counterpart = CounterpartOf(ls[i], true);
            var k = counterpart is null ? -1 : Array.IndexOf(rs, counterpart);
            if (k < j)
            {
                pads.Add((right, j < rs.Length ? rs[j] : null, Rows(ls[i]))); i++; continue;
            }
            for (var t = j; t < k; t++) pads.Add((left, ls[i], Rows(rs[t])));
            j = k;
            if (ls[i].IsExpanded && rs[j].IsExpanded) AlignLists(ls[i].Children, rs[j].Children);
            int dl = Rows(ls[i]), dr = Rows(rs[j]);
            if (dl > dr) pads.Add((right, NextOf(rs, j), dl - dr));
            else if (dr > dl) pads.Add((left, NextOf(ls, i), dr - dl));
            i++; j++;
        }
        foreach (var (list, before, count) in pads) Pad(list, before, count);
    }

    private void Pad(ObservableCollection<CompareTreeItem> list, CompareTreeItem? before, int count)
    {
        for (var n = 0; n < count; n++)
        {
            var spacer = CompareTreeItem.Spacer(list);
            var at = before is null ? list.Count : list.IndexOf(before);
            list.Insert(at < 0 ? list.Count : at, spacer);
            _spacers.Add(spacer);
        }
    }

    private static int Rows(CompareTreeItem item) => 1 + (item.IsExpanded ? item.Children.Sum(Rows) : 0);

    private CompareTreeItem? CounterpartOf(CompareTreeItem item, bool itemIsLeft)
    {
        if (item.Node is not { } node || !_pairs.TryGetValue(node, out var pair)) return null;
        var other = ReferenceEquals(pair.Left, node) ? pair.Right : pair.Left;
        return other is not null && (itemIsLeft ? _rightItems : _leftItems).TryGetValue(other, out var found) ? found : null;
    }

    private void OnExpansionChanged(bool left, CompareTreeItem item)
    {
        var collapsed = left ? _collapsedLeft : _collapsedRight;
        if (item.IsExpanded) collapsed.Remove(item.Path); else collapsed.Add(item.Path);
        if (!_isAligned || _mirroring) return;
        _mirroring = true;
        try
        {
            if (CounterpartOf(item, left) is { } counterpart) counterpart.IsExpanded = item.IsExpanded;
            Realign();
        }
        finally { _mirroring = false; }
    }

    private async Task LoadAsync(bool left, CompareRootChoice? choice)
    {
        (left ? Left : Right)?.Dispose();
        if (left) Left = null; else Right = null;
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

    private void Rebuild(bool statusKept = false)
    {
        _spacers.Clear(); _isAligned = false; _alignLeft = _alignRight = null;
        _leftItems = new(ReferenceEqualityComparer.Instance); _rightItems = new(ReferenceEqualityComparer.Instance);
        LeftSelected = null; RightSelected = null;
        LeftRoots.Clear(); RightRoots.Clear();
        var pairs = NodeComparer.PairRoots(Left?.Root, Right?.Root);
        _pairs = new(ReferenceEqualityComparer.Instance);
        Register(pairs.SelectMany(FlattenPairs));
        if (Left?.Root is { } leftRoot) Build(leftRoot, "", LeftRoots, true);
        if (Right?.Root is { } rightRoot) Build(rightRoot, "", RightRoots, false);
        AlignCommand.NotifyCanExecuteChanged();
        if (!statusKept) Status = Left is null || Right is null ? "Choose a root on each side." : Summarize(pairs);
    }

    private void Build(CompareNode node, string parentPath, ObservableCollection<CompareTreeItem> into, bool left)
    {
        var itemStatus = _pairs.TryGetValue(node, out var pair) ? pair.Status : CompareStatus.Unknown;
        var path = parentPath + "/" + node.Key;
        var collapsed = left ? _collapsedLeft : _collapsedRight;
        var item = new CompareTreeItem(node, itemStatus, path, into, !collapsed.Contains(path), changed => OnExpansionChanged(left, changed));
        foreach (var child in node.Children) Build(child, path, item.Children, left);
        // A node stays if it passes the filter itself or any descendant does, so the path to a match is never hidden.
        var shown = Filter switch
        {
            CompareRowFilter.All => true,
            CompareRowFilter.Diffs => itemStatus != CompareStatus.Same || item.Children.Count > 0,
            _ => itemStatus == CompareStatus.Same || item.Children.Count > 0
        };
        if (!shown) return;
        into.Add(item);
        (left ? _leftItems : _rightItems)[node] = item;
    }

    private static int RowIndex(IEnumerable<CompareTreeItem> roots, CompareTreeItem target)
    {
        var index = 0;
        foreach (var root in roots) if (Find(root, target, ref index)) return index;
        return -1;

        static bool Find(CompareTreeItem item, CompareTreeItem target, ref int index)
        {
            if (item == target) return true;
            index++;
            if (item.IsExpanded) foreach (var child in item.Children) if (Find(child, target, ref index)) return true;
            return false;
        }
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
    }
}
