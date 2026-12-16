# LOG10 — Modal dialogs block the menu callback; destructive dialogs confirm on Enter

Status: **Fixed — verified** (2026-12-16; approved, fixed, and runtime-verified; original report archived as `docs/OLD_LOG10.md`)
Severity: **Major** (M2) — opening a modal from a menu started a nested dispatcher loop while the menu click was still on the stack, and Enter could confirm destructive actions.
Area: Dialog plumbing — `MainWindow.xaml.cs`, `SidePanelView.xaml.cs`, `Views/SmallDialogWindow.xaml.cs`

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150%.
- Any normal profile; tab/group/pin context menus and the Panels menu.

## Reproduction

1. Open a tab or group context menu and choose **New group…**, **Rename group…**, or **Delete group…** (same for pin dialogs).
2. Press **Enter** on a destructive dialog (Delete group / Delete pinned item).
3. Watch menu and dialog timing while the action opens.

## Expected

- The menu/click callback returns before the modal loop starts; no nested dispatcher re-entrancy.
- Destructive dialogs focus **Cancel**, Enter cancels, and the destructive action is a red button that must be clicked explicitly.
- Pure acknowledgement dialogs show a single close action.

## Actual

- Dialogs were shown synchronously inside the menu click callback, so the opening callback was still on the stack when the modal dispatcher loop began.
- Destructive dialogs defaulted to the confirm button; pressing Enter could delete a group or pin by surprise.
- Acknowledgement dialogs showed a redundant Cancel button.

## Suspected cause

- Synchronous `ShowDialog()` calls in menu handlers, plus default WPF `IsDefault` behavior on the confirm button.

## Proposed fix (approved)

- Defer every modal until the opening callback has returned.
- For destructive dialogs: Cancel is the default and is focused; confirm uses the danger style and is not the default.
- Hide Cancel for pure acknowledgements.

## Resolution (verified)

- `ShowSmallDialogAsync` now awaits `Dispatcher.Yield(DispatcherPriority.Input)` before `SmallDialogWindow.Show`, so menu/automation callbacks return before the modal loop starts.
- `SmallDialogWindow`: when `IsDanger`, `CancelButton.IsDefault = true`, `ConfirmButton.IsDefault = false` with `DangerButtonStyle`, and Cancel receives focus; acknowledgement-only dialogs hide Cancel.
- **Verification:** group and pin dialogs open after their menus close; pressing Enter on **Delete group** kept the group (DB row intact); the red **Delete group** button removed it; the same safe-default flow was exercised on **Delete "Docs"?** (Enter kept the pin, red button removed it). Build 0 warnings / 0 errors; 155/155 tests pass.

## Evidence

- `docs/evidence/m2/log10-danger-dialog.png` — destructive dialog with Cancel-focused safe default and red confirm button.
- Archived original report: `docs/OLD_LOG10.md`.
