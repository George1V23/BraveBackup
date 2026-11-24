# Native exports from a live profile (F2)

Part of the Export tab (per installation, profile chosen in the existing Export section). All exports only **read** the profile, go to a **new** file chosen by the user
(never overwritten, outside browser data via `ExportDestinationGuard`), and need no safety backup.

## Tab Manager Plus saved windows

`BraveTabManagerPlusExport` reads the profile's saved windows with the existing strict offline LevelDB reader (Brave must be closed, sources rechecked before the file is created)
and writes the extension's own sessions file, the same builder as the restore export ([restore-tabmanagerplus.md](restore-tabmanagerplus.md)): `tab-manager-plus-sessions-<timestamp>.json`,
imported through Options → Import. The file is plaintext (tab addresses and titles); the UI says so. Windows without tabs are left out, like the importer does.
Limits as in the backup: researched Tab Manager Plus 7.0.0 storage only.

## Installed extensions

Brave has no extension export of its own, so two files are offered, built from `Extensions/<id>/<highest version>/` (no preference file is read):

- **List (default):** `brave-extensions-<date>.txt`, one line per extension: `name · version · https://chromewebstore.google.com/detail/<id>` for Web Store extensions,
  `not from the Chrome Web Store (id …)` otherwise (decided by the manifest's `update_url`, the same rule as the Web Store install step). Localized `__MSG_…__` names are
  resolved from the default locale's `messages.json`; the raw text is used when that fails. Chromium's `Temp` folder and unreadable manifests are skipped and counted.
- **Unpacked ZIP:** `brave-extensions-unpacked-<date>.zip` with `<name>_<id>/…` per extension (its highest version's package files). The reserved `_metadata` folder is left out,
  links and special files abort the export (the partial ZIP is deleted), and the total is capped at 512 MiB. In Brave: extract, brave://extensions → Developer mode → Load unpacked.
  An unpacked extension gets a **new ID and none of the original's data**; to get the same extension back use the list (or the Restore tab's Web Store install step).

## Not verified / limits

- Loading the ZIP's folders with Load unpacked in a real Brave was not tried; the folder is a copy of what Brave itself unpacked.
- Only the highest version folder per extension is exported (Chromium normally keeps one).
- Extension settings/data are not part of these exports; they are in the `.bravebackup` Extensions category.

## Code and tests

`BraveExtensionsExport` and `BraveTabManagerPlusExport` (Backup), `ProfileExportsViewModel` and `ProfileExportsView` (UI, wired to the Export tab's selected profile).
Tests: Backup `NativeExportsTests` (highest version, localized names, broken manifests, list content, ZIP content without `_metadata`, link refusal, TMP file format, running browser blocked,
never overwrites), UI `ProfileExportsViewModelTests`.

## Global Export page (F3)

Sidebar **Export** (ALL INSTALLATIONS) opens one page for many profiles at once: pick profiles from any installation (own selection, independent of the Backup page; kept across
Refresh), pick kinds (Bookmarks HTML, Bookmarks JSON, installed extensions list, Tab Manager Plus saved windows) and one destination folder (default `Documents/BraveBackup exports`).
`GlobalExport.Run` (Application) writes one file per profile and kind, named `<installation>_<profile folder>_<kind>.<ext>`; two chosen profiles with the same name get `_2`, `_3`.
Profiles are only read, the folder must be outside every chosen installation's data folder, an existing file is never replaced (it is listed as skipped), and one failing item (for example
Tab Manager Plus while Brave runs) is listed as failed without stopping the others. The page shows one line per item and a saved/skipped/failed count.
**Password CSV is deliberately not here**: each plaintext file needs its own warning for its exact destination, so it stays on each installation's Export tab. The unpacked extensions ZIP also stays per profile.

Tests: Application `GlobalExportTests`, UI `GlobalExportViewModelTests` and the shell navigation test.

## Global Backup page (F3)

The global Backup page is the existing Backup form over every installation (F1a). It already lets the user pick profiles, categories, destination, encryption and consents across installations, so F3
adds nothing to it beyond the navigation; no separate code path exists.
