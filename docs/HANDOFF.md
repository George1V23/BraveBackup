# Handoff

Updated at each milestone. Branch: `Claude_BraveBackup` (Codex works on `main`; merge `origin/main` here only on request).

## Current milestone

Restructure per [restructure-design.md](restructure-design.md). Behavior, archive format and safety behavior
must not change during R0–R8.

| Step | State |
|---|---|
| R0 docs (design, handoff, index, stale statuses) | done 2026-11-21 |
| R1 characterization tests | next |
| R2–R8 | pending |
| F1–F4 | pending, each with a review checkpoint |

## Baseline

2026-11-21, before restructuring: `dotnet test BraveBackup.slnx` → 1,127 passed, 11 skipped
(Core 1,013; Brave 48; Linux 52 + 4 skipped; Windows 14 + 7 skipped).

## Open questions for the user

- Settings and About placement (proposal in [restructure-design.md](restructure-design.md#decisions-recorded)).
- Restore page control walkthrough (wording, layout, order) — planned after R6.
- Phase 4 review, then Phase 5 categories.
- Windows native validation (absent destination file, artifact locking).

## Gotchas

- Global `core.autocrlf=input`: byte-exact fixtures need `-text` in `.gitattributes`; move those entries with fixtures.
- The user's real Brave usually runs; use scratch `HOME`/`XDG_CONFIG_HOME` and synthetic data only.
- Windows code compiles on Linux but is not validated until native tests pass.
