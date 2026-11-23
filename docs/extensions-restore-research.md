# Extensions restore: research (Phase 5, increment 2)

Status: **research only, no writer yet; waiting for the user's decisions below.** Date: 2026-11-24.

## What a backup contains

Extensions backup v3 holds raw files only ([extensions-backup.md](extensions-backup.md)): every package version folder
(`Extensions/<id>/<version>/…`) and the raw `Local Extension Settings/<id>/` and `Sync Extension Settings/<id>/` folders (the
latter is just Chromium's name for one on-disk storage area; BraveBackup has no tie to Brave Sync). It does **not** hold the
browser's registration of the extension (`extensions.settings.<id>` in `Preferences`/`Secure Preferences`: location, manifest copy,
state, install time, granted permissions, path).

## Findings (sources: `chromium/src` 29ae0ece4ae98d07beaa2d88f49d3f5ebbf4841f)

1. **Package files alone cannot restore an extension.** `ExtensionGarbageCollector` (`chrome/browser/extensions/extension_garbage_collector.cc`)
   runs 30 s after startup and deletes every directory under `Extensions/` that is not a valid ID, and every ID directory with no entry
   in the extension prefs (`CheckExtensionDirectory`: "If there is no entry in the prefs file, just delete the directory"). It also deletes
   version folders that no prefs entry references.
   **Verified empirically (2026-11-24, headless Brave 154, scratch profile, synthetic ID):** an `Extensions/<id>/1.0_0/manifest.json`
   placed in a stopped profile was gone after one Brave run; `Local Extension Settings/<id>/` survived untouched.
2. **Registration is browser-private.** `ExtensionPrefs` (`extensions/browser/extension_prefs.cc`) writes `path`, `location`, `manifest`,
   `from_webstore`, install time and permission records. In `chrome_pref_service_factory.cc` the whole `extensions.settings` tree is a
   tracked pref (`SPLIT` strategy) that is `NO_ENFORCEMENT` by default and `ENFORCE_ON_LOAD` for the higher enforcement groups, so on
   Windows/macOS a hand-written entry can be rejected. Linux has no enforcement (as for the Settings keys).
3. **No original package is kept.** Brave unpacks the CRX; the signed CRX is not retained, so a CRX cannot be rebuilt for Brave's
   external-extension install paths (also those need root or the registry, and an update URL needs the network).
4. **Storage areas are plain directories.** Restoring them for an extension that is already installed needs no preference edit. They are
   LevelDB trees: a restore must replace the destination folder as a whole (stale `.ldb/.log/MANIFEST` files of the old state must not mix
   with the restored ones) and only while Brave is stopped.

## Options

| | What is restored | Needs | Risk |
|---|---|---|---|
| **B. Storage only (recommended first)** | `Local Extension Settings/<id>/` (and the Sync-named area) for extensions **already installed in the destination**, matched by ID | No format change. A directory-replace mutation in the safety engine (journal, safety copy, exact rollback of a folder tree) | Low. Extension not installed → listed as "not installed in the destination, skipped"; the user installs it from the store, then restores |
| **A. Package + registration** | Also the package folders, plus an `extensions.settings.<id>` entry | Capture the registration into the archive (format v9, needs your approval, rules 11/15/16), then write it into `Preferences` (Linux only; Windows would hit tracked-pref enforcement) | High and partly unverified: undocumented prefs shape, install verification (`_metadata/verified_contents.json`), version/permission re-prompts |
| **C. Both, B first, A later after a headless-Brave experiment** | | | |

## Proposed design for B (if chosen)

- Ports reused: same session, safety backup and rollback as Bookmarks and Settings; a new `Extensions` category row in the checklist.
- Destination state is read-only inspected: installed IDs = directories under `Extensions/` of the destination profile (no prefs read).
- Plan per profile: for each extension in the backup that is installed in the destination, one mutation "replace storage folder"; others are
  reported as skipped (not installed). The report states that package files were not restored.
- Safety: folder snapshot before; verified copy of backup files into a staging folder next to the target, then swap; rollback restores the
  original tree. Blocked when Brave is running, as for every restore.
- Tests: pure planner (installed/not installed/storage absent in backup), Linux end-to-end with exact rollback, UI planning rows, headless
  Brave check on a scratch copy (extension storage cannot be read without the extension installed, so the check is limited to "Brave starts and keeps the files").

## Decisions needed from you

1. Scope: **B first** (recommended), A as a later separate increment, or A now (requires the v9 format approval)?
2. Storage-only restore of an extension that is not installed in the destination: skip it (recommended) or restore the folder anyway so it
   is ready when the extension is installed later?
3. Include the "Sync Extension Settings" folder in the restore (it is plain extension data, same mechanics) or leave it out?
