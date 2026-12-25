# Sync & Merge

Compares two Brave data sources side by side and copies chosen data from one to the other, offline. It opens from the sidebar (**Sync & Merge**) or on its
own: `dotnet run --project src/SyncMerge` (Debug builds also offer the sample data of `tests/Fixtures/SampleBrave`, see its README). How the two trees line up
is in [sync-merge-alignment.md](sync-merge-alignment.md).

## Safety rules

- **Working copies.** Every source is copied into a private, owner-only working area (`CompareWorkspace`) when it is chosen. Comparing, picking and merging
  run on the copies; closing the window deletes them, and the next start removes leftovers of a killed run. Reading never changes a source.
- **Nothing is written before Apply**, and Apply writes only the one receiving side. An installed profile is written through the restore engine
  (below). A backup or an export folder gets a new file ([write-back](#write-back-into-a-backup-or-an-export-folder)).
- **Changed since compared.** Apply refuses, and writes nothing, when the target changed after the comparison (the live file's SHA-256, or the backup's or
  export's file digest, no longer matches the working copy). Close the window and compare again.
- **Passwords are never read as values.** The Passwords view lists sites and user names only; secrets, keys and cookies are never read, shown or logged.
- No network, no new package and no code of a diff tool (the alignment rules follow the behaviour of Beyond Compare, WinMerge, Meld and KDiff3 only).

## Sources

Each side is one root:

| Root | Offered as | Notes |
|---|---|---|
| Installed Brave | a whole installation (all its profiles) | A single profile cannot be the root; pair two profiles of different names by hand (**Align selected**). |
| Backup | **Backup…**, a `.bravebackup` file | An encrypted backup needs its password in the box first (used once, then cleared). A wrong password or an invalid file gives a message without file content. |
| Export folder | **Folder…**, a folder of exports made by this app | Only `Bookmarks.json` is read (shown as one profile named after the folder). The other export files are not compare inputs. |

## Windows

![Main window](screenshots/sync-merge-window.png)

- **Main window.** Installations, profiles and components side by side with a sign per row (`=` same, `≠` differs, `?` not compared). Filters (All, ≠ Diffs,
  = Same), Expand/Collapse, Swap, Refresh, Align/Unpair/Clear alignment. **Compare…** (or a double left-click on the sign between two facing rows, or Enter while the pair is highlighted; a single click on the sign highlights both rows; it reads the installed profiles' bookmarks again) works on the same component selected on both sides, once their
  profiles face each other (matched by name, or aligned by hand): Bookmarks open the Bookmarks window, the others (Settings, Extensions, Sessions, Tab Manager Plus, Passwords) the Component window.
- **Sessions window.** The two sessions (windows, tab groups, tabs; pinned tabs first) lined up like the Bookmarks window: windows pair by position, groups by
  title and tabs by address; what the other side lacks faces a blank row, except that unpaired tabs (and groups) of paired windows or groups share rows with the unpaired ones of the other side (a tab row is `≠`) so the blank rows are filled from the top; inside a paired window, tabs still alone on both sides also share a row whatever their group or pin (same address `≃`, otherwise `≠`), and the sign sits in the middle column (`=` same; on windows: `≡` same addresses arranged the same way, only a group name, colour or tab title differs; `≅` same addresses arranged differently (loose order, grouping, pins; the order inside a group does not count); `>`/`<` one side holds all of the other side's addresses and more (the sign points to the side with more: `>` left); `≠` differs; on tabs: `≃` same address with another title, pin or group, still the same tab; `◀`/`▶` only on that side). Windows pair by content (same tabs and arrangement first, then same addresses) and then by position, among those not aligned by hand; a group is `=` when it holds the same addresses, whatever its name and colour; groups pair by title, then by identical content, then when one holds every address of the other. Tab marks compare inside the paired window only (a tab met in another order, such as swapped pins, still faces its twin and shows `=`; a small subscript beside the pin icon is the tab's place among the window's pinned tabs), so aligning by hand re-evaluates every sign. It only moves data between the two sessions and removes it, because everything else (reordering, pinning, grouping) is done in
  the browser: **Copy/Move to other side** (right-click menu; the copy lands on the facing row), **Merge to right/left** (one session, or one window or group that is aligned with one on the other side; hidden otherwise: a window merges into its aligned window and a group into its aligned group, which keeps its name and colour; tabs with the same address are absorbed, every other tab or group moves into the target at its end, merging a session also moves its windows with no partner over whole and keeps the windows in the order the rows showed them; the merged source items are gone, one undo step), **Remove** (tab, group, window or the whole session); the toolbar has Undo, Redo (Ctrl+Z/Y) and Discard changes. **Drag and drop** (left button, drop on any row; green outline = allowed, red = refused): tabs go into a window or group or after a tab, groups into a window, windows to the other side. Dropped on a blank row, the items take that row's place (a window at its row position among the windows, a tab or group in the window or group facing the row's container, at that row; a new window when nothing faces it, placed at the row position among the windows, not at the end). Dragging always moves (use Copy to other side to copy); reordering windows in one session is refused. A group
  travels with its tabs; a window or group pasted on a session becomes a new window. Pasting into the session it came from is refused. Changes are a working copy
  in memory and are **not written to Brave**: the native session format is undocumented (rules 11-12), so a write path needs a research note and fixture first.
  Right-click **Align with the selected item on the other side** pairs the one window (or group) picked on each side by hand (🔗 in the sign column); a group can be aligned only with a group of the facing window, so align the windows first. **Unpair** frees
  a hand pair, **Clear alignment** all of them; automatic pairs cannot be unpaired. `tests/Manual/SessionsMockup` opens this same window on made-up sessions covering every component and case (`dotnet run --project tests/Manual/SessionsMockup`).
- **Bookmarks window.** The main folders (Bookmarks bar, Other bookmarks, Mobile bookmarks) side by side, folders first and then bookmarks, each by name.
  Folders pair by name and bookmarks by address; a bookmark with another title differs. See [Copying bookmarks](#copying-bookmarks).
- **Sources.** A source (installation, backup or export folder) is on one side only: the other list shows it greyed out, and picking the same file or folder with
  **Backup…** / **Folder…** is refused. Two profiles of one installation therefore cannot be compared with each other here.
- **Scrolling.** In all three windows both panes scroll up and down together. Each pane has its own bar under it for long names and addresses; a sideways
  swipe or Shift+wheel works too. Clicking or dragging a row never moves the view sideways.
- **Component window.** The items of one component, aligned the same way. Settings can be copied, the other components are compare-only
  ([why](#what-can-be-copied)).

![Bookmarks window](screenshots/bookmarks-compare-window.png)
The Bookmarks window opens with the main folders collapsed ([screenshot](screenshots/bookmarks-compare-collapsed.png)). The Settings window:

![Settings window](screenshots/settings-compare-window.png)

## What a component comparison shows

| Component | Items (pair by) | Read from an installed profile | Read from a backup |
|---|---|---|---|
| Bookmarks | folders (name), bookmarks (address) | the `Bookmarks` file, while Brave runs too | the archived native `Bookmarks` file; an export folder: `Bookmarks.json` |
| Settings | the seven backed-up settings (key); "not set" when absent | `Preferences`, while Brave runs too | the archived settings payload |
| Extensions | one per extension (id), with its highest version | the profile's extension list | the archived inventory |
| Sessions | windows (position) and their tabs (address, title, pinned) | the newest persisted `Sessions/Session_<n>` file | the archived portable session |
| Tab Manager Plus | saved windows (name) and their tabs | **Brave must be closed**, else the row says "close Brave to read" and shows `?` | the archived saved windows |
| Passwords | sites and their user names | **Brave must be closed**, as above | a protected archive only; a CSV or raw-file archive shows "kept as CSV: not compared" or "kept as raw files: not compared" |

A component that cannot be read shows a short reason in its row and `?`; nothing from the failed file is shown. Files over 64 MB are not staged.

## Copying bookmarks

Click a row to highlight it; **Ctrl+click** picks rows (the outline), several at a time, and picking a folder picks everything inside it; picking its rows one by one never picks the folder itself.
**Select content** (right-click a folder) picks what is inside and opens the folder; on a folder that is already picked the item reads **Clear selection**
and unpicks it. Above each tree a count shows what is picked there: folders (with everything inside) and URLs outside the picked folders. Each folder row that holds picks says so at the right edge of the visible tree (it does not scroll sideways, so the counts stand under the total) (the same text; "picked" when the folder itself is picked, "content picked" when all of what is inside it is), and so do its parent folders. Clicking outside the table (also its scroll bars) clears the highlight,
Ctrl+click outside it clears the picks. An action means the picked rows; a row that is right-clicked or dragged without being picked is acted on alone. Then:

- **Copy** (right-click, Ctrl+C) goes to the **other side**: click the destination folder, an empty row or a bookmark there, or press
  **New folder in Other bookmarks**, which puts them in a new folder named `<where from> · N folders · M links`.
- **Cut** (right-click, Ctrl+X) greys the rows out until they are pasted, on **either side**: right-click the destination and choose **Paste**, or select it and
  press Ctrl+V; a plain click completes it only on the other side. Esc cancels.
- **Drag** with the left button moves, within a tree or to the other one; use Copy to keep the original. Over a folder the pointer
  turns into an arrow with a folder, over a place that refuses the drop into the "not allowed" sign.
- **Remove** (right-click, Del) takes rows out of a writable side.
- **Move from right / Move from left** and **Copy from right / Copy from left** (right-click a blank row; the menu holds only these) move or copy the folder or bookmark, with all its content, that faces the blank row on the other side to that place; it needs the other side to be writable.

The right-click menu always opens; what cannot be done is greyed out and the status line says why. Dropping or pasting what the destination already has (a
bookmark with that address, or a folder of that name with all of that content) changes nothing and adds no undo step: the existing row gets a ditto mark
`〃`, and a drag shows `〃` at the pointer before release. Picking a whole main folder and putting it into the same main folder of the other side means its
content.

The trees show the result at once, as the files will be after Apply (also while Brave is running): moved and removed rows leave their place, and new or
moved ones are noted `to be added` / `moved`. It all stays **pending**: **Ctrl+Z** / **Ctrl+Y** (**Undo** / **Redo**)
step back and forth (aligning, unpairing and clearing the alignment are steps too; a change that leaves the trees as an Undo or Redo would, such as moving
something back, is that Undo or Redo and adds nothing to the history), **Discard changes** drops everything and the undo history, **Abort** closes without writing. Copies, removals and moves within a side can
affect both sides. What was moved can be moved back, in either direction. Folders closed where they came from arrive closed. Folders with the same name are merged into. Moving and removing need that side to be
writable.

**Apply** writes every side with pending changes in one step, each file once. The side items were moved from is written last,
so a failed copy never loses the original. When each side would give up items the other does not have yet, Apply is refused (the hint says so):
undo the moves in one direction, Apply, and move the rest in a new comparison. A write into a backup or an export folder ends the editing in this window.

Folders facing each other open and close together. Between two installed browsers, **Mobile bookmarks** is shown only when one of them has bookmarks in it.

## Settings

Pick one or more of the seven settings and copy them to the other side. The target keeps its own values for everything else: the new
`Preferences` (or the backup's settings payload) is the target's own seven settings with the chosen ones replaced; a setting the source does not have is
removed from the target. The rest of `Preferences` is never touched. On a platform where Brave protects most settings (Windows, macOS) only the two
`bookmark_bar.*` settings can be copied into an installed profile; a setting stored in `Secure Preferences` is refused instead of written.

## What can be copied

| Component | Into an installed profile | Into a backup | Into an export folder |
|---|---|---|---|
| Bookmarks | yes | yes | yes (`Bookmarks.json`) |
| Settings | yes | yes | not an export |
| Extensions, Sessions, Tab Manager Plus, Passwords | compare only | compare only | not an export |

The compare-only components have writers that need the Restore tab's destination checks (same product and version, extension registration, passwords
verification); use **Backup** and **Restore** for them.

## Apply

- **Installed profile** (`RestoreOperation`, category `bookmarks-merge` or `settings-copy`): Brave must be stopped; an automatic safety backup of the file
  is made and verified first (plain framing, in an app-managed folder only the user can read); then the journal, the verified write (file permissions kept)
  and, on request, an **exact rollback** (**Undo this copy…** in the Settings window) from the safety backup. **Done** keeps the safety backup, **Delete safety backup and finish** removes
  it. A profile's `EncryptedBookmarks2` (Brave's encrypted copy of its bookmarks) is deleted in the same transaction and comes back with a rollback: Brave Nightly 160
  loads that copy and throws a newer plain `Bookmarks` file away at the next start (measured), and rewrites the copy itself when it is missing. `.bak` files are left alone.
  it. The merged Bookmarks file is the target's own JSON edited in place (unknown fields such as `sync_metadata` stay, new nodes get unused ids, fresh
  GUIDs and the merge time) with the stale `checksum` field dropped, which Brave recomputes. Linux uses the guarded restore session; Windows compiles
  the same code but was not run natively.
  Only the installation that receives the write has to be stopped; another Brave (Beta, Nightly, Origin) that is open does not block it. A Brave counts as
  running the way Chromium itself decides it: its user-data directory is locked (`SingletonLock` on Linux, `lockfile` on Windows). In the bookmarks window,
  if the target's Brave is open, **Apply** asks first. After **Close Brave, apply and reopen** it asks Brave to close the way a user does (SIGTERM on Linux,
  `CloseMainWindow` on Windows; it is never killed, and after 30 s without closing nothing is written), writes, and starts Brave again at once
  (`--restore-last-session`) as an independent process (its own session on Linux), so closing BraveBackup never closes it. It waits until the Brave process itself
  has ended, not only its lock, because Brave saves its bookmarks one last time while exiting and that save would overwrite the write. In the Bookmarks window one **Apply** writes every pending side: each open Brave that gives or receives bookmarks is closed first (all together, after asking), the sides are written one after the other (the side that gives up items last, so a failure never loses items), then every closed Brave is opened again. A finished write shows no **Done** / **Delete safety backup and finish**; its safety backup (made only for the profiles that are written) is kept, the trees show the files as written, and **Undo last apply** writes the files from before the Apply back (a new guarded write with its own safety backup, `EncryptedBookmarks2` removed again, since the engine's exact rollback refuses once Brave has run on the written files; it closes and reopens the Braves the same way). **Done** only appears after a failed write. **Cancel** leaves Brave open and writes nothing.
  Writing into a Brave that stays open is never done: Brave would overwrite the file with its own copy when it closes.
  When a write finishes (or is rolled back) the bookmarks window re-reads the written profile's file: the trees show what it holds now and the pending changes are cleared.
  Temporary folders (`BraveBackup-compare-*` working copies, `BraveBackup-merge-*` frozen write sources) are deleted when their window or write ends, any left are deleted when the application exits, and those of a killed run at the next start. The safety backups are not temporary and are kept.
- **Backup or export folder.** See below. The window then shows the result and can only be closed.

### Write-back into a backup or an export folder

No Brave file is touched. A new file is written next to the old one, validated completely (for a backup: `BackupArchive.Validate` of the whole new
archive, encrypted again with the same password when it was encrypted), and swapped in with `File.Replace`; the previous file stays as
`<name>.previous` (one rolling generation). The destination must pass the same guard as exports (never inside browser data). An encrypted backup asks for
its password again at Apply (never kept). Only a category the backup already holds is replaced (Bookmarks, Settings), so the archive format and its
version do not change; everything else in the archive is copied byte for byte. Wrong password, changed file, or a failed check: nothing is replaced.

## Verified, and not

- Real Brave 154 (headless, scratch profile): a Bookmarks file merged by this code, without a checksum, loaded and `chrome.bookmarks.getTree` reported the
  added bookmark and the new folder in the right places. The Settings writer is the one of the Restore tab ([restore-settings-engine.md](restore-settings-engine.md)).
- Not verified: files that carry Chromium's checksum from a real browsing history (it is simply removed), Settings copy against a running real Brave
  profile, and everything on Windows.

## Code

| Project | Types |
|---|---|
| Backup (`Compare/`) | `ICompareSource`, `InstalledBraveSource`, `ArchiveSource`, `ExportFolderSource`, `CompareNode`, `NodeComparer`, `ComponentLeaves`, `LiveComponents`, `ArchiveReader`, `ArchiveComponents`, `BookmarksCopyPlan`, `SettingsCopyPlan`, `ArchiveWriteBack`, `ExportWriteBack`, `WriteBackTarget`, `SampleData` |
| Backup (`Restore/`) | `BraveFileWriteSession` (guarded live write), `BraveBookmarksMergeSession` |
| Platform | `CompareWorkspace` |
| UI | `CompareWindowViewModel`, `AlignedTreesViewModel`, `BookmarksCompareViewModel`, `LeafCompareViewModel`, `ApplyingCompareViewModel`, windows, `OperationPanel`, `LevelMargin` (tree indentation), `PickLabels` (pick counts on the folder rows), `DropCursors` (drag cursors) |
| Executable | `src/SyncMerge` (the stand-alone window) |

## Tests

`tests/Backup.Tests/Compare`, `tests/UI.Tests/Compare`, `tests/Linux.Tests/SettingsCopySessionTests.cs` and `BraveBookmarksMergeSessionTests.cs`.
`dotnet run --project tests/Manual/SyncMergeSmoke` opens the real window on a temporary copy of the sample data, runs every behaviour above and rewrites
the screenshots in `docs/screenshots/` (Debug builds only; see `AGENTS.md`).
