# LOG23 - Wrong sync passphrase stays cached as "unlocked"; correct passphrase is ignored until Lock

Status: **Open - awaiting approval to fix** (2026-12-17)
Severity: **Moderate** (M5) - after one wrong passphrase attempt, folder sync refuses the correct passphrase on both Unlock and Sync now until the user discovers the separate Lock button. No data loss or security exposure; the wrong passphrase stays in memory (`IsUnlocked == true`) even though the passphrase box was cleared.
Area: Folder sync unlock state - `src/PrismBolt.App/Services/SyncService.cs` (`_passphrase`, `IsUnlocked`, `Unlock`, `Lock`, `Complete`, `StatusText`), `src/PrismBolt.App/ViewModels/SettingsViewModel.cs` (`SyncNowAsync`, `RefreshSyncStatus`, `UnlockSync`, `LockSync`), `src/PrismBolt.App/Views/SettingsWindow.xaml` (Sync passphrase buttons).
Found during: M5 interactive WebView2/UIA smoke pass (two-device folder-sync flow, App A -> App B).

## Environment

- Windows 10 22H2 (build 19045) test host; product target remains Windows 11. Display 1920x1080 @ 150%.
- PrismBolt Debug build (`net10.0-windows10.0.19041.0`), .NET 10, WebView2 Runtime 159.0.4402.55.
- Two isolated data roots: `data-a` and `data-b` (via `PRISMBOLT_DATA_DIR`), shared sync folder `sync-folder`.
- Evidence directory: `docs/evidence/m5/`.

## Reproduction

1. In App A (`data-a`), open Settings > Sync, set the sync folder to the shared folder, type passphrase `M5smokepassphrase123`, click **Unlock**, click **Sync now**. A `prismbolt-sync.bundle` is created with 2 bookmarks. Close App A normally.
2. Start App B (`data-b`, fresh data folder). Open Settings > Sync, set the same sync folder, type the **wrong** passphrase `wrongpassphrase999`, click **Sync now**.
   - Observed: the sync fails with `The sync passphrase is incorrect, or the sync bundle was modified.` The Passphrase box is cleared, the **Unlock** button is disabled, and the **Lock** button is enabled (`smoke-13-sync-b-wrong-passphrase.png`).
3. Close Settings (Cancel) and reopen Settings > Sync.
   - Observed: the Passphrase box is empty, **Unlock** is still disabled, **Lock** is enabled. The service still reports itself unlocked even though no passphrase is visible in the UI.
4. Type the correct passphrase `M5smokepassphrase123` and click **Sync now**.
   - Observed: the sync fails again with the same `The sync passphrase is incorrect, or the sync bundle was modified.` message. The typed passphrase remains visible in the box and is ignored (`smoke-14-sync-b-stuck-state.png`). Nothing is merged (confirmed by MCP `browser_get_bookmarks` in App B).
5. Click **Lock**, type `M5smokepassphrase123`, click **Unlock**, then click **Sync now**.
   - Observed: sync succeeds with `Sync complete: 2 bookmark(s).`; both bookmarks appear in App B via MCP (`smoke-15-sync-b-complete.png`, `mcp-b-after-merge.jsonl`).

Automated reproduction in the M5 smoke run (`docs/evidence/m5/smoke.log`):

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

- `SettingsViewModel.SyncNowAsync` first calls `_sync.Unlock(passphrase)` when `!_sync.IsUnlocked` and a passphrase is typed. `SyncService.Unlock` stores any non-empty passphrase in `_passphrase` and clears `LastMessage` without validating it.
- `SyncService.SyncNowAsync` then fails to decrypt the bundle and calls `Complete(new SyncOutcome(false, "The sync passphrase is incorrect, or the sync bundle was modified."), ...)`, which sets `LastMessage` but does **not** clear `_passphrase`. `IsUnlocked` therefore stays `true` with the wrong passphrase cached.
- On reopening Settings, `RefreshSyncStatus` sets `IsSyncUnlocked = _sync.IsUnlocked` (`true`), so the XAML binding `IsEnabled="{Binding IsSyncLocked}"` disables **Unlock** and enables **Lock**, while the passphrase box is empty. Typing in the passphrase box does not change that state.
- On the second **Sync now**, `SyncNowAsync` checks `if (!_sync.IsUnlocked && !string.IsNullOrWhiteSpace(passphrase))`; because `_sync.IsUnlocked` is already `true`, the newly typed correct passphrase is skipped and never consumed (it remains in the password box). `SyncService.SyncNowAsync` retries decryption with the cached wrong `_passphrase` and fails again.
- Only **Lock** clears `_passphrase` (`SyncService.Lock`), after which typing the passphrase and pressing **Unlock** / **Sync now** works normally.
- Secondary effect: `Lock()` also does not clear `LastMessage`, so a stale error message can remain in `SyncStatusText` after locking until the next unlock clears it.

## Proposed fix (not applied - awaiting approval)

Keep the change small and add regression tests:

- `SyncService`: when `SyncNowAsync` completes with the wrong-passphrase/decrypt failure (or any failed unlock attempt against the bundle), clear `_passphrase` so `IsUnlocked` becomes `false` while keeping `LastMessage`; also clear `LastMessage` in `Lock()` so locking resets the status text. Raise `StatusChanged`.
- `SettingsViewModel.SyncNowAsync`: if the user has typed a new passphrase (non-empty `SyncPassphrase`), always re-unlock with it before syncing instead of ignoring it when the service believes it is unlocked (defensive even with the service fix).
- Add unit/integration tests for: failed sync with wrong passphrase locks the service and clears the cached passphrase; entering the correct passphrase afterwards succeeds without pressing Lock; `Lock()` clears `LastMessage`.
- Verify with the M5 smoke script: after a wrong-passphrase failure, the correct passphrase typed into the box and **Sync now** succeeds directly.

Workaround for v1.0.0 without the fix: click **Lock**, then enter the passphrase and click **Unlock** (or **Sync now**).

## Evidence

- `docs/evidence/m5/smoke-13-sync-b-wrong-passphrase.png` - wrong-passphrase failure: box cleared, Unlock disabled, Lock enabled, error shown twice.
- `docs/evidence/m5/smoke-14-sync-b-stuck-state.png` - reopened Settings after typing the correct passphrase and clicking Sync now: passphrase dots remain in the box, Unlock disabled, error repeated.
- `docs/evidence/m5/smoke-15-sync-b-complete.png` - after Lock -> Unlock -> Sync now: `Sync complete: 2 bookmark(s).`.
- `docs/evidence/m5/smoke.log` - repro lines 106-111, full run 65/65 checks passed.
- `docs/evidence/m5/mcp-b-after-merge.jsonl` - MCP `browser_get_bookmarks` in App B showing both merged bookmarks after recovery.
- `docs/evidence/m5/m5-smoke.ps1` - smoke script (App B wrong-passphrase state and recovery section).
