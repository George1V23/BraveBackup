using System;
using System.Collections.Generic;
using System.Linq;

namespace BraveBackup.UI.ViewModels;

/// <summary>
/// One line of the aligned Compare Sessions view: what is on the left and on the right (null where the other side has nothing, shown as a blank row),
/// how deep it is, and the sign for the middle column ("=" same, "≠" differs, "◀" only on the left, "▶" only on the right).
/// </summary>
public sealed record SessionRow(SessionItem? Left, SessionItem? Right, int Depth, string Sign, bool Manual = false);

/// <summary>
/// Lines the two sessions up like the Bookmarks window: windows pair by position, tab groups by title and tabs by address; whatever has no partner
/// faces a blank row of the same height, so facing rows are always the same thing. Order follows the left side, with right-only rows placed where they
/// would sit relative to the paired rows around them. Collapsed windows and groups hide their rows.
/// </summary>
public static class SessionAlignment
{
    /// <summary>Builds the rows for the current state of <paramref name="model"/>.</summary>
    public static List<SessionRow> Align(SessionsCompareViewModel model)
    {
        var rows = new List<SessionRow>();
        Func<SessionItem, IEnumerable<SessionItem>> all = null!;
        all = n => new[] { n }.Concat(n.Children.SelectMany(c => all(c)));
        // a hand alignment counts only while both of its items still exist
        var live = all(model.Left).Where(n => n.PairId is not null).Select(n => n.PairId).Intersect(all(model.Right).Where(n => n.PairId is not null).Select(n => n.PairId)).ToHashSet();
        Pair(model, model.Left, model.Right, 0, rows, live);
        return rows;
    }

    private static void Pair(SessionsCompareViewModel m, SessionItem left, SessionItem right, int depth, List<SessionRow> rows, HashSet<int?> live)
    {
        rows.Add(new(left, right, depth, PairSign(m, left, right), left.PairId is not null && live.Contains(left.PairId)));
        if (!left.IsExpanded || !right.IsExpanded) return;
        var rest = right.Children.ToList();
        foreach (var l in left.Children)
        {
            var j = rest.FindIndex(r => Matches(l, r, live));
            if (j < 0) { Alone(m, l, true, depth + 1, rows); continue; }
            for (var i = 0; i < j; i++) Alone(m, rest[i], false, depth + 1, rows);
            Pair(m, l, rest[j], depth + 1, rows, live);
            rest.RemoveRange(0, j + 1);
        }
        foreach (var r in rest) Alone(m, r, false, depth + 1, rows);
    }

    private static void Alone(SessionsCompareViewModel m, SessionItem item, bool onLeft, int depth, List<SessionRow> rows)
    {
        var sign = item.Kind == SessionItemKind.Tab ? m.MarkOf(item) : onLeft ? "◀" : "▶";
        rows.Add(onLeft ? new(item, null, depth, sign) : new(null, item, depth, sign));
        if (!item.IsExpanded) return;
        foreach (var child in item.Children) Alone(m, child, onLeft, depth + 1, rows);
    }

    private static bool Matches(SessionItem l, SessionItem r, HashSet<int?> live)
    {
        var (lp, rp) = (live.Contains(l.PairId), live.Contains(r.PairId));
        if (lp || rp) return lp && rp && l.PairId == r.PairId && l.Kind == r.Kind; // an alignment by hand excludes automatic partners
        return AutoMatch(l, r);
    }

    private static bool AutoMatch(SessionItem l, SessionItem r) => l.Kind == r.Kind && l.Kind switch
    {
        SessionItemKind.Tab => l.Url == r.Url,
        SessionItemKind.Group => l.Title == r.Title,
        _ => l.Parent is not null && r.Parent is not null && l.Parent.Children.IndexOf(l) == r.Parent.Children.IndexOf(r) // windows: same position
    };

    private static string PairSign(SessionsCompareViewModel m, SessionItem l, SessionItem r)
    {
        if (l.Kind == SessionItemKind.Tab) return m.MarkOf(l);
        var lt = l.Tabs().ToList(); var rt = r.Tabs().ToList();
        var same = (l.Kind != SessionItemKind.Group || l.Title == r.Title) && lt.Count == rt.Count && l.Color == r.Color && lt.All(t => m.MarkOf(t) == "=") && rt.All(t => m.MarkOf(t) == "=");
        return same ? "=" : "≠";
    }
}
