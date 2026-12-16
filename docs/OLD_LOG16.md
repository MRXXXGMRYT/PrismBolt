# LOG16 — Swap panes updates the active tab but leaves both surfaces in their old slots

Status: **Open** (original report, archived after the fix; see `docs/LOG16.md`)
Severity: **Major** (M2) — the address bar, tab strip, and error actions switch to the other tab while the two visual surfaces stay put, so the user types into one pane and reads the other.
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

## Proposed fix (needs approval)

- Subscribe to each child's tab property changes in `SplitPanePanel` and invalidate arrange when `IsActive`, `IsSplit`, or `IsVisibleInPane` changes.

## Evidence

- Runtime observation with before/after screenshots during M2 verification.
