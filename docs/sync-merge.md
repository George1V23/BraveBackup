# Sync & Merge (F4)

Implements [diff-merge-future.md](diff-merge-future.md) in slices. The scope below follows the recommended options of the questions put to the user on 2026-11-24 (the user confirmed all three on 2026-11-24).

## Decisions in force

- **Sources:** a profile vs another profile of any installation; later also a `.bravebackup` file as the source. The **target** of an Apply is always one live profile the user picks.
- **First slice of data:** Bookmarks only. Settings, extension lists, Tab Manager Plus windows, Sessions and Passwords each need their own design (passwords: on demand, never plaintext to disk).
- **Conflict policy (bookmarks):** additive, per-conflict choice. Nothing is ever deleted from the target. Source-only items are added; where the same address exists on both sides with a
  different title or folder the user chooses keep target, take source or keep both. Two-way sync with deletions needs a change history and is not planned.
- No external diff tool (KDiff3) is used: typed comparison, no new package.

## F4a: read-only Compare (done)

`BraveBookmarksCompare.Compare(source, target)` (Backup) identifies a bookmark by its address. For each address, occurrences are paired first by identical folder path and title (**Same**), then
in order (**Differs**: title or folder differs); leftovers are **OnlyInSource** or **OnlyInTarget**. Folders themselves are not compared (an empty folder carries no data). The result is a typed list
the Apply step will reuse.

The sidebar **Sync & Merge** page (`SyncMergeViewModel`/`SyncMergeView`) offers a source and a target profile from all installations, a **Compare** button, a summary line and the list of differences
(first 500, then a count). Both Bookmarks files are only read; a running browser is fine for looking; a profile without a Bookmarks file compares as empty; invalid or unreadable files give a content-free message.

## F4b: Apply (done 2026-11-24)

After a comparison the page lists every item that needs a decision (source-only bookmarks and differences); nothing else is touched. Defaults: add source-only items, keep the target on a difference.
Per item the user can choose: source-only → **Add to target** / **Leave out**; differs → **Keep target** / **Take source's title and folder** / **Keep both**. **Merge into target** then:

1. re-reads the target and refuses (with "Compare again") if it changed since the comparison (SHA-256 of the file),
2. builds the merged file with `BraveBookmarksMerge.Merge`: the target's own JSON edited in place (unknown fields such as `sync_metadata` and per-node `meta_info` stay), new nodes get unique ids above the current
   maximum, fresh GUIDs and the merge time, new folders are created by name, *Take source* retitles the same node and moves it, and the stale `checksum` field is dropped; nothing is removed,
3. writes it through the restore engine (`BraveBookmarksMergeSession`): Brave must be stopped, the **automatic safety backup** (plain framing, app-managed folder only the user can read) is made and verified first,
   journal, verified write, permissions of the existing file kept; the merged bytes sit in an owner-only temporary source file that is deleted with the session,
4. shows the restore flow's progress, report and **Undo this merge…** (exact rollback from the safety backup), then **Done** (keep the safety backup) or **Delete safety backup and finish**.

Reuses `RestoreOperation` (new `sourceCaption`, category `bookmarks-merge`) so states, rollback and reports behave exactly like a restore. A custom encrypted safety location is not offered here yet (automatic only).

**Verified with a real Brave 154** (headless, scratch profile): a Bookmarks file merged by this code, without a checksum, loaded and `chrome.bookmarks.getTree` reported the added bookmark and the new folder in the right places.
Not verified: merging into a file that carries Chromium's checksum from a real browsing history (the checksum is simply removed), Windows.

Tests: Backup `BookmarksMergeTests` (defaults, resolutions, no removal, unique ids, BOM, repeat merge adds nothing), Linux `BraveBookmarksMergeSessionTests` (write, exact rollback, no temp leftovers, running browser blocks),
UI `SyncMergeViewModelTests` (merge with chosen resolutions, safety backup, rollback, left-out items, changed target, running browser).

## F4c: backup file as a source (done 2026-11-24)

On the Sync & Merge page the source is **A profile** or **A backup file**. For a backup: choose the file (picker or typed path), **Open backup** validates it (an encrypted one asks for its password; a wrong password or an
invalid file gives a content-free message and changes nothing), and the profiles whose bookmarks it holds (`native-source` payload) are offered. The typed password is cleared as soon as it has been used and the
unlocked password is kept in memory only until the comparison and merge are done (cleared on Done, on page reload and on dispose). **Compare** then reads the verified payload through `BraveBookmarksRestore.ReadSource`
(hash-checked) and compares it with the target exactly as for a profile source; the rest (choices, merge, safety backup, rollback) is unchanged. The review and report name the backup file and its profile.
Passwords of encrypted archives never leave memory and nothing is extracted to disk.

Tests: UI `SyncMergeViewModelTests` (a plain backup compared and merged, an encrypted backup: asks, wrong password, right password, password cleared, switching the source clears the comparison).

## Not planned / limits

- No deletions propagate; no history-based three-way merge.
- Passwords, Sessions and Tab Manager Plus merging are separate designs (see diff-merge-future.md).
