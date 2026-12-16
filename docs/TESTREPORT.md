# PrismBolt v1.0.0 - Milestone 5 Test Report

Date: 2026-12-17
Scope: Full test pass, bug logs, approved fixes, release-candidate rebuild, and final verification (Milestone 5 of `docs/PLAN.md`).
Result: **Green.** Automated suite passes 407/407 in Debug and Release; the interactive WebView2/UIA smoke pass completed **70/70 checks** after the approved fixes; the instrumented parallel stress pass completed **56/56 runs at 407/407** (136 logged parallel runs total, all 407/407); the release artifacts were rebuilt and verified; and the installer/updater/MCP E2E passed **106/106** against the rebuilt artifacts. LOG23 and LOG24 are fixed and runtime-verified; LOG25 was investigated with persistent per-job TRX/log capture and not reproduced (no product code change). Remaining non-blocking known limits and the human-only checklist items are listed at the end.

## Changes made after approval (2026-12-17)

Only the approved follow-ups were applied; M4/M5 working-tree changes from before this pass remain uncommitted.

- `src/PrismBolt.App/Services/SyncService.cs` (LOG23): decrypt-failure path in `SyncNowAsync` clears `_passphrase` (service locks) and notifies status before recording the failure; `Lock()` also clears `LastSucceeded` and `LastMessage`.
- `src/PrismBolt.App/ViewModels/SettingsViewModel.cs` (LOG23/LOG24): `SyncNowAsync` always unlocks with a newly typed non-empty passphrase; `SyncMessage` is only set for failures not already carried by `SyncService.LastMessage`/the status line.
- Docs/evidence updated (`docs/LOG23.md`, `docs/LOG24.md`, `docs/LOG25.md`, this report, `docs/evidence/m5/`); originals of LOG23/LOG24 archived as `docs/OLD_LOG23.md` / `docs/OLD_LOG24.md`.

## Environment

| Item | Value |
|---|---|
| Test host OS | Windows 10 22H2, build 19045 (test host only; PrismBolt target remains Windows 11) |
| Hardware | ~4 GB RAM, 2 CPU cores, ~10 GB free disk |
| Display | 1920x1080 @ 150% scaling (effective work area 1280x720) |
| Runtime | .NET 10; .NET SDK 11.0.100; WebView2 Runtime 159.0.4402.55 |
| Builds tested | Debug and Release, `net10.0` libraries / `net10.0-windows10.0.19041.0` WPF apps |
| Isolated test roots | `%TEMP%\opencode\m5-smoke\data-a`, `data-b`, `sync-folder` via `PRISMBOLT_DATA_DIR` |
| Evidence directory | `docs/evidence/m5/` (evidence logs are local working-tree files; repo `.gitignore` excludes `*.log`, `logs/`, `*.trx`) |
| Repository baseline | HEAD `267ba62` plus uncommitted M4/M5 working-tree changes; no commits made |

## Automated test pass (post-fix)

| Check | Command | Result | Evidence |
|---|---|---|---|
| Debug build | `dotnet build PrismBolt.sln -c Debug -m:1 --nologo` | **Succeeded, 0 warnings, 0 errors** | `build-debug.log` |
| Debug tests | `dotnet test tests\PrismBolt.Tests\PrismBolt.Tests.csproj -c Debug --no-build --nologo -v:minimal` | **407 passed, 0 failed, 0 skipped** | `test-debug.log` |
| Release build | `dotnet build PrismBolt.sln -c Release -m:1 --nologo` | **Succeeded, 0 warnings, 0 errors** | `build-release.log` |
| Release tests | `dotnet test tests\PrismBolt.Tests\PrismBolt.Tests.csproj -c Release --no-build --nologo -v:minimal` | **407 passed, 0 failed, 0 skipped** | `test-release.log` |
| Release packaging (includes Release tests) | `scripts\build-release.ps1 -Version 1.0.0` | **Exit 0; tests 407/407; setup + zip + SHA256SUMS produced** | `release-build.log` |
| Instrumented parallel stress | `docs/evidence/m5/m5-stress.ps1` (per-job log + TRX) | **56/56 runs passed 407/407**, every job `exit=0`, `trx=True`, stderr empty; elapsed 615.6 s | `stress-v2/summary.txt`, `stress-v2/logs/`, `stress-v2/trx/` |
| Earlier parallel stress | 4-way Debug, mixed Debug+Release, 8-way Debug | **80/80 runs passed 407/407** | `stress/`, `stress-summary.txt` |

Instrumented stress breakdown: 8 mixed rounds x (4 concurrent Debug + 1 concurrent Release) = 40 runs, plus 2 heavy rounds x 8 concurrent Debug = 16 runs; total 56 runs (LOG25). Combined with the earlier 80 logged runs, 136 logged parallel runs all passed 407/407.

## Interactive smoke pass (post-fix, 70/70)

Two isolated application instances (App A and App B) were driven end-to-end through UI Automation on the Debug build. Full log: `smoke.log` (**70 checks, 70 passed, 0 failed**). Script archived as `m5-smoke.ps1`. The pre-fix 65-check run and its screenshots are preserved under `before-fix/`.

### Shell and tabs
- Starts with zero tabs (M1 rule, `smoke-01-startup.png`).
- `Ctrl+T` opens one tab titled `New tab` (`smoke-02-newtab.png`); navigating to a local file page updates the tab title, and the address box shows `file:///.../site/index.html` (`smoke-03-navigated.png`).
- `Ctrl+D` bookmarks the page.
- `Ctrl+W` on the last tab leaves zero tabs and the window stays open on the home surface (`smoke-04-zero-tabs.png`).
- `Ctrl+Shift+T` reopens the closed tab with the page restored (`smoke-05-reopened.png`). (The smoke harness `Focus-MainWindow` was made robust with foreground verification/retry so `Ctrl+Shift+T` reliably reaches the active window; this is a test-harness fix, not a product change.)

### Settings window
- 9 tabs present in order: Appearance, Layout, Home, Search, Privacy, Behavior, Sync, MCP, About; each is selectable and keeps a stable Y position (`smoke-06-settings-appearance.png`).
- Sync tab shows folder-sync-off status and the Google Drive "not wired" notice (`smoke-07-settings-sync-off.png`).
- MCP tab shows the default read-only listening status and client configuration JSON pointing at `PrismBolt.Mcp.exe` with the isolated `--data-dir` (`smoke-08-settings-mcp-default.png`).
- About tab shows the active data folder (`smoke-09-settings-about.png`).

### Folder sync UI (two-app flow, LOG23/LOG24 regression checks)
- App A: set sync folder via the Sync tab textbox, unlock with the passphrase (passphrase box clears, Unlock becomes disabled, Lock enabled, `smoke-10-sync-unlocked.png`), click Sync now -> `Sync complete: 1 bookmark(s).` and `prismbolt-sync.bundle` created (`smoke-11-sync-complete.png`).
- Bundle is an AES-256-GCM JSON envelope (`version, kdf, iterations, cipher, salt, nonce, ciphertext, tag, deviceId, deviceName, writtenAtUtc`); contains no plaintext bookmark titles or page markers.
- App A: second page bookmarked and second sync writes `prismbolt-sync.bundle.bak`, also free of plaintext titles.
- App B (fresh data root): wrong passphrase is rejected with `The sync passphrase is incorrect, or the sync bundle was modified.` and nothing is merged (confirmed via MCP `browser_get_bookmarks`).
  - LOG24 fixed: the wrong-passphrase error is shown **exactly once** (single gray status line, no duplicate red line); Unlock is enabled and Lock is disabled (`smoke-13-sync-b-wrong-passphrase.png`).
  - LOG23 fixed: reopening Settings remains locked (Unlock enabled, Lock disabled); typing the correct passphrase and clicking **Sync now** recovers directly **without pressing Lock**, the error is cleared, and `Sync complete: 2 bookmark(s).` appears once (`smoke-14-sync-b-recovered.png`); MCP `browser_get_bookmarks` in App B shows both bookmarks (`mcp-b-after-merge.jsonl`).

### MCP bridge (Settings + stdio)
- Bridge is enabled by default at startup: `mcp.json` is written and the app log records the listener with write tools disabled.
- Read-only stdio session exits 0, negotiates protocol `2025-06-18`, exposes 8 read tools and hides write tools, and lists the synced bookmark (`mcp-readonly-session.jsonl`).
- Enabling "Allow MCP write tools" and saving Settings exposes 13 tools including `browser_add_bookmark`, which succeeds (`smoke-12-settings-mcp-write-on.png`, `mcp-write-session.jsonl`).
- Disabling "Enable MCP bridge" and saving removes `mcp.json` and logs `MCP bridge stopped`.

### Clean exits and logs
- App A and App B both exit cleanly via window close (not forced), exit code 0, logs contain `PrismBolt exiting (code 0)`, and neither log contains `[ERROR]` lines.
- (`Process exit signal received` is not expected on clean exit because `OnExit` unsubscribes the `ProcessExit` handler before shutdown; its absence is not logged as a failure.)

## Issues found and disposition

| Log | Issue | Severity | Status |
|---|---|---|---|
| `docs/LOG23.md` | Wrong sync passphrase remained cached as "unlocked"; correct passphrase was ignored by Unlock/Sync now until Lock | Moderate | **Fixed - verified** (2026-12-17; archived as `OLD_LOG23.md`) |
| `docs/LOG24.md` | Sync error message displayed twice (gray status line + red error line) | Minor | **Fixed - verified** (2026-12-17; archived as `OLD_LOG24.md`) |
| `docs/LOG25.md` | One 406/407 result in the initial 4-way Debug stress run concurrent with a Release test; failing test name not captured | Unknown/low | **Investigated - not reproduced; no product code change** (56/56 instrumented runs passed 407/407 with per-job TRX/log capture) |
| `docs/LOG11.md` | Intermittent silent process exits without managed shutdown logging (from M2/M3); not reproduced during M5 (all smoke exits logged `PrismBolt exiting (code 0)`; no dumps produced) | Major (legacy) | Open - instrumented, not reproduced since |

### Fix summaries

- **LOG23:** `SyncService.SyncNowAsync` now discards the cached passphrase and updates status when bundle decryption fails, and `Lock()` clears `LastSucceeded`/`LastMessage`; `SettingsViewModel.SyncNowAsync` always unlocks with a newly typed passphrase. Verified by the post-fix smoke checks listed above, Debug/Release 407/407 tests, and 0-warning Debug/Release builds.
- **LOG24:** `SettingsViewModel.SyncNowAsync` only sets `SyncMessage` when `outcome.Message` differs from `_sync.LastMessage`, so status-line failures are shown once while validation errors still use the red inline message. Verified by `wrong passphrase error shown exactly once`, `success status shown exactly once`, `error cleared after successful recovery`, and the updated screenshots.
- **LOG25:** added `m5-stress.ps1` with persistent per-job output logs and per-job TRX; ran 56 instrumented runs (8 mixed Debug+Release rounds of 5 + 2 heavy Debug rounds of 8) — all 56 passed 407/407, exit 0, TRX present, stderr empty; no failure reproduced and no product defect indicated.

Known product limits carried forward (not regressions): Google Drive API provider is a labeled stub and folder sync is the v1.0.0 sync path; builds are unsigned; Windows 10 test host vs Windows 11 target; CI packaging workflow has not run on GitHub Actions yet.

## Rebuilt release artifacts (2026-12-17)

Built with `scripts\build-release.ps1 -Version 1.0.0` (`release-build.log`); SHA-256 values match `artifacts\SHA256SUMS.txt` (copied to `release-1.0.0-SHA256SUMS.txt`):

| Artifact | Size (bytes) | Modified | SHA-256 |
|---|---|---|---|
| `artifacts\PrismBolt-Setup-1.0.0.exe` | 141,874,856 (135.3 MB) | 2026-12-17 02:44:33 | `645d49b4ac3d8ad01237f995a6e854d8a75349d70e640105b518ef720501317b` |
| `artifacts\PrismBolt-win-x64.zip` | 75,156,019 (71.7 MB) | 2026-12-17 02:43:49 | `b4e81b7e355ab01d1bc417e91946b30a91238a151d5a6311efd1bcdd4810f4f9` |
| `artifacts\SHA256SUMS.txt` | 180 | 2026-12-17 02:44:44 | (lists the two hashes above) |

### Installer / updater / MCP E2E against rebuilt artifacts

`docs/evidence/m5/installer-e2e.log`: **106/106 checks passed, 0 failed** (exit 0). Covers silent install of the rebuilt setup, registry/uninstall entries, shortcuts, `http`/`https` `UserChoice` untouched, launched installed app with isolated data root, MCP read-only and write-enabled sessions, updater `--check` and real silent self-update, uninstall cleanup, data preservation, temporary uninstaller self-delete, and no leftover processes.

- Note: the first rerun of the existing M4 temp E2E harness reported 104/106 because two harness assertions still expected shortcuts to target `PrismBolt.exe`. Since the 2026-12-17 installer change documented in `docs/RELEASE.md`, shortcuts intentionally target `PrismBoltUpdater.exe` (which checks for updates and launches `PrismBolt.exe`). The harness assertions were updated to expect the installed updater and the rerun passed 106/106.

## Manual checklist for the user

These items require human interaction or hardware not available to the automated pass (the test host reports Windows Hello unavailable and runs Windows 10, not Windows 11):

- [ ] **Windows Hello vault unlock** - on a Windows Hello-capable Windows 11 machine, enable `RequireHelloOnUnlock`, lock the vault, unlock it and confirm the Hello prompt appears and gates access; test cancel/failure behavior.
- [ ] **Windows Hello before fill** - enable `RequireHelloBeforeFill`, right-click a saved login on a login page, choose Fill, confirm the Hello prompt appears before values are injected, and cancel to confirm nothing is injected. Confirm DPAPI fallback messaging when Hello is unavailable.
- [ ] **No passkey UI** - confirm no passkey prompts or passkey settings appear anywhere in the browser or vault UI.
- [ ] **Visual check on Windows 11** - verify all windows (main browser, Settings, dialogs, installer, updater) use solid theme surfaces with no Mica/Acrylic/transparency, in dark, light, and system themes, including the window borders and title bars.
- [ ] **OS file pickers** - manually exercise the native dialogs: Browse for sync folder, install custom font, add extension folder, import userscript, Google Password CSV import, Quick Import. (The UIA smoke typed the sync folder path directly.)
- [ ] **Interactive installer window** - run `artifacts\PrismBolt-Setup-1.0.0.exe` interactively (not `--silent`): verify folder picker, shortcut checkboxes, progress, result panel, and launch behavior; uninstall via Settings > Apps.
- [ ] **Interactive updater window** - run `PrismBoltUpdater.exe` interactively against a test feed: verify version-check state, download progress bar, install/relaunch, and the "up to date" launch path.
- [ ] **Signing decision** - decide whether to supply a code-signing certificate; unsigned setup/updater executables trigger SmartScreen warnings.
- [ ] **Minecraft.ttf license** - confirm redistribution licensing for the user-supplied `Minecraft.ttf` before any public release.
- [ ] **GitHub Actions packaging (optional)** - push a tag or run the packaging workflow manually to validate the CI package job and release upload.

## Release candidate status

- Rebuilt on 2026-12-17 from the post-fix working tree; `artifacts\PrismBolt-Setup-1.0.0.exe`, `artifacts\PrismBolt-win-x64.zip`, and `artifacts\SHA256SUMS.txt` are current and E2E-verified (106/106).
- Post-fix verification complete: Debug/Release builds 0 warnings/0 errors, 407/407 tests in both configurations, smoke 70/70, instrumented stress 56/56 (+80/80 earlier), installer/updater/MCP E2E 106/106.
- Remaining before public release: the user's manual checklist above (Windows Hello, Windows 11 visuals, OS pickers, interactive installer/updater, signing decision, Minecraft.ttf license) and a user decision on committing/tagging/publishing (all M4/M5 changes remain uncommitted; no commits or tags were created).

## Evidence index (`docs/evidence/m5/`)

| File | Description |
|---|---|
| `build-debug.log` | Debug solution build output (0 warnings, 0 errors). |
| `test-debug.log` | Debug test run (407 passed, 0 failed, 0 skipped). |
| `build-release.log` | Release solution build output (0 warnings, 0 errors). |
| `test-release.log` | Release test run (407 passed, 0 failed, 0 skipped). |
| `release-build.log` | `scripts\build-release.ps1 -Version 1.0.0` output: tests 407/407, payload validation, zip/setup creation, SHA-256 list. |
| `release-1.0.0-SHA256SUMS.txt` | Copy of `artifacts\SHA256SUMS.txt` for the rebuilt 1.0.0 artifacts. |
| `installer-e2e.log` | Installer/updater/MCP E2E against rebuilt artifacts (106/106 checks passed). |
| `installer-e2e.ps1` | Archived installer/updater/MCP E2E harness used for the post-rebuild run (shortcut target checks updated to the installed updater). |
| `stress/` | Earlier 80 parallel test run logs, all 407/407. |
| `stress-summary.txt` | Group counts for the earlier parallel stress runs and note on the earlier uncaptured 406/407. |
| `stress-v2/summary.txt` | Instrumented stress summary: 56 runs, 56 passed, 0 failed, elapsed 615.6 s, per-job exit/result/TRX lines. |
| `stress-v2/logs/` | Per-job stdout/stderr logs for the 56 instrumented runs. |
| `stress-v2/trx/` | Per-job TRX files for the 56 instrumented runs (local evidence; `*.trx` is gitignored). |
| `m5-stress.ps1` | Persistent per-job TRX/log parallel stress harness. |
| `before-fix/` | Pre-fix reproduction: `smoke.log` (65/65), `smoke-13-sync-b-wrong-passphrase.png`, `smoke-14-sync-b-stuck-state.png`, `smoke-15-sync-b-complete.png`. |
| `smoke.log` | Post-fix M5 interactive smoke log (70 checks, 70 passed) including LOG23/LOG24 regression checks. |
| `m5-smoke.ps1` | Archived UIA/WebView2/MCP smoke script used for the post-fix run. |
| `smoke-01-startup.png` ... `smoke-05-reopened.png` | Shell/tab screenshots (zero tabs, new tab, navigated local page, zero tabs after close, reopened tab). |
| `smoke-06-settings-appearance.png` ... `smoke-09-settings-about.png` | Settings window: all tabs, Sync off tab, MCP default read-only tab, About data folder. |
| `smoke-10-sync-unlocked.png`, `smoke-11-sync-complete.png` | App A sync unlocked and first sync complete. |
| `smoke-12-settings-mcp-write-on.png` | MCP write-tools toggle enabled before Save. |
| `smoke-13-sync-b-wrong-passphrase.png` | Post-fix App B wrong-passphrase rejection: single gray error, Unlock enabled, Lock disabled. |
| `smoke-14-sync-b-recovered.png` | Post-fix App B direct recovery without Lock: `Sync complete: 2 bookmark(s).` shown once. |
| `mcp-readonly-session.jsonl` | Raw MCP stdio read-only session (8 tools, synced bookmark listed). |
| `mcp-write-session.jsonl` | Raw MCP stdio write-enabled session (13 tools, `browser_add_bookmark` succeeded). |
| `mcp-b-after-merge.jsonl` | Raw MCP `browser_get_bookmarks` from App B after merge, showing both bookmarks. |
