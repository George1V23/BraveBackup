# Sync & Merge: how the two trees are aligned

Sync & Merge lines the two sides up the way the folder compare of Beyond Compare, WinMerge, Meld and KDiff3 does (behaviour only; no code was copied from those GPL tools).

## Automatic alignment (by name)

Below a pair of folders (installations, profiles) the children of the two sides are paired:

- **By name** (`CompareNode.Key`, case-insensitive). A folder only pairs with a folder, a component only with a component of the same name.
- **Order:** folders first, then components, each by name (Beyond Compare, WinMerge and Meld order rows this way).
- **One row per pair.** Paired rows face each other; a node with no partner faces a blank placeholder as tall as the node's visible subtree, so rows stay level (WinMerge and Meld show an empty slot, Beyond Compare an orphan row).
- **Signs between the trees:** `=` same, `≠` differs, `?` not compared yet (Beyond Compare's centre column). Rows paired by hand get `⇄`.
- Expanding or collapsing a row does the same to the row facing it; placeholders resize.
- The filters (All / Diffs / Same) hide rows on both sides together and keep the path to a match.
- Two roots of the same kind (two installations) are compared with each other whatever their names.

## Pairing by hand (Beyond Compare's "Align With")

Select one node on each side and press **Align selected**. Allowed only when both nodes are the same kind (and, for components, the same category) **and sit at the same level of one folder pair**, i.e. their parents already face each other. This is Beyond Compare's rule: "Align With only works within the same tree level" and never pairs a file with a folder. To compare two profiles with different names (for example `Default` against `Profile 2`), pair the profiles; their children then match by name, and two components under them can be opened side by side (**Compare bookmarks…**). Components of profiles that are not paired are refused: pair the parents first.

A node has one partner. **Unpair** returns the selected nodes to name matching; **Clear alignment** removes every manual pairing. Pairing happens before comparing, so paired nodes are compared with each other.

The pairing only changes what is shown; the working copies and the real data are untouched.

## Code

`NodeComparer` (Backup) does the pairing and ordering; `CompareWindowViewModel.BuildPair/BuildSolo` builds both item trees with placeholders; `AlignmentMarks` draws the signs.

## Bookmarks window

**Compare bookmarks…** opens the same two aligned trees on the bookmarks of two Bookmarks components (`BookmarkTree`): the main folders (Bookmarks bar, Other bookmarks, Mobile bookmarks) side by side and collapsed; opening a folder shows its subfolders first and then its bookmarks, each by name. Folders pair by name, bookmarks by address; a bookmark whose title differs is a difference, one with no partner faces a blank placeholder. Select a folder or bookmark on one side and a folder (or an empty row) on the other and use **Copy selected to the right/left side**: the copy shows in the tree at once but stays pending (**Undo pending copies** takes it back). **Apply** writes into the receiving live profile (see `docs/sync-merge.md`), **Abort** closes without writing.

## Backup and export roots (read-only)

- A `.bravebackup` file opens through `ArchiveSource`: its profiles become Profile nodes and only the bookmarks are copied to the working area; other components are listed as "in backup" without a comparison. An encrypted backup needs the password box filled first; errors never include the file's content or the password.
- An export folder opens through `ExportFolderSource`. It reads `Bookmarks.json` (this app's own portable `BackupModel`) and converts it in memory to the Chromium bookmarks layout (`Bookmarks bar`/`Other bookmarks`/`Mobile bookmarks` → `bookmark_bar`/`other`/`synced`). `Bookmarks.html` and other export types are not read yet. The folder shows as one profile named after it, to be paired by hand with an installed profile.
- Both roots are read-only until plan Task 7 (write-back).
