# LOG4 — Icon buttons and home cards lack accessible names

Status: **Open** (awaiting approval to fix)
Severity: **Minor** (M1) — screen readers cannot identify most controls.
Area: Accessibility / UI Automation

## Environment

- Windows 10 22H2, PrismBolt Debug build, home surface and chrome visible, UI Automation dumps taken.

## Reproduction

1. Launch PrismBolt with at least one tab / the home surface visible.
2. Enumerate descendants with UI Automation and print `Name`, `HelpText`, `AutomationId`.

## Expected

- Every interactive control exposes a meaningful `AutomationProperties.Name`
  (e.g. "New tab", "Settings", "Close tab", "Open Wikipedia — Wikipedia").
- Tooltips may supplement, but screen-reader names do not depend on them.

## Actual

- 29 buttons were found. Icon-only chrome buttons report an empty or `?` `Name` and carry their
  description only in `HelpText`, e.g.:
  - `name='' help='New tab (Ctrl+T)'`, `name='' help='Settings (Ctrl+,)'`
  - `name='?' help='Minimize'`, `name='?' help='Back (Alt+Left)'`, `name='?' help='Home'`
  - tab close: `name='?' help='Close tab'`
- Home cards are buttons with **both** `Name` and `HelpText` empty — a screen reader announces only
  "button"; the card's site title/URL is not exposed.

## Suspected cause

- Icon-only controls rely on the Lucide glyph content and tooltips; no explicit
  `AutomationProperties.Name` is set on the buttons, window controls, or home-card template.
- The `?` names likely come from the private-use icon glyph being surfaced as text by UIA.

## Proposed fix (needs approval)

- Add `AutomationProperties.Name` to window controls, toolbar buttons, sidebar buttons, tab close,
  and other icon-only buttons.
- Add an accessible name to home cards derived from the site title/URL,
  e.g. `AutomationProperties.Name="{Binding AccessibleLabel}"`.
- Re-run the UIA dump and verify every interactive element has a non-empty, meaningful name.
