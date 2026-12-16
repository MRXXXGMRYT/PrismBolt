# Milestone 3 - Fix Verification Report

Date: 2026-12-16
Scope: Six M3 issue fixes recorded in `docs/LOG17.md` - `docs/LOG22.md`, plus the full M3 runtime surface (ad blocking, Hide Anything, site settings, reading mode, Markdown, captures, translation, address commands/suggestions/shortcuts, Chrome extensions/userscripts, custom fonts, password vault, save-login prompt, link preview, private-tab isolation).
Result: **All six M3 fixes verified.** LOG11 (intermittent silent exits) recurred once during this verification and remains open. Human-only checks are listed at the end.

## Environment and baseline

| Item | Value |
|---|---|
| OS | Windows 10 22H2, build 19045 |
| Runtime | .NET 10, WebView2 Runtime 159.0.4402.55 |
| Build | Debug, `net10.0-windows10.0.19041.0` (WPF app) / `net10.0` (libraries, tests) |
| Primary display | 1920x1080, 150% scaling (physical rects; UIA/native input run per-monitor-v2 aware) |
| Data root | `%TEMP%\opencode\pb-m3-run2` (`PRISMBOLT_DATA_DIR`) |
| Build check | `dotnet build PrismBolt.sln -c Debug -m:1 --nologo` -> **0 warnings, 0 errors** |
| Test check | `dotnet test tests\PrismBolt.Tests\PrismBolt.Tests.csproj -c Debug` -> **326 passed, 0 failed, 0 skipped**; four-way parallel stress also clean (**80/80 runs across two rounds**, each 326/326; see LOG22) |

Screenshots referenced below are copied under `docs/evidence/m3/`.

## Summary

| Issue | Fix verified | Evidence |
|---|---|---|
| LOG17 - Markdown viewer rendered on the wrong thread | Yes | `markdown-rendered.png` |
| LOG18 - Address suggestions did not receive Up/Down | Yes | `address-command-suggestions.png`, `address-search-suggestions.png`, `address-shortcut-suggestions.png` |
| LOG19 - Closing the last tab left the old URL in the address bar | Yes | `no-tabs-window-open.png` |
| LOG20 - Font Rescan threw `NullReferenceException` for fonts added at runtime | Yes | `fonts-list.png`, `fonts-consolas-applied.png` |
| LOG21 - Save-login prompt discarded the captured login | Yes | `save-login-prompt.png`, `vault-two-logins.png` |
| LOG22 - Parallel test runs hit `ObjectDisposedException` from `SQLitePCL.sqlite3` | Yes | `sqlite-pool-race-before.log`, `sqlite-pool-race-after.log` |

LOG22 is a concurrency fix rather than a user-facing runtime surface change: pooled SQLite opens and `ClearAllPools()` calls are now serialized through `SqlitePools`, so profile switching, import cleanup, vault disposal, and test teardown can no longer dispose a native handle another thread is using. It surfaced only under four-way parallel test load; sequential runs were always green.

## M3 runtime surface verified

- **Startup and tabs** - starts with no open tab and an empty address bar; tab numbers 1, 2, 3 match visual positions top-to-bottom (`tab-numbering.png`); closing every tab leaves the window open on the `No open tabs` home surface and clears the address bar (`no-tabs-window-open.png`).
- **Ad blocking** - bundled EasyList/EasyPrivacy subset loaded (111,293 network rules, 1,405 exceptions, 24,588 cosmetic rules); blocked requests are counted in the toolbar; per-site disable persists; manual list update downloads the official lists; first-party ad paths are blocked while ordinary content loads (`adblock-on-count.png`, `adblock-on-count-4.png`).
- **Hide Anything** - the element picker highlights and removes the chosen element on that site only and persists the selector (`hide-anything-picker.png`).
- **Per-site settings** - custom CSS, darken for light pages, and zoom are stored per origin and applied only there; private-tab changes stay in memory (`site-settings-zoom-dark-hide.png`).
- **Reading mode and site Markdown** - reading mode extracts the article and re-applies accelerators; `.md` URLs render in the built-in Markdown viewer instead of navigations or downloads (`reader-mode.png`, `markdown-rendered.png`).
- **Captures** - viewport and full-page captures are written through the CDP path and open from the downloads surface (`capture-viewport.png`, `capture-full.png`).
- **Translate** - translation is opt-in; the `translate.goog` proxy loads the translated page and per-site language rules persist (`translate-google-proxy.png`); localhost/IP/Google Translate URLs are rejected by `TranslateUrl.Build`.
- **Address bar** - `:` command catalog (including `:settings`, `:history`, `:downloads`, `:bookmarks`, `:pins`, `:playing`, `:extensions`, `:passwords`, `:reader`, `:capture`, `:translate`, `:private`, `:home`), keyword shortcuts (`w`, `gh`, `yt`, `mdn`, `so`), and Google/Bing/DuckDuckGo suggestions; suggestions are suppressed in private tabs and for commands/explicit URLs/shortcut queries (`address-command-history.png`, `address-command-click.png`, `address-private-no-suggestions.png`).
- **Chrome extensions and userscripts** - WebView2-native extensions are listed with an enable/disable toggle; a test userscript injects on normal local pages (title probe `USCRIPT RAN`); with only a private tab open, the extensions dialog explains that extensions are managed from a normal tab and disables Add folder/Reload (`extensions-userscript.png`, `extensions-private.png`).
- **Custom fonts and appearance** - bundled and user fonts are listed; fonts added while running appear immediately after Rescan without exceptions; the chosen interface font applies to the whole UI and persists, while the wordmark and home clock stay on the bundled serif face (`fonts-list.png`, `fonts-consolas-applied.png`); dark theme, accent color, and customization persist.
- **Password vault** - SQLCipher vault opens with DPAPI-wrapped key (Windows Hello is unavailable on this host, so the DPAPI fallback is used and logged); add/edit/delete, copy (clipboard clears after 30 seconds), and explicit Lock are functional (`vault-locked.png`); the database header is not `SQLite format 3` and no test plaintext appears in the database bytes; saved logins list refreshes on unlock (`vault-two-logins.png`).
- **Fill and save logins** - "Fill on page" fills the nearest username and password fields from a user gesture and reports `Filled the saved login for ...`; submitting the same credentials immediately after a programmatic fill is suppressed for 20 seconds; submitting different credentials after that window shows the save prompt; **Save login** now actually adds the entry (LOG21); private tabs show `Saved passwords don't fill in private tabs.` and never show a save prompt (`save-login-prompt.png`, `private-fill-blocked.png`).
- **Peek at a link** - Alt+Click on a link opens the non-modal Link preview window with the target page rendered inside it (`peek-window.png`); in a private tab the same gesture shows `Link previews are off in private tabs.` and opens nothing (`private-peek-blocked.png`).
- **Private-tab isolation** - no history or suggestions; no userscripts; extensions disabled; saved passwords never fill; no save prompt; no link previews; private session data is wiped on close (`Private session data wiped (shared)` logged).

## Deferred human-only checks

- **Windows Hello prompts** - the host reports Hello unavailable, so `RequireHelloOnUnlock`/`RequireHelloBeforeFill` fall back to DPAPI. The prompt flow itself needs a Windows Hello-capable machine.
- **OS file pickers** - Google CSV import, installing a font, choosing an extension folder, and importing a userscript use native dialogs that the UIA harness cannot drive reliably; their pipelines are covered by the runtime UI and tests, but the picker interaction remains manual.
- **Windows 11 Mica/Acrylic appearance** - the verification host is Windows 10 22H2, where the backdrop falls back to a solid surface by design; Windows 11 visual confirmation remains manual.
- **Auto-lock idle wait** - explicit Lock was verified; the 15-minute auto-lock timer was not waited through end-to-end (the timer and lock path are covered by unit tests).
- **Google Drive API OAuth** - deferred by spec; folder sync remains the working v1.0.0 sync path.

## Open items

- **LOG11 - intermittent silent exits.** Recurred during this verification: the app (pid 11580, normal tab open, vault unlocked) stopped between 12:29 and 12:31 without the managed `PrismBolt exiting (code ...)` line, without a `Process exit signal received` line, without a WER report or crash dump, and the launcher wrote no exit record. The previous recurrence followed an Alt+F4 close. A 100-second private-tab teardown test did not reproduce it, and the relaunched process (pid 6984) completed the remaining vault/peek checks. LOG11 remains open; no M3 code change was made for it.

## Evidence index

`docs/evidence/m3/` contains the screenshots listed above plus the earlier M3 captures (`tab-numbering.png`, `no-tabs-window-open.png`, `extensions-private.png`, `extensions-userscript.png`, `markdown-rendered.png`, `reader-mode.png`, `capture-viewport.png`, `capture-full.png`, `translate-google-proxy.png`, `site-settings-zoom-dark-hide.png`, `hide-anything-picker.png`, `adblock-on-count*.png`, address screenshots, font screenshots, vault screenshots, and peek screenshots).
