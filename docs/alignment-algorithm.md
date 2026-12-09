# Sync & Merge: how rows are aligned

The two trees are independent lists. **Align selected** lines up the two selected nodes (same kind and category, any profile) so they sit on the same row. The examples the user recorded with *Arrange by hand* (`docs/alignment-examples/`) are the specification; this page summarises what they show and how the code (`CompareWindowViewModel.Realign`) follows them.

## Rules (from the recorded examples)

1. **Switch places first.** A node moves up or down among its siblings until its row equals its partner's. The siblings it passes shift the other way (insert, not swap). No blank rows. The right node is tried first, then the left; if neither can reach the other's row, both go to the highest row they can both reach.
2. **Blank rows are the fallback.** When no reordering brings the rows together (for example two single children of different profiles), blank rows go above the node that sits higher, inside its parent's children. Parents are never pulled along.
3. **Alignments accumulate** and are applied oldest first on the original order; a move that would break an earlier alignment is not used. Aligning parents later does not clear aligned children (example 3), and a node has one partner (aligning it again replaces the old one). An earlier alignment that cannot be kept next to the newest one is dropped and the status bar says so.
4. **Display only.** Reordering and blank rows change what is shown, never the data. Clear alignment restores the original order.

## What the reference tools do (research, behaviour only; no code copied)

| Tool | Row model | Order | Manual alignment |
|------|-----------|-------|------------------|
| Beyond Compare | one row per left/right pair; unmatched items get a blank on the other side | folders first, then files, each by name | **Align With** (or *Alignment Override*): pairs two items; only within the same tree level, never a file with a folder; alignment happens *before* comparing, so aligned items are compared with each other |
| WinMerge (`DirScan.cpp`) | two-pointer merge of two sorted lists per folder: equal names share a row (`BOTH`), others are `FIRST`/`SECOND` only | directories before files, each sorted by name | none |
| Meld (`dirdiff.py`) | names grouped across panes into one row; missing side is an empty slot | directories before files, sorted by name | none |
| KDiff3 (`DirectoryMergeWindow`) | map keyed by relative path; one entry per path across the sides | sorted by path components | none |

So the references align **automatically by name within the same parent**, with folders and files never paired; only Beyond Compare lets the user override that, and only within one tree level. This app goes further than any of them: the user can pair nodes of *different* parents (cross alignment), which the examples show is done by switching places and, as a last resort, blank rows.

Not adopted: sorting by name. The recorded examples keep the natural order (Bookmarks, Sessions, Passwords, Settings, …), so only the user's alignments reorder rows.
