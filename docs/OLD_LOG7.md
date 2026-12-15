# LOG7 — Record-backed Settings combo boxes display raw record text

Status: **Open** (awaiting approval to fix)
Severity: **Minor** (M1) — five Settings dropdowns show developer-facing `SettingOption { ... }` text instead of their labels, truncated inside the 210–240 px selection boxes; accessible selected-item names are also polluted.
Area: Settings window / `ComboBox` template and option model

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150%.
- Default profile (Dark / Auto / solid `#FF0B0B0C`); reproduces on every Settings open.

## Reproduction

1. Open Settings (`Ctrl+,` or the sidebar Settings button).
2. On **Appearance**, inspect the `Color mode` and `Backdrop` dropdown selection boxes.
3. On **Layout**, inspect `Tab placement`; on **Home**, inspect `Wallpaper`; on **Search**, inspect `Search engine`.
4. Open a dropdown and select another option; the raw record text remains in the closed selection box.

## Expected

- Selection boxes show the option labels: `Dark`, `Automatic`, `Sidebar`, `Solid color`, `Google`, etc.
- UI Automation selected-child names match those labels.

## Actual

- The selection boxes visibly render the C# record's `ToString()` output, clipped by the control width:
  - `SettingOption { Value = Dark,`
  - `SettingOption { Value = Auto,`
- UIA selected child names report the full record dump:
  - `Color mode` → `SettingOption { Value = Dark, Label = Dark }`
  - `Backdrop` → `SettingOption { Value = Auto, Label = Automatic }`
- The non-record-backed `Interface font` combo box (`IReadOnlyList<string>`, no `DisplayMemberPath`) correctly shows `Geist`, isolating the issue to record-backed option lists using `DisplayMemberPath="Label"`.

Affected controls — all five use `DisplayMemberPath="Label"` with `SelectedValuePath="Value"`:

| Setting | File location |
|---|---|
| Color mode | `src/PrismBolt.App/Views/SettingsWindow.xaml` lines 103–110 |
| Backdrop | `SettingsWindow.xaml` lines 124–131 |
| Tab placement | `SettingsWindow.xaml` lines 223–231 |
| Wallpaper | `SettingsWindow.xaml` lines 413–420 |
| Search engine | `SettingsWindow.xaml` lines 516–524 |

Option items come from `SettingOption<T>` in `src/PrismBolt.App/ViewModels/SettingsViewModel.cs` line 14:

```csharp
public sealed record SettingOption<T>(T Value, string Label);
```

Screenshot: `docs/evidence/m1/log7-combo-raw.png`.

## Suspected cause

- `src/PrismBolt.App/Themes/Controls.xaml` lines 608–696 (`SettingsComboBoxStyle`) replaces the default `ComboBox` template. Its selection-box `ContentPresenter` (`SelectedContent`, lines 628–636) binds `Content="{TemplateBinding SelectionBoxItem}"` and `ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}"`, but the `DisplayMemberPath` display template is not reaching the closed selection box; the record itself falls back to `ToString()`.
- The default WPF `ComboBox` template also binds `ContentTemplateSelector`/related selection-box properties, and `SettingOption<T>` has no display override. Either the custom template's selection presenter or its interaction with `DisplayMemberPath`/`SelectedValuePath` needs to be confirmed when fixing.
- Note the same raw record text is surfaced to UI Automation through the selected item, so this is an accessibility defect as well as a visual one.

## Proposed fix (needs approval)

- Investigate and correct the selection-box presentation in `SettingsComboBoxStyle`, e.g.:
  - bind the selection presenter consistently with the default `ComboBox` template and verify `DisplayMemberPath` produces the label in the closed box; or
  - give the record an explicit display template (`ItemTemplate` with a `TextBlock` bound to `Label`) or a `ToString()` override returning `Label`.
- Verify all five record-backed combos (plus `Interface font`) visually and via UIA selected-child names, and confirm dropdown item text and keyboard selection still work.
- Add a regression test/check covering both closed-box display and accessible names.

## Evidence

- `docs/evidence/m1/log7-combo-raw.png`.
- UIA selected-child names recorded above.
- Discovered during LOG4 Settings accessibility verification; not fixed under the five approved M1 fixes.
