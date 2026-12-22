# Sync & Merge: how the two trees are aligned

Sync & Merge lines the two sides up the way the folder compare of Beyond Compare, WinMerge, Meld and KDiff3 does (behaviour only; no code was copied from those GPL tools).

## Automatic alignment (by name)

Below a pair of folders (installations, profiles) the children of the two sides are paired:

- **By name** (`CompareNode.Key`, case-insensitive). A folder only pairs with a folder, a component only with a component of the same name.
- **Order:** folders first, then components and items, each by name with digit runs compared by value, upper and lower case alike (Beyond Compare, WinMerge and Meld order rows this way).
- **One row per pair.** Paired rows face each other; a node with no partner faces a blank placeholder as tall as the node's visible subtree, so rows stay level (WinMerge and Meld show an empty slot, Beyond Compare an orphan row).
- **Signs between the trees:** `=` same, `≠` differs, `?` not compared yet (Beyond Compare's centre column). Rows paired by hand show the same signs.
- Expanding or collapsing a row does the same to the row facing it; placeholders resize.
- The filters (All / Diffs / Same) hide rows on both sides together and keep the path to a match.
- Two roots of the same kind (two installations) are compared with each other whatever their names.

## Pairing by hand (Beyond Compare's "Align With")

Select one node on each side and press **Align selected**. Allowed only when both nodes are the same kind (and, for components, the same category) **and sit at the same level of one folder pair**, i.e. their parents already face each other. This is Beyond Compare's rule: "Align With only works within the same tree level" and never pairs a file with a folder. The **bookmarks window** also pairs folders of different levels: neither folder leaves its own parent. Blank filler rows are put in front of rows (as many as needed) until the two folders share a line; rows that only one side has stack, the left ones first. Pairs whose order is reversed on the two sides (for example a left folder paired with a right folder that sits below the right folder facing the left folder's neighbour) cannot all be level: the hand pairings win and the others stay paired by name but not on one line. The filler rows are recomputed on every expand and collapse (`AlignedTreesViewModel.Relayout`). A pair that cannot be placed is dropped with a status message. The two folders that the aligned ones used to face are paired with each other only for a same-level alignment; across levels they stay without a partner. Every row keeps its own open/closed state (by its place in its own tree) when it is aligned. After aligning, the selection is cleared. To compare two profiles with different names (for example `Default` against `Profile 2`), pair the profiles; their children then match by name, and two components under them can be compared (**Compare…**). Components of profiles that do not face each other cannot be compared: pair the profiles first.

A node has one partner. **Unpair** returns the selected nodes to name matching; **Clear alignment** removes every manual pairing and is available only when there is one. **Align selected** is unavailable for two rows that already face each other. Pairing happens before comparing, so paired nodes are compared with each other.

The pairing only changes what is shown; the working copies and the real data are untouched.

## Code

`NodeComparer` (Backup) does the pairing and ordering (digit runs sort by value, so `Session_9` comes before `Session_10`); `AlignedTreesViewModel` (UI) builds both item
trees with placeholders, the filters, the picks and the pairing by hand; `AlignmentMarks` draws the signs. The main window, the Bookmarks window
(`BookmarksCompareViewModel`) and the Component window (`LeafCompareViewModel`) are all `AlignedTreesViewModel`s and behave the same way.

## Bookmarks window and Component window

Both open the same two aligned trees on the content of two components: the Bookmarks window on the main folders (Bookmarks bar, Other bookmarks, Mobile
bookmarks) side by side and collapsed, with folders first and then bookmarks, each by name; the Component window on the items of Settings, Extensions,
Sessions, Tab Manager Plus or Passwords (see [sync-merge.md](sync-merge.md)). Folders and windows pair by name, bookmarks and tabs by address, settings by key,
extensions by id; an item with a different value is a difference and one with no partner faces a blank placeholder. Aligning two folders by hand leaves both
closed. Copying, moving, deleting and Apply are described in [sync-merge.md](sync-merge.md).

## Roots

- A `.bravebackup` file opens through `ArchiveSource`: its profiles become Profile nodes and every component it holds is listed, Bookmarks and Settings with
  a working copy and the other components as items that can be compared. An encrypted backup needs the password box filled first; errors never include the
  file's content or the password.
- An export folder opens through `ExportFolderSource`. It reads `Bookmarks.json` (this app's own portable `BackupModel`) and converts it in memory to the Chromium
  bookmarks layout (`Bookmarks bar`/`Other bookmarks`/`Mobile bookmarks` → `bookmark_bar`/`other`/`synced`). `Bookmarks.html` and the other export types are not
  read. The folder shows as one profile named after it, to be paired by hand with an installed profile.

## Why two trees

Two layouts were mocked up before the window was built: two independent trees, one per side, with blank rows keeping facing rows level (A), and one aligned grid
with both sides in the same rows (B). The user chose A, and an aligned grid would need a TreeDataGrid control whose current version needs a paid licence.

![Option A: two trees](screenshots/sync-merge-option-a-two-treeviews.png)
![Option B: aligned grid](screenshots/sync-merge-option-b-two-treedatagrids.png)
