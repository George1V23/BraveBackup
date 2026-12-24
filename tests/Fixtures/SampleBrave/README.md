# Sample Brave data for manual testing

Synthetic data (no real browsing data, no real credentials) that looks like two Brave installations plus backups and exports made from them.

| Folder | Content |
|---|---|
| `Stable/` | user-data folder: `Default` (Bookmarks, Preferences, Login Data, Sessions) and `Profile 1` (Bookmarks) |
| `Beta/` | user-data folder: `Default` (Bookmarks and Preferences that differ from Stable's: homepage, home button, startup mode) and `Profile 2` (Bookmarks) |
| `Backups/Stable.bravebackup` | plain backup of Stable (Bookmarks, Settings) |
| `Backups/Beta-protected.bravebackup` | encrypted backup of Beta (Bookmarks); password `sample-password` |
| `Backups/Sessions-A.bravebackup`, `Backups/Sessions-B.bravebackup` | plain backups holding only a synthetic session each, for the Sessions comparison (cases below) |
| `Exports/Stable-Default/`, `Exports/Beta-Default/` | `Bookmarks.html` and `Bookmarks.json` exports of each `Default` profile |

(Profile folders must be `Default` or `Profile N` for Brave detection to see them.)

## Where it shows up

The Sync & Merge window offers these next to the real installations, labelled `[sample]`, so you can try it without touching a real browser.
The sample is **copied to a temporary folder** when the window opens and deleted when it closes; the files here are never modified.
Backups and exports appear as `[sample]` roots in the Sync & Merge window (the protected backup opens with `sample-password`). Because the sample is a temporary copy, Apply can write into any of them (installed profiles, backups, export folders) without touching these files.

**The switch** is `SampleData.Enabled` (`src/Backup/Compare/SampleData.cs`): on in Debug builds, **off in Release builds**, where no sample entries exist.
In Debug it can be turned off with the environment variable `BRAVEBACKUP_SAMPLE_DATA=0`.

## Commands (from the repository root)

```
dotnet run --project src/SyncMerge                  # the window; sample + real installations (Debug)
dotnet run --project src/SyncMerge -- --sample      # the window; only the sample
dotnet run --project tests/Manual/SyncMergeSmoke    # automated window checks + screenshots (about 1 minute)
dotnet run --project tests/Manual/SampleDataGenerator   # rebuild Backups/ and Exports/ from Stable/ and Beta/
```

## Sessions comparison cases (`Sessions-A` against `Sessions-B`)

Open `Sessions-A` on one side and `Sessions-B` on the other, select **Sessions** on both and press Compare…. Sources: `tests/Fixtures/SampleBraveSessions/{A,B}`,
written by `tests/Fixtures/Sessions/generate-sample-sessions.py`; `SampleDataGenerator` packs them into the two backups.

| Window | In A | In B | Case |
|---|---|---|---|
| 1 (normal) | pinned Mail, Calendar; group Work (blue): Docs, Tracker, Wiki; group Reading (collapsed): News, Blog; loose Search, Shop "basket", Only in A | pinned Mail, Chat; Work: Docs, Tracker, Reports; Reading (other colour, expanded): News, Blog; loose Search, Shop "deals", Only in B | same tab, pinned tab on one side only, tab only on one side inside a group, group differing in colour/collapsed, same address with another title, loose tab on one side only |
| 2 (normal) | Videos, Music; group Travel: Flights, Hotels | Videos, Music; group Trip: Flights; loose Hotels | identical tabs, renamed group, tab grouped on one side and loose on the other |
| 3 (popup) | Chat popup | Chat popup | identical popup window |
| 4 | app window: Notes app | app popup window: App popup only in B | window of another type at the same position |
| 5 (normal) | two groups both titled Dupe (same colour): D1, D2 and D3, D4 | one group Dupe: D1, D2 | two groups with the same title and colour in one window: they pair in order, the second faces blank rows |
| 6 (normal) | group Dupe (same colour): E1, E2 | group Dupe: E1, E2 | the same title and colour in a separate window (a group never belongs to two windows) |
| 7 (normal) | group without stored title/colour (untitled tab) + Lonely | - | window only in A, group without metadata, tab with an empty title |

Regenerate with `python3 tests/Fixtures/Sessions/generate-sample-sessions.py` then `dotnet run --project tests/Manual/SampleDataGenerator` (this rewrites all backups and exports; put back the ones you did not mean to change with `git checkout -- <file>`).
