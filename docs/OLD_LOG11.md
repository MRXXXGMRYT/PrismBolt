# LOG11 — Intermittent silent process exits without managed shutdown logging

Status: **Open** (original report, archived; investigation continues in `docs/LOG11.md`)
Severity: **Major** (M2) — app occasionally disappeared with no error dialog, WER entry, or shutdown log.
Area: Startup/shutdown diagnostics; environment-level termination

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150%.
- Temporary data roots under `%TEMP%\opencode\pb-m2-run*`; WebView2 runtime 159.0.4402.55.

## Observed

- Three M2 runs ended without the `PrismBolt exiting (code …)` or `Process exit signal received` lines; no WER entry, no dump.
- Force-kill baseline: exit code -1 with no exit log. Clean Alt+F4: exit code 0 with `PrismBolt exiting (code 0)`.
- One later crash exited with -1073741571 (0xC00000FD, stack overflow) after a 24.9 MB repeated-exception log and wrote no exit signal (fixed as LOG14).

## Suspected cause

- Fatal native/CLR termination (e.g. the stack-overflow class fixed in LOG14) or an environment-level kill; the remaining silent exits are unexplained.

## Proposed investigation

- Keep ProcessExit logging, exit-code watchers, and .NET crash-dump environment variables enabled.
- If it recurs, capture a WER LocalDumps/procdump dump and inspect the faulting stack.

## Evidence

- `pb-exitdiag.txt`, `pb-exitdiag10.txt`.
