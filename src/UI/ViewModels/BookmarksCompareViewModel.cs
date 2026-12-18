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

namespace BraveBackup.UI.ViewModels;

/// <summary>
/// The bookmarks window of Sync &amp; Merge: the working copies of two Bookmarks components as two aligned trees (main folders, folders, bookmarks;
/// folders first, then bookmarks, each by name). The user selects a folder or bookmark on one side and a folder or an empty row on the other side and
/// copies it there; the copy shows in the tree at once but stays pending. Only <see cref="ApplyCommand"/> writes, and only into a live profile, through
/// the restore engine (Brave closed, automatic safety backup, exact rollback); nothing is ever removed. <see cref="AbortCommand"/> closes without writing.
/// </summary>
public sealed partial class BookmarksCompareViewModel : AlignedTreesViewModel, IDisposable
{
    private readonly CompareNode _left, _right;
    private readonly RestoreSafetyOptionsViewModel _safety;
    private CompareNode _leftTree, _rightTree;
    private readonly List<(bool ToRight, string Root, string[] Folders, BookmarkEntry[] Entries, BookmarkRemoval[] Removals)> _pending = new();
    private (bool FromLeft, bool Move, List<CompareNode> Nodes)? _carry;
    private bool _addsWritten, _passIsAdd;
    private RestoreOperation? _operation;
    private bool _disposed;

    /// <param name="left">The bookmarks component shown on the left.</param>
    /// <param name="right">The bookmarks component shown on the right.</param>
    /// <param name="leftTitle">Where the left bookmarks come from, for display.</param>
    /// <param name="rightTitle">Where the right bookmarks come from, for display.</param>
    /// <param name="safetyFolder">App-managed folder for the automatic safety backup; null uses the default.</param>
    public BookmarksCompareViewModel(CompareNode left, CompareNode right, string leftTitle, string rightTitle, string? safetyFolder = null)
    {
        _left = left; _right = right; LeftTitle = leftTitle; RightTitle = rightTitle;
        _safety = new RestoreSafetyOptionsViewModel(safetyFolder);
        (_leftTree, _rightTree) = Fresh();
        Rebuild();
        CollapseAllNow(); // starts as the main folders side by side
    }

    private (CompareNode, CompareNode) Fresh() => (BookmarkTree.Build(BookmarksCopyPlan.Read(_left), LeftTitle), BookmarkTree.Build(BookmarksCopyPlan.Read(_right), RightTitle));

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

    /// <summary>Gets the progress list of the running write.</summary>
    public ObservableCollection<string> Checklist { get; } = [];

    /// <summary>Marshals engine callbacks to the UI thread; replaceable in tests.</summary>
    public Action<Action> Post { get; set; } = action => Avalonia.Threading.Dispatcher.UIThread.Post(action);

    /// <summary>Test/host process observation for the write; null uses the actual host.</summary>
    public Func<BraveBackup.Platform.Processes.ProcessPresence>? ObserveBrowserState { get; set; }

    /// <summary>Closes the window; set by the window.</summary>
    public Action? Close { get; set; }

    [ObservableProperty] private string _message = string.Empty;
    [ObservableProperty] private RestorePhase _phase;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private bool _rollbackPromptVisible;
    [ObservableProperty] private string _report = string.Empty;
    [ObservableProperty] private bool _isBusy;

    /// <summary>Gets how many copies are pending (shown in the trees, not yet written).</summary>
    public int PendingCount => _pending.Count;

    /// <summary>Gets the text naming what is pending and where it goes.</summary>
    public string PendingText => _pending.Count == 0 ? "Nothing pending. Click folders or bookmarks (Ctrl+click for several), right-click and choose Copy or Move, then click the place on the other side."
        : (_addsWritten ? "Copies written. " : _pending.Count + (_pending.Count == 1 ? " change" : " changes") + " pending into the " + (_pending[0].ToRight ? "right" : "left") + " profile (" + (_pending[0].ToRight ? RightTitle : LeftTitle) + "). ")
          + (_pending.Any(p => p.Removals.Length > 0) ? "Moved items are removed from the " + (_pending[0].ToRight ? "left" : "right") + " profile in a second step after the copy is written." : "");

    /// <summary>Gets the reason Apply is unavailable, or empty.</summary>
    public string ApplyHint => _pending.Count == 0 ? "" : CanWrite(_pending[0].ToRight) ? "" : "That side cannot be written yet (only installed Brave profiles can).";

    public bool HasMessage => Message.Length != 0;
    public bool HasHint => ApplyHint.Length != 0;
    public bool IsOperationOpen => Phase >= RestorePhase.Preparing;
    public bool IsFinished => Phase is RestorePhase.Completed or RestorePhase.RolledBack or RestorePhase.Failed or RestorePhase.RecoveryIncomplete;
    public bool CanOfferRollback => _operation?.CanOfferRollback == true;
    public bool CanDeleteSafetyBackup => _operation?.CanDeleteSafetyBackup == true;

    /// <summary>True while closing the window would interrupt a write.</summary>
    public bool IsCloseBlocked => _operation?.IsCloseBlocked == true;

    public bool CanChange => !IsBusy && !IsOperationOpen;
    public string Title => Phase switch
    {
        RestorePhase.Preparing => "Preparing safety backup", RestorePhase.Running => "Copying", RestorePhase.Completed => "Copied", RestorePhase.RollingBack => "Rolling back",
        RestorePhase.RolledBack => "Rolled back", RestorePhase.Failed => "Copy failed", RestorePhase.RecoveryIncomplete => "Recovery incomplete", RestorePhase.Pausing => "Pausing…", RestorePhase.Paused => "Paused", _ => string.Empty
    };

    partial void OnMessageChanged(string value) => OnPropertyChanged(nameof(HasMessage));
    partial void OnIsBusyChanged(bool value) => Changed();
    partial void OnPhaseChanged(RestorePhase value)
    {
        foreach (var n in new[] { nameof(IsOperationOpen), nameof(IsFinished), nameof(Title), nameof(CanOfferRollback), nameof(CanDeleteSafetyBackup), nameof(IsCloseBlocked) }) OnPropertyChanged(n);
        Changed();
    }

    private void Changed()
    {
        foreach (var n in new[] { nameof(CanChange), nameof(PendingCount), nameof(PendingText), nameof(ApplyHint), nameof(HasHint) }) OnPropertyChanged(n);
        ApplyCommand.NotifyCanExecuteChanged(); AbortCommand.NotifyCanExecuteChanged(); ClearPendingCommand.NotifyCanExecuteChanged();
        CopyToRightCommand.NotifyCanExecuteChanged(); CopyToLeftCommand.NotifyCanExecuteChanged();
    }

    /// <inheritdoc />
    protected override void OnSelectionChanged()
    {
        CopyToRightCommand.NotifyCanExecuteChanged(); CopyToLeftCommand.NotifyCanExecuteChanged();
        if (_carry is { } carry && (carry.FromLeft ? RightSelected : LeftSelected) is { } place && PlaceFolder(place) is { } folder) Transfer(carry.FromLeft, carry.Move, carry.Nodes, folder);
    }

    /// <summary>Gets whether a copy or move was started and the place on the other side is awaited.</summary>
    public bool IsCarrying => _carry is not null;

    /// <summary>Gets the instruction shown while the place is awaited.</summary>
    public string CarryText => _carry is not { } c ? "" : (c.Move ? "Moving " : "Copying ") + c.Nodes.Count + (c.Nodes.Count == 1 ? " item" : " items") + ": click a folder, an empty row or a bookmark on the " + (c.FromLeft ? "right" : "left") + " side to put them in that folder.";

    /// <summary>Whether the picked rows of one side can be copied or moved (a move needs that side to be a live profile).</summary>
    public bool CanBegin(bool fromLeft, bool move) =>
        CanChange && _carry is null && Carried(fromLeft).Count > 0 && (_pending.Count == 0 || _pending[0].ToRight == fromLeft) && (!move || CanWrite(!fromLeft));

    /// <summary>Starts a copy or move of the picked rows of one side; the next click on a place on the other side completes it.</summary>
    public void Begin(bool fromLeft, bool move)
    {
        if (!CanBegin(fromLeft, move)) return;
        _carry = (fromLeft, move, Carried(fromLeft).Select(i => i.Node!).ToList());
        if (fromLeft) RightSelected = null; else LeftSelected = null;
        Status = CarryText; CarryChanged();
    }

    // The picked rows that can be carried (not a main folder, not a placeholder, not inside another picked folder).
    private List<CompareTreeItem> Carried(bool fromLeft)
    {
        var picked = (fromLeft ? MarkedLeft : MarkedRight).Where(i => i.Node is { Kind: CompareNodeKind.Folder or CompareNodeKind.Bookmark }).ToList();
        return picked.Where(i => !picked.Any(o => !ReferenceEquals(o, i) && IsAncestor(o, i))).ToList();
        static bool IsAncestor(CompareTreeItem a, CompareTreeItem of) { for (var p = of.Parent; p is not null; p = p.Parent) if (ReferenceEquals(p, a)) return true; return false; }
    }

    // The folder a click on <place> means: the folder itself, the folder holding a bookmark, or the folder an empty row belongs to.
    private static CompareNode? PlaceFolder(CompareTreeItem place) =>
        place.IsSpacer ? place.Parent?.Node : place.Node is { Kind: CompareNodeKind.Folder } f ? f : place.Parent?.Node;

    /// <summary>Whether the picked rows of one side can be deleted (that side must be a live profile; deletions of one side per Apply).</summary>
    public bool CanDelete(bool fromLeft) =>
        CanChange && _carry is null && Carried(fromLeft).Count > 0 && CanWrite(fromLeft) && (_pending.Count == 0 || _pending[0].ToRight == !fromLeft);

    /// <summary>Marks the picked rows of one side "to be removed"; they are deleted from that profile on Apply (like Delete in a file manager, but confirmed by Apply).</summary>
    public void Delete(bool fromLeft)
    {
        if (!CanDelete(fromLeft)) return;
        var nodes = Carried(fromLeft).Select(i => i.Node!).ToList();
        var tree = fromLeft ? _leftTree : _rightTree;
        var removals = nodes.SelectMany(n => RemovalsOf(tree, n)).ToArray();
        _pending.Add((!fromLeft, "", [], [], removals));
        foreach (var node in nodes) tree = Replace(tree, node, n => n with { Summary = n.Summary.Length == 0 ? "to be removed" : n.Summary + " · to be removed" });
        if (fromLeft) _leftTree = tree; else _rightTree = tree;
        Rebuild(statusKept: true);
        Status = "Marked " + (nodes.Count == 1 ? nodes[0].Name : nodes.Count + " items") + " for removal (pending until Apply).";
        Changed();
    }

    /// <summary>Why the picked rows of one side cannot be copied or moved now, or null when they can.</summary>
    public string? WhyNot(bool fromLeft, bool move) =>
        CanBegin(fromLeft, move) ? null
        : Carried(fromLeft).Count == 0 ? "Nothing is picked on the " + (fromLeft ? "left" : "right") + " side."
        : _pending.Count > 0 && _pending[0].ToRight != fromLeft ? "Pending changes already go into the " + (_pending[0].ToRight ? "right" : "left") + " profile; Apply or undo them before copying the other way."
        : move && !CanWrite(!fromLeft) ? "A move needs the source side to be an installed Brave profile; use Copy instead."
        : "Copy or move is not available now.";

    /// <summary>Drag and drop: copies (or moves) the picked rows of one side into the folder the row <paramref name="place"/> on the other side stands for.</summary>
    public void Drop(bool fromLeft, bool move, CompareTreeItem place)
    {
        if (!CanBegin(fromLeft, move) || PlaceFolder(place) is not { } folder) return;
        Transfer(fromLeft, move, Carried(fromLeft).Select(i => i.Node!).ToList(), folder);
    }

    /// <summary>Gives up the copy or move that waits for a place.</summary>
    [RelayCommand]
    private void CancelCarry() { _carry = null; Status = "Cancelled."; CarryChanged(); }

    /// <summary>Puts the carried items under a new folder in Other bookmarks of the other side, named after where they come from.</summary>
    [RelayCommand]
    private void PutInNewFolder() { if (_carry is { } c) Transfer(c.FromLeft, c.Move, c.Nodes, null); }

    private void CarryChanged() { OnPropertyChanged(nameof(IsCarrying)); OnPropertyChanged(nameof(CarryText)); }

    /// <inheritdoc />
    protected override string Summarize(IReadOnlyList<PairedNode> pairs)
    {
        var marks = pairs.SelectMany(FlattenPairs).Where(n => (n.Left ?? n.Right)!.Kind == CompareNodeKind.Bookmark).ToList();
        int Count(CompareStatus s) => marks.Count(n => n.Status == s);
        return $"{marks.Count} bookmarks: {Count(CompareStatus.Same)} the same, {Count(CompareStatus.Differs)} with another title, {Count(CompareStatus.OnlyLeft)} only left, {Count(CompareStatus.OnlyRight)} only right.";
    }

    private bool CanWrite(bool toRight) => (toRight ? _right : _left) is { App: not null, Profile: not null, LivePath: not null };

    /// <summary>The source node and the destination folder for a copy from one side to the other, or null when the selection does not allow it.</summary>
    private (CompareNode Source, CompareNode Folder)? Selection(bool toRight)
    {
        var (from, to) = toRight ? (LeftSelected, RightSelected) : (RightSelected, LeftSelected);
        if (from?.Node is not { Kind: CompareNodeKind.Folder or CompareNodeKind.Bookmark } source || from.Parent is null || to is null) return null; // a main folder cannot be copied
        var folder = to.IsSpacer ? to.Parent?.Node : to.Node is { Kind: CompareNodeKind.Folder } f ? f : null;
        if (folder is null) return null;
        if (_pending.Count > 0 && _pending[0].ToRight != toRight) return null; // one target profile per Apply
        return (source, folder);
    }

    private bool CanCopy(bool toRight) => CanChange && Selection(toRight) is not null;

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
        Transfer(toRight, false, [selection.Source], selection.Folder);
    }

    // Adds the nodes (with everything inside) to <folder> of the other side, or to a new folder in Other bookmarks when <folder> is null; a move also marks the originals for removal.
    private void Transfer(bool fromLeft, bool move, List<CompareNode> nodes, CompareNode? folder)
    {
        _carry = null; CarryChanged();
        var toRight = fromLeft;
        var (sourceTree, targetTree) = fromLeft ? (_leftTree, _rightTree) : (_rightTree, _leftTree);
        (string Root, string[] Folders) where; CompareNode destination;
        string? created = null;
        if (folder is null)
        {
            var main = targetTree.Children.FirstOrDefault(c => c.Key == "other") ?? targetTree.Children[0];
            created = NewFolderName(fromLeft ? LeftTitle : RightTitle, nodes);
            destination = main; where = (main.Key, [created]);
        }
        else if (Locate(targetTree, folder, []) is { } found) { destination = folder; where = found; }
        else return;

        var removals = move ? nodes.SelectMany(n => RemovalsOf(sourceTree, n)).ToArray() : [];
        var entries = nodes.SelectMany(n => Entries(n, n.Kind == CompareNodeKind.Folder ? [n.Name] : [])).Select(e => e with { Root = where.Root, Folders = [.. where.Folders, .. e.Folders] }).ToArray();
        _pending.Add((toRight, where.Root, where.Folders, entries, removals));

        var clones = nodes.Select(n => Clone(sourceTree.Children.Any(c => ReferenceEquals(c, n)) ? n with { Key = n.Name } : n)).ToList(); // a main folder lands as an ordinary folder of that name
        targetTree = Replace(targetTree, destination, f =>
        {
            var parent = created is null ? f : f with { Children = [.. f.Children.Where(c => !(c.Kind == CompareNodeKind.Folder && c.Key == created)), new CompareNode(CompareNodeKind.Folder, created, created, "to be added", null, null, [])] };
            var holder = created is null ? parent : parent.Children.First(c => c.Kind == CompareNodeKind.Folder && c.Key == created);
            var filled = clones.Aggregate(holder, Add);
            return created is null ? filled : parent with { Children = parent.Children.Select(c => ReferenceEquals(c, holder) ? filled : c).ToList() };
        });
        if (move) foreach (var node in nodes) sourceTree = Replace(sourceTree, node, n => n with { Summary = n.Summary.Length == 0 ? "to be removed" : n.Summary + " · to be removed" });
        if (fromLeft) (_leftTree, _rightTree) = (sourceTree, targetTree); else (_rightTree, _leftTree) = (sourceTree, targetTree);
        Rebuild(statusKept: true);
        Status = (move ? "Moved " : "Copied ") + (nodes.Count == 1 ? nodes[0].Name : nodes.Count + " items") + " into " + (created ?? destination.Name) + " (pending until Apply).";
        Changed();
    }

    private static string NewFolderName(string title, List<CompareNode> nodes)
    {
        var from = title.EndsWith(" › Bookmarks", StringComparison.Ordinal) ? title[..^" › Bookmarks".Length] : title;
        var folders = nodes.Count(n => n.Kind == CompareNodeKind.Folder); var links = nodes.Count - folders;
        return from.Replace(" › ", " · ") + " · " + folders + (folders == 1 ? " folder" : " folders") + " · " + links + (links == 1 ? " link" : " links");
    }

    // What a move deletes from the source: the bookmark or folder itself; for a main folder (which cannot be deleted) everything inside it.
    private static IEnumerable<BookmarkRemoval> RemovalsOf(CompareNode tree, CompareNode node)
    {
        if (tree.Children.Any(c => ReferenceEquals(c, node))) return node.Children.SelectMany(c => RemovalsOf(tree, c));
        if (node.Kind == CompareNodeKind.Bookmark) return node.Entry is { } e ? [new BookmarkRemoval(e.Root, e.Folders, e.Title, e.Url)] : [];
        return Locate(tree, node, []) is { Folders.Length: > 0 } at ? [new BookmarkRemoval(at.Root, at.Folders[..^1], node.Name, null)] : [];
    }

    /// <summary>Takes back every pending copy; the trees show the files as they are.</summary>
    [RelayCommand(CanExecute = nameof(HasPending))]
    private void ClearPending()
    {
        _pending.Clear(); _carry = null; _addsWritten = false; CarryChanged();
        (_leftTree, _rightTree) = Fresh();
        Rebuild();
        Changed();
    }

    private bool HasPending() => CanChange && _pending.Count > 0;

    // The root key and folder names leading to <target> in the tree (the hidden root's children are the main folders).
    private static (string Root, string[] Folders)? Locate(CompareNode tree, CompareNode target, string[] _)
    {
        foreach (var main in tree.Children)
        {
            if (ReferenceEquals(main, target)) return (main.Key, []);
            if (Within(main, target, []) is { } folders) return (main.Key, folders);
        }
        return null;

        static string[]? Within(CompareNode node, CompareNode target, string[] path)
        {
            foreach (var child in node.Children.Where(c => c.Kind == CompareNodeKind.Folder))
            {
                var next = (string[])[.. path, child.Name];
                if (ReferenceEquals(child, target)) return next;
                if (Within(child, target, next) is { } found) return found;
            }
            return null;
        }
    }

    private static IEnumerable<BookmarkEntry> Entries(CompareNode node, string[] relative) =>
        node.Kind == CompareNodeKind.Bookmark
            ? [node.Entry! with { Folders = relative }]
            : node.Children.SelectMany(c => Entries(c, c.Kind == CompareNodeKind.Folder ? [.. relative, c.Name] : relative));

    private static CompareNode Clone(CompareNode node) => node with { Children = node.Children.Select(Clone).ToList(), Summary = node.Summary.Length == 0 ? "to be added" : node.Summary + " · to be added" };

    // Rebuilds the tree with <target> replaced by <change>(target); the other nodes are reused.
    private static CompareNode Replace(CompareNode node, CompareNode target, Func<CompareNode, CompareNode> change) =>
        ReferenceEquals(node, target) ? change(node) : node with { Children = node.Children.Select(c => Replace(c, target, change)).ToList() };

    // Adds <item> under <folder>: a folder of the same name is merged into, a bookmark with the same address is not added twice.
    private static CompareNode Add(CompareNode folder, CompareNode item)
    {
        if (item.Kind == CompareNodeKind.Bookmark)
            return folder.Children.Any(c => c.Kind == CompareNodeKind.Bookmark && c.Key == item.Key) ? folder : folder with { Children = [.. folder.Children, item] };
        var existing = folder.Children.FirstOrDefault(c => c.Kind == CompareNodeKind.Folder && c.Key == item.Key);
        if (existing is null) return folder with { Children = [.. folder.Children, item] };
        var merged = item.Children.Aggregate(existing, Add);
        return folder with { Children = folder.Children.Select(c => ReferenceEquals(c, existing) ? merged : c).ToList() };
    }

    private bool NextIsAdd => !_addsWritten && _pending.Any(p => p.Entries.Length > 0);
    private bool CanApply() => CanChange && _pending.Count > 0 && CanWrite(NextIsAdd ? _pending[0].ToRight : !_pending[0].ToRight);

    /// <summary>Writes the pending copies into the receiving live profile: safety backup, write, verification, exact rollback available afterwards.</summary>
    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        var toRight = _pending[0].ToRight;
        _passIsAdd = NextIsAdd;
        var writeRight = _passIsAdd ? toRight : !toRight; // adds go to the receiving side; removals of a move go to the side the items came from
        var target = writeRight ? _right : _left;
        var plan = BookmarksCopyPlan.ForTarget(target);
        var entries = _pending.SelectMany(p => p.Entries).ToList();
        var removals = _pending.SelectMany(p => p.Removals).ToList();
        Message = string.Empty; IsBusy = true; byte[] merged;
        try { merged = await Task.Run(() => _passIsAdd ? plan.AddEntries(entries, DateTimeOffset.Now) : plan.RemoveEntries(removals)); }
        catch (InvalidOperationException) { Message = "The target's bookmarks changed since the comparison. Close this window and compare again; nothing was written."; return; }
        catch (InvalidDataException error) when (error.Message == "nothing") { Message = _passIsAdd ? "Everything pending is already in the target; nothing to write." : "The moved items are no longer in the source; nothing to remove."; return; }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException or UnauthorizedAccessException) { Message = "The target's Bookmarks file could not be read."; return; }
        finally { IsBusy = false; }

        _operation?.Dispose();
        _operation = new RestoreOperation((_, _, _, folder, safetyPassword, token) =>
        {
            if (safetyPassword is null) BackupFileOperations.CreatePrivateDirectory(folder);
            return plan.CreateSession(merged, folder, safetyPassword, ObserveBrowserState, token);
        }, action => Post(action), () => { }, _passIsAdd ? "Copying into" : "Removing from");
        _operation.Changed += Sync;
        var item = new RestorePlannedItem(Guid.NewGuid(), "Sync & Merge", target.Name, target.Profile!.ProfileName, target.App!, target.Profile, [RestoreCategories.MergeBookmarks]);
        await _operation.ReviewAsync(_passIsAdd ? $"{target.Profile.ProfileName} (from {(toRight ? LeftTitle : RightTitle)})" : $"{target.Profile.ProfileName} (moved items removed)", null, [item], _safety.EffectiveFolder, null);
        if (_operation.Phase == RestorePhase.Reviewing) await _operation.ConfirmAsync();
    }

    /// <summary>Discards the pending result and closes the window; nothing was written and the working copies are deleted with the main window's.</summary>
    [RelayCommand(CanExecute = nameof(CanChange))]
    private void Abort() => Close?.Invoke();

    private void Sync()
    {
        var op = _operation; if (op is null) return;
        Message = op.Message; Progress = op.Progress; RollbackPromptVisible = op.RollbackPromptVisible; Report = op.Report;
        Checklist.Clear(); foreach (var entry in op.Checklist) Checklist.Add((entry.IsDone ? "✓ " : "• ") + entry.Label);
        Phase = op.Phase; OnPropertyChanged(nameof(CanOfferRollback)); OnPropertyChanged(nameof(CanDeleteSafetyBackup)); OnPropertyChanged(nameof(IsCloseBlocked));
    }

    [RelayCommand] private void OfferRollback() => _operation?.OfferRollback();
    [RelayCommand] private void NotNow() => _operation?.DeclineRollback();
    [RelayCommand] private Task RollBackAsync() => _operation?.RollBackAsync() ?? Task.CompletedTask;

    /// <summary>Dismisses the result, keeps the safety backup and closes.</summary>
    [RelayCommand] private void Done() { _operation?.Done(); Finish(); }

    /// <summary>Dismisses the result, deletes the automatic safety backup (ends the ability to undo) and closes.</summary>
    [RelayCommand] private void DoneAndDelete() { _operation?.Done(deleteSafetyBackup: true); Finish(); }

    // After the copy of a move was written the window stays for the second step (removing the originals); otherwise it closes.
    private void Finish()
    {
        if (_passIsAdd && _pending.Any(p => p.Removals.Length > 0))
        {
            _addsWritten = true; _operation?.Dispose(); _operation = null;
            Checklist.Clear(); Progress = 0; Report = ""; RollbackPromptVisible = false; Message = ""; Phase = RestorePhase.Idle;
            Status = "Copy written. Press Apply to remove the moved items from the " + (_pending[0].ToRight ? "left" : "right") + " profile.";
            Changed(); return;
        }
        Close?.Invoke();
    }

    /// <inheritdoc />
    public void Dispose() { if (_disposed) return; _disposed = true; _operation?.Dispose(); _operation = null; _safety.Dispose(); }
}
