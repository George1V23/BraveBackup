# Project: BraveBackup

BraveBackup is a cross-platform application for Brave browser which can
backup/restore the profiles detected with Bookmarks, Passwords, Sessions
with windows and tabs (that were opened), Extensions (and Tab Manager Plus
extension with its saved windows). It helps user to save custom data of
the detected Brave browsers and their profiles locally with option to
sync/merge the data between profiles without the need of internet.

## Architecture

Language:

- C#
- .NET 10

UI:

- Avalonia
- MVVM library: CommunityToolkit.Mvvm 8.4 (not ReactiveUI). Avalonia 12.

Targets:

- Windows 10/11
- Linux

Layers (dependencies point downward, see `docs/architecture.md`):

- UI and CLI use the Application project; Application uses Backup; Backup uses Platform, TabManagerPlus and Core; Platform uses Core.
- The Application project coordinates use cases (backup, export, restore, later import and merge) for both front ends.
  It contains no UI types, OS APIs or Brave file formats.
- Dependency injection: Microsoft.Extensions.DependencyInjection (no Generic Host).
  Purpose: one composition root per front end (UI: App.axaml.cs, CLI: Program.cs)
  to wire Application services and OS-specific Platform implementations.
  Core, Backup, Platform and Application must not reference the DI container;
  they use plain constructor injection.

Rules:

1. Must be platform-independent with no Windows/Linux APIs in Core project.
2. Brave-specific implementation belongs in Backup project.
3. OS-specific implementation belongs in Platform project.
4. TabManagerPlus belongs in its own project inside Extensions folder.
5. CLI project must remain usable without the UI project.
6. Never directly modify a live Brave profile without an explicit restore operation.
7. Never restore into a running Brave profile.
8. Restore must create a safety backup before modifying files.
9. Never log passwords, encryption keys, cookies, or secrets.
10. Protect passwords by default. Explicit user-requested plaintext CSV export is permitted,
    including inside an unencrypted backup, only after warning that saved credentials will
    be readable by anyone with file access and obtaining confirmation before saving locally.
    Never save plaintext credentials without this explicit choice and confirmation.
11. Do not invent undocumented Brave/Chromium formats.
12. If a format is undocumented, create a research note and test fixture.
13. All new functionality requires tests.
14. Do not add NuGet packages without explaining their purpose.
15. Do not change backup format version without updating documentation.
16. Preserve backward compatibility with previous backup versions.

## Development rules

- After implementing new classes and methods write documentation.
- When making documentation, ensure it is clear, concise, and up-to-date.

## Commands

Run from the repository root. These are known to work; use them instead of rediscovering.

- Build everything: `dotnet build BraveBackup.slnx -nologo -v q 2>&1 | grep -E " error |Build succeeded" | sort -u`
- Build one project: `dotnet build src/UI/UI.csproj -nologo -v q` (also `src/CLI/CLI.csproj`, `src/Backup`, ...)
- All tests: `dotnet test BraveBackup.slnx -nologo -v q -nr:false 2>&1 | grep -E "error|Passed!|Failed!"`
- One test project: `dotnet test tests/Core.Tests -nologo -v q -nr:false` (projects: Core, Backup, Application,
  Architecture, UI, Linux, Windows `.Tests`)
- One test class: add `--filter "FullyQualifiedName~BookmarksMergeTests"`; add `--no-build` after a build.
- Manual UI smoke checks (open a real window on a temporary copy of `tests/Fixtures/SampleBrave`; the sample data
  only exists in Debug builds, so never run them with `-c Release`):
  `dotnet run --project tests/Manual/SyncMergeSmoke` (about 1 minute; prints PASS/FAIL per check and ends with
  `SCREENSHOT`; any FAIL is an exception with a stack trace; it rewrites the tracked PNGs in `docs/screenshots/`,
  so check `git status` afterwards), `dotnet run --project tests/Manual/PasswordUiSmoke` (it rewrites five more PNGs
  there; put back the ones you did not mean to change with `git checkout -- <file>`).
  `--pause` leaves the window open for the user: start it detached with `(dotnet run --project tests/Manual/SyncMergeSmoke -- --pause > /tmp/pause.log 2>&1 &)`
  and stop it with `pkill -f "[S]yncMergeSmoke"` when the user is done.
- Stand-alone Sync & Merge window on the sample data: `dotnet run --project src/SyncMerge -- --sample`.
  `BRAVEBACKUP_SAMPLE_DATA=0` hides the sample data in a Debug build.
- Sync & Merge: behaviour in `docs/sync-merge.md`, alignment rules in `docs/sync-merge-alignment.md` (they follow
  Beyond Compare, WinMerge, Meld and KDiff3). Its tests are in `tests/Backup.Tests/Compare`, `tests/UI.Tests/Compare` and
  `tests/Linux.Tests/SettingsCopySessionTests.cs`; the smoke runner checks the real window.
- The runners in `tests/Manual` are not part of `BraveBackup.slnx`: a solution build does not compile them, so build one
  explicitly (`dotnet build tests/Manual/SyncMergeSmoke`) after changing code it uses.

Pitfalls seen before:

- `pkill -f Name` kills the shell running it, since the pattern is in its own command line (exit code 144).
  Use `pkill -f "[N]ame"` or kill by PID.
- Long runs (full test suite, smoke apps): start them in the background and wait for the completion notice;
  `sleep N; cat output` is blocked.
- Find a file before reading it (`grep -rl "class Name" src tests`); classes have moved between projects, and
  guessed paths fail.
- The UI project has no implicit usings: add `using System.Linq;`, `System.Collections.Generic;` and so on, and write
  `System.Collections.Generic.ReferenceEqualityComparer` in full where needed.
- Avalonia XAML errors show only `AVLN1001` stack lines; the cause is almost always a broken tag (check the file's
  closing tags) or a wrong binding. Edit XAML with the Edit tool; slicing it with Python `index()` has matched the
  wrong (first) closing tag several times.
- `[ObservableProperty]` fields live in `partial` classes; a derived view model may add its own, but a name used in the
  base class (for example `Status`, `Filter`) must not be declared again.
- Windows shown from a view model that must block their owner use `ShowDialog(owner)`, not `Show(owner)`.
- Meld is installed as a Flatpak, so `meld` is not on PATH: run it with `flatpak run org.gnome.meld left right`.
