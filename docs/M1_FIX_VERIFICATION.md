# Milestone 1 — Fix Verification Report

Date: 2026-12-15
Scope: Five approved M1 fixes from `docs/OLD_LOG1.md` … `docs/OLD_LOG5.md`, plus approved follow-up fixes for `docs/LOG6.md` and `docs/LOG7.md`.
Result: **All five original fixes and both follow-up fixes (LOG6, LOG7) verified.** LOG6 and LOG7 were discovered during the original verification pass, then approved, fixed, and re-verified (see [Follow-up fixes](#follow-up-fixes--log6-and-log7-approved-and-verified)).

## Environment and baseline

| Item | Value |
|---|---|
| OS | Windows 10 22H2, build 19045 |
| Runtime | .NET 10, WebView2 Runtime 158.0.4370.61 |
| Build | Debug, `net10.0-windows10.0.19041.0` (WPF app) / `net10.0` (libraries, tests) |
| Primary display | 1920×1080 @ 60 Hz, 150% scaling (system DPI 144), restored at end |
| Profile after verification | `default`: Dark / Auto / accent `#FFFFFFFF` / solid wallpaper `#FF0B0B0C` |
| Build check | `dotnet build PrismBolt.sln -c Debug -m:1 --nologo` → **0 warnings, 0 errors** |
| Test check | `dotnet test tests\PrismBolt.Tests\PrismBolt.Tests.csproj -c Debug -m:1 --nologo --no-build` → **91 passed, 0 failed, 0 skipped** (904 ms; re-run after LOG6/LOG7 fixes) |

All UI Automation checks and screenshots were taken from the built `PrismBolt.exe` launched against the `default` profile. Every test session was closed cleanly; the final log line is `[pid:10628] PrismBolt exiting (code 0)` in `%LocalAppData%\PrismBolt\logs\app-2026-12-15.log`. No PrismBolt process is running.

Screenshots referenced below are copied under `docs/evidence/m1/`.

## Summary

| Issue | Fix verified | Evidence |
|---|---|---|
| LOG1 — Window overflows small/high-DPI work areas | Yes, with mode caveat below | Rect measurements at 1920×1080@150%, actual 1280×720@60 launch, forced 837×464 DIP geometry; `small2-*`, `small-*` screenshots |
| LOG2 — Settings crashes on TwoWay binding to read-only `DataPath` | Yes | Settings opens via sidebar and `Ctrl+,`; About shows read-only data path; Cancel/Escape close cleanly |
| LOG3 — Windows 10 legacy Acrylic washes out content | Yes on Windows 10; Windows 11 path unverified | `Window backdrop applied: None`; Light/red-wallpaper pixel samples match solid rendering; updated Settings hint |
| LOG4 — Icon buttons and home cards lack accessible names | Yes, with slider/ScrollBar template-internal exclusion disclosed below | UIA dumps for main chrome, home cards, tabs, Settings; Maximize↔Restore name change; Example Domain tab/document |
| LOG5 — Home brand overlaps scrolling content | Yes | Brand inside `ScrollViewer`; scroll deltas; brand scrolls off-screen with content at 50–55% |
| LOG6 — Settings selected tab jumps to bottom (follow-up) | Yes | Fixed tab order/Y across all seven selections; keyboard `Ctrl+Tab`; `log6-fixed-tabs-initial.png` |
| LOG7 — Record-backed Settings combos show raw record text (follow-up) | Yes | Selection boxes + UIA names show labels for all five combos and font; keyboard selection and dropdown items checked; `log7-fixed-*.png` |

---

## LOG1 — Main window and Settings fit small/high-DPI work areas

**Fix in place**

- `src/PrismBolt.App/Services/WindowSizing.cs` — clamps minimum and initial size to the monitor work area (using `GetDpiForWindow` for real window DPI) and centers/clamps `Left`/`Top`; for owned Settings it uses the owner's monitor and center.
- `src/PrismBolt.App/MainWindow.xaml` / `MainWindow.xaml.cs` — `WindowStartupLocation="Manual"`, `MinWidth="760"`, `MinHeight="460"`; `WindowSizing.ClampToWorkArea(this)` in `OnSourceInitialized`.
- `src/PrismBolt.App/Views/SettingsWindow.xaml` / `SettingsWindow.xaml.cs` — `WindowStartupLocation="Manual"`, `MinWidth="700"`, `MinHeight="420"`; owner-aware `WindowSizing.ClampToWorkArea(this, margin: 24, owner: Owner)`.

**Verification**

1. **1920×1080 @ 150% (144 DPI)**
   - Main window startup rect: `L=12 T=12 R=1908 B=1068` → **1896×1056**, fully inside the work area.
   - Settings window rect: `L=315 T=18 R=1605 B=1062` → **1290×1044**, centered over the owner and entirely on-screen.
2. **1280×720 mode switch (actual launch)**
   - Display switched to 1280×720 @ 60 Hz; Windows reported window DPI 96 for PrismBolt at launch in this session (see caveat).
   - Startup rect: `L=8 T=8 R=1272 B=712` → **1264×704**, fully on-screen; UIA main rect `8,8 1264×704`, `IsOffscreen=False`.
   - Chrome controls on-screen: Minimize `1134,8 46×36`, Maximize `1180,8 46×36`, Close `1226,8 46×36`; sidebar/toolbar controls (`Collapse sidebar`, `New tab`, `Settings`, `Move tabs to top`, `Reload`, `Home`) all `off=False` and within bounds.
3. **Forced 837×464 DIP geometry (96 DPI) — matches the 853×480 DIP work area minus the 16 DIP margin**
   - `MoveWindow(8, 8, 837, 464)` → window rect `8,8..845,472`, size **837×464**, UIA `IsOffscreen=False`.
   - Minimize `707,8 46×36`, Maximize `753,8 46×36`, Close `799,8 46×36` — all inside the window.
   - Checked controls present on-screen: `Collapse sidebar` `245,60`, `New tab` `22,104` and `728,53`, `Settings` `18,396` and `764,53`, `Move tabs to top` `18,428` and `800,53`, `Reload` `371,53`, `Home` `407,53`.
4. **Settings under short viewport (forced 829×456 DIP at `(12,12)`, 96 DPI)**
   - Window remained inside the viewport; the Settings content `ScrollViewer` exposed `ScrollPattern` and scrolled to **70%** (`small2-dip-settings-scrolled.png`).
   - Footer Cancel invoked successfully and the Settings window closed.
   - Earlier 1280×720 run likewise showed Settings scrollable (reached 60% in `small-log1-settings-scrolled.png`).

**Caveat — actual 1280×720 @ 150% not observed.** When the display mode was switched to 1280×720@60, `GetDpiForWindow` for PrismBolt returned **96** even though system metrics still reported 144 DPI. Therefore:

- 144 DPI scaling arithmetic is verified at 1920×1080 @ 150% (main 1896×1056 physical).
- Small-work-area behavior is verified with a real 1280×720 launch (96 DPI) and forced 837×464 / 829×456 DIP geometry at 96 DPI, not an actual 1280×720 @ 150% session. A manual retest on a real 1280×720 @ 150% session is recommended as external verification.

**Screenshots**

- `docs/evidence/m1/final-01-startup.png` — 1920×1080 @150% startup
- `docs/evidence/m1/small2-log1-startup-1280x720.png` — actual 1280×720 launch
- `docs/evidence/m1/small-log1-startup.png` — small-viewport launch
- `docs/evidence/m1/small2-dip-main.png` — forced 837×464 DIP main window
- `docs/evidence/m1/small-log1-settings-scrolled.png`, `small2-dip-settings.png`, `small2-dip-settings-scrolled.png` — Settings fitting and scrolling

---

## LOG2 — Settings crash on TwoWay binding to read-only `DataPath`

**Fix in place**

- `src/PrismBolt.App/Views/SettingsWindow.xaml`: the About data-path `TextBox` is `IsReadOnly="True"` and binds `Text="{Binding DataPath, Mode=OneWay}"`.

**Verification**

- Settings opens from **both** entry points: the sidebar `Settings` button and `Ctrl+,`. No dispatcher error dialog and no binding exception in the log.
- **About** tab displays the read-only data path `C:\Users\pc\AppData\Local\PrismBolt`.
- **Cancel** closes Settings without saving and the main window is re-enabled (`IsEnabled=True`).
- **Escape** closes Settings as well.
- After closing, the main window receives input and Maximize/Restore works normally.

**Screenshots**

- `docs/evidence/m1/final-02-settings.png` — Settings open at default page
- `docs/evidence/m1/final-03-settings-about.png` — About tab with read-only `DataPath`

---

## LOG3 — Windows 10 legacy Acrylic washes out window content

**Fix in place**

- `src/PrismBolt.App/Services/WindowEffects.cs`: the legacy Windows 10 Acrylic path was removed. Mica/Acrylic DWM backdrops are used only when `SupportsMica` (`WindowsBuild >= 22621`, i.e. Windows 11); on Windows 10 `Auto`, `Mica`, and `Acrylic` all resolve to `None`, and `WindowBackgroundFor` returns the solid theme brush, so the window uses the opaque theme background.
- `src/PrismBolt.App/Views/SettingsWindow.xaml` line 116: hint now reads **“Mica and Acrylic require Windows 11. Windows 10 uses a solid surface.”**
- `WindowEffects.cs` header comment documents why legacy Acrylic is not used.

**Verification (Windows 10 build 19045, Light theme, explicit `Acrylic` backdrop, red wallpaper `#FFFF0000`)**

- Profile temporarily set to `theme: Light`, `backdrop: Acrylic`, `wallpaperColor: #FFFF0000`.
- Log reports `Window backdrop applied: None` for startup (no `Acrylic` applied).
- Screenshot `log3-light-acrylic-win10.png` (maximized/optimal 1920×1080) is readable; sampled pixels:

  | Sample point | Rendered pixel | Interpretation |
  |---|---|---|
  | Home `(1000,300)` | `#BD0000` | red wallpaper under scrim |
  | Home `(1000,400)` | `#B60000` | matches the earlier proper solid-backdrop reference `#B60000` |
  | Home `(1000,700)` | `#9D0000` | red wallpaper under scrim |
  | Home `(1000,1000)` | `#B9B9C3` | home card / light surface |
  | Sidebar `(200,500)` | `#EBEBE8` | light sidebar surface with contrast |
  | Toolbar `(1500,100)` | `#FFFFFF` | white toolbar chrome |

  The broken Acrylic samples from OLD_LOG3 (`#E4E5E6`/`#F9FAFA`/`#FFDDDD`/`#FFF5F5`) are gone; home wallpaper renders red under its scrim as authored.
- In Settings, UIA finds the new hint text at `692,421 812×21` (`Mica and Acrylic require Windows 11. Windows 10 uses a solid surface.`); the old text (`Mica requires Windows 11. Acrylic and solid surfaces work on Windows 10.`) is absent.
- Profile was restored to Dark / Auto / `#FF0B0B0C` afterwards; the restore was confirmed by reopening settings state and the final log.

**Caveat — Windows 11 path not executable here.** This machine is Windows 10 build 19045, so the Windows 11 DWM Mica/Acrylic/rounded-corner path (`SupportsMica`) cannot be exercised. It requires manual verification on a Windows 11 machine. On Windows 10 the behavior is now intentionally solid-surface regardless of the Mica/Acrylic selection, with the Settings hint explaining this.

**Screenshots**

- `docs/evidence/m1/log3-light-acrylic-win10.png` — Light theme + forced Acrylic + red wallpaper on Windows 10
- `docs/evidence/m1/log3-settings-hint-light.png` — Settings hint text

---

## LOG4 — Icon buttons and home cards lack accessible names

**Fix in place**

- Explicit `AutomationProperties.Name` added across window controls, toolbar/navigation buttons, sidebar/tab-close controls, home cards/search, and Settings controls (tabs, combos, toggles, sliders, text fields, swatches, footer buttons).
- `WindowControls.SetMaximized` updates the max/restore button name together with its glyph/tooltip; tab buttons expose the tab title and close button exposes `Close tab: <title>`.

**Verification (UI Automation)**

- **Main chrome** (home surface, after `Ctrl+T`): buttons report meaningful names including:
  - `Minimize`, `Maximize`, `Close`
  - `Collapse sidebar` (HelpText `Collapse sidebar (Ctrl+Alt+S switches side/top)`)
  - `New tab` (sidebar and toolbar; HelpText `New tab (Ctrl+T)`)
  - `Settings` (HelpText `Settings (Ctrl+,)`)
  - `Move tabs to top` (HelpText `Toggle tab placement (Ctrl+Alt+S)`)
  - `Back`, `Forward`, `Reload`, `Home`
  - tab close `Close tab: New tab` (HelpText `Close tab`)
  - home cards expose their accessible label, e.g. `Open Example Domain (example.com)`; home search edit is named `Search the web`.
- **Maximize/Restore toggle**: invoking the button changes window state `Normal → Maximized → Normal`; button name changes `Maximize → Restore → Maximize` (and glyph/tooltip follow).
- **After navigating to Example Domain**:
  - sidebar tab button name `Example Domain`
  - tab close button name `Close tab: Example Domain`
  - document accessible name `Example Domain`
- **Settings**: tabs (`Appearance` … `About`), combo boxes (`Color mode`, `Backdrop`, `Interface font`, etc.), toggles, sliders (e.g. `Sidebar width`), text fields (`Accent color`, etc.), color swatch buttons (e.g. `White`, `Silver` …), and footer buttons (`Save`, `Cancel`, `Close`) all expose names.
- **Audit caveat — Slider template internals**: after excluding ScrollBar template internals (as in the original audit), the only unnamed non-scrollbar controls are **6 unnamed `RepeatButton`s and 3 unnamed `Thumb`s** inside the templates of the three named, non-focusable `Slider` controls (e.g. `Sidebar width` Slider rect `1129,447 390×39`, children `RepeatButton name='' class='RepeatButton' focusable=False`, second `RepeatButton name=''`, `Thumb name='' class='Thumb' focusable=False`; 2 RepeatButtons + 1 Thumb per slider × 3 sliders). These are template internals of a named Slider, not separately focusable tab stops, and are treated like ScrollBar template internals for this audit. This exclusion is explicitly disclosed; names can be added to the slider internals later if desired.
- **New Settings defects found while auditing**: LOG6 (selected tab jumps to bottom, unstable order) and LOG7 (record-backed ComboBox selected text exposes raw `SettingOption { ... }` text) — logged, approved, fixed, and verified; see [Follow-up fixes](#follow-up-fixes--log6-and-log7-approved-and-verified).

**Screenshots**

- `docs/evidence/m1/final-04-newtab-verify.png` — home/chrome after `Ctrl+T`
- `docs/evidence/m1/final-05-settings-named.png` — Settings controls
- `docs/evidence/m1/final-06-maximized.png` — maximized state/Restore name
- `docs/evidence/m1/final-07-example-domain.png` — Example Domain tab/document names

---

## LOG5 — Home brand overlaps scrolling content at short viewports

**Fix in place**

- `src/PrismBolt.App/Views/HomeView.xaml`: the `PrismBolt` brand `TextBlock` was moved inside the home `ScrollViewer` as its first child (lines 8–22), above the centered clock/search/cards stack, so the brand scrolls away with the content instead of painting at a fixed offset over it.

**Verification**

- At the short viewport, the Home `ScrollViewer` (`rect=288,98 557×374` at forced 837×464 DIP geometry) was vertically scrollable with `VerticalViewSize = 32.7%`.
- At **0.5%** scroll, brand, search, and first card all moved by `deltaY = -4`.
- At **1.5%** scroll, all moved by `deltaY = -12`.
- At **50%** and **55%** scroll, the brand moved completely out of the viewport (`MISSING` from UIA hit-test region) and the content showed no fixed brand overlay/overlap.
- Earlier 1280×720 run showed the same scroll-linked movement and no overlap; screenshots confirm clean scrolled layouts.

**Screenshots**

- `docs/evidence/m1/small2-log5-home-scrolled-large.png` — home scrolled by large increment
- `docs/evidence/m1/small2-log5-home-scrolled-55.png` — home at 55% scroll (brand scrolled away, no fixed overlay)

---

## Follow-up fixes — LOG6 and LOG7 (approved and verified)

Both defects surfaced during the Settings/accessibility verification pass, were logged as open issues, then approved by the user, fixed, and re-verified on 2026-12-15. Originals are archived as `docs/OLD_LOG6.md` and `docs/OLD_LOG7.md`; resolved logs are `docs/LOG6.md` and `docs/LOG7.md`.

| Log | Issue | Resolution | Status |
|---|---|---|---|
| `docs/LOG6.md` | Settings selected tab always jumped to the bottom of the tab strip; tab order changed on each selection. | `SettingsTabControlStyle` in `src/PrismBolt.App/Themes/Controls.xaml` now hosts headers in a vertical `StackPanel IsItemsHost="True"` instead of `TabPanel` (which reorders around the selected header); `SettingsTabItemStyle` sets `HorizontalAlignment="Left"`. | **Fixed — verified** |
| `docs/LOG7.md` | Five record-backed Settings ComboBoxes displayed raw `SettingOption { Value = …, Label = … }` text (clipped), including in UIA names. | Added `ContentTemplateSelector="{TemplateBinding ItemTemplateSelector}"` to the `SelectedContent` presenter in `SettingsComboBoxStyle` (so `DisplayMemberPath="Label"` applies in the closed selection box), and `SettingOption<T>.ToString()` now returns `Label` for automation peers/fallback text. | **Fixed — verified** |

**LOG6 verification**

- Fixed header coordinates at 1920×1080 @150%: Appearance `y=99`, Layout `y=159`, Home `y=219`, Search `y=279`, Privacy `y=339`, Behavior `y=399`, About `y=459` (all `x=339 252×54` UIA bounds including template hit area).
- Selecting each of the seven tabs via UIA `SelectionItemPattern` kept the order `Appearance,Layout,Home,Search,Privacy,Behavior,About` and every Y coordinate unchanged (`moved=[]`); selected state always matched the requested tab.
- Keyboard `Ctrl+Tab` from the focused Appearance tab selected Layout while headers stayed fixed.
- Screenshot: `docs/evidence/m1/log6-fixed-tabs-initial.png` (before: `log6-tab-order-appearance.png`, `log6-tab-order-layout.png`).

**LOG7 verification**

- Visual selection boxes show `Dark`, `Automatic`, `Geist`, `Sidebar`, `Solid color`, `Google` with no raw record text.
- UIA selected-child names: `Color mode` → `Dark`, `Backdrop` → `Automatic`, `Interface font` → `Geist`, `Tab placement` → `Sidebar`, `Wallpaper` → `Solid color`, `Search engine` → `Google`.
- Focused `Color mode`, sent `Alt+Down`, `Down`, `Enter`: selection box and UIA name updated to `Light`; Cancel discarded the draft (persisted profile remained Dark / Auto).
- Expanded `Color mode` dropdown exposes items `Dark`, `Light`, `Follow system`; popup screenshot confirms labels render correctly.
- Screenshots: `docs/evidence/m1/log7-fixed-combos-appearance.png`, `log7-fixed-combo-light.png`, `log7-fixed-dropdown.png` (before: `log7-combo-raw.png`).

## Verification gaps and caveats (explicit)

1. **Windows 11 Mica/Acrylic UI path** cannot be tested on this Windows 10 build 19045 machine; manual verification on Windows 11 is required. Windows 10 intentionally uses solid theme surfaces and logs `Window backdrop applied: None`.
2. **Actual 1280×720 @ 150% display session** was not observed: after switching the display mode to 1280×720@60, the PrismBolt window still reported DPI 96 while system metrics reported 144. The 144-DPI scaling logic was verified at 1920×1080@150%, and small-work-area behavior via actual 1280×720 launch plus forced 837×464 / 829×456 DIP geometry at 96 DPI. Recommend a manual retest on a real 1280×720@150% session.
3. **Slider template internals** (`6 RepeatButton` + `3 Thumb` children of three named, non-focusable `Slider`s) remain unnamed and are excluded from the accessible-name audit in the same manner as `ScrollBar` template internals; this is disclosed rather than hidden, and names can be added on request.

## Final state

- Profile restored to `default`: Dark / Auto / accent `#FFFFFFFF` / home wallpaper Solid `#FF0B0B0C`.
- Display restored to 1920×1080 @ 60 Hz @ 150% (system DPI 144).
- No PrismBolt process running.
- Log tail: `[pid:10628] PrismBolt exiting (code 0)`.
- Build and tests green (0 warnings / 0 errors; 91/91 tests passed after the LOG6/LOG7 fixes).
