using System;
using System.Collections.ObjectModel;
using BraveBackup.Backup.Compare;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BraveBackup.UI.ViewModels;

/// <summary>One row of a Sync &amp; Merge tree: a node of that side, or a blank placeholder facing a node that exists only on the other side.</summary>
public sealed partial class CompareTreeItem : ObservableObject
{
    private readonly Action<CompareTreeItem>? _expansionChanged;

    /// <summary>Creates an item for <paramref name="node"/>; <paramref name="siblings"/> is the collection it lives in.</summary>
    public CompareTreeItem(CompareNode? node, CompareStatus status, string path, ObservableCollection<CompareTreeItem> siblings,
        bool expanded, Action<CompareTreeItem>? expansionChanged)
    {
        Node = node; _status = status; Path = path; Siblings = siblings; _isExpanded = expanded; _expansionChanged = expansionChanged;
    }

    /// <summary>Creates the blank placeholder that faces <paramref name="partner"/>, a node present only on the other side.</summary>
    public static CompareTreeItem Ghost(ObservableCollection<CompareTreeItem> siblings, CompareTreeItem? parent, CompareTreeItem partner) =>
        new(null, CompareStatus.Same, "", siblings, false, null) { Parent = parent, Partner = partner };

    /// <summary>The height of one row in device-independent pixels; a placeholder is as tall as the rows it faces.</summary>
    public const double RowPitch = 22;

    /// <summary>Gets the node on the other side that this blank placeholder faces; null for a real row.</summary>
    public CompareTreeItem? Partner { get; init; }

    /// <summary>Gets or sets how many rows the placeholder spans (the partner row plus its visible descendants).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowHeight))]
    private int _ghostRows = 1;

    /// <summary>Gets the pixel height of the row.</summary>
    public double RowHeight => IsSpacer ? RowPitch * GhostRows : RowPitch;

    /// <summary>Gets the item this one is a child of; null for a root. Used to draw the connector lines.</summary>
    public CompareTreeItem? Parent { get; init; }

    /// <summary>Gets the node behind the row; null for a spacer.</summary>
    public CompareNode? Node { get; }

    /// <summary>Gets or sets how this node relates to its counterpart on the other side (changes when the user pairs two nodes by hand).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDiffers), nameof(IsOneSided), nameof(IsSame), nameof(IsUnknown))]
    private CompareStatus _status;

    /// <summary>Gets the identity of the row inside its tree, used to keep expansion across refreshes.</summary>
    public string Path { get; }

    /// <summary>Gets the collection this item is a member of (its parent's children, or the tree's roots).</summary>
    public ObservableCollection<CompareTreeItem> Siblings { get; }

    /// <summary>Gets the child rows.</summary>
    public ObservableCollection<CompareTreeItem> Children { get; } = new();

    /// <summary>Gets whether this row is a blank spacer (not selectable).</summary>
    public bool IsSpacer => Node is null;

    /// <summary>Gets the display name.</summary>
    public string Name => Node?.Name ?? "";

    /// <summary>Gets the detail text (size, version, folder).</summary>
    public string Summary => Node?.Summary ?? "";

    /// <summary>Gets or sets whether the children are shown.</summary>
    [ObservableProperty] private bool _isExpanded;

    /// <summary>Gets whether the row is tinted as a difference.</summary>
    public bool IsDiffers => !IsSpacer && Status == CompareStatus.Differs;

    /// <summary>Gets whether the row is tinted as present on this side only.</summary>
    public bool IsOneSided => !IsSpacer && Status is CompareStatus.OnlyLeft or CompareStatus.OnlyRight;

    /// <summary>Gets whether the row is muted as identical.</summary>
    public bool IsSame => !IsSpacer && Status == CompareStatus.Same;

    /// <summary>Gets whether the row is tinted as not yet comparable.</summary>
    public bool IsUnknown => !IsSpacer && Status == CompareStatus.Unknown;

    partial void OnIsExpandedChanged(bool value) => _expansionChanged?.Invoke(this);
}
