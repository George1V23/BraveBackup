# Merge reconciliation: `main` (Codex) into `Claude_BraveBackup`

Status: proposal for review. Nothing has been merged yet. Safety tag: `pre-main-merge`
(commit `749e036`, pushed). Common ancestor `cdf2554`; `origin/main` is `6441252`
(26 commits, 108 files). `Claude_BraveBackup` has 53 commits, 451 files.

A trial merge (`git merge-tree`, no files touched) reports about 35 conflicting files, almost all
in Restore. Both sides built a Restore for every category independently, so most conflicts are two
designs for one feature, not textual accidents. Only two type names collide
(`BraveSettingsRestore`, `BraveTabManagerPlusRestore`); the rest overlap by purpose.

## Decision rule (approved)

Safety first. Where both sides have an engine, the one with the stronger recovery guarantee wins:
Codex's recovery, evidence and rollback code. Our Application layer, shell UI, exports,
Sync & Merge and Web Store reinstall stay. `main` is not modified during the merge; work continues
on `main` only after the merged result is verified (user decision, ask before the first push there).

## Layout fact that drives the mechanics

We moved every file into layer folders (R0–R8). `main` still has the flat layout (`src/Backup/*.cs`,
`src/Core/*.cs`). Git follows renames for edited files, but the 51 files `main` *added* land at the
old flat paths and must be moved into the folder layout by hand (see "Placement" below).

## Area by area

| Area | `main` (Codex) | `Claude_BraveBackup` | Result |
|---|---|---|---|
| Transaction core (`RestoreTransaction`) | Restart-record store, pause via `CancellationToken`, `HasPublishedSafety`, `OperationId` | Passwordless `Unprotected` mode (plain framing) for the automatic safety backup | Take `main`'s file; re-apply our `Unprotected` constructor and framing hooks on top; keep namespace `Core.Restore` |
| Recovery evidence, restart records, artifact inspection, codecs (`RestoreRecoveryEvidence`, `RestoreRestartRecord`, `RestoreArtifactInspection`) | Present | Absent | Take from `main` unchanged; place under `src/Core/Restore/` |
| Restart rollback, leases, directory identity, expected state (`LinuxRestartRollback`, `LinuxRestoreTargetLease`, `RestoreArtifactLease`, `RecoveryDirectoryIdentity`, `LinuxRestoreExpectedState`) | Present, same-boot rollback after app restart | Our versions of leases/identity (auto-merged where unchanged) | `main` wins; files go to `src/Platform/Recovery/Linux/` and `src/Backup/Restore/` |
| Windows file capture (`WindowsRecoveryFileCapture`) | Read-only, bounded capture | Absent | Take; `src/Platform/Recovery/Windows/`. Still no Windows restore (pending on both sides) |
| Restore session (`LinuxRestoreSession`, `BraveProfileRestorePlan`) | One Linux session + plan for all categories | `BraveProfileRestoreSession` (multi-step mutations, folder images, bookmark merge) and Application `RestoreOperation` | Single session: `main`'s `LinuxRestoreSession`/plan is the base; port our multi-step mutations and `bookmarks-merge` category onto it; `RestoreOperation` calls it. Our session class is then removed |
| Bookmarks restore | Plan, review, execution | Same, via our session | `main` backend; our Sync & Merge re-pointed at it |
| Settings restore | `BraveSettingsRestore` (79 lines) | `BraveSettingsRestore` (130 lines, tracked-pref and checksum handling verified on Brave 154) | Collision. Keep `main`'s class as the entry, fold in our checksum/tracked-pref handling and tests |
| Extensions | Local-storage restore for already-registered packages (`BraveExtensionLocalRestore`, `…RestoreAssessment`), directory exchange | Web Store reinstall via `External Extensions` drop-in plus data restore; `RestoreDirectoryPack`/`DirectoryRestoreTarget` | Keep both: `main` for data stores of registered packages; ours for reinstall. Directory images: `main`'s `LinuxFlatDirectoryImage`/checkpoint wins; ours kept only if it covers a case `main` does not (to be shown by a failing test) |
| Sessions | Direct native snapshot restore (`BraveNativeSessionRestore`), verified plaintext only | Export in Brave's own import format, no native writes | Keep both: direct restore where `main` verified it; export stays the path for Windows, encrypted or unverified destinations |
| Tab Manager Plus | Saved-window restore into an eligible 7.0.0 store | Export for the extension's own import | Collision on `BraveTabManagerPlusRestore`; keep `main`'s class, keep our export under its existing name, both documented |
| Passwords | Linux Secret Service v11 staged restore, probes, inventory preview | Plaintext CSV export with warning/confirmation | Keep both (they do different jobs); `main`'s restore follows rules 9 and 10 already, to be re-checked in review |
| Safety backup mode | Encrypted only | Automatic passwordless (plain framing) plus optional encrypted | Open point, see below |
| UI Restore tab | `RestorePreviewViewModel` + Review/Restart/Execution partials, safety options, password preview | `RestorePreviewViewModel` + `RestoreExecutionViewModel`, planning flags, export commands inside the new shell | Our shell and page view models stay; `main`'s review and restart screens and partials are ported into them |
| Shell / pages | Old `ShellViewModel` | New shell, Backup/Export/Sync & Merge pages | Ours wins |
| Backup, exports, Sync & Merge, Application layer, CLI | Not touched | Present | Ours, unchanged |
| Docs | New per-feature docs, `restore-completion-plan.md` | Our docs; add/add on `restore-extensions/sessions/settings` | Merge by section; keep every file, link the two plans from one place |
| Tests | New Core/Linux/Windows/UI restore tests | Our suites | Keep both; our tests re-pointed where classes move |

## Placement of `main`'s new files

| Group | Destination |
|---|---|
| `Restore*` evidence/record/inspection types in `src/Core/` | `src/Core/Restore/` |
| `ArchivedPasswordInventory` | `src/Core/Archive/` |
| `BraveSettingsRestore`, `BraveNativeSessionRestore`, `BravePassword*`, `BraveExtension*`, `BraveTabManagerPlusRestore` | `src/Backup/Categories/<Category>/` (passwords under `Passwords/Restore/`) |
| `BraveProfileRestorePlan`, `LinuxRestoreSession`, `LinuxRestartRollback`, `LinuxRestoreDirectoryCheckpoint`, `LinuxFlatDirectoryImage`, `RestoreArtifact*` | `src/Backup/Restore/` |
| `WindowsRecoveryFileCapture`, `Linux*Metadata`, `RecoveryDirectoryIdentity`, `SqliteMemoryImage` | `src/Platform/Recovery/…` and `src/Core/Data/` as already laid out |
| `RestorePreviewViewModel.*.cs`, `PasswordRestorePreview` | `src/UI/ViewModels/` (as today) |

Namespaces follow the folders, as in the existing layout; `Architecture.Tests` must stay green.

## Open decision: automatic safety backup without a password

`main` authenticates its restart records and rollback with the safety password. Our automatic safety
backup has none. Until a design exists, restart rollback applies to encrypted safety backups only and
the plain mode keeps in-app rollback. A proposal to cover the plain mode (an app-local key kept in the
user's data folder, bound to the record) will be written separately and not implemented in this merge.

## Execution order

1. Docs and `.gitattributes` (take both, no code).
2. Core: transaction, evidence, records, inspection; move into folders; build.
3. Platform recovery and Windows capture; build.
4. Backup restore plan/session and category restores; unify the session; settings and Tab Manager Plus collisions.
5. Application `RestoreOperation`, Sync & Merge merge session, extensions reinstall re-pointed.
6. UI: port review/restart screens and safety options into the new shell.
7. Tests: both sets running; fix duplicates; smoke runner.
8. Gate: every test project and the smoke runner pass, backup format versions unchanged and
   backward compatible, docs and `HANDOFF.md` updated.

Each step is its own commit on a temporary branch `merge/main-into-claude`, built and tested before the next.
