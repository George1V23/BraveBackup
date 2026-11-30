# Restore: Sessions (Phase 5, increment 4)

> **Superseded in the Restore tab (2026-12).** The Restore tab no longer offers this as an export; it restores sessions directly after Recheck verifies the destination: see [restore-sessions.md](restore-sessions.md). The export described below remains available from the Export pages ([native exports](native-exports.md)) and as the route for destinations the direct restore does not support.

## Decision

Brave's session files (`Sessions/Session_<n>`, `Tabs_<n>`) are native, version-specific and rewritten by the browser (sessions-backup.md: only modern unencrypted SNSS 3 is
even readable; encrypted or other versions are blocked). Putting a backed-up file back would need a destination-side ordering rule (Chromium picks the highest-numbered
file), format/version compatibility checks and a real-Brave verification that is not available yet, so **native session replacement is deferred** (no format is invented or
written, AGENTS.md rules 11/12). What the user wants from a session, the open windows and tabs, is delivered through a format Brave itself reads: bookmarks HTML.

## Behavior

- On the Restore tab, when exactly one selected backed-up profile holds a portable session, **Export tabs as bookmarks file…** appears (suggested name
  `brave-session-yyyy-MM-dd.html`). The file is never overwritten, must be outside browser data, and is written through the existing Netscape bookmarks writer.
- Layout: one folder `BraveBackup session <date>` → `Window n` → tabs in visual order (pinned tabs keep their place). Each open tab group is a subfolder named by its
  title (`Tab group` when the backup has none). An empty tab title falls back to the URL. `javascript:` links are left out (a bookmark would run as a script) and counted.
- In Brave: Bookmarks → Import bookmarks and settings → Bookmarks HTML file, then "Open all" on a window folder.
- Nothing is written into any Brave profile: no safety backup, no closed-browser requirement, nothing to roll back. The Sessions checklist row stays unselectable and explains this.

## Limits

- Not preserved: which tab was selected or active, pinned state, group colors/collapsed state, window type/geometry, navigation history and page state (the portable
  projection never held history; see sessions-backup.md).
- Persisted = last flushed state at backup time, not live state.
- The HTML file was not imported into a real Brave in this increment (the writer itself follows Chromium's bookmark HTML format, see brave-bookmarks-html.md).
- Native-file restore (`Sessions/Session_*` raw copy, when the backup holds native files) stays a possible later step after a real-Brave experiment.

## Code and tests

`BraveSessionsExport` (Backup: `ReadSession`, `ToBookmarks`), `SessionsExportOperation` (Application), the side-panel block and `ExportSessionCommand` (UI).
Tests: Backup `SessionsBookmarksTests` (order, folders, script links, groups), Application `SessionsExportTests` (real v4 fixture, never overwrites, profile without session),
UI planning/execution tests.
