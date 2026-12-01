using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BraveBackup.Backup.Compare;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BraveBackup.UI.ViewModels;

/// <summary>One aligned row of the Sync &amp; Merge grid: the left cell, the status and the right cell of a <see cref="PairedNode"/>.</summary>
public sealed partial class ComparisonRowViewModel : ObservableObject
{
    private readonly Action<ComparisonRowViewModel> _toggled;

    /// <summary>Creates a row; <paramref name="toggled"/> is called when the user expands or collapses it.</summary>
    public ComparisonRowViewModel(PairedNode node, string path, int depth, bool expanded, Action<ComparisonRowViewModel> toggled)
    {
        Node = node; Path = path; Depth = depth; _isExpanded = expanded; _toggled = toggled;
    }

    /// <summary>Gets the paired nodes behind this row.</summary>
    public PairedNode Node { get; }

    /// <summary>Gets the identity of the row inside the tree, used to keep expansion across refreshes.</summary>
    public string Path { get; }

    /// <summary>Gets the nesting depth (0 for a root).</summary>
    public int Depth { get; }

    /// <summary>Gets the left indent in pixels.</summary>
    public double Indent => Depth * 18;

    /// <summary>Gets whether the row has children to show.</summary>
    public bool HasChildren => Node.Children.Count > 0;

    /// <summary>Gets or sets whether the children are shown.</summary>
    [ObservableProperty] private bool _isExpanded;

    /// <summary>Gets the chevron shown before a row that has children.</summary>
    public string Chevron => !HasChildren ? "" : IsExpanded ? "▾" : "▸";

    /// <summary>Gets the left cell text, empty when the left side lacks the node.</summary>
    public string LeftName => Node.Left?.Name ?? "";

    /// <summary>Gets the left summary (size, version or folder).</summary>
    public string LeftSummary => Node.Left?.Summary ?? "";

    /// <summary>Gets the right cell text.</summary>
    public string RightName => Node.Right?.Name ?? "";

    /// <summary>Gets the right summary.</summary>
    public string RightSummary => Node.Right?.Summary ?? "";

    /// <summary>Gets the relation of the two sides.</summary>
    public CompareStatus Status => Node.Status;

    /// <summary>Gets the glyph shown between the cells.</summary>
    public string Glyph => Node.Status switch
    {
        CompareStatus.Same => "=", CompareStatus.Differs => "≠", CompareStatus.OnlyLeft => "◂", CompareStatus.OnlyRight => "▸", _ => "?"
    };

    /// <summary>Gets whether the row is tinted as a difference.</summary>
    public bool IsDiffers => Node.Status == CompareStatus.Differs;

    /// <summary>Gets whether the row is tinted as present on one side only.</summary>
    public bool IsOneSided => Node.Status is CompareStatus.OnlyLeft or CompareStatus.OnlyRight;

    /// <summary>Gets whether the row is muted as identical.</summary>
    public bool IsSame => Node.Status == CompareStatus.Same;

    /// <summary>Gets whether the row is tinted as not yet comparable.</summary>
    public bool IsUnknown => Node.Status == CompareStatus.Unknown;

    partial void OnIsExpandedChanged(bool value) { OnPropertyChanged(nameof(Chevron)); _toggled(this); }

    /// <summary>Expands or collapses the row.</summary>
    public void Toggle() { if (HasChildren) IsExpanded = !IsExpanded; }
}
