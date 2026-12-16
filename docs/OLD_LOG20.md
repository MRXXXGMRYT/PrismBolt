# LOG20 - Rescan fonts aborts with a NullReferenceException on a valid font file

Status: **Open** (2026-12-16)
Severity: **Major** (M3) - the Rescan command threw an unhandled UI exception and the font list never refreshed, so a single font file could make the custom-font picker permanently stale.
Area: Custom font discovery - `src/PrismBolt.App/Services/ThemeService.cs`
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

- The list stays unchanged (stale).
- The application log records an unhandled UI exception:

  ```
  [ERROR] Unhandled UI exception #1: System.NullReferenceException: Object reference not set to an instance of an object.
     at MS.Internal.FontCache.FontFaceLayoutInfo.IntMap.TryGetValue(Int32 key, UInt16& value)
     at MS.Internal.FontCache.FontFaceLayoutInfo..ctor(Font font)
     at System.Windows.Media.GlyphTypeface.Initialize(Uri typefaceSource, StyleSimulations styleSimulations)
     at PrismBolt.App.Services.ThemeService.RescanCustomFonts(Boolean notify) ... line 81
     at PrismBolt.App.ViewModels.SettingsViewModel.RefreshFontOptions() ... line 791
  ```

- With the same file, `new GlyphTypeface(...)` succeeds under .NET Framework
  (Windows PowerShell) and the family name reads as `Georgia`, so the file is not
  corrupt - the .NET 10 WPF font cache fails on it internally.
- Every later Rescan also throws, even when the offending file is removed, because
  `RefreshFontOptions` calls `RescanCustomFonts` before `FontOptions.Clear()` and
  the exception skips the refresh. Removing the file requires an app restart.

## Suspected cause

- `ThemeService.RescanCustomFonts` only catches
  `ArgumentException`, `NotSupportedException`, and `IOException` per file.
- WPF's `GlyphTypeface` constructor can throw internal `NullReferenceException`
  for some otherwise usable fonts, which escapes the per-file guard, aborts the
  enumeration, and bubbles up to the dispatcher.
- The list refresh in `SettingsViewModel.RefreshFontOptions` never runs.

## Proposed fix (pending approval)

- Treat every per-file failure as "font not offered": catch `Exception` around a
  single font's discovery so the loop and the list refresh always complete.
- Keep the existing per-file try/catch shape; a font file is untrusted input and
  the scan is already documented as best-effort.
