# LOG9 — Sidebar plus side panel squeezes the address bar; fixed-width toolbar hides actions

Status: **Fixed — verified** (2026-12-16; approved, fixed, and runtime-verified; original report archived as `docs/OLD_LOG9.md`)
Severity: **Minor** (M2) — at common window widths with the sidebar and a side panel open, secondary toolbar buttons overflowed or clipped and the address bar lost space.
Area: Main window toolbar — `src/PrismBolt.App/MainWindow.xaml`, `MainWindow.xaml.cs`

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150% (≈1264 DIP usable width).
- Sidebar visible (~280 DIP) and a side panel open (340 DIP).

## Reproduction

1. Ensure the sidebar is expanded.
2. Open any side panel (Panels → Downloads/Pinned/…).
3. Inspect the address bar and the right-side toolbar actions (bookmark, keep awake, split, find, panels).

## Expected

- The address bar stays usable at all supported widths.
- Secondary actions drop out first as space shrinks; every hidden action remains reachable from the **More** menu or the tab context menu.

## Actual

- Fixed-width toolbar buttons competed with the address bar and got clipped/cramped when the sidebar and panel were both open.
- Some actions were effectively unreachable because they were cut off rather than relocated.

## Suspected cause

- The toolbar had no density logic; every action was always visible regardless of how much horizontal space the sidebar and panel consumed.

## Proposed fix (approved)

- Compute available toolbar width from the window minus the sidebar and panel widths.
- Hide the space chip, bookmark, keep-awake, and split buttons below 780 DIP of toolbar width; also hide find and panels below 600 DIP.
- Keep every hidden action available in the **More** menu and the tab context menu.

## Resolution (verified)

- `UpdateToolbarDensity` in `MainWindow.xaml.cs` now computes `ActualWidth - sidebar - panel - 20` and applies the 780/600 DIP thresholds; it runs on size/layout changes.
- Hidden actions remain in **More** (bookmark, keep awake, split, find, panels) and the tab context menu (`Keep tab awake` / `Stop keeping awake`, `Pin tab`, group actions, etc.).
- **Verification:** with the sidebar plus the Pinned panel open at 1920×1080, the toolbar keeps back/forward/reload/home, a full-width address bar, new tab, search, split, profile, and More; bookmark/keep-awake/split drop out first. The keep-awake action was then exercised from the tab context menu, confirming the fallback path. Build 0 warnings / 0 errors; 155/155 tests pass.

## Evidence

- `docs/evidence/m2/log9-responsive-toolbar.png` — toolbar with sidebar and Pinned panel open; secondary actions hidden while the address bar stays usable.
- `docs/evidence/m2/keepawake-on.png`, `keepawake-off.png` — keep-awake still reachable and functional via the tab context menu.
- Archived original report: `docs/OLD_LOG9.md`.
