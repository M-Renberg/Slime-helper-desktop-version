using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;

namespace SlimeHelper
{
    public class ActivityWatcher : IDisposable
    {
        private readonly DispatcherTimer _timer;
        private DateTime _workStartTime = DateTime.Now;
        private int _streakSeconds = 0;
        private int _lastPepTalkMinute = 0;
        private bool _isCurrentlyAfk = false;
        private int _gitCheckCounter = 0;

        // Phase 2: Contextual awareness (Active Window & CPU load)
        private string? _lastWindowCategory = null;
        private readonly Dictionary<string, DateTime> _lastCategoryReactionAt = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _lastCategoryMessage = new(StringComparer.OrdinalIgnoreCase);
        private ulong _prevIdleTime = 0;
        private ulong _prevKernelTime = 0;
        private ulong _prevUserTime = 0;
        private int _highCpuConsecutiveChecks = 0;
        private DateTime _lastHighCpuReactionAt = DateTime.MinValue;

        public IntPtr LastExternalWindowHandle { get; private set; } = IntPtr.Zero;
        public string LastExternalWindowTitle { get; private set; } = "";
        public string LastExternalProcessName { get; private set; } = "";
        public int CurrentStreakMinutes => _streakSeconds / 60;

        public event Action<string, string>? OnReaction;
        public event Action<string, string, string>? OnActiveWindowSampled;

        /// <summary>
        /// Fired for low-frequency reactions (window switches and hourly breaks) that can optionally be
        /// upgraded with a dynamic AI one-liner: (status, fallbackMessage, triggerKind, category, processName, windowTitle).
        /// Falls back to <see cref="OnReaction"/> when no handler is subscribed.
        /// </summary>
        public event Action<string, string, string, string?, string?, string?>? OnDynamicReactionCandidate;

        /// <summary>
        /// Configured repository path or root repositories directory used by CheckGitStatus.
        /// </summary>
        public string? ActiveRepoPath { get; set; }

        /// <summary>
        /// Optional provider for Phase 4 contextual idle chatter (connected to SlimeBrainManager and Focus Timer).
        /// </summary>
        public Func<DateTime, Random, (string Status, string Message)>? CustomIdleChatterProvider { get; set; }

        private readonly DispatcherTimer _idleTalkTimer;

        private static IntPtr _hookID = IntPtr.Zero;
        private static LowLevelKeyboardProc? _proc;
        private static DateTime _lastKeyboardActivity = DateTime.Now;

        // Instance reference so the static keyboard hook can reach the active watcher
        private static ActivityWatcher? _instance;

        private readonly Random _rng = new();

        public ActivityWatcher()
        {
            _instance = this;
            GlobalWordWatcher.OnGlobalKeyActivity += NotifyKeyboardActivity;

            // Only install a fallback OS hook if GlobalWordWatcher's shared hook is not active
            if (!GlobalWordWatcher.IsHookActive)
            {
                _proc = HookCallback;
                _hookID = SetHook(_proc);
            }

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _timer.Tick += CheckActivity;
            _timer.Start();

            // Randomized 8-12 min cadence so we never waste disk reads every 45s just to be dropped by MainWindow's 10m cooldown
            _idleTalkTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(_rng.Next(8, 13)) };
            _idleTalkTimer.Tick += (s, e) =>
            {
                _idleTalkTimer.Interval = TimeSpan.FromMinutes(_rng.Next(8, 13));
                if (!_isCurrentlyAfk)
                {
                    var (selectedReaction, randomThought) = CustomIdleChatterProvider != null
                        ? CustomIdleChatterProvider(DateTime.Now, _rng)
                        : PickIdleChatter(DateTime.Now, _rng);

                    // Prefix with IDLE_CHAT: so MainWindow enforces the chatter cooldown across all emotions
                    OnReaction?.Invoke($"IDLE_CHAT:{selectedReaction}", randomThought);
                }
            };
            _idleTalkTimer.Start();
        }

        public static (string Status, string Message) PickIdleChatter(DateTime now, Random rng) =>
            SlimeResponses.PickIdleChatter(now, rng);

        private void CheckActivity(object? sender, EventArgs e)
        {
            double inactiveMinutes = (DateTime.Now - _lastKeyboardActivity).TotalMinutes;

            // Enter SLEEP after 6 minutes of inactivity and remain there until input resumes
            if (inactiveMinutes > 6)
            {
                if (!_isCurrentlyAfk)
                {
                    _isCurrentlyAfk = true;
                    _streakSeconds = 0;
                    _lastPepTalkMinute = 0;
                    OnReaction?.Invoke("SLEEP", "Zzz...");
                }
                return;
            }

            // Wake up if previously AFK
            if (_isCurrentlyAfk)
            {
                _isCurrentlyAfk = false;
                OnReaction?.Invoke("IDLE", "Oh, you're back!");
            }

            // Git check every 5 minutes (run asynchronously on a background thread so UI never stalls)
            _gitCheckCounter++;
            if (_gitCheckCounter >= 10)
            {
                _gitCheckCounter = 0;
                _ = Task.Run(CheckGitStatusAsync);
            }

            if ((DateTime.Now - _workStartTime).TotalMinutes >= 55)
            {
                _workStartTime = DateTime.Now;
                string fallbackBreak = SlimeResponses.PickNonRepeating(SlimeResponses.BreakResponses, _rng);
                if (OnDynamicReactionCandidate != null)
                {
                    OnDynamicReactionCandidate.Invoke("BREAK", fallbackBreak, "BREAK", null, null, null);
                }
                else
                {
                    OnReaction?.Invoke("BREAK", fallbackBreak);
                }
                return;
            }

            if (inactiveMinutes < 2)
            {
                _streakSeconds += 30;
                int streakMinutes = _streakSeconds / 60;
                if (streakMinutes >= 15 && streakMinutes % 15 == 0 && streakMinutes != _lastPepTalkMinute)
                {
                    _lastPepTalkMinute = streakMinutes;
                    OnReaction?.Invoke("STREAK", SlimeResponses.PickStreakPepTalk(streakMinutes, _rng));
                }
            }
            else
            {
                _streakSeconds = 0;
                _lastPepTalkMinute = 0;
            }

            // Phase 2: Check CPU load and foreground window context
            if (CheckHighCpuLoad())
            {
                return;
            }

            CheckForegroundWindowContext();
        }

        private bool CheckHighCpuLoad()
        {
            try
            {
                if (!GetSystemTimes(out ulong idle, out ulong kernel, out ulong user))
                    return false;

                if (_prevKernelTime == 0 && _prevUserTime == 0)
                {
                    _prevIdleTime = idle;
                    _prevKernelTime = kernel;
                    _prevUserTime = user;
                    return false;
                }

                ulong idleDelta = idle - _prevIdleTime;
                ulong kernelDelta = kernel - _prevKernelTime;
                ulong userDelta = user - _prevUserTime;
                ulong totalSystem = kernelDelta + userDelta;

                _prevIdleTime = idle;
                _prevKernelTime = kernel;
                _prevUserTime = user;

                if (totalSystem == 0) return false;

                double cpuUsage = 100.0 * (1.0 - ((double)idleDelta / totalSystem));
                if (cpuUsage >= 85.0)
                {
                    _highCpuConsecutiveChecks++;
                    if (_highCpuConsecutiveChecks >= 2 && (DateTime.Now - _lastHighCpuReactionAt).TotalMinutes >= 10)
                    {
                        _highCpuConsecutiveChecks = 0;
                        _lastHighCpuReactionAt = DateTime.Now;
                        var reaction = SlimeResponses.GetContextReaction("HIGH_CPU", _rng);
                        if (reaction.HasValue)
                        {
                            OnReaction?.Invoke(reaction.Value.Status, reaction.Value.Message);
                            return true;
                        }
                    }
                }
                else
                {
                    _highCpuConsecutiveChecks = 0;
                }
            }
            catch { }

            return false;
        }

        private void CheckForegroundWindowContext()
        {
            try
            {
                IntPtr hwnd = GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return;

                var sb = new StringBuilder(256);
                _ = GetWindowText(hwnd, sb, sb.Capacity);
                string windowTitle = sb.ToString();

                _ = GetWindowThreadProcessId(hwnd, out uint pid);
                string processName = "";
                if (pid != 0)
                {
                    try
                    {
                        using var proc = Process.GetProcessById((int)pid);
                        processName = proc.ProcessName;
                    }
                    catch { }
                }

                // Track the most recent active external window (excluding SlimeHelper itself) for 1-click Window Snap & Timeline (#11)
                if (!string.IsNullOrWhiteSpace(processName) &&
                    !processName.Equals("SlimeHelper", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(windowTitle))
                {
                    LastExternalWindowHandle = hwnd;
                    LastExternalWindowTitle = windowTitle;
                    LastExternalProcessName = processName;

                    string sampleCategory = SlimeResponses.ClassifyActiveWindow(processName, windowTitle) ?? "GENERAL";
                    OnActiveWindowSampled?.Invoke(processName, windowTitle, sampleCategory);
                }

                string? category = SlimeResponses.ClassifyActiveWindow(processName, windowTitle);
                if (string.IsNullOrEmpty(category))
                {
                    _lastWindowCategory = null;
                    return;
                }

                // Trigger only when switching into a new category and respecting a 15-minute per-category cooldown
                if (!string.Equals(category, _lastWindowCategory, StringComparison.OrdinalIgnoreCase))
                {
                    _lastWindowCategory = category;
                    var now = DateTime.Now;
                    if (!_lastCategoryReactionAt.TryGetValue(category, out var lastAt) || (now - lastAt).TotalMinutes >= 15)
                    {
                        _lastCategoryReactionAt[category] = now;
                        _lastCategoryMessage.TryGetValue(category, out string? previousMsg);
                        var reaction = SlimeResponses.GetContextReaction(category, _rng, previousMsg);
                        if (reaction.HasValue)
                        {
                            _lastCategoryMessage[category] = reaction.Value.Message;
                            if (OnDynamicReactionCandidate != null)
                            {
                                OnDynamicReactionCandidate.Invoke(
                                    reaction.Value.Status,
                                    reaction.Value.Message,
                                    "WINDOW_CONTEXT",
                                    category,
                                    processName,
                                    windowTitle);
                            }
                            else
                            {
                                OnReaction?.Invoke(reaction.Value.Status, reaction.Value.Message);
                            }
                        }
                    }
                }
            }
            catch { }
        }

        public static string? ResolveGitRepoPath(string? configuredPath)
        {
            static bool IsGitRepo(string dir) =>
                !string.IsNullOrWhiteSpace(dir) &&
                (Directory.Exists(Path.Combine(dir, ".git")) || File.Exists(Path.Combine(dir, ".git")));

            static string? FindGitRootUpwards(string? startDir)
            {
                if (string.IsNullOrWhiteSpace(startDir) || !Directory.Exists(startDir)) return null;
                var dir = new DirectoryInfo(startDir);
                while (dir != null)
                {
                    if (IsGitRepo(dir.FullName)) return dir.FullName;
                    dir = dir.Parent;
                }
                return null;
            }

            if (!string.IsNullOrWhiteSpace(configuredPath) && Directory.Exists(configuredPath))
            {
                string? directRoot = FindGitRootUpwards(configuredPath);
                if (directRoot != null) return directRoot;

                // If configuredPath is a parent folder of multiple repos, pick the most recently modified repo
                try
                {
                    var subRepos = Directory.GetDirectories(configuredPath)
                        .Where(IsGitRepo)
                        .OrderByDescending(d => Directory.GetLastWriteTimeUtc(d))
                        .FirstOrDefault();
                    if (subRepos != null) return subRepos;
                }
                catch { }
            }

            return FindGitRootUpwards(Directory.GetCurrentDirectory());
        }

        private async Task CheckGitStatusAsync()
        {
            try
            {
                string? repoPath = ResolveGitRepoPath(ActiveRepoPath);
                if (string.IsNullOrWhiteSpace(repoPath)) return;

                string statusOutput = await RunGitBoundedAsync(repoPath, "status --porcelain");
                if (!string.IsNullOrWhiteSpace(statusOutput))
                {
                    _ = _timer.Dispatcher.InvokeAsync(() =>
                        OnReaction?.Invoke("DIRTY", SlimeResponses.PickNonRepeating(SlimeResponses.UncommittedResponses, _rng)));
                    return;
                }

                string pushOutput = await RunGitBoundedAsync(repoPath, "log @{u}..HEAD --oneline");
                if (!string.IsNullOrWhiteSpace(pushOutput))
                {
                    _ = _timer.Dispatcher.InvokeAsync(() =>
                        OnReaction?.Invoke("PUSH", SlimeResponses.PickNonRepeating(SlimeResponses.UnpushedResponses, _rng)));
                }
            }
            catch { }
        }

        private static async Task<string> RunGitBoundedAsync(string workingDir, string arguments)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "git",
                    Arguments = arguments,
                    WorkingDirectory = workingDir,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = Process.Start(psi);
                if (process == null) return string.Empty;

                var stdoutTask = process.StandardOutput.ReadToEndAsync();
                var stderrTask = process.StandardError.ReadToEndAsync();

                if (!process.WaitForExit(4000))
                {
                    try { process.Kill(true); } catch { }
                    return string.Empty;
                }

                await Task.WhenAll(stdoutTask, stderrTask);
                return process.ExitCode == 0 ? stdoutTask.Result.Trim() : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        private static IntPtr SetHook(LowLevelKeyboardProc proc)
        {
            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule!)
            {
                return SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(curModule.ModuleName), 0);
            }
        }

        private static void NotifyKeyboardActivity()
        {
            _lastKeyboardActivity = DateTime.Now;
            var inst = _instance;
            if (inst != null && inst._isCurrentlyAfk)
            {
                inst._isCurrentlyAfk = false;
                _ = inst._timer.Dispatcher.InvokeAsync(() => inst.OnReaction?.Invoke("IDLE", "Oh, you're back!"));
            }
        }

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                NotifyKeyboardActivity();
            }
            return CallNextHookEx(_hookID, nCode, wParam, lParam);
        }

        protected bool _disposed = false;

        public void Dispose()
        {
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                GlobalWordWatcher.OnGlobalKeyActivity -= NotifyKeyboardActivity;

                if (disposing)
                {
                    _timer?.Stop();
                    _idleTalkTimer?.Stop();
                }

                if (_hookID != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_hookID);
                    _hookID = IntPtr.Zero;
                }

                _instance = null;
                _disposed = true;
            }
        }

        private const int WH_KEYBOARD_LL = 13;

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemTimes(out ulong lpIdleTime, out ulong lpKernelTime, out ulong lpUserTime);

        [StructLayout(LayoutKind.Sequential)]
        private struct Win32Rect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out Win32Rect lpRect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight, IntPtr hdcSrc, int nXSrc, int nYSrc, int dwRop);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteDC(IntPtr hdc);

        private const int SRCCOPY = 0x00CC0020;
        private const int SM_CXSCREEN = 0;
        private const int SM_CYSCREEN = 1;

        /// <summary>
        /// Refreshes the foreground window check right before capturing, then captures the last active
        /// external window (or the primary screen in physical pixels if no external window bounds are available) as PNG bytes.
        /// </summary>
        public (byte[]? PngBytes, int Width, int Height, string WindowLabel) CaptureLastActiveWindowPng() =>
            CaptureScreenPng(fullScreen: false);

        /// <summary>
        /// Captures either the last active external window or the full primary screen in physical pixels as PNG bytes.
        /// </summary>
        public (byte[]? PngBytes, int Width, int Height, string WindowLabel) CaptureScreenPng(bool fullScreen = false)
        {
            CheckForegroundWindowContext();

            int left = 0;
            int top = 0;
            int physScreenW = GetSystemMetrics(SM_CXSCREEN);
            int physScreenH = GetSystemMetrics(SM_CYSCREEN);
            int width = physScreenW > 0 ? physScreenW : (int)System.Windows.SystemParameters.PrimaryScreenWidth;
            int height = physScreenH > 0 ? physScreenH : (int)System.Windows.SystemParameters.PrimaryScreenHeight;
            string label = "Desktop Screen";

            if (!fullScreen &&
                LastExternalWindowHandle != IntPtr.Zero &&
                !IsIconic(LastExternalWindowHandle) &&
                GetWindowRect(LastExternalWindowHandle, out var rect))
            {
                int w = rect.Right - rect.Left;
                int h = rect.Bottom - rect.Top;
                if (w >= 120 && h >= 80 && w <= 8000 && h <= 8000)
                {
                    left = rect.Left;
                    top = rect.Top;
                    width = w;
                    height = h;
                    label = !string.IsNullOrWhiteSpace(LastExternalWindowTitle)
                        ? LastExternalWindowTitle
                        : LastExternalProcessName;
                }
            }

            if (width <= 0 || height <= 0)
            {
                width = 1920;
                height = 1080;
            }

            IntPtr screenDc = IntPtr.Zero;
            IntPtr memDc = IntPtr.Zero;
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldObj = IntPtr.Zero;

            try
            {
                screenDc = GetDC(IntPtr.Zero);
                memDc = CreateCompatibleDC(screenDc);
                hBitmap = CreateCompatibleBitmap(screenDc, width, height);
                oldObj = SelectObject(memDc, hBitmap);

                BitBlt(memDc, 0, 0, width, height, screenDc, left, top, SRCCOPY);

                var bmpSource = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap,
                    IntPtr.Zero,
                    System.Windows.Int32Rect.Empty,
                    System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                bmpSource.Freeze();

                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmpSource));
                using var ms = new MemoryStream();
                encoder.Save(ms);
                return (ms.ToArray(), width, height, label);
            }
            catch
            {
                return (null, 0, 0, label);
            }
            finally
            {
                if (oldObj != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, oldObj);
                if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
    }
}