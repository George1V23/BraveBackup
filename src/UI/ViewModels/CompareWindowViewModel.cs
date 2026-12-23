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

/// <summary>A root the user can put on one side: an installed Brave, a backup or a folder of exports.</summary>
public sealed partial class CompareRootChoice(string label, Func<CompareWorkspace, ICompareSource> open, string? source = null) : ObservableObject
{
    /// <summary>Gets the text shown in the list.</summary>
    public string Label { get; } = label;

    /// <summary>Gets what copies the source into the working area.</summary>
    public Func<CompareWorkspace, ICompareSource> Open { get; } = open;

    /// <summary>Gets what identifies the source (its folder or file), so two entries for the same one count as the same.</summary>
    public string Source { get; } = source ?? label;

    /// <summary>Gets or sets whether the left side shows this source, so the right list does not offer it.</summary>
    [ObservableProperty] private bool _takenByLeft;

    /// <summary>Gets or sets whether the right side shows this source, so the left list does not offer it.</summary>
    [ObservableProperty] private bool _takenByRight;

    /// <summary>Whether <paramref name="other"/> is the same source.</summary>
    public bool SameSourceAs(CompareRootChoice? other) =>
        other is not null && string.Equals(Source, other.Source, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>
/// The Sync &amp; Merge window: two sources (installed Brave, later backups and exports) shown as two aligned trees (see
/// <see cref="AlignedTreesViewModel"/>). Sources are copied into a private working area when chosen, so everything here is read-only against the real
/// browsers; the area is deleted when the window closes.
/// </summary>
public sealed partial class CompareWindowViewModel : AlignedTreesViewModel, IDisposable
{
    private readonly CompareWorkspace _workspace = CompareWorkspace.Create();
    private bool _swapping;

    /// <summary>Creates the window model from the installations discovered by the shell.</summary>
    public CompareWindowViewModel(IReadOnlyList<BraveAppInfo> installations)
    {
        _sample = SampleData.Create();
        if (!SampleData.OnlySamples || _sample is null) AddInstallations(installations, "");
        if (_sample is not null) { AddInstallations(_sample.Installations, SamplePrefix); AddSampleSources(_sample); }
        Status = RootChoices.Count == 0 ? "No Brave installation was found." : "Choose a root on each side.";
    }

    private const string SamplePrefix = "[sample] ";
    private readonly SampleData? _sample;

    private void AddInstallations(IReadOnlyList<BraveAppInfo> installations, string prefix)
    {
        foreach (var app in installations)
            RootChoices.Add(new CompareRootChoice(prefix + InstalledBraveSource.Describe(app) + "  (all profiles)", ws => InstalledBraveSource.ForInstallation(app, ws), Key(app.UserDataDirectory)));
    }

    private void AddSampleSources(SampleData sample)
    {
        foreach (var path in sample.Backups)
        {
            var name = Path.GetFileName(path);
            var password = name.Contains("protected", StringComparison.OrdinalIgnoreCase) ? SampleData.BackupPassword : null; // the sample's protected backup
            RootChoices.Add(new CompareRootChoice(SamplePrefix + "Backup: " + name + (password is null ? "" : "  (password " + SampleData.BackupPassword + ")"), ws => ArchiveSource.Open(path, password, ws), Key(path)));
        }
        foreach (var folder in sample.ExportFolders)
            RootChoices.Add(new CompareRootChoice(SamplePrefix + "Exports: " + Path.GetFileName(folder), ws => ExportFolderSource.Open(folder, ws), Key(folder)));
    }

    /// <summary>Gets or sets the password for an encrypted backup about to be opened; used once, kept only in memory.</summary>
    [ObservableProperty] private string _backupPassword = "";

    /// <summary>Puts a <c>.bravebackup</c> file on a side (asks for <see cref="BackupPassword"/> when it is encrypted).</summary>
    public void UseBackup(bool left, string path)
    {
        var password = BackupPassword.Length == 0 ? null : BackupPassword;
        BackupPassword = "";
        Choose(left, new CompareRootChoice("Backup: " + Path.GetFileName(path), ws => ArchiveSource.Open(path, password, ws), Key(path)));
    }

    /// <summary>Puts a folder of exports made by this app on a side.</summary>
    public void UseExportFolder(bool left, string folder) =>
        Choose(left, new CompareRootChoice("Exports: " + Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)), ws => ExportFolderSource.Open(folder, ws), Key(folder)));

    private static string Key(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    // A source is on one side only: comparing it with itself shows nothing and writing would change what is being read.
    private bool Refuse(bool left, CompareRootChoice? choice)
    {
        if (choice is null || !choice.SameSourceAs(left ? RightChoice : LeftChoice)) return false;
        Status = choice.Label.Trim() + " is already on the " + (left ? "right" : "left") + " side; choose another source.";
        return true;
    }

    private void MarkTaken()
    {
        foreach (var choice in RootChoices) (choice.TakenByLeft, choice.TakenByRight) = (choice.SameSourceAs(LeftChoice), choice.SameSourceAs(RightChoice));
    }

    private void Choose(bool left, CompareRootChoice choice)
    {
        if (Refuse(left, choice)) return;
        RootChoices.Add(choice);
        if (left) LeftChoice = choice; else RightChoice = choice;
    }

    /// <summary>Gets the roots that can be picked for either side.</summary>
    public ObservableCollection<CompareRootChoice> RootChoices { get; } = new();

    /// <summary>Gets the left source, if loaded.</summary>
    public ICompareSource? Left { get; private set; }

    /// <summary>Gets the right source, if loaded.</summary>
    public ICompareSource? Right { get; private set; }

    /// <inheritdoc />
    protected override CompareNode? LeftRootNode => Left?.Root;

    /// <inheritdoc />
    protected override CompareNode? RightRootNode => Right?.Root;

    /// <summary>Gets or sets the left root choice.</summary>
    [ObservableProperty] private CompareRootChoice? _leftChoice;

    /// <summary>Gets or sets the right root choice.</summary>
    [ObservableProperty] private CompareRootChoice? _rightChoice;

    /// <summary>Gets whether a source is being copied into the working area.</summary>
    [ObservableProperty] private bool _isLoading;

    partial void OnLeftChoiceChanged(CompareRootChoice? oldValue, CompareRootChoice? newValue) => ChoiceChanged(true, oldValue, newValue);
    partial void OnRightChoiceChanged(CompareRootChoice? oldValue, CompareRootChoice? newValue) => ChoiceChanged(false, oldValue, newValue);

    private void ChoiceChanged(bool left, CompareRootChoice? oldValue, CompareRootChoice? newValue)
    {
        if (_swapping) return;
        if (Refuse(left, newValue))
        {
            _swapping = true; // put the old choice back without loading it again
            if (left) LeftChoice = oldValue; else RightChoice = oldValue;
            _swapping = false;
            return;
        }
        MarkTaken();
        _ = LoadAsync(left, newValue);
    }

    /// <inheritdoc />
    protected override void OnSelectionChanged() => CompareCommand.NotifyCanExecuteChanged();

    /// <inheritdoc />
    protected override void OnRebuilt() => CompareCommand.NotifyCanExecuteChanged();

    /// <summary>Opens the bookmarks window for two bookmarks components (left node, right node, left title, right title); set by the window.</summary>
    public Action<CompareNode, CompareNode, string, string>? OpenBookmarks { get; set; }

    /// <summary>Opens the detail window for two components other than Bookmarks (left node, right node, left title, right title); set by the window.</summary>
    public Action<CompareNode, CompareNode, string, string>? OpenComponent { get; set; }

    private static string PathOf(CompareTreeItem item)
    {
        var parts = new List<string>();
        for (var n = item; n is not null; n = n.Parent) parts.Insert(0, n.Name);
        return string.Join(" › ", parts);
    }

    /// <summary>
    /// Compares the two selected components in detail: Bookmarks in the bookmarks window, the others item by item (Settings can also be copied).
    /// Only two components that face each other, so their profiles are aligned (by name or by hand).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCompare))]
    private void Compare()
    {
        var (left, right) = (LeftSelected!.Node!, RightSelected!.Node!);
        if (left.Category == "bookmarks") // an installed profile's bookmarks are read again, so changes made since the sources were opened show
        {
            try { (left, right) = (BookmarksCopyPlan.Reread(left), BookmarksCopyPlan.Reread(right)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        var open = left.Category == "bookmarks" ? OpenBookmarks : OpenComponent;
        open?.Invoke(left, right, PathOf(LeftSelected), PathOf(RightSelected));
    }

    private bool CanCompare() =>
        LeftSelected?.Node is { Kind: CompareNodeKind.Component } left && RightSelected?.Node is { Kind: CompareNodeKind.Component } right
        && Faces(left, right) && left.Category == right.Category
        && (left.Category == "bookmarks" ? left.Staged is not null && right.Staged is not null : left.Leaves is not null && right.Leaves is not null);

    /// <summary>Exchanges the left and right sides.</summary>
    [RelayCommand]
    private void Swap()
    {
        _swapping = true;
        (Left, Right) = (Right, Left);
        (LeftChoice, RightChoice) = (RightChoice, LeftChoice);
        SwapSideState();
        _swapping = false;
        MarkTaken();
        Rebuild();
    }

    /// <summary>Copies both sources again from the real browsers.</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        var (left, right) = (LeftChoice, RightChoice);
        await LoadAsync(true, left); await LoadAsync(false, right);
    }

    private async Task LoadAsync(bool left, CompareRootChoice? choice)
    {
        (left ? Left : Right)?.Dispose();
        if (left) Left = null; else Right = null;
        ForgetPairings();
        if (choice is null) { Rebuild(); return; }
        IsLoading = true; Status = "Copying " + choice.Label.Trim() + "…";
        try
        {
            var source = await Task.Run(() => choice.Open(_workspace));
            if (left) Left = source; else Right = source;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Status = error is InvalidDataException ? error.Message : "Could not read " + choice.Label.Trim() + "."; // the exceptions of the sources carry no file content
            IsLoading = false; Rebuild(statusKept: true); return;
        }
        IsLoading = false;
        Rebuild();
    }

    /// <inheritdoc />
    protected override string Summarize(IReadOnlyList<PairedNode> pairs)
    {
        if (Left is null || Right is null) return "Choose a root on each side.";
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
