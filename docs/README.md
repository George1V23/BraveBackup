# Documentation index

Start with [HANDOFF.md](HANDOFF.md) for the current state, then [restructure-design.md](restructure-design.md)
for the target structure and [architecture.md](architecture.md) for project boundaries. Many files below are
dated checkpoint notes: they record what was true at that checkpoint, and later notes supersede them.

## Architecture and plans

- [architecture.md](architecture.md): layers, project responsibilities, test projects and export/compatibility notes
- [restructure-design.md](restructure-design.md): approved target structure, migration map and step order
- [HANDOFF.md](HANDOFF.md): current milestone, next steps and open questions
- [ui-decisions.md](ui-decisions.md), [ui-phase3.md](ui-phase3.md): approved shell and UI decisions
- [backup-completion-plan.md](backup-completion-plan.md), [backup-interface-completion.md](backup-interface-completion.md): Backup checkpoints
- [restore-completion-plan.md](restore-completion-plan.md): Restore phases and their status
- [native-exports.md](native-exports.md): F2 exports from a live profile (Tab Manager Plus file, extensions list and unpacked ZIP)
- [diff-merge-future.md](diff-merge-future.md): Sync & Merge scope

## Archive format

- [archive-format-proposal.md](archive-format-proposal.md): `.bravebackup` contract
- [archive-format-v1.md](archive-format-v1.md), [v6](archive-format-v6.md), [v7](archive-format-v7.md), [v8](archive-format-v8.md), [profiles may omit categories](archive-profile-categories.md);
  v2–v5 are described in the category notes ([settings](settings-backup.md), [extensions](extensions-backup.md),
  [sessions](sessions-backup.md), [TabManagerPlus](tabmanagerplus-backup.md))
- [backup-format-v1.md](backup-format-v1.md): legacy bookmark JSON (schema 1)

## Discovery and Backup

- [brave-installation-detection.md](brave-installation-detection.md), [brave-profile-appearance.md](brave-profile-appearance.md)
- [backup-category-availability.md](backup-category-availability.md): which categories a profile offers
- Bookmarks: [brave-bookmarks-html.md](brave-bookmarks-html.md), [export-destination-fix.md](export-destination-fix.md)
- Settings: [proposal](settings-backup-proposal.md), [research](settings-preferences-research.md), [backup](settings-backup.md), [restore research](settings-restore-research.md), [restore (engine, ours)](restore-settings-engine.md), [restore (Linux, main)](restore-settings.md)
- Extensions: [proposal](extensions-backup-proposal.md), [research](extensions-research.md), [backup](extensions-backup.md), [restore research](extensions-restore-research.md), [Web Store install](restore-extensions-store-install.md), [Local stores](restore-extensions.md)
- Sessions: [proposal](sessions-backup-proposal.md), [research](sessions-research.md), [backup](sessions-backup.md), [restore as export](restore-sessions-export.md), [native restore](restore-sessions.md)
- TabManagerPlus: [proposal](tabmanagerplus-backup-proposal.md), [research](tabmanagerplus-research.md),
  [storage reader](tabmanagerplus-storage-reader.md), [capture](tabmanagerplus-capture.md), [backup](tabmanagerplus-backup.md), [restore](restore-tabmanagerplus.md)

## Passwords

- Scope and research: [proposal](passwords-backup-proposal.md), [research](passwords-research.md), [restore](restore-passwords.md)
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

- [restore-ui-review.md](restore-ui-review.md): the fifteen reviewed controls
- [restore-phase1-preview.md](restore-phase1-preview.md), [restore-phase2-planning.md](restore-phase2-planning.md)
- [restore-safety-v1.md](restore-safety-v1.md): safety snapshot, journal and transaction engine
- [restore-bookmarks.md](restore-bookmarks.md), [restore-execution-controls-draft.md](restore-execution-controls-draft.md)

## Other folders

- `fixtures/`: documentation fixtures; `licenses/`: third-party licences; `screenshots/`: review screenshots
