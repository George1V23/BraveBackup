using System;
using System.Collections.Generic;
using System.Linq;

namespace BraveBackup.UI.ViewModels;

/// <summary>
/// One line of the aligned Compare Sessions view: what is on the left and on the right (null where the other side has nothing, shown as a blank row),
/// how deep it is (the right side's own depth when it differs, as for a tab inside a group facing a loose tab), and the sign for the middle column: "=" same, "≡" same addresses arranged the same way but a name, colour or title differs,
/// "≅" same addresses arranged differently, "≃" a tab with the same address but another title, pin or group, ">" the left holds all of the right's addresses and more, "<" the right holds all of the left's and more, "≠" differs, "◀" only on the left, "▶" only on the right.
/// </summary>
public sealed record SessionRow(SessionItem? Left, SessionItem? Right, int Depth, string Sign, bool Manual = false, int? RightDepth = null);

/// <summary>
/// Lines the two sessions up like the Bookmarks window: windows pair by content and then by position (among those not aligned by hand), tab groups by title and then by
/// identical content, windows by content (same tabs and arrangement first) and then by position, tabs by address; whatever has no partner faces a blank row of the same height, so facing rows are always the same thing.
/// Order follows the left side, with right-only rows placed where they would sit relative to the paired rows around them. Collapsed windows and
/// groups hide their rows. Everything is derived from the current pairing on every call, so aligning by hand re-evaluates every sign and tab mark.
/// </summary>
public static class SessionAlignment
{
    /// <summary>Builds the rows for the current state of <paramref name="model"/>; <paramref name="includeCollapsed"/> also gives the rows hidden in collapsed windows and groups.</summary>
    public static List<SessionRow> Align(SessionsCompareViewModel model, bool includeCollapsed = false)
    {
        Func<SessionItem, IEnumerable<SessionItem>> all = null!;
        all = n => new[] { n }.Concat(n.Children.SelectMany(c => all(c)));
        // a hand alignment counts only while both of its items still exist
        var live = all(model.Left).Where(n => n.PairId is not null).Select(n => n.PairId).Intersect(all(model.Right).Where(n => n.PairId is not null).Select(n => n.PairId)).ToHashSet();
        var aligner = new Aligner(model, live, includeCollapsed);
        aligner.Pair(model.Left, model.Right, 0);
        return aligner.Rows;
    }

    private sealed class Aligner(SessionsCompareViewModel model, HashSet<int?> live, bool includeCollapsed)
    {
        private readonly Dictionary<SessionItem, SessionItem> _partner = [];   // windows and groups already paired, both directions

        public List<SessionRow> Rows { get; } = [];

        public void Pair(SessionItem left, SessionItem right, int depth)
        {
            _partner[left] = right; _partner[right] = left;
            var start = Rows.Count;
            Rows.Add(new(left, right, depth, left.Kind == SessionItemKind.Tab ? Mark(left) : Compare(left, right), left.PairId is not null && live.Contains(left.PairId)));
            if (!includeCollapsed && (!left.IsExpanded || !right.IsExpanded)) return;
            var rights = right.Children.ToList();
            var pairs = Pairs(left.Children.ToList(), rights);
            var paired = pairs.Values.ToHashSet();
            var done = new HashSet<SessionItem>();
            var waiting = new List<SessionItem>();   // lefts without a partner since the last pair: they share rows with the unpaired rights of the same stretch
            foreach (var l in left.Children)
            {
                if (!pairs.TryGetValue(l, out var r)) { waiting.Add(l); continue; }
                var skipped = rights.Take(rights.IndexOf(r)).Where(x => !paired.Contains(x) && done.Add(x)).ToList();
                Fill(waiting, skipped, depth + 1, left.Kind); waiting.Clear();
                done.Add(r);
                Pair(l, r, depth + 1);   // a partner met out of order (a swapped pin) faces its left twin here
            }
            Fill(waiting, rights.Where(r => !paired.Contains(r) && done.Add(r)).ToList(), depth + 1, left.Kind);
            if (left.Kind == SessionItemKind.Window) Merge(start + 1);
        }

        /// <summary>
        /// Inside a paired window, tabs left without a facing row on both sides come together whatever their group or pin: the same address first ("≃"),
        /// then in order ("≠"). The right row moves up into the left row, so the blank rows are filled. Tabs of an unpaired group stay where they are.
        /// </summary>
        private void Merge(int from)
        {
            bool Loose(SessionItem t) => t.Parent is { } p && _partner.ContainsKey(p);
            var lefts = Enumerable.Range(from, Rows.Count - from).Where(i => Rows[i] is { Left: { Kind: SessionItemKind.Tab } l, Right: null } && Loose(l)).ToList();
            var rights = Enumerable.Range(from, Rows.Count - from).Where(i => Rows[i] is { Left: null, Right: { Kind: SessionItemKind.Tab } r } && Loose(r)).ToList();
            if (lefts.Count == 0 || rights.Count == 0) return;
            var gone = new HashSet<int>();
            void Join(int li, int ri, string sign) { Rows[li] = new(Rows[li].Left, Rows[ri].Right, Rows[li].Depth, sign, false, Rows[ri].Depth); gone.Add(ri); rights.Remove(ri); lefts.Remove(li); }
            foreach (var li in lefts.ToList())
                if (rights.FirstOrDefault(ri => Rows[ri].Right!.Url == Rows[li].Left!.Url, -1) is var ri && ri >= 0) Join(li, ri, "≃");
            foreach (var (li, ri) in lefts.ToList().Zip(rights.ToList())) Join(li, ri, "≠");
            var kept = Rows.Where((_, i) => !gone.Contains(i)).ToList();
            Rows.Clear(); Rows.AddRange(kept);
        }

        /// <summary>
        /// Shows unpaired left items and unpaired right items of one stretch side by side instead of each facing a blank row: each left tab (inside a group) or group takes the next
        /// right item of the same kind (a tab row is "≠", a group pairs like any other and is compared), the rest keep their blank rows.
        /// </summary>
        private void Fill(List<SessionItem> lefts, List<SessionItem> rights, int depth, SessionItemKind parent)
        {
            var next = 0;
            foreach (var l in lefts)
            {
                var j = l.Kind == SessionItemKind.Window || l.Kind == SessionItemKind.Tab && parent == SessionItemKind.Window ? -1 :   // loose tabs of a window are matched by Merge, in row order, together with those of its groups
                     rights.FindIndex(next, r => r.Kind == l.Kind);
                if (j < 0) { Alone(l, true, depth); continue; }
                for (; next < j; next++) Alone(rights[next], false, depth);
                var r = rights[next++];
                if (l.Kind == SessionItemKind.Tab) Rows.Add(new(l, r, depth, "≠")); else Pair(l, r, depth);
            }
            for (; next < rights.Count; next++) Alone(rights[next], false, depth);
        }

        private void Alone(SessionItem item, bool onLeft, int depth)
        {
            var sign = onLeft ? "◀" : "▶";   // a row without a facing partner, even when its address sits elsewhere on the other side
            Rows.Add(onLeft ? new(item, null, depth, sign) : new(null, item, depth, sign));
            if (!includeCollapsed && !item.IsExpanded) return;
            foreach (var child in item.Children) Alone(child, onLeft, depth + 1);
        }

        /// <summary>Pairs the children of two paired parents: by hand first, then tabs by address, groups by title and then by content, windows by content and then by position.</summary>
        private Dictionary<SessionItem, SessionItem> Pairs(List<SessionItem> lefts, List<SessionItem> rights)
        {
            var map = new Dictionary<SessionItem, SessionItem>();
            var used = new HashSet<SessionItem>();
            bool Free(SessionItem n) => !live.Contains(n.PairId) && !used.Contains(n);
            void Take(SessionItem l, Func<SessionItem, bool> fits)
            {
                if (map.ContainsKey(l)) return;
                var r = rights.FirstOrDefault(x => x.Kind == l.Kind && !used.Contains(x) && fits(x));
                if (r is not null) { map[l] = r; used.Add(r); }
            }
            foreach (var l in lefts.Where(l => live.Contains(l.PairId))) Take(l, r => r.PairId == l.PairId);
            foreach (var l in lefts.Where(l => Free(l) && l.Kind != SessionItemKind.Window))
                Take(l, r => Free(r) && (l.Kind == SessionItemKind.Tab ? l.Url == r.Url : l.Kind == SessionItemKind.Group && l.Title == r.Title));
            foreach (var l in lefts.Where(l => l.Kind == SessionItemKind.Group && Free(l) && !map.ContainsKey(l)))
                Take(l, r => Free(r) && Urls(l).SequenceEqual(Urls(r)));
            foreach (var l in lefts.Where(l => l.Kind == SessionItemKind.Group && Free(l) && !map.ContainsKey(l)))   // one holds every address of the other
                Take(l, r => Free(r) && (Holds(l, r) || Holds(r, l)));
            // windows: by content first (=, then ≡, then ≅), and what is left only when both sit at the same position
            Func<SessionItem, SessionItem, bool>[] byContent =
            [
                (l, r) => Signature(l, true) == Signature(r, true),
                (l, r) => Signature(l, false) == Signature(r, false),
                (l, r) => Urls(l).SequenceEqual(Urls(r)),
                (l, r) => lefts.IndexOf(l) == rights.IndexOf(r)
            ];
            foreach (var fits in byContent)
                foreach (var l in lefts.Where(l => l.Kind == SessionItemKind.Window && Free(l) && !map.ContainsKey(l)))
                    Take(l, r => Free(r) && fits(l, r));
            return map;
        }

        /// <summary>The mark of a tab: "=" the same tab in the paired window, "≃" the same address with another title, pin or group (still the same tab), "◀" or "▶" no partner in the paired window.</summary>
        private string Mark(SessionItem tab)
        {
            var onLeft = ReferenceEquals(tab.Root, model.Left);
            var window = tab.Up(SessionItemKind.Window);
            var other = window is not null && _partner.TryGetValue(window, out var w) ? w : null;
            var nth = window?.Tabs().TakeWhile(t => !ReferenceEquals(t, tab)).Count(t => t.Url == tab.Url) ?? 0;   // the second copy of an address pairs with the second copy
            var match = other?.Tabs().Where(t => t.Url == tab.Url).ElementAtOrDefault(nth);
            if (match is null) return onLeft ? "◀" : "▶";
            var (group, matchGroup) = (tab.Parent is { Kind: SessionItemKind.Group } g ? g : null, match.Parent is { Kind: SessionItemKind.Group } mg ? mg : null);
            var sameGroup = group is null ? matchGroup is null : matchGroup is not null && _partner.TryGetValue(group, out var p) && ReferenceEquals(p, matchGroup);
            return sameGroup && match.Title == tab.Title && match.Pinned == tab.Pinned ? "=" : "≃";
        }
    }

    // "≠" other addresses; "≅" same addresses, other arrangement (loose order, grouping, pins; the order inside a group does not count);
    // "≡" same arrangement (windows only; a group or session is "=" or "≠"), a name, colour or title differs; "=" nothing differs.
    private static string Compare(SessionItem l, SessionItem r)
    {
        if (!Urls(l).SequenceEqual(Urls(r))) return Holds(l, r) ? ">" : Holds(r, l) ? "<" : "≠";   // ">" the left side has all of the right side's addresses and more
        if (l.Kind == SessionItemKind.Group) return "=";   // same addresses: the group's own name and colour do not count; "≡" and "≅" are for windows only
        if (l.Kind != SessionItemKind.Window) return Signature(l, true) == Signature(r, true) ? "=" : "≠";
        if (Signature(l, false) != Signature(r, false)) return "≅";
        return Signature(l, true) == Signature(r, true) ? "=" : "≡";
    }

    /// <summary>Whether <paramref name="a"/> holds every address of <paramref name="b"/> (each as often as in b) and at least one more; b is not empty.</summary>
    private static bool Holds(SessionItem a, SessionItem b)
    {
        var have = a.Tabs().GroupBy(t => t.Url).ToDictionary(g => g.Key, g => g.Count());
        var need = b.Tabs().GroupBy(t => t.Url).ToList();
        return need.Count > 0 && a.Tabs().Count() > b.Tabs().Count() && need.All(g => have.GetValueOrDefault(g.Key) >= g.Count());
    }

    private static IEnumerable<string> Urls(SessionItem n) => n.Tabs().Select(t => t.Url).Order(StringComparer.Ordinal);

    private static string Signature(SessionItem n, bool labels)
    {
        var parts = n.Children.Select(c => Signature(c, labels));
        return n.Kind switch
        {
            SessionItemKind.Tab => $"{n.Url}|{n.Pinned}" + (labels ? $"|{n.Title}" : ""),
            SessionItemKind.Group => $"[{(labels ? $"{n.Title}|{n.Color}:" : "")}{string.Join(",", parts.Order(StringComparer.Ordinal))}]",
            SessionItemKind.Session => string.Join(";", parts.Order(StringComparer.Ordinal)),
            _ => $"W({string.Join(",", parts)})"
        };
    }
}
