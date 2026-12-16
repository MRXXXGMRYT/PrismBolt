# LOG22 - Parallel test runs fail with ObjectDisposedException from SQLitePCL.sqlite3

Status: **Fixed - verified** (2026-12-16; fixed and verified with sequential and four-way parallel stress runs; original report archived as `docs/OLD_LOG22.md`)
Severity: **Major** (M3) - the test suite was unreliable under parallel load, and the same pool-clearing pattern existed in the app (profile switch, profile delete, import cleanup, shutdown), where it could dispose a pooled native handle that another thread was using.
Area: SQLite connection pooling - `src/PrismBolt.Data/SqlitePools.cs` (new), `BrowserDatabase.cs`, `VaultDatabase.cs`, `HistoryImporter.cs`, `src/PrismBolt.App/Services/ProfileDataService.cs`, test fixtures
Found during: M3 final test verification (parallel stress runs).

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, .NET 10.
- Sequential test runs passed 326/326, repeatedly (26 consecutive passes before this report).
- Reproduction required four `dotnet test` processes running the same test assembly concurrently.

## Reproduction

1. Build the test project (`dotnet build PrismBolt.sln -c Debug -m:1`).
2. Start four concurrent test runs of the same output:
   `dotnet test tests\PrismBolt.Tests\PrismBolt.Tests.csproj -c Debug --no-build`.
3. Repeat rounds of ten runs per job.

Before the fix, three of the first ten concurrent runs failed; the failing test varied between runs.

## Expected

- Every concurrent run reports 326/326 passed; separate test processes do not interfere because each test uses its own temporary database.
- Clearing an idle connection pool must never invalidate a connection another thread is opening or using.

## Actual

- Roughly 10-30% of runs under four-way load failed one test with:

```
System.ObjectDisposedException : Cannot access a disposed object.
Object name: 'SQLitePCL.sqlite3'.
   at System.Runtime.InteropServices.SafeHandle.DangerousAddRef(Boolean& success)
   at SQLitePCL.SQLite3Provider_e_sqlcipher.SQLitePCL.ISQLite3Provider.sqlite3_prepare_v2(...)
   at SQLitePCL.raw.sqlite3_prepare_v2(...)
   at Microsoft.Data.Sqlite.SqliteCommand.PrepareAndEnumerateStatements()+MoveNext()
   ...
   at PrismBolt.Data.BrowserDatabase.OpenConnection()
   at PrismBolt.Data.BookmarkRepository.AddAsync(...)
```

- Observed failing tests across rounds: `BookmarkRepositoryTests.AddFolderAndBookmarks_BuildsTree`, `BookmarkRepositoryTests.ImportAsync_ImportedTreeAndCounts`, `VaultDatabaseTests.KeyCanBeReopened`, `PasswordRepositoryTests.Update_MissingReturnsFalse`.
- Sequential runs never failed.

## Root cause

- `Microsoft.Data.Sqlite` pools connections process-wide, including the native `SQLitePCL.sqlite3` handle.
- Test fixtures, profile switching/deletion, history-import cleanup, and vault disposal call `SqliteConnection.ClearAllPools()` to release file locks.
- `ClearAllPools()` can dispose an idle pooled native handle while another thread is renting/opening a connection from the same pool. When that connection is used, the first command hits the disposed handle and throws `ObjectDisposedException`.
- The call sites and the opens were not synchronized, so the race window existed in both tests and the app.

## Resolution (verified)

- Added `src/PrismBolt.Data/SqlitePools.cs`, a process-wide gate:
  - `SqlitePools.Open(connectionString, configure)` opens the connection and runs its initial PRAGMAs/key verification while holding the gate.
  - `SqlitePools.ClearAll()` calls `SqliteConnection.ClearAllPools()` under the same gate.
- Routed every pooled open (`BrowserDatabase.OpenConnection`, `VaultDatabase.OpenConnection`) and every pool clear (`ProfileDataService` switch/delete/dispose, `HistoryImporter` cleanup, `VaultDatabase.Dispose`, and all test fixtures) through `SqlitePools`.
- No other behavior changed; pooling stays enabled.
- **Verification:** sequential run 326/326; four-way parallel stress across two rounds passed **80/80 runs** (40/40 in each round, 326/326 per run). Before the fix the same harness failed three of ten runs on its first attempt. Build 0 warnings / 0 errors.

## Evidence

- `docs/evidence/m3/sqlite-pool-race-before.log` - failing run excerpt.
- `docs/evidence/m3/sqlite-pool-race-after.log` - post-fix stress summary.
- Archived original report: `docs/OLD_LOG22.md`.
