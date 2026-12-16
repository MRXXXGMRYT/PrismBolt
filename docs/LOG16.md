# LOG16 — Swap panes updates the active tab but leaves both surfaces in their old slots

Status: **Fixed — verified** (2026-12-16; approved, fixed, and runtime-verified; original report archived as `docs/OLD_LOG16.md`)
Severity: **Major** (M2) — the address bar, tab strip, and error actions switched to the other tab while the two visual surfaces stayed put, so the user typed into one pane and read the other.
Area: Split view — `src/PrismBolt.App/Controls/SplitPanePanel.cs`

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150%.
- Default space, tab 1 `https://example.com/` (active), tab 2 `https://nonexistent.invalid/` (error surface), split view on with tab 2 in the right pane.

## Reproduction

1. Open two normal tabs and navigate the second to an unreachable host so it shows the error surface.
2. Enable **Split view** and choose the second tab for the right pane.
3. Click the split tab in the sidebar (or use the pane menu's **Swap panes**).

## Expected

- The active tab's surface moves to the left pane and the split tab's surface to the right, matching the address bar, tab strip highlight, and error actions.

## Actual

- The address bar, sidebar highlight, and pane-specific actions switched to the newly active tab, but both WebView surfaces remained in their previous slots.
- The click appeared to do nothing visually until an unrelated layout change (resize, panel toggle, split exit) forced a re-arrange.

## Suspected cause

- `SplitPanePanel.ArrangeOverride` derives pane placement from `TabViewModel.IsActive` / `IsSplit` on each child's data context.
- During a swap both tabs stay `IsVisibleInPane`, so no child visibility changes and nothing invalidated the panel's layout; the arrange pass never re-ran.
- The panel did not observe tab property changes.

## Proposed fix (approved)

- Subscribe to each child's tab property changes in `SplitPanePanel` and invalidate arrange when `IsActive`, `IsSplit`, or `IsVisibleInPane` changes.

## Resolution (verified)

- `SplitPanePanel` now overrides `OnVisualChildrenChanged` to attach/detach a `DataContextChanged` handler and each `TabViewModel.PropertyChanged` subscription; `IsActive`, `IsSplit`, and `IsVisibleInPane` changes call `InvalidateArrange()`.
- **Verification:** with tab 1 active on the left and the error tab split on the right, clicking the split tab swapped both surfaces (error moved left, example.com moved right, address bar `https://nonexistent.invalid/`); clicking the new split tab swapped them back (example.com left, error right, address bar `https://example.com/`). Pane-specific **Try again** retried only the right pane's error tab (active tab and other pane unchanged); pane-specific **Home** sent that tab home ("New tab") and exited split per `OnTabWentHome`, with the active tab untouched. Build 0 warnings / 0 errors; 155/155 tests pass.

## Evidence

- `docs/evidence/m2/log16-before-swap.png` — active example.com on the left, error tab split right.
- `docs/evidence/m2/log16-after-swap.png` — after clicking the split tab, both surfaces swapped while the address bar and selection moved with them.
- Archived original report: `docs/OLD_LOG16.md`.
