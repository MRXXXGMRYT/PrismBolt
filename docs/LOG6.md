# LOG6 — Settings selected tab jumps to the bottom of the tab strip

Status: **Fixed — verified** (2026-12-15; approved, fixed, and runtime-verified; original report archived as `docs/OLD_LOG6.md`)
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

## Resolution (verified)

- **Root cause:** the custom `SettingsTabControlStyle` template hosted its headers in WPF's `TabPanel` inside a vertical left column. `TabPanel` positions headers around the selected item, so in this tall single-column arrangement the selected header was always arranged last (bottom).
- **Fix:** `src/PrismBolt.App/Themes/Controls.xaml` now hosts the tab items in a vertical `StackPanel IsItemsHost="True"` in `SettingsTabControlStyle` (declaration order is never rearranged by selection) and sets `HorizontalAlignment="Left"` on `SettingsTabItemStyle` so headers stay aligned. Tab content host, `AutomationProperties.Name` per tab, and keyboard/selection behavior are unchanged.
- **Verification (2026-12-15, 1920×1080 @ 150%, Windows 10 build 19045):**
  - Tab order is fixed at all times: Appearance `y=99`, Layout `y=159`, Home `y=219`, Search `y=279`, Privacy `y=339`, Behavior `y=399`, About `y=459`.
  - Selecting each of the seven tabs in turn via UIA `SelectionItemPattern` kept the exact same order and Y coordinates (`moved=[]` for every selection) and selected only the requested tab.
  - Keyboard `Ctrl+Tab` from the focused Appearance tab selected Layout; its selected state updated while the header stayed at `y=159`.
  - All 91 unit/integration tests pass; build has 0 warnings / 0 errors; Settings closed cleanly with exit code 0.
- **Screenshot:** `docs/evidence/m1/log6-fixed-tabs-initial.png` (all seven tabs in order with Appearance selected at top).

## Evidence

- UIA coordinates above (defect capture) and Resolution section (fixed capture).
- `docs/evidence/m1/log6-tab-order-appearance.png`, `docs/evidence/m1/log6-tab-order-layout.png` (before fix).
- `docs/evidence/m1/log6-fixed-tabs-initial.png` (after fix).
- Archived original report: `docs/OLD_LOG6.md`.
