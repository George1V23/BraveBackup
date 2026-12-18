using BraveBackup.Backup.Compare;
using BraveBackup.UI.ViewModels;

namespace BraveBackup.UI.Tests.Compare;

/// <summary>Helpers for the Sync &amp; Merge view-model tests: finding rows and nodes by name.</summary>
internal static class CompareTestSupport
{
    /// <summary>Hides the sample data (a Debug build offers it by default), so tests see only what they create.</summary>
    public static void NoSamples() => Environment.SetEnvironmentVariable("BRAVEBACKUP_SAMPLE_DATA", "0");

    public static IEnumerable<CompareTreeItem> All(IEnumerable<CompareTreeItem> items) => items.SelectMany(i => new[] { i }.Concat(All(i.Children)));

    /// <summary>The first real row with this name or key, searching every level.</summary>
    public static CompareTreeItem Row(IEnumerable<CompareTreeItem> roots, string nameOrKey) =>
        All(roots).First(i => !i.IsSpacer && (i.Name == nameOrKey || i.Node!.Key == nameOrKey));

    public static CompareNode Component(CompareNode root, string id)
    {
        IEnumerable<CompareNode> Walk(CompareNode n) => new[] { n }.Concat(n.Children.SelectMany(Walk));
        return Walk(root).First(n => n.Kind == CompareNodeKind.Component && n.Key == id);
    }

    /// <summary>Selects the same component on both sides and returns what the main window hands to the detail window.</summary>
    public static (CompareNode Left, CompareNode Right, string LeftTitle, string RightTitle) OpenComponent(CompareWindowViewModel window, string category)
    {
        (CompareNode, CompareNode, string, string)? opened = null;
        window.OpenComponent = (l, r, lt, rt) => opened = (l, r, lt, rt);
        window.OpenBookmarks = (l, r, lt, rt) => opened = (l, r, lt, rt);
        window.LeftSelected = Row(window.LeftRoots, category); window.RightSelected = Row(window.RightRoots, category);
        (category == "bookmarks" ? window.CompareBookmarksCommand : window.CompareComponentCommand).Execute(null);
        return opened!.Value;
    }

    /// <summary>Waits until both sides are opened and their rows are built (the rows come a moment after the sources).</summary>
    public static Task Loaded(CompareWindowViewModel vm) =>
        WaitUntil(() => vm.Left is not null && vm.Right is not null && !vm.IsLoading && vm.LeftRoots.Count > 0 && vm.RightRoots.Count > 0);

    public static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 1200 && !condition(); i++) await Task.Delay(25);
        if (!condition()) throw new TimeoutException("The condition did not become true.");
    }
}
