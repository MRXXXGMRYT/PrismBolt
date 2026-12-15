# LOG6 — Settings selected tab jumps to the bottom of the tab strip

Status: **Open** (awaiting approval to fix)
Severity: **Minor** (M1) — Settings navigation order changes on every selection; disorienting for mouse users and makes tab order unstable for keyboard and screen-reader navigation.
Area: Settings window / `TabControl` template

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150%.
- Settings window opened from the main chrome during M1 fix verification.
- No profile change was involved; the defect reproduces on every Settings open.

## Reproduction

1. Open Settings (`Ctrl+,` or the sidebar Settings button).
2. Look at the left tab column: the selected tab (`Appearance`) is below all unselected tabs.
3. Select any other tab, e.g. `Layout`.

## Expected

- The seven tabs keep a fixed order — Appearance, Layout, Home, Search, Privacy, Behavior, About — regardless of which tab is selected.
- Selecting a tab changes only its selected visual state and content pane, never its position.

## Actual

The selected tab is always rendered last (bottom), and the remaining tabs rotate around it. UI Automation vertical coordinates from the verification run:

- On open (Appearance selected):

  | Tab | Selected | Y |
  |---|---|---|
  | Appearance | yes | 423 |
  | Layout | no | 99 |
  | Home | no | 153 |
  | Search | no | 207 |
  | Privacy | no | 261 |
  | Behavior | no | 315 |
  | About | no | 369 |

- After selecting `Layout`:

  | Tab | Selected | Y |
  |---|---|---|
  | Appearance | no | 369 |
  | Layout | yes | 423 |
  | Home | no | 99 |
  | Search | no | 153 |
  | Privacy | no | 207 |
  | Behavior | no | 261 |
  | About | no | 315 |

Screenshots:

- `docs/evidence/m1/log6-tab-order-appearance.png`
- `docs/evidence/m1/log6-tab-order-layout.png`

## Suspected cause

- `src/PrismBolt.App/Views/SettingsWindow.xaml` line 70 creates `<TabControl ... Style="{StaticResource SettingsTabControlStyle}">` without setting `TabStripPlacement`, so it keeps the default `Top` placement.
- `src/PrismBolt.App/Themes/Controls.xaml` lines 788–816 (`SettingsTabControlStyle`) place a `TabPanel IsItemsHost="True"` in the 206 px left column and stack its `168×36` tab headers vertically, but the `TabControl`/`TabPanel` placement metadata still describes a horizontal top strip.
- WPF's `TabPanel` rearranges headers around the selected item based on strip placement and wrapping; with the mismatched vertical layout the selected header is arranged last. The exact `TabPanel` ordering rule should be confirmed during the fix rather than assumed.

## Proposed fix (needs approval)

- Make the tab strip order independent of selection. Options to evaluate:
  1. Replace the `TabPanel` header host with a stable-order navigation list (e.g. `ListBox`/`ItemsControl` of radio-style buttons bound to the same selection) while keeping the existing `TabControl` content host or `SettingsViewModel` selection.
  2. Or keep `TabControl` but configure a vertical/left placement and a custom panel that preserves declaration order; verify WPF `TabPanel` does not still move the selected header.
- Preserve existing `AutomationProperties.Name` values on each tab and keyboard arrow navigation.
- Add a regression check that selects every tab in turn and asserts the seven headers keep a constant Y order.

## Evidence

- UIA coordinates above.
- `docs/evidence/m1/log6-tab-order-appearance.png`, `docs/evidence/m1/log6-tab-order-layout.png`.
- Discovered during LOG4 Settings accessibility verification; not fixed under the five approved M1 fixes.
