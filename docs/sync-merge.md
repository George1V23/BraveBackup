# Sync & Merge (F4)

Implements [diff-merge-future.md](diff-merge-future.md) in slices. The scope below follows the recommended options of the questions put to the user on 2026-11-24 (answers were pending when
F4a was built); change them at the F4 checkpoint if the user decides otherwise.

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

## F4b: Apply (next)

Design, not yet built:

1. The user reviews the comparison, chooses a resolution per **Differs** item (default keep target) and which source-only items to bring (default all), then **Merge into target**.
2. The merged tree is built by inserting nodes into the target's own JSON (so unknown fields and ids stay): new folders and URL nodes get fresh unique `id`s (above the current maximum), fresh `guid`s
   and `date_added`; the `checksum` field is dropped (Chromium recomputes it; verified with a headless Brave on a scratch copy before release); `version` and roots stay.
3. Writing goes through the existing restore engine as one `Bookmarks` mutation: Brave must be closed, a safety backup (automatic, unprotected, or custom encrypted) is made first, journal, pause/resume
   and exact rollback apply. The merged bytes are frozen in an app-owned private temp file that serves as the engine's verified "source" and is deleted afterwards.
4. Tests: pure merge (adds, resolutions, no deletion, ids unique), end-to-end on Linux with rollback, headless-Brave load check on a scratch copy.

## Not planned / limits

- No deletions propagate; no history-based three-way merge.
- Passwords, Sessions and Tab Manager Plus merging are separate designs (see diff-merge-future.md).
