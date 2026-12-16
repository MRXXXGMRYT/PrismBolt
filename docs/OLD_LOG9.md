# LOG9 — Sidebar plus side panel squeezes the address bar; fixed-width toolbar hides actions

Status: **Open** (original report, archived after the fix; see `docs/LOG9.md`)
Severity: **Minor** (M2) — secondary toolbar buttons overflowed or clipped at common widths with the sidebar and a side panel open.
Area: Main window toolbar — `src/PrismBolt.App/MainWindow.xaml`, `MainWindow.xaml.cs`

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150% (≈1264 DIP usable).
- Sidebar visible and a side panel open (340 DIP).

## Reproduction

1. Expand the sidebar.
2. Open any side panel (Panels → Downloads/Pinned/…).
3. Inspect the address bar and right-side toolbar actions.

## Expected

- The address bar stays usable; secondary actions hide first and remain reachable from **More** or the tab context menu.

## Actual

- Fixed-width buttons competed with the address bar and were clipped/cramped; some actions were effectively unreachable.

## Suspected cause

- No toolbar density logic; every action was always visible.

## Proposed fix (needs approval)

- Hide space chip/bookmark/keep-awake/split below 780 DIP of toolbar width and also find/panels below 600 DIP, while keeping hidden actions in the More and tab menus.

## Evidence

- Toolbar observation with sidebar + Pinned panel open.
