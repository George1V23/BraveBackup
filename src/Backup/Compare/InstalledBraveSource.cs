using BraveBackup.Backup.Discovery;
using BraveBackup.Platform.Files;
using BraveBackup.Platform.Processes;

namespace BraveBackup.Backup.Compare;

/// <summary>
/// An installed Brave (all its profiles) or a single profile as a compare source. A profile's Bookmarks file is staged; Settings, Extensions, Sessions,
/// Tab Manager Plus and Passwords are read into comparable items (<see cref="ComponentLeaves"/>; the last two only while Brave is closed). Reading never modifies the profile.
/// </summary>
public sealed class InstalledBraveSource : ICompareSource
{
    private static readonly (string Id, string Name)[] Components =
    [
        ("bookmarks", "Bookmarks"), ("sessions", "Sessions"), ("passwords", "Passwords"),
        ("settings", "Settings"), ("extensions", "Extensions"), ("tabmanagerplus", "Tab Manager Plus")
    ];

    private readonly CompareWorkspace _workspace;
    private readonly Func<ProcessPresence>? _observe;

    private InstalledBraveSource(string title, CompareWorkspace workspace, Func<ProcessPresence>? observe, Func<InstalledBraveSource, CompareNode> build)
    {
        Title = title;
        _workspace = workspace;
        _observe = observe;
        Root = build(this);
    }

    /// <summary>Creates a source for a whole installation: its profiles are the children.</summary>
    /// <param name="observe">Tells whether Brave runs (Tab Manager Plus and Passwords are only read while it is closed); null observes the real processes.</param>
    public static InstalledBraveSource ForInstallation(BraveAppInfo app, CompareWorkspace workspace, Func<ProcessPresence>? observe = null) =>
        new(Describe(app), workspace, observe, self => new CompareNode(
            CompareNodeKind.Installation, app.Product + "/" + app.Channel, Describe(app), app.Version, null, null,
            BraveProfileFinder.FindProfiles(app).Select(profile => self.ProfileNode(app, profile)).ToList())
        { App = app });

    /// <summary>Creates a source rooted at one profile of an installation.</summary>
    public static InstalledBraveSource ForProfile(BraveAppInfo app, BraveProfileInfo profile, CompareWorkspace workspace, Func<ProcessPresence>? observe = null) =>
        new(Describe(app) + " / " + profile.ProfileName, workspace, observe, self => self.ProfileNode(app, profile));

    /// <inheritdoc />
    public string Title { get; }

    /// <inheritdoc />
    public bool CanWrite => true;

    /// <inheritdoc />
    public CompareNode Root { get; }

    /// <summary>The user-facing name of an installation, for example "Brave Stable".</summary>
    public static string Describe(BraveAppInfo app) =>
        (app.Product == BraveAppProduct.Origin ? "Brave Origin " : "Brave ") + app.Channel;

    /// <inheritdoc />
    public void Dispose() { }

    private CompareNode ProfileNode(BraveAppInfo app, BraveProfileInfo profile)
    {
        var present = BraveProfileCategoryAvailability.Detect(profile.ProfileDirectory, profile.BookmarksPath);
        var children = new List<CompareNode>();
        foreach (var (id, name) in Components)
        {
            if (!present.Contains(id)) continue;
            var node = new CompareNode(CompareNodeKind.Component, id, name, "present", null, id, []) { App = app, Profile = profile };
            children.Add(id == "bookmarks" ? StageBookmarks(node, profile) : ReadComponent(node, id, profile));
        }
        return new CompareNode(CompareNodeKind.Profile, profile.ProfileName, profile.ProfileName, System.IO.Path.GetFileName(profile.ProfileDirectory), null, null, children)
        { App = app, Profile = profile };
    }

    private CompareNode ReadComponent(CompareNode node, string id, BraveProfileInfo profile)
    {
        var read = LiveComponents.Read(id, profile, _workspace, _observe);
        return node with
        {
            Summary = read.Summary, Leaves = read.Leaves, Staged = read.Staged,
            Digest = read.Leaves is null ? null : ComponentLeaves.Digest(read.Leaves),
            LivePath = id == "settings" ? System.IO.Path.Combine(profile.ProfileDirectory, "Preferences") : null
        };
    }

    private CompareNode StageBookmarks(CompareNode node, BraveProfileInfo profile)
    {
        try
        {
            var staged = _workspace.Stage(profile.BookmarksPath, "Bookmarks");
            return node with { Summary = FormatSize(staged.Length), Digest = staged.Sha256, Staged = staged, LivePath = profile.BookmarksPath };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return node with { Summary = "unreadable" };
        }
    }

    private static string FormatSize(long bytes) => bytes < 1024 ? bytes + " B" : bytes < 1024 * 1024 ? (bytes / 1024.0).ToString("0.#") + " KB" : (bytes / 1048576.0).ToString("0.#") + " MB";
}
