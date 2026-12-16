# LOG12 — Collapsing a tab group loses the active tab; expanding does not restore it

Status: **Fixed — verified** (2026-12-16; approved, fixed, and runtime-verified; original report archived as `docs/OLD_LOG12.md`)
Severity: **Major** (M2) — collapsing a group with the active tab hid the page and left the home surface; expanding brought the tab back but did not reactivate it, and the replacement tab could itself be inside another collapsed group.
Area: Spaces / tab groups — `src/PrismBolt.App/ViewModels/MainViewModel.Spaces.cs`

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150%.
- Default space with two normal tabs; group "Research" containing tab 1 on `https://example.com/`.

## Reproduction

1. Put tab 1 in a group (tab menu → Add to group → New group…).
2. With tab 1 active, click the group header to **collapse** it.
3. Click the same header to **expand** it.

## Expected

- Collapsing hides members and activates a visible replacement outside collapsed groups.
- Expanding restores the previously active member (tab, address bar, and rendered content) automatically, without a click.

## Actual

- After collapse, no tab was active and the home surface showed.
- After expand, the tab was visible but inactive; home content stayed until it was clicked.
- The replacement search only excluded the collapsing group, so it could select a tab that was itself inside another collapsed group.

## Suspected cause

- `ToggleGroupAsync` replaced the active tab without remembering the collapsed member, and expansion had no restore path.
- Replacement selection filtered only the current group, not all collapsed groups.

## Proposed fix (approved)

- Remember the active member per collapsed group.
- Choose a replacement tab that is not inside any collapsed group.
- Reactivate the remembered tab on expand only when no active tab exists.
- Clear the memory when a group is deleted or spaces are reloaded.

## Resolution (verified)

- Added `_collapsedActiveTabIds` (`group id → tab id`), cleared on space reload and group deletion.
- On collapse: if the active tab belongs to the group, its id is stored; the replacement is the first tab whose group is not collapsed.
- On expand: if no active tab exists, the stored member is reactivated and removed from memory.
- **Verification:** created a "Test" group around an `example.com` tab, collapsed (tab hidden, count badge stayed 1, chevron right), expanded — address bar and page content returned automatically; group deletion still uses the safe default from LOG10. Build 0 warnings / 0 errors; 155/155 tests pass.

## Evidence

- `docs/evidence/m2/log12-group-collapsed.png` — collapsed group hides the member, badge retained.
- `docs/evidence/m2/log12-group-expanded.png` — expanded group member visible.
- `docs/evidence/m2/log12-group-activation.png` — after expand, the page is active again without a click.
- Archived original report: `docs/OLD_LOG12.md`.
