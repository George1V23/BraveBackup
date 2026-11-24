# Restore: Extensions data (Phase 5, increment 2a)

Implements step (a) of [extensions-restore-research.md](extensions-restore-research.md): restore the stored data of extensions that are
**already installed** in the destination profile. Installing missing extensions from the Web Store is step (b), TabManagerPlus saved windows step (c).

## What it does

- Per backed-up extension, for each storage area the backup holds as **present** (`Local Extension Settings/<id>`, `Sync Extension Settings/<id>`;
  the second name is Chromium's, unrelated to Brave Sync), the destination folder is replaced **as a whole** by the backed-up one. Stale files of the old
  state never mix with the restored LevelDB files.
- Areas the backup holds as absent or empty leave the destination untouched (nothing is deleted).
- An extension counts as installed when `Extensions/<id>/` in the destination profile has at least one version folder. Others are skipped and listed
  in the review and report ("Not installed in the destination profile; install it first").
- Package files are never copied and `Preferences` is never edited (Chromium deletes unregistered package folders, see the research note).
- Blocked, like every restore, when Brave is running; blocked with a clear message when none of the backed-up extensions with data is installed.
- Linux only for now (the UI row says so elsewhere); Windows needs a native check.

## How it fits the engine

The engine moves single in-memory images. A folder is carried as a `RestoreDirectoryPack` image (Core: canonical, sorted, safe relative paths, files and
empty directories, at most 64 MiB and 20,000 entries per folder; 100 MiB per restore). `DirectoryRestoreTarget` (Platform) retains the folder's content
hash, reports an outside change instead of overwriting, rejects links and special files inside the folder, stages the replacement beside the target and swaps
it in with two renames. Safety backup, journal, pause/resume and rollback are the unchanged engine; rollback restores the exact original folder or removes
one that did not exist. Restored files are owner-only (`0600`/`0700`).

`BraveProfileRestoreSession` now turns one (profile, category) step into one or more mutations (`MutationSteps` maps each back to its checklist row);
the Extensions row is one checklist line however many folders it writes, and `Notes` carries the skipped extensions into the review and report.

## Limits

- Not atomic across the two renames: a crash between them leaves the old folder as `.<name>.bbk-old-*` beside the target (the journal and safety backup still allow recovery).
- Only data BraveBackup could read as files; no database logical check. Brave must be started once afterwards to confirm the extension reads it.
- Not run against a real Brave: the extension's own use of the restored LevelDB cannot be checked offline, and no extension was installed in the headless checks.

## Tests

Core `RestoreDirectoryPackTests` (canonical round trip, unsafe paths, duplicates, tamper); Linux `BraveExtensionsRestoreSessionTests` (only installed
extensions replaced, stale file gone, package never restored, exact rollback, nothing installed blocks before any write, folder changed after review is not overwritten);
UI planning row.
