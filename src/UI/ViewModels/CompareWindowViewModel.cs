using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.ObjectModel;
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

/// <summary>Which rows the grid shows.</summary>
public enum CompareRowFilter { All, Diffs, Same }

/// <summary>
/// The Sync &amp; Merge window: two sources side by side as one aligned tree. Sources are copied into a private working area when chosen,
/// so everything here is read-only against the real browsers; the area is deleted when the window closes.
/// </summary>
public sealed partial class CompareWindowViewModel : ViewModelBase, IDisposable
{
    private readonly CompareWorkspace _workspace = CompareWorkspace.Create();
    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);
    private bool _swapping;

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

    /// <summary>Gets the aligned rows currently shown.</summary>
    public ObservableCollection<ComparisonRowViewModel> Rows { get; } = new();

    /// <summary>Gets the left source, if loaded.</summary>
    public ICompareSource? Left { get; private set; }

    /// <summary>Gets the right source, if loaded.</summary>
    public ICompareSource? Right { get; private set; }

    /// <summary>Gets or sets the left root choice.</summary>
    [ObservableProperty] private CompareRootChoice? _leftChoice;

    /// <summary>Gets or sets the right root choice.</summary>
    [ObservableProperty] private CompareRootChoice? _rightChoice;

    /// <summary>Gets or sets the row filter.</summary>
    [ObservableProperty] private CompareRowFilter _filter = CompareRowFilter.All;

    /// <summary>Gets the status bar text.</summary>
    [ObservableProperty] private string _status = "";

    /// <summary>Gets whether a source is being copied into the working area.</summary>
    [ObservableProperty] private bool _isLoading;

    partial void OnLeftChoiceChanged(CompareRootChoice? value) { if (!_swapping) _ = LoadAsync(left: true, value); }
    partial void OnRightChoiceChanged(CompareRootChoice? value) { if (!_swapping) _ = LoadAsync(left: false, value); }
    partial void OnFilterChanged(CompareRowFilter value) => Rebuild();

    /// <summary>Sets the filter to show every row.</summary>
    [RelayCommand] private void ShowAll() => Filter = CompareRowFilter.All;

    /// <summary>Sets the filter to show only differing (or not yet comparable) rows.</summary>
    [RelayCommand] private void ShowDiffs() => Filter = CompareRowFilter.Diffs;

    /// <summary>Sets the filter to show only identical rows.</summary>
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

    /// <summary>Expands every row that has children.</summary>
    [RelayCommand] private void ExpandAll() { _collapsed.Clear(); Rebuild(); }

    /// <summary>Collapses everything below the roots.</summary>
    [RelayCommand]
    private void CollapseAll()
    {
        foreach (var path in AllPaths(NodeComparer.PairRoots(Left?.Root, Right?.Root), "")) _collapsed.Add(path);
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
        Rows.Clear();
        var pairs = NodeComparer.PairRoots(Left?.Root, Right?.Root);
        var depthZero = 0;
        foreach (var pair in pairs) Add(pair, "", 0, ref depthZero);
        if (!statusKept) Status = Left is null || Right is null ? "Choose a root on each side." : Summarize(pairs);
    }

    private void Add(PairedNode pair, string parentPath, int depth, ref int shown)
    {
        var path = parentPath + "/" + (pair.Left?.Key ?? pair.Right?.Key);
        var visible = Filter switch
        {
            CompareRowFilter.All => true,
            CompareRowFilter.Diffs => pair.Status != CompareStatus.Same,
            _ => pair.Status == CompareStatus.Same
        };
        if (visible)
        {
            var row = new ComparisonRowViewModel(pair, path, depth, !_collapsed.Contains(path), OnToggled);
            Rows.Add(row); shown++;
            if (!row.IsExpanded) return;
        }
        foreach (var child in pair.Children) Add(child, path, depth + (visible ? 1 : 0), ref shown);
    }

    private void OnToggled(ComparisonRowViewModel row)
    {
        if (row.IsExpanded) _collapsed.Remove(row.Path); else _collapsed.Add(row.Path);
        Rebuild(statusKept: true);
    }

    private static IEnumerable<string> AllPaths(IEnumerable<PairedNode> nodes, string parent)
    {
        foreach (var node in nodes)
        {
            var path = parent + "/" + (node.Left?.Key ?? node.Right?.Key);
            if (node.Children.Count > 0) yield return path;
            foreach (var child in AllPaths(node.Children, path)) yield return child;
        }
    }

    private static string Summarize(IReadOnlyList<PairedNode> pairs)
    {
        var components = pairs.SelectMany(Flatten).Where(n => (n.Left ?? n.Right)!.Kind == CompareNodeKind.Component).ToList();
        int Count(CompareStatus s) => components.Count(n => n.Status == s);
        return $"{components.Count} components: {Count(CompareStatus.Differs)} differ, {Count(CompareStatus.OnlyLeft)} only left, {Count(CompareStatus.OnlyRight)} only right, {Count(CompareStatus.Same)} same, {Count(CompareStatus.Unknown)} not compared yet.";
    }

    private static IEnumerable<PairedNode> Flatten(PairedNode node) => new[] { node }.Concat(node.Children.SelectMany(Flatten));

    /// <summary>Closes both sources and deletes the working area; nothing real was changed.</summary>
    public void Dispose()
    {
        Left?.Dispose(); Right?.Dispose();
        _workspace.Dispose();
    }
}
