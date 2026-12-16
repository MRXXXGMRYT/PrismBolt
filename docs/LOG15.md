# LOG15 — Inactive-tab sleep measures from last activation instead of deactivation

Status: **Fixed — verified** (2026-12-16; approved, fixed, and runtime-verified; original report archived as `docs/OLD_LOG15.md`)
Severity: **Minor** (M2) — a tab that stayed active for a long session could be suspended on the next maintenance tick after switching away, instead of after 5 minutes of inactivity.
Area: Tab sleep / maintenance — `src/PrismBolt.App/ViewModels/MainViewModel.cs`

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150%.
- Behavior: **Sleep inactive tabs** enabled (default); keep-awake off; maintenance tick every 30 s.

## Reproduction

1. Keep one normal tab with a loaded page active for more than 5 minutes.
2. Switch to another tab (`Ctrl+T` or select another tab).
3. Wait for the next maintenance tick and observe the previously active tab.

## Expected

- The deactivated tab sleeps only after 5 minutes of inactivity and wakes when activated.

## Actual

- `LastActiveAt` was refreshed only when a tab became active (or split), so a long-active tab carried its old activation timestamp.
- Maintenance computes `idle = now - LastActiveAt`; the tab could be considered idle ≥ 5 minutes immediately after being deactivated and was suspended on the next tick.

## Suspected cause

- `OnActiveTabChanged` updated only `newValue.LastActiveAt`; deactivation time was never recorded.

## Proposed fix (approved)

- Refresh the outgoing tab's `LastActiveAt` when it loses activation, after the split-swap guard, so inactivity is measured from deactivation.

## Resolution (verified)

- `OnActiveTabChanged` now sets `oldValue.LastActiveAt = DateTimeOffset.UtcNow` (alongside the existing `newValue` update), except during internal split swaps where `_swappingSplit` already short-circuits.
- **Verification:** tab 1 (`https://example.com/`) was deactivated at 10:00:26 by opening tab 2; at 10:06:24 tab 1 showed the sleep (moon) indicator while tab 2 stayed active; clicking tab 1 woke it and restored the address bar and page. Build 0 warnings / 0 errors; 155/155 tests pass.
- Note: the maintenance loop needs live WebView2 sessions, so this path is covered by runtime verification rather than a unit test; the timestamp rule is enforced in the view model.

## Evidence

- `docs/evidence/m2/log15-sleep-setup.png` — tab 1 inactive, tab 2 active.
- `docs/evidence/m2/log15-sleep-moon.png` — tab 1 asleep (moon indicator) after 5 minutes.
- `docs/evidence/m2/log15-sleep-woken.png` — tab 1 awake again after a click.
- Archived original report: `docs/OLD_LOG15.md`.
