# LOG23 - Wrong sync passphrase stays cached as "unlocked"; correct passphrase is ignored until Lock

Status: **Fixed - verified** (2026-12-17; approved, fixed, and runtime-verified; original report archived as `docs/OLD_LOG23.md`)
Severity: **Moderate** (M5) - after one wrong passphrase attempt, folder sync refused the correct passphrase on both Unlock and Sync now until the user discovered the separate Lock button. No data loss or security exposure; the wrong passphrase stayed in memory (`IsUnlocked == true`) even though the passphrase box was cleared.
Area: Folder sync unlock state - `src/PrismBolt.App/Services/SyncService.cs` (`_passphrase`, `IsUnlocked`, `Unlock`, `Lock`, `SyncNowAsync`), `src/PrismBolt.App/ViewModels/SettingsViewModel.cs` (`SyncNowAsync`, `RefreshSyncStatus`, `UnlockSync`, `LockSync`), `src/PrismBolt.App/Views/SettingsWindow.xaml` (Sync passphrase buttons).
Found during: M5 interactive WebView2/UIA smoke pass (two-device folder-sync flow, App A -> App B).

## Environment

- Windows 10 22H2 (build 19045) test host; product target remains Windows 11. Display 1920x1080 @ 150%.
- PrismBolt Debug build (`net10.0-windows10.0.19041.0`), .NET 10, WebView2 Runtime 159.0.4402.55.
- Two isolated data roots: `data-a` and `data-b` (via `PRISMBOLT_DATA_DIR`), shared sync folder `sync-folder`.
- Evidence directory: `docs/evidence/m5/` (pre-fix evidence under `docs/evidence/m5/before-fix/`).

## Reproduction

1. In App A (`data-a`), open Settings > Sync, set the sync folder to the shared folder, type passphrase `M5smokepassphrase123`, click **Unlock**, click **Sync now**. A `prismbolt-sync.bundle` is created with 2 bookmarks. Close App A normally.
2. Start App B (`data-b`, fresh data folder). Open Settings > Sync, set the same sync folder, type the **wrong** passphrase `wrongpassphrase999`, click **Sync now**.
   - Pre-fix observed: the sync failed with `The sync passphrase is incorrect, or the sync bundle was modified.` The Passphrase box was cleared, the **Unlock** button was disabled, and the **Lock** button was enabled (`before-fix/smoke-13-sync-b-wrong-passphrase.png`).
3. Close Settings (Cancel) and reopen Settings > Sync.
   - Pre-fix observed: the Passphrase box was empty, **Unlock** was still disabled, **Lock** was enabled. The service still reported itself unlocked even though no passphrase was visible in the UI.
4. Type the correct passphrase `M5smokepassphrase123` and click **Sync now**.
   - Pre-fix observed: the sync failed again with the same `The sync passphrase is incorrect, or the sync bundle was modified.` message. The typed passphrase remained visible in the box and was ignored (`before-fix/smoke-14-sync-b-stuck-state.png`). Nothing was merged (confirmed by MCP `browser_get_bookmarks` in App B).
5. Click **Lock**, type `M5smokepassphrase123`, click **Unlock**, then click **Sync now**.
   - Pre-fix observed: sync succeeded with `Sync complete: 2 bookmark(s).`; both bookmarks appeared in App B via MCP (`before-fix/smoke-15-sync-b-complete.png`, `mcp-b-after-merge.jsonl`).

Pre-fix automated reproduction (`docs/evidence/m5/before-fix/smoke.log`):

```
[02:07:07] REPRO (candidate LOG23): reopened Settings after wrong passphrase: Unlock disabled=True Lock enabled=True
[02:07:12] REPRO (candidate LOG23): correct passphrase typed + Sync now while still wrongly unlocked: rejected=True duplicate_error_texts=2 (passphrase dots remain in box; see screenshot)
[02:07:14] PASS: Unlock sync re-enabled after Lock sync
[02:07:19] PASS: App B sync completed with correct passphrase
```

## Expected

- A rejected passphrase must not leave the sync service in the "unlocked" state. After a sync fails because the passphrase is wrong, the typed passphrase should be discarded (the service should lock) and **Unlock** should stay available.
- After typing the correct passphrase and clicking **Sync now** (or **Unlock**), the typed passphrase should be used and the sync should succeed (`Sync complete: 2 bookmark(s).`), without requiring the user to press **Lock** first.
- The wrong-passphrase error should be shown once (see also `docs/LOG24.md`).

## Actual

- `SettingsViewModel.SyncNowAsync` first called `_sync.Unlock(passphrase)` only when `!_sync.IsUnlocked` and a passphrase was typed. `SyncService.Unlock` stored any non-empty passphrase in `_passphrase` and cleared `LastMessage` without validating it.
- `SyncService.SyncNowAsync` then failed to decrypt the bundle and called `Complete(new SyncOutcome(false, "The sync passphrase is incorrect, or the sync bundle was modified."), ...)`, which set `LastMessage` but did **not** clear `_passphrase`. `IsUnlocked` therefore stayed `true` with the wrong passphrase cached.
- On reopening Settings, `RefreshSyncStatus` set `IsSyncUnlocked = _sync.IsUnlocked` (`true`), so the XAML binding `IsEnabled="{Binding IsSyncLocked}"` disabled **Unlock** and enabled **Lock**, while the passphrase box was empty. Typing in the passphrase box did not change that state.
- On the second **Sync now**, `SyncNowAsync` checked `if (!_sync.IsUnlocked && !string.IsNullOrWhiteSpace(passphrase))`; because `_sync.IsUnlocked` was already `true`, the newly typed correct passphrase was skipped and never consumed (it remained in the password box). `SyncService.SyncNowAsync` retried decryption with the cached wrong `_passphrase` and failed again.
- Only **Lock** cleared `_passphrase` (`SyncService.Lock`), after which typing the passphrase and pressing **Unlock** / **Sync now** worked normally.
- Secondary effect: `Lock()` also did not clear `LastMessage`, so a stale error message could remain in `SyncStatusText` after locking until the next unlock cleared it.

## Root cause

- `SyncService.SyncNowAsync`'s bundle-decrypt failure path called `Complete(...)` without discarding the cached `_passphrase`, so the service stayed "unlocked" with a rejected passphrase.
- `SettingsViewModel.SyncNowAsync` only re-unlocked when `!_sync.IsUnlocked`, so a newly typed passphrase was ignored while the service believed it was already unlocked.
- `SyncService.Lock()` cleared `_passphrase` but not `LastSucceeded`/`LastMessage`.

## Resolution (verified)

- `src/PrismBolt.App/Services/SyncService.cs`:
  - In the bundle-decrypt `catch (SyncCryptoException ex)` inside `SyncNowAsync`, `_passphrase` is set to `null` and `UpdateTimer()` is called before `Complete(new SyncOutcome(false, ex.Message))`, so the service becomes locked and notifies status listeners while keeping the error message in `LastMessage`.
  - `Lock()` now also clears `LastSucceeded` and `LastMessage` before `UpdateTimer()` / `StatusChanged`, so locking resets the status text.
- `src/PrismBolt.App/ViewModels/SettingsViewModel.cs`:
  - `SyncNowAsync` now always calls `_sync.Unlock(passphrase)` when a non-empty passphrase is typed, even if the service previously believed it was unlocked, and clears the passphrase box (`PassphraseConsumed`).
- **Verification:**
  - Debug build 0 warnings / 0 errors (`docs/evidence/m5/build-debug.log`); Release build 0 warnings / 0 errors (`docs/evidence/m5/build-release.log`).
  - Unit tests 407/407 in Debug (`docs/evidence/m5/test-debug.log`) and Release (`docs/evidence/m5/test-release.log`). No WPF unit-test project exists in the repo; App-layer fixes follow the repo precedent of UIA runtime verification.
  - M5 smoke run re-executed under the same two-device flow (`docs/evidence/m5/smoke.log`, 70/70 checks passed; 7 new/updated regression checks vs the 65-check pre-fix run):
    - `wrong passphrase error shown exactly once (count=1)`, `Unlock sync enabled after wrong passphrase`, `Lock sync disabled after wrong passphrase` (`smoke-13-sync-b-wrong-passphrase.png` shows a single gray error line, Unlock bright/enabled, Lock dim/disabled).
    - `reopened Settings remains locked after wrong passphrase` (Unlock enabled, Lock disabled).
    - `correct passphrase + Sync now recovers directly without Lock`, `error cleared after successful recovery (count=0)`, `success status shown exactly once (count=1)` (`smoke-14-sync-b-recovered.png` shows `Sync complete: 2 bookmark(s).`).
    - Both bookmarks merged into App B via MCP (`correct passphrase merged bookmark into App B`, `correct passphrase merged second bookmark into App B`).
    - App A and App B logs both record `PrismBolt exiting (code 0)` with zero `[ERROR]` lines.

## Evidence

- `docs/evidence/m5/before-fix/` - pre-fix reproduction: `smoke.log` (65/65), `smoke-13-sync-b-wrong-passphrase.png`, `smoke-14-sync-b-stuck-state.png`, `smoke-15-sync-b-complete.png`.
- `docs/evidence/m5/smoke-13-sync-b-wrong-passphrase.png` - post-fix wrong-passphrase failure: single error line, box cleared, Unlock enabled, Lock disabled.
- `docs/evidence/m5/smoke-14-sync-b-recovered.png` - post-fix direct recovery: `Sync complete: 2 bookmark(s).` without pressing Lock.
- `docs/evidence/m5/smoke.log` - post-fix run, 70/70 checks passed.
- `docs/evidence/m5/mcp-b-after-merge.jsonl` - MCP `browser_get_bookmarks` in App B showing both merged bookmarks after recovery.
- `docs/evidence/m5/m5-smoke.ps1` - smoke script (App B wrong-passphrase state and recovery section).
- Archived original report: `docs/OLD_LOG23.md`.
