# LOG14 — Downloads panel crashes on read-only ProgressPercent; error reporting escalates to stack overflow

Status: **Open** (original report, archived after the fix; see `docs/LOG14.md`)
Severity: **Critical** (M2) — opening Downloads during an active download crashed the app with exit code 0xC00000FD and a 24.9 MB log.
Area: Downloads panel binding; unhandled UI exception reporting — `Views/SidePanelView.xaml`, `App.xaml.cs`

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150%.
- Local TCP server on `127.0.0.1:8765` serving a 181-byte `pb-test.zip`.

## Reproduction

1. Start a download.
2. While it is in progress, open **Panels → Downloads**.
3. Observe the panel and the log.

## Expected

- The panel renders the item and progress without an exception.

## Actual

- `XamlParseException`: *A TwoWay or OneWayToSource binding cannot work on the read-only property 'ProgressPercent' of type 'PrismBolt.App.ViewModels.DownloadItemViewModel'.*
- The exception repeated on layout; the synchronous error `MessageBox` in `DispatcherUnhandledException` re-entered the dispatcher and nested dialogs.
- The process terminated with -1073741571 (0xC00000FD, stack overflow); the log reached 24.9 MB with no clean exit line.

## Suspected cause

- `ProgressBar.Value` defaults to TwoWay and binds a read-only computed property.
- Error reporting runs synchronously during failing layout, permitting unbounded re-entrancy.

## Proposed fix (needs approval)

- Use `Mode=OneWay` for the progress binding.
- Harden the unhandled UI exception handler (throttle logging, defer/cap dialogs, never re-enter layout).

## Evidence

- Error log (24,931,674 bytes) and watcher exit code -1073741571.
