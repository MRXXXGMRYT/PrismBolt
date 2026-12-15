# LOG3 — Windows 10 legacy Acrylic washes out window content

Status: **Open** (awaiting approval to fix)
Severity: **High** — light theme becomes low-contrast/unreadable under the default `Auto` backdrop on Windows 10.
Area: Window backdrop / theming

## Environment

- Windows 10 22H2 (build 19045); `Auto` backdrop resolves to **Acrylic** (legacy path,
  `WindowEffects.cs` lines 94–102, 168–188).
- Test profile temporarily set to Light theme, then to a red home wallpaper (`#FFFF0000`) for diagnosis.
- Profile later restored to Dark / `Auto` / `#FF0B0B0C`.

## Reproduction

1. Set theme to Light (`settings.json` edit was used because Settings is blocked by LOG2).
2. Launch PrismBolt with the default `Auto` backdrop and maximize.
3. Compare with `backdrop: Solid` using the same theme and wallpaper.

## Expected

- Acrylic affects only the window frame/background subtly; text, chrome, and the home surface keep
  their theme contrast in both Dark and Light.
- Home wallpaper and its dark scrim render as authored.

## Actual

With **Acrylic** (legacy, Windows 10):

- Light theme is severely washed out. Sampled pixels (`pb-45-light-home.png`, 1920×1080):
  - home top `(1000,400)` = `#E4E5E6`, home bottom `(1000,1000)` = `#F9FAFA`
  - sidebar `(100,500)` = `#DCDDDD`, toolbar `(900,80)` = `#FFFFFF`
  - light surfaces/text lose intended contrast; the home hero's dark scrim is neutralized.
- Red-wallpaper diagnostic (`pb-46-redwallpaper-light.png`): the red wallpaper is lifted to pale pink —
  `(1000,400)` = `#FFDDDD`, `(1000,1000)` = `#FFF5F5` — instead of red under the dark scrim.
- Dark theme is also lifted under Acrylic: home sampled `#282627` instead of near-black `#0B0B0C`
  (`pb-38-home-full.png`); still legible, but blacks are visibly raised.

With **Solid** backdrop (same Light theme + red wallpaper, `pb-47-red-solid-light.png`):

- Correct rendering: home `(1000,400)` = `#B60000` (red under scrim), sidebar `#EBEBE8`,
  toolbar `#FFFFFF`, with proper contrast. This isolates the defect to the Acrylic compositing path.

## Suspected cause

- `WindowEffects.TryEnableLegacyAcrylic` uses a high-opacity tint:
  `isDark ? 0xCC18181B : 0xDDF2F2F0` (line 172). The light tint is ~87% opaque near-white.
- `WindowEffects.WindowBackgroundFor` returns `Brushes.Transparent` for any applied backdrop
  (lines 225–227), so the entire client area composites over that tint.
- On Windows 10's legacy accent path this tint visibly washes all WPF content, unlike the Windows 11
  DWM backdrop path.

## Proposed fix options (needs approval and Windows 11 verification)

1. Keep an opaque content background for the main content columns and let acrylic show only behind
   chrome/sidebar margins; or
2. Reduce legacy tint alpha and/or use the dark tint for both themes on the home surface; or
3. Fall back to Solid automatically for the legacy acrylic path in Light theme.
4. Verify the Windows 11 Mica/DWM path is unaffected (needs a Windows 11 test machine).

## Evidence

- `pb-38-home-full.png`, `pb-45-light-home.png`, `pb-46-redwallpaper-light.png`,
  `pb-47-red-solid-light.png` in `C:\Users\pc\AppData\Local\Temp\opencode\`.
- Log lines: `Window backdrop applied: Acrylic` vs `Window backdrop applied: None`.
