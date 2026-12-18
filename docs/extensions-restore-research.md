# Extensions restore: research (Phase 5, increment 2)

Status: **research; steps (a) and (b) were implemented** ([Web Store install](restore-extensions-store-install.md), [Local stores](restore-extensions.md)). Date: 2026-11-24. The text below is the research that led to that choice.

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

## Web Store reinstall (asked by the user, 2026-11-24)

The user wants extensions restored by installing them from the Web Store when available. Findings:

- **Mechanism (verified).** Chromium reads `<user data dir>/External Extensions/<id>.json` (`chrome_paths.cc`: `DIR_USER_EXTERNAL_EXTENSIONS`,
  Chromium-branded Linux/macOS/ChromeOS; `external_provider_impl.cc` accepts `external_update_url`). **Empirical, 2026-11-24, Brave 154 on Linux,
  scratch profile, network on:** a stopped profile with `External Extensions/cnkdjjdmfiffagllbiiilooaoofcoeff.json` containing
  `{"external_update_url":"https://clients2.google.com/service/update2/crx"}` came up with Tab Manager Plus **7.0.0** installed under
  `Extensions/<id>/7.0.0_0`, registered in `Preferences` (`location` 6 = external download, `from_webstore` true). The browser does the install,
  signature check and registration itself; BraveBackup writes only one small JSON file and edits no preferences.
- **Versions.** The Web Store update endpoint serves the **current published version only**; there is no way to request the backed-up version.
  So "same version if available" is not possible; the result is always the latest version the Store offers for the browser (Brave sends its
  own Chromium version, so the compatible one is chosen by the Store). The backed-up version stays in the report for comparison.
- **Needs the network and a browser start.** Install happens when Brave next starts (a few seconds to a minute); BraveBackup cannot do it while Brave is stopped.
  The storage restore must therefore come **after** the install, with Brave stopped again: a two-step flow (Prepare installs, start Brave once, close it, then Restore data).
- **Only Store extensions.** Eligible: backed-up manifests whose `update_url` is the Web Store (`clients2.google.com/service/update2/crx`). Others
  (sideloaded, unpacked, Brave built-ins) are listed and skipped.
- **Not verified:** Windows (uses the registry `Software\\BraveSoftware\\Brave-Browser\\Extensions\\<id>` with `update_url`, not the JSON folder); whether Brave shows an
  "extension was added" prompt before enabling an externally installed extension; Brave Store mirroring (Brave routes the Store through its own update proxy).
  The JSON drop-in is also removed or kept by the browser as it chooses; the app must clean it up.

## Decisions taken (user: "choose based on what I responded")

1. **Scope:** Store reinstall plus storage restore (no package-file copy, no `Preferences` editing, no archive format change). Package files in the
   backup stay as evidence/reference, not restored.
2. **Not installed in the destination:** install from the Store (user opted in by selecting Extensions), then restore data in the second step; non-Store
   extensions are skipped and reported.
3. **"Sync Extension Settings" folder:** restored with the local one (plain extension data).
4. **TabManagerPlus:** besides the above, its saved windows get their own restore/import (first release), as a separate increment after Extensions.
5. **Order:** (a) storage-restore engine for already-installed extensions (offline, safest), (b) Store install step (Linux first, Windows after a native check),
   (c) TabManagerPlus saved windows.
