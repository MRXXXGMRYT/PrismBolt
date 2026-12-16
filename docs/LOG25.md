# LOG25 - One 406/407 failure in the initial 4-way parallel test stress run (investigated, not reproduced)

Status: **Investigated - not reproduced; no product code change** (2026-12-17; persistent per-job TRX/log stress harness added and a larger mixed-load pass completed)
Severity: **Unknown / low** (M5) - one of four concurrent Debug test runs reported 1 failed test (406/407) while a Release test run was also executing. The failing test name and output were not captured; 56 subsequent instrumented parallel runs (and 80 earlier logged parallel runs) were all 407/407.
Area: Test suite / concurrency - known prior history: `docs/LOG22.md` (SQLite pool race) and `docs/LOG11.md` (intermittent silent exits).
Found during: M5 automated test pass (parallel stress testing).

## Environment

- Windows 10 22H2 (build 19045), test host; ~4 GB RAM, 2 CPU cores.
- PrismBolt Debug and Release test builds, .NET 10, 407 tests.
- Stress logs: `docs/evidence/m5/stress/` and `docs/evidence/m5/stress-summary.txt` (earlier 80 runs); instrumented stress logs/TRX: `docs/evidence/m5/stress-v2/`.

## Context

- Sequential runs: Debug 407/407 (`docs/evidence/m5/test-debug.log`), Release 407/407 (`docs/evidence/m5/test-release.log`).
- Initial stress attempt: four Debug `dotnet test` processes were launched at the same time that a Release `dotnet test` run was executing. One Debug job reported `Failed: 1, Passed: 406, Total: 407`; the console output of that job was not preserved and the failing test name was not recorded.
- Follow-up stress (`docs/evidence/m5/stress/`): 80 runs, all `Failed: 0, Passed: 407`:
  - 12 runs of 4 concurrent Debug jobs (3 rounds x 4)
  - 24 runs of 4 concurrent Debug jobs (6 rounds x 4)
  - 20 runs of 4 concurrent Debug jobs + 1 concurrent Release job (4 rounds x 5)
  - 24 runs of 8 concurrent Debug jobs (3 rounds x 8)
- No failing log, dump, or test name exists for the initial 406/407 run. It was therefore not known whether this was load-related flakiness in a test, a timing-sensitive test, or an environmental resource issue (the host has 2 cores / ~4 GB RAM and was also running the Release test process).

## Expected

- Every concurrent test run reports 407/407 with no interference between processes.

## Actual

- The first 4-way Debug run under mixed Debug+Release load reported 406/407 once; all 80 earlier logged follow-up runs and all 56 new instrumented runs passed 407/407.

## Investigation (completed 2026-12-17)

- Added a reusable stress harness at `docs/evidence/m5/m5-stress.ps1` that starts each `dotnet test` job with persistent per-job stdout/stderr logs and a per-job TRX file (`--logger trx;LogFileName=<job>.trx --results-directory <trx>`), records each job's process exit code, parses the `Failed/Passed/Skipped/Total` summary line, verifies `exit=0`, `Failed: 0`, `Passed: 407`, `Total: 407` and the TRX file's presence, and prints any failure excerpt (test names/stack traces from the captured output).
- Harness detail: in Windows PowerShell, `Start-Process -PassThru` requires caching `$null = $p.Handle` before the child exits so `ExitCode` stays readable afterwards; without it every job falsely reported `exit=`/failed despite all logs showing 407/407. The fixed harness is archived in the evidence directory.
- Instrumented pass (`docs/evidence/m5/stress-v2/summary.txt`, `logs/`, `trx/`):
  - 8 mixed rounds x (4 concurrent Debug + 1 concurrent Release) = 40 runs
  - 2 heavy rounds x 8 concurrent Debug = 16 runs
  - Total **56 runs, 56 passed, 0 failed**, elapsed 615.6 s; every job reported `exit=0 failed=0 passed=407 total=407 trx=True`; all 56 TRX files were produced and all 56 stderr logs were empty.
  - No test failed and no exception/stack trace was recorded in any run.
- Combined result: **136 logged parallel runs** (80 earlier + 56 instrumented, including mixed Debug+Release and 8-way Debug rounds) all passed 407/407. The single initial 406/407 observation remains unreproduced; no product code defect is indicated by the evidence and no product code was changed.

## Current status

- Keep the persistent per-job TRX/log harness for future stress runs. If a failure recurs, `stress-v2/summary.txt` and the matching `logs/<job>.log` / `trx/<job>.trx` record the failing test name and stack trace. Note `*.trx` is gitignored, so the TRX files are local evidence in `docs/evidence/m5/stress-v2/trx/` (not staged for commit).
- Related open issue `docs/LOG11.md` (intermittent silent process exit without managed shutdown logging) is a separate app-shutdown observation and was not seen during M5.

## Evidence

- `docs/evidence/m5/test-debug.log`, `docs/evidence/m5/test-release.log` - sequential 407/407 runs.
- `docs/evidence/m5/stress/` - earlier 80 parallel run logs, all 407/407.
- `docs/evidence/m5/stress-summary.txt` - counts per earlier stress group and note about the uncaptured 406/407.
- `docs/evidence/m5/stress-v2/summary.txt` - instrumented stress summary: `runs=56 passed=56 failed=0 elapsed_seconds=615.6` with per-job exit/result/TRX lines.
- `docs/evidence/m5/stress-v2/logs/` - per-job stdout/stderr logs for all 56 instrumented runs (all 407/407, stderr empty).
- `docs/evidence/m5/stress-v2/trx/` - 56 per-job TRX result files (local evidence; `*.trx` is gitignored).
- `docs/evidence/m5/m5-stress.ps1` - persistent per-job TRX/log stress harness.
- Related: `docs/LOG22.md` (fixed SQLite pool race), `docs/LOG11.md` (open intermittent silent exit issue).
