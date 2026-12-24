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
        /// <summary>
        /// Inject the unassigned menu mask key (0xE8) while a Win key is still
        /// logically down, then pass this Win key-up through to Windows.
        /// </summary>
        InjectMenuMask,
    }

    /// <summary>
    /// Mutable key state for the Win+D override hook, kept separate from
    /// Win32 so transitions can be unit tested. Win key state is tracked per
    /// side (LWin / RWin) because releasing one Win key must never clear the
    /// mask pending for the other still-held side.
    /// </summary>
    public sealed class WinDHookState
    {
        public bool LeftWinDown { get; internal set; }
        public bool RightWinDown { get; internal set; }
        public bool LeftWinNeedsMask { get; internal set; }
        public bool RightWinNeedsMask { get; internal set; }
        public bool DDown { get; internal set; }
        public bool SwallowDUp { get; internal set; }

        public void Reset()
        {
            LeftWinDown = false;
            RightWinDown = false;
            LeftWinNeedsMask = false;
            RightWinNeedsMask = false;
            DDown = false;
            SwallowDUp = false;
        }
    }

    /// <summary>
    /// Pure decision logic for the Win+D override hook.
    ///
    /// Two rules drive the state transitions:
    /// 1. Triggering trusts only the live Win-key state queried with
    ///    GetAsyncKeyState at event time, never remembered "Win is down"
    ///    state (upstream issue #20: Win+L lock/unlock went stale and plain
    ///    Shift+D started firing).
    /// 2. Physical Win key-down and key-up are NEVER swallowed. Swallowing
    ///    the Win key-up left foreground apps with Win stuck as a modifier,
    ///    turning Ctrl+C into Win+Ctrl+C and breaking Alt+Tab (upstream
    ///    issue #18). Instead, a 0xE8 menu mask key is injected right before
    ///    the Win key-up is passed through, so Windows treats the chord as
    ///    used and does not open the Start menu.
    /// </summary>
    public static class WinDHookLogic
    {
        public static WinDDecision OnKeyDown(
            WinDHookState state, int vk,
            bool leftWinAsync, bool rightWinAsync, bool repeat = false)
        {
            if (state == null)
                throw new ArgumentNullException(nameof(state));

            // Live async state is authoritative. If neither Win key is down,
            // any remembered Win state is stale and must not arm masking.
            if (!leftWinAsync && !rightWinAsync)
            {
                state.LeftWinDown = false;
                state.RightWinDown = false;
                state.LeftWinNeedsMask = false;
                state.RightWinNeedsMask = false;
            }

            if (vk == WinDHook.VkLWin)
            {
                state.LeftWinDown = true;
                if (state.SwallowDUp)
                    state.LeftWinNeedsMask = true;
                return WinDDecision.PassThrough;
            }

            if (vk == WinDHook.VkRWin)
            {
                state.RightWinDown = true;
                if (state.SwallowDUp)
                    state.RightWinNeedsMask = true;
                return WinDDecision.PassThrough;
            }

            if (vk != WinDHook.VkD)
                return WinDDecision.PassThrough;

            // Auto-repeat (or another D key-down while D is still held) must
            // never retrigger the toggle, and a D we swallowed must stay
            // swallowed until its key-up so apps never see an orphan D up.
            if (state.DDown || repeat)
            {
                state.DDown = true;
                return state.SwallowDUp ? WinDDecision.Swallow : WinDDecision.PassThrough;
            }

            state.DDown = true;
            if (!leftWinAsync && !rightWinAsync)
                return WinDDecision.PassThrough;

            if (leftWinAsync)
            {
                state.LeftWinDown = true;
                state.LeftWinNeedsMask = true;
            }
            if (rightWinAsync)
            {
                state.RightWinDown = true;
                state.RightWinNeedsMask = true;
            }
            state.SwallowDUp = true;
            return WinDDecision.TriggerAndSwallow;
        }

        public static WinDDecision OnKeyUp(WinDHookState state, int vk)
        {
            if (state == null)
                throw new ArgumentNullException(nameof(state));

            if (vk == WinDHook.VkLWin)
            {
                state.LeftWinDown = false;
                bool needsMask = state.LeftWinNeedsMask;
                state.LeftWinNeedsMask = false;
                return needsMask ? WinDDecision.InjectMenuMask : WinDDecision.PassThrough;
            }

            if (vk == WinDHook.VkRWin)
            {
                state.RightWinDown = false;
                bool needsMask = state.RightWinNeedsMask;
                state.RightWinNeedsMask = false;
                return needsMask ? WinDDecision.InjectMenuMask : WinDDecision.PassThrough;
            }

            if (vk == WinDHook.VkD)
            {
                state.DDown = false;
                bool swallow = state.SwallowDUp;
                state.SwallowDUp = false;
                if (swallow)
                {
                    // If D was released before Win, the held Win keys still
                    // need a menu mask on their upcoming key-up.
                    if (state.LeftWinDown)
                        state.LeftWinNeedsMask = true;
                    if (state.RightWinDown)
                        state.RightWinNeedsMask = true;
                }
                return swallow ? WinDDecision.Swallow : WinDDecision.PassThrough;
            }

            return WinDDecision.PassThrough;
        }
    }

    /// <summary>
    /// Optional low-level keyboard hook used only when the user picks
    /// "Win+D" as the shortcut. Win+D cannot be taken over with
    /// RegisterHotKey because it is a reserved shell shortcut, so the
    /// hook watches for D while a Win key is physically down, swallows
    /// that D press, injects an unassigned menu mask key (0xE8) before
    /// releasing Win so the Start menu stays closed, and queues the toggle.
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
        private const int LLKHF_REPEAT = 0x40;
        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        private readonly LowLevelKeyboardProc _proc;
        private readonly WinDHookState _state = new WinDHookState();
        private IntPtr _hookHandle = IntPtr.Zero;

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
        public void ResetState() => _state.Reset();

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

                // Injected events (including our own 0xE8 mask) always pass
                // through untouched.
                if (!injected && isDown)
                {
                    bool leftAsync = (GetAsyncKeyState(VkLWin) & 0x8000) != 0;
                    bool rightAsync = (GetAsyncKeyState(VkRWin) & 0x8000) != 0;
                    bool repeat = (flags & LLKHF_REPEAT) != 0;

                    WinDDecision decision =
                        WinDHookLogic.OnKeyDown(_state, vk, leftAsync, rightAsync, repeat);

                    if (decision == WinDDecision.TriggerAndSwallow)
                    {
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
                    WinDDecision decision = WinDHookLogic.OnKeyUp(_state, vk);

                    if (decision == WinDDecision.InjectMenuMask)
                    {
                        // Send 0xE8 down+up while this Win key is still
                        // logically down and before CallNextHookEx passes
                        // the Win key-up along. Windows sees an intervening
                        // key in the Win chord and does not open Start.
                        // Never swallow the Win key-up: apps need the paired
                        // up event to release their Win modifier state.
                        // Note: on an elevated foreground window, SendInput
                        // from a non-elevated process can be blocked by UIPI;
                        // in that case Windows may still open Start, but
                        // swallowing Win-up would be worse (stuck Win key).
                        SendMenuMaskKey();
                    }
                    else if (decision == WinDDecision.Swallow)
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
