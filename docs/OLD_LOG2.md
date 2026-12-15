# LOG2 — Settings window crashes: TwoWay binding on read-only `DataPath`

Status: **Open** (awaiting approval to fix)
Severity: **Blocker** — Settings UI cannot be opened at all, so no M1 settings behavior can be tested.
Area: Settings window / data binding

## Environment

- Windows 10 22H2, PrismBolt Debug build, default profile.
- Reproduced with both entry points: `Ctrl+,` and the sidebar Settings button.

## Reproduction

1. Launch PrismBolt.
2. Press `Ctrl+,` or invoke the Settings button.
3. A modal WPF error dialog appears; the Settings window never opens.

## Expected

- Settings window opens on the previously selected page.

## Actual

Exception surfaced by the dispatcher error dialog:

```
System.InvalidOperationException: A TwoWay or OneWayToSource binding cannot work on
the read-only property 'DataPath' of type 'PrismBolt.App.ViewModels.SettingsViewModel'.
```

The exception is raised while `SettingsWindow.ShowDialog()` initializes the XAML tree.

## Cause

- `src/PrismBolt.App/Views/SettingsWindow.xaml` line 695:
  `<TextBox ... Text="{Binding DataPath}" />`
- `src/PrismBolt.App/ViewModels/SettingsViewModel.cs` line 195:
  `public string DataPath => _paths.DataRoot;`
- `TextBox.Text` binds TwoWay by default; the source property has no setter.

## Additional observation

- After dismissing the error dialog once, the PrismBolt process exited without an `exiting` log line.
  A later instance survived the same binding error twice, so process death after the dialog is not
  consistently reproducible. The binding failure itself is 100% reproducible.

## Proposed fix (needs approval)

- Bind the data-path field with `Mode=OneWay` and make the TextBox read-only
  (`IsReadOnly="True"` plus read-only styling), since the path is informational and not editable.
- Audit remaining `TextBox` bindings for other read-only targets (grep found only `DataPath`;
  `VersionText` is a TextBlock, and `WallpaperImagePath` has a setter).
- Re-run the full Settings smoke pass (all tabs, save/cancel/Escape, validation, appearance changes).

## Evidence

- Runtime exception text above; log: `%LocalAppData%\PrismBolt\logs\app-2026-12-15.log`.
