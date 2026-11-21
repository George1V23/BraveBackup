# Architecture

Layers; dependencies point downward. The target structure and its rationale are in [restructure-design.md](restructure-design.md).

```text
UI ──┐
     ├── Application ── Backup ──┬── Extensions/TabManagerPlus
CLI ─┘                           ├── Platform ── Core
                                 └── Core
```

| Project (namespace root) | Owns | Must not contain |
|---|---|---|
| **Core** (`BraveBackup.Core`) | archive envelope, manifest and per-category validation (`Archive`, `Archive.Formats`), portable models (`Portable`), the restore transaction engine and its interfaces (`Restore`), sensitive buffers (`Security`), generic SQLite image assembly (`Data`) | OS APIs; Brave/Chromium paths or formats; project or package dependencies |
| **Platform** (`BraveBackup.Platform`) | OS implementations: host directories and PATH (`Host`), process observation (`Processes`), safe file access (`Files`), keyring and DPAPI (`Secrets`), native in-memory SQLite and its packages (`Sqlite`), restore recovery for Linux and Windows (`Recovery`, selected by `RecoveryPlatform`) | Brave formats or paths |
| **Extensions/TabManagerPlus** | offline LevelDB reader (`Storage`) and the typed saved-window parser | other Brave data |
| **Backup** (`BraveBackup.Backup`) | Brave installation and profile discovery (`Discovery`), one folder per data category under `Categories` (bookmarks, settings, extensions, sessions, TabManagerPlus, passwords with `Capture`, `Crypto`, `Csv`, `Affiliation`), the archive writer and inspector (`Archive`), restore context, guards and store (`Restore`), export destination policy (`Export`) | UI types; direct OS calls (uses Platform) |
| **Application** (`BraveBackup.Application`) | use cases shared by both front ends: restore state machine, backup, bookmark export | UI framework types; OS APIs; Brave file formats |
| **UI** (`BraveBackup.UI`) | Avalonia views and view models, dialogs and pickers, avatars | business rules; direct file access for operations |
| **CLI** | console front end; usable without the UI project | references to UI |

Notes:

- **Namespaces follow folders** and match the assembly, for example `BraveBackup.Backup.Categories.Bookmarks`. Nothing persisted depends on
  .NET type names, so renames never affect archive or journal formats.
- **Platform references Core** because it implements Core's restore interfaces (`IRestoreTargetState`, `IRestoreArtifacts`); Core never
  references Platform, Backup, Application or UI. `Architecture.Tests` enforces these rules.
- **Restore ports** (Core) and who implements them are listed in [restructure-design.md](restructure-design.md#restore-ports-implemented-in-r4).
- **Application** exposes `RestoreOperation`, `BackupOperation`/`BackupRequest`/`BackupOutcome`/`BackupConsents`/`BackupRules` and
  `BookmarkExport`; the UI still uses Backup's model types (`BraveAppInfo`, `BraveProfileInfo`) directly.
- **Backup owns browser knowledge, Platform owns the OS.** `HostEnvironment` centralizes host calls; browser path conventions and launcher
  definitions stay in Backup, where injected filesystem, registry and version delegates let Windows and Linux detection tests run without
  touching browser data. Registry reads use the framework API instead of parsing `reg` output.
- **Password storage** keeps the split from [the snapshot checkpoint](passwords-snapshot.md): generic database/WAL image assembly in Core,
  native in-memory SQLite and its pinned packages in Platform, Brave password schema and capture policy in Backup.
- **TabManagerPlus** capture and archive integration: [TabManagerPlus backup](tabmanagerplus-backup.md). Core owns the generic v5 envelope
  checks without referencing the TabManagerPlus project; the UI supplies per-operation consent and feedback.

## Tests

| Project | Contents |
|---|---|
| `Core.Tests` | archive envelope, formats and validation, portable formats, restore engine with synthetic ports |
| `Backup.Tests` | Brave discovery and all category backup tests, including the archive characterization snapshots (`Characterization/`) |
| `Application.Tests` | use cases against synthetic archives and the real engine |
| `UI.Tests` | view models and Avalonia bootstrap |
| `Architecture.Tests` | assembly dependency rules |
| `Linux.Tests`, `Windows.Tests` | OS-specific behavior; Windows tests are skipped on Linux |
| `TestSupport` | helpers shared by test projects |

Synthetic fixtures live once in `tests/Fixtures`. `tests/Manual/PasswordUiSmoke` is an opt-in native Avalonia runner
([smoke test](passwords-ui-smoke.md)); it is not part of the solution or CI.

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
power-loss durability. Restore remains unimplemented and is not authorized by export.

## Compatibility and dependencies

The existing bookmark-only JSON remains schema version 1. See [backup-format-v1.md](backup-format-v1.md).
Bookmarks-only `.bravebackup` creation and verification are implemented; see
[archive v1](archive-format-v1.md). The password-data exception remains a later feature.
Existing UI and CLI bookmark exports remain usable. Platform additionally owns private
backup file creation and opening completed destination folders.

No NuGet package was added. The existing xUnit Visual Studio adapter is pinned to 2.8.0,
the version already resolved in the baseline, to eliminate NU1603 fallback warnings.
The test projects were reorganized later; see [Tests](#tests).

## Phase 2 validation (2026-11-16)

- Baseline: 84 tests passed before changes.
- After changes: 104 tests passed, zero failures; no build or package warnings.
  Command: `dotnet test BraveBackup.slnx --verbosity minimal -m:1 -nr:false -p:RestoreIgnoreFailedSources=true`.
- Independent CLI build succeeded with zero warnings/errors:
  `dotnet build src/CLI/CLI.csproj --no-restore --verbosity minimal -m:1 -nr:false`.
- New coverage includes the frozen version-1 fixture, profile/standard/custom-root
  rejection, normalized path traversal, sibling paths, symlinks/dangling links, hard-link
  replacement, temporary-file cleanup, cancellation, UI rejection and assembly boundaries.
  Platform checks cover literal command arguments, failed commands and timeout termination.
- Executed on Linux. Windows path-mapping tests run with controlled inputs; the newly
  added native Windows environment/registry test returns without native checks on Linux.
  A native Windows test run is still required before claiming Windows runtime validation.
- No real profile contents were modified. Existing discovery tests/UI-view-model tests
  may invoke read-only installation detection. No UI layout or deferred control was changed.

## Settings category increment

The Brave-specific seven-key allowlist, snapshot extraction and Settings policy verification
belong to Backup (`BraveSettingsBackup`). Core validates generic Settings payload shape
and archive-v1/v2 integrity without native preference names. Settings-only and mixed
archives use manifest v2; bookmark-only writes retain v1. See [Settings backup](settings-backup.md).

## Extensions category increment

Core validates browser-independent raw snapshot inventory and binary payload integrity
for manifest v3. Backup owns approved source paths, extension ID/manifest rules and
source-stability/stopped-browser policy. Platform owns native file-type inspection, safe
read flags and process observations. Old v1/v2 writes/reads stay compatible; see
[Extensions backup](extensions-backup.md). TabManagerPlus-specific saved-window parsing and
read-only capture and archive/UI integration are now available; see [TabManagerPlus backup](tabmanagerplus-backup.md).

## Sessions category increment

Core owns generic portable-session/native-inventory models and manifest-v4 integrity
validation. Backup owns pinned Chromium format-3 replay, source selection, bounded stable
read-only capture and native/portable consistency checks. Platform file safety is reused;
no native format decoder or OS API moved into Core. Earlier archive versions remain
compatible. See [Sessions backup](sessions-backup.md).
