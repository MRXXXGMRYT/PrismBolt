# LOG5 — Home brand text overlaps scrolling content at short viewports

Status: **Open** (awaiting approval to fix)
Severity: **Minor** — visual polish; content remains usable.
Area: Home surface layout

## Environment

- Windows 10 22H2, window maximized on the 1280×720 @ 150% display (short DIP viewport).
- Home surface with enough recent/frequent entries to become scrollable.

## Reproduction

1. Launch PrismBolt and open the Home surface.
2. Ensure the recent/frequent sections make the home content taller than the viewport.
3. Scroll the home surface down (mouse wheel or UIA ScrollPattern).

## Expected

- The fixed `PrismBolt` brand text and scrolling content never overlap; the brand stays in a
  reserved header band or scrolls away with the content.

## Actual

- On short viewports the scrolled content (search pill/cards) moves under the fixed brand text,
  producing an overlap/collision in the top-left area. The brand is painted at a fixed margin
  (`HomeView.xaml` lines 8–15) while the `ScrollViewer` starts at the top of the same Grid
  (lines 17–22).

## Suspected cause

- The brand `TextBlock` and the `ScrollViewer` occupy the same visual layer; the scroll content has no
  top inset reserving the brand band, and the brand does not scroll with content.

## Proposed fix options (needs approval)

1. Move the brand inside the ScrollViewer as the first element so it scrolls naturally; or
2. Keep the brand fixed but add top padding/margin to the scroll content equal to the brand band; or
3. Give the brand a subtle scrim/header background so overlapping text stays readable.

## Evidence

- `pb-39-home-scrolled.png` (scrolled home on the short viewport) in
  `C:\Users\pc\AppData\Local\Temp\opencode\`.
