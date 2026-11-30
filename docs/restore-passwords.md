# Restore: Passwords (Phase 5, increment 5)

> **Superseded in the Restore tab (2026-12).** The Restore tab no longer offers this as an export; it restores passwords directly after Recheck verifies the destination: see [passwords-restore.md](passwords-restore.md). The export described below remains available from the Export pages ([native exports](native-exports.md)) and as the route for destinations the direct restore does not support.

## Decision

Brave stores each password encrypted with a key that belongs to the destination (Linux Secret Service v11 / Windows DPAPI v10 per profile, see
[passwords-research.md](passwords-research.md)). Restoring means writing `Login Data` rows encrypted with the destination's key, plus its affiliation, sync and
integrity bookkeeping; that is an undocumented database write against a live credential store with the highest possible blast radius (AGENTS.md rules 6, 8, 11, 12).
Brave already has a supported way in: **Import passwords** from a CSV. So a password "restore" is an export of the backed-up credentials as that CSV, imported by the browser itself.
Because the engine never writes passwords, the earlier note "revisit plain safety copies before Passwords" does not apply: plain safety backups never hold credentials.

## Behavior

- On the Restore tab, when exactly one selected backed-up profile holds the **protected portable** password payload, **Export passwords as CSV…** appears. The archive
  password unlocks the payload (it was written inside the encrypted archive).
- Before anything is written, the same plaintext warning as every CSV save is shown for the exact destination (`PasswordCsvExportWarning`, rule 10). Declining, closing the
  dialog or a missing callback saves nothing. The save stages privately, verifies and publishes atomically (existing `PasswordCsvFileExport`); the file must be a `.csv` outside browser data.
- Content: `name,url,username,password,note`, Chromium-compatible quoting, LF on Linux and CRLF on Windows, one row per distinct login across the profile and account stores
  (duplicates left out and counted). Name is the stored display name or the host. Only the unnamed note (Chromium's single note) is exported; other notes are counted and dropped.
- The message afterwards shows counts only and tells the user to import the file in Brave (Passwords → Settings → Import passwords) and delete it securely.
- Backups made with plaintext CSV or raw password preservation have no decodable payload, so no button is offered for them.

## Limits

- Not done: row grouping across affiliated domains (the backup path's `BravePasswordCsvProjection` needs a live affiliation database, which an archive does not hold); each stored login is one row.
- Not tried against a real Brave import; credentials in the test are synthetic.
- Passwords of entries Brave excluded at backup time (blocked, federated) are not in the backup and so not in the CSV.

## Code and tests

`BravePasswordsExport` (Backup), the side-panel block, `ExportPasswordsCommand` and `ConfirmPasswordsSave` (UI; the window reuses the existing plaintext dialog).
Tests: Backup `ExportsTheProtectedBackupAsBrowserImportCsvOnlyAfterFreshConfirmation` (decline writes nothing and the warning names the destination; exact quoted content with embedded newlines;
no staging file left; wrong archive password fails), UI planning/execution tests for the offer and the unselectable row.
