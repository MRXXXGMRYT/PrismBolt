# Milestone 4 - Verification Report

Date: 2026-12-16
Scope: Passphrase-encrypted folder sync, isolated MCP server, custom per-user installer/uninstaller, GitHub Releases updater, release packaging, CI workflow, and documentation.
Result: **M4 implemented and verified at the engine, CLI, and installed-app levels.** Mandatory silent installer/updater/MCP E2E passed **106/106 checks**; Release tests passed **407/407**; local release artifacts were built and their SHA-256 hashes verified. Known limits and deferred items are listed below.

## Environment and baseline

| Item | Value |
|---|---|
| Test host OS | Windows 10 22H2, build 19045 (test host only; PrismBolt targets Windows 11) |
| Runtime | .NET 10, WebView2 Runtime 159.0.4402.55 |
| Build | Debug, `net10.0-windows10.0.19041.0` (WPF apps) / `net10.0` (libraries, MCP, tests) |
| Isolated data root | `%TEMP%\opencode\m4-installer-e2e\data` via `PRISMBOLT_DATA_DIR` |
| Debug build | `dotnet build PrismBolt.sln -c Debug -m:1` -> **0 warnings, 0 errors** |
| Tests | `dotnet test tests/PrismBolt.Tests/PrismBolt.Tests.csproj -c Debug` -> **407 passed, 0 failed, 0 skipped** |
| Release packaging run | `scripts/build-release.ps1 -Version 1.0.0` (tests enabled) -> **407 passed, 0 failed, 0 skipped**, payload **431 files / 177.1 MB**; 0 build warnings/errors |

Release artifacts from the packaging run (hashes match `artifacts/SHA256SUMS.txt`):

| Artifact | Size (bytes) | SHA-256 |
|---|---|---|
| `PrismBolt-Setup-1.0.0.exe` | 141,874,344 | `7acf199ee746c8002be80f6f0188aaee5f3df85af54c85cc299c4f64f321bbbd` |
| `PrismBolt-win-x64.zip` | 75,155,988 | `c2a2738d5c95b9e37777e3d7f3ed0982e150c2b224863258483c0e80c6203505` |
| `SHA256SUMS.txt` | 180 | contains the two lines above |

Evidence files are stored under `docs/evidence/m4/`.

## M4 deliverables

| Deliverable | Status | Verification |
|---|---|---|
| Passphrase-encrypted folder sync | Implemented | Core/unit tests cover PBKDF2-SHA256 + AES-256-GCM envelope encryption, wrong-passphrase rejection, merge/tombstone rules, folder bundle + backup writes, device identity, DB sync IDs/migration 4, tab snapshot rules, settings excluding `Sync`/`Mcp`, and `SyncService` flows. Settings > Sync UI exists (folder picker, passphrase unlock, sync now, auto-sync settings, status) with changes applied on Save. Verified at the core/data test layer; not exercised as a two-device/UI end-to-end run. |
| Google Drive provider stub | Implemented | `GoogleDriveSyncProvider` reports `IsWired = false`; the Sync settings UI states Google Drive API is not wired and directs users to folder sync. |
| Isolated MCP stdio server + bridge | Implemented and E2E verified | Installed app launched with isolated data root; MCP bridge listening logged; `mcp.json` token file created with pipe name and current-user-only ACL; read-only session negotiated `2025-06-18`, exposed 8 read tools with `readOnlyHint`, returned zero startup tabs (M1 rule), returned Default space, read bookmarks, and rejected `browser_add_bookmark` with the write-disabled message. After closing the app, `mcp.json` was removed. Restarting with write tools enabled exposed 13 tools; `browser_add_bookmark` persisted and appeared in `browser_get_bookmarks`; `browser_open_tab` returned the target URL immediately and was listed by `browser_get_tabs`; `browser_close_tab` succeeded and tab count returned to zero. |
| Custom WPF installer/uninstaller | Implemented and E2E verified | `--version` returned `1.0.0`; silent install exited 0 and installed `PrismBolt.exe`, `PrismBolt.Mcp.exe`, `PrismBoltUpdater.exe`, `uninstall.exe`, `version.txt`, `install.json` and payload assets. HKCU Uninstall key fields, Capabilities/RegisteredApplications/StartMenuInternet/ProgIds/Applications registration verified. Desktop and Start Menu shortcuts created and target the installed exe. `http`/`https` `UserChoice` remained `ChromeHTML` (never forced). Installed app launched with isolated data root and showed its window. Silent uninstall removed the install folder, registry entries, and shortcuts, preserved the data folder, left no processes, and the temporary moved uninstaller copy self-deleted. |
| Updater `--check` and silent self-update | Implemented and E2E verified | Installed updater `--check` against a local GitHub-Releases-shaped feed returned exit `10` with `Update available: 1.0.0 -> 1.2.0` and selected installer asset `PrismBolt-Setup-1.0.0.exe`. With the installed app running, `--silent` exited `0`, closed the old app, replaced the payload (install.json timestamp changed; installed version remained `1.0.0` from the payload), removed the downloaded installer folder under `%TEMP%\PrismBoltUpdate\1.2.0`, and launched the updated app with its main window. The updater core test suite covers feed/token resolution, release/version parsing, installer/checksum asset selection, SHA-256 manifest verification, and failure wrapping. |
| Release script and artifacts | Implemented and verified locally | `scripts/build-release.ps1 -Version 1.0.0` built payload zip + embedded single-file setup + `SHA256SUMS.txt`; required payload/zip entries validated; setup `--version` validated; artifact hashes match the manifest. |
| CI packaging | Implemented; not yet run on GitHub Actions | `.github/workflows/build.yml` updated with existing `build-and-test` job plus `package-release` for tags and manual dispatch (artifact upload and tag GitHub Release via `gh`). The workflow has not yet executed on GitHub Actions. |

Full E2E log: `docs/evidence/m4/installer-e2e.log` (**106 checks, 106 passed, 0 failed**). Raw MCP stdio responses: `docs/evidence/m4/mcp-readonly-responses.txt` and `docs/evidence/m4/mcp-write-responses.txt`. Release build/test output: `docs/evidence/m4/build-release.log`. Hash manifest: `docs/evidence/m4/release-1.0.0-SHA256SUMS.txt`.

## MCP smoke-test highlights

- Read-only default session (`tools/list`): `browser_get_tabs`, `browser_get_active_tab`, `browser_get_spaces`, `browser_get_bookmarks`, `browser_get_pins`, `browser_search_history`, `browser_get_downloads`, `browser_get_page_text`.
- Write tools (`browser_open_tab`, `browser_navigate`, `browser_activate_tab`, `browser_close_tab`, `browser_add_bookmark`) were hidden in read-only mode and rejected server- and bridge-side; all 13 tools appeared after enabling writes and restarting.
- `notifications/initialized` produced no response; 6 JSON-RPC responses were returned for the read-only smoke session.
- Pipe name observed: `PrismBolt.Mcp.0573B624BC4B00AB` for the isolated data root (per-root SHA-256 prefix); token file ACL had one rule for the current user SID.
- `browser_open_tab` immediately reported `https://example.com/mcp-opened` before WebView2 finished initializing; `browser_get_tabs` listed the pending tab and `browser_close_tab` closed it.

## Known limits and deferred items

- **Google Drive API is not wired.** `GoogleDriveSyncProvider` is a clearly labeled stub (`IsWired = false`). Folder sync (for example a synced Google Drive/Dropbox/OneDrive desktop folder) is the working v1.0.0 sync path. The folder sync UI was not run through a live two-device/UI E2E scenario in M4; correctness is verified at the core/storage/merge and service test layer.
- **Default update feed requires a token while the repo is private.** `https://api.github.com/repos/MRXXXGMRYT/PrismBolt/releases/latest` is a placeholder until the first public release; configure `updater.json`, `PRISMBOLT_UPDATE_FEED`/`PRISMBOLT_UPDATE_TOKEN`, or `GITHUB_TOKEN` as documented in `docs/RELEASE.md`. The E2E updater run used a local feed server, not the live GitHub API.
- **No Settings "Check for updates" button or background auto-update.** The standalone `PrismBoltUpdater.exe` provides interactive, `--check`, and `--silent` flows; it is not wired into a Settings button or a scheduled task.
- **Interactive installer and updater windows were not screenshot-captured or UI-automated.** Silent/CLI paths, engine logic, and the installed browser window were verified by E2E; the custom solid WPF windows compile and run from the same application packages.
- **Builds are unsigned.** Downloaded setup/updater executables trigger SmartScreen warnings until a code-signing certificate is supplied. The `Minecraft.ttf` redistribution license also still needs confirmation before public release.
- **CI packaging has not run on GitHub Actions yet.** Validate the first tag or manual-dispatch run and repository Actions permissions.
- **Windows 11-only target tested on a Windows 10 host.** The M4 E2E host was Windows 10 22H2 build 19045; the product target remains Windows 11.

## Evidence index

`docs/evidence/m4/`:

| File | Description |
|---|---|
| `installer-e2e.log` | Full installed-app E2E run output: installer version/silent install, registry, shortcuts, default-browser choice untouched, isolated app launch, MCP read-only and write-enabled smoke tests, updater `--check` and real silent self-update, uninstall cleanup and data preservation (106/106 PASS). |
| `mcp-readonly-responses.txt` | Captured JSON-RPC responses from the installed MCP server with default read-only settings. |
| `mcp-write-responses.txt` | Captured JSON-RPC responses with write tools enabled. |
| `build-release.log` | `scripts/build-release.ps1 -Version 1.0.0` output including 407 passed tests, payload validation, and artifact hashes. |
| `release-1.0.0-SHA256SUMS.txt` | Copy of the published SHA-256 manifest for the local 1.0.0 artifacts. |

Next milestone: M5 - full test pass, bug logs, and release candidate per `docs/PLAN.md`.
