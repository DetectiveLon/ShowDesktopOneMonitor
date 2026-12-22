## Show Desktop on One Monitor [[VERSION]]

### Bug fixes

- **Uninstaller now reliably closes the running app before uninstalling:**
  - `StopRunningApp` now uses `taskkill /IM ShowDesktopOneMonitor.exe /F /T`, falls back to an elevated (`runas`) `taskkill` if access is denied (e.g., when the app is running in administrator mode), and waits briefly so Windows releases the `.exe` file lock before removing files.
- **Minor cleanup:** Explicitly disposed bold `Font` instances in the tray update menu item and update dialog.

### Downloads

- `ShowDesktopOneMonitor-Setup-[[VERSION]].exe` — installer (per-user, no admin needed to install).
- `ShowDesktopOneMonitor-[[VERSION]]-win-x64.zip` — portable version. Extract anywhere and run the exe.

### Notes

- Includes all v2.2.0 and v2.2.1 features and fixes (in-app GitHub updater, Valorant/windowed-fullscreen minimize & restore fixes, Start Menu trigger fixes, and taskbar flash fixes).
- GPL-3.0, same as upstream.
