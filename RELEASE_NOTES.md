## Show Desktop on One Monitor v[[VERSION]]

### Fixes

- Win+D override no longer leaves the Windows key stuck in other apps, which broke Ctrl+C, Ctrl+V, and Alt+Tab after use (upstream #18).
- Start menu no longer opens on Win+D use, including when the cursor is on the second monitor.
- Win keys are now tracked per side, so releasing one Win key cannot cancel the other's Start-menu suppression.

### Downloads

- `ShowDesktopOneMonitor-Setup-v[[VERSION]].exe` — installer (per-user, no admin needed to install).
- `ShowDesktopOneMonitor-v[[VERSION]]-win-x64.zip` — portable version. Extract anywhere and run the exe.

### Notes

- Win+Shift+D remains the default shortcut. The Win+D override is optional in Settings.
- GPL-3.0, original authors credited in the README.
