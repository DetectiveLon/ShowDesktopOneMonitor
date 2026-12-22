using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace FrigoTab {

    [Flags]
    public enum WindowStyles : long {

        Disabled = 0x8000000,
        Visible = 0x10000000,
        Minimize = 0x20000000

    }

    [Flags]
    public enum WindowExStyles : long {

        Transparent = 0x20,
        ToolWindow = 0x80,
        AppWindow = 0x40000,
        Layered = 0x80000,
        NoActivate = 0x8000000

    }

    public struct WindowHandle {

        public static readonly WindowHandle Null = new WindowHandle(IntPtr.Zero);
        public static bool operator == (WindowHandle h1, WindowHandle h2) => h1.handle == h2.handle;
        public static bool operator != (WindowHandle h1, WindowHandle h2) => h1.handle != h2.handle;

        public bool IsValidWindow () => handle != IntPtr.Zero && IsWindow(this);
        public bool IsMinimizedWindow () => IsIconic(this) || GetWindowStyles().HasFlag(WindowStyles.Minimize);
        public bool IsVisibleWindow () => IsWindowVisible(this) || GetWindowStyles().HasFlag(WindowStyles.Visible);

        [DllImport("user32.dll")]
        public static extern WindowHandle GetForegroundWindow ();

        private readonly IntPtr handle;

        public WindowHandle (IntPtr handle) => this.handle = handle;
        public override bool Equals (object? obj) => obj is WindowHandle other && handle == other.handle;
        public override int GetHashCode () => handle.GetHashCode();
        public Screen GetScreen () => Screen.FromHandle(handle);
        public WindowStyles GetWindowStyles () => (WindowStyles) GetWindowLongPtr(this, WindowLong.Style);
        public WindowExStyles GetWindowExStyles () => (WindowExStyles) GetWindowLongPtr(this, WindowLong.ExStyle);
        public void PostMessage (WindowMessages msg, int wParam, int lParam) => PostMessage(this, msg, (IntPtr) wParam, (IntPtr) lParam);
        public IntPtr GetHandle () => this.handle;

        public void SetForeground () {
            if( IsMinimizedWindow() ) {
                ShowWindow(this, ShowWindowCommand.Restore);
            }

            // Attach to the current foreground window's thread briefly so
            // SetForegroundWindow succeeds instead of flashing the taskbar
            // button due to Windows' foreground lock timeout.
            WindowHandle fg = GetForegroundWindow();
            uint fgThread = fg != Null ? GetWindowThreadProcessId(fg, out _) : 0;
            uint currentThread = GetCurrentThreadId();
            if (fgThread != 0 && fgThread != currentThread &&
                AttachThreadInput(currentThread, fgThread, true))
            {
                try
                {
                    SetForegroundWindow(this);
                }
                finally
                {
                    AttachThreadInput(currentThread, fgThread, false);
                }
                return;
            }

            SetForegroundWindow(this);
        }
        public void SetMinimizeWindow ()
        {
            if (IsValidWindow() && IsVisibleWindow() && !IsMinimizedWindow()) {
                // SW_SHOWMINNOACTIVE avoids activating the next window in
                // Z-order (which can jump focus to another monitor or the
                // taskbar/Start menu). ShowWindowAsync also prevents a busy
                // game render thread from stalling our UI thread.
                ShowWindowAsync(this, ShowWindowCommand.ShowMinNoActive);
            }
        }
        public void ForceMinimizeWindow ()
        {
            if (IsValidWindow() && IsVisibleWindow() && !IsMinimizedWindow()) {
                // Borderless/windowed-fullscreen games (e.g., Unreal Engine
                // titles such as Valorant) can ignore SW_SHOWMINNOACTIVE.
                // SW_FORCEMINIMIZE works on windows without WS_MINIMIZEBOX
                // and unresponsive message loops, and never injects keystrokes.
                ShowWindowAsync(this, ShowWindowCommand.ForceMinimize);
            }
        }
        public void SetRestoreWindow ()
        {
            if (IsValidWindow() && IsMinimizedWindow()) {
                // SW_SHOWNOACTIVATE restores both normal and maximized windows
                // without fighting for foreground activation (which causes
                // taskbar buttons to flash orange when restoring multiple apps).
                ShowWindowAsync(this, ShowWindowCommand.ShowNoActivate);
            }
        }

        public string GetClassName () {
            StringBuilder text = new StringBuilder(256);
            GetClassName(this, text, text.Capacity);
            return text.ToString();
        }

        public string GetWindowText () {
            StringBuilder text = new StringBuilder(GetWindowTextLength(this) + 1);
            GetWindowText(this, text, text.Capacity);
            return text.ToString();
        }

        public Rect GetRect () {
            WindowPlacement placement = GetWindowPlacement();
            switch( placement.ShowCmd ) {
                case ShowWindowCommand.ShowNormal:
                case ShowWindowCommand.ShowMinimized:
                    return placement.NormalPosition;
                case ShowWindowCommand.ShowMaximized:
                    GetWindowRect(this, out Rect rect);
                    return rect;
                default:
                    // Hidden or otherwise unusual states used to throw here
                    // and crash the app. Fall back to the current rect.
                    if (GetWindowRect(this, out Rect fallback))
                        return fallback;
                    return placement.NormalPosition;
            }
        }

        private WindowPlacement GetWindowPlacement () {
            WindowPlacement placement = new WindowPlacement();
            placement.Length = Marshal.SizeOf(placement);
            GetWindowPlacement(this, ref placement);
            return placement;
        }

        private struct WindowPlacement {

            public int Length;
            public int Flags;
            public ShowWindowCommand ShowCmd;
            public Point MinPosition;
            public Point MaxPosition;
            public Rect NormalPosition;

        }

        private enum ShowWindowCommand {

            ShowNormal = 1,
            ShowMinimized = 2,
            ShowMaximized = 3,
            ShowNoActivate = 4,
            Minimize = 6,
            ShowMinNoActive = 7,
            Restore = 9,
            ForceMinimize = 11

        }

        private enum WindowLong {

            ExStyle = -20,
            Style = -16

        }

        // Win32 does not support GetWindowLongPtr directly
        private static IntPtr GetWindowLongPtr(WindowHandle hWnd, WindowLong nIndex)
        {
            if (IntPtr.Size == 8)
            {
                return GetWindowLongPtr64(hWnd, nIndex);
            }
            else
            {
                return GetWindowLongPtr32(hWnd, nIndex);
            }
        }

        [DllImport("user32.dll")]
        private static extern int GetWindowTextLength (WindowHandle hWnd);

        [DllImport("user32.dll")]
        private static extern int GetWindowText (WindowHandle hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
        private static extern IntPtr GetWindowLongPtr32 (WindowHandle hWnd, WindowLong nIndex);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        private static extern IntPtr GetWindowLongPtr64(WindowHandle hWnd, WindowLong nIndex);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow (WindowHandle hWnd, ShowWindowCommand nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync (WindowHandle hWnd, ShowWindowCommand nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool IsIconic (WindowHandle hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible (WindowHandle hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName (WindowHandle hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow (WindowHandle hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId (WindowHandle hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput (uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId ();

        [DllImport("user32.dll")]
        private static extern bool PostMessage (WindowHandle hWnd, WindowMessages msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect (WindowHandle hWnd, out Rect rect);

        [DllImport("user32.dll")]
        private static extern bool IsWindow (WindowHandle hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowPlacement (WindowHandle hWnd, ref WindowPlacement lpwndpl);

    }

}
