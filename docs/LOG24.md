# LOG24 - Sync error message is displayed twice in Settings > Sync

Status: **Fixed - verified** (2026-12-17; approved, fixed, and runtime-verified; original report archived as `docs/OLD_LOG24.md`)
Severity: **Minor** (M5) - cosmetic/UX defect; the same error appeared simultaneously as a muted status line and as a red error line. No functional impact beyond visual duplication.
Area: Sync settings status/message binding - `src/PrismBolt.App/Views/SettingsWindow.xaml` (lines 1130-1139), `src/PrismBolt.App/ViewModels/SettingsViewModel.cs` (`SyncNowAsync`), `src/PrismBolt.App/Services/SyncService.cs` (`StatusText`, `Complete`).
Found during: M5 interactive WebView2/UIA smoke pass (App B wrong-passphrase attempt).

## Environment

- Windows 10 22H2 (build 19045) test host; PrismBolt Debug build, .NET 10, WebView2 Runtime 159.0.4402.55.
- Isolated App B data root `data-b`, shared folder sync bundle created by App A.
- Evidence directory: `docs/evidence/m5/` (pre-fix evidence under `docs/evidence/m5/before-fix/`).

## Reproduction

1. Start App B with a fresh data root, open Settings > Sync, set the sync folder to a folder containing a valid `prismbolt-sync.bundle`.
2. Type a wrong passphrase and click **Sync now**.
3. Pre-fix observed in the Passphrase card (`before-fix/smoke-13-sync-b-wrong-passphrase.png`):
   - Gray hint line: `The sync passphrase is incorrect, or the sync bundle was modified.`
   - Immediately below it, red error line: `The sync passphrase is incorrect, or the sync bundle was modified.`
4. Dismiss and reopen Settings: only the single gray status line remained (the red `SyncMessage` is transient); typing a correct passphrase and pressing **Sync now** while still wrongly unlocked reproduced both lines again (`before-fix/smoke-14-sync-b-stuck-state.png`).

Pre-fix automated evidence (`docs/evidence/m5/before-fix/smoke.log`):

```
[02:07:02] ... | The sync passphrase is incorrect, or the sync bundle was modified. | The sync passphrase is incorrect, or the sync bundle was modified. | ...
[02:07:12] REPRO (candidate LOG23): ... duplicate_error_texts=2 ...
```

## Expected

- A failed sync shows its error once in the Passphrase card (the red inline error or the status line, not both).

## Actual

- `SyncNowAsync` set `SyncMessage = outcome.Message` and then called `RefreshSyncStatus()`, which copies `_sync.StatusText` into `SyncStatusText`. Because `SyncService.StatusText` returns `LastMessage` whenever it is non-empty, and `Complete()` sets `LastMessage = outcome.Message`, both TextBlocks rendered the identical string.
- `SettingsWindow.xaml` renders both `SyncStatusText` (gray) and `SyncMessage` (red, visible when non-empty) without suppressing one when the other is set.
- The same duplication also occurred for other sync failures surfaced through `SyncMessage` when the status text already carried the message (for example a folder/sync failure returned as `outcome.Message`).

## Root cause

- `SettingsViewModel.SyncNowAsync` unconditionally copied `outcome.Message` into `SyncMessage` on failure while `RefreshSyncStatus()` also copied the same `LastMessage` into `SyncStatusText`, so both bindings displayed the same error.

## Resolution (verified)

- `src/PrismBolt.App/ViewModels/SettingsViewModel.cs` (`SyncNowAsync`): `SyncMessage` is now only set when `!outcome.Success` **and** `outcome.Message` differs from `_sync.LastMessage` (ordinal comparison). Failures carried by the status line (`SyncStatusText`) are shown once; validation errors that never reach `SyncService` (for example "Enter the sync passphrase and unlock first." or "Choose a sync folder first.") still use the red inline `SyncMessage`.
- No XAML change was required.
- **Verification:**
  - Debug build 0 warnings / 0 errors (`docs/evidence/m5/build-debug.log`); Release build 0 warnings / 0 errors (`docs/evidence/m5/build-release.log`).
  - Unit tests 407/407 in Debug (`docs/evidence/m5/test-debug.log`) and Release (`docs/evidence/m5/test-release.log`). No WPF unit-test project exists in the repo; App-layer fixes follow the repo precedent of UIA runtime verification.
  - M5 smoke run (`docs/evidence/m5/smoke.log`, 70/70 checks passed):
    - `wrong passphrase error shown exactly once (count=1)` and `smoke-13-sync-b-wrong-passphrase.png` shows one gray error line, no duplicate red line.
    - `success status shown exactly once (count=1)` and `error cleared after successful recovery (count=0)` on `smoke-14-sync-b-recovered.png` (`Sync complete: 2 bookmark(s).`).
    - Shots 13/14 visually confirmed against the pre-fix captures in `docs/evidence/m5/before-fix/`.

## Evidence

- `docs/evidence/m5/before-fix/smoke-13-sync-b-wrong-passphrase.png`, `before-fix/smoke-14-sync-b-stuck-state.png` - duplicate error lines before the fix.
- `docs/evidence/m5/before-fix/smoke.log` - pre-fix run line 99 check detail and line 108 repro line (`duplicate_error_texts=2`).
- `docs/evidence/m5/smoke-13-sync-b-wrong-passphrase.png` - post-fix single gray error line.
- `docs/evidence/m5/smoke-14-sync-b-recovered.png` - post-fix single success status line.
- `docs/evidence/m5/smoke.log` - post-fix run, 70/70 checks passed.
- `docs/evidence/m5/m5-smoke.ps1` - smoke script.
- Archived original report: `docs/OLD_LOG24.md`.
