# LOG10 — Modal dialogs block the menu callback; destructive dialogs confirm on Enter

Status: **Open** (original report, archived after the fix; see `docs/LOG10.md`)
Severity: **Major** (M2) — nested dispatcher re-entrancy when opening modals from menus; Enter could confirm destructive actions.
Area: Dialog plumbing — `MainWindow.xaml.cs`, `SidePanelView.xaml.cs`, `Views/SmallDialogWindow.xaml.cs`

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150%.
- Any normal profile; tab/group/pin context menus.

## Reproduction

1. Open a tab or group context menu and choose a dialog action (New group…, Rename…, Delete…).
2. Press **Enter** on a destructive dialog.

## Expected

- Menu callbacks return before the modal loop starts.
- Destructive dialogs focus **Cancel**; Enter cancels; the destructive action is a red button.
- Pure acknowledgement dialogs show a single close action.

## Actual

- Dialogs opened synchronously inside the menu click callback.
- Destructive dialogs defaulted to the confirm button, so Enter could delete a group or pin.
- Acknowledgement dialogs showed a redundant Cancel.

## Suspected cause

- Synchronous `ShowDialog()` in menu handlers and default `IsDefault` behavior on confirm.

## Proposed fix (needs approval)

- Defer modals until the opening callback returns.
- Make Cancel the default/focused action for destructive dialogs; use the danger style for confirm; hide Cancel for acknowledgements.

## Evidence

- Group/pin dialog behavior during M2 verification.
