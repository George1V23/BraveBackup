using BraveBackup.Backup.Discovery;
using BraveBackup.Platform.Files;

namespace BraveBackup.Backup.Compare;

/// <summary>The level of a node in a compare tree.</summary>
public enum CompareNodeKind { Installation, Profile, Component, Folder, Bookmark, Item }

/// <summary>How the two sides of a paired row relate.</summary>
public enum CompareStatus
{
    /// <summary>Both sides hold identical content.</summary>
    Same,
    /// <summary>Both sides exist and their content differs.</summary>
    Differs,
    /// <summary>Only the left side has this node.</summary>
    OnlyLeft,
    /// <summary>Only the right side has this node.</summary>
    OnlyRight,
    /// <summary>Both sides exist but this component cannot be compared yet (no reviewed comparer).</summary>
    Unknown
}

/// <summary>
/// One node of a source's tree. <paramref name="Key"/> is the identity used to pair nodes of the two sides
/// (profile name, component category id). A component's <paramref name="Digest"/> is the SHA-256 of its working copy, or null when it is not staged.
/// </summary>
public sealed record CompareNode(
    CompareNodeKind Kind, string Key, string Name, string Summary, string? Digest, string? Category, IReadOnlyList<CompareNode> Children)
{
    /// <summary>The working copy of the component's main file, when one was made.</summary>
    public StagedFile? Staged { get; init; }

    /// <summary>The installation this node belongs to when the source is an installed Brave (needed to write back).</summary>
    public BraveAppInfo? App { get; init; }

    /// <summary>The profile this node belongs to when the source is an installed Brave (needed to write back).</summary>
    public BraveProfileInfo? Profile { get; init; }

    /// <summary>For a <see cref="CompareNodeKind.Bookmark"/> node: the bookmark entry (root, folders, title, address) it stands for.</summary>
    public BraveBackup.Backup.Categories.Bookmarks.BookmarkEntry? Entry { get; init; }

    /// <summary>For a tab of a session's items: whether it is pinned and the tab group it is in. Display and comparison ignore it; the Sessions window reads it.</summary>
    public SessionTabInfo? SessionTab { get; init; }

    /// <summary>The real file behind the component, for the Apply-time check that it still matches <see cref="Staged"/>.</summary>
    public string? LivePath { get; init; }

    /// <summary>Where the component lives when the source is a backup file or an export folder, so Apply can write a new version back; null for an installed profile.</summary>
    public WriteBackTarget? WriteBack { get; init; }

    /// <summary>
    /// For a component other than Bookmarks: its content as a small tree of comparable items (a hidden root whose children are the first level), read when
    /// the source was opened; null when the component was not read (see <see cref="Summary"/> for why). Built by <see cref="ComponentLeaves"/>.
    /// </summary>
    public CompareNode? Leaves { get; init; }
}

/// <summary>Pinned flag and tab group of a session tab (see <see cref="CompareNode.SessionTab"/>).</summary>
public sealed record SessionTabInfo(bool Pinned, SessionGroupInfo? Group);

/// <summary>A tab group of a session window: its identity, title (null when the source stored none) and colour number.</summary>
public sealed record SessionGroupInfo(string Id, string? Title, uint Color);
