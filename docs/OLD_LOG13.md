# LOG13 — Second instance exits before its URL is forwarded

Status: **Open** (original report, archived after the fix; see `docs/LOG13.md`)
Severity: **Major** (M2) — launching PrismBolt with a URL while it was running silently dropped the URL.
Area: App startup / single instance — `src/PrismBolt.App/App.xaml.cs`, `Services/SingleInstanceService.cs`

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150%.
- Same data root; **Open external links in compact window** enabled.
- Second launch: `PrismBolt.exe https://example.com/?compact=1`.

## Reproduction

1. Start PrismBolt and leave the primary running.
2. Start a second `PrismBolt.exe` with a URL argument against the same data root.
3. Watch the second process exit and inspect the primary.

## Expected

- The second process forwards the URL and exits 0; the primary opens a compact window (or tab) for the URL.

## Actual

- The second process exited 0 but the primary did nothing; no compact window, no tab, and no forwarding log.

## Suspected cause

- `App.OnStartup` used a fire-and-forget `SendArgumentsAsync` and called `Shutdown(0)` immediately, tearing down the pipe client before the write completed.

## Proposed fix (needs approval)

- Wait for the send to complete before shutting the secondary instance down.

## Evidence

- Second process exited 0; primary remained unchanged.
