# Handoff

Updated at each milestone. Branch: `Claude_BraveBackup` (Codex works on `main`; merge `origin/main` here only on request).

## Current milestone

Restructure per [restructure-design.md](restructure-design.md). Behavior, archive format and safety behavior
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
- `architecture.md` still describes the old namespaces; it is rewritten in R8.

## Baseline

2026-11-21, before restructuring: `dotnet test BraveBackup.slnx` → 1,127 passed, 11 skipped
(Core 1,013; Brave 48; Linux 52 + 4 skipped; Windows 14 + 7 skipped).
After R1: 1,141 passed, 11 skipped (Core 1,027).
After R5c: 1,185 passed, 11 skipped (Application 39).
After R5b: 1,180 passed, 11 skipped (Application 34, Architecture 2, Backup 790, Core 122, Linux 56+4, UI 162, Windows 14+7).
After R5a: 1,155 passed, 11 skipped (adds 9 Application, 1 Architecture, 4 RecoveryPlatform tests).
After R3 the same 1,141 passed / 11 skipped are spread over: Core 122, Backup 790, UI 162, Architecture 1, Linux 52 (+4 skipped), Windows 14 (+7 skipped).

## Current state (2026-12)

Work continues on `main`. The Codex/Claude merge is complete: one guarded Linux restore engine, direct Sessions / Tab Manager Plus / Passwords /
extension Local-store restore in the Restore tab, rollback after an app restart (encrypted safety backups), any installed Brave as destination,
whole-installation selection on the all-installations Backup page ([merge-reconciliation.md](merge-reconciliation.md)). Not done: native Windows restore
validation, real-Brave runs of the direct restores. The restore-redesign notes below are history; the Sessions, Tab Manager Plus and Passwords "export"
descriptions there were superseded in the Restore tab (the Export pages keep them).

## Restore redesign (2026-11-23)

Done in four commits after the walkthrough: destination fixed to the selected installation plus a source-installation chooser; two-column page with
one Restore action and the operation in the right-hand panel; locked backup-file box with a validation checkmark; automatic passwordless safety
backup with an optional custom encrypted location and a keep/delete choice (Core `RestoreArtifactFraming`, `RestoreTransaction.Unprotected`,
`.safety.backup` files). Decisions are in [restore-ui-review.md](restore-ui-review.md#changes-decided-in-the-2026-11-23-walkthrough) and the safety
format in [restore-safety-v1.md](restore-safety-v1.md#plain-artifacts-automatic-safety-backup). **(History, partly superseded, see Current state.) Settings restore implemented (2026-11-23), verified with a headless Brave (2026-11-24), awaiting checkpoint** — see [restore-settings-engine.md](restore-settings-engine.md); decisions taken: absent keys removed, Windows allowed for the two bookmark-bar keys only. Extensions data restore (installed extensions only) implemented 2026-11-24, see [restore-extensions.md](restore-extensions-store-install.md); Web Store install step implemented and verified on Brave 154 (install files must stay, see the doc); TabManagerPlus saved windows implemented as an export in the extension's own format ([restore-tabmanagerplus.md](restore-tabmanagerplus.md); the extension's importer was not run); Sessions restore implemented as a bookmarks-HTML export of the portable session ([restore-sessions.md](restore-sessions-export.md); native session replacement deferred); Passwords restore implemented as a confirmed plaintext CSV export that Brave imports itself ([restore-passwords.md](restore-passwords.md)); Phase 5 categories are complete, next: Phase 5 review checkpoint, then F1–F4. (Earlier note:) Research done: [settings-restore-research.md](settings-restore-research.md) (five of the seven keys are
integrity-protected on Windows, plain on Linux; Linux-only writer proposed). Waiting on two decisions (absent keys, Windows scope) before the writer; it
also needs the restore session generalized from bookmarks-only to per-category (RestorePlannedItem, session, checklist, report). Passwords restore must revisit plain safety copies first.

## Open questions for the user

- Settings and About placement (proposal in [restructure-design.md](restructure-design.md#decisions-recorded)).
- Restore page control walkthrough (wording, layout, order) — planned after R6.
- Phase 4 review, then Phase 5 categories.
- Windows native validation (absent destination file, artifact locking).

## Gotchas

- Global `core.autocrlf=input`: byte-exact fixtures need `-text` in `.gitattributes`; move those entries with fixtures.
- The user's real Brave usually runs; use scratch `HOME`/`XDG_CONFIG_HOME` and synthetic data only.
- Windows code compiles on Linux but is not validated until native tests pass.
