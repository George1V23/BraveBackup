# Documentation index

Start with [architecture.md](architecture.md) for the layers and project boundaries, then the area you work on. The category notes were written as each
component was built, so some carry a date: they say what was true then, and a later note on the same area supersedes them.

## Architecture and features

- [architecture.md](architecture.md): layers, project responsibilities, tests, export protection, development notes and open items
- [sync-merge.md](sync-merge.md), [sync-merge-alignment.md](sync-merge-alignment.md): Sync & Merge (compare and copy between installations, backups and export folders)
- [native-exports.md](native-exports.md): exports from a live profile (Tab Manager Plus file, extensions list and unpacked ZIP)
- [backup-category-availability.md](backup-category-availability.md): which categories a profile offers in the Backup tab

## Archive format

- [archive-format.md](archive-format.md): the `.bravebackup` contract (container, manifest, encryption envelope, limits)
- [archive-format-v1.md](archive-format-v1.md), [v6](archive-format-v6.md), [v7](archive-format-v7.md), [v8](archive-format-v8.md), [profiles may omit categories](archive-profile-categories.md);
  v2–v5 are described in the category notes ([settings](settings-backup.md), [extensions](extensions-backup.md),
  [sessions](sessions-backup.md), [TabManagerPlus](tabmanagerplus-backup.md))
- [backup-format-v1.md](backup-format-v1.md): legacy bookmark JSON (schema 1)

## Discovery and Backup

- [brave-installation-detection.md](brave-installation-detection.md), [brave-profile-appearance.md](brave-profile-appearance.md)
- Bookmarks: [brave-bookmarks-html.md](brave-bookmarks-html.md), [export-destination-fix.md](export-destination-fix.md)
- Settings: [research](settings-preferences-research.md), [backup](settings-backup.md), [restore research](settings-restore-research.md), [restore (engine)](restore-settings-engine.md), [restore (Linux)](restore-settings.md)
- Extensions: [research](extensions-research.md), [backup](extensions-backup.md), [restore research](extensions-restore-research.md), [Web Store install](restore-extensions-store-install.md), [Local stores](restore-extensions.md)
- Sessions: [research](sessions-research.md), [backup](sessions-backup.md), [restore as export](restore-sessions-export.md), [native restore](restore-sessions.md)
- TabManagerPlus: [research](tabmanagerplus-research.md), [storage reader](tabmanagerplus-storage-reader.md), [capture](tabmanagerplus-capture.md),
  [backup](tabmanagerplus-backup.md), [restore](tabmanagerplus-restore.md), [restore as export](restore-tabmanagerplus.md)

## Passwords

- Research and restore: [research](passwords-research.md), [restore](passwords-restore.md), [restore as export](restore-passwords.md)
- Reading: [snapshot](passwords-snapshot.md), [decoding](passwords-decoding.md), [Linux key](passwords-linux-key.md),
  [Windows key](passwords-windows-key.md), [capture](passwords-capture.md)
- Affiliation grouping: [cache](passwords-affiliation-cache.md), [snapshot](passwords-affiliation-snapshot.md),
  [offline groups](passwords-offline-groups.md)
- Protected backup: [payload](passwords-payload.md), [protected backup](passwords-protected-backup.md), [raw fallback](passwords-raw-fallback.md)
- CSV: [formatting](passwords-csv.md), [origins](passwords-csv-origins.md), [notes](passwords-csv-notes.md),
  [projection](passwords-csv-projection.md), [operation](passwords-csv-operation.md), [save](passwords-csv-save.md),
  [Export section](passwords-csv-section.md), [view model](passwords-csv-ui-behavior.md), [inside backups](passwords-csv-archive-ui.md)
- UI: [protection](passwords-ui-protection.md), [source](passwords-ui-provider.md), [smoke test](passwords-ui-smoke.md)

## Restore

- [restore-phase1-preview.md](restore-phase1-preview.md), [restore-phase2-planning.md](restore-phase2-planning.md): inspecting a backup, choosing sources and destinations
- [restore-safety-v1.md](restore-safety-v1.md): safety snapshot, journal and transaction engine; [directory exchange](restore-directory-exchange.md)
- [restore-bookmarks.md](restore-bookmarks.md), [backend](restore-bookmarks-backend.md), [execution](restore-bookmarks-execution.md), [review](restore-bookmarks-review.md)

## Other folders

- `fixtures/`: documentation fixtures; `licenses/`: third-party licences; `screenshots/`: screenshots of the windows (the four Sync & Merge ones are rewritten by
  `tests/Manual/SyncMergeSmoke`)
