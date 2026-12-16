# LOG21 - "Save login" closes the prompt without saving the login

Status: **Fixed - verified** (2026-12-16; approved, fixed, and runtime-verified; original report archived as `docs/OLD_LOG21.md`)
Severity: **Major** (M3) - the save-login prompt accepted the click, closed, and silently discarded the captured credentials, so no login was ever added by the prompt.
Area: Save-login prompt - `src/PrismBolt.App/Views/SaveLoginWindow.xaml.cs`, `src/PrismBolt.App/MainWindow.xaml.cs`
Found during: M3 runtime verification (password vault).

## Environment

- Windows 10 22H2 (build 19045), PrismBolt Debug build, 1920x1080 @ 150%.
- Data root `C:\Users\pc\AppData\Local\Temp\opencode\pb-m3-run2`.
- Test page `http://127.0.0.1:8765/login` with `#user` and `#pass` fields and a GET submit action.

## Reproduction

1. Unlock the password vault and open `http://127.0.0.1:8765/login` in a normal tab.
2. Type a username and password and submit the form.
3. When the **Save password** prompt appears, click **Save login**.

## Expected

- The login is added to the encrypted vault and appears in the Passwords list.
- The log records `Saved login for http://127.0.0.1:8765`.

## Actual

- The prompt closes, but no login is saved.
- The vault still reported the previous count (`1 saved login`) and the new username was absent after a lock/unlock refresh.
- No `Saved login for` entry was written to the log.

## Root cause

- `SaveLoginWindow.OnSaveClick` set `Confirmed = true` and called `Close()` but never set `DialogResult`.
- `MainWindow.ShowSaveLoginAsync` gates on `window.ShowDialog() == true && window.Confirmed`; a window closed without `DialogResult` returns `false`, so the captured login was discarded.
- The "Not now" and close paths were unaffected because they intentionally do not save.

## Resolution (verified)

- `OnSaveClick` now sets `DialogResult = true` (which also closes the window), so `ShowDialog()` returns `true` and `MainWindow` calls `SaveLoginAsync`.
- **Verification:** repeated the reproduction on the test page. Submitting `bob` / `N3wPass456` showed the prompt; **Save login** closed it; the log recorded `Saved login for http://127.0.0.1:8765`; after lock/unlock the vault listed two entries (`bob` and `Local Test Login`) under `2 saved logins`. The immediate-submit suppression after a programmatic fill still works (no prompt within 20 seconds), and a private-tab submission still shows no prompt. Build 0 warnings / 0 errors; 326/326 tests pass.

## Evidence

- `docs/evidence/m3/save-login-prompt.png` - the prompt before saving.
- `docs/evidence/m3/vault-two-logins.png` - the vault after saving (`bob` and `Local Test Login`, `2 saved logins`).
- Archived original report: `docs/OLD_LOG21.md`.
