# LOG15 — Inactive-tab sleep measures from last activation instead of deactivation

Status: **Open** (original report, archived after the fix; see `docs/LOG15.md`)
Severity: **Minor** (M2) — a tab active for a long session could be suspended on the next maintenance tick after switching away.
Area: Tab sleep / maintenance — `src/PrismBolt.App/ViewModels/MainViewModel.cs`

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150%.
- **Sleep inactive tabs** enabled; keep-awake off; maintenance tick every 30 s.

## Reproduction

1. Keep one normal tab with a loaded page active for more than 5 minutes.
2. Switch to another tab.
3. Wait for the next maintenance tick and observe the previously active tab.

## Expected

- The deactivated tab sleeps only after 5 minutes of inactivity.

## Actual

- The tab could be considered idle ≥ 5 minutes immediately after deactivation and was suspended on the next tick, because `LastActiveAt` was not refreshed when it lost activation.

## Suspected cause

- `OnActiveTabChanged` updates only `newValue.LastActiveAt`.

## Proposed fix (needs approval)

- Refresh the outgoing tab's `LastActiveAt` when it loses activation (after the split-swap guard).

## Evidence

- Code inspection of `RunMaintenanceAsync` and `OnActiveTabChanged`.
