# Restore: Extensions (Phase 5, increment 2)

Implements steps (a) and (b) of [extensions-restore-research.md](extensions-restore-research.md): restore the stored data of extensions that are
**already installed** in the destination profile (a), and let Brave install the missing Web Store ones itself (b). TabManagerPlus saved windows are step (c).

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

> **Changed (2026-12).** The all-folder restore described in the first version of this note (Local and Sync folders carried as whole-directory images,
> `RestoreDirectoryPack`, `DirectoryRestoreTarget`) was removed when the Linux restore moved onto the guarded session. Extension data is now restored by the
> Local-store restore in [restore-extensions.md](restore-extensions.md) (registered packages only, verified in the destination). **Sync Extension Settings are
> no longer restored from the Restore tab.** This note keeps the Web Store install step below, which is unchanged.

## Limits

- Only data BraveBackup could read as files; no database logical check. Brave must be started once afterwards to confirm the extension reads it.
- Not run against a real Brave: the extension's own use of the restored LevelDB cannot be checked offline, and no extension was installed in the headless checks.

## Tests

Data restore is covered by the Local-store tests (`DirectExtensionRestoreTests`, Linux Local-store restore tests); the install step by `BraveExtensionsStoreInstall` tests.

## Web Store install step (b)

The Restore tab shows **Prepare install** when Extensions is selected, the destination is checked as Closed and the host is Linux.

1. **Prepare install** (`BraveExtensionsStoreInstall.Prepare`, Backup): for every backed-up extension that is missing in the destination profile and whose archived
   manifest has the Web Store `update_url`, it writes `<user data dir>/External Extensions/<id>.json` with
   `{"external_update_url":"https://clients2.google.com/service/update2/crx"}` (Chromium's external-extension mechanism). Files are created exclusively with
   owner-only mode; an existing file is never overwritten; nothing else is written and no browser file is edited. Sideloaded/unpacked extensions, extensions
   already installed and extensions with no package in the backup are listed with the reason and skipped.
2. The user starts Brave and waits (internet needed). Brave downloads the **current** Store version (the backed-up version cannot be requested), verifies and
   registers it. The install applies to **every profile** of the installation that lacks the extension.
3. After closing Brave, Restore replaces the data as in step (a).

**The install files must stay.** Verified end to end on Brave 154 / Linux (scratch profile, Tab Manager Plus): Prepare, one Brave start (installed 7.0.0 although the
backup held 6.0), data restore (Completed, file present). When the install file was then deleted, the next Brave start **uninstalled the extension and deleted its data**
(Chromium removes externally installed extensions whose provider entry disappears). So there is no cleanup step; the small files remain, and Brave also uses them for
profiles created later. An extension the user uninstalls in Brave is not reinstalled by them.

Not covered: Windows (registry mechanism), whether Brave asks for approval of an externally installed extension in a normal (non-headless) session, and Brave-mirror Store behavior.
