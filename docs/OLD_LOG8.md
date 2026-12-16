# LOG8 — Split-view pane hides its WebView and its error actions target the active tab

Status: **Open** (original report, archived after the fix; see `docs/LOG8.md`)
Severity: **Major** (M2) — the secondary split pane rendered blank, and error-page actions in that pane operated on the other tab.
Area: Tab host / split view — `src/PrismBolt.App/Controls/TabHost.xaml`, `TabHost.xaml.cs`

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920×1080 @ 150%.
- Default profile, two normal tabs open.

## Reproduction

1. Open two normal tabs (A, B) and activate A.
2. Enable **Split view** and pick B for the right pane.
3. Compare both panes; optionally navigate B to an unreachable host to show its error surface.
4. Click **Try again** or **Home** on B's error surface while A is the active tab.

## Expected

- Both panes keep their WebView2 surfaces and render their own pages.
- Error-surface actions in a pane act on that pane's tab.

## Actual

- The split pane rendered blank because its WebView2 host was collapsed.
- The error overlay only appeared for the active pane.
- **Try again**/**Home** were bound to `Owner.ReloadCommand`/`Owner.NavigateHomeCommand`, so they acted on the active tab instead of the tab owning the error surface.

## Suspected cause

- `TabHost` assumed one visible tab (`IsActive`) and predates split view's `IsSplit`/`IsVisibleInPane` flags.

## Proposed fix (needs approval)

- Key WebView and overlay visibility on `IsVisibleInPane`.
- Target the host tab's own session for retry/home, with owner-command fallback.

## Evidence

- Runtime split-view observation during M2 verification.
