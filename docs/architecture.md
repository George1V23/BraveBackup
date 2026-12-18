# Architecture

BraveBackup backs up, restores, exports and merges the data of Brave browser profiles (Bookmarks, Settings, Extensions, Sessions, Tab Manager Plus saved
windows, Passwords), offline, on Windows 10/11 and Linux. This note describes the layers, what each project owns and the rules between them. The rules in
`AGENTS.md` (no write into a running profile, safety backup before every write, protected passwords by default, no invented Brave formats) apply to all of it.

## How the application works

- At start-up the app detects every Brave installation and lists it in the left sidebar. Selecting one shows its tabs: **Backup**, **Restore**, **Export**,
  **Import** and **Profiles**.
- The **ALL INSTALLATIONS** block opens pages and windows that cover every installation: **Backup**, **Export** and **Sync & Merge** (its own window,
  [sync-merge.md](sync-merge.md)). **About** is a small dialog.
- Exports produce the files Brave, or the extension, produces by hand: bookmarks as Netscape HTML, passwords as Brave's CSV, Tab Manager Plus as the extension's
  own file, extensions as a list (optionally a ZIP of unpacked extensions). See [native-exports.md](native-exports.md).
- Bringing data back: **Restore** replaces whole categories from a backup; **Sync & Merge** copies chosen bookmarks and settings between installations,
  backups and export folders. The **Import** tab explains this and opens Sync & Merge.
- One write pipeline: Restore and Sync & Merge build new file images and apply them through the restore transaction (safety backup, journal, pause,
  rollback). The engine keeps its name because its journal is a persisted format.
- Vertical category slices: each category owns its capture, export, restore writer and comparer in one folder of Backup.

## Layers

Dependencies point downward.

```text
UI ──┐
     ├── Application ── Backup ──┬── Extensions/TabManagerPlus
CLI ─┘                           ├── Platform ── Core
                                 └── Core
```

| Project (namespace root) | Owns | Must not contain |
|---|---|---|
| **Core** (`BraveBackup.Core`) | archive envelope, manifest and per-category validation (`Archive`, `Archive.Formats`), portable models (`Portable`), the restore transaction engine and its interfaces (`Restore`), sensitive buffers (`Security`), generic SQLite image assembly (`Data`) | OS APIs; Brave/Chromium paths or formats; project or package dependencies |
| **Platform** (`BraveBackup.Platform`) | OS implementations: host directories and PATH (`Host`), process observation (`Processes`), safe file access and the Sync & Merge working area (`Files`), keyring and DPAPI (`Secrets`), native in-memory SQLite and its packages (`Sqlite`), restore recovery for Linux and Windows (`Recovery`, selected by `RecoveryPlatform`) | Brave formats or paths |
| **Extensions/TabManagerPlus** | offline LevelDB reader (`Storage`) and the typed saved-window parser | other Brave data |
| **Backup** (`BraveBackup.Backup`) | Brave installation and profile discovery (`Discovery`), one folder per data category under `Categories`, the archive writer and inspector (`Archive`), restore context, guards and sessions (`Restore`), export destination policy (`Export`), Sync & Merge sources, comparison and write plans (`Compare`) | UI types; direct OS calls (uses Platform) |
| **Application** (`BraveBackup.Application`) | use cases shared by both front ends: restore state machine, backup, bookmark export | UI framework types; OS APIs; Brave file formats |
| **UI** (`BraveBackup.UI`) | Avalonia views and view models, dialogs and pickers, avatars, the Sync & Merge windows | business rules; direct file access for operations |
| **CLI** | console front end; usable without the UI project | references to UI |
| **SyncMerge** | executable that opens only the Sync & Merge window | anything but start-up |

Notes:

- **Namespaces follow folders** and match the assembly, for example `BraveBackup.Backup.Categories.Bookmarks`. Nothing persisted depends on
  .NET type names, so renames never affect archive or journal formats.
- **Dependency injection** (Microsoft.Extensions.DependencyInjection) lives in the composition roots only (UI: `App.axaml.cs`, CLI: `Program.cs`). The other
  projects use plain constructor injection.
- **Platform references Core** because it implements Core's restore interfaces; Core never references Platform, Backup, Application or UI.
  `Architecture.Tests` enforces these rules.
- **Backup owns browser knowledge, Platform owns the OS.** `HostEnvironment` centralizes host calls; browser path conventions and launcher definitions stay in
  Backup, where injected filesystem, registry and version delegates let Windows and Linux detection tests run without touching browser data.
- **Application** exposes `RestoreOperation`, `BackupOperation`/`BackupRequest`/`BackupOutcome`/`BackupConsents`/`BackupRules` and `BookmarkExport`; the UI
  uses Backup's model types (`BraveAppInfo`, `BraveProfileInfo`) directly.
- **Password storage** keeps the split from [the snapshot note](passwords-snapshot.md): generic database/WAL image assembly in Core, native in-memory SQLite and
  its pinned packages in Platform, Brave password schema and capture policy in Backup.
- **Tab Manager Plus** capture and archive integration: [tabmanagerplus-backup.md](tabmanagerplus-backup.md). Core owns the generic v5 envelope checks without
  referencing the TabManagerPlus project; the UI supplies per-operation consent and feedback.
- **Categories.** Core validates the browser-independent shape of every category payload and the manifest ladder; Backup owns the Brave-specific parts
  (the seven-key Settings allowlist, raw Extensions snapshots and extension id/manifest rules, Chromium session-format replay, source selection and
  stopped-browser policy); Platform owns native file-type inspection, safe read flags and process observation. Older archive versions stay readable. See
  [Settings](settings-backup.md), [Extensions](extensions-backup.md), [Sessions](sessions-backup.md), [Tab Manager Plus](tabmanagerplus-backup.md) and the
  [archive contract](archive-format.md).

### Restore ports

Core owns the interfaces; Platform implements them; Backup supplies the Brave-specific parts.

| Interface (Core, `BraveBackup.Core.Restore`) | Implemented by | Purpose |
|---|---|---|
| `IRestoreTransactionStore` | `RestoreTransactionStore` (Backup) | the engine's storage contract |
| `IRestoreTargetState` | `LinuxRestoreExpectedState`, `WindowsRestoreExpectedState` (Platform) | retained target file: verified read, guarded publish |
| `IRestoreArtifacts` | `RestoreArtifactLease` (Linux), `WindowsRestoreArtifacts` (Platform) | owned encrypted safety and journal artifacts |
| `IRestoreArtifactScope` | `RestoreArtifactScope` (Backup) | frozen artifact paths and their validation; Backup keeps it because `ExportDestinationGuard` knows Brave data markers |
| `IRestoreSourceVerifier` | `BraveRestoreContext` (Backup) | source archive, path and browser-state checks before writes |

`RecoveryPlatform` (Platform) is the only place that selects the Linux or Windows implementation; Backup does not call `OperatingSystem.Is*` for restore.
The engine's behavior and its journal and safety formats are in [restore-safety-v1.md](restore-safety-v1.md).

### Sync & Merge

Sources (`ICompareSource`: installed Brave, backup, export folder) copy what they read into a `CompareWorkspace` (Platform) and expose `CompareNode` trees
(`Backup/Compare`). `NodeComparer` pairs and orders them; `BookmarksCopyPlan` and `SettingsCopyPlan` build the new file images; a live profile is written by
`BraveFileWriteSession` (Backup/Restore) through the same guarded restore engine, a backup or export folder by `ArchiveWriteBack`/`ExportWriteBack`. The UI
view models (`CompareWindowViewModel`, `BookmarksCompareViewModel`, `LeafCompareViewModel`, all on `AlignedTreesViewModel`; the two that write share
`ApplyingCompareViewModel`) hold no file-format knowledge. Details: [sync-merge.md](sync-merge.md), [sync-merge-alignment.md](sync-merge-alignment.md).

## Tests

| Project | Contents |
|---|---|
| `Core.Tests` | archive envelope, formats and validation, portable formats, restore engine with synthetic ports |
| `Backup.Tests` | Brave discovery and all category backup tests, the archive characterization snapshots (`Characterization/`), Sync & Merge sources and write plans (`Compare/`) |
| `Application.Tests` | use cases against synthetic archives and the real engine |
| `UI.Tests` | view models (including the Sync & Merge windows in `Compare/`) and Avalonia bootstrap |
| `Architecture.Tests` | assembly dependency rules |
| `Linux.Tests`, `Windows.Tests` | OS-specific behavior; Windows tests are skipped on Linux |
| `TestSupport` | helpers shared by test projects |

Synthetic fixtures live once in `tests/Fixtures`. The opt-in runners in `tests/Manual` open real Avalonia windows and are not part of the solution or CI:
`SyncMergeSmoke` (the Sync & Merge window on a temporary copy of `tests/Fixtures/SampleBrave`), `PasswordUiSmoke` ([smoke test](passwords-ui-smoke.md)),
`SampleDataGenerator` (rebuilds the sample backups and exports) and `PasswordRestoreProbe` (driven by its `probe.py`).

Archive characterization snapshots in `tests/Backup.Tests/Characterization/Snapshots/` describe 14 real archives (every format version, plain and encrypted).
If a change alters a snapshot, that is a behavior change: investigate first, and regenerate with `BRAVEBACKUP_UPDATE_SNAPSHOTS=1` only after a reviewed,
intended change.

## Export protection

`ExportDestinationGuard.Validate` returns a normalized output path or throws before writing.
It protects standard Browser/Origin channel roots, supplied custom roots, and directories
identified by existing `Local State`, `Preferences`, `Secure Preferences`, `Bookmarks` or
`Login Data` markers. UI supplies all detected roots and the selected profile; CLI supplies
the selected profile. Direct exporter calls also run the standard-root/marker checks.

Symbolic-link/reparse-point destinations or ancestors are rejected conservatively. Backups
must be written through an ordinary filesystem path outside browser data. An unmarked,
nonstandard custom root cannot be inferred: callers must pass it to the guard. This check
does not defend against another process maliciously replacing directories between checks.

Both synchronous and asynchronous bookmark exports serialize before opening the destination,
write a newly created temporary sibling, revalidate, and replace the destination only after
the write completes. Failed/cancelled writes remove their temporary file; an existing backup
is retained until replacement. Replacing an entry rather than truncating it also avoids
modifying a profile through an existing hard link. Atomic rename is not a promise of
power-loss durability. An export never writes into browser data; changing a profile is a
separate, guarded Restore or Sync & Merge operation.

## Compatibility and dependencies

The bookmark-only JSON stays schema version 1 ([backup-format-v1.md](backup-format-v1.md)). `.bravebackup` archives are versions 1–8
([contract](archive-format.md)); every older version stays readable. Platform owns private backup file creation and opening completed destination folders.

No NuGet package was added for Sync & Merge. The xUnit Visual Studio adapter is pinned to 2.8.0, the version already resolved in the baseline, to avoid NU1603
fallback warnings.

## Development notes and open items

- Global `core.autocrlf=input`: byte-exact fixtures need `-text` in `.gitattributes`; move those entries with their fixtures.
- The developer's real Brave usually runs: use scratch `HOME`/`XDG_CONFIG_HOME` and synthetic data only.
- Windows code compiles on Linux but has not been validated natively: restore recovery of an absent destination file and artifact locking
  (`RecoveryPlatform`, `WindowsRecoveryDirectoryIdentity`), and everything Sync & Merge writes on Windows.
- Not yet run against a real Brave profile: the direct Sessions, Tab Manager Plus, Passwords and extension Local-store restores; and the Brave Origin
  product string against a backup made by a real Origin installation.
