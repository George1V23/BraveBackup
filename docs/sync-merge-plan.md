# Sync & Merge: the plan (kept until every component has its own comparison window)

Decided with the user. Do not build the Sync and Merge buttons before the component windows they rely on exist; build the component windows first (Bookmarks done, Sessions next).

## Meaning
- **Sync**: both sides selected = two-way (copy what the other side lacks, both ways); one side selected = copy what the other side lacks into that other side. Differences (same item, other content) are conflicts and are **left as they are**.
- **Merge**: union of both sides; each conflict is settled per item: keep left, keep right or keep both.
- Scope: a component facing a component, a profile facing a profile, an installation facing an installation. Same-side Sync/Merge (two components of one side) comes later; ask the user about its UI first.
- Bookmarks: an address only on one side = missing; the same address with another title or folder = conflict. Settings: a key only on one side = missing; different values = conflict.
- Phase 1 writes Bookmarks and Settings; Extensions, Sessions, Tab Manager Plus and Passwords are listed as "not writable yet" until their windows and write paths exist.
- Run: a preview window (checklist of every change per profile and component, skipped components with the reason), then one Apply: one question to close Brave, a safety backup per written profile, one Undo last apply.
- Toolbar: icon + label buttons grouped like Beyond Compare (done), plus Sync and Merge buttons when the above exists.

## Already built
`BookmarksSyncPlan` and `SettingsSyncPlan` (`src/Backup/Compare`), tested in `tests/Backup.Tests/Compare/CopyPlanTests.cs`.
