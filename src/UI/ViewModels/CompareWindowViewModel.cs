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
    private readonly List<(CompareTreeItem Left, CompareTreeItem Right)> _alignments = new();
    private readonly List<(CompareTreeItem Item, int Index)> _moved = new();

    /// <summary>Gets the established alignments (left row, right row); the middle strip draws a sign for each.</summary>
    public IReadOnlyList<(CompareTreeItem Left, CompareTreeItem Right)> Alignments => IsTeaching ? _signs : _alignments;

    // Signs placed by hand in hand-arrange mode (start as a copy of the automatic alignments).
    private readonly List<(CompareTreeItem Left, CompareTreeItem Right)> _signs = new();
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
        {
            RootChoices.Add(new CompareRootChoice(prefix + InstalledBraveSource.Describe(app) + "  (all profiles)", ws => InstalledBraveSource.ForInstallation(app, ws)));
        }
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
    public string AlignText => LeftSelected is null || RightSelected is null ? "Select a node on each side to line them up."
        : !HasAnchorPair() ? "Different kinds of item (or different components) cannot be aligned."
        : LeftSelected.Name + "  ⇄  " + RightSelected.Name;

    partial void OnLeftChoiceChanged(CompareRootChoice? value) { if (!_swapping) _ = LoadAsync(left: true, value); }
    partial void OnRightChoiceChanged(CompareRootChoice? value) { if (!_swapping) _ = LoadAsync(left: false, value); }
    partial void OnFilterChanged(CompareRowFilter value) => Rebuild();
    partial void OnLeftSelectedChanged(CompareTreeItem? value) { if (value?.IsSpacer == true) LeftSelected = null; SelectionChanged(); }
    partial void OnRightSelectedChanged(CompareTreeItem? value) { if (value?.IsSpacer == true) RightSelected = null; SelectionChanged(); }

    private void SelectionChanged() { OnPropertyChanged(nameof(AlignText)); AlignCommand.NotifyCanExecuteChanged(); CompareBookmarksCommand.NotifyCanExecuteChanged(); }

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

    /// <summary>Align needs a node selected on each side, of the same kind and, for components, the same category (from any profile).</summary>
    private bool CanAlign() => !IsTeaching && HasAnchorPair();

    private static bool IsSelfOrDescendant(CompareTreeItem item, CompareTreeItem ancestor)
    {
        for (var node = item; node is not null; node = node.Parent) if (ReferenceEquals(node, ancestor)) return true;
        return false;
    }

    /// <summary>Whether the two selected nodes are the same kind and category, so the user may line them up even when they are not counterparts.</summary>
    private bool HasAnchorPair() =>
        LeftSelected?.Node is { } l && RightSelected?.Node is { } r && l.Kind == r.Kind && l.Category == r.Category;

    /// <summary>
    /// Lines up the two selected nodes (same kind and category, from any profile) the way the recorded examples in <c>docs/alignment-examples</c> show:
    /// a node switches position with its siblings (it is moved up or down, the siblings it passes shift the other way) until it sits on the same row as its
    /// partner, so no blank rows are needed. Blank rows are only the fallback when no reordering can bring the two rows together. Alignments accumulate and
    /// are applied oldest first; a move that would break an earlier alignment is not used. Earlier alignments of the children stay when their parents are aligned later
    /// (and the other way round); aligning a node again replaces its earlier partner. While aligned, expanding or collapsing an aligned node does the same to its partner. Clear alignment (or other roots) ends all of them.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAlign))]
    private void Align()
    {
        var (left, right) = (LeftSelected!, RightSelected!);
        RemoveSpacers();
        _alignments.RemoveAll(a => ReferenceEquals(a.Left, left) || ReferenceEquals(a.Right, right)); // a node has one partner
        _alignments.Add((left, right));
        Realign();
        var dropped = DropBrokenAlignments();
        LeftSelected = left; RightSelected = right; // moving rows around clears the tree selections
        Status = "Aligned " + _alignments.Count + (_alignments.Count == 1 ? " pair" : " pairs") + ": " + left.Name + " ⇄ " + right.Name + "."
            + (dropped > 0 ? " " + dropped + " earlier alignment(s) could not be kept together with it and were cleared." : "");
    }

    /// <summary>After realigning, removes earlier alignments that ended up on different rows (the newest always stays) and realigns once more.</summary>
    private int DropBrokenAlignments()
    {
        var newest = _alignments.Count - 1;
        var broken = _alignments.Where((a, k) => k != newest && RowIndex(LeftRoots, a.Left) is var x && RowIndex(RightRoots, a.Right) is var y && x >= 0 && y >= 0 && x != y).ToList();
        foreach (var a in broken) _alignments.Remove(a);
        if (broken.Count > 0) Realign();
        return broken.Count;
    }

    /// <summary>Gets whether the hand-arrange tool (a Debug-only developer aid) is offered.</summary>
    public bool CanTeach => SampleData.Enabled;

    /// <summary>Gets or sets whether rows are being arranged by hand to record an alignment example. Automatic alignment is paused meanwhile.</summary>
    [ObservableProperty] private bool _isTeaching;

    /// <summary>Gets or sets the free-text description saved with a recorded example.</summary>
    [ObservableProperty] private string _teachNote = "";

    private string _teachBefore = "";

    partial void OnIsTeachingChanged(bool value)
    {
        if (value) { _teachBefore = Describe(); _signs.Clear(); _signs.AddRange(_alignments); }
        else Realign(); // leaving: the automatic algorithm takes over again
        AlignCommand.NotifyCanExecuteChanged();
        RecordAlignmentBehaviourCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Inserts one blank row above <paramref name="item"/> (hand-arrange mode).</summary>
    public void TeachInsertBlank(CompareTreeItem? item) { if (IsTeaching && item is not null) Pad(item.Siblings, item, 1); }

    /// <summary>Places the alignment sign between the two selected rows, wherever they currently are (hand-arrange mode).</summary>
    public void TeachPlaceSign()
    {
        if (!IsTeaching || LeftSelected is null || RightSelected is null) return;
        _signs.RemoveAll(a => ReferenceEquals(a.Left, LeftSelected) || ReferenceEquals(a.Right, RightSelected));
        _signs.Add((LeftSelected, RightSelected));
        OnPropertyChanged(nameof(Alignments));
    }

    /// <summary>Removes the sign attached to either selected row (hand-arrange mode).</summary>
    public void TeachRemoveSign()
    {
        if (!IsTeaching) return;
        _signs.RemoveAll(a => ReferenceEquals(a.Left, LeftSelected) || ReferenceEquals(a.Right, RightSelected));
        OnPropertyChanged(nameof(Alignments));
    }

    /// <summary>Removes the blank row directly above <paramref name="item"/>, if there is one (hand-arrange mode).</summary>
    public void TeachRemoveBlank(CompareTreeItem? item)
    {
        if (!IsTeaching || item is null) return;
        var at = item.Siblings.IndexOf(item);
        if (at > 0 && item.Siblings[at - 1] is { IsSpacer: true } spacer) { item.Siblings.RemoveAt(at - 1); _spacers.Remove(spacer); }
    }

    /// <summary>Moves <paramref name="item"/> one place up or down among its siblings (hand-arrange mode); undone when leaving the mode.</summary>
    public void TeachMove(CompareTreeItem? item, int delta)
    {
        if (!IsTeaching || item is null) return;
        var at = item.Siblings.IndexOf(item);
        var to = at + delta;
        if (at < 0 || to < 0 || to >= item.Siblings.Count) return;
        _moved.Add((item, at));
        item.Siblings.Move(at, to);
    }

    /// <summary>
    /// Saves the current hand-arranged rows as a Markdown example under <c>docs/alignment-examples</c> (next to the solution file when found): the nodes that
    /// were selected, the alignments in place, the rows before and after, and the note. The examples are the specification for the alignment algorithm.
    /// </summary>
    [RelayCommand(CanExecute = nameof(IsTeaching))]
    private void RecordAlignmentBehaviour()
    {
        var folder = ExamplesFolder();
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "example-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".md");
        string PathOf(CompareTreeItem? i) { var parts = new List<string>(); for (var n = i; n is not null; n = n.Parent) parts.Insert(0, n.Name); return i is null ? "(none)" : string.Join(" > ", parts); }
        var text = "# Alignment example\n\n"
            + "Note: " + (string.IsNullOrWhiteSpace(TeachNote) ? "(none)" : TeachNote.Trim()) + "\n\n"
            + "Selected left : " + PathOf(LeftSelected) + "\nSelected right: " + PathOf(RightSelected) + "\n\n"
            + "Alignments in place when arranging started:\n" + (_alignments.Count == 0 ? "  (none)\n" : string.Concat(_alignments.Select(a => "  " + PathOf(a.Left) + "  <->  " + PathOf(a.Right) + "\n"))) + "\n"
            + "## Before (rows side by side; ► = selected, · = blank row)\n\n```\n" + _teachBefore + "```\n\n"
            + "## After (arranged by hand)\n\n```\n" + Describe() + "```\n";
        File.WriteAllText(path, text);
        Status = "Recorded alignment example: " + path;
    }

    private static string ExamplesFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "BraveBackup.slnx"))) return Path.Combine(dir.FullName, "docs", "alignment-examples");
        return Path.Combine(Path.GetTempPath(), "BraveBackup-alignment-examples");
    }

    /// <summary>
    /// The visible rows of both trees side by side, one line per row; indentation is the depth. A row pair joined by an alignment sign shows ⇄ between the
    /// columns, otherwise |; signs joining rows on different lines are listed under the rows.
    /// </summary>
    private string Describe()
    {
        List<(string Text, CompareTreeItem Item)> Side(IEnumerable<CompareTreeItem> roots, CompareTreeItem? selected)
        {
            var lines = new List<(string, CompareTreeItem)>();
            void Walk(CompareTreeItem item, int depth)
            {
                lines.Add((new string(' ', depth * 2) + (item.IsSpacer ? "·" : (ReferenceEquals(item, selected) ? "► " : "") + item.Name + " [" + item.Node?.Kind + "]"), item));
                if (item.IsExpanded) foreach (var child in item.Children) Walk(child, depth + 1);
            }
            foreach (var root in roots) Walk(root, 0);
            return lines;
        }
        var (l, r) = (Side(LeftRoots, LeftSelected), Side(RightRoots, RightSelected));
        var signs = Alignments;
        var width = l.Count == 0 ? 0 : l.Max(x => x.Text.Length) + 4;
        var rows = string.Concat(Enumerable.Range(0, Math.Max(l.Count, r.Count)).Select(i =>
        {
            var sign = i < l.Count && i < r.Count && signs.Any(a => ReferenceEquals(a.Left, l[i].Item) && ReferenceEquals(a.Right, r[i].Item));
            return (i < l.Count ? l[i].Text : "").PadRight(width) + (sign ? "⇄ " : "| ") + (i < r.Count ? r[i].Text : "") + "\n";
        }));
        var slanted = signs.Where(a => { var x = l.FindIndex(e => ReferenceEquals(e.Item, a.Left)); var y = r.FindIndex(e => ReferenceEquals(e.Item, a.Right)); return x != y; })
            .Select(a => "  sign: " + a.Left.Name + " (left row " + l.FindIndex(e => ReferenceEquals(e.Item, a.Left)) + ")  ⇄  " + a.Right.Name + " (right row " + r.FindIndex(e => ReferenceEquals(e.Item, a.Right)) + ")\n");
        return rows + string.Concat(slanted);
    }

    /// <summary>Removes the blank rows inserted by Align and stops mirroring expansion.</summary>
    [RelayCommand]
    private void ClearAlignment()
    {
        _alignments.Clear();
        RemoveSpacers();
        ApplyPairs(NodeComparer.PairRoots(Left?.Root, Right?.Root));
    }

    private void RemoveSpacers()
    {
        foreach (var spacer in _spacers) spacer.Siblings.Remove(spacer);
        _spacers.Clear();
        // Put rows that were moved to the bottom of their parent back where they were (last moved first).
        for (var i = _moved.Count - 1; i >= 0; i--)
        {
            var (item, index) = _moved[i];
            if (item.Siblings.Remove(item)) item.Siblings.Insert(Math.Min(index, item.Siblings.Count), item);
        }
        _moved.Clear();
    }

    private void Realign()
    {
        var (selectedLeft, selectedRight) = (LeftSelected, RightSelected);
        RemoveSpacers();
        var done = new List<(CompareTreeItem Left, CompareTreeItem Right)>();
        foreach (var pair in _alignments.ToList())
        {
            LineUp(pair.Left, pair.Right, done);
            done.Add(pair);
        }
        if (selectedLeft is not null) LeftSelected = selectedLeft;
        if (selectedRight is not null) RightSelected = selectedRight;
        AlignCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Brings two nodes onto one row: first by moving the right node to the left node's row, then the left to the right's, then both to the highest row
    /// they can both reach among their siblings; a move is skipped when it would break an alignment already in <paramref name="done"/>. When no reordering
    /// works, blank rows go above the node that sits higher.
    /// </summary>
    private void LineUp(CompareTreeItem left, CompareTreeItem right, List<(CompareTreeItem Left, CompareTreeItem Right)> done)
    {
        var (li, ri) = (RowIndex(LeftRoots, left), RowIndex(RightRoots, right));
        if (li < 0 || ri < 0 || li == ri) return;
        if (TryMove(done, (right, li)) || TryMove(done, (left, ri))) return;
        var common = Reachable(left).Intersect(Reachable(right)).OrderBy(r => r).Select(r => (int?)r).FirstOrDefault();
        if (common is { } row && TryMove(done, (left, row), (right, row))) return;
        var (higher, count) = li < ri ? (left, ri - li) : (right, li - ri);
        Pad(higher.Siblings, higher, count);
    }

    /// <summary>Applies the moves (item → target row) and keeps them only if every alignment in <paramref name="done"/> still holds; otherwise undoes them.</summary>
    private bool TryMove(List<(CompareTreeItem Left, CompareTreeItem Right)> done, params (CompareTreeItem Item, int Row)[] moves)
    {
        var mark = _moved.Count;
        foreach (var (item, row) in moves)
        {
            var index = IndexForRow(item, row);
            if (index is null) { UndoMoves(mark); return false; }
            var at = item.Siblings.IndexOf(item);
            if (index == at) continue;
            _moved.Add((item, at));
            item.Siblings.Move(at, index.Value);
        }
        if (done.All(a => RowIndex(LeftRoots, a.Left) == RowIndex(RightRoots, a.Right))) return true;
        UndoMoves(mark);
        return false;
    }

    private void UndoMoves(int mark)
    {
        for (var i = _moved.Count - 1; i >= mark; i--)
        {
            var (item, index) = _moved[i];
            if (item.Siblings.Remove(item)) item.Siblings.Insert(Math.Min(index, item.Siblings.Count), item);
        }
        _moved.RemoveRange(mark, _moved.Count - mark);
    }

    private IEnumerable<CompareTreeItem> RootsOf(CompareTreeItem item)
    {
        var top = item;
        while (top.Parent is not null) top = top.Parent;
        return LeftRoots.Contains(top) ? LeftRoots : RightRoots;
    }

    /// <summary>Number of rows a node takes while its subtree is shown.</summary>
    private static int Size(CompareTreeItem item) => 1 + (item.IsExpanded ? item.Children.Sum(Size) : 0);

    /// <summary>The rows <paramref name="item"/> could take by changing its place among its siblings (nothing else moves), keyed by the insertion index.</summary>
    private List<(int Index, int Row)> Positions(CompareTreeItem item)
    {
        var others = item.Siblings.Where(s => !ReferenceEquals(s, item)).ToList();
        var row = item.Parent is null ? 0 : RowIndex(RootsOf(item), item.Parent) + 1;
        var positions = new List<(int, int)>();
        for (var k = 0; k <= others.Count; k++)
        {
            positions.Add((k, row));
            if (k < others.Count) row += Size(others[k]);
        }
        return positions;
    }

    private IEnumerable<int> Reachable(CompareTreeItem item) => Positions(item).Select(p => p.Row);

    private int? IndexForRow(CompareTreeItem item, int row) => Positions(item).Where(p => p.Row == row).Select(p => (int?)p.Index).FirstOrDefault();

    /// <summary>The 0-based line of <paramref name="target"/> counting only visible rows, or -1 when it is hidden.</summary>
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

    private void Pad(ObservableCollection<CompareTreeItem> list, CompareTreeItem? before, int count)
    {
        for (var n = 0; n < count; n++)
        {
            var spacer = CompareTreeItem.Spacer(list, before?.Parent);
            var at = before is null ? list.Count : list.IndexOf(before);
            list.Insert(at < 0 ? list.Count : at, spacer);
            _spacers.Add(spacer);
        }
    }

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
        if (_alignments.Count == 0 || _mirroring || IsTeaching) return;
        _mirroring = true;
        try
        {
            var pair = _alignments.FirstOrDefault(a => ReferenceEquals(a.Left, item) || ReferenceEquals(a.Right, item));
            var counterpart = pair.Left is null ? CounterpartOf(item, left) : ReferenceEquals(pair.Left, item) ? pair.Right : pair.Left;
            if (counterpart is not null) counterpart.IsExpanded = item.IsExpanded;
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
        _spacers.Clear(); _moved.Clear(); _alignments.Clear();
        _leftItems = new(ReferenceEqualityComparer.Instance); _rightItems = new(ReferenceEqualityComparer.Instance);
        LeftSelected = null; RightSelected = null;
        LeftRoots.Clear(); RightRoots.Clear();
        var pairs = NodeComparer.PairRoots(Left?.Root, Right?.Root);
        _pairs = new(ReferenceEqualityComparer.Instance);
        Register(pairs.SelectMany(FlattenPairs));
        if (Left?.Root is { } leftRoot) Build(leftRoot, "", LeftRoots, true, null);
        if (Right?.Root is { } rightRoot) Build(rightRoot, "", RightRoots, false, null);
        AlignCommand.NotifyCanExecuteChanged();
        if (!statusKept) Status = Left is null || Right is null ? "Choose a root on each side." : Summarize(pairs);
    }

    private void Build(CompareNode node, string parentPath, ObservableCollection<CompareTreeItem> into, bool left, CompareTreeItem? parent)
    {
        var itemStatus = _pairs.TryGetValue(node, out var pair) ? pair.Status : CompareStatus.Unknown;
        var path = parentPath + "/" + node.Key;
        var collapsed = left ? _collapsedLeft : _collapsedRight;
        var item = new CompareTreeItem(node, itemStatus, path, into, !collapsed.Contains(path), changed => OnExpansionChanged(left, changed)) { Parent = parent };
        foreach (var child in node.Children) Build(child, path, item.Children, left, item);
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
