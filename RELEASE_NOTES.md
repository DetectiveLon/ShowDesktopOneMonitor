## Show Desktop on One Monitor [[VERSION]]

### New in this release

- **Simple in-app GitHub updater:** checks GitHub Releases on startup (configurable in Settings, plus a manual **Check for updates...** option in the tray menu and Settings). When a newer version is out, a tray notification and a bold **Update to vX.Y.Z...** menu item appear. Clicking **Update now** automatically downloads and installs the matching package (installer for installed copies, portable zip for portable copies) and relaunches the app.

### Bug fixes

- **Windowed-fullscreen games (e.g., Valorant) now minimize to the desktop:**
  - Borderless/windowed-fullscreen top-level windows are now recognized even when owned helper/overlay popups cause the strict Alt+Tab owner-chain check to skip them.
  - Minimizing now uses `ShowWindowAsync(SW_SHOWMINNOACTIVE)` followed by polling with an automatic `SW_FORCEMINIMIZE` fallback for stubborn non-disabled windows that ignore standard minimize requests.
  - Shell desktop/taskbar window classes (`Progman`, `WorkerW`, `Shell_TrayWnd`, `Shell_SecondaryTrayWnd`, etc.) are explicitly excluded from window enumeration so they are never treated as minimizable app windows.
  - `IsMinimizedWindow()` now checks `IsIconic` in addition to `WS_MINIMIZE`.
- **Fixed Windows Start Menu accidentally popping open (especially when using the shortcut on a 2nd monitor):**
  - Removed the synthetic `Alt` (`VK_MENU`) key tap fallback from `FocusDesktop` and the synthetic `keybd_event(0, 0, 0, 0)` call from `SetForeground`.
  - Removed `Shell_TrayWnd` / `Shell_SecondaryTrayWnd` from the desktop-focus fallback list and now require `WorkerW` to host `SHELLDLL_DefView` and be visible.
  - Desktop focus is now only transferred when focus was actually on the toggled monitor, and is deferred until the `Win` key is released so switching foreground to `explorer.exe` cannot trigger the Start menu.
  - In **Win+D** override mode, the hook now sends the unassigned menu mask key (`0xE8`) via `SendInput` instead of relying on swallowing `Win` key-up (falling back to suppressing `Win` key-up only if `SendInput` fails), preventing both Start Menu leaks and stuck `Win` keys.

### Downloads

- `ShowDesktopOneMonitor-Setup-[[VERSION]].exe` — installer (per-user, no admin needed to install).
- `ShowDesktopOneMonitor-[[VERSION]]-win-x64.zip` — portable version. Extract anywhere and run the exe.

### Notes

- If a game runs with administrator rights, enable **"Always run as administrator"** in Settings so Windows allows minimizing it (UIPI otherwise blocks `ShowWindow` from a non-elevated process).
- GPL-3.0, same as upstream. Original project and the FrigoTab window-enumeration core credited in the README.
