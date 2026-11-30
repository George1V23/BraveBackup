# Handoff

Updated at each milestone. Branch: `main` (the former `Claude_BraveBackup` branch was merged into it; commit here, push only on request).

## Current state (2026-12)

The restructure (R0–R8) and the feature steps (F1–F4) are built, and the Codex/Claude merge is complete ([merge-reconciliation.md](merge-reconciliation.md)):

- One guarded Linux restore engine for every category; direct Sessions, Tab Manager Plus, Passwords and extension Local-store restore in the Restore tab;
  rollback after an app restart (encrypted safety backups only); any installed Brave can be the destination (type and version are information, not a gate).
- ALL INSTALLATIONS Backup selects whole installations only; a category is selectable when any selected installation has it
  ([archive-profile-categories.md](archive-profile-categories.md)).
- Last full run on `main` (2026-12): Core 137, Backup 877, Linux 116 (+4 skipped), Application 53, UI 214, Windows 26 (+10 skipped), Architecture 2; smoke runner 0 FAIL.

**Open:** the F1–F4 review checkpoints (below), native Windows restore validation, runs of the direct restores against a real Brave profile, and the Brave Origin
product-string match with a real backup. The "Restore redesign" section further down is history; its Sessions, Tab Manager Plus and Passwords "export"
descriptions were superseded in the Restore tab (the Export pages keep them).

## Restructure milestones (R0–F4)

Per [restructure-design.md](restructure-design.md). Behavior, archive format and safety behavior
must not change during R0–R8.

| Step | State |
|---|---|
| R0 docs (design, handoff, index, stale statuses) | done 2026-11-21 |
| R1 characterization tests | done 2026-11-21 |
| R2 namespaces and folders | done 2026-11-21 |
| R3 split test projects | done 2026-11-21 |
| R4 Core ports, OS restore classes to Platform | done 2026-11-21 |
| R5 Application project | done 2026-11-21: restore, backup and bookmark-export use cases; catalog/scope deferred to F1 |
| R6 per-page views | done 2026-11-21: Backup and Profiles tabs are `BackupView`/`ProfilesView` (MainWindow.axaml 594 → 238 lines); per-page view models deferred to F1, see below |
| R7 split archive writer/validator | done 2026-11-21 (partial by design, see below) |
| R8 docs rewrite | done 2026-11-21: architecture.md rewritten, stale paths fixed |
| F1a shell | done 2026-11-24: sidebar actions, tab set, About dialog, no checkmarks (see [restructure-design.md](restructure-design.md#f1a-outcome-2026-11-24)); F1b done (Backup page view model behind `IBackupHost`); F1 review checkpoint pending |
| F2 native exports | done 2026-11-24 ([native-exports.md](native-exports.md)): Tab Manager Plus sessions file, extensions list, unpacked ZIP; review checkpoint pending |
| F3 global pages | done 2026-11-24: global Backup (F1a) and the global Export page ([native-exports.md](native-exports.md)); review checkpoint pending |
| F4 Sync & Merge | F4a Compare and F4b Apply done 2026-11-24 (bookmarks, profile vs profile, additive with per-conflict choices; scope confirmed by the user; [sync-merge.md](sync-merge.md)); F4c backup-file source done; F1–F4 await the user's review checkpoint |

## Characterization tests (R1)

`tests/Backup.Tests/Characterization/ArchiveCharacterizationTests.cs` writes 14 real archives from synthetic profiles
(every format version v1–v8, plain and encrypted, all password modes) and compares a normalized description with
approved files in `Snapshots/`: manifest, ZIP entries, report, summaries and the validator's verdict for fixed
tampering. GUIDs, timestamps, archive size and the temp root are replaced by placeholders. If a restructure step
changes a snapshot, that is a behavior change: stop and investigate. Only after an intended, reviewed change
(and approval for format changes) regenerate with `BRAVEBACKUP_UPDATE_SNAPSHOTS=1`.

## R7 outcome

- Validator: `BackupArchive.Validate` is now a dispatch to one `*ArchiveFormat.ValidateCategory` per category; bookmarks and settings (the two
  small JSON categories) moved verbatim into `Core/Archive/Formats/PortableJsonArchiveFormat`. The manifest capability ladder is
  `CapabilitiesMatch`, a few lines instead of a nested conditional.
- Writer: bookmarks and settings capture moved out of `BraveArchiveBackup.Run` into `BraveBookmarksArchive.Capture` and
  `BraveSettingsBackup.CaptureCategory`; the counters they share live in `CaptureTotals`.
- Not done: no `ICategoryCapture` interface. The extension, session, TabManagerPlus and password capture sessions keep different
  lifecycles (stopped-browser checks, source verification, summaries), so a common interface would only add adapters. `Run` still
  contains the profile loop and the summary text (about 200 lines); split them when a seventh category or merge needs it.
- Safety net: the 14 R1 snapshots are byte-identical after the change.

## R6 outcome

The Backup and Profiles tabs moved verbatim into `BackupView` and `ProfilesView`, which bind to `ShellViewModel` through the inherited
DataContext; Restore and Export were already views. Checked by the full suite, the native smoke runner (67 PASS, 0 FAIL) and before/after
screenshots of the Backup and Profiles tabs: identical layout, the only differing pixels are the random `preview-<guid>` temp folder name.
**Not done:** splitting `ShellViewModel` (+ `.Backup`) into one view model per page. About 100 tests bind to its surface, and F1 replaces the
shell (global sidebar actions, new tab set, scope), so splitting it now would be redone. Do it as the first part of F1.

## Deviations from the design

- TabManagerPlus: only `OfflineLevelDb` moved (`...TabManagerPlus.Storage`); `SavedWindows`/`SavedWindowPayload` stay in the
  root namespace because a `SavedWindows` namespace would collide with the `SavedWindows` class.
- UI: namespaces are `BraveBackup.UI.*` but files stay in `ViewModels/` and `Views/` until R6 splits them per page.
- R4 kept class names (`RestoreArtifactLease` is the Linux implementation); renaming to `Linux*` can follow later.
- Windows restore classes moved in R4 are still compiled only, not natively validated.
- Tests: `TestSupport` (shared synthetic-profile helpers) was added; fixtures moved to `tests/Fixtures`; the manual smoke runner reads them from there.
- `architecture.md` was rewritten in R8 and matches the namespaces.

## Baseline

2026-11-21, before restructuring: `dotnet test BraveBackup.slnx` → 1,127 passed, 11 skipped
(Core 1,013; Brave 48; Linux 52 + 4 skipped; Windows 14 + 7 skipped).
After R1: 1,141 passed, 11 skipped (Core 1,027).
After R5c: 1,185 passed, 11 skipped (Application 39).
After R5b: 1,180 passed, 11 skipped (Application 34, Architecture 2, Backup 790, Core 122, Linux 56+4, UI 162, Windows 14+7).
After R5a: 1,155 passed, 11 skipped (adds 9 Application, 1 Architecture, 4 RecoveryPlatform tests).
After R3 the same 1,141 passed / 11 skipped are spread over: Core 122, Backup 790, UI 162, Architecture 1, Linux 52 (+4 skipped), Windows 14 (+7 skipped).

## Restore redesign (2026-11-23)

Done in four commits after the walkthrough: destination fixed to the selected installation plus a source-installation chooser; two-column page with
one Restore action and the operation in the right-hand panel; locked backup-file box with a validation checkmark; automatic passwordless safety
backup with an optional custom encrypted location and a keep/delete choice (Core `RestoreArtifactFraming`, `RestoreTransaction.Unprotected`,
`.safety.backup` files). Decisions are in [restore-ui-review.md](restore-ui-review.md#changes-decided-in-the-2026-11-23-walkthrough) and the safety
format in [restore-safety-v1.md](restore-safety-v1.md#plain-artifacts-automatic-safety-backup). **(History, partly superseded, see Current state.) Settings restore implemented (2026-11-23), verified with a headless Brave (2026-11-24), awaiting checkpoint** — see [restore-settings-engine.md](restore-settings-engine.md); decisions taken: absent keys removed, Windows allowed for the two bookmark-bar keys only. Extensions data restore (installed extensions only) implemented 2026-11-24, see [restore-extensions.md](restore-extensions-store-install.md); Web Store install step implemented and verified on Brave 154 (install files must stay, see the doc); TabManagerPlus saved windows implemented as an export in the extension's own format ([restore-tabmanagerplus.md](restore-tabmanagerplus.md); the extension's importer was not run); Sessions restore implemented as a bookmarks-HTML export of the portable session ([restore-sessions.md](restore-sessions-export.md); native session replacement deferred); Passwords restore implemented as a confirmed plaintext CSV export that Brave imports itself ([restore-passwords.md](restore-passwords.md)); Phase 5 categories are complete, next: Phase 5 review checkpoint, then F1–F4. (Earlier note:) Research done: [settings-restore-research.md](settings-restore-research.md) (five of the seven keys are
integrity-protected on Windows, plain on Linux; Linux-only writer proposed). Waiting on two decisions (absent keys, Windows scope) before the writer; it
also needs the restore session generalized from bookmarks-only to per-category (RestorePlannedItem, session, checklist, report). Passwords restore must revisit plain safety copies first.

## Open questions for the user

- Review checkpoints for F1 (shell, sidebar), F2 (native exports), F3 (global Backup and Export pages) and F4 (Sync & Merge).
- Settings and About placement (proposal in [restructure-design.md](restructure-design.md#decisions-recorded)); Backups management is unreviewed.
- A fresh Restore page walkthrough (wording, layout, order); the tab changed a lot in the merge.
- Windows native validation (absent destination file, artifact locking).

## Gotchas

- Global `core.autocrlf=input`: byte-exact fixtures need `-text` in `.gitattributes`; move those entries with fixtures.
- The user's real Brave usually runs; use scratch `HOME`/`XDG_CONFIG_HOME` and synthetic data only.
- Windows code compiles on Linux but is not validated until native tests pass.
