# LOG14 — Downloads panel crashes on read-only ProgressPercent; error reporting escalates to stack overflow

Status: **Fixed — verified** (2026-12-16; approved, fixed, and runtime-verified; original report archived as `docs/OLD_LOG14.md`)
Severity: **Critical** (M2) — opening the Downloads panel during an active download crashed the app (exit code 0xC00000FD) and produced a 24.9 MB log.
Area: Downloads panel binding; unhandled UI exception reporting — `Views/SidePanelView.xaml`, `App.xaml.cs`

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150%.
- Local TCP server on `127.0.0.1:8765` serving a 181-byte `pb-test.zip`.

## Reproduction

1. Start a download (local server used).
2. While it is in progress, open **Panels → Downloads**.
3. Observe the panel and the log.

## Expected

- The Downloads panel renders the item and its progress without an exception.

## Actual

- `XamlParseException`: *A TwoWay or OneWayToSource binding cannot work on the read-only property 'ProgressPercent' of type 'PrismBolt.App.ViewModels.DownloadItemViewModel'.*
- The exception repeated on every layout pass. `DispatcherUnhandledException` showed a synchronous error `MessageBox` from inside the failing layout, re-entering the dispatcher and nesting dialogs.
- The process eventually terminated with **-1073741571 (0xC00000FD, stack overflow)**; the log grew to 24.9 MB and no clean exit line was written (see LOG11).

## Suspected cause

- `ProgressBar.Value` binds TwoWay by default; `DownloadItemViewModel.ProgressPercent` is a computed read-only property.
- The unhandled-exception handler reported errors synchronously during layout, allowing unbounded re-entrancy.

## Proposed fix (approved)

- Make the progress binding one-way.
- Harden the unhandled UI exception handler so reporting cannot re-enter layout or flood logs.

## Resolution (verified)

- `SidePanelView.xaml`: `Value="{Binding ProgressPercent, Mode=OneWay}"`.
- `App.OnDispatcherUnhandledException`: sets `e.Handled`, logs at most the first 10 and then every 100th exception, schedules at most one dialog on `DispatcherPriority.ApplicationIdle`, and caps dialogs at 3 per session.
- **Verification:** `pb-test.zip` (181 bytes) downloaded to `C:\Users\pc\Downloads\PrismBolt`, DB row completed (`state=1`, 181/181 bytes); the Downloads panel renders the item and Open/Remove without crashing. **Open** launched the archive handler; **Remove** cleared the DB row while keeping the file; **Clear finished** cleared completed rows and showed the empty state; the app stayed responsive and exited cleanly (code 0). Build 0 warnings / 0 errors; 155/155 tests pass.

## Evidence

- `docs/evidence/m2/log14-downloads-panel.png` — completed download rendered in the panel.
- `docs/evidence/m2/log14-downloads-cleared.png` — empty state after Remove/Clear finished.
- Exit-code evidence for the pre-fix stack overflow: `-1073741571` (recorded by the run watcher; log reached 24,931,674 bytes).
- Archived original report: `docs/OLD_LOG14.md`.
