using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BraveBackup.Application.Restore;
using BraveBackup.Backup.Categories.Settings;
using BraveBackup.Backup.Compare;
using BraveBackup.Platform.Files;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BraveBackup.UI.ViewModels;

/// <summary>
/// The detail window of Sync &amp; Merge for one component other than Bookmarks (Settings, Extensions, Sessions, Tab Manager Plus, Passwords): the item trees
/// of two working copies, aligned like the main window. Every component can be compared; only Settings can be copied, setting by setting: into an installed
/// profile through the restore engine (Brave closed, automatic safety backup, exact rollback), into a backup as a new file with the old one kept as
/// <c>.previous</c>. The other components stay compare-only because their writers need the destination checks of the Restore tab. Nothing is written until
/// <see cref="ApplyCommand"/>; <see cref="ApplyingCompareViewModel.AbortCommand"/> closes without writing.
/// </summary>
public sealed partial class LeafCompareViewModel : ApplyingCompareViewModel
{
    private readonly CompareNode _left, _right;
    private CompareNode _leftTree, _rightTree;
    private readonly List<string> _pending = new();
    private bool _pendingToRight;

    /// <param name="left">The component shown on the left (it has <see cref="CompareNode.Leaves"/>).</param>
    /// <param name="right">The component shown on the right.</param>
    /// <param name="leftTitle">Where the left component comes from, for display.</param>
    /// <param name="rightTitle">Where the right component comes from, for display.</param>
    /// <param name="safetyFolder">App-managed folder for the automatic safety backup; null uses the default.</param>
    public LeafCompareViewModel(CompareNode left, CompareNode right, string leftTitle, string rightTitle, string? safetyFolder = null) : base(safetyFolder)
    {
        _left = left; _right = right; LeftTitle = leftTitle; RightTitle = rightTitle;
        _leftTree = left.Leaves ?? Empty(); _rightTree = right.Leaves ?? Empty();
        Rebuild();
    }

    private static CompareNode Empty() => new(CompareNodeKind.Folder, "", "", "", null, null, []);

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

    /// <summary>Gets the name of the component being compared.</summary>
    public string ComponentName => ComponentLeaves.Label(_left.Category ?? "");

    /// <summary>Gets whether anything in this window can be copied (Settings, when at least one side is an installed profile or a backup).</summary>
    public bool CanCopyAny => _left.Category == "settings" && (SettingsCopyPlan.CanWrite(_left) || SettingsCopyPlan.CanWrite(_right));

    /// <summary>Gets the line explaining what can and cannot be done here.</summary>
    public string Explanation => CanCopyAny
        ? "Pick settings (click, Ctrl+click for several) and copy them to the other side. Copies are pending until you press Apply."
        : _left.Category == "settings"
            ? "This window compares only: a setting can be copied into an installed Brave profile or a backup, and neither side is one."
            : "This window compares only. " + ComponentName + " cannot be copied from here; use the Backup and Restore tabs, which check the destination first.";

    /// <inheritdoc />
    public override bool NeedsTargetPassword => _pending.Count > 0 && Target.WriteBack is ArchiveTarget { Encrypted: true };

    /// <inheritdoc />
    public override string ApplyNote => _pending.Count == 0 ? Both : SettingsCopyPlan.IsLive(Target) ? Live : Backup;

    private const string Live = "Brave must be closed on the receiving profile. Its current Preferences are saved automatically first (in an app-managed folder only you can read), so the copy can be undone.";
    private const string Backup = "The backup is rewritten as a new file and checked; the previous version is kept next to it as <name>.previous.";
    private const string Both = "Into an installed profile: Brave must be closed, and its current Preferences are saved automatically first so the copy can be undone. Into a backup: a new file is written and the old one is kept as <name>.previous.";

    private CompareNode Target => _pendingToRight ? _right : _left;

    /// <summary>Gets the text naming what is pending and where it goes.</summary>
    public string PendingText => _pending.Count == 0 ? (CanCopyAny ? "Nothing pending." : "")
        : _pending.Count + (_pending.Count == 1 ? " setting" : " settings") + " pending into the " + (_pendingToRight ? "right" : "left") + " profile (" + (_pendingToRight ? RightTitle : LeftTitle) + ").";

    /// <summary>Gets the reason the picked rows cannot be copied, or empty.</summary>
    public string ApplyHint => _pending.Count == 0 || SettingsCopyPlan.CanWrite(Target) ? "" : "That side cannot be written (only installed Brave profiles and backups can).";

    /// <summary>Gets whether <see cref="ApplyHint"/> has text.</summary>
    public bool HasHint => ApplyHint.Length != 0;

    /// <summary>Gets whether there is anything to show in the apply panel.</summary>
    public bool ShowApplyPanel => CanCopyAny;

    /// <inheritdoc />
    protected override void Changed()
    {
        base.Changed();
        foreach (var n in new[] { nameof(PendingText), nameof(ApplyHint), nameof(HasHint) }) OnPropertyChanged(n);
        ApplyCommand.NotifyCanExecuteChanged(); ClearPendingCommand.NotifyCanExecuteChanged();
        CopyToRightCommand.NotifyCanExecuteChanged(); CopyToLeftCommand.NotifyCanExecuteChanged();
    }

    /// <inheritdoc />
    protected override void OnSelectionChanged()
    {
        CopyToRightCommand.NotifyCanExecuteChanged(); CopyToLeftCommand.NotifyCanExecuteChanged();
    }

    /// <inheritdoc />
    protected override string Summarize(IReadOnlyList<PairedNode> pairs)
    {
        var items = pairs.SelectMany(FlattenPairs).Where(n => (n.Left ?? n.Right)!.Kind == CompareNodeKind.Item).ToList();
        int Count(CompareStatus s) => items.Count(n => n.Status == s);
        return $"{items.Count} items: {Count(CompareStatus.Same)} the same, {Count(CompareStatus.Differs)} different, {Count(CompareStatus.OnlyLeft)} only left, {Count(CompareStatus.OnlyRight)} only right.";
    }

    // The rows to copy from one side: the picked rows, or the highlighted row when nothing is picked.
    private List<CompareNode> Chosen(bool fromLeft)
    {
        var picked = fromLeft ? MarkedLeft : MarkedRight;
        var rows = picked.Count > 0 ? picked : (fromLeft ? LeftSelected : RightSelected) is { IsSpacer: false } one ? [one] : [];
        return rows.Select(r => r.Node!).Where(n => n.Kind == CompareNodeKind.Item).ToList();
    }

    /// <summary>Why the chosen rows of one side cannot be copied now, or null when they can.</summary>
    public string? WhyNot(bool fromLeft)
    {
        var chosen = Chosen(fromLeft);
        if (_left.Category != "settings") return "Only Settings can be copied here.";
        var target = fromLeft ? _right : _left;
        if (!SettingsCopyPlan.CanWrite(target)) return "Settings can only be copied into an installed Brave profile or a backup, and the " + (fromLeft ? "right" : "left") + " side is neither.";
        if (!CanChange) return "A copy is running.";
        if (chosen.Count == 0) return "Nothing is picked on the " + (fromLeft ? "left" : "right") + " side.";
        if (_pending.Count > 0 && _pendingToRight != fromLeft) return "Pending copies already go into the " + (_pendingToRight ? "right" : "left") + " profile; Apply or undo them before copying the other way.";
        if (SettingsCopyPlan.IsLive(target) && chosen.FirstOrDefault(n => !BraveSettingsRestore.IsWritable(n.Key, BraveSettingsRestore.RestrictedPlatform)) is { } blocked)
            return "Brave protects " + blocked.Name + " on this platform; only the bookmark bar settings can be copied here.";
        return null;
    }

    /// <summary>Copies the settings chosen on the left into the right profile; pending until Apply.</summary>
    [RelayCommand(CanExecute = nameof(CanCopyToRight))]
    private void CopyToRight() => Copy(true);

    /// <summary>Copies the settings chosen on the right into the left profile; pending until Apply.</summary>
    [RelayCommand(CanExecute = nameof(CanCopyToLeft))]
    private void CopyToLeft() => Copy(false);

    private bool CanCopyToRight() => WhyNot(true) is null;
    private bool CanCopyToLeft() => WhyNot(false) is null;

    private void Copy(bool fromLeft)
    {
        if (WhyNot(fromLeft) is { } why) { Status = why; return; }
        var chosen = Chosen(fromLeft);
        var (sourceTree, targetTree) = fromLeft ? (_leftTree, _rightTree) : (_rightTree, _leftTree);
        _pendingToRight = fromLeft;
        foreach (var node in chosen.Where(n => !_pending.Contains(n.Key))) _pending.Add(node.Key);
        // The target row shows the value it will get, marked as pending.
        foreach (var node in chosen)
        {
            var from = sourceTree.Children.FirstOrDefault(c => c.Key == node.Key);
            targetTree = Replace(targetTree, t => t.Key == node.Key, t => t with { Summary = (from?.Summary ?? "not set") + "  · pending", Digest = from?.Digest ?? t.Digest }); // shown as it will be after Apply
        }
        if (fromLeft) _rightTree = targetTree; else _leftTree = targetTree;
        Rebuild(statusKept: true);
        Status = "Copied " + (chosen.Count == 1 ? chosen[0].Name : chosen.Count + " settings") + " (pending until Apply).";
        Changed();
    }

    private static CompareNode Replace(CompareNode node, Func<CompareNode, bool> match, Func<CompareNode, CompareNode> change) =>
        match(node) ? change(node) : node with { Children = node.Children.Select(c => Replace(c, match, change)).ToList() };

    /// <summary>Takes back every pending copy.</summary>
    [RelayCommand(CanExecute = nameof(HasPending))]
    private void ClearPending()
    {
        _pending.Clear();
        (_leftTree, _rightTree) = (_left.Leaves ?? Empty(), _right.Leaves ?? Empty());
        Rebuild();
        Changed();
    }

    private bool HasPending() => CanChange && _pending.Count > 0;

    private bool CanApply() => CanChange && _pending.Count > 0 && SettingsCopyPlan.CanWrite(Target);

    /// <summary>
    /// Writes the pending settings into the receiving side. An installed profile: safety backup, write, verification, exact rollback available afterwards.
    /// A backup: a new file, checked, with the old one kept as <c>.previous</c>.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        var (source, target) = _pendingToRight ? (_left, _right) : (_right, _left);
        var keys = _pending.ToList();
        Message = string.Empty; IsBusy = true; byte[] payload;
        try { payload = await Task.Run(() => { if (SettingsCopyPlan.IsLive(target)) SettingsCopyPlan.EnsureTargetUnchanged(target); return SettingsCopyPlan.Build(source, target, keys); }); }
        catch (InvalidOperationException) { Message = "The target's settings changed since the comparison. Close this window and compare again; nothing was written."; return; }
        catch (InvalidDataException error) when (error.Message == "nothing") { Message = "The target already has these settings; nothing to write."; return; }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException or UnauthorizedAccessException) { Message = "The target's settings could not be read."; return; }
        finally { IsBusy = false; }

        if (!SettingsCopyPlan.IsLive(target)) // a backup: no Brave files are touched, the old file is kept as .previous
        {
            if (NeedsTargetPassword && TargetPassword.Length == 0) { Message = "Enter the backup's password to write into it."; return; }
            if (await WriteBackAsync(password => SettingsCopyPlan.WriteBack(target, payload, password)))
                FinishWriteBack("Written into " + System.IO.Path.GetFileName(((ArchiveTarget)target.WriteBack!).Path) + ". The previous version is kept next to it as " + System.IO.Path.GetFileName(((ArchiveTarget)target.WriteBack!).Path) + ".previous.");
            return;
        }

        var item = new RestorePlannedItem(Guid.NewGuid(), "Sync & Merge", target.Name, target.Profile!.ProfileName, target.App!, target.Profile, [RestoreCategories.CopySettings]);
        await RunAsync((_, _, _, folder, safetyPassword, token) =>
        {
            if (safetyPassword is null) BackupFileOperations.CreatePrivateDirectory(folder);
            return SettingsCopyPlan.CreateSession(target, payload, folder, safetyPassword, ObserveBrowserState, token);
        }, "Copying settings into", $"{target.Profile.ProfileName} (from {(_pendingToRight ? LeftTitle : RightTitle)})", item);
    }
}
