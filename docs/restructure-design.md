# Restructure design (approved 2026-11-21)

This is the agreed target structure for the solution and the order in which existing code moves there.
Restructuring steps (R0–R8) change **no behavior, archive format or safety behavior**; every commit keeps
the full test suite green. Feature steps (F1–F4) come afterwards, each with its own review checkpoint.
Progress is tracked in [HANDOFF.md](HANDOFF.md).

## How the application is meant to work

- At start-up the app detects every Brave installation and lists it in the left sidebar.
- **Per installation:** selecting an installation shows the tabs Backup, Restore, Export and Import for it.
- **All installations:** buttons at the bottom of the sidebar open Export, Backup and Sync & Merge pages
  that cover every detected installation. Sync & Merge implements [the diff/merge scope](diff-merge-future.md).
- Exports produce the same files Brave (or the extension) produces when the user exports manually:
  bookmarks as Netscape HTML, passwords as Brave's CSV, TabManagerPlus as the extension's own export.
  Brave has no native extensions export, so extensions are exported as a documented list (default)
  and, optionally, as a ZIP of unpacked extension folders loadable through "Load unpacked".

Three ideas follow from this:

1. **Scope.** Every operation runs on a *scope*: one or more installations, each with selected profiles.
   The per-installation tab and the all-installations page share one view model and one use case.
2. **One write pipeline.** Restore, Import and Merge all produce new file images for target profiles and
   apply them through the existing `RestoreTransaction` (safety backup, journal, pause, rollback).
   The engine keeps its name because its journal is a persisted format.
3. **Vertical category slices.** Each category (bookmarks, settings, extensions, sessions, TabManagerPlus,
   passwords) owns its capture, native export, restore writer and, later, its comparer in one folder.

## High-level design

```text
   UI ──┐                       presentation: view models, dialogs, scope picking
        ├──► Application        use cases: discover, backup, export, restore, import, merge;
  CLI ──┘        │              restore state machine; consent/progress ports
                 ▼
               Backup ──► Extensions/TabManagerPlus     Brave knowledge, one folder per category
                 │  └──► Platform ──► Core              Platform implements Core ports
                 └─────────────────► Core               archive format, models, write engine
```

| Project | Owns | Must not contain |
|---|---|---|
| Core | archive envelope/manifest/validation, portable models, restore transaction engine and its ports, sensitive buffers | OS APIs, Brave/Chromium paths or formats |
| Platform | OS implementations of Core ports: host directories, process observation, file safety, secret stores, recovery metadata and directory identity, SQLite loading | Brave formats or paths |
| Extensions/TabManagerPlus | offline LevelDB reader, saved-window model, (later) the extension's export format | other Brave data |
| Backup | Brave discovery, per-category capture/export/restore writers, archive writer, restore context and guards | UI, OS APIs (uses Platform) |
| Application | use cases that coordinate Backup for UI and CLI, operation scope, restore/merge state machines, consent and progress ports | Brave formats, OS APIs, UI types |
| UI | Avalonia views and view models, dialog and picker services | business rules, direct file access |
| CLI | console front end over Application | references to UI |

The AGENTS.md rules stay intact. One line naming the Application project is added to AGENTS.md when the
project is created (R5).

## Low-level design: namespaces and migration map

Namespaces follow folders. Assembly names stay `Core`, `Backup`, `Platform`, `UI`, `CLI`, `TabManagerPlus`.
Nothing persisted depends on .NET type or namespace names (checked 2026-11-18); `ViewLocator`'s
`ViewModel`→`View` naming convention is preserved.

### Core (`BraveBackup.Core.*`)

| Current file | Target |
|---|---|
| `ArchiveEncryption`, `ArchiveManifest`, `ArchiveZipGuard`, `BackupArchive` | `Core/Archive/` (`BackupArchive.Validate` splits into `Archive/Validation/*` per category in R7) |
| `CsvPasswordArchiveFormat`, `ExtensionSavedWindowsArchiveFormat`, `ExtensionSnapshotInventory`, `PasswordArchiveFormat`, `RawPasswordArchiveFormat`, `SessionArchiveFormat` | `Core/Archive/Formats/` |
| `BackupModel`, `PortableSession`, `PortableSettings`, `PortablePasswords`, `PasswordPayloadFormat`, `PasswordCsvFormat`, `PasswordCsvValidation` | `Core/Portable/` |
| `RestoreTransaction`, `RestoreSafetySnapshot` | `Core/Restore/` (+ new ports in R4: `IRestoreSourceVerifier`, `IProcessObserver`, `IRecoveryPlatform`) |
| `SensitiveBytes`, `SensitiveUtf8` | `Core/Security/` |
| `SqliteSnapshotImage` | `Core/Data/` |

### Platform (`BraveBackup.Platform.*`, references Core from R4)

| Current file | Target |
|---|---|
| `HostEnvironment` | `Platform/Host/` |
| `ProcessPresenceProbe` | `Platform/Processes/` |
| `BackupFileOperations`, `SnapshotFileAccess` | `Platform/Files/` |
| `LinuxSecretService`, `WindowsDpapi` | `Platform/Secrets/` |
| `SqliteMemoryImage` | `Platform/Sqlite/` |
| `LinuxRecoveryMetadata`, `RecoveryDirectoryIdentity` | `Platform/Recovery/Linux/` |
| `WindowsRecoveryDirectoryChain`, `WindowsRecoveryDirectoryIdentity`, `WindowsRecoveryFileTarget`, `WindowsRecoveryMetadata` | `Platform/Recovery/Windows/` |
| from Backup: `LinuxRestoreExpectedState`, `LinuxRestoreFileCapture`, `LinuxRestoreTargetLease`, `RestoreArtifactLease` | `Platform/Recovery/Linux/` (R4) |
| from Backup: `WindowsRestoreArtifacts`, `WindowsRestoreExpectedState` | `Platform/Recovery/Windows/` (R4) |
| `RecoveryTestAccess` (assembly attribute) | stays at the project root |

These classes only depend on Brave code through `BraveRestoreContext`; R4 replaces that with the Core port
`IRestoreSourceVerifier`, which `BraveRestoreContext` implements. A single `IRecoveryPlatform` chosen at
start-up replaces the `OperatingSystem.Is*` switches in `BraveBookmarksRestore`, `RestoreTransactionStore`
and `RestoreArtifactStorage`.

### Backup (`BraveBackup.Backup.*`; today these use `BraveBackup.Core`)

| Current file | Target |
|---|---|
| `BraveAppDetector`, `BraveAppInfo`, `BraveProfileFinder`, `BraveProfileLocator`, `BraveProfileSummaryReader`, `BraveProfileDetailsReader`, `BraveProfileCategoryAvailability` | `Backup/Discovery/` |
| `BraveBookmarksParser`, `BraveBookmarksExporter`, `BraveBookmarksHtmlExporter`, `BraveBookmarksRestore` | `Backup/Categories/Bookmarks/` |
| `BraveSettingsBackup` | `Backup/Categories/Settings/` |
| `BraveExtensionBackup` | `Backup/Categories/Extensions/` |
| `BraveSessionBackup`, `BraveSessionDecoder` | `Backup/Categories/Sessions/` |
| `BraveTabManagerPlusBackup`, `BraveTabManagerPlusCapture` | `Backup/Categories/TabManagerPlus/` |
| `BravePasswordCapture`, `BravePasswordDatabase`, `BravePasswordSnapshot`, `BraveRawPasswordSnapshot`, `BravePortablePasswords`, `PasswordBackupCapture`, `PasswordBackupOptions` | `Backup/Categories/Passwords/Capture/` |
| `BravePasswordCrypto`, `BraveLinuxPasswordKey`, `BraveWindowsPasswordKey` | `Backup/Categories/Passwords/Crypto/` |
| `BravePasswordCsvExport`, `BravePasswordCsvFacet`, `BravePasswordCsvNotes`, `BravePasswordCsvOrigin`, `BravePasswordCsvProjection`, `BraveOfflineCsvGroups`, `PasswordCsvArchiveWarning`, `PasswordCsvFileExport` | `Backup/Categories/Passwords/Csv/` |
| `BraveAffiliationDatabase`, `BraveAffiliationSnapshot`, `BravePublicSuffix` | `Backup/Categories/Passwords/Affiliation/` (`Resources/` stays; its `LogicalName` is fixed) |
| `BraveArchiveBackup`, `BraveArchiveInspection` | `Backup/Archive/` (R7: orchestrator over one `ICategoryCapture` per category; the four capture-session types share a base) |
| `BraveRestoreContext`, `BraveRestoreTargetGuard`, `RestoreTransactionStore`, `RestoreArtifactScope`, `RestoreArtifactStorage` | `Backup/Restore/` |
| `ExportDestinationGuard` | `Backup/Export/` |

### Extensions/TabManagerPlus (`BraveBackup.Extensions.TabManagerPlus.*`)

`OfflineLevelDb` → `Storage/`; `SavedWindows`, `SavedWindowPayload` → `SavedWindows/`; the extension's export
format goes to `Export/` in F2 (research note and fixture first, per AGENTS.md rules 11–12).

### Application (`BraveBackup.Application.*`, new in R5)

| Folder | Contents | Comes from |
|---|---|---|
| `Scope/` | `OperationScope` (installations with selected profiles) | new |
| `Discovery/` | installation catalog with refresh and preserved selection | `ShellViewModel` refresh logic |
| `Backup/` | backup use case, size/summary inputs | `ShellViewModel.Backup` orchestration |
| `Export/` | per-category export use case | `MainViewModel`, `PasswordCsvExportViewModel` orchestration |
| `Restore/` | restore planner and the restore state machine (Idle→Reviewing→Preparing→Running→Paused→RollingBack→…) | `RestorePlanningViewModel`, `RestoreExecutionViewModel` |
| `Interaction/` | `IUserConsent` (plaintext/unencrypted confirmations), progress reporting | the seven `Confirm*` callbacks set in `MainWindow.axaml.cs` |
| `Import/`, `Merge/` | later (F-steps) | — |

### UI (`BraveBackup.UI.*`; today `UI`)

`Shell/` (navigation only), `Sidebar/` (installations, later global actions), `Workspaces/Installation/{Backup,Restore,Export,Import}`,
`Workspaces/Global/{Backup,Export,SyncMerge}` (F-steps), `Services/` (dialog and picker services implementing
Application ports). R6 splits `ShellViewModel` (+ its `.Backup` partial) and `MainWindow.axaml` into one view model
and view per page, and folds `MainViewModel`'s `AppChannelItem`/`ProfileItem` into the shared installation model.

### CLI (`BraveBackup.Cli`)

`Program.cs` keeps its current interactive behavior but uses Application services through a small composition root.

### Tests (done in R3)

| Project | Contents |
|---|---|
| `Core.Tests` | archive envelope/format validation, portable formats, restore engine with synthetic ports, snapshot platform tests |
| `Backup.Tests` | former `Brave.Tests` plus the Brave, password, session, extension, TabManagerPlus (including the TabManagerPlus project's own reader tests) and archive characterization tests |
| `UI.Tests` | view-model tests and Avalonia bootstrap (former `Shell*`, `Restore*ViewModel`, `BackupOptions*`, `MainViewModel`, `PasswordCsvExportViewModel` tests) |
| `Architecture.Tests` | assembly dependency rules |
| `Linux.Tests`, `Windows.Tests` | unchanged apart from namespaces |
| `TestSupport` | non-test library for helpers shared across test projects (synthetic profile and session fixtures); no NuGet packages |
| `Application.Tests` | added with the Application project in R5 |

Fixtures live once in `tests/Fixtures` and are linked into `Core.Tests`, `Backup.Tests` and `UI.Tests`, which copy them next to the
test assembly. `.gitattributes` keeps byte-exact vectors `-text`. Linux-only fixtures stay in `tests/Linux.Tests/Fixtures`.

## Restore ports (implemented in R4)

Core owns the interfaces; Platform implements them; Backup supplies the Brave-specific parts.

| Interface (Core, `BraveBackup.Core.Restore`) | Implemented by | Purpose |
|---|---|---|
| `IRestoreTransactionStore` | `RestoreTransactionStore` (Backup) | the engine's storage contract |
| `IRestoreTargetState` | `LinuxRestoreExpectedState`, `WindowsRestoreExpectedState` (Platform) | retained target file: verified read, guarded publish |
| `IRestoreArtifacts` | `RestoreArtifactLease` (Linux), `WindowsRestoreArtifacts` (Platform) | owned encrypted safety and journal artifacts |
| `IRestoreArtifactScope` | `RestoreArtifactScope` (Backup) | frozen artifact paths and their validation; Backup keeps it because `ExportDestinationGuard` knows Brave data markers |
| `IRestoreSourceVerifier` | `BraveRestoreContext` (Backup) | source archive, path and browser-state checks before writes |

`RecoveryPlatform` (Platform) is the only place that selects the Linux or Windows implementation (`OpenTarget`, `AcquireArtifacts`,
`CaptureMetadata`, `CanCreateFromSibling`); Backup no longer calls `OperatingSystem.Is*` for restore. `RestoreArtifactStorage`
(bounded encrypted artifact I/O) moved to Platform with the OS classes. Platform now references Core (never Backup or UI);
`Architecture.Tests` enforces this and that Core references neither Platform, Backup nor UI.

## Application layer (R5, in progress)

`src/Application` (`BraveBackup.Application.*`) holds the use cases that both front ends share. It references Backup only and contains no
UI framework types (`Architecture.Tests` checks this). The UI and CLI reference Application (the CLI's interactive menu still calls Backup services directly; new CLI commands will use the use cases); the UI still uses Backup's *model* types
(`BraveAppInfo`, `BraveProfileInfo`) directly, but orchestration moves behind Application one use case at a time.

| Use case | State |
|---|---|
| Restore flow: `RestoreOperation` (review → confirm → run → pause/resume → rollback → report), `RestorePhase`, `RestorePlannedItem`, `RestoreChecklistEntry`, `RestoreSessionFactory` | done |
| Backup: `BackupOperation.RunAsync(BackupRequest, BackupConsents, progress, token)` → `BackupOutcome`; `BackupRules` (destination and category checks) | done |
| Bookmark export: `BookmarkExport.ExportAsync` and `BookmarkExportFormat` (the password CSV export keeps its Backup-level `PasswordCsvFileExport`) | done |
| Installation catalog and operation scope (`OperationScope`) | deferred to F1: no consumer exists until the global pages are built; `BraveBackupSelection` already carries installations with selected profiles |

`RestoreOperation` raises `Changed` after every state change; `RestoreExecutionViewModel` mirrors its state into bindable properties,
gates commands on the planning/safety models, and supplies the UI-thread dispatcher (`post`), the session factory and the pickers.
Engine progress arrives on the engine thread and is marshalled through the injected `post`. Backup works the same way: the view model freezes the form into an immutable `BackupRequest`, `BackupOperation` runs the archive writer
and maps success, cancellation or an expected failure to a `BackupOutcome` with sanitized text, and the view model shows it and clears its
secret fields. `BackupConsents` is a plain record of optional per-operation callbacks (overwrite, unencrypted extension/session/TabManagerPlus
data, raw password preservation, CSV save); a missing callback means "declined" (and blocks CSV), exactly as before. Callbacks run on the
archive worker, so the host dispatches its own UI. `Application.Tests` drives the operations
against synthetic archives with the real engine; `UI.Tests` keep covering the view model on top of it.

## Step order

| Step | Change | Safety net |
|---|---|---|
| R0 | this document, HANDOFF.md, docs index, stale statuses fixed | — |
| R1 | characterization tests: archive writer manifest/entries per category mix, validator across v1–v8 | new tests pass on old code |
| R2 | namespaces and folders for Core, Backup, Platform, TabManagerPlus, UI, CLI | build + full suite |
| R3 | split test projects | test count unchanged |
| R4 | Core ports, Platform→Core, OS restore classes into Platform (Windows compiled, not natively validated) | full suite, Linux restore tests |
| R5 | Application project; use cases and restore state machine leave view models; UI and CLI reference Application | moved tests + new Application tests |
| R6 | one view per page (done); one view model per page, scope-aware, moves to the start of F1 with the shell rework | UI tests, native smoke, tab screenshots |
| R7 | archive writer and validator split per category | R1 characterization tests |
| R8 | architecture.md and feature docs updated | — |
| F1 | new shell: global sidebar actions, tab set, sidebar checkmarks removed, Restore destinations limited to the active installation | **F1a and F1b done 2026-11-24** (sidebar actions, tabs, About dialog; Backup page view model); review checkpoint pending |
| F2 | native exports: TabManagerPlus, then extensions (list + unpacked ZIP) | **done 2026-11-24**, see [native-exports.md](native-exports.md); research notes, fixtures |
| F3 | global Backup and Export pages | **done 2026-11-24** (Backup since F1a; Export page in F3, see [native-exports.md](native-exports.md)); review checkpoint pending |
| F4 | Sync & Merge: read-only Compare, then Apply through the write pipeline | **F4a Compare and F4b Apply done 2026-11-24** ([sync-merge.md](sync-merge.md)); F4c backup-file source done; review checkpoint pending |

## Decisions recorded

- 2026-11-21: option C (Application project plus the Platform→Core edge), namespace renames, test project split,
  and the archive writer/validator split are approved.
- Extensions export: list (default) plus optional unpacked ZIP.
- Sidebar bulk-export checkmarks are removed in F1; global pages pick installations and profiles themselves.
- Restore destinations are limited to the active installation (changes reviewed control 6 of
  [restore-ui-review.md](restore-ui-review.md); approved). Moving data between installations is Sync & Merge.
- Open for F1: Settings and About. Proposal: About becomes a small dialog (app version, third-party licences,
  what data the app touches); the Settings tab is removed until a real default (backup folder, safety folder,
  compression) is wanted; Backups management becomes app-wide and stays unreviewed.

## F1a outcome (2026-11-24)

- Sidebar: the bulk-export checkmark, double-click/Shift+Space toggle and **Export All** are gone. An **ALL INSTALLATIONS** block holds **Backup**, **Export** and
  **Sync & Merge**, and **About** sits below it. Choosing an installation returns to its tabs.
- Global **Backup** is the existing backup form over every installation (`ShowGlobalBackup`, `GlobalPage.Backup`); the page picks profiles itself. Global **Export**
  (F3) and **Sync & Merge** (F4) are placeholders that say so.
- Installation tabs: Backup, Restore, Export, Import, Profiles. The **Settings** tab is removed until a real default is wanted; the **Backups** tab is removed (app-wide
  backup management stays unreviewed); **About** is a small dialog (version, what the app touches, no tie to Brave Sync, licences location). These three follow the
  proposal recorded above; the user has not objected, and they can be reversed at the F1 checkpoint.
- Not yet (F1b): one view model per page (`ShellViewModel` still carries Backup, Profiles and Export state; ~100 tests bind to it) and a profile/installation catalog
  with `OperationScope` for F3/F4.

## F1b outcome (2026-11-24)

- `BackupPageViewModel` now owns the Backup page: scope (`BackupInstallations`), form `Options`, summaries, validation, the consent callbacks and the running backup
  (`CreateBackupAsync`, `CancelBackup`, report, folder). It reads installations through the small `IBackupHost` interface that `ShellViewModel` implements, and raises
  `StateChanged` for the status bar. `ShellViewModel` keeps discovery, activation, global pages, the Export state, `RestorePreview` and the status bar
  (it shrank from ~800 to ~430 lines across two files to one). `BackupView` binds to `shell.Backup` (installation tab and global page share the one instance).
- Restore (`RestorePreviewViewModel`) and Export (`MainViewModel`, `PasswordCsvExportViewModel`) were already separate page view models; Profiles is a view over shell state.
- The catalog/`OperationScope` idea is dropped: `BraveBackupSelection` (installation + selected profiles) already is the scope the pipeline takes, and a second type
  would have no consumer. F3/F4 can build their selections from `InstallationViewModel`s through `IBackupHost`-style hosts the same way.
- Behavior unchanged: all tests (UI tests re-pointed from `shell.X` to `shell.Backup.X`) and the native smoke runner (67 PASS) pass.
