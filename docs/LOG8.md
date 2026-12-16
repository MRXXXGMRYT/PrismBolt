# LOG8 — Split-view pane hides its WebView and its error actions target the active tab

Status: **Fixed — verified** (2026-12-16; approved, fixed, and runtime-verified; original report archived as `docs/OLD_LOG8.md`)
Severity: **Major** (M2) — the secondary split pane rendered blank, and error-page actions in that pane operated on the other tab.
Area: Tab host / split view — `src/PrismBolt.App/Controls/TabHost.xaml`, `TabHost.xaml.cs`

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150%.
- Default profile (Dark / solid `#FF0B0B0C`), two normal tabs open.

## Reproduction

1. Open two normal tabs (A, B) and activate A.
2. Enable **Split view** and pick B for the right pane.
3. Compare both panes. Optionally navigate B to an unreachable host (e.g. `https://nonexistent.invalid/`) to show its error surface.
4. Click **Try again** or **Home** on B's error surface while A is the active tab.

## Expected

- Both panes keep their WebView2 surfaces and render their own pages.
- Error-surface actions in a pane act on the tab that owns that pane (retry B, navigate B home), even when B is not the active tab.

## Actual

- The split (right) pane rendered blank: its WebView2 host was collapsed.
- The error overlay only appeared for the active pane's tab.
- **Try again** and **Home** were bound to `Owner.ReloadCommand` / `Owner.NavigateHomeCommand`, so they always operated on the active tab, not the tab whose error surface was clicked.

## Suspected cause

- The M1 `TabHost` assumed exactly one visible tab and keyed WebView visibility on `IsActive`.
- Split view introduced a second visible pane via `IsSplit` / `IsVisibleInPane`, but `TabHost` was not updated to use the new visibility flag, and its error buttons still used owner-level commands.

## Proposed fix (approved)

- Use `IsVisibleInPane` for WebView and error-overlay visibility.
- Replace owner commands with per-host click handlers that target the host tab's own session (`RetryAsync`, `GoHome`), falling back to owner commands only when no session exists.

## Resolution (verified)

- `TabHost.xaml`: the error overlay `MultiDataTrigger` now checks `IsVisibleInPane`; the two buttons use `Click="OnRetryClick"` and `Click="OnHomeClick"`.
- `TabHost.xaml.cs`: `UpdateWebViewVisibility` computes `shouldShow = _tab.IsVisibleInPane && !_tab.IsHomeVisible && !_tab.HasError`; property-change handling listens to `IsVisibleInPane`; new handlers call `_tab.Session.RetryAsync()` / `_tab.Session.GoHome()` with owner-command fallback.
- **Verification (2026-12-16, split view):** both panes render their own pages (`docs/evidence/m2/log8-split-both-panes.png`); pane-specific **Try again** in the right pane retried only that pane's error tab while the active tab stayed unchanged (`docs/evidence/m2/log8-pane-retry.png`); pane-specific **Home** sent only that pane's tab home and exited split per `OnTabWentHome` (`docs/evidence/m2/log8-pane-home.png`); the rest of the M2 runtime pass (tabs, groups, spaces, panels) is unaffected; build has 0 warnings / 0 errors and all 155 tests pass.

## Evidence

- `docs/evidence/m2/log8-split-both-panes.png` — both split panes rendering their own pages.
- `docs/evidence/m2/log8-pane-retry.png` — right-pane Try again acting on that pane's tab.
- `docs/evidence/m2/log8-pane-home.png` — right-pane Home acting on that pane's tab.
- Archived original report: `docs/OLD_LOG8.md`.
