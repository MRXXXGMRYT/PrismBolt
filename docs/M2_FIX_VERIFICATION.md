# Milestone 2 — Fix Verification Report

Date: 2026-12-16
Scope: Nine approved M2 issue fixes recorded in `docs/LOG8.md` … `docs/LOG16.md`, plus the full M2 runtime surface (tabs, spaces, groups, split view, find, panels, downloads, pins, keep-awake, tab sleep, settings, single-instance, shutdown).
Result: **All nine M2 fixes verified.** LOG11 remains open by design (intermittent silent exits, instrumented but not reproduced). Two human-only checks are deferred (Windows 11 Mica/Acrylic appearance; import wizard file picker).

## Environment and baseline

| Item | Value |
|---|---|
| OS | Windows 10 22H2, build 19045 |
| Runtime | .NET 10, WebView2 Runtime 159.0.4402.55 |
| Build | Debug, `net10.0-windows10.0.19041.0` (WPF app) / `net10.0` (libraries, tests) |
| Primary display | 1920×1080, 150% scaling (physical rects; UIA/native input run per-monitor-v2 aware) |
| Data root | `%TEMP%\opencode\pb-m2-run7` (`PRISMBOLT_DATA_DIR`) |
| Build check | `dotnet build PrismBolt.sln -c Debug -m:1 --nologo` → **0 warnings, 0 errors** |
| Test check | `dotnet test tests\PrismBolt.Tests\PrismBolt.Tests.csproj -c Debug` → **155 passed, 0 failed, 0 skipped** |

Screenshots and exit-code evidence referenced below are copied under `docs/evidence/m2/`.

## Summary

| Issue | Fix verified | Evidence |
|---|---|---|
| LOG8 — Split pane hidden; pane error actions target active tab | Yes | `log8-split-both-panes.png`, `log8-pane-retry.png`, `log8-pane-home.png` |
| LOG9 — Toolbar squeezed by sidebar + panel | Yes | `log9-responsive-toolbar.png`; keep-awake fallback via tab menu |
| LOG10 — Modal re-entrancy; destructive Enter confirms | Yes | `log10-danger-dialog.png`; Enter kept group/pin, red button removed |
| LOG11 — Intermittent silent exits | **Open** — instrumented, not reproduced | `exitdiag-forcekill.txt`, `exitdiag-clean-run.txt`, `exitdiag-sleep-run.txt` |
| LOG12 — Group collapse loses active tab; expand does not restore | Yes | `log12-group-collapsed.png`, `log12-group-expanded.png`, `log12-group-activation.png` |
| LOG13 — Second instance exits before forwarding URL | Yes | `log13-compact-forward.png` |
| LOG14 — Downloads `ProgressPercent` crash + error-report stack overflow | Yes | `log14-downloads-panel.png`, `log14-downloads-cleared.png` |
| LOG15 — Sleep clock measures from activation, not deactivation | Yes | `log15-sleep-setup.png`, `log15-sleep-moon.png`, `log15-sleep-woken.png` |
| LOG16 — Swap panes leaves surfaces in old slots | Yes | `log16-before-swap.png`, `log16-after-swap.png` |

## M2 runtime surface verified

- **Startup and tabs** — launches with no open tab and the home surface; new tab navigation and back/forward history; closing all tabs keeps the window open; reopened closed tab; tab numbers always match visual position after reorder/close.
- **Private tabs** — private session data is wiped on close, nothing recorded in history, and private tabs never offer password saving.
- **Split view** — two panes render independently; active pane left / split pane right; swapping via the split tab (or Swap panes) moves both surfaces and the address bar together (LOG16); pane-specific Try again/Home act on that pane's own tab (LOG8); Home in a split tab exits split by design (`OnTabWentHome`).
- **Find** — find bar opens, matches counted, previous/next navigation works, and Escape closes it.
- **Responsive toolbar** — with sidebar + side panel open, secondary actions (space chip, bookmark, keep-awake, split; then find and panels) hide below the 780/600 DIP thresholds; hidden actions stay reachable from More and tab menus (LOG9).
- **Spaces and groups** — create/switch spaces, tab persistence per space; group create/collapse/expand/delete; collapse stores the active member and expand restores tab, address bar, and content (LOG12); empty groups persist; group deletion uses the Cancel-defaulted destructive dialog (LOG10).
- **Profiles** — default profile plus additional profile creation/switching; window title/profile chip stay in sync.
- **Pins** — guard dialog when no normal page is open; pin current page; Open navigates the active tab (or opens one); rename persists; folder and nested child render as an indented tree with expand/collapse; delete requires the red confirm button and Enter keeps the pin (LOG10).
- **Downloads** — downloads via a local TCP server complete to disk and DB; the panel renders progress without crashing (LOG14); Open launches the file handler; Remove clears the row but keeps the file; Clear finished clears completed rows and shows the empty state.
- **Keep-awake** — toolbar toggle and tab context menu flip the label between Keep tab awake / Stop keeping awake; the pin indicator appears next to the tab close button and disappears on disable.
- **Tab sleep** — a tab deactivated after a long active session does not sleep early (LOG15); it shows the moon indicator after 5 minutes of inactivity and wakes on click with URL and content restored.
- **Settings** — Light theme applies immediately; tabs-to-top layout persists; Reset defaults restores Dark, Sidebar tabs, white accent, sleep-inactive-tabs, and compact external links.
- **Single instance** — a second launch forwards its URL over the per-data-root pipe and exits 0; the primary opens a compact window (setting enabled) or a tab (disabled) (LOG13).
- **Shutdown** — clean Alt+F4 exit records `PrismBolt exiting (code 0)` and the watcher records `exitcode=0`; force-kill baseline is -1 with no exit line (LOG11).

## Deferred human-only checks

- **Windows 11 Mica/Acrylic appearance** — verification host is Windows 10 22H2, where the backdrop falls back to a solid surface by design (LOG3). Visual confirmation on Windows 11 remains manual.
- **Import wizard file picker** — the OS file-open dialog cannot be driven reliably through the UIA harness; the import pipeline itself is covered by tests.

## Open items

- **LOG11** — intermittent silent process exits were not reproduced under the run7–run11 instrumentation; every instrumented run that reached a clean close logged exit code 0. The reproducible stack-overflow class is fixed by LOG14. Watcher and crash-dump instrumentation remain enabled for future runs.

## Evidence index

All under `docs/evidence/m2/`:

- Groups: `log12-group-collapsed.png`, `log12-group-expanded.png`, `log12-group-activation.png`
- Dialogs: `log10-danger-dialog.png`
- Toolbar/forwarding: `log9-responsive-toolbar.png`, `log13-compact-forward.png`
- Downloads: `log14-downloads-panel.png`, `log14-downloads-cleared.png`
- Sleep: `log15-sleep-setup.png`, `log15-sleep-moon.png`, `log15-sleep-woken.png`
- Pins: `pins-created.png`, `pins-tree.png`
- Keep-awake: `keepawake-on.png`, `keepawake-off.png`
- Settings: `settings-light-applied.png`, `settings-top-tabs.png`, `settings-reset-defaults.png`
- Split view: `log8-split-both-panes.png`, `log8-pane-retry.png`, `log8-pane-home.png`, `log16-before-swap.png`, `log16-after-swap.png`
- Exit codes: `exitdiag-forcekill.txt`, `exitdiag-clean-run.txt`, `exitdiag-sleep-run.txt`
