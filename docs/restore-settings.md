# Restore: Settings (Phase 5, increment 1)

`BraveSettingsRestore` restores the seven backed-up settings into the destination profile's `Preferences` file, through the same safety engine,
journal and rollback as [bookmarks restore](restore-bookmarks.md). Research and the reasons behind each rule are in
[settings-restore-research.md](settings-restore-research.md). Both categories can be restored in one operation, one checklist entry each.

## What it does

| Backup says | Destination `Preferences` |
|---|---|
| a key has a stored value | the key is set to it; a missing parent object is created |
| a key was recorded as absent | the key is **removed** (decided by the user, 2026-11-23: the destination matches the backup) |
| anything else, including `protection` | carried over unchanged and in order |

The file is re-serialized compactly with number text preserved; whitespace and string escaping may differ from what Brave wrote, the data does not.
The destination must already exist (a profile that never ran has none; open it in Brave once), be a JSON object of at most 32 MiB, and contain no
duplicate member names. A destination value where a settings object must be (for example `"session": "text"`) blocks the restore. Brave must be
closed, as for every restore; the safety backup is saved first and rollback restores the exact original bytes.

## Platform rules

| Platform | Keys written | Why |
|---|---|---|
| Linux | all seven | Chromium tracks but does not enforce the five homepage/startup/home-button keys |
| Windows (and macOS) | `bookmark_bar.show_on_all_tabs`, `bookmark_bar.visibility_state` only | Chromium enforces the other five and keeps them in `Secure Preferences`; they are never written or removed there, and the UI says so |

The Windows path (user decision 2026-11-23: allow now) is compiled and covered by pure-function tests on Linux, but has **not been run on native
Windows**, and nothing here has been checked against a real Brave beyond the synthetic fixtures.

BraveBackup has **no tie to Brave's Sync**: it never reads, changes, enables, disables or detects it, and Sync data is not in the backup. Brave
itself may apply changes from the user's own Sync chain on its next start; that is the browser's behavior, outside this application.

## Code

- `BraveSettingsRestore.Apply(preferences, payload, restrictedPlatform)`: the pure writer (all rules above).
- `BraveSettingsRestore.BuildImage`: reads the destination, applies, keeps that file's permissions with the modified time set to the restore time.
- `BraveProfileRestoreSession` (Backup/Restore): one mutation per profile and category (`Bookmarks` or `Preferences`); replaces the bookmarks-only session.
- Application: `RestorePlannedItem.Categories`, one checklist/review/report entry per category (`RestoreCategories`).
- UI: the Settings row on the Restore page is enabled when the backup holds its payload.

## Tests

`BraveSettingsRestoreTests` (writer rules, platform restriction, rejections, numbers/Unicode/BOM, idempotence); `BraveSettingsRestoreSessionTests`
(Linux, real engine: restore both categories, exact rollback, blocked cases); Application and planning tests for the multi-category flow. Fixtures:
`tests/Fixtures/Preferences.settings.json` (source) and `Preferences.restore-destination.json` (destination, synthetic).

## Verification against a real Brave (2026-11-24)

On a scratch directory (synthetic source and destination from `tests/Fixtures`; the live profile was never touched) the real engine
restored Settings, then a headless Brave 154 (`--disable-sync`, background networking and component updates off) was started on the
destination. Through the DevTools `chrome.settingsPrivate.getAllPrefs` call Brave reported exactly the restored values: homepage,
`homepage_is_newtabpage` false, `restore_on_startup` 4, both startup URLs, `show_home_button` true and the bookmark-bar keys. Brave
accepted the file without resetting anything, kept `protection`, and then rewrote `Preferences` itself (normal browser behavior).
Not covered: Windows, and a destination Brave version different from the source. Scratch data was deleted afterwards.
