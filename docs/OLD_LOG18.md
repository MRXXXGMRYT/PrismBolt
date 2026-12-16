# LOG18 - Arrow keys never reach the address suggestion list

Status: **Open** (2026-12-16)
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

- The suggestion stays unselected after Down.
- Enter submits `https://www.google.com/search?q=%3Ahis` - the raw command text is
  treated as a Google query.
- `SelectedAddressSuggestionIndex` stays `-1`, so the handler's
  `SelectedAddressSuggestionIndex >= 0` branch never runs.

## Suspected cause

- The address `TextBox` handles `KeyDown` for Up/Down first (caret/history navigation),
  so the window-level `KeyDown="OnAddressKeyDown"` handler never receives those keys.
- The suggestion selection code is only reachable from that handler.

## Proposed fix (pending approval)

- Use `PreviewKeyDown` on the address `TextBox` so Up/Down/Enter/Escape are handled
  before the `TextBox` consumes them.
