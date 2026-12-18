# BraveBackup

BraveBackup backs up, restores, exports and compares the data of Brave browser profiles, locally and offline, on Windows 10/11 and Linux. It detects the
installed Brave browsers and their profiles and handles bookmarks, saved passwords, settings, sessions (windows and tabs), extensions and the saved windows of
the Tab Manager Plus extension.

## What it does

- **Backup:** one `.bravebackup` archive per run, optionally encrypted. Passwords are protected by default; a plaintext CSV is saved only after an explicit
  warning and confirmation.
- **Restore:** writes archived categories into an existing profile, only while Brave is closed, after a safety backup, with a journal and exact rollback.
- **Export:** files that Brave or the extension reads itself (bookmarks HTML, passwords CSV, Tab Manager Plus file, extensions list).
- **Sync & Merge:** compares two installations, backups or export folders side by side and copies chosen bookmarks or settings between them, with no internet
  needed. See [docs/sync-merge.md](docs/sync-merge.md).

A live Brave profile is never changed except by an explicit Restore or an applied Sync & Merge copy, and never while Brave is running.

## Build, run and test

Requires the .NET 10 SDK.

```bash
dotnet build BraveBackup.slnx
dotnet run --project src/UI                       # the application
dotnet run --project src/SyncMerge                # the Sync & Merge window on its own
dotnet run --project src/SyncMerge -- --sample    # the same on bundled sample data (Debug builds)
dotnet run --project src/CLI                      # console tool that lists a profile's bookmarks, saved-login sites, extensions and sessions
dotnet test BraveBackup.slnx
```

The runners in `tests/Manual` open real windows on a temporary copy of the sample data; see [AGENTS.md](AGENTS.md) for the commands.

## Documentation

[docs/README.md](docs/README.md) is the index. Start with [docs/architecture.md](docs/architecture.md) for the layers, project boundaries, tests and open items.
[AGENTS.md](AGENTS.md) holds the project rules.
