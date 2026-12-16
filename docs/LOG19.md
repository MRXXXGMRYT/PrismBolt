# LOG19 - Closing the last tab leaves the closed page's URL in the address bar

Status: **Fixed - verified** (2026-12-16; approved, fixed, and runtime-verified; original report archived as `docs/OLD_LOG19.md`)
Severity: **Minor** (M3) - the window stays open with the "No open tabs" surface but the address bar still showed the URL of the tab that was just closed, implying a page was loaded when nothing was.
Area: Tab activation and address bar state - `src/PrismBolt.App/ViewModels/MainViewModel.cs`
Found during: M3 runtime verification (closing all tabs to confirm the window stays open).

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920x1080 @ 150%.
- Normal tab on `http://127.0.0.1:8765/`, then another tab on the same site, all tabs closed.

## Reproduction

1. Open a normal tab and navigate to `http://127.0.0.1:8765/`.
2. Open a second tab and navigate it as well (or use any page).
3. Close every tab (`Ctrl+W` repeatedly).
4. Wait for the home surface to show "No open tabs".
5. Read the address bar.

## Expected

- With no active tab, the address bar is empty and ready for input.

## Actual

- The address bar still showed `http://127.0.0.1:8765/` - the URL of the last closed tab.
- Clicking outside the address bar and back did not clear it; the application otherwise behaved correctly.

## Suspected cause

- Closing the last tab deliberately refocuses the address bar
  (`MainWindow` calls `FocusAddressBar` when the active tab becomes `null`).
- `MainViewModel.UpdateActiveDerived` skips writing `AddressText` while
  `IsAddressBarFocused` is true, so the closed tab's URL was never replaced.
- Nothing else cleared the focused address bar when the tab list became empty.

## Resolution (verified)

- `OnActiveTabChanged` now sets `IsAddressBarFocused = false` when the new
  active tab is `null`, before `UpdateActiveDerived` runs. The empty URL is
  committed, and the subsequent refocus shows an empty, focused address bar.
- **Verification:** opened a normal tab, navigated to `https://example.com/`
  (address showed the URL), closed it with `Ctrl+W`; the window stayed open on
  "No open tabs" and the address bar value read back as `''`.
- Build 0 warnings / 0 errors; 326/326 tests pass.

## Evidence

- `docs/evidence/m3/no-tabs-window-open.png` - no open tabs, window alive, address bar empty.
- Archived original report: `docs/OLD_LOG19.md`.
