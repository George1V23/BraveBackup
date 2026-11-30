# Merge reconciliation: `main` (Codex) into `Claude_BraveBackup`

Status: **complete** (merged and ported 2026-11-30 to 2026-12; work continues on `main`). The sections below keep the plan as it was proposed; "Outcome" and "Port progress" record what was done. Safety tag: `pre-main-merge`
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

## Decision: automatic safety backup without a password (resolved)

`main` authenticates its restart records and rollback with the safety password. Our automatic safety
backup has none. Until a design exists, restart rollback applies to encrypted safety backups only and
the plain mode keeps in-app rollback. The automatic passwordless backup stays the default (user decision); the passwords restore requires the encrypted safety backup. An app-local key for the plain mode was considered and not adopted.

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

## Outcome of the merge (2026-11-30, branch `merge/main-into-claude`)

Merged `origin/main` (`6441252`) into `Claude_BraveBackup`. Build and every test project pass
(Core 146, Backup 876, Linux 114 + 4 skipped, Application 53, UI 196, Windows 26 + 10 skipped, Architecture 2);
the manual UI smoke runner passes.

**Taken from `main` and placed in the layer folders:** restart/recovery evidence, restart records, artifact
inspection and the restart-rollback code (`src/Core/Restore`, `src/Backup/Restore`, `src/Platform/Recovery`),
`LinuxRestoreSession` and `BraveProfileRestorePlan`, native Sessions, Tab Manager Plus saved-window, extension
Local-store and Linux password restore (`src/Backup/Categories/*`), the Windows read-only file capture, and their tests.

**Reconciled by hand**

| Item | Resolution |
|---|---|
| `RestoreTransaction` | `main`'s version plus our plain-framing `Unprotected` constructors (both take an operation ID). |
| `RestoreArtifactScope` | One class: restart record path added; `unprotected` selects `.backup` names, `.encrypted` otherwise. |
| `BraveRestoreContext` | Three checks in one: `Verify` (full hash), `VerifyQuick` (stamp) and `VerifyRecovery` (no source). |
| Linux target classes | `LinuxRestoreExpectedState` implements both our `IRestoreTargetState` and `main`'s `ILinuxRestoreTarget` (now a public interface in `Platform.Recovery.Linux`). `RecoveryDirectoryIdentity` uses `main`'s guarded publish; our two non-exclusive helpers stay as thin wrappers. |
| `BraveSettingsRestore` | Ours stays. `ApplyReviewed` adds `main`'s checks (empty source, wrong value type, non-dictionary parent, key held in Secure Preferences). **Divergence:** a key recorded as absent in the backup is removed (user decision, 2026-11-23); `main`'s test was changed to expect that. |
| `BraveTabManagerPlusRestore` | Ours keeps the export reader; `main`'s restore is `BraveTabManagerPlusLocalRestore`. |
| `BackupArchive` | Our folder layout and per-category validators plus `main`'s password inventory callback. |
| Docs | Add/add files kept under both names: `restore-settings-engine.md`, `restore-extensions-store-install.md`, `restore-sessions-export.md` are ours; `restore-settings.md`, `restore-extensions.md`, `restore-sessions.md` are `main`'s. |
| Safety backup | Automatic plain backup stays the default (user decision, 2026-11-23); the encrypted choice and restart rollback use `main`'s path. |

**Open points at merge time** (all resolved, see Port progress): the parked Codex Restore tab, the two restore sessions, and the missing restart rollback for
plain safety backups. The last one stays by decision: restart rollback applies to encrypted safety backups only; the plain mode keeps in-app rollback.

## Port progress

| Step | State |
|---|---|
| 1. Transaction store: rollback without the source archive, guarded Linux publish, restart record for encrypted restores | done (`8cee300`); the operation ID now names the artifacts and the transaction alike, so a record finds its own operation |
| 2. "Roll back a previous restore" in the Restore tab (`RestartRollbackViewModel`, `BraveRestartRollback`) | done; review writes nothing, confirm re-verifies |
| 3. Direct Sessions, Tab Manager Plus, Passwords and extension Local-store restore in the Restore tab, replacing the exports there (user decision 2026-12) | done: Recheck verifies each category against the real destination (same Brave product and version required), selections travel through `BraveRestoreSelections` to the guarded engine; passwords need the encrypted safety backup and the temporary-login check; the export buttons left the Restore tab (the Export pages keep them) |
| 4. One engine | done on Linux: Restore, direct restores and the bookmark merge all run on the guarded session (`LinuxRestoreSession`). The all-folder extension restore (Local + Sync) and its folder-image code (`RestoreDirectoryPack`, `DirectoryRestoreTarget`) were removed; extension data is now Codex's Local-store restore. `BraveProfileRestoreSession` stays as the facade the app uses and keeps its own path only for Bookmarks and Settings without verified selections (any Brave version, and non-Linux hosts) |
| 5. Parked Codex restore-tab files and tests | done: `Pending/` deleted (all of it is superseded by the ported flow and remains in history at `6441252`). The five Codex tests drove its old view-model API; the Sessions flow was rewritten against ours as `DirectSessionRestoreTests` (Recheck gating, restore, rollback, refusal after review). The same flows for Tab Manager Plus and extension Local stores are `DirectTabManagerPlusRestoreTests` and `DirectExtensionRestoreTests`. The Restore tab was also checked visually with the smoke runner (`docs/screenshots/restore-*.png`) |

## Decision: Brave type and version are information, not a gate (2026-12)

The guarded engine used to require the destination to have the same Brave product and version as the backup. That is dropped. The Restore tab lists
every detected installation as a destination, preselects the one of the same type (Brave / Brave Origin x Stable / Beta / Nightly) when exactly one
matches, and shows a note when the type or the version differs. The user may restore into any installed Brave. Safety comes from what each category
verifies in the destination itself: the session file format and a single unambiguous newest slot, the registered Tab Manager Plus 7.0.0 package and
a valid Local store, a registered extension package that matches the backup, and the password store verified with the temporary login.

## Final verification and what stays open (2026-12)

Re-run on `main` after the last change: every test project passes (Core 137, Backup 877, Linux 116 + 4 skipped, Application 53, UI 214, Windows 26 + 10 skipped,
Architecture 2) and the UI smoke runner reports 0 failures. Backup format versions are unchanged; archives with per-profile category subsets are documented in
[archive-profile-categories.md](archive-profile-categories.md).

Still open, by decision or because it cannot be checked here:

- Windows restore is not validated natively (compiled and unit-tested only).
- The direct restores have not been run against a real Brave profile; the Brave Origin product-string match is unverified with a real backup.
- Sync Extension Settings are no longer restored from the Restore tab.
- Plain safety backups have no restart rollback.
