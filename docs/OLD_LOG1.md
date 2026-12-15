# LOG1 — Main window overflows small/high-DPI work areas

Status: **Open** (awaiting approval to fix)
Severity: **High** — window controls and content can be unreachable on common laptop resolutions.
Area: Window sizing / startup layout

## Environment

- Windows 10 22H2 (build 19045), test display at times 1280×720 @ 150% (144 DPI).
- PrismBolt Debug build, default theme/backdrop.
- DIP work area on that display: approximately **853×480**.

## Reproduction

1. Set the display to 1280×720 with 150% scaling (or any configuration whose DIP work area is smaller than the window's minimums).
2. Launch PrismBolt.
3. Inspect the window position and use UI Automation to read button bounding rectangles.

## Expected

- The window opens fully inside the work area (including title/window controls).
- Minimum window size (or initial size) never exceeds the work area on supported displays.
- Settings window likewise fits, with its content scrolling when the viewport is short.

## Actual

- `MainWindow.xaml` declares `Width="1280"`, `Height="820"`, `MinWidth="900"`, `MinHeight="580"`.
  On the 853×480 DIP work area the window is larger than both the work area and its own minimum.
- UIA bounding rectangles captured during the smoke run showed window/toolbar controls above the screen:
  - `MinimizeButton` at `Y=-75`, `MaximizeButton`/close at `Y=-75`
  - Back/Forward/Reload/Home and right-side toolbar buttons at `Y=-7`
  - Home content clipped; the fixed brand text and search area crowded the chrome.
- `SettingsWindow.xaml` declares `Width="860"`, `Height="700"`, `MinWidth="760"`, `MinHeight="560"`,
  which exceeds the 853×480 DIP work area as well. (Settings could not be fully exercised — see LOG2.)

## Suspected cause

Static window dimensions and minimum sizes with `WindowStartupLocation="CenterScreen"` /
`CenterOwner`; no clamp against `SystemParameters.WorkArea` at startup or when the owner is smaller
than the settings window.

## Proposed fix (needs approval)

- Clamp initial width/height to the current monitor work area (e.g. 92–95% of work area) at startup.
- Lower `MinWidth`/`MinHeight` for `MainWindow` to values that fit 1366×768 @ 125–150% and
  1280×720 @ 150% (candidate: ~720×480 DIP), keeping the layout usable by collapsing the sidebar /
  allowing horizontal compression.
- For `SettingsWindow`, size to `min(860×700, work area − margins)` and/or host the content in a
  ScrollViewer so short viewports remain fully operable.
- Re-test on 1280×720 @ 150% and 1920×1080 @ 100%/150%.

## Evidence

- Smoke screenshots `pb-01`…`pb-47` (temp folder) and UIA dumps from the M1 smoke run.
