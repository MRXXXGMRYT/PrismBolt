# PrismBolt v1.0.0 — Build Plan

Status: **Milestone 5 complete - release candidate rebuilt and verified; user manual checklist pending**
Repository: `https://github.com/MRXXXGMRYT/PrismBolt` (private)
Target: Windows 11, `net10.0-windows`, WPF, WebView2

## 1. Confirmed product decisions

| Topic | Decision |
|---|---|
| Target framework | `net10.0-windows10.0.19041.0` for the WPF app (LTS runtime already installed), `net10.0` for shared libraries/MCP/tests. |
| Delivery | Milestone checkpoints. Each milestone ends with a working build, tests, and a short report before the next begins. |
| Passkeys | **No passkey UI anywhere.** WebView2 has an open WebAuthn/Windows Hello bug (WebView2Feedback #5663); per user decision, passkey surfaces are omitted rather than faked. |
| Vault | SQLCipher-encrypted SQLite vault; database key protected by DPAPI and Windows Hello (`UserConsentVerifier`) consent. |
| Private tabs | Both modes, user-selectable in Settings: **Shared ephemeral** profile (default, matches browser norms) and **Per-tab isolated** profiles. Private tabs never record history, never offer to save passwords, and are wiped when closed. |
| Installer | Custom WPF `installer.exe`, per-user install under `%LocalAppData%\Programs\PrismBolt`; no admin required; shortcuts and uninstall entry. |
| OS integration | Register as a browser candidate for `http`/`https`, register `prismbolt://`, handle URLs passed on the command line. Never force or nag for default-browser status. |
| GitHub / updater | Private repo `MRXXXGMRYT/PrismBolt`; GitHub Actions CI; updater reads GitHub Releases (feed URL configurable with placeholder until first release). |
| Sync in v1.0.0 | Working passphrase-encrypted **folder sync** (Google Drive desktop folder, Dropbox, or any local folder) for tabs, pins, spaces, bookmarks, and settings. Google Drive API provider is structured but unwired. |
| MCP | Separate `PrismBolt.Mcp.exe` (stdio transport) bridging to the running browser over a per-user named pipe with ACL and token. Read-only tools by default; write tools opt-in in Settings. No network listener. |
| Default search | Google (with suggestions). DuckDuckGo and Bing selectable; custom engine configurable. |
| Default font set | Geist, Inter, IBM Plex Serif, and the user-provided `Minecraft.ttf`. Custom font upload supported. |
| Branding | Text-only wordmark `PrismBolt` for now; no generated logo artwork. App/exe icon may use a neutral typographic monogram until brand assets exist. |
| Shortcuts | `Ctrl+Alt+S` toggles sidebar / tab placement. `Ctrl+Shift+T` reopens closed tabs; `Ctrl+Z` reopen is an optional setting. |
| Import | Standard browser data only (Chrome, Edge, Brave, Firefox, Zen, and Chromium-standard data where accessible): bookmarks, history, passwords. No Arc spaces/pins recreation. |
| Translation | Google Translate via opt-in URL rewrite (`translate.goog`); per-site rules; off by default. |
| Testing | xUnit unit/integration tests + scripted WebView2/CDP smoke tests + manual UI checklist for visuals and Windows Hello prompts. |
| Window effects | None — no glass or transparent windows on any Windows version (Windows 10, 11, or later). Every window always uses lightweight solid theme surfaces; Mica/Acrylic/backdrop effects are permanently excluded. |
| Visual direction | Arc-inspired, rich dark black with accented white; light and system-following themes; no onboarding tours or tutorial copy. |
| Icons | Lucide only for all UI/action/navigation icons (bundled `lucide.ttf`). Exceptions: site favicons and any future real brand logos. |

## 2. Architecture

```
PrismBolt.sln
src/
  PrismBolt.Core/       net10.0   Models, settings contracts, URL/search parsing, import/sync/filter logic
  PrismBolt.Data/       net10.0   SQLite (SQLCipher provider), migrations, repositories, encrypted vault
  PrismBolt.App/        WPF      Shell, themes, WebView2 hosting, services, views, view models
  PrismBolt.Mcp/        net10.0   stdio MCP server bridging to the browser over a named pipe
  PrismBolt.Updater/    WPF      Version check, progress-bar download/install, launch-on-match
  PrismBolt.Installer/  WPF      Per-user install/uninstall, shortcuts, registry, protocol registration
tests/
  PrismBolt.Tests/      net10.0   Unit and integration tests
assets/                 Bundled filter lists, userscripts, third-party notices (app assets live under App/Assets)
docs/                   Plan, test report, bug logs
```

**Process boundaries**
- Browser UI, WebView2 hosts, vault access, history, and sync run in `PrismBolt.App`.
- `PrismBolt.Mcp` never opens WebView2 user data and never reads the vault. It only talks to the browser's local control pipe.
- Updater and installer are separate executables. The installer embeds the release payload.

**Data layout** (`%LocalAppData%\PrismBolt`, overridable with `PRISMBOLT_DATA_DIR` for tests/portable runs)
```
profiles.json                      Profile registry + active profile id
profiles/<profileId>/settings.json App settings
profiles/<profileId>/browser.db    History, bookmarks, spaces, tabs, closed tabs, site rules...
profiles/<profileId>/vault.db      SQLCipher vault (credentials only)
profiles/<profileId>/sync-state.json Local sync state (last synced IDs, tabs snapshot keys)
mcp.json                           MCP bridge pipe name + per-run token (present only while running)
updater.json                       Optional updater feed URL/token configuration
sync-device.json                   Stable sync device id/name for this data folder
webview2/<profileId>/              WebView2 user data folder (cookies, cache, storage)
webview2/private/<profileId>/      Ephemeral private environment, cleared on last private tab close
fonts/                             User-uploaded custom fonts
favicons/                          Cached favicons (never uploaded)
logs/                              Local diagnostics only; no telemetry
```
The user-chosen sync folder holds `prismbolt-sync.bundle` (encrypted AES-256-GCM envelope) plus a `.bak` backup.

**WebView2 isolation**
- Each normal profile has its own `CoreWebView2Environment` and user data folder.
- Private tabs use a separate environment. In shared mode all private tabs share one InPrivate profile; in per-tab mode each private tab gets a unique InPrivate profile name. Browsing data is cleared and the profile's storage wiped when the tab/session closes. History and password services refuse private tab events.
- Tracking prevention is set to `Strict` on every profile. Extensions are enabled at environment creation.

**Security**
- No silent autofill. Password fill requires an explicit user gesture and (by default) Windows Hello consent before values are injected.
- Vault uses SQLCipher with a random 256-bit key wrapped with DPAPI (CurrentUser) and gated by Windows Hello (`UserConsentVerifier`) per session, with an option to require verification on every fill.
- Sync bundles are AES-256-GCM encrypted with a key derived from a user passphrase (PBKDF2-SHA256, per-bundle salt); no plaintext sync data is written.
- MCP pipe uses a random per-run token written to a user-only file plus pipe ACLs; mutations are disabled unless the user enables them in Settings.

## 3. Milestones

### M1 — Foundation & Core Shell (complete)
- Repository, solution, CI, docs, license/third-party notices.
- WPF shell with custom chrome, lightweight solid theme surfaces, dark/light/system themes, accent color, Lucide icon font, bundled default fonts.
- Start with **no tabs**; closing all tabs keeps the window open and shows the home surface.
- Home surface: solid/image wallpaper, search bar, clock, recently visited, frequently visited — each toggleable.
- Collapsible sidebar; tabs on side or top (`Ctrl+Alt+S`).
- Real WebView2 tabs: new/close/switch, positional number badges, reopen closed (`Ctrl+Shift+T`, optional `Ctrl+Z`).
- Navigation: address bar with URL/search detection, HTTPS-first with safe HTTP fallback, back/forward/reload, Google default search, strict tracking prevention.
- History recording (normal tabs only) and home recents/frequents.
- Settings window covering appearance, layout, home, search, and behavior basics; persisted per profile.
- Unit/integration tests for parsing, settings, history, closed-tab stack, database migrations, tab numbering.

### M2 — Spaces, Profiles, Tab Organization & Window Features (complete — see `docs/M2_FIX_VERIFICATION.md`)
- Profiles (create/switch/delete, isolated WebView2 data, profile-scoped history/settings).
- Spaces (color, name, per-space tabs/pins/groups, switch/reorder).
- Tab groups (named, collapsible).
- Pin folders, unread badges, live folders (RSS/Atom refresh).
- Private tabs with **shared ephemeral / per-tab isolated** setting, wipe guarantees, zero history/password leakage.
- Split view (two pages side by side).
- Tab sleep, auto-close idle tabs (configurable, off by default), keep site awake, What's Playing panel.
- Bookmarks (bar/sidebar), history search UI, downloads panel (`Ctrl+J`), find on page (`Ctrl+F`).
- Quick Import wizard (standard browser data: bookmarks/history; password CSV lands with vault in M3), mouse back/forward buttons, Web Inspector, compact window for external links + single-instance URL handling.

### M3 - Page Tools, Customization & Vault (complete - see `docs/M3_FIX_VERIFICATION.md`)
- Ad blocking (request + cosmetic filtering, bundled EasyList/EasyPrivacy, counter, manual update).
- Hide Anything element picker + per-site hidden selectors.
- Per-site custom CSS, darken stubborn light pages, per-site zoom memory.
- Reading mode (Readability extraction) + site's own Markdown detection/rendering.
- Capture page (viewport + full page via CDP).
- Translate pages (Google Translate opt-in, per-site rules).
- Site shortcuts, address-bar commands, custom search engine + suggestions.
- Chrome extensions (unpacked via WebView2) + userscript/content-script loader.
- Custom font upload and full home/theme/accent/layout customization.
- Encrypted SQLCipher vault + DPAPI + Windows Hello; password CRUD; Google Password CSV import; user-gesture fill with optional Hello; save-login prompt. No passkey UI.

### M4 — Sync, MCP, Packaging & Updater (complete — see `docs/M4_VERIFICATION.md`)
- Passphrase-encrypted folder sync for tabs, pins, spaces, bookmarks, settings; Google Drive provider stub with clear "not wired" state.
- Isolated MCP server: stdio, named pipe bridge, token/ACL, read-only default, opt-in writes; tool documentation.
- Custom WPF installer (`installer.exe`): per-user install, shortcuts, uninstall, browser candidate + protocol registration, file associations as appropriate.
- Updater (`PrismBoltUpdater.exe`): version check against configurable GitHub Releases feed, progress bar download/install, launch app when current.
- Release build script, payload manifest with SHA-256, CI artifacts.

### M5 — Full Test Pass, Bug Logs & RC (complete — see `docs/TESTREPORT.md`)
- Run complete automated suite, WebView2 smoke tests, and manual checklist (user performs Windows Hello checks).
- Write `docs/TESTREPORT.md` and one `LOG<num>.md` per issue with reproduction, expected vs actual, and context.
- **Stop and ask permission before fixing any reported issue.** Fix only approved issues, then retest.

## 4. Feature-to-milestone map

| # | Feature | Milestone |
|---|---|---|
| 1 | Collapsible sidebar | M1 |
| 2 | Split view | M2 |
| 3 | Reading mode + site Markdown | M3 |
| 4 | Ads blocked | M3 |
| 5 | Hide Anything | M3 |
| 6 | Chrome extensions + userscript fallback | M3 |
| 7 | Quick Import (standard browser data) | M2/M3 |
| 8 | Spaces | M2 |
| 9 | Profiles | M1/M2 |
| 10 | Tab groups | M2 |
| 11 | Pin folders + unread counts | M2 |
| 12 | Live folders | M2 |
| 13 | Tabs side/top | M1 |
| 14 | Reopen closed tab | M1 |
| 15 | Auto-close idle tabs | M2 |
| 16 | Keep site awake | M2 |
| 17 | What's Playing | M2 |
| 18 | Peek at a link | M3 |
| 19 | Capture pages | M3 |
| 20 | Per-site page zoom | M3 |
| 21 | Translate pages | M3 |
| 22 | Site shortcuts | M3 |
| 23 | Address bar commands | M3 |
| 24 | Custom search engine + suggestions | M3 |
| 25 | New tab wall / home wallpaper | M1/M3 |
| 26 | Darken light pages | M3 |
| 27 | Per-site custom CSS | M3 |
| 28 | Site's own Markdown | M3 |
| 29 | Encrypted vault + Windows Hello | M3 |
| 30 | Password handling (passkeys omitted by decision) | M3 |
| 31 | Google Password / CSV import | M3 |
| 32 | Google Drive sync structure (folder sync live) | M4 |
| 33 | Private tabs | M2 |
| 34 | Try HTTPS first | M1 |
| 35 | Prevent cross-site tracking | M1 |
| 36 | Mobile handoff | Not built (postponed by spec) |
| 37 | Bring things over (import) | M2/M3 |
| 38 | Folder sync | M4 |
| 39 | Bookmarks | M2 |
| 40 | History | M1/M2 |
| 41 | Downloads | M2 |
| 42 | Find on page | M2 |
| 43 | Links in a small window | M2 |
| 44 | Navigation gestures / back-forward | M1/M2 |
| 45 | Web Inspector / DevTools | M2 |
| 46 | Light/dark/system themes | M1 |
| 47 | Private isolation mode toggle (+1) | M2 |

## 5. Known constraints and external dependencies

- **Solid surfaces only — no glass on any Windows version.** Windows 11 is the only supported target (Windows 10 support is removed), and glass/transparent windows are permanently excluded on Windows 10, 11, and later. Mica, Acrylic, legacy acrylic, and every backdrop effect are gone; every window always uses the active theme's solid surface to keep PrismBolt lightweight and low-memory. Do not add backdrop or transparency effects (legacy acrylic also washed out content and destroyed light-theme contrast — see `OLD_LOG3.md`).
- **Windows Hello prompts require human interaction** and must be tested manually by the user.
- **WebView2 passkeys are not implemented** and omitted from the UI by decision.
- **Google Drive API OAuth** is deferred; folder sync is the working v1.0.0 sync path.
- **Machine resources:** 4 GB RAM, 2 cores, ~10 GB free on C:. Builds use single-node MSBuild (`-m:1`) where needed; avoid running browser instances in parallel during tests.
- **Signing:** builds are unsigned unless the user supplies a code-signing certificate. SmartScreen warnings are expected for downloaded installers/updaters.
- **Minecraft font:** `Minecraft.ttf` is user-supplied; licensing for public redistribution must be confirmed by the user before a public release.
- **External input needed at packaging:** a release signing decision, any Google OAuth credentials (post-v1.0.0), and Windows Hello test results.
