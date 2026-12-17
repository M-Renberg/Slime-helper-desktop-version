using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SlimeHelper
{
    /// <summary>
    /// Lightweight, zero-dependency Win32 WH_MOUSE_LL listener for side mouse buttons
    /// (Mouse 5 / Forward = XBUTTON2, Mouse 4 / Back = XBUTTON1) to trigger global Push-to-Talk.
    /// Swallows the matched XBUTTON press/release so browsers and IDEs do not navigate forward/back.
    /// </summary>
    public sealed class GlobalMousePttWatcher : IDisposable
    {
        public const ushort XButtonNone = 0;
        public const ushort XButton1Back = 0x0001;
        public const ushort XButton2Forward = 0x0002;

        private const int WH_MOUSE_LL = 14;
        private const int WM_XBUTTONDOWN = 0x020B;
        private const int WM_XBUTTONUP = 0x020C;

        private const int MinReleaseToPressMs = 80;

        private IntPtr _hookId = IntPtr.Zero;
        private LowLevelMouseProc? _proc;
        private volatile int _targetXButton = XButtonNone;
        private volatile bool _isHeld;
        private DateTime _lastReleaseUtc = DateTime.MinValue;

        public event Action? OnPushToTalkPressed;
        public event Action? OnPushToTalkReleased;

        public bool IsActive => _hookId != IntPtr.Zero && _targetXButton != XButtonNone;
        public bool IsHeld => _isHeld;

        public static ushort ParseMouseButton(string? setting)
        {
            string s = (setting ?? "").Trim().ToLowerInvariant();
            return s switch
            {
                "mouse5" or "forward" or "xbutton2" => XButton2Forward,
                "mouse4" or "back" or "xbutton1" => XButton1Back,
                _ => XButtonNone
            };
        }

        public static string FormatButtonLabel(string? setting) => ParseMouseButton(setting) switch
        {
            XButton2Forward => "Mouse 5 (Forward)",
            XButton1Back => "Mouse 4 (Back)",
            _ => ""
        };

        public static bool MatchesXButton(uint mouseData, ushort targetXButton)
        {
            if (targetXButton == XButtonNone) return false;
            ushort xButton = (ushort)((mouseData >> 16) & 0xFFFF);
            return xButton == targetXButton;
        }

        public void Configure(string? mouseButtonSetting)
        {
            ushort target = ParseMouseButton(mouseButtonSetting);
            bool targetChanged = _targetXButton != target;
            _targetXButton = target;

            if (targetChanged && _isHeld)
            {
                _isHeld = false;
                OnPushToTalkReleased?.Invoke();
            }

            if (target == XButtonNone)
            {
                UninstallHook();
                return;
            }

            if (_hookId == IntPtr.Zero)
            {
                InstallHook();
            }
        }

        private void InstallHook()
        {
            _proc = HookCallback;
            using var curProcess = Process.GetCurrentProcess();
            using var curModule = curProcess.MainModule!;
            _hookId = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(curModule.ModuleName), 0);
        }

        private void UninstallHook()
        {
            if (_hookId != IntPtr.Zero)
            {
                try { UnhookWindowsHookEx(_hookId); } catch { }
                _hookId = IntPtr.Zero;
            }
            _isHeld = false;
            _proc = null;
        }

        public void ProcessButtonTransition(bool isDown, DateTime utcNow, out bool pressed, out bool released)
        {
            pressed = false;
            released = false;

            if (isDown)
            {
                if (!_isHeld && (utcNow - _lastReleaseUtc).TotalMilliseconds >= MinReleaseToPressMs)
                {
                    _isHeld = true;
                    pressed = true;
                }
            }
            else if (_isHeld)
            {
                _isHeld = false;
                _lastReleaseUtc = utcNow;
                released = true;
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_XBUTTONDOWN || msg == WM_XBUTTONUP)
                {
                    ushort target = (ushort)_targetXButton;
                    if (target != XButtonNone)
                    {
                        var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                        if (MatchesXButton(info.mouseData, target))
                        {
                            ProcessButtonTransition(msg == WM_XBUTTONDOWN, DateTime.UtcNow, out bool pressed, out bool released);
                            if (pressed)
                            {
                                OnPushToTalkPressed?.Invoke();
                            }
                            else if (released)
                            {
                                OnPushToTalkReleased?.Invoke();
                            }

                            // Swallow both DOWN and UP so browsers/IDEs do not navigate forward/back
                            return new IntPtr(1);
                        }
                    }
                }
            }

            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            _targetXButton = XButtonNone;
            UninstallHook();
        }

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string? lpModuleName);
    }
}
