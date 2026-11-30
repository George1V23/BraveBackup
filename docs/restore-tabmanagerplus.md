# Restore: Tab Manager Plus saved windows (Phase 5, increment 3)

> **Superseded in the Restore tab (2026-12).** The Restore tab no longer offers this as an export; it restores Tab Manager Plus saved windows directly after Recheck verifies the destination: see [tabmanagerplus-restore.md](tabmanagerplus-restore.md). The export described below remains available from the Export pages ([native exports](native-exports.md)) and as the route for destinations the direct restore does not support.

## Decision

Saved windows live in the extension's `chrome.storage.local` LevelDB. BraveBackup has an offline LevelDB *reader* only; writing a database by hand would be an
undocumented, unverifiable format write (AGENTS.md rules 11/12). Tab Manager Plus has its own export/import for exactly this, so a "restore" is **an export in the
extension's own file format that the extension imports itself**. Nothing is written into a Brave profile, so there is no safety backup, no closed-browser
requirement (the import needs Brave open) and no rollback to manage.

## Behavior

- On the Restore tab, when exactly one selected backed-up profile holds saved windows, **Export saved windows file…** appears. The user picks a new file
  (never overwritten, outside browser data, `ExportDestinationGuard`); the suggested name follows the extension's own pattern
  `tab-manager-plus-sessions-yyyy-MM-dd-HH-mm-ss.json`.
- The file is `{"format":"tab-manager-plus-export","version":1,"kind":"sessions","sessions":[...]}`, each session with `id`, `name`, `color`, `date`,
  `sessionStartTime`, optional `updated`/`order`, `customName`, `incognito`, `windowsInfo` (stored geometry) and `tabs` (`index`, `url`, optional `title`,
  `pinned`, `active`, `incognito`). Absent optional fields stay absent. Windows without tabs are left out and counted, because the extension's importer skips them.
- The user then opens Tab Manager Plus → Options → Import in Brave and chooses the file; windows the extension already has are skipped by it.
- The category row in the checklist stays unselectable for the engine and explains this.

## Sources

Pinned Tab Manager Plus `3937a32841441b7349673dddf0be895d67e9ef99`: `src/popup/sessionsFile.ts` (format, file name, reader), `src/popup/importCount.ts`
(`planImport`: a session needs `windowsInfo`, a non-empty `tabs` list and an `id`), `src/types/ISavedSession.ts` (field names and types).

## Code

`SavedWindowsExport` (TabManagerPlus project: `FileName`, `Build`), `BraveTabManagerPlusRestore.ReadCollection` (Backup: verified payload read and the existing
strict `SavedWindowPayload.Parse`), `SavedWindowsExportOperation.Export` (Application), the side-panel block and `RestoreExecutionViewModel.ExportSavedWindowsCommand` (UI).

## Limits

- The file's shape was checked against the extension's source; **the extension's importer was not executed** and no real Brave/extension import was tried. Verify with
  a real import before relying on it.
- Only what the backup captured (supported 7.0.0 fields): no favicons, native tab groups or extension preferences.
- One profile per file; merging several profiles is left to the later Sync & Merge work.

## Tests

Backup `SavedWindowsExportFormatTests` (file name, tab-less windows left out, absent fields); Application `SavedWindowsExportTests` (real v5 fixture to the extension's
file, never overwrites, profile without saved windows); UI planning and execution tests for the offer and the unselectable row.
