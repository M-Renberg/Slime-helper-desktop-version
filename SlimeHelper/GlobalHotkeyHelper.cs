using System;
using System.Runtime.InteropServices;

namespace SlimeHelper
{
    /// <summary>
    /// Parses human-readable global hotkey combinations (e.g. "Win+Alt+V", "Win+Shift+Z", "F13")
    /// into Win32 RegisterHotKey modifier bitmasks and virtual-key codes.
    /// </summary>
    public static class GlobalHotkeyHelper
    {
        public const int WM_HOTKEY = 0x0312;
        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_SHIFT = 0x0004;
        public const uint MOD_WIN = 0x0008;
        public const uint MOD_NOREPEAT = 0x4000;

        public const string DefaultPttHotkey = "Win+Alt+V";

        public static bool TryParse(string? spec, out uint modifiers, out uint virtualKey)
        {
            modifiers = 0;
            virtualKey = 0;

            string raw = string.IsNullOrWhiteSpace(spec) ? DefaultPttHotkey : spec.Trim();
            var parts = raw.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0) return false;

            foreach (string part in parts)
            {
                string upper = part.ToUpperInvariant();
                switch (upper)
                {
                    case "ALT":
                        modifiers |= MOD_ALT;
                        continue;
                    case "CTRL":
                    case "CONTROL":
                        modifiers |= MOD_CONTROL;
                        continue;
                    case "SHIFT":
                        modifiers |= MOD_SHIFT;
                        continue;
                    case "WIN":
                    case "WINDOWS":
                    case "SUPER":
                        modifiers |= MOD_WIN;
                        continue;
                }

                if (virtualKey != 0) return false; // More than one non-modifier key

                if (upper.Length == 1 && upper[0] is >= 'A' and <= 'Z')
                {
                    virtualKey = upper[0];
                }
                else if (upper.Length == 1 && upper[0] is >= '0' and <= '9')
                {
                    virtualKey = upper[0];
                }
                else if (upper == "SPACE")
                {
                    virtualKey = 0x20;
                }
                else if (upper.StartsWith('F') && int.TryParse(upper[1..], out int fNum) && fNum is >= 1 and <= 24)
                {
                    virtualKey = (uint)(0x70 + (fNum - 1));
                }
                else
                {
                    return false;
                }
            }

            if (virtualKey == 0) return false;

            // Require at least one modifier for normal typing keys so we never hijack bare A-Z / 0-9 / Space / F1-F12 globally.
            // Extended function keys F13-F24 (0x7C..0x87) are safe without a modifier.
            bool isExtendedFKey = virtualKey is >= 0x7C and <= 0x87;
            if (modifiers == 0 && !isExtendedFKey) return false;

            return true;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    }
}
