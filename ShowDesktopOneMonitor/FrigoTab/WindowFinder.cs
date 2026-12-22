using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace FrigoTab
{
    public enum WindowTypeClass
    {
        Hidden,
        AppWindow,
        ToolWindow,
    }

    /// <summary>
    /// Pure classification decision, extracted so it can be unit tested
    /// without real HWNDs.
    ///
    /// Upstream issue #21 ("Does not actually show the desktop" when a
    /// window has an open prompt): a modal dialog disables its owner
    /// window (WS_DISABLED). The old classifier returned Hidden for every
    /// disabled window, so owners with an open prompt were never
    /// enumerated, never minimized, and the desktop never showed. A
    /// disabled window that owns a visible popup is treated as an app
    /// window again. Truly disabled windows with no popup stay hidden.
    /// </summary>
    public static class WindowClassifier
    {
        public static WindowTypeClass Classify(
            bool cloaked,
            bool disabled,
            bool visible,
            bool noActivate,
            bool appWindowStyle,
            bool toolWindowStyle,
            bool hasVisiblePopup,
            bool isAltTab,
            bool isShellWindow = false,
            bool isBorderlessFullscreen = false)
        {
            if (isShellWindow || cloaked || !visible || noActivate)
                return WindowTypeClass.Hidden;

            if (disabled && !hasVisiblePopup)
                return WindowTypeClass.Hidden;

            if (disabled && hasVisiblePopup)
                return WindowTypeClass.AppWindow;

            if (appWindowStyle)
                return WindowTypeClass.AppWindow;

            if (toolWindowStyle)
                return WindowTypeClass.ToolWindow;

            if (isAltTab)
                return WindowTypeClass.AppWindow;

            // Borderless/windowed-fullscreen games (e.g., Unreal Engine games
            // such as Valorant) can own helper/overlay popups that cause the
            // strict Alt+Tab owner-chain check to return false, leaving them
            // unminimized underneath everything else like a second desktop.
            if (isBorderlessFullscreen)
                return WindowTypeClass.AppWindow;

            return WindowTypeClass.Hidden;
        }

        private static readonly HashSet<string> ShellWindowClasses =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Progman",
                "WorkerW",
                "Shell_TrayWnd",
                "Shell_SecondaryTrayWnd",
                "Shell_InputSwitchTopLevelWindow",
                "Windows.UI.Core.CoreWindow",
                "TopLevelWindowForOverflowXamlIsland",
                "XamlExplorerHostIslandWindow",
                "NotifyIconOverflowWindow",
                "DV2ControlHost",
                "TaskListThumbnailWnd",
                "MultitaskingViewFrame",
                "ForegroundStaging",
                "EdgeUiInputTopWndClass",
                "EdgeUiInputWndClass",
            };

        public static bool IsShellWindowClass(string? className)
        {
            return !string.IsNullOrEmpty(className) && ShellWindowClasses.Contains(className);
        }
    }

    public class WindowFinder
    {
        public readonly IList<WindowHandle> Windows = new List<WindowHandle>();
        public readonly IList<WindowHandle> ToolWindows = new List<WindowHandle>();

        public WindowFinder() => EnumWindows(EnumWindowCallback, IntPtr.Zero);

        private bool EnumWindowCallback(WindowHandle handle, IntPtr lParam)
        {
            switch (GetWindowType(handle))
            {
                case WindowTypeClass.AppWindow:
                    Windows.Add(handle);
                    break;
                case WindowTypeClass.ToolWindow:
                    ToolWindows.Add(handle);
                    break;
                case WindowTypeClass.Hidden:
                    break;
            }
            return true;
        }

        private enum WindowAttribute
        {
            Cloaked = 0xe,
        }

        private delegate bool EnumWindowsProc(WindowHandle handle, IntPtr lParam);

        private static WindowTypeClass GetWindowType(WindowHandle handle)
        {
            if (IsCloaked(handle))
                return WindowTypeClass.Hidden;

            if (!IsWindowVisible(handle))
                return WindowTypeClass.Hidden;

            string className = handle.GetClassName();
            if (WindowClassifier.IsShellWindowClass(className))
                return WindowTypeClass.Hidden;

            WindowStyles style = handle.GetWindowStyles();
            WindowExStyles ex = handle.GetWindowExStyles();

            bool disabled = style.HasFlag(WindowStyles.Disabled);
            bool hasVisiblePopup = HasVisiblePopup(handle);
            bool isAltTab = false;
            bool isBorderlessFullscreen = false;

            // Only walk the owner chain when the cheap style flags do not
            // already decide the result.
            bool stylesDecide =
                ex.HasFlag(WindowExStyles.AppWindow) ||
                ex.HasFlag(WindowExStyles.ToolWindow) ||
                (disabled && !hasVisiblePopup);
            if (!stylesDecide)
            {
                isAltTab = IsAltTabWindow(handle);
                if (!isAltTab && !ex.HasFlag(WindowExStyles.NoActivate))
                {
                    isBorderlessFullscreen = IsBorderlessFullscreenWindow(handle);
                }
            }

            return WindowClassifier.Classify(
                cloaked: false,
                disabled: disabled,
                visible: true,
                noActivate: ex.HasFlag(WindowExStyles.NoActivate),
                appWindowStyle: ex.HasFlag(WindowExStyles.AppWindow),
                toolWindowStyle: ex.HasFlag(WindowExStyles.ToolWindow),
                hasVisiblePopup: hasVisiblePopup,
                isAltTab: isAltTab,
                isShellWindow: false,
                isBorderlessFullscreen: isBorderlessFullscreen);
        }

        private static bool IsBorderlessFullscreenWindow(WindowHandle handle)
        {
            // Only consider unowned top-level windows (or root windows) so we
            // don't accidentally treat an owned overlay as a game window.
            if (GetWindow(handle, 4 /* GW_OWNER */) != IntPtr.Zero)
                return false;

            // Must be able to be minimized/shown normally; skip tiny/invisible
            // tool windows. Check whether the window covers almost the whole
            // monitor it belongs to.
            if (!GetWindowRect(handle, out RawRect rect))
                return false;

            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0)
                return false;

            System.Drawing.Rectangle screenBounds = handle.GetScreen().Bounds;
            return width >= screenBounds.Width - 2 && height >= screenBounds.Height - 2;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RawRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private static bool HasVisiblePopup(WindowHandle handle)
        {
            const uint GW_ENABLEDPOPUP = 2;
            IntPtr popup = GetWindow(handle, GW_ENABLEDPOPUP);
            return popup != IntPtr.Zero
                && popup != handle.GetHandle()
                && IsWindowVisible(new WindowHandle(popup));
        }

        private static bool IsCloaked(WindowHandle window)
        {
            // Native BOOL is 4 bytes. The old code passed
            // Marshal.SizeOf(typeof(bool)) (1 in .NET), so DWM returned
            // E_INVALIDARG and this check silently always said false,
            // letting windows on other virtual desktops through.
            int cloaked = 0;
            int result = DwmGetWindowAttribute(
                window, WindowAttribute.Cloaked, out cloaked, sizeof(int));
            return result == 0 && cloaked != 0;
        }

        private static bool IsAltTabWindow(WindowHandle hwnd) => GetLastActiveVisiblePopup(GetAncestor(hwnd, 3)) == hwnd;

        private static WindowHandle GetLastActiveVisiblePopup(WindowHandle root)
        {
            WindowHandle hwndWalk = WindowHandle.Null;
            WindowHandle hwndTry = root;
            while (hwndWalk != hwndTry)
            {
                hwndWalk = hwndTry;
                hwndTry = GetLastActivePopup(hwndWalk);
                if (IsWindowVisible(hwndTry))
                {
                    return hwndTry;
                }
            }
            return WindowHandle.Null;
        }

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc enumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern WindowHandle GetAncestor(WindowHandle hWnd, int gaFlags);

        [DllImport("user32.dll")]
        private static extern WindowHandle GetLastActivePopup(WindowHandle hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(WindowHandle hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(WindowHandle hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(WindowHandle hWnd, out RawRect lpRect);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(WindowHandle hWnd, WindowAttribute dwAttribute, out int pvAttribute, int cbAttribute);
    }
}
