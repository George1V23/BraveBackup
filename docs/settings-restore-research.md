# Settings restore: research note (Phase 5, increment 1)

Date: 2026-11-23. Scope: restoring the seven preferences that [Settings backup](settings-backup.md) captures, into a destination profile's
`Preferences` file. This note exists because restoring is a write into a file Brave owns and integrity-checks (AGENTS.md rules 11 and 12). It
documents what is known, what was verified from source, and the design that follows. No Brave profile was read or modified for this research.

## Sources (pinned)

| What | Revision | Used for |
|---|---|---|
| Chromium `chrome/browser/prefs/chrome_pref_service_factory.cc` | `chromium/src` `29ae0ece4ae98d07beaa2d88f49d3f5ebbf4841f` (main, 2026-11-23) | which preferences are tracked, enforcement per platform |
| Chromium `services/preferences/tracked/README.md` | same revision | tiers, authenticators, what happens on a mismatch, file segregation |
| Brave `chromium_src/chrome/browser/prefs/chrome_pref_service_factory.cc` | `brave/brave-core` `cf718e95ff57655bb73a5c29d37bf94265bb12a4` (master, 2026-11-23) | whether Brave changes the above |

Brave's override only adds `#include "brave/components/brave_shields/core/common/pref_names.h"` before including the upstream file. It does not
change tracking or enforcement, so the Chromium behavior below applies to Brave. These are moving upstream references, not pinned dependencies.

## Findings

1. **Five of the seven keys are tracked and protected.** In the `kTrackedPrefs` table `browser.show_home_button`, `homepage_is_newtabpage`,
   `homepage`, `session.restore_on_startup` and `session.startup_urls` are all `ENFORCE_ON_LOAD`, `ATOMIC`. The two `bookmark_bar.*` keys are not in
   the table: they are ordinary untracked preferences.
2. **Enforcement depends on the platform.** `GetSettingsEnforcementGroup()` returns `GROUP_ENFORCE_DEFAULT` on Windows and macOS (except
   domain-joined Windows machines unless a feature is on) and `GROUP_NO_ENFORCEMENT` elsewhere, including Linux. With no enforcement every tracked
   preference is downgraded to `NO_ENFORCEMENT`.
3. **What that means on disk** (tracked README):

   | Tier | Integrity data | On mismatch | File |
   |---|---|---|---|
   | Untracked | none | nothing | `Preferences` |
   | Unprotected (tracked, not enforced) | per-value authenticator | reported in histograms only; value kept | `Preferences` |
   | Protected (enforced) | per-value authenticator plus a super authenticator over the set | value and authenticators removed, falling back to the default | `Secure Preferences` |

   So on **Linux** the five keys live in `Preferences` with authenticators that Brave only reports on; an edited value survives. On **Windows**
   they live in `Secure Preferences`, protected by OS-crypt-encrypted authenticators (HMAC is a legacy fallback); an out-of-band edit is reset on the
   next start. Writing them into `Preferences` on Windows would not even be read, and forging the authenticators would mean reproducing an
   undocumented, machine-bound format, which rule 11 forbids.
4. **Brave rewrites `Preferences` on exit.** Any edit made while Brave runs is lost or merged unpredictably; the existing "Brave must be closed"
   guard already covers this.
5. **Brave's own Sync is out of scope.** BraveBackup has no tie to it: it never reads, changes, enables, disables or detects Sync, and the backup
   allowlist contains no Sync data. Brave itself may, on its next start, apply changes from the user's own Sync chain to synced settings; that is the
   browser's behavior, outside this application, and it is mentioned only so a restored value that later changes is not mistaken for a restore fault.

## Design that follows

| Platform | Keys the restore writes | Why |
|---|---|---|
| Linux | all seven, into `Preferences` | no enforcement; edited values are kept; authenticators in `protection.*` are left untouched and Brave refreshes them on its next save |
| Windows | **none for now** (category disabled with a reason). Later, at most the two `bookmark_bar.*` keys | the other five are protected in `Secure Preferences`; Windows is also not natively validated for any restore |

Method for each destination profile:

- The destination `Preferences` must exist as a regular file, at most 32 MiB, and parse as a JSON object without duplicate names (the same rules the
  backup applies). A profile that never ran has no `Preferences`; the user opens it in Brave once, exactly as for Bookmarks.
- Values are applied to the parsed document: a stored value replaces the key (creating its parent object if missing); a recorded-absent key is
  **removed** so the destination matches the backup (replacement semantics, as everywhere in Restore). Every other member, including the whole
  `protection` object, is carried over unchanged and in its original order. Number text is preserved. Because the file is re-serialized, insignificant
  whitespace and string escaping may differ from what Brave wrote; the data is equal.
- The new file image goes through the existing safety engine (safety backup before any write, journal, exact rollback, metadata preserved).
- Nothing else is read or written; `Secure Preferences` and `Local State` are never touched.

## Fixture and tests

`tests/Fixtures/Preferences.restore-destination.json` is synthetic: the seven keys with values that differ from `Preferences.settings.json`, plus
unrelated members (nested objects, a fractional number, an integer larger than 32 bits, non-ASCII text, an array) and a `protection` object whose
contents are placeholders, not real authenticators. Planned tests: only the seven paths change; unrelated members and `protection` are equal and
in order; absent keys are removed; missing parent objects are created; duplicate names, a non-object root, a wrong-typed value and an oversized
file are rejected; the image round-trips through the safety engine with exact rollback and preserved permissions; Windows reports the category as
unavailable. A check against a headless Brave on a scratch copy (as was done for Bookmarks) is proposed for the user's checkpoint.

## Decisions (user, 2026-11-23)

1. Keys recorded as absent are **removed** from the destination.
2. Windows: **allowed now**, writing only the two `bookmark_bar.*` keys; the five protected keys are never touched there.

Implemented; see [restore-settings-engine.md](restore-settings-engine.md). Still proposed for the checkpoint: a check against a headless Brave on a scratch copy.
