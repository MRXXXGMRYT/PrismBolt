# LOG13 — Second instance exits before its URL is forwarded

Status: **Fixed — verified** (2026-12-16; approved, fixed, and runtime-verified; original report archived as `docs/OLD_LOG13.md`)
Severity: **Major** (M2) — launching PrismBolt with a URL while it was running silently dropped the URL; no compact window and no tab appeared.
Area: App startup / single instance — `src/PrismBolt.App/App.xaml.cs`, `Services/SingleInstanceService.cs`

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150%.
- Same data root (`PRISMBOLT_DATA_DIR`), primary pid 7368; behavior setting **Open external links in compact window** enabled.
- Second launch: `PrismBolt.exe https://example.com/?compact=1`.

## Reproduction

1. Start PrismBolt and leave the primary running.
2. With the same data root, start a second `PrismBolt.exe` with a URL argument.
3. Watch the second process exit and inspect the primary.

## Expected

- The second process forwards the URL over the per-data-root pipe and exits with code 0.
- The primary routes the URL to a compact window (setting enabled) or a tab (setting disabled).

## Actual

- The second process exited 0, but the primary did nothing: no compact window, no new tab, and no forwarding log.
- The URL was lost.

## Suspected cause

- `App.OnStartup` sent arguments with a fire-and-forget call (`_ = SingleInstanceService.SendArgumentsAsync(...)`) and immediately called `Shutdown(0)`. The process tore down the pipe client before the connect/write completed.

## Proposed fix (approved)

- Wait for the send to finish before shutting the secondary instance down.

## Resolution (verified)

- The secondary path now calls `SingleInstanceService.SendArgumentsAsync(paths.DataRoot, e.Args).GetAwaiter().GetResult()` before `Shutdown(0)`, then disposes the single-instance service.
- **Verification:** second process (`pid 1440`) forwarded the argument and exited; the primary opened a compact **Example Domain** window that loaded `https://example.com/?compact=1`, while the main window stayed unchanged; the compact window closed via its Close button; the primary later exited cleanly with `PrismBolt exiting (code 0)`. Build 0 warnings / 0 errors; 155/155 tests pass.

## Evidence

- `docs/evidence/m2/log13-compact-forward.png` — compact window opened by the forwarded URL beside the unchanged main window.
- Archived original report: `docs/OLD_LOG13.md`.
