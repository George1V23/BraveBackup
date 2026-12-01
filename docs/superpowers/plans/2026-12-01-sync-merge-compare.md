# Sync & Merge two-pane tree compare Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A separate Sync & Merge window that compares two Brave sources as aligned trees, works on private working copies, and writes to real data only on the user's approval.

**Architecture:** Backup gains a `Compare` folder (source readers, node model, pairing); Platform gains a `CompareWorkspace` for owner-only working copies; the UI gets a window whose single aligned grid is a flattened list of row view models. Copies to live profiles reuse `BraveBookmarksMergeSession` and `RestoreOperation`.

**Tech Stack:** C# / .NET 10, Avalonia 12, CommunityToolkit.Mvvm 8.4, xunit. No new packages.

**Spec:** `docs/superpowers/specs/2026-12-01-sync-merge-compare-design.md`

## Global Constraints

- AGENTS.md rules 6–10, 13–16 bind; layers: UI → Application → Backup → Platform/Core. No Brave formats or OS APIs in UI. No DI container below the front ends.
- Compare, browse and merge run on **working copies**; real Brave/backup/export data changes only after the user presses Apply. Abort/close deletes all copies.
- Working area: owner-only (0700/0600), outside every Brave profile, cleaned on abort, close and next start. Passwords are staged only in protected form, never plaintext.
- Live-profile write-back goes through the restore engine (Brave closed, automatic safety backup, journal, rollback) and is refused if the live target's SHA-256 differs from the snapshot it was staged from.
- No code copied from GPL diff tools. No new NuGet package. No backup format version change.
- **Tests are deferred (user decision): no test steps until Task 9.** New classes get XML docs as they are written.
- Every existing test project must still build and pass at the end; the old `SyncMergeViewModel` tests are re-pointed or removed in Task 9, not before.

## Review Focus

- A live profile changes between staging and Apply → Apply refuses with "Compare again" and writes nothing (pinned in Task 4).
- Brave is running at Apply → blocked with the existing message, copies untouched (Task 4).
- A profile has no `Bookmarks` file, or a component is absent on one side → shown as only-left/only-right, no crash (Task 2).
- The app is killed mid-session → leftover working area is removed on next start (Task 1).
- Encrypted backup, wrong or missing password → content-free error, nothing staged (Task 5).

---

### Task 1: Working area

**Files:** Create `src/Platform/Files/CompareWorkspace.cs`.

**Interfaces:**
- Produces: `public sealed class CompareWorkspace : IDisposable` with `static CompareWorkspace Create()`, `string Root`, `StagedFile Stage(string sourcePath, string name)`, `StagedFile StageBytes(ReadOnlySpan<byte> bytes, string name)`, `static void CleanStale()`; `public sealed record StagedFile(string Path, string Sha256, long Length)`.

- [ ] **Step 1:** Implement `CompareWorkspace`. Root is `<temp>/BraveBackup-compare-<guid>` made with `BackupFileOperations.CreatePrivateDirectory`; files written with `CreatePrivateFile`; `Stage` refuses files over 64 MiB (the limit `SyncMergeViewModel` already uses) and hashes while copying; `Dispose` deletes the root, ignoring IO errors; `CleanStale` deletes `BraveBackup-compare-*` folders older than the current process start.
- [ ] **Step 2:** Call `CompareWorkspace.CleanStale()` once at startup in `src/UI/Program.cs` (before the Avalonia app starts).
- [ ] **Step 3:** `dotnet build`; expect 0 errors.
- [ ] **Step 4:** Commit `Compare: private working area`.

### Task 2: Node model, sources, pairing

**Files:** Create `src/Backup/Compare/CompareNode.cs`, `ICompareSource.cs`, `InstalledBraveSource.cs`, `NodeComparer.cs`.

**Interfaces:**
- Produces:
  - `enum CompareNodeKind { Installation, Profile, Component }`; `enum CompareStatus { Same, Differs, OnlyLeft, OnlyRight }`.
  - `sealed record CompareNode(CompareNodeKind Kind, string Key, string Name, string Summary, string? Digest, string? Category, IReadOnlyList<CompareNode> Children)`; `Key` is the pairing identity (installation `"<product>/<channel>"`, profile name, component category id); `Digest` is set for Component only.
  - `interface ICompareSource : IDisposable { string Title { get; } bool CanWrite { get; } CompareNode Root { get; } StagedFile? StageComponent(CompareNode component, string profileKey); }`.
  - `InstalledBraveSource(BraveAppInfo app, CompareWorkspace workspace)` and `InstalledBraveSource.ForProfile(BraveAppInfo app, BraveProfileInfo profile, CompareWorkspace workspace)`: built from `BraveProfileFinder.FindProfiles` and `BraveProfileCategoryAvailability`; `CanWrite` true. Component digest = SHA-256 of the staged copy; only Bookmarks is staged in this task, other categories appear as nodes with `Digest` from their staged file when readable and null otherwise.
  - `static class NodeComparer { static IReadOnlyList<PairedNode> Pair(CompareNode? left, CompareNode? right); }` with `record PairedNode(CompareNode? Left, CompareNode? Right, CompareStatus Status, IReadOnlyList<PairedNode> Children)`. Pairing is by `Key`; Component `Same` iff both digests are non-null and equal; a container is `Same` iff all children are `Same`.
- [ ] **Step 1:** Implement the four files as specified, missing `Bookmarks` file = absent component node (OnlyLeft/OnlyRight, no exception).
- [ ] **Step 2:** `dotnet build`; expect 0 errors. Commit `Compare: node model and installed-Brave source`.

### Task 3: The window, aligned grid, filters

**Files:** Create `src/UI/ViewModels/CompareWindowViewModel.cs`, `ComparisonRowViewModel.cs`, `src/UI/Views/SyncMergeWindow.axaml(.cs)`. Modify `src/UI/ViewModels/ShellViewModel.cs` (`ShowGlobalSyncMerge` opens the window; the page and `GlobalPage.SyncMerge` are removed), `src/UI/Views/MainWindow.axaml` (drop the `SyncMergeView` panel, keep the sidebar button, bound to the new command), `MainWindow.axaml.cs` (window opener callback like the existing dialog openers).

**Interfaces:**
- Consumes: `ICompareSource`, `NodeComparer.Pair`, `CompareWorkspace`.
- Produces: `CompareWindowViewModel(IReadOnlyList<BraveAppInfo> installations)` with `ObservableCollection<ComparisonRowViewModel> Rows`, `ICompareSource? Left/Right`, commands `SwapCommand`, `ExpandAllCommand`, `CollapseAllCommand`, `RefreshCommand`, `ShowAll/ShowDiffs/ShowSameCommand`, `SetLeft(ICompareSource?)`, `SetRight(ICompareSource?)`; `ComparisonRowViewModel` with `Depth`, `IsExpanded`, `HasChildren`, `LeftText`, `RightText`, `Status`, `StatusGlyph` (`=`, `≠`, `←`, `→`) and `Toggle()`. The VM owns one `CompareWorkspace`, disposed with the window.

- [ ] **Step 1:** Implement the VM: rebuild `Rows` from `NodeComparer.Pair` flattened depth-first honoring `IsExpanded` and the filter; keep expansion by `Key` path across refresh.
- [ ] **Step 2:** Implement `SyncMergeWindow`: toolbar (Swap, Expand, Collapse, All/Diffs/Same, Refresh), two root pickers (installed Brave list; Browse… disabled until Task 5), one `ListBox` of rows with three column groups (left | status | right), indent by `Depth`, chevron, status bar. Colors: differing rows tinted, one-sided rows a second tint, same rows muted (match the reference screenshot's hierarchy, not its colors).
- [ ] **Step 3:** Wire the sidebar button; the window is non-modal, one instance; navigation is gated while it has pending work (`IsBusyForNavigation` extended).
- [ ] **Step 4:** Run the app (`dotnet run --project src/UI`), open Sync & Merge with two installed Braves/profiles, confirm aligned rows, expand/collapse, filters, swap. Render with the smoke runner for a screenshot into `docs/screenshots/sync-merge-window.png`.
- [ ] **Step 5:** Commit `Sync & Merge: two-pane tree window (no copy yet)`.

### Task 4: Bookmarks leaf window and copy both ways

**Files:** Create `src/Backup/Compare/BookmarksCopyPlan.cs`, `src/UI/ViewModels/BookmarksCompareViewModel.cs`, `src/UI/Views/BookmarksCompareWindow.axaml(.cs)`. Modify `CompareWindowViewModel` (double-click on a Bookmarks component opens it; toolbar Copy →/← enabled when the target `CanWrite` and the component is Bookmarks).

**Interfaces:**
- Consumes: `BraveBookmarksCompare.Compare/Flatten`, `BraveBookmarksMerge.Merge`, `BraveBookmarksMergeSession.Create`, `RestoreOperation`, `StagedFile`.
- Produces: `BookmarksCopyPlan.Build(StagedFile from, StagedFile to) : (BookmarkComparison Comparison, ...)`; `BookmarksCopyPlan.Apply(BookmarksCopyPlan plan, BraveAppInfo app, BraveProfileInfo profile, string liveBookmarksPath, Func<BookmarkComparisonItem, BookmarkResolution?> choose, ...) : BraveProfileRestoreSession` which first re-hashes `liveBookmarksPath` and throws `InvalidOperationException("Changed since compared")` if it differs from `to.Sha256`.

- [ ] **Step 1:** Implement the leaf window like screenshot 2: two panes of bookmarks with difference rows, per-row resolution choice (reuse `MergeRow`/`ResolutionOption`), next/previous difference, **Apply** (explicit, runs the safety-backup flow through `RestoreOperation` exactly as the old page did) and **Abort** (discards the pending result).
- [ ] **Step 2:** Both directions: swapping from/to swaps which live profile is written; refuse if the written side `CanWrite` is false.
- [ ] **Step 3:** Manual check on a scratch profile with Brave closed: merge, undo via rollback, abort leaves files byte-identical (compare hashes).
- [ ] **Step 4:** Commit `Sync & Merge: bookmarks leaf compare and two-way copy`.

### Task 5: Backup, archive and export-folder roots (read-only)

**Files:** Create `src/Backup/Compare/ArchiveSource.cs`, `ExportFolderSource.cs`; document the export file types in `docs/sync-merge.md` before use (rule 11). Modify the window pickers (Browse… enabled).

**Interfaces:**
- Produces: `ArchiveSource.Open(string path, string? password, CompareWorkspace ws)` (uses `BraveArchiveInspection.Read` and the existing hash-checked category readers; password kept in memory only; wrong/missing password throws a content-free `InvalidDataException`); `ExportFolderSource.Open(string folder, CompareWorkspace ws)` recognizing only formats the app itself writes (bookmarks HTML, Tab Manager Plus sessions file, extensions list, password CSV listed but masked). Both `CanWrite == false` in this task.
- [ ] **Step 1:** Implement both; **Step 2:** open a plain and an encrypted backup and an export folder in the window, check tree shape; **Step 3:** commit `Sync & Merge: backup, archive and export-folder roots`.

### Task 6: Read-only leaf compare for the other components

**Files:** Create one comparer per component in `src/Backup/Compare/Leaves/` (`SettingsLeaf`, `ExtensionsLeaf`, `TabManagerPlusLeaf`, `SessionsLeaf`, `PasswordsLeaf`) and a generic `LeafCompareViewModel`/`LeafCompareWindow`.

**Interfaces:**
- Produces: `interface ILeafComparer { string Category { get; } LeafComparison Compare(StagedFile left, StagedFile right); }` and `record LeafComparison(IReadOnlyList<LeafRow> Rows)` with `LeafRow(string Left, string Right, CompareStatus Status)`. Passwords rows are `site + username` only, values masked; nothing plaintext reaches the UI or disk. Our own small diff (LCS over row keys), no GPL code.
- [ ] **Step 1:** Implement one leaf at a time, each followed by a build and a manual look; **Step 2:** commit per component.

### Task 7: Write-back into backups and export folders

**Files:** Create `src/Backup/Compare/ArchiveWriteBack.cs`, `ExportWriteBack.cs`; set `CanWrite` true for those sources.

**Interfaces:** `ArchiveWriteBack.Replace(ArchiveSource source, byte[] newContent, string? password)` writes the new archive next to the old one with the existing archive writer, validates it with `BackupArchive.Validate`, then replaces the old file keeping it as `<name>.previous`; `ExportWriteBack` does the same for single export files. Both refuse when the source file's SHA-256 changed since staging.
- [ ] **Step 1:** Implement and manually verify with a scratch archive; **Step 2:** commit. (Built only after Task 4 is reviewed, per the spec.)

### Task 8: Copy per component (review-gated)

For each component in the order the user chooses: add its writer path to the Apply step (live profile via the restore engine, backups/exports via Task 7), enable its Copy buttons, commit. No component is enabled without the user's review of its leaf window first.

### Task 9: Tests, documentation, cleanup

- [ ] **Step 1:** Backup tests for `CompareWorkspace`, `NodeComparer`, `BookmarksCopyPlan` (every Review Focus line above as a test); UI tests for `CompareWindowViewModel` flattening/filters and Apply/Abort leaving live files byte-identical on abort.
- [ ] **Step 2:** Re-point or remove `SyncMergeViewModelTests`; delete the old `SyncMergeView`/`SyncMergeViewModel` once nothing uses them.
- [ ] **Step 3:** Rewrite `docs/sync-merge.md`, update `docs/README.md`, `HANDOFF.md`; run `dotnet test` and the smoke runner (0 FAIL). Commit.
