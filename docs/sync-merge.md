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
  = Same), Expand/Collapse, Swap, Refresh, Align/Unpair/Clear alignment. **Compare bookmarks…** opens the Bookmarks window for two Bookmarks components;
  **Compare component…** opens the Component window for two components of the same kind (Settings, Extensions, Sessions, Tab Manager Plus, Passwords).
- **Bookmarks window.** The main folders (Bookmarks bar, Other bookmarks, Mobile bookmarks) side by side, folders first and then bookmarks, each by name.
  Folders pair by name and bookmarks by address; a bookmark with another title differs. See [Copying bookmarks](#copying-bookmarks).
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

Pick rows with a click (Ctrl+click for several; picking a folder picks everything inside it), then:

- **Copy** (right-click, Ctrl+C) or **Cut** (Ctrl+X, a move), then click the destination folder, an empty row or a bookmark on the other side, or press
  **New folder in Other bookmarks**, which puts them in a new folder named `<where from> · N folders · M links`.
- **Drag and drop** between the trees does the same: Copy by default, **Shift** moves. A drop that is not possible says why in the status line.
- **Delete** marks the picked rows of a writable side to be removed on Apply.

The result shows in the tree at once, marked `to be added` / `to be removed`, but stays **pending**: **Undo pending changes** takes it back, **Abort** closes
without writing. One side receives per Apply. A bookmark that is already in the target folder with the same address is not added twice; folders with the same
name are merged into. Moving and deleting need the source side to be writable, and the removals run as a **second Apply** after the copy was written, so a
failed copy never loses the original.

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
  and, on request, an **exact rollback** (**Undo this copy…**) from the safety backup. **Done** keeps the safety backup, **Delete safety backup and finish** removes
  it. The merged Bookmarks file is the target's own JSON edited in place (unknown fields such as `sync_metadata` stay, new nodes get unused ids, fresh
  GUIDs and the merge time) with the stale `checksum` field dropped, which Brave recomputes. Linux uses the guarded restore session; Windows compiles
  the same code but was not run natively.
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
| UI | `CompareWindowViewModel`, `AlignedTreesViewModel`, `BookmarksCompareViewModel`, `LeafCompareViewModel`, `ApplyingCompareViewModel`, windows and `OperationPanel` |
| Executable | `src/SyncMerge` (the stand-alone window) |

## Tests

`tests/Backup.Tests/Compare`, `tests/UI.Tests/Compare`, `tests/Linux.Tests/SettingsCopySessionTests.cs` and `BraveBookmarksMergeSessionTests.cs`.
`dotnet run --project tests/Manual/SyncMergeSmoke` opens the real window on a temporary copy of the sample data, runs every behaviour above and rewrites
the screenshots in `docs/screenshots/` (Debug builds only; see `AGENTS.md`).
