# LOG24 - Sync error message is displayed twice in Settings > Sync

Status: **Open - awaiting approval to fix** (2026-12-17)
Severity: **Minor** (M5) - cosmetic/UX defect; the same error appears simultaneously as a muted status line and as a red error line. No functional impact beyond visual duplication.
Area: Sync settings status/message binding - `src/PrismBolt.App/Views/SettingsWindow.xaml` (lines 1130-1139), `src/PrismBolt.App/ViewModels/SettingsViewModel.cs` (`SyncNowAsync` lines 953-955, `RefreshSyncStatus` lines 988-995), `src/PrismBolt.App/Services/SyncService.cs` (`StatusText` lines 66-99, `Complete` lines 486-496).
Found during: M5 interactive WebView2/UIA smoke pass (App B wrong-passphrase attempt).

## Environment

- Windows 10 22H2 (build 19045) test host; PrismBolt Debug build, .NET 10, WebView2 Runtime 159.0.4402.55.
- Isolated App B data root `data-b`, shared folder sync bundle created by App A.
- Evidence directory: `docs/evidence/m5/`.

## Reproduction

1. Start App B with a fresh data root, open Settings > Sync, set the sync folder to a folder containing a valid `prismbolt-sync.bundle`.
2. Type a wrong passphrase and click **Sync now**.
3. Observe the Passphrase card text (see `smoke-13-sync-b-wrong-passphrase.png`):
   - Gray hint line: `The sync passphrase is incorrect, or the sync bundle was modified.`
   - Immediately below it, red error line: `The sync passphrase is incorrect, or the sync bundle was modified.`
4. Dismiss and reopen Settings: only the single gray status line remains (the red `SyncMessage` is transient); typing a correct passphrase and pressing **Sync now** while still wrongly unlocked reproduces both lines again (`smoke-14-sync-b-stuck-state.png`).

Automated evidence (`docs/evidence/m5/smoke.log`):

```
[02:07:02] ... | The sync passphrase is incorrect, or the sync bundle was modified. | The sync passphrase is incorrect, or the sync bundle was modified. | ...
[02:07:12] REPRO (candidate LOG23): ... duplicate_error_texts=2 ...
```

## Expected

- A failed sync shows its error once in the Passphrase card (the red inline error or the status line, not both).

## Actual

- `SyncNowAsync` sets `SyncMessage = outcome.Message` and then calls `RefreshSyncStatus()`, which copies `_sync.StatusText` into `SyncStatusText`. Because `SyncService.StatusText` returns `LastMessage` whenever it is non-empty, and `Complete()` sets `LastMessage = outcome.Message`, both TextBlocks render the identical string.
- `SettingsWindow.xaml` renders both `SyncStatusText` (gray) and `SyncMessage` (red, visible when non-empty) without suppressing one when the other is set.
- The same duplication also occurs for other sync failures surfaced through `SyncMessage` when the status text already carries the message (for example a folder/sync failure returned as `outcome.Message`).

## Proposed fix (not applied - awaiting approval)

Keep the change small and add a regression test if practical:

- `SettingsViewModel.SyncNowAsync`: for failures that are already reported through `SyncService.LastMessage`/`StatusText`, do not also assign `SyncMessage` (leave the red line for validation errors that never reach `SyncService`, e.g. "Enter the sync passphrase and unlock first." / "Choose a sync folder first."); or clear/hide `SyncStatusText` while `SyncMessage` is shown.
- Verify with the M5 smoke script that a wrong-passphrase failure shows the message exactly once.

## Evidence

- `docs/evidence/m5/smoke-13-sync-b-wrong-passphrase.png` - duplicate error lines visible in the Passphrase card.
- `docs/evidence/m5/smoke-14-sync-b-stuck-state.png` - duplicate error lines with the typed passphrase still in the box.
- `docs/evidence/m5/smoke.log` - line 99 check detail and line 108 repro line (`duplicate_error_texts=2`).
- `docs/evidence/m5/m5-smoke.ps1` - smoke script.
