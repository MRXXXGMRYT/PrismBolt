# PrismBolt

A fast, lightweight, privacy-first Windows desktop browser built with C#, .NET 10, WPF, and Microsoft Edge WebView2.

**Status:** Milestone 5 (full test pass, bug logs, approved fixes, and release candidate) complete; see [docs/TESTREPORT.md](docs/TESTREPORT.md) for the final test report and remaining manual checklist. See [docs/PLAN.md](docs/PLAN.md) for the full v1.0.0 scope, [docs/M4_VERIFICATION.md](docs/M4_VERIFICATION.md) for the M4 verification report, [docs/MCP.md](docs/MCP.md) for the MCP server guide, and [docs/RELEASE.md](docs/RELEASE.md) for the release/installer/updater guide.

## Requirements

- Windows 11 (Windows 10 is no longer supported)
- .NET SDK 11.0.100+ installed locally (the projects target .NET 10 LTS libraries and runtimes)
- Microsoft Edge WebView2 Evergreen Runtime

## Build and run

```powershell
dotnet restore PrismBolt.sln
dotnet build PrismBolt.sln -c Debug -m:1
dotnet run --project src/PrismBolt.App
```

Run tests:

```powershell
dotnet test tests/PrismBolt.Tests/PrismBolt.Tests.csproj -c Debug
```

## Repository layout

| Path | Purpose |
|---|---|
| `src/PrismBolt.App` | WPF browser shell, themes, WebView2 hosting, services, views |
| `src/PrismBolt.Core` | Models, settings, URL/search parsing, import/filter logic, sync crypto/merge/storage, MCP protocol, updater models/parser |
| `src/PrismBolt.Data` | SQLite (SQLCipher provider), migrations, repositories, encrypted vault |
| `src/PrismBolt.Mcp` | Local stdio MCP server bridging to the browser over a named pipe |
| `src/PrismBolt.Updater` | `PrismBoltUpdater.exe`: version check, progress-bar update, launch |
| `src/PrismBolt.Installer` | Custom WPF `installer.exe`, per-user install/uninstall |
| `scripts` | Release packaging script (`build-release.ps1`) |
| `tests/PrismBolt.Tests` | xUnit unit and integration tests |
| `docs` | Build plan, verification reports, MCP/release guides, evidence, bug logs |

## Milestone 1 highlights

- Starts with no open tab; closing every tab keeps PrismBolt open on the home surface.
- Collapsible sidebar, tabs on the side or top (`Ctrl+Alt+S`), positional tab numbers.
- WebView2 tabs with URL/search address bar, HTTPS-first navigation, back/forward/reload, strict tracking prevention, history recording, reopen-closed-tab stack.
- Home surface with toggleable wallpaper, search, clock, recently visited, and frequently visited.
- Appearance settings: dark/light/system, accent color, bundled fonts, and lightweight solid theme surfaces.

## Milestone 2 highlights

- Profiles with isolated WebView2 data, per-profile history/settings, and safe profile switching.
- Spaces with per-space tabs, pins, and groups; collapsible tab groups that restore the active tab on expand.
- Pin folders with nested links, live feeds, unread badges; bookmarks; history search; downloads panel; find on page.
- Split view with active/split panes, pane-specific retry/home, and swap panes.
- Private tabs with shared-ephemeral or per-tab isolated profiles; no history or password-save leakage.
- Tab sleep, configurable idle auto-close, keep site awake, and the What's Playing panel.
- Compact window for external links, single-instance URL forwarding, mouse back/forward buttons, and the Quick Import wizard for bookmarks/history.
- Responsive toolbar density, accessible dialogs with safe destructive defaults, and the "no tabs on startup" rule preserved.

## Milestone 3 highlights

- Ad blocking from bundled EasyList/EasyPrivacy rules (request + cosmetic filtering), with a live counter, per-site toggle, and manual list updates.
- Hide Anything element picker and per-site hidden selectors, custom CSS, darken mode, and remembered zoom.
- Reading mode, a built-in Markdown viewer for `.md` URLs, and viewport or full-page captures.
- Opt-in Google Translate through the `translate.goog` proxy with per-site language rules.
- `:` address commands, keyword shortcuts, and Google/Bing/DuckDuckGo suggestions; suggestions never appear in private tabs.
- WebView2-native Chrome extensions plus a userscript loader, both disabled in private tabs.
- Encrypted SQLCipher password vault with DPAPI-wrapped key and Windows Hello gate when available; CRUD, Google CSV import, gesture-driven fill, save-login prompt, and clipboard auto-clear.
- Custom fonts with live rescan, Alt+Click link previews, and strict private-tab isolation across page tools and credentials.

## Milestone 4 highlights

- Passphrase-encrypted folder sync for spaces, pins, bookmarks, settings, and a tab snapshot (up to 25 non-private HTTP(S) tabs). PBKDF2-SHA256 + AES-256-GCM bundle (`prismbolt-sync.bundle`) with `.bak` backup; passphrase kept in memory only; Google Drive API provider is a clearly labeled unwired stub.
- Isolated `PrismBolt.Mcp.exe` stdio MCP server: never opens the database or vault; forwards tool calls to the running browser over a `CurrentUserOnly` named pipe with a per-run token and ACL; 8 read tools by default, 5 write tools opt-in in Settings > MCP, no network listener. See [docs/MCP.md](docs/MCP.md).
- Custom solid WPF per-user installer/uninstaller (`installer.exe` / `uninstall.exe`): installs under `%LocalAppData%\Programs\PrismBolt` without admin, writes HKCU uninstall/capabilities/ProgId registration, creates desktop and Start Menu `PrismBolt` shortcuts that launch `PrismBoltUpdater.exe` (which updates/launches the browser), registers as a browser candidate and for `prismbolt://` plus `.htm`/`.html` without ever forcing or nagging for default-browser status.
- `PrismBoltUpdater.exe`: configurable GitHub Releases feed (placeholder default until first release), SHA-256 manifest verification when published, progress-bar download/install, locked-file-safe self-update, launch app when current (interactive and `--silent`/`--check` modes).
- Release packaging script producing a self-contained payload zip, single-file setup with embedded payload, and `SHA256SUMS.txt`; CI packaging job uploads artifacts on tags/manual dispatch and publishes a GitHub Release on tags. See [docs/RELEASE.md](docs/RELEASE.md).

## Keyboard shortcuts (Milestone 1)

| Shortcut | Action |
|---|---|
| `Ctrl+T` | New tab |
| `Ctrl+W` | Close active tab (never closes the window when it is the last tab) |
| `Ctrl+L` | Focus address bar |
| `Ctrl+R` / `F5` | Reload |
| `Ctrl+Shift+R` | Hard reload |
| `Alt+Left` / `Alt+Right` | Back / forward |
| `Ctrl+Tab` / `Ctrl+Shift+Tab` | Next / previous tab |
| `Ctrl+1` … `Ctrl+8` | Select tab by position |
| `Ctrl+9` | Select last tab |
| `Ctrl+Shift+T` | Reopen most recently closed tab |
| `Ctrl+Alt+S` | Toggle sidebar and tab placement |
| `F12` / `Ctrl+Shift+I` | Open Web Inspector |
| `Ctrl+,` | Settings |

## Source file layout

- App data lives in `%LocalAppData%\PrismBolt` (override with `PRISMBOLT_DATA_DIR` for tests or isolated runs).
- Additional data files under that root: `mcp.json` (written while MCP bridge is running; contains the pipe name and per-run token, removed on close), optional `updater.json` (feed URL/token override), `sync-device.json` (sync device identity), and `profiles/<profileId>/sync-state.json` (local sync tracking). The encrypted sync bundle and its `.bak` backup live in the user-chosen sync folder.
- No telemetry is collected or transmitted.

## Known gotchas

- **Solid surfaces only — no glass, ever.** PrismBolt does not use Mica, Acrylic, glass, or transparent windows on any Windows version (Windows 10, 11, or later); every window always uses the active theme's solid surface. This is a permanent product constraint to keep PrismBolt lightweight and low-memory.
- **Google Drive API is not wired.** Sync supports any local/synced folder (for example a Google Drive or Dropbox desktop folder); the Google Drive API provider is a stub for post-v1.0.0 work.
- **Release builds are unsigned.** SmartScreen warnings are expected for downloaded setup/updater executables until a code-signing certificate is supplied.
- **Updater default feed is a private-repo placeholder.** Until the first public release, configure `updater.json` or `PRISMBOLT_UPDATE_FEED`/`PRISMBOLT_UPDATE_TOKEN` (`GITHUB_TOKEN` also honored); see [docs/RELEASE.md](docs/RELEASE.md). There is no Settings update button or background auto-update in v1.0.0.
- **Windows 11 only.** Windows 10 is no longer a supported target, even though parts of the test environment may run on Windows 10.

## Licensing notes

- Geist, Inter, and IBM Plex Serif are bundled under the SIL Open Font License; license texts are in `src/PrismBolt.App/Assets/Fonts/*/LICENSE.txt`.
- Lucide icons are bundled under the ISC license (`src/PrismBolt.App/Assets/Fonts/lucide/LICENSE`).
- `Minecraft.ttf` was supplied by the project owner. Its redistribution license must be confirmed before any public release.
