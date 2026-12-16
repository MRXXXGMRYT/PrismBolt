# LOG11 — Intermittent silent process exits without managed shutdown logging

Status: **Open — instrumented; not reproduced since** (2026-12-16)
Severity: **Major** (M2) — the app occasionally disappeared with no error dialog, no WER report, and no shutdown log; trust impact is high even though data loss was not proven.
Area: Startup/shutdown diagnostics — `src/PrismBolt.App/App.xaml.cs`; environment-level termination

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150%.
- Temporary data roots under `%TEMP%\opencode\pb-m2-run*`; WebView2 runtime 159.0.4402.55.

## Observed

- During M2 implementation, three runs ended without the `PrismBolt exiting (code …)` line and without the `Process exit signal received` line; Windows Event Log/WER had no entry and no dump was produced.
- Baseline: force-kill records exit code **-1** with no exit log (expected); clean Alt+F4 records `PrismBolt exiting (code 0)` and exit code **0**.
- One later crash produced exit code **-1073741571 (0xC00000FD, stack overflow)**, a 24.9 MB log of repeated layout exceptions, and **no** `OnExit`/ProcessExit signal — proving that a native/CLR stack overflow bypasses managed shutdown logging. That specific cause is fixed by LOG14.

## Investigation

- Added `AppDomain.CurrentDomain.ProcessExit` logging in addition to `OnExit`.
- Every runtime run is launched under a watcher (`Start-Process` + `WaitForExit`) that records `started pid=…` and `exitcode=…` to `pb-exitdiag*.txt`.
- Runs set `DOTNET_DbgEnableMiniDump=1`, `DOTNET_DbgMiniDumpType=4`, `DOTNET_DbgMiniDumpName=…\pbdumps\prismbolt.%p.dmp`; the dump directory has remained empty.
- Second-instance forwarding exits 0 by design and never creates a main window (see LOG13).

## Current status

- No reproduction under the run7–run11 instrumentation; every instrumented run that reached a clean close logged exit code 0.
- Leading hypothesis: fatal native/CLR termination (the stack-overflow class, now fixed) or an environment-level kill; remaining silent exits are still unexplained.
- Keep the watcher/dump instrumentation for future runs. If it recurs, capture a dump with WER LocalDumps or `procdump -e -t` and inspect the faulting stack.

## Evidence

- `docs/evidence/m2/exitdiag-forcekill.txt` (force-kill baseline `exitcode=-1`), `exitdiag-clean-run.txt` (`exitcode=0` with `PrismBolt exiting (code 0)`), `exitdiag-sleep-run.txt` (`exitcode=0`, pid 2804 ended 2026-12-16T10:14).
- `docs/LOG14.md` — reproducible 0xC00000FD stack overflow that explains one class of silent exits.
- Archived original report: `docs/OLD_LOG11.md`.
