using System;
using System.Collections.ObjectModel;
using Avalonia.Media;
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

    /// <summary>Creates a blank placeholder that faces <paramref name="partner"/>, a node present only on the other side (no partner: a filler whose height is set by the caller).</summary>
    public static CompareTreeItem Ghost(ObservableCollection<CompareTreeItem> siblings, CompareTreeItem? parent, CompareTreeItem? partner) =>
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
    public CompareTreeItem? Parent { get; internal set; }

    /// <summary>Gets the node behind the row; null for a spacer.</summary>
    public CompareNode? Node { get; }

    /// <summary>Gets or sets how this node relates to its counterpart on the other side (changes when the user pairs two nodes by hand).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDiffers), nameof(IsOneSided), nameof(IsSame), nameof(IsUnknown))]
    private CompareStatus _status;

    /// <summary>Gets the identity of the row inside its tree, used to keep expansion across refreshes.</summary>
    public string Path { get; internal set; }

    /// <summary>Gets the collection this item is a member of (its parent's children, or the tree's roots).</summary>
    public ObservableCollection<CompareTreeItem> Siblings { get; internal set; }

    /// <summary>Gets the child rows.</summary>
    public ObservableCollection<CompareTreeItem> Children { get; } = new();

    /// <summary>Gets whether this row is a blank spacer (not selectable).</summary>
    public bool IsSpacer => Node is null;

    private static readonly Geometry FolderIcon = Geometry.Parse("M20,18H4V8H20M20,6H12L10,4H4C2.89,4 2,4.89 2,6V18A2,2 0 0,0 4,20H20A2,2 0 0,0 22,18V8C22,6.89 21.1,6 20,6Z");
    private static readonly Geometry SiteIcon = Geometry.Parse("M12,2A10,10 0 1,0 12,22A10,10 0 1,0 12,2M12,4A8,8 0 1,1 12,20A8,8 0 1,1 12,4M4,11H20V13H4M12,4C14.5,6.5 15.5,9.2 15.5,12C15.5,14.8 14.5,17.5 12,20C9.5,17.5 8.5,14.8 8.5,12C8.5,9.2 9.5,6.5 12,4Z");

    /// <summary>Gets the small icon in front of the name: a folder for folders, a globe for bookmarks; none for the other nodes.</summary>
    public Geometry? Icon => Node?.Kind switch
    {
        CompareNodeKind.Folder => FolderIcon,
        CompareNodeKind.Bookmark => SiteIcon,
        _ => null
    };

    /// <summary>Gets whether the row shows an icon.</summary>
    public bool HasIcon => Icon is not null;

    /// <summary>Gets whether the row is a leaf, a bookmark or an item (shown in regular weight, folders in bold).</summary>
    public bool IsBookmark => Node?.Kind is CompareNodeKind.Bookmark or CompareNodeKind.Item;

    /// <summary>Gets the display name.</summary>
    public string Name => Node?.Name ?? "";

    /// <summary>Gets the detail text (size, version, folder).</summary>
    public string Summary => Node?.Summary ?? "";

    /// <summary>Gets or sets whether the user picked the row (shown with an outline, not a filled highlight).</summary>
    [ObservableProperty] private bool _isMarked;

    /// <summary>Gets or sets whether the row was cut and waits to be pasted (shown greyed out).</summary>
    [ObservableProperty] private bool _isCut;

    /// <summary>Gets what is picked inside this folder, e.g. "1 folder · 2 URLs picked", "picked" when the folder itself is picked, "content picked" when all of what is inside it is; empty when nothing is.</summary>
    [ObservableProperty] private string _pickText = "";


    /// <summary>Gets or sets whether what was just dropped is this row, so nothing changed (shown with a ditto mark).</summary>
    [ObservableProperty] private bool _isDitto;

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
