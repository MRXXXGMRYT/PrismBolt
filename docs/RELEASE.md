# PrismBolt Release, Installer & Updater Guide

This document covers building release artifacts, the custom per-user installer/uninstaller, the GitHub Releases updater, and the CI packaging workflow.

## Release artifacts

`scripts/build-release.ps1` produces:

| File | Contents |
|---|---|
| `artifacts/PrismBolt-Setup-<version>.exe` | Single-file, compressed WPF installer/uninstaller with the payload zip embedded as a managed resource. |
| `artifacts/PrismBolt-win-x64.zip` | Self-contained `win-x64` payload: `PrismBolt.exe`, `PrismBolt.Mcp.exe`, `PrismBoltUpdater.exe`, `version.txt`, bundled assets, and runtime files. |
| `artifacts/SHA256SUMS.txt` | Lowercase SHA-256 manifest in `sha256sum` format (`<hash>  <file>`), consumed by the updater. |

### Building

```powershell
pwsh -NoProfile -ExecutionPolicy Bypass -File ./scripts/build-release.ps1 -Version 1.0.0
```

Parameters:

| Parameter | Default | Notes |
|---|---|---|
| `-Version` | `1.0.0` | `MAJOR.MINOR.PATCH` or `MAJOR.MINOR.PATCH-prerelease`. A leading `v` is stripped. Invalid values fail immediately. |
| `-Configuration` | `Release` | `Release` or `Debug`. |
| `-Runtime` | `win-x64` | Passed to `dotnet publish -r`. |
| `-OutputDir` | `<repo>/artifacts` | Relative paths resolve against the current directory. |
| `-FrameworkDependent` | off | Publishes framework-dependent instead of self-contained. |
| `-SkipTests` | off | Skips the test run (CI runs tests in the prior job). |

Steps performed by the script:

1. Removes previous `PrismBolt-Setup-*.exe`, `PrismBolt-win-x64.zip`, and `SHA256SUMS.txt` from the output folder, plus any staging folder.
2. Runs `dotnet test tests/PrismBolt.Tests/PrismBolt.Tests.csproj -c <Configuration>` unless `-SkipTests`.
3. Publishes `PrismBolt.App`, `PrismBolt.Mcp`, and `PrismBolt.Updater` with `--self-contained true|false`, `-p:Version=<version>`, `-p:DebugType=none`, `-p:DebugSymbols=false`, then merges the three outputs into one payload tree.
4. Removes payload `*.xml` and `*.pdb`, writes `version.txt` (UTF-8 without BOM, version plus newline).
5. Validates required payload files (`PrismBolt.exe`, `PrismBolt.Mcp.exe`, `PrismBoltUpdater.exe`, `version.txt`, `Assets/AdBlock/easylist.txt`, `Assets/AdBlock/easyprivacy.txt`, `Assets/Readability/Readability.js`) and logs payload file count/size.
6. Zips the payload to `PrismBolt-win-x64.zip` with optimal compression and verifies required entries are present.
7. Publishes the installer as a single-file executable with `PublishSingleFile=true`, `IncludeNativeLibrariesForSelfExtract=true`, `EnableCompressionInSingleFile=true`, and `PayloadZip=<zip>`, verifies the output is exactly `installer.exe`, copies it to `PrismBolt-Setup-<version>.exe`, and checks that `--version` prints the requested version with exit code `0`.
8. Computes both SHA-256 hashes, writes `SHA256SUMS.txt`, prints the artifact summary, and deletes `artifacts/staging`. On failure, staging is kept for inspection and a warning points to it.

`src/PrismBolt.Installer/PrismBolt.Installer.csproj` embeds `$(PayloadZip)` (default `artifacts/PrismBolt-win-x64.zip`) as the `PrismBolt.Payload.zip` resource. A locally built `installer.exe` without an embedded payload still supports `--payload <zip>`; interactive builds show a missing-payload warning if neither is available.

### Verifying artifacts locally

```powershell
Get-Content artifacts\SHA256SUMS.txt
Get-FileHash artifacts\PrismBolt-Setup-1.0.0.exe -Algorithm SHA256
Get-FileHash artifacts\PrismBolt-win-x64.zip -Algorithm SHA256
.\artifacts\PrismBolt-Setup-1.0.0.exe --version
```

The 1.0.0 packaging run used for M4 verification produced (also saved as `docs/evidence/m4/release-1.0.0-SHA256SUMS.txt`):

| Artifact | Size (bytes) | SHA-256 |
|---|---|---|
| `PrismBolt-Setup-1.0.0.exe` | 141,874,344 | `7acf199ee746c8002be80f6f0188aaee5f3df85af54c85cc299c4f64f321bbbd` |
| `PrismBolt-win-x64.zip` | 75,155,988 | `c2a2738d5c95b9e37777e3d7f3ed0982e150c2b224863258483c0e80c6203505` |

Payload: 431 files, 177.1 MB uncompressed. Builds are unsigned unless a signing certificate is configured; downloaded executables will normally trigger SmartScreen warnings.

## Installer / uninstaller (`installer.exe` / `uninstall.exe`)

The installer is a custom WPF application using solid surfaces only (no glass/acrylic/transparency) and bundled Lucide icons/fonts. It installs per user with no elevation:

- Default install folder: `%LocalAppData%\Programs\PrismBolt`.
- Existing installs resolve from `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\PrismBolt\InstallLocation`, then `HKCU\Software\PrismBolt\InstallDir`, else the default. For uninstall, if the registry entry is gone and `PrismBolt.exe` sits next to the running uninstaller, that folder is used.
- The payload is extracted to `%TEMP%\PrismBoltSetup-<guid>`, copied into the install folder, and the staging folder is deleted afterwards.
- The running installer copies itself into the install folder as `uninstall.exe`. Framework-dependent builds also copy the installer's managed assembly, `.deps.json`/`.runtimeconfig.json`, and local DLLs beside `uninstall.exe` (using `AppContext.BaseDirectory`, not `Assembly.Location`, so single-file publish stays clean).
- `install.json` is written with `{ "version", "installedAtUtc", "installDir" }`. `version.txt` comes from the payload; the installed `DisplayVersion` uses `version.txt`, falling back to the exe product version.
- Installation or uninstall is refused if a `PrismBolt.exe` process from the target install folder is running.

### Command line

| Option | Behavior |
|---|---|
| `--silent`, `/silent`, `-s` | Run without a window. |
| `--update` | Mark as an update run (conflicts with `--uninstall`). |
| `--uninstall` | Uninstall instead of install. |
| `--dir <path>`, `--install-dir <path>`, `--dir=<path>`, `--install-dir=<path>` | Target folder. Without it, the registry location/default is used. |
| `--payload <zip>`, `--payload=<zip>` | Extract the given payload zip instead of the embedded resource. |
| `--launch` | Launch PrismBolt after a successful install. |
| `--no-launch` | Do not launch PrismBolt. |
| `--no-desktop-shortcut` | Skip the desktop shortcut. |
| `--no-start-menu-shortcut` | Skip the Start Menu shortcut. |
| `--no-shortcuts` | Skip both shortcuts. |
| `--version` | Write installer version to stdout and exit `0`. |

Launch defaults: interactive installs launch the browser unless unchecked/`--no-launch`; silent installs launch only with `--launch` (the updater passes it). Unknown arguments or malformed values exit `64` (silent) or show an error dialog then exit `64` (interactive). Silent install/uninstall failures exit `1`; success exits `0`.

Interactive mode opens a 620x580 solid WPF window (`WindowStyle=None` with `WindowChrome`) with Configure, Progress, and Result states. It supports install, update (folder fixed to the existing install location), and uninstall modes, a folder picker (`OpenFolderDialog`), shortcut checkboxes, payload-missing warning, progress bar, and result panel. There is no cancel during a busy install.

### Registry footprint (all under `HKEY_CURRENT_USER`)

- `Software\PrismBolt`: `InstallDir`, `Version`; `Capabilities` (`ApplicationName`, `ApplicationDescription`, `ApplicationIcon`) with `URLAssociations` (`http`, `https` → `PrismBoltHTML`; `prismbolt` → `PrismBolt.URL`) and `FileAssociations` (`.htm`, `.html` → `PrismBoltHTML`).
- `Software\RegisteredApplications`: `PrismBolt` → `Software\PrismBolt\Capabilities`.
- `Software\Clients\StartMenuInternet\PrismBolt`: default value `PrismBolt`, `shell\open\command` → `"<installDir>\PrismBolt.exe"`, plus `Capabilities` URL/file associations.
- `Software\Classes\PrismBoltHTML` ("PrismBolt HTML Document") and `Software\Classes\PrismBolt.URL` / `Software\Classes\prismbolt` (`URL Protocol` with `"<exe>" "%1"` open commands).
- `Software\Classes\Applications\PrismBolt.exe`: `FriendlyAppName`, `shell\open\command` → `"<exe>" "%1"`, `SupportedTypes` `.htm`/`.html`.
- `Software\Microsoft\Windows\CurrentVersion\Uninstall\PrismBolt`: `DisplayName`, `DisplayVersion`, `Publisher`, `DisplayIcon`, `InstallLocation`, `UninstallString` (`"uninstall.exe" --uninstall`), `QuietUninstallString` (`"uninstall.exe" --uninstall --silent`), `NoModify=1`, `NoRepair=1`, `EstimatedSize`.

Default-browser behaviour is candidate-only: the installer registers PrismBolt with Windows' browser-capability surfaces but never writes `UserChoice` or changes the user's default browser, and it never nags or prompts. File and protocol associations are likewise registered as capabilities/ProgIds; the user remains in control through Windows Settings. The M4 E2E test confirmed `http`/`https` `UserChoice` stayed `ChromeHTML`.

### Shortcuts

Desktop (`%USERPROFILE%\Desktop`) and Start Menu (`%APPDATA%\Microsoft\Windows\Start Menu\Programs`) shortcuts named `PrismBolt.lnk` are created through `WScript.Shell`. The shortcut name is `PrismBolt`, but its target is the installed `PrismBoltUpdater.exe`, with the install folder as working directory, so opening PrismBolt checks for updates/launches the browser through the updater. `PrismBolt.exe` is the browser itself and is launched by the updater. The installer creates the shortcuts during install/update; silent mode can skip them with the flags above, and uninstall removes them unless the corresponding skip flag is passed.

### Updating over a running updater (locked files)

During an install/update, files in the target folder are deleted normally. If a file is locked (for example `PrismBoltUpdater.exe` or its DLLs while the installed updater is running its own update), it is renamed to `<installDir>\.prismbolt-old-<guid>` and the new payload is copied into the original name. After the payload copy reaches 100%, a hidden `cmd.exe` cleanup script in `%TEMP%` (working directory set to `%TEMP%`, so it does not hold the downloaded installer folder) retries deleting renamed files every second for up to 30 seconds, then deletes itself. If a locked file cannot even be renamed, the install fails with a message asking the user to close PrismBolt and any open uninstall/update window.

### Uninstall

Interactive uninstall (or `uninstall.exe --uninstall --silent`) removes shortcuts, the HKCU registry entries listed above (including the `RegisteredApplications` value), and the install folder. When the running uninstaller is inside the folder being deleted, it renames itself into `%TEMP%\PrismBolt-uninstall-<guid>.exe`, deletes the install folder, and schedules deletion of the temporary copy. If renaming is not possible it deletes everything else and schedules folder removal after exit.

User data (`%LocalAppData%\PrismBolt` or `PRISMBOLT_DATA_DIR` — profiles, history, settings, vault, sync state) is preserved. The single-file installer exits through `Environment.Exit` after flushing console streams instead of WPF `Application.Shutdown`, avoiding a lazy telemetry assembly load after a single-file uninstaller has moved/deleted its own bundle footprint.

## Updater (`PrismBoltUpdater.exe`)

The updater is installed beside the app and reads GitHub Releases metadata over HTTPS (or any compatible JSON feed).

### Configuration

Feed URL resolution (highest priority first):

1. `--feed <url>` / `--feed=<url>`
2. `PRISMBOLT_UPDATE_FEED`
3. `updater.json` (`feedUrl`) in the data folder (`%LocalAppData%\PrismBolt` or `PRISMBOLT_DATA_DIR`)
4. Default placeholder: `https://api.github.com/repos/MRXXXGMRYT/PrismBolt/releases/latest`

Token resolution: explicit library argument (not exposed as a CLI flag) → `updater.json` (`token`) → `PRISMBOLT_UPDATE_TOKEN` → `GITHUB_TOKEN`. A token is sent as `Authorization: Bearer <token>` for both metadata and downloads. The repository is private during M4, so the default feed requires a token or a public release; HTTP 401/403/404 produces a hint explaining this.

`updater.json` example:

```json
{
  "feedUrl": "https://api.github.com/repos/MRXXXGMRYT/PrismBolt/releases/latest",
  "token": "github_pat_..."
}
```

`updater.json` is optional; comments and trailing commas are accepted when reading. A token placed there is stored in plaintext in the per-user data folder; environment variables are preferable on shared machines.

The feed must return a GitHub Release-shaped JSON object (`tag_name`, `name`, `assets[]` with `name`/`browser_download_url`/`size`, etc.). The latest version is parsed from `tag_name` or `name` (tolerant of a leading `v`, build metadata, up to four numeric parts, and optional prerelease tags; also falls back to whitespace-separated tokens such as `PrismBolt 2.3.4`). An update is available when the latest SemVer is greater than the installed version (a stable release outranks same-number prerelease).

### Install folder and installed version

Install folder resolution: `--app-dir <path>` → the updater's own folder if it contains `PrismBolt.exe` → HKCU `Software\PrismBolt\InstallDir` → HKCU Uninstall `InstallLocation` → `%LocalAppData%\Programs\PrismBolt`.

Installed version resolution: `install.json` `version` → `version.txt` → `PrismBolt.exe` product/file version. The folder must contain `PrismBolt.exe` and the version must parse as SemVer.

### Release assets and checksum verification

- Installer asset selection considers `.exe` assets with a non-empty `browser_download_url`, skips names containing `updater` or `mcp` when other candidates exist, then prefers names containing `setup`, then `installer`, then any remaining `.exe`.
- A checksum asset is any asset whose name contains `sha256` (case-insensitive) or equals `SHA256SUMS.txt` / `checksums.txt`.
- When a checksum asset exists, the updater downloads and parses it as `<64-hex-sha256>  <filename>` lines (optional leading `*`, paths reduced to the basename, `#` comments ignored, filenames matched case-insensitively). The installer's filename must be listed and its computed SHA-256 must match exactly or the update stops and the download is deleted. If the release has no checksum asset, no extra hash check is performed beyond HTTPS.
- Downloads go to `%TEMP%\PrismBoltUpdate\<version>\<asset-file-name>` and are deleted (with retry for transient file locks) after a successful install or on failure/cancel.

### Command line and exit codes

Usage: `PrismBoltUpdater.exe [--check] [--silent] [--feed <url>] [--app-dir <folder>] [--installer <path>]`. All options also accept `--name=value`; `/silent` and `-s` are accepted aliases for `--silent`.

| Invocation | Behavior | Exit codes |
|---|---|---|
| `--check` | Fetches the feed and compares versions. Prints `PrismBolt is up to date (<version>).` (exit `0`) or `Update available: <current> -> <latest>` plus `Installer: <asset>` when an installer asset exists (exit `10`). Errors go to stderr. | `0`, `10`, `1` error, `64` parse error |
| `--silent` | Checks the feed. If current, launches the app and exits `0`. If an update is available, uses `--installer <path>` if given (must exist), otherwise downloads and verifies the selected asset; closes running `PrismBolt.exe` processes from the target folder (graceful close, then kill after ~6 s); runs the installer with `--silent --update --dir <appDir> --launch`; cleans up the downloaded installer. Errors go to stderr. | `0`, `1` error, `64` parse error |
| interactive (no flags) | Opens the solid WPF updater window, auto-checks on load, and shows Checking / Available / Current / Progress / Result states. Available shows release notes (trimmed to 1400 characters) plus asset name/size and an Install update action with a progress bar. When current, it launches PrismBolt automatically after 1.8 seconds and exits `0`. Failures set exit code `1`. In-flight downloads/checks are cancelled when the window closes; no cancel is offered while the installer itself is running. | `0`, `1`, `64` |

With `--silent`/`--check`, stdout/stderr writes are best-effort (a WinExe launched without a console still communicates through its exit code). Interactive parse errors show a MessageBox; silent/check parse errors write to stderr and exit `64`.

## CI packaging (`.github/workflows/build.yml`)

Triggers: pushes to `main`, pull requests to `main`, tags matching `v*`, and manual `workflow_dispatch` with an optional `version` input. Top-level permissions are `contents: read`.

- **`build-and-test`** (all triggers): Windows runner, .NET 10 and 11 SDK setup, restore, `dotnet build PrismBolt.sln --no-restore -c Release -m:1`, Release tests with a TRX logger, and upload of `test-results` artifact.
- **`package-release`** (`workflow_dispatch` or tag pushes; needs `build-and-test`; `contents: write`): resolves the version from the dispatch input, the `v*` tag (leading `v` stripped), or `Directory.Build.props`, validates semver, runs `scripts/build-release.ps1 -Version <version> -SkipTests`, writes `SHA256SUMS.txt` into the step summary, and uploads `PrismBolt-Setup-<version>.exe`, `PrismBolt-win-x64.zip`, and `SHA256SUMS.txt` as artifact `prismbolt-release-<version>`.
- On tag pushes only, the job publishes a GitHub Release with `gh` using `GITHUB_TOKEN`: if the release exists it uploads assets with `--clobber`; otherwise it creates the release with `--generate-notes`, adds `--prerelease` when the version contains `-`, and attaches the three artifacts.

The workflow has been written and reviewed locally but has not yet run on GitHub Actions; verify the first tag/dispatch run and the repository's Actions permissions.

## Release checklist

1. Confirm `Directory.Build.props` version or choose `-Version` / dispatch input.
2. Ensure tests pass (`dotnet test tests/PrismBolt.Tests/PrismBolt.Tests.csproj -c Debug` or Release).
3. Run `scripts/build-release.ps1 -Version <version>` locally if you want local artifacts/evidence.
4. Tag `v<version>` and push (or run the workflow manually); download/verify the artifacts from the workflow run or GitHub Release using `SHA256SUMS.txt`.
5. Decide on code signing before public distribution; unsigned installers/updaters trigger SmartScreen. Confirm the `Minecraft.ttf` redistribution license and the private-repository/update-feed token story before a public release.
