# Sample Brave data for manual testing

Synthetic user-data folders (no real browsing data, no real credentials) that look like two Brave installations:

| Folder | Profiles | Notes |
|---|---|---|
| `Stable/` | `Default` (Bookmarks, Preferences, Login Data, Sessions), `Profile 1` (Bookmarks) | the "left" side |
| `Beta/` | `Default` (Bookmarks that differ from Stable's, Preferences), `Profile 2` (Bookmarks) | the "right" side |

Run Sync & Merge on a throw-away copy of this data, so nothing in the repository (and no real Brave) can be modified:

```
dotnet run --project src/SyncMerge -- --sample
```

`--sample` copies this folder to a temporary directory on start and deletes the copy on exit.

Checks for the window alone (no main window), run from the repository root: `dotnet run --project tests/Manual/SyncMergeSmoke`.
