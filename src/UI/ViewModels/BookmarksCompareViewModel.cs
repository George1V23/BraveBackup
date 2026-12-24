using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Threading.Tasks;
using BraveBackup.Application.Restore;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Compare;
using BraveBackup.Platform.Files;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

// One pending user action: what it does to each side's file, and for a move across sides the side the items leave (true = left).
using Change = (BraveBackup.Backup.Categories.Bookmarks.BookmarkStep[] Left, BraveBackup.Backup.Categories.Bookmarks.BookmarkStep[] Right, bool? MovedFromLeft);

namespace BraveBackup.UI.ViewModels;

/// <summary>
/// The bookmarks window of Sync &amp; Merge: the working copies of two Bookmarks components as two aligned trees (main folders, folders, bookmarks;
/// folders first, then bookmarks, each by name). The user copies folders and bookmarks to the other side, moves them (Cut and Paste, or drag) within a side or
/// across, or removes them; the change shows in the tree at once but stays pending, with undo and redo. Only <see cref="ApplyCommand"/> writes: into an
/// installed profile through the restore engine (Brave closed, automatic safety backup, exact rollback), into a backup or an export folder as a new file with
/// the old one kept as <c>.previous</c>. Each side's file is written once; when both change, the side items were moved from is written last, so a failed
/// write never loses an item. For that reason moves across sides go one way per Apply. <see cref="AbortCommand"/> closes without writing.
/// </summary>
public sealed partial class BookmarksCompareViewModel : ApplyingCompareViewModel
{
    private CompareNode _left, _right;
    private RestorePhase _seenPhase;
    private CompareNode _leftTree, _rightTree;
    private readonly List<Change> _pending = new();
    private readonly Stack<State> _undo = new(), _redo = new();
    private State[] _redoBefore = [];  // what could be redone before the change in progress (it ends that), to tell a change that equals a Redo
    private bool _settle;              // a change was recorded and is not yet compared with the history
    private (bool FromLeft, bool Move, List<CompareNode> Nodes)? _carry;
    private readonly List<(BookmarksCopyPlan Plan, byte[] Original)> _writes = []; // the installed profiles the last Apply wrote, with their files from before it
    private readonly List<bool> _sidesWritten = [];
    private (bool FirstLeft, bool Blocked)? _order;
    private bool _writingLeft;

    /// <param name="left">The bookmarks component shown on the left.</param>
    /// <param name="right">The bookmarks component shown on the right.</param>
    /// <param name="leftTitle">Where the left bookmarks come from, for display.</param>
    /// <param name="rightTitle">Where the right bookmarks come from, for display.</param>
    /// <param name="safetyFolder">App-managed folder for the automatic safety backup; null uses the default.</param>
    public BookmarksCompareViewModel(CompareNode left, CompareNode right, string leftTitle, string rightTitle, string? safetyFolder = null) : base(safetyFolder)
    {
        _left = left; _right = right; LeftTitle = leftTitle; RightTitle = rightTitle;
        var (oldLeft, oldRight) = (_leftTree, _rightTree);
        (_leftTree, _rightTree) = Fresh();
        KeepPairings(oldLeft, oldRight);
        Rebuild();
        CollapseAllNow(); // starts as the main folders side by side
    }

    // Between two installed browsers "Mobile bookmarks" is shown only when a side has bookmarks in it, as Brave itself hides it while empty.
    private (CompareNode, CompareNode) Fresh()
    {
        var left = BookmarkTree.Build(BookmarksCopyPlan.Read(_left), LeftTitle);
        var right = BookmarkTree.Build(BookmarksCopyPlan.Read(_right), RightTitle);
        if (!Live(_left) || !Live(_right) || HasMobile(left) || HasMobile(right)) return (left, right);
        return (WithoutMobile(left), WithoutMobile(right));

        static bool HasLinks(CompareNode node) => node.Kind == CompareNodeKind.Bookmark || node.Children.Any(HasLinks);
        static bool HasMobile(CompareNode tree) => tree.Children.Any(c => c.Key == "synced" && HasLinks(c));
        static CompareNode WithoutMobile(CompareNode tree) => tree with { Children = tree.Children.Where(c => c.Key != "synced").ToList() };
    }

    /// <inheritdoc />
    protected override bool AllowsCrossLevel => true;

    /// <inheritdoc />
    protected override CompareNode? LeftRootNode => _leftTree;

    /// <inheritdoc />
    protected override CompareNode? RightRootNode => _rightTree;

    /// <inheritdoc />
    protected override bool HideRoot => true;

    /// <summary>Gets the left side's description.</summary>
    public string LeftTitle { get; }

    /// <summary>Gets the right side's description.</summary>
    public string RightTitle { get; }

    /// <summary>Gets how many changes are pending (shown in the trees, not yet written).</summary>
    public int PendingCount => _pending.Count;

    /// <summary>Gets the text naming what is pending and where it goes.</summary>
    public string PendingText
    {
        get
        {
            if (_pending.Count == 0) return "Nothing pending. Click folders or bookmarks (Ctrl+click for several), right-click and choose Copy or Cut, then click the place on the other side (Cut can also be pasted on the same side).";
            var sources = _pending.Where(p => p.MovedFromLeft is not null).Select(p => p.MovedFromLeft!.Value).Distinct().ToList();
            var from = sources.Count == 1 ? sources[0] : (bool?)null;
            // Where something arrives (or, with removals only, what they are removed from); the removals that complete a move across sides do not count.
            bool Into(bool left) => _pending.Any(p => Steps(p, left).Any(s => s is not BookmarkStep.Remove) || p.MovedFromLeft != left && Steps(p, left).Length > 0);
            var text = _pending.Count + (_pending.Count == 1 ? " change" : " changes") + " pending into "
                  + (Into(true) && Into(false) ? "both profiles. " : "the " + Side(Into(true)) + " profile (" + (Into(true) ? LeftTitle : RightTitle) + "). ");
            if (from is { } source) text += "Moved items are removed from the " + Side(source) + " profile in the same Apply, after the copy is written.";
            else if (Has(true) && Has(false)) text += "Both sides are written by one Apply" + (sources.Count > 1 ? "; the side that gives up items goes last." : ".");
            return text;
        }
    }

    /// <summary>Gets the reason Apply is unavailable, or empty.</summary>
    public string ApplyHint => _pending.Count == 0 ? ""
        : !CanWriteAll() ? "That side cannot be written (only installed Brave profiles, backups and export folders can)."
        : Has(true) && Has(false) && Order().Blocked ? "Each side would give up items the other one does not have yet. Undo the moves in one direction (Ctrl+Z), Apply, and move the rest in a new comparison."
        : "";

    private static string Side(bool left) => left ? "left" : "right";
    private CompareNode Node(bool left) => left ? _left : _right;
    private CompareNode Tree(bool left) => left ? _leftTree : _rightTree;
    private static BookmarkStep[] Steps(Change change, bool left) => left ? change.Left : change.Right;
    private static Change On(bool left, BookmarkStep[] steps) => left ? (steps, [], null) : ([], steps, null);
    private bool Has(bool left) => _pending.Any(p => Steps(p, left).Length > 0);

    // Which side to write first. Moves in both directions can leave each side without items the other one only has in the pending state; then nothing is
    // written (a failed second write would lose them), so Apply is refused.
    private (bool FirstLeft, bool Blocked) Order()
    {
        if (_order is { } known) return known;
        List<BookmarkStep> Of(bool left) => _pending.SelectMany(p => Steps(p, left)).ToList();
        bool firstLeft = !_pending.Any(p => p.Left.Any(s => s is BookmarkStep.Remove)), blocked = false;
        try
        {
            var (oldLeft, newLeft) = (BookmarksCopyPlan.Addresses(_left, []), BookmarksCopyPlan.Addresses(_left, Of(true)));
            var (oldRight, newRight) = (BookmarksCopyPlan.Addresses(_right, []), BookmarksCopyPlan.Addresses(_right, Of(false)));
            bool Risk(HashSet<string> before, HashSet<string> after, HashSet<string> otherBefore, HashSet<string> otherAfter) =>
                before.Any(u => !after.Contains(u) && otherAfter.Contains(u) && !otherBefore.Contains(u));
            bool riskLeft = Risk(oldLeft, newLeft, oldRight, newRight), riskRight = Risk(oldRight, newRight, oldLeft, newLeft);
            blocked = riskLeft && riskRight;
            if (riskLeft != riskRight) firstLeft = riskRight; // the side that gives items away is written last
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException or InvalidOperationException) { }
        return (_order = (firstLeft, blocked)).Value;
    }
    private bool CanWriteAll() => (!Has(true) || Writable(_left)) && (!Has(false) || Writable(_right));

    // The sides one Apply writes, in order: the only side with changes, else the one that gives nothing away first.
    private List<bool> Sides() => !Has(true) || !Has(false) ? [Has(true)] : [Order().FirstLeft, !Order().FirstLeft];

    /// <inheritdoc />
    public override bool NeedsTargetPassword => _pending.Count > 0 && Sides().Any(l => Node(l).WriteBack is ArchiveTarget { Encrypted: true });

    /// <inheritdoc />
    public override string ApplyNote => _pending.Count == 0 || Sides().Count > 1 ? Both : Live(Node(Sides()[0])) ? LiveNote : FileNote(Node(Sides()[0]));

    private const string Pending = " Changes are pending until you press Apply; a move writes both sides in that one step.";
    private const string LiveNote = "Brave must be closed on the receiving profile. Its current bookmarks are saved automatically first (in an app-managed folder only you can read), so the change can be undone." + Pending;
    private const string Both = "Into an installed profile: Brave must be closed, and its current bookmarks are saved automatically first so the change can be undone. Into a backup or an export folder: a new file is written and the old one is kept as <name>.previous." + Pending;
    private static string FileNote(CompareNode node) => "The " + (node.WriteBack is ArchiveTarget ? "backup" : "export file") + " is rewritten as a new file and checked; the previous version is kept next to it as <name>.previous." + Pending;

    public bool HasHint => ApplyHint.Length != 0;

    // After a write (or its rollback) the trees show what the written profiles' files hold now: their working copies are read again from disk and the
    // pending changes are done. While the other side still waits for its own Apply nothing changes, as its pending changes are shown in the trees.
    private void ShowDisk()
    {
        foreach (var left in _sidesWritten.Distinct().Where(l => Live(Node(l)) && Node(l).Staged is not null))
        {
            CompareNode updated;
            try { updated = BookmarksCopyPlan.Reread(Node(left)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return; }
            if (left) _left = updated; else _right = updated;
        }
        var (oldLeft, oldRight) = (_leftTree, _rightTree);
        _pending.Clear(); ForgetHistory(); _order = null;
        (_leftTree, _rightTree) = Fresh();
        KeepPairings(oldLeft, oldRight);
        Rebuild();
    }

    /// <inheritdoc />
    protected override void Changed()
    {
        if (_settle) Settle();
        base.Changed();
        _order = null;
        if (Phase != _seenPhase) { _seenPhase = Phase; if (Phase is RestorePhase.RolledBack) ShowDisk(); }
        OnPropertyChanged(nameof(CanUndoWrite)); UndoWriteCommand.NotifyCanExecuteChanged();
        foreach (var n in new[] { nameof(PendingCount), nameof(PendingText), nameof(ApplyHint), nameof(HasHint) }) OnPropertyChanged(n);
        ApplyCommand.NotifyCanExecuteChanged(); ClearPendingCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged(); RedoCommand.NotifyCanExecuteChanged();
        CopyToRightCommand.NotifyCanExecuteChanged(); CopyToLeftCommand.NotifyCanExecuteChanged();
    }

    /// <inheritdoc />
    protected override void OnSelectionChanged()
    {
        CopyToRightCommand.NotifyCanExecuteChanged(); CopyToLeftCommand.NotifyCanExecuteChanged();
        // A click on a place on the other side completes a waiting Copy or Cut; on the same side only Paste does, so browsing moves nothing.
        if (!HoldPlacing && _carry is { } carry && (carry.FromLeft ? RightSelected : LeftSelected) is { } place) Paste(!carry.FromLeft, place);
    }

    /// <inheritdoc />
    protected override void OnRebuilt() => ShowCut();

    /// <summary>Gets or sets whether a selection change must not complete a waiting Copy or Cut (set while a right-click selects its row).</summary>
    public bool HoldPlacing { get; set; }

    /// <summary>Gets or sets the side last clicked, which the keyboard acts on when both or neither side has picked rows.</summary>
    public bool ActiveLeft { get; set; } = true;

    /// <summary>Gets the side Del, Ctrl+C and Ctrl+X act on.</summary>
    public bool KeyLeft => MarkedLeft.Count > 0 != MarkedRight.Count > 0 ? MarkedLeft.Count > 0 : ActiveLeft;

    /// <summary>Gets whether a copy or cut waits for its place.</summary>
    public bool IsCarrying => _carry is not null;

    /// <summary>Gets the instruction shown while the place is awaited.</summary>
    public string CarryText => _carry is not { } c ? ""
        : (c.Move ? "Moving " : "Copying ") + c.Nodes.Count + (c.Nodes.Count == 1 ? " item" : " items") + ": "
          + (c.Move ? "right-click a folder on either side and choose Paste (Ctrl+V), or click one on the " + Side(!c.FromLeft) + " side."
              : "click a folder, an empty row or a bookmark on the " + Side(!c.FromLeft) + " side to put them in that folder.");

    private bool CanEdit => CanChange;

    /// <summary>
    /// Whether rows of one side can be copied or cut (a move needs that side to be writable). The rows are the picked ones; <paramref name="pointed"/>
    /// (the row right-clicked or dragged) is acted on alone when it is not picked, without picking it.
    /// </summary>
    public bool CanBegin(bool fromLeft, bool move, CompareTreeItem? pointed = null) => WhyNot(fromLeft, move, pointed) is null;

    /// <summary>Why rows of one side cannot be copied or moved now, or null when they can.</summary>
    public string? WhyNot(bool fromLeft, bool move, CompareTreeItem? pointed = null) =>
        !CanChange ? "Nothing can be changed while the write is open."
        : Carried(fromLeft, pointed).Count == 0 ? "Nothing is picked on the " + Side(fromLeft) + " side."
        : move && !Writable(Node(fromLeft)) ? "A move needs the source side to be writable (an installed Brave profile, a backup or an export folder); use Copy instead."
        : null;

    /// <summary>Starts a copy or cut (replacing a waiting one); Paste, or a click on the other side, completes it.</summary>
    public void Begin(bool fromLeft, bool move, CompareTreeItem? pointed = null)
    {
        if (WhyNot(fromLeft, move, pointed) is { } why) { Message = Status = why; return; }
        var nodes = Carried(fromLeft, pointed).Select(i => i.Node!).ToList();
        _carry = null;
        if (fromLeft) RightSelected = null; else LeftSelected = null;
        _carry = (fromLeft, move, nodes);
        Message = string.Empty; Status = CarryText; CarryChanged();
    }

    // The rows an action means (the pointed row, else the picked rows, else the highlighted one) that can be carried: folders and bookmarks, not inside
    // another such folder.
    private List<CompareTreeItem> Carried(bool fromLeft, CompareTreeItem? pointed = null)
    {
        var marked = fromLeft ? MarkedLeft : MarkedRight;
        var selected = fromLeft ? LeftSelected : RightSelected;
        IReadOnlyList<CompareTreeItem> meant = pointed is { IsMarked: false } ? [pointed] : marked.Count > 0 ? marked : selected is not null ? [selected] : [];
        var picked = meant.Where(i => i.Node is { Kind: CompareNodeKind.Folder or CompareNodeKind.Bookmark }).ToList();
        return picked.Where(i => !picked.Any(o => !ReferenceEquals(o, i) && Contains(o.Node!, i.Node!))).ToList(); // by what the trees hold, not by where rows are shown
    }

    // The folder a click on <place> means: the folder itself, the folder holding a bookmark, or the folder an empty row belongs to.
    private CompareNode? PlaceFolder(CompareTreeItem place) =>
        place.IsSpacer ? place.Parent?.Node : place.Node is { Kind: CompareNodeKind.Folder } f ? f : ParentOf(Tree(IsOnLeft(place)), place.Node!) ?? place.Parent?.Node;

    // The folder that holds <target> (a row aligned across levels is shown under another folder than the one it is in).
    private static CompareNode? ParentOf(CompareNode node, CompareNode target) =>
        node.Children.Any(c => ReferenceEquals(c, target)) ? node : node.Children.Select(c => ParentOf(c, target)).FirstOrDefault(p => p is not null);

    private bool IsOnLeft(CompareTreeItem item)
    {
        while (item.Parent is { } parent) item = parent;
        return LeftRoots.Contains(item);
    }

    // Why the carried nodes cannot go into <folder> of side toLeft, or null.
    private string? Refusal(bool fromLeft, bool move, List<CompareNode> nodes, bool toLeft, CompareNode folder) =>
        fromLeft == toLeft && !move ? "A copy goes to the other side; use Cut to move within the same side."
        : fromLeft == toLeft && nodes.Any(n => Contains(n, folder)) ? "A folder cannot be moved into itself."
        : null;

    private static bool Contains(CompareNode node, CompareNode other) => ReferenceEquals(node, other) || node.Children.Any(c => Contains(c, other));

    /// <summary>Whether the waiting Copy or Cut can be pasted at <paramref name="place"/>.</summary>
    public bool CanPaste(CompareTreeItem place) =>
        CanEdit && _carry is { } c && PlaceFolder(place) is { } folder && Refusal(c.FromLeft, c.Move, c.Nodes, IsOnLeft(place), folder) is null;

    /// <summary>Puts the carried items into the folder the row <paramref name="place"/> of side <paramref name="toLeft"/> stands for; a refusal is shown.</summary>
    public void Paste(bool toLeft, CompareTreeItem place)
    {
        if (!CanEdit || _carry is not { } c || PlaceFolder(place) is not { } folder) return;
        if (Refusal(c.FromLeft, c.Move, c.Nodes, toLeft, folder) is { } why) { Message = Status = why; return; }
        Transfer(c.FromLeft, toLeft, c.Move, c.Nodes, folder);
    }

    /// <summary>Whether everything dragged is in the folder under the pointer already (shown with a ditto mark).</summary>
    public bool AlreadyAt(bool fromLeft, CompareTreeItem place, CompareTreeItem? pointed = null)
    {
        if (PlaceFolder(place) is not { } folder) return false;
        var nodes = Carried(fromLeft, pointed);
        return nodes.Count > 0 && nodes.All(i => IsThere(folder, Tree(fromLeft), i.Node!));
    }

    // Nothing would change by putting <node> into <folder>: it is in it, or a bookmark with that address (a folder of that name holding all of its content) is.
    private static bool IsThere(CompareNode folder, CompareNode sourceTree, CompareNode node)
    {
        if (sourceTree.Children.Any(c => ReferenceEquals(c, node))) return node.Children.All(c => IsThere(folder, sourceTree, c));
        if (folder.Children.Any(c => ReferenceEquals(c, node))) return true;
        return folder.Children.Any(c => c.Kind == node.Kind && c.Key == node.Key && node.Children.All(n => IsThere(c, sourceTree, n)));
    }

    /// <summary>
    /// What releasing a drag over <paramref name="place"/> would do: <c>Why</c> says why it is refused; otherwise <c>Into</c> names the folder the rows
    /// would go into (both null when there is no folder there).
    /// </summary>
    public (string? Why, string? Into) DropTarget(bool fromLeft, CompareTreeItem place, CompareTreeItem? pointed = null)
    {
        if (PlaceFolder(place) is not { } folder) return (null, null);
        var why = Refusal(fromLeft, true, Carried(fromLeft, pointed).Select(i => i.Node!).ToList(), IsOnLeft(place), folder);
        return why is null ? (null, folder.Name) : (why, null);
    }

    /// <summary>Drag and drop: copies or moves rows of one side into the folder the row <paramref name="place"/> (on either side) stands for.</summary>
    public void Drop(bool fromLeft, bool move, CompareTreeItem place, CompareTreeItem? pointed = null)
    {
        if (WhyNot(fromLeft, move, pointed) is { } why) { Message = Status = why; return; }
        if (PlaceFolder(place) is not { } folder) return;
        var (toLeft, nodes) = (IsOnLeft(place), Carried(fromLeft, pointed).Select(i => i.Node!).ToList());
        if (Refusal(fromLeft, move, nodes, toLeft, folder) is { } refusal) { Message = Status = refusal; return; }
        Transfer(fromLeft, toLeft, move, nodes, folder);
    }

    // The item of the other side that the blank placeholder <paramref name="ghost"/> faces, when it can be moved (or copied) to where the placeholder is.
    private CompareNode? Facing(bool toLeft, CompareTreeItem ghost, bool move) =>
        CanEdit && ghost is { IsSpacer: true, Partner.Node: { Kind: CompareNodeKind.Folder or CompareNodeKind.Bookmark } source } && (!move || Writable(Node(!toLeft)))
        && PlaceFolder(ghost) is { } folder && Refusal(!toLeft, move, [source], toLeft, folder) is null ? source : null;

    /// <summary>Whether the blank row <paramref name="ghost"/> of side <paramref name="toLeft"/> can take (move or copy) what the other side has opposite it.</summary>
    public bool CanTakeFacing(bool toLeft, CompareTreeItem ghost, bool move) => Facing(toLeft, ghost, move) is not null;

    /// <summary>Moves or copies the folder or bookmark (with everything in it) that faces the blank row <paramref name="ghost"/> of the other side to the place of that row.</summary>
    public void TakeFacing(bool toLeft, CompareTreeItem ghost, bool move)
    {
        if (Facing(toLeft, ghost, move) is not { } source || PlaceFolder(ghost) is not { } folder) return;
        _carry = null; CarryChanged();
        Transfer(!toLeft, toLeft, move, [source], folder);
    }

    /// <summary>Takes rows of one side out of its tree; they are removed from that side's file on Apply. A main folder is kept and emptied.</summary>
    public void Delete(bool fromLeft, CompareTreeItem? pointed = null)
    {
        if (!CanDelete(fromLeft, pointed)) { Message = Status = WhyNot(fromLeft, true, pointed) ?? ""; return; }
        var nodes = Carried(fromLeft, pointed).Select(i => i.Node!).ToList();
        var tree = Tree(fromLeft);
        var removals = nodes.SelectMany(n => RemovalsOf(tree, n)).ToArray();
        if (removals.Length == 0) return; // empty main folders: there is nothing to remove
        Record();
        _carry = null; CarryChanged();
        _pending.Add(On(fromLeft, [new BookmarkStep.Remove(removals)]));
        var before = (_leftTree, _rightTree);
        SetTree(fromLeft, Without(tree, nodes));
        KeepPairings(before.Item1, before.Item2);
        Rebuild(statusKept: true);
        Status = "Removed " + Named(nodes) + " (pending until Apply).";
        Message = string.Empty;
        Changed();
    }

    /// <summary>Whether rows of one side can be removed (that side must be writable).</summary>
    public bool CanDelete(bool fromLeft, CompareTreeItem? pointed = null) => WhyNot(fromLeft, true, pointed) is null;

    /// <summary>Gives up the copy or cut that waits for a place.</summary>
    [RelayCommand]
    private void CancelCarry() { _carry = null; Status = "Cancelled."; Message = string.Empty; CarryChanged(); }

    /// <summary>Puts the carried items under a new folder in Other bookmarks of the other side, named after where they come from.</summary>
    [RelayCommand]
    private void PutInNewFolder()
    {
        if (!CanEdit || _carry is not { } c) return;
        Transfer(c.FromLeft, !c.FromLeft, c.Move, c.Nodes, null);
    }

    private void CarryChanged() { OnPropertyChanged(nameof(IsCarrying)); OnPropertyChanged(nameof(CarryText)); ShowCut(); }

    // Cut rows (and everything in them) are greyed out until they are pasted or the cut is given up.
    private void ShowCut()
    {
        var cut = _carry is { Move: true } c ? c.Nodes : [];
        void Walk(IEnumerable<CompareTreeItem> rows, bool inside)
        {
            foreach (var row in rows)
            {
                row.IsCut = inside || row.Node is { } node && cut.Any(n => ReferenceEquals(n, node));
                Walk(row.Children, row.IsCut);
            }
        }
        Walk(LeftRoots, false); Walk(RightRoots, false);
    }

    /// <inheritdoc />
    protected override string Summarize(IReadOnlyList<PairedNode> pairs)
    {
        var marks = pairs.SelectMany(FlattenPairs).Where(n => (n.Left ?? n.Right)!.Kind == CompareNodeKind.Bookmark).ToList();
        int Count(CompareStatus s) => marks.Count(n => n.Status == s);
        return $"{marks.Count} bookmarks: {Count(CompareStatus.Same)} the same, {Count(CompareStatus.Differs)} with another title, {Count(CompareStatus.OnlyLeft)} only left, {Count(CompareStatus.OnlyRight)} only right.";
    }

    private static bool Writable(CompareNode node) => Live(node) || node.WriteBack is not null;
    private static bool Live(CompareNode node) => node is { App: not null, Profile: not null, LivePath: not null };

    // The name of the file a backup or export write goes into, for the messages.
    private static string FileOf(CompareNode node) => node.WriteBack switch
    {
        ArchiveTarget archive => System.IO.Path.GetFileName(archive.Path),
        ExportTarget export => System.IO.Path.Combine(System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(export.Folder)), ExportFolderSource.BookmarksFile),
        _ => ""
    };

    /// <summary>The source node and the destination folder for a copy from one side to the other, or null when the selection does not allow it.</summary>
    private (CompareNode Source, CompareNode Folder)? Selection(bool toRight)
    {
        var (from, to) = toRight ? (LeftSelected, RightSelected) : (RightSelected, LeftSelected);
        if (from?.Node is not { Kind: CompareNodeKind.Folder or CompareNodeKind.Bookmark } source || from.Parent is null || to is null) return null; // a main folder cannot be copied
        var folder = to.IsSpacer ? to.Parent?.Node : to.Node is { Kind: CompareNodeKind.Folder } f ? f : null;
        if (folder is null) return null;
        return (source, folder);
    }

    private bool CanCopy(bool toRight) => CanEdit && Selection(toRight) is not null;

    /// <summary>Copies the folder or bookmark selected on the left into the folder (or empty row's folder) selected on the right; pending until Apply.</summary>
    [RelayCommand(CanExecute = nameof(CanCopyToRight))]
    private void CopyToRight() => Copy(true);

    /// <summary>Copies the folder or bookmark selected on the right into the folder (or empty row's folder) selected on the left; pending until Apply.</summary>
    [RelayCommand(CanExecute = nameof(CanCopyToLeft))]
    private void CopyToLeft() => Copy(false);

    private bool CanCopyToRight() => CanCopy(true);
    private bool CanCopyToLeft() => CanCopy(false);

    private void Copy(bool toRight)
    {
        if (Selection(toRight) is not { } selection) return;
        Transfer(toRight, !toRight, false, [selection.Source], selection.Folder);
    }

    // Adds the nodes (with everything inside) to <folder> of side toLeft, or to a new folder in Other bookmarks there when <folder> is null. A move takes the
    // originals out of their tree. What is there already changes nothing and gets a ditto mark.
    private void Transfer(bool fromLeft, bool toLeft, bool move, List<CompareNode> nodes, CompareNode? folder)
    {
        var (sourceTree, targetTree) = (Tree(fromLeft), Tree(toLeft));
        // A main folder put into the same main folder of the other side means its content (also what picking everything in it amounts to).
        if (folder is not null && fromLeft != toLeft)
            nodes = nodes.SelectMany(n => sourceTree.Children.Any(c => ReferenceEquals(c, n)) && targetTree.Children.Any(c => ReferenceEquals(c, folder) && c.Key == n.Key)
                ? n.Children : [n]).ToList();
        var there = folder is null ? [] : nodes.Where(n => IsThere(folder, sourceTree, n)).ToList();
        var ditto = there.Count == 0 ? "" : " 〃 " + Named(there) + (there.Count == 1 ? " is" : " are") + " in " + folder!.Name + " already.";
        nodes = nodes.Except(there, ReferenceEqualityComparer.Instance).Cast<CompareNode>().ToList();
        if (nodes.Count == 0)
        {
            ShowDitto(toLeft, folder!, there);
            Message = Status = ditto.TrimStart() + " Nothing changed.";
            return; // a waiting Copy or Cut stays, to be pasted elsewhere
        }

        (string Root, string[] Folders) where;
        string? created = null;
        if (folder is null)
        {
            var main = targetTree.Children.FirstOrDefault(c => c.Key == "other") ?? targetTree.Children[0];
            created = NewFolderName(fromLeft ? LeftTitle : RightTitle, nodes);
            folder = main; where = (main.Key, [created]);
        }
        else if (Locate(targetTree, folder) is { } found) where = found;
        else return;

        _carry = null; CarryChanged();
        Record();
        Message = string.Empty;
        bool IsMain(CompareNode n) => sourceTree.Children.Any(c => ReferenceEquals(c, n));
        // Folders that were closed where they came from arrive closed.
        var home = "/" + where.Root + string.Concat(where.Folders.Select(f => "/" + f));
        var closed = nodes.SelectMany(n => (fromLeft ? LeftItemOf(n) : RightItemOf(n)) is { } row
            ? Rows(row).Where(r => r.Node is { Kind: CompareNodeKind.Folder } && !r.IsExpanded && r.Children.Count > 0)
                .Select(r => home + "/" + (IsMain(n) ? n.Name : n.Key) + r.Path[row.Path.Length..]) : []).ToList();
        var arriving = nodes.Select(n => IsMain(n) ? n with { Key = n.Name } : n).ToList(); // a main folder lands as an ordinary folder of that name

        var (oldLeft, oldRight) = (_leftTree, _rightTree);
        if (fromLeft == toLeft)
        {
            var steps = nodes.Select(n => (BookmarkStep)new BookmarkStep.Move(RemovalsOf(sourceTree, n).ToArray(), where.Root,
                IsMain(n) ? [.. where.Folders, n.Name] : where.Folders)).ToArray();
            _pending.Add(On(toLeft, steps));
            var tree = Without(sourceTree, nodes);
            var moved = arriving.Select(n => n with { Summary = Marked(n.Summary, "moved") }).ToList();
            SetTree(toLeft, Replace(tree, At(tree, where), f => moved.Aggregate(f, (into, item) => Add(into, item, sameTitle: true))));
        }
        else
        {
            var entries = arriving.SelectMany(n => Entries(n, n.Kind == CompareNodeKind.Folder ? [n.Name] : []))
                .Select(e => e with { Root = where.Root, Folders = [.. where.Folders, .. e.Folders] }).ToArray();
            BookmarkStep[] add = [new BookmarkStep.Add(entries)];
            BookmarkStep[] remove = move ? [new BookmarkStep.Remove(nodes.SelectMany(n => RemovalsOf(sourceTree, n)).ToArray())] : [];
            _pending.Add((toLeft ? add : remove, toLeft ? remove : add, move ? fromLeft : null));

            var clones = arriving.Select(Clone).ToList();
            SetTree(toLeft, Replace(targetTree, folder, f =>
            {
                var parent = created is null ? f : f with { Children = [.. f.Children.Where(c => !(c.Kind == CompareNodeKind.Folder && c.Key == created)), new CompareNode(CompareNodeKind.Folder, created, created, "to be added", null, null, [])] };
                var holder = created is null ? parent : parent.Children.First(c => c.Kind == CompareNodeKind.Folder && c.Key == created);
                var filled = clones.Aggregate(holder, (into, item) => Add(into, item));
                return created is null ? filled : parent with { Children = parent.Children.Select(c => ReferenceEquals(c, holder) ? filled : c).ToList() };
            }));
            if (move) SetTree(fromLeft, Without(sourceTree, nodes));
        }
        CollapsePaths(closed);
        KeepPairings(oldLeft, oldRight);
        Rebuild(statusKept: true);
        Status = (move ? "Moved " : "Copied ") + Named(nodes) + " into " + (created ?? folder.Name) + " (pending until Apply)." + ditto;
        Changed();
    }

    private static IEnumerable<CompareTreeItem> Rows(CompareTreeItem row) => row.Children.SelectMany(Rows).Prepend(row);

    private static string Named(List<CompareNode> nodes) => nodes.Count == 1 ? nodes[0].Name : nodes.Count + " items";

    // The trees are immutable: a change makes new nodes for everything above it, so the manual pairings (which hold nodes) are carried over to the node at the
    // same place in the new trees. A pairing whose node was moved or removed is dropped.
    private void KeepPairings(CompareNode oldLeft, CompareNode oldRight) =>
        SetPairings(Pairings().Select(p => (L: Equivalent(oldLeft, _leftTree, p.Left), R: Equivalent(oldRight, _rightTree, p.Right)))
            .Where(p => p.L is not null && p.R is not null).Select(p => (p.L!, p.R!)));

    private static CompareNode? Equivalent(CompareNode from, CompareNode to, CompareNode node)
    {
        if (ReferenceEquals(from, node)) return to;
        if (ReferenceEquals(from, to)) return node; // nothing below here changed
        var below = from.Children.FirstOrDefault(c => Contains(c, node));
        var same = below is null ? null : to.Children.FirstOrDefault(c => c.Kind == below.Kind && c.Key == below.Key);
        return same is null ? null : Equivalent(below!, same, node);
    }

    private void SetTree(bool left, CompareNode tree) { if (left) _leftTree = Recount(tree); else _rightTree = Recount(tree); }

    // Makes every folder's "N items" match what is in it now, keeping what follows the count ("to be added", "moved").
    private static CompareNode Recount(CompareNode node)
    {
        if (node.Kind != CompareNodeKind.Folder) return node;
        var children = node.Children.Select(Recount).ToList();
        var note = node.Summary.IndexOf(" · ", StringComparison.Ordinal) is >= 0 and var at ? node.Summary[at..]
            : node.Summary is "to be added" or "moved" ? " · " + node.Summary : "";
        var summary = BookmarkTree.CountText(children.Count) + note;
        return summary == node.Summary && children.Zip(node.Children).All(p => ReferenceEquals(p.First, p.Second)) ? node : node with { Summary = summary, Children = children };
    }

    // Puts a ditto mark on the rows of <folder> that stand for what was dropped there again, opening the folder so they are on screen.
    private void ShowDitto(bool left, CompareNode folder, List<CompareNode> nodes)
    {
        foreach (var row in LeftRoots.Concat(RightRoots).SelectMany(Rows)) row.IsDitto = false;
        if ((left ? LeftItemOf(folder) : RightItemOf(folder)) is not { } item) return;
        item.IsExpanded = true;
        foreach (var row in item.Children.Where(r => r.Node is { Kind: CompareNodeKind.Folder } n && nodes.Any(o => o.Kind == n.Kind && o.Key == n.Key))) row.IsDitto = true;
    }

    private static string NewFolderName(string title, List<CompareNode> nodes)
    {
        var from = title.EndsWith(" › Bookmarks", StringComparison.Ordinal) ? title[..^" › Bookmarks".Length] : title;
        var folders = nodes.Count(n => n.Kind == CompareNodeKind.Folder); var links = nodes.Count - folders;
        return from.Replace(" › ", " · ") + " · " + folders + (folders == 1 ? " folder" : " folders") + " · " + links + (links == 1 ? " link" : " links");
    }

    // What a move or removal takes out of the file, at the place it has in the tree now: the bookmark or folder itself; for a main folder (which cannot be
    // deleted) everything inside it.
    private static IEnumerable<BookmarkRemoval> RemovalsOf(CompareNode tree, CompareNode node)
    {
        if (tree.Children.Any(c => ReferenceEquals(c, node))) return node.Children.SelectMany(c => RemovalsOf(tree, c));
        if (PathTo(tree, node) is not { } at) return [];
        return node.Kind == CompareNodeKind.Bookmark ? [new BookmarkRemoval(at.Root, at.Folders, node.Entry!.Title, node.Entry.Url)] : [new BookmarkRemoval(at.Root, at.Folders, node.Name, null)];
    }

    /// <summary>Discards every pending change and the undo and redo history; the trees show the files as they are.</summary>
    [RelayCommand(CanExecute = nameof(HasChanges))]
    private void ClearPending()
    {
        _pending.Clear(); ForgetHistory(); _carry = null; CarryChanged();
        (_leftTree, _rightTree) = Fresh();
        Rebuild();
        Message = string.Empty;
        Changed();
    }

    private bool HasChanges() => CanEdit && (_pending.Count > 0 || _undo.Count > 0 || _redo.Count > 0);

    /// <summary>Takes back the last change (Ctrl+Z).</summary>
    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => Step(_undo, _redo, "Undone.");

    /// <summary>Makes the last undone change again (Ctrl+Y).</summary>
    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() => Step(_redo, _undo, "Redone.");

    private bool CanUndo() => CanEdit && _undo.Count > 0;
    private bool CanRedo() => CanEdit && _redo.Count > 0;

    // The trees, the pending changes and the manual pairings at one moment (nodes are immutable records).
    private sealed record State(CompareNode Left, CompareNode Right, Change[] Pending, (CompareNode Left, CompareNode Right)[] Pairs);

    private State Snapshot() => new(_leftTree, _rightTree, _pending.ToArray(), Pairings());

    // Called before every change; a new change ends what could be redone.
    private void Record() { _undo.Push(Snapshot()); _redoBefore = [.. _redo.Reverse()]; _redo.Clear(); _settle = true; }

    protected override void AlignmentChanging() => Record();
    protected override void AlignmentChanged() => Changed();
    protected override void AlignmentFailed() { _undo.Pop(); Reinstate(_redoBefore); _settle = false; }

    private void Reinstate(IEnumerable<State> bottomFirst) { _redo.Clear(); foreach (var s in bottomFirst) _redo.Push(s); }

    // A change that leaves the trees as an Undo or a Redo would is that Undo or Redo: nothing is added to the history, and the pending list is the older one.
    private void Settle()
    {
        _settle = false;
        var now = Snapshot();
        if (_undo.Count >= 2 && _undo.ElementAt(1) is var older && Same(now, older))
        {
            var recorded = _undo.Pop(); _undo.Pop();
            Reinstate([.. _redoBefore, recorded]);
            Restore(older); Status = "Same as Undo: removed from the history.";
        }
        else if (_redoBefore.Length > 0 && Same(now, _redoBefore[^1]))
        {
            Reinstate(_redoBefore[..^1]);
            Restore(_redoBefore[^1]); Status = "Same as Redo: removed from the history.";
        }
    }

    private static bool Same(State a, State b) =>
        a.Pairs.Length == b.Pairs.Length && a.Pairs.Zip(b.Pairs).All(p => ReferenceEquals(p.First.Left, p.Second.Left) && ReferenceEquals(p.First.Right, p.Second.Right))
        && Same(a.Left, b.Left) && Same(a.Right, b.Right);

    // The same folders and bookmarks, whatever their order and notes ("moved", "to be added").
    private static bool Same(CompareNode a, CompareNode b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Kind != b.Kind || a.Key != b.Key || a.Name != b.Name || a.Children.Count != b.Children.Count) return false;
        var order = (CompareNode n) => (n.Kind, n.Key, n.Name);
        return a.Children.OrderBy(order).Zip(b.Children.OrderBy(order)).All(p => Same(p.First, p.Second));
    }

    private void Restore(State state)
    {
        (_leftTree, _rightTree) = (state.Left, state.Right);
        _pending.Clear(); _pending.AddRange(state.Pending);
        SetPairings(state.Pairs);
        _carry = null; CarryChanged();
        Rebuild(statusKept: true);
    }

    // Also used once a copy was written: it is on disk, so undoing it here would only hide that.
    private void ForgetHistory() { _undo.Clear(); _redo.Clear(); }

    private void Step(Stack<State> from, Stack<State> to, string done)
    {
        if (!CanEdit || !from.TryPop(out var step)) return;
        to.Push(Snapshot());
        Restore(step);
        Status = done; Message = string.Empty;
        Changed();
    }

    // The main folder and folder names leading to <target>'s parent; null for a main folder or a node that is not in the tree.
    private static (string Root, string[] Folders)? PathTo(CompareNode tree, CompareNode target)
    {
        foreach (var main in tree.Children)
            if (Within(main, []) is { } folders) return (main.Key, folders);
        return null;

        string[]? Within(CompareNode node, string[] path)
        {
            foreach (var child in node.Children)
            {
                if (ReferenceEquals(child, target)) return path;
                if (child.Kind == CompareNodeKind.Folder && Within(child, [.. path, child.Name]) is { } found) return found;
            }
            return null;
        }
    }

    // The root key and folder names leading to the folder <target> itself.
    private static (string Root, string[] Folders)? Locate(CompareNode tree, CompareNode target) =>
        tree.Children.FirstOrDefault(c => ReferenceEquals(c, target)) is { } main ? (main.Key, [])
        : PathTo(tree, target) is { } at ? (at.Root, [.. at.Folders, target.Name]) : null;

    private static CompareNode At(CompareNode tree, (string Root, string[] Folders) where) =>
        where.Folders.Aggregate(tree.Children.First(c => c.Key == where.Root), (node, name) => node.Children.First(c => c.Kind == CompareNodeKind.Folder && c.Name == name));

    // The entries that recreate <node>; a folder with nothing in it becomes an entry without an address.
    private static IEnumerable<BookmarkEntry> Entries(CompareNode node, string[] relative)
    {
        if (node.Kind == CompareNodeKind.Bookmark) return [node.Entry! with { Folders = relative }];
        return node.Children.Count == 0 ? [new BookmarkEntry("", relative, "", "")]
            : node.Children.SelectMany(c => Entries(c, c.Kind == CompareNodeKind.Folder ? [.. relative, c.Name] : relative));
    }

    private static CompareNode Clone(CompareNode node) =>
        node with { Children = node.Children.Select(Clone).ToList(), Summary = Marked(node.Summary, "to be added") };

    // The summary with <marker> at its end instead of any marker it has (a row moved again keeps one note, not a pile).
    private static string Marked(string summary, string marker)
    {
        foreach (var old in new[] { "to be added", "moved" })
            summary = summary == old ? "" : summary.EndsWith(" · " + old, StringComparison.Ordinal) ? summary[..^(old.Length + 3)] : summary;
        return summary.Length == 0 ? marker : summary + " · " + marker;
    }

    // Rebuilds the tree with <target> replaced by <change>(target); untouched subtrees keep their identity.
    private static CompareNode Replace(CompareNode node, CompareNode target, Func<CompareNode, CompareNode> change)
    {
        if (ReferenceEquals(node, target)) return change(node);
        var children = node.Children.Select(c => Replace(c, target, change)).ToList();
        return children.Zip(node.Children).All(p => ReferenceEquals(p.First, p.Second)) ? node : node with { Children = children };
    }

    // The tree without the moved or removed nodes; a main folder stays and is emptied.
    private static CompareNode Without(CompareNode tree, List<CompareNode> gone)
    {
        CompareNode Walk(CompareNode node, bool main)
        {
            if (main && gone.Any(g => ReferenceEquals(g, node))) return node with { Children = [] };
            var children = node.Children.Where(c => !gone.Any(g => ReferenceEquals(g, c))).Select(c => Walk(c, false)).ToList();
            return children.Count == node.Children.Count && children.Zip(node.Children).All(p => ReferenceEquals(p.First, p.Second)) ? node : node with { Children = children };
        }
        return tree with { Children = tree.Children.Select(c => Walk(c, true)).ToList() };
    }

    // Adds <item> under <folder>: a folder of the same name is merged into, a bookmark with the same address (and title, for a move within a side) is not added twice.
    private static CompareNode Add(CompareNode folder, CompareNode item, bool sameTitle = false)
    {
        if (item.Kind == CompareNodeKind.Bookmark)
            return folder.Children.Any(c => c.Kind == CompareNodeKind.Bookmark && c.Key == item.Key && (!sameTitle || c.Digest == item.Digest)) ? folder : folder with { Children = [.. folder.Children, item] };
        var existing = folder.Children.FirstOrDefault(c => c.Kind == CompareNodeKind.Folder && c.Key == item.Key);
        if (existing is null) return folder with { Children = [.. folder.Children, item] };
        var merged = item.Children.Aggregate(existing, (into, child) => Add(into, child, sameTitle));
        return folder with { Children = folder.Children.Select(c => ReferenceEquals(c, existing) ? merged : c).ToList() };
    }

    private bool CanApply() => CanChange && (Has(true) || Has(false)) && CanWriteAll() && !(Has(true) && Has(false) && Order().Blocked);

    /// <summary>
    /// Writes every pending change in one step: each open Brave that receives or gives up bookmarks is closed first (all together, after asking), then the
    /// sides are written one after the other (the side that gives up items last), then the closed Braves are opened again. An installed profile gets a
    /// safety backup before its write; a backup or an export folder is written as a new file and the old one is kept as <c>.previous</c>. No safety backup is
    /// made of a side that is not written.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        _carry = null; CarryChanged(); Message = string.Empty;
        var sides = Sides(); _writes.Clear(); _sidesWritten.Clear();
        var live = sides.Where(l => Live(Node(l))).Select(l => new BraveBackup.Platform.Processes.BrowserInstallation(Node(l).App!.UserDataDirectory, Node(l).App!.ProgramPath)).ToList();
        if (!await EnsureBrowsersClosedAsync(live)) { ReopenBrowsers(); return; }
        var fileText = new List<string>();
        foreach (var left in sides)
        {
            _writingLeft = left;
            if (!await WriteSideAsync(left, fileText)) { ReopenBrowsers(); if (_sidesWritten.Count > 0) ShowDisk(); return; }
        }
        ReopenBrowsers(); // Brave starts again with the written bookmarks
        if (fileText.Count > 0) { _writes.Clear(); ShowDisk(); FinishWriteBack(string.Join(" ", fileText)); return; }
        ShowDisk();
        Status = Message = "Applied. Each changed profile has its own safety backup; use Undo last apply to put the previous bookmarks back.";
        OnPropertyChanged(nameof(CanUndoWrite)); UndoWriteCommand.NotifyCanExecuteChanged();
    }

    // Writes one side; false when it was not written (the message says why).
    private async Task<bool> WriteSideAsync(bool left, List<string> fileText)
    {
        var target = Node(left);
        var plan = BookmarksCopyPlan.ForTarget(target);
        var steps = _pending.SelectMany(p => Steps(p, left)).ToList();
        var removing = steps.All(s => s is BookmarkStep.Remove);
        IsBusy = true; byte[] merged;
        try { merged = await Task.Run(() => plan.Apply(steps, DateTimeOffset.Now)); }
        catch (InvalidOperationException) { Message = "The target's bookmarks changed since the comparison. Close this window and compare again; nothing" + (_writes.Count == 0 ? "" : " more") + " was written."; return false; }
        catch (InvalidDataException error) when (error.Message == "nothing") { Message = removing ? "The items to remove are no longer there; nothing to write." : "Everything pending is already in the target; nothing to write."; return false; }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException or UnauthorizedAccessException) { Message = "The target's Bookmarks file could not be read."; return false; }
        finally { IsBusy = false; }

        if (!Live(target)) // a backup or an export folder: no Brave files are touched, the old file is kept as .previous
        {
            if (target.WriteBack is ArchiveTarget { Encrypted: true } && TargetPassword.Length == 0) { Message = "Enter the backup's password to write into it."; return false; }
            if (!await WriteBackAsync(password => plan.WriteBack(merged, password))) return false;
            fileText.Add("Written into " + FileOf(target) + ". The previous version is kept next to it as " + (target.WriteBack is ArchiveTarget ? FileOf(target) : ExportFolderSource.BookmarksFile) + ".previous.");
            return true;
        }

        var original = plan.Original(); _sidesWritten.Add(left);
        if (!await RunLiveAsync(plan, merged, removing ? "Removing from" : "Copying into",
            removing ? $"{target.Profile!.ProfileName} (items removed)" : $"{target.Profile!.ProfileName} (from {(left ? RightTitle : LeftTitle)})")) return false;
        _writes.Add((plan, original));
        return true;
    }

    // Runs the guarded write of the target's Bookmarks file; a finished write needs no confirmation (its safety backup is kept), a failed one stays on screen.
    private async Task<bool> RunLiveAsync(BookmarksCopyPlan plan, byte[] bytes, string verb, string caption)
    {
        var target = plan.To;
        var item = new RestorePlannedItem(Guid.NewGuid(), "Sync & Merge", target.Name, target.Profile!.ProfileName, target.App!, target.Profile, [RestoreCategories.MergeBookmarks]);
        await RunAsync((_, _, _, folder, safetyPassword, token) =>
        {
            if (safetyPassword is null) BackupFileOperations.CreatePrivateDirectory(folder);
            return plan.CreateSession(bytes, folder, safetyPassword, ObserveBrowserState, token);
        }, verb, caption, item);
        if (Phase != RestorePhase.Completed) return false;
        Operation!.Done(); ResetOperation();
        return true;
    }

    /// <inheritdoc />
    public override bool CanUndoWrite => _writes.Count > 0 && CanChange;

    /// <inheritdoc />
    protected override async Task UndoWritesAsync()
    {
        foreach (var (plan, original) in Enumerable.Reverse(_writes).ToList())
            if (!await RunLiveAsync(plan, original, "Undoing the changes in", plan.To.Profile!.ProfileName)) return;
        _writes.Clear(); ShowDisk();
        Status = Message = "Undone: the profiles are back as they were. The safety backups are kept.";
    }
}
