# Sync & Merge as a two-pane tree compare (design)

Status: **approved by the user 2026-12-01** (working-copy principle added the same day). Supersedes the page-style Sync & Merge of [sync-merge.md](../../sync-merge.md) once built; the bookmark compare and merge code stays and is reused.

## Intent

The user wants to put two Brave sources side by side, shown as hierarchical trees, the way Beyond Compare's Folder Compare does (see the two reference screenshots in the 2026-12-01 conversation), and move data between them. Drilling into a differing node opens a deeper comparison; drilling into a differing leaf opens a Text Compare-style view of that component's data.

## Goals

- A separate **Sync & Merge window** opened by the sidebar button (replaces the current page).
- Two panes. Each pane's root is chosen by the user from: an installed Brave, a `.bravebackup` (encrypted, asks for the password), an unencrypted backup archive, or a folder of component exports. A profile may also be a root, or a child of an installation root.
- Tree: Installation → Profile → components (Bookmarks, Sessions, Passwords, Settings, Extensions, Tab Manager Plus). Rows of both sides are aligned; a status column shows `=`, `≠`, only-left, only-right.
- Copy left→right and right→left for a differing or one-sided node or leaf, as an edit of the working copy until the user approves. Inspect: double-click opens the next level (node) or the component compare window (leaf).
- **Working copies (user requirement, 2026-12-01):** when an installation, profile or component is added to a comparison, the app copies its data into a private, app-managed working area. Browsing, comparing, choosing and merging all run against those copies. Aborting or closing the window deletes the copies and nothing real has changed. Only when the user approves the merge are the results written to the real Brave profile, backup file or export, through the safeguarded write path.
- Reuse what exists first: installation discovery, `BraveArchiveInspection`, `BraveBookmarksCompare`/`BraveBookmarksMerge`, `BraveBookmarksMergeSession`, `RestoreOperation` (automatic safety backup, rollback), the archive and Brave readers.

## Non-goals and anti-goals

- No copying of code from Meld, KDiff3, WinMerge, Diffuse or DiffMerge (GPL). Only behaviors (aligned rows, difference sections, colors) are borrowed; the diff algorithm is our own.
- No new NuGet package.
- No deletions propagated and no history-based three-way merge (unchanged from F4).
- A copy that silently writes to a live profile, runs with Brave open, or skips the safety backup is a failure even if it "works".
- Passwords never shown or written in plaintext (rule 10).

## Constraints

- AGENTS.md rules 6 to 10 and 13 to 16 bind. Writes go through the restore engine: Brave closed, verified automatic safety backup, journal, exact rollback.
- **Working-copy rules:** the working area is owner-only (0700/0600), outside every Brave profile, and removed on abort, on close and on the next start if left over. Copies are read-only snapshots of the source (SQLite data via the existing snapshot images, not by copying files a browser holds open without care). Passwords are copied only in their protected form, never as plaintext, and removed with the rest. Compare and staging need no stopped browser; the final write does.
- **Approval write-back:** on approval the real target is checked against the snapshot it was copied from (SHA-256, as the current merge does) and refused if it changed. A live profile is written through the restore engine (Brave closed, verified automatic safety backup, journal, exact rollback). A backup archive or export folder is written by producing the new file next to the old one, verifying it, then replacing the old one; the original is kept until the user deletes it. An encrypted backup needs its password again at that point. No backup format version changes (rule 15); a new archive is written with the existing writer.
- Layering: tree model and component readers in Backup, coordination in Application, no Brave formats or OS APIs in UI.
- **Tests are deferred for this feature** until the user finishes the review at the end of implementation (user decision 2026-12-01). They are still required before the feature is called done (rule 13).
- Documentation of new classes is written with the code (project development rules).

## Approaches considered

1. **One aligned grid (chosen).** The merged tree is flattened into rows `{depth, expanded, left cell, status, right cell}`; one scroll area, one selection model, expand and collapse held in the row view model. Trade-off: we write the row template and keyboard handling ourselves.
2. Two Avalonia `TreeView`s kept in sync. Rejected: row alignment and scroll sync are fragile when one side lacks a node.
3. `TreeDataGrid` package. Rejected: new dependency (rule 14) and still two grids to sync.

## Design

### Model (Backup layer)

- `CompareSource` (abstract): `Describe()`, `Children(node)`, read-only. Implementations: `InstalledBraveSource`, `ArchiveSource` (reads through the existing archive inspection and category readers; password held in memory only), `ExportFolderSource` (scans a folder for the documented export file types), and a profile root.
- `CompareNode`: `Kind` (Installation, Profile, Component), `Name`, `Category?`, `Summary` (counts, size, modified) and `Children`.
- `NodeComparison`: pairs two `CompareNode` lists by name/identity (installations by type and channel, profiles by name, components by category) and yields `Same`, `Differs`, `OnlyLeft`, `OnlyRight`. A component's `Same` is decided by a cheap content digest, not by file timestamps.
- Leaf comparers, one per component, each producing the typed difference list its window shows. Bookmarks reuses `BraveBookmarksCompare`. The others (Settings key/value, Extensions list, Tab Manager Plus saved windows, Sessions window/tab list, Passwords site+username with values masked) are added one at a time with the user's review.

### Window (UI layer)

- `SyncMergeWindow` with a toolbar (Swap, Expand, Collapse, All / Diffs / Same filters, Refresh, Copy →, Copy ←), two root pickers with browse, the aligned grid, and a status bar with counts and messages. Colors follow the reference: differing rows highlighted, one-sided rows in a second color, same rows muted.
- `ComparisonRowViewModel` flattens the tree; filters hide rows by status. Double-click or Enter opens the child level or the leaf window.
- Leaf window: two panes with difference sections, next/previous section, per-section copy arrows, like screenshot 2. Bookmarks first.

### Copy

- A copy first edits the working copy; the diff window shows the pending result. **Apply** is a separate, explicit step that writes to the real targets. **Abort** discards everything. A copy is planned as a list of component operations, shown in a confirmation (what, from, to, that a safety backup will be made), then executed through `RestoreOperation`. Bookmarks: existing additive merge with per-conflict choices, in both directions (roles of source and target swap; the target must be live).
- Other components stay inspect-only (copy buttons disabled with the reason) until each gets a reviewed safe write path. The order of enabling is the user's call per review.

### Slices (each ends with something the user can review)

0. Working-area service (Backup/Platform): create, snapshot, hash, clean up; used by every slice below.
1. Window, source pickers for installed Brave and profile roots, tree model, aligned grid with status, expand/collapse, filters. No copy.
2. Bookmarks leaf compare window and copy both ways on top of the existing merge session.
3. Backup and archive roots (encrypted and plain), then export-folder roots; both read-only.
4. Read-only leaf compare for Settings, Extensions, Tab Manager Plus, Sessions, Passwords (masked).
5. Copy per component, enabled one at a time after review.
6. Tests, documentation pass, and `docs/sync-merge.md` rewritten.

## Left to the builder

Column set and widths, exact colors, keyboard shortcuts, how digests are computed per component, the export-folder file-type detection rules (documented before use, rule 11), and the window's persisted size and position.

## Open for later review

- Which components get copy first after Bookmarks.
- Write-back into backup archives and export folders (new file, verify, replace, keep original) is designed here but built after live-profile write-back; its exact UX is reviewed with that slice.
- Whether profile-as-root should allow comparing two profiles of the same installation in one window (assumed yes).
- Windows: compare views are cross-platform; copy follows the platform support of each component's writer.
