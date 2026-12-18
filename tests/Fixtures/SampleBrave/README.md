# Sample Brave data for manual testing

Synthetic data (no real browsing data, no real credentials) that looks like two Brave installations plus backups and exports made from them.

| Folder | Content |
|---|---|
| `Stable/` | user-data folder: `Default` (Bookmarks, Preferences, Login Data, Sessions) and `Profile 1` (Bookmarks) |
| `Beta/` | user-data folder: `Default` (Bookmarks and Preferences that differ from Stable's: homepage, home button, startup mode) and `Profile 2` (Bookmarks) |
| `Backups/Stable.bravebackup` | plain backup of Stable (Bookmarks, Settings) |
| `Backups/Beta-protected.bravebackup` | encrypted backup of Beta (Bookmarks); password `sample-password` |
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
