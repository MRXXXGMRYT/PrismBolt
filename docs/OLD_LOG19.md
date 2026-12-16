# LOG19 - Closing the last tab leaves the closed page's URL in the address bar

Status: **Open** (2026-12-16)
Severity: **Minor** (M3) - the window stays open with the "No open tabs" surface but the address bar still shows the URL of the tab that was just closed, implying a page is loaded when nothing is.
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

- The address bar still shows `http://127.0.0.1:8765/` - the URL of the last closed tab.
- Clicking outside the address bar and back does not clear it; the application otherwise behaves correctly.

## Suspected cause

- Closing the last tab deliberately refocuses the address bar
  (`MainWindow` calls `FocusAddressBar` when the active tab becomes `null`).
- `MainViewModel.UpdateActiveDerived` skips writing `AddressText` while
  `IsAddressBarFocused` is true, so the closed tab's URL is never replaced.
- Nothing else clears the focused address bar when the tab list becomes empty.

## Proposed fix (pending approval)

- In `OnActiveTabChanged`, when the new active tab is `null`, clear
  `IsAddressBarFocused` before `UpdateActiveDerived` runs so the empty URL is
  committed; the subsequent refocus then shows an empty, focused address bar.
