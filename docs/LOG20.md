# LOG20 - Rescan fonts aborts with a NullReferenceException on a valid font file

Status: **Fixed - verified** (2026-12-16; approved, fixed, and runtime-verified; original report archived as `docs/OLD_LOG20.md`)
Severity: **Major** (M3) - the Rescan command threw an unhandled UI exception and the font list never refreshed, so newly installed fonts could not be used until the application restarted.
Area: Custom font discovery - `src/PrismBolt.App/Services/ThemeService.cs`, `src/PrismBolt.Core/Services/AppPaths.cs`
Found during: M3 runtime verification (custom fonts).

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920x1080 @ 150%.
- Data root `C:\Users\pc\AppData\Local\Temp\opencode\pb-m3-run2`, `fonts` folder containing valid TrueType files copied from `C:\Windows\Fonts`.

## Reproduction

1. Start PrismBolt with `arial.ttf` in the `fonts` folder and confirm **Arial** appears under Settings -> Appearance -> Interface font.
2. Copy the valid Windows font `georgia.ttf` into the same `fonts` folder.
3. In Settings -> Appearance, click **Rescan**.

## Expected

- **Georgia** appears in the Interface font list (as Arial did).
- If WPF cannot read a particular file, that file is skipped and the rest of the
  list still refreshes.

## Actual

- The list stayed unchanged (stale).
- The application log recorded an unhandled UI exception:

  ```
  [ERROR] Unhandled UI exception #1: System.NullReferenceException: Object reference not set to an instance of an object.
     at MS.Internal.FontCache.FontFaceLayoutInfo.IntMap.TryGetValue(Int32 key, UInt16& value)
     at MS.Internal.FontCache.FontFaceLayoutInfo..ctor(Font font)
     at System.Windows.Media.GlyphTypeface.Initialize(Uri typefaceSource, StyleSimulations styleSimulations)
     at PrismBolt.App.Services.ThemeService.RescanCustomFonts(Boolean notify) ... line 81
     at PrismBolt.App.ViewModels.SettingsViewModel.RefreshFontOptions() ... line 791
  ```

- Georgia was **not** inherently unreadable: if the same file was present at
  application startup, it loaded and appeared in the list. The failure occurred
  only for files added to the folder while PrismBolt was running.
- After the first failure, every later Rescan also threw, even for other fonts,
  because `RefreshFontOptions` calls `RescanCustomFonts` before
  `FontOptions.Clear()` and the exception skipped the refresh. The process had to
  be restarted to recover.

## Root cause

- WPF caches a font directory the first time any font in it is read. Font files
  added to that directory afterwards are not visible to the font cache, and
  `new GlyphTypeface(fileUri)` throws an internal `NullReferenceException` from
  `MS.Internal.FontCache.FontFaceLayoutInfo`.
- A minimal .NET 10 WPF harness reproduced it: Arial loaded, then a newly copied
  Comic Sans or Georgia threw `NullReferenceException`; copying the same font into
  a fresh directory loaded normally. `.NET Framework` loads all three files, so
  this is a .NET 10 WPF font-cache behavior, not a corrupt font.
- The per-file guard only caught `ArgumentException`, `NotSupportedException`,
  and `IOException`, so the WPF exception escaped, aborted the enumeration, and
  bubbled up to the dispatcher.

## Resolution (verified)

1. **Per-file isolation:** the scan catches every per-file failure, so one font
   that WPF cannot parse is skipped and the rest of the list still refreshes.
2. **Content-addressed font cache:** every font is copied to
   `%DataRoot%\fontcache\<sha256>\font.<ext>` and loaded from that directory.
   A never-before-seen directory is scanned fresh by WPF, so fonts installed
   while PrismBolt is running load immediately. `AppPaths.FontCacheDirectory` was
   added and is created by `EnsureCreated`.
3. Cache directories from earlier runs are pruned once at startup, before any
   font is applied; the scan recreates copies for fonts that still exist.

- **Verification:** started with ten valid system fonts in the `fonts` folder;
  all ten appeared (Arial, Calibri, Comic Sans MS, Consolas, Courier New,
  Georgia, Segoe UI, Tahoma, Times New Roman, Verdana). Then copied
  `impact.ttf` into the folder while the app was running, clicked **Rescan**,
  and **Impact** appeared immediately with no `Unhandled UI exception` in the
  log. Selecting **Consolas** and saving switched the whole interface to the
  monospace face and persisted `"uiFont": "Consolas"`; selecting **Geist**
  restored the default. The wordmark and home clock stayed on the bundled serif
  face throughout.
- Build 0 warnings / 0 errors; 326/326 tests pass.

## Evidence

- `docs/evidence/m3/fonts-list.png` - Interface font list with bundled and custom fonts.
- `docs/evidence/m3/fonts-consolas-applied.png` - the interface rendered in the custom Consolas font.
- Archived original report: `docs/OLD_LOG20.md`.
