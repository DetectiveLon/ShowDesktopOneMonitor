## Show Desktop on One Monitor [[VERSION]]

### Bug fixes

- **Stopped taskbar icons from flashing when toggling/restoring windows:**
  - Restoring multiple windows now uses `ShowWindowAsync(SW_SHOWNOACTIVATE)` instead of `SW_RESTORE` so restored windows don't fight each other for foreground activation.
  - Focusing the topmost restored window now attaches briefly to the foreground thread before calling `SetForegroundWindow`, avoiding Windows' foreground-lock taskbar flash.
  - Increased the initial minimize wait window from `150ms` to `250ms` so slower Electron/browser windows finish minimizing cleanly before the `SW_FORCEMINIMIZE` fallback runs.
- **Borderless-fullscreen restore fix:** `IsBorderlessFullscreenWindow` now uses `GetWindowPlacement().NormalPosition` (via `GetRect()`) so a minimized borderless game stays matched on the second press to restore it.

### Downloads

- `ShowDesktopOneMonitor-Setup-[[VERSION]].exe` — installer (per-user, no admin needed to install).
- `ShowDesktopOneMonitor-[[VERSION]]-win-x64.zip` — portable version. Extract anywhere and run the exe.

### Notes

- Includes all v2.2.0 features (in-app GitHub updater, Valorant/windowed-fullscreen minimize fix, Start Menu trigger fixes).
- GPL-3.0, same as upstream.
