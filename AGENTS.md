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

Layers (dependencies point downward, see `docs/restructure-design.md`):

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
