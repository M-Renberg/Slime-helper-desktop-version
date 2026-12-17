using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;

namespace SlimeHelper
{
    public sealed record DesktopCapturedContext(
        string ProcessName,
        string WindowTitle,
        string SelectedText,
        bool IsSensitiveBlocked = false)
    {
        public bool HasSelection => !string.IsNullOrWhiteSpace(SelectedText);
        public bool HasWindowInfo => !string.IsNullOrWhiteSpace(ProcessName) || !string.IsNullOrWhiteSpace(WindowTitle);
        public int SelectionLineCount => HasSelection
            ? SelectedText.Split('\n').Length
            : 0;
    }

    /// <summary>
    /// Captures the foreground window metadata and any currently selected text before QuickBarWindow steals focus.
    /// Uses Windows UI Automation TextPattern first (non-invasive), with a safe clipboard-preserving Ctrl+C fallback
    /// for Electron, VS Code, browsers, and terminals. Respects ActivityTimelineService Privacy Guard exclusions.
    /// </summary>
    public static class DesktopContextCapture
    {
        private const int MaxSelectedChars = 4000;

        private static readonly HashSet<string> TerminalProcessNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "windowsterminal", "cmd", "powershell", "pwsh", "conhost",
            "mintty", "alacritty", "wezterm-gui", "wsl", "ubuntu", "debian"
        };

        /// <summary>
        /// Returns true when the foreground process is a terminal/shell where sending synthetic Ctrl+C
        /// would emit SIGINT and potentially terminate a running dev server or build.
        /// </summary>
        public static bool IsTerminalProcess(string? processName) =>
            !string.IsNullOrWhiteSpace(processName) && TerminalProcessNames.Contains(processName.Trim());

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const ushort VK_CONTROL = 0x11;
        private const ushort VK_MENU = 0x12; // Alt
        private const ushort VK_SHIFT = 0x10;
        private const ushort VK_C = 0x43;

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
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

        /// <summary>
        /// Captures the active foreground window and selected text on the STA UI thread.
        /// Must be called BEFORE showing QuickBarWindow so the target app still holds focus.
        /// </summary>
        public static async Task<DesktopCapturedContext> CaptureForegroundAsync(string? customExclusions = null)
        {
            string processName = "";
            string windowTitle = "";

            try
            {
                IntPtr hwnd = GetForegroundWindow();
                if (hwnd != IntPtr.Zero)
                {
                    var sb = new StringBuilder(512);
                    GetWindowText(hwnd, sb, sb.Capacity);
                    windowTitle = sb.ToString().Trim();

                    GetWindowThreadProcessId(hwnd, out uint pid);
                    if (pid != 0)
                    {
                        using var proc = Process.GetProcessById((int)pid);
                        processName = proc.ProcessName;
                    }
                }
            }
            catch { }

            if (string.Equals(processName, "SlimeHelper", StringComparison.OrdinalIgnoreCase))
            {
                return new DesktopCapturedContext("", "", "", IsSensitiveBlocked: false);
            }

            if (ActivityTimelineService.IsBlocked(processName, windowTitle, customExclusions))
            {
                return new DesktopCapturedContext(processName, "", "", IsSensitiveBlocked: true);
            }

            // 1. Primary (non-invasive): Windows UI Automation TextPattern
            string selected = TryReadSelectionViaUiAutomation();

            // 2. Universal fallback (VS Code, browsers, editors): preserve clipboard -> Ctrl+C -> restore clipboard.
            // Never send synthetic Ctrl+C into terminals (would send SIGINT to running builds/servers).
            if (string.IsNullOrWhiteSpace(selected) && !IsTerminalProcess(processName))
            {
                selected = await TryReadSelectionViaClipboardAsync();
            }

            if (!string.IsNullOrWhiteSpace(selected))
            {
                selected = ActivityTimelineService.RedactSecrets(selected).Trim();
                if (selected.Length > MaxSelectedChars)
                {
                    selected = selected[..MaxSelectedChars] + "\n...[truncated]";
                }
            }

            string safeTitle = ActivityTimelineService.RedactSecrets(windowTitle).Trim();
            return new DesktopCapturedContext(processName, safeTitle, selected ?? "", IsSensitiveBlocked: false);
        }

        private static string TryReadSelectionViaUiAutomation()
        {
            try
            {
                var focused = AutomationElement.FocusedElement;
                if (focused == null) return "";

                if (focused.TryGetCurrentPattern(TextPattern.Pattern, out object patternObj) &&
                    patternObj is TextPattern textPattern)
                {
                    var ranges = textPattern.GetSelection();
                    if (ranges != null && ranges.Length > 0)
                    {
                        string text = ranges[0].GetText(MaxSelectedChars);
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            return text;
                        }
                    }
                }
            }
            catch { }
            return "";
        }

        private static async Task<string> TryReadSelectionViaClipboardAsync()
        {
            bool hadPreviousText = false;
            string previousText = "";
            string sentinel = $"__SLIME_CAPTURE_{Guid.NewGuid():N}__";

            try
            {
                // Preserve non-text clipboard items (screenshots, copied files) — never overwrite or clear them
                if (!Clipboard.ContainsText() &&
                    (Clipboard.ContainsImage() || Clipboard.ContainsFileDropList()))
                {
                    return "";
                }

                if (Clipboard.ContainsText())
                {
                    hadPreviousText = true;
                    previousText = Clipboard.GetText();
                }

                Clipboard.SetText(sentinel);
                SendCtrlC();
                await Task.Delay(70);

                string captured = Clipboard.ContainsText() ? Clipboard.GetText() : "";
                if (string.Equals(captured, sentinel, StringComparison.Ordinal))
                {
                    captured = "";
                }

                // Restore previous clipboard text so the user's clipboard is preserved
                try
                {
                    if (hadPreviousText) Clipboard.SetText(previousText);
                    else Clipboard.Clear();
                }
                catch { }

                return captured;
            }
            catch
            {
                return "";
            }
        }

        private static void SendCtrlC()
        {
            // Release Alt/Shift first in case Alt+Space is still physically held down
            var inputs = new[]
            {
                KeyEvent(VK_MENU, keyUp: true),
                KeyEvent(VK_SHIFT, keyUp: true),
                KeyEvent(VK_CONTROL, keyUp: false),
                KeyEvent(VK_C, keyUp: false),
                KeyEvent(VK_C, keyUp: true),
                KeyEvent(VK_CONTROL, keyUp: true)
            };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }

        private static INPUT KeyEvent(ushort vk, bool keyUp) => new()
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    dwFlags = keyUp ? KEYEVENTF_KEYUP : 0
                }
            }
        };

        /// <summary>
        /// Formats a compact, user-friendly context chip label for QuickBarWindow.
        /// </summary>
        public static string FormatContextChip(DesktopCapturedContext? ctx)
        {
            if (ctx == null || !ctx.HasWindowInfo) return "";
            if (ctx.IsSensitiveBlocked) return "🔒 Privacy Guard active — selection not captured";

            string app = string.IsNullOrWhiteSpace(ctx.ProcessName) ? "Active window" : $"{ctx.ProcessName}.exe";
            if (ctx.HasSelection)
            {
                int lines = ctx.SelectionLineCount;
                string unit = lines == 1 ? "line" : "lines";
                return $"📎 {lines} {unit} selected from {app}";
            }

            if (!string.IsNullOrWhiteSpace(ctx.WindowTitle))
            {
                string shortTitle = ctx.WindowTitle.Length > 48
                    ? ctx.WindowTitle[..48] + "…"
                    : ctx.WindowTitle;
                return $"🪟 {app} — {shortTitle}";
            }

            return $"🪟 {app}";
        }

        /// <summary>
        /// Builds the final prompt sent to Slime when a Quick Bar query includes captured desktop context.
        /// </summary>
        public static string BuildAugmentedPrompt(string userInput, DesktopCapturedContext? ctx)
        {
            string trimmed = (userInput ?? "").Trim();
            if (ctx == null || ctx.IsSensitiveBlocked || (!ctx.HasSelection && !ctx.HasWindowInfo))
            {
                return trimmed;
            }

            var sb = new StringBuilder();
            sb.AppendLine(trimmed);
            sb.AppendLine();
            sb.AppendLine("[Context-on-Cursor]");
            if (!string.IsNullOrWhiteSpace(ctx.ProcessName))
                sb.AppendLine($"Active App: {ctx.ProcessName}.exe");
            if (!string.IsNullOrWhiteSpace(ctx.WindowTitle))
                sb.AppendLine($"Window Title: {ctx.WindowTitle}");
            if (ctx.HasSelection)
            {
                sb.AppendLine("Selected Text:");
                sb.AppendLine("```");
                sb.AppendLine(ctx.SelectedText);
                sb.AppendLine("```");
            }

            return sb.ToString().TrimEnd();
        }
    }
}
