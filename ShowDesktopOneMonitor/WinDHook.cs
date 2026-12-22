using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ShowDesktopOneMonitor
{
    public enum WinDDecision
    {
        PassThrough,
        TriggerAndSwallow,
        Swallow,
    }

    /// <summary>
    /// Pure decision logic for the Win+D override hook. Kept separate from
    /// the Win32 hook procedure so it can be unit tested.
    ///
    /// The important detail for upstream issue #20: the trigger decision
    /// trusts only the live Win-key state queried with GetAsyncKeyState at
    /// event time, never a remembered "Win is down" flag. Remembered state
    /// went stale when the session was locked with Win+L (the key-up was
    /// delivered on the secure desktop), and plain Shift+D started firing.
    /// </summary>
    public static class WinDHookLogic
    {
        public static WinDDecision OnKeyDown(int vk, bool winDownAsync, bool alreadyTriggered)
        {
            if (vk != WinDHook.VkD)
                return WinDDecision.PassThrough;

            if (!winDownAsync)
                return WinDDecision.PassThrough;

            return alreadyTriggered ? WinDDecision.Swallow : WinDDecision.TriggerAndSwallow;
        }

        public static WinDDecision OnKeyUp(int vk, bool suppressWinUp, bool swallowDUp)
        {
            if (vk == WinDHook.VkLWin || vk == WinDHook.VkRWin)
                return suppressWinUp ? WinDDecision.Swallow : WinDDecision.PassThrough;

            if (vk == WinDHook.VkD)
                return swallowDUp ? WinDDecision.Swallow : WinDDecision.PassThrough;

            return WinDDecision.PassThrough;
        }
    }

    /// <summary>
    /// Optional low-level keyboard hook used only when the user picks
    /// "Win+D" as the shortcut. Win+D cannot be taken over with
    /// RegisterHotKey because it is a reserved shell shortcut, so the
    /// hook watches for D while a Win key is physically down, swallows
    /// that D press (and the following Win key-up, which is what stops
    /// the Start menu from opening), and fires the toggle.
    ///
    /// Install this type on a thread with a message pump (the main UI
    /// thread), as low-level hooks require one.
    /// </summary>
    public sealed class WinDHook : IDisposable
    {
        public const int VkD = 0x44;
        public const int VkX = 0x58;
        public const int VkLWin = 0x5B;
        public const int VkRWin = 0x5C;
        /// <summary>
        /// Unassigned virtual-key code (same default menu mask key as
        /// AutoHotkey's #MenuMaskKey). Sending a down+up pair while Win is
        /// held tells Windows a Win chord occurred so releasing Win will
        /// neither open the Start menu nor leave Win stuck down.
        /// </summary>
        public const ushort VkMenuMask = 0xE8;

        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const int LLKHF_INJECTED = 0x10;
        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        private readonly LowLevelKeyboardProc _proc;
        private IntPtr _hookHandle = IntPtr.Zero;
        private bool _triggeredForPress;
        private bool _suppressWinUp;
        private bool _swallowDUp;

        public event Action? Triggered;

        private readonly Action? _queueToggle;

        public WinDHook(Action? queueToggle = null)
        {
            _queueToggle = queueToggle;
            _proc = HookCallback;
        }

        public bool IsInstalled => _hookHandle != IntPtr.Zero;

        public bool Install()
        {
            if (IsInstalled)
                return true;

            using (Process current = Process.GetCurrentProcess())
            using (ProcessModule? module = current.MainModule)
            {
                string moduleName = module?.FileName ?? string.Empty;
                _hookHandle = SetWindowsHookEx(
                    WH_KEYBOARD_LL, _proc, GetModuleHandle(moduleName), 0);
            }
            return IsInstalled;
        }

        public void Uninstall()
        {
            if (_hookHandle != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookHandle);
                _hookHandle = IntPtr.Zero;
            }
            ResetState();
        }

        /// <summary>
        /// Clears all remembered key state. Called on session unlock,
        /// because key events delivered while the lock screen owns the
        /// desktop can leave stale flags behind (upstream issue #20).
        /// </summary>
        public void ResetState()
        {
            _triggeredForPress = false;
            _suppressWinUp = false;
            _swallowDUp = false;
        }

        public void Dispose() => Uninstall();

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int vk = Marshal.ReadInt32(lParam);
                int flags = Marshal.ReadInt32(lParam, 8);
                bool injected = (flags & LLKHF_INJECTED) != 0;

                int message = wParam.ToInt32();
                bool isDown = message == WM_KEYDOWN || message == WM_SYSKEYDOWN;
                bool isUp = message == WM_KEYUP || message == WM_SYSKEYUP;

                if (!injected && isDown)
                {
                    bool winAsync =
                        (GetAsyncKeyState(VkLWin) & 0x8000) != 0 ||
                        (GetAsyncKeyState(VkRWin) & 0x8000) != 0;

                    WinDDecision decision =
                        WinDHookLogic.OnKeyDown(vk, winAsync, _triggeredForPress);

                    if (decision == WinDDecision.TriggerAndSwallow)
                    {
                        _triggeredForPress = true;
                        _swallowDUp = true;

                        // Send an unassigned menu mask key (0xE8) while Win is
                        // down so releasing Win never triggers the Start menu
                        // and Win itself never gets stuck down. Only fall back
                        // to suppressing Win key-up if SendInput fails.
                        _suppressWinUp = !SendMenuMaskKey();

                        try
                        {
                            // Never run the toggle inside the hook:
                            // enumeration takes longer than Windows'
                            // hook dispatch budget, and a timeout makes
                            // the system bypass the hook. Queue it to the
                            // UI thread and return immediately.
                            if (_queueToggle != null)
                                _queueToggle();
                            else
                                Triggered?.Invoke();
                        }
                        catch { /* never let the hook throw into Windows */ }
                        return (IntPtr)1;
                    }

                    if (decision == WinDDecision.Swallow)
                        return (IntPtr)1;
                }
                else if (!injected && isUp)
                {
                    WinDDecision decision =
                        WinDHookLogic.OnKeyUp(vk, _suppressWinUp, _swallowDUp);

                    if (vk == VkD)
                    {
                        _triggeredForPress = false;
                        _swallowDUp = false;
                    }
                    if (vk == VkLWin || vk == VkRWin)
                        _suppressWinUp = false;

                    if (decision == WinDDecision.Swallow)
                        return (IntPtr)1;
                }
            }

            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        private static bool SendMenuMaskKey()
        {
            var inputs = new INPUT[]
            {
                new INPUT
                {
                    type = INPUT_KEYBOARD,
                    U = new InputUnion
                    {
                        ki = new KEYBDINPUT { wVk = VkMenuMask, wScan = 0, dwFlags = 0, time = 0, dwExtraInfo = IntPtr.Zero },
                    },
                },
                new INPUT
                {
                    type = INPUT_KEYBOARD,
                    U = new InputUnion
                    {
                        ki = new KEYBDINPUT { wVk = VkMenuMask, wScan = 0, dwFlags = KEYEVENTF_KEYUP, time = 0, dwExtraInfo = IntPtr.Zero },
                    },
                },
            };

            uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
            return sent == inputs.Length;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)]
            public MOUSEINPUT mi;
            [FieldOffset(0)]
            public KEYBDINPUT ki;
            [FieldOffset(0)]
            public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(
            int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(
            IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);
    }
}
