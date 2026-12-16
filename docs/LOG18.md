# LOG18 - Arrow keys never reach the address suggestion list

Status: **Fixed - verified** (2026-12-16; approved, fixed, and runtime-verified; original report archived as `docs/OLD_LOG18.md`)
Severity: **Major** (M3) - keyboard users could not select a command or suggestion; Down/Up were swallowed by the address `TextBox` and Enter executed the raw text instead.
Area: Address bar input - `src/PrismBolt.App/MainWindow.xaml`, `MainWindow.xaml.cs`

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920x1080 @ 150%.
- Normal tab, address bar focused, `:his` typed with one `:history` suggestion visible.

## Reproduction

1. Focus the address bar and type `:his`.
2. Confirm the `:history` suggestion row is visible.
3. Press **Down** and observe whether the row becomes selected.
4. Press **Enter**.

## Expected

- Down highlights `:history`; Enter executes the selected command and opens the History panel.
- The address bar does not navigate to a web search for the literal text.

## Actual

- The suggestion stayed unselected after Down.
- Enter submitted `https://www.google.com/search?q=%3Ahis` - the raw command text was
  treated as a Google query.
- `SelectedAddressSuggestionIndex` stayed `-1`, so the handler's
  `SelectedAddressSuggestionIndex >= 0` branch never ran.

## Suspected cause

- The address `TextBox` handled `KeyDown` for Up/Down first (caret/history navigation),
  so the window-level `KeyDown="OnAddressKeyDown"` handler never received those keys.
- The suggestion selection code was only reachable from that handler.

## Resolution (verified)

- The address `TextBox` now uses `PreviewKeyDown="OnAddressKeyDown"`, so the window
  handles Up/Down/Enter/Escape before the `TextBox` consumes them.
- **Verification:** with `:his` typed, Down selected the `:history` row (UIA
  `SelectionItem.IsSelected` changed from `False` to `True`); Enter opened the History
  panel instead of searching, and the address bar cleared. The same handler now drives
  mouse acceptance (clicking `:settings` opened Settings) and Escape dismissal.
- Build 0 warnings / 0 errors.

## Evidence

- `docs/evidence/m3/address-command-suggestions.png` - the `:history` row selected
  after Down.
- `docs/evidence/m3/address-command-history.png` - Enter executed the selected command
  and opened the History panel.
- Archived original report: `docs/OLD_LOG18.md`.
