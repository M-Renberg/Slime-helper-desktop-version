using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Text.RegularExpressions;


namespace SlimeHelper
{
    public partial class MainWindow : Window
    {
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        private readonly string statusFilePath;
        private readonly DispatcherTimer checkTimer;

        // Den globala timern som ser till att pratbubblor aldrig krockar!
        private DispatcherTimer? _interactionTimer;

        private bool isInteracting;
        private readonly Random rng = new();
        private string lastStatus = "";
        private double currentVolume = 0.5;
        private readonly MediaPlayer mediaPlayer = new();
        private Point startWindowPos;
        private string currentSkin = "Default";
        private SlimeSkinDescriptor? _activeSkin;
        private string settingsPath => SlimeSettings.ResolveSettingsPath();

        private readonly ActivityWatcher _activityWatcher = new();
        private readonly CodeWatcherService _codeWatcher = new();
        private readonly GlobalWordWatcher _wordWatcher = new();
        private FileSystemWatcher? _cliCommandWatcher;

        private bool _isAfkSleeping = false;
        private bool _isAiBusy = false;
        private bool _isTranscribingVoice = false;
        private bool _isMouseHoldRecording = false;
        private DateTime _mouseHoldStartedUtc = DateTime.MinValue;
        private CancellationTokenSource? _activeRequestCts;
        private CancellationTokenSource? _voiceSttCts;

        public bool IsAiBusy => _isAiBusy;
        public bool IsTranscribingVoice => _isTranscribingVoice;
        public string CurrentAiStatusText => SpeechText?.Text ?? "Hmm... let me think...";

        // Animation State Machine variabler
        private CancellationTokenSource? _animationCts;
        private readonly Dictionary<string, AnimationProfile> _animationProfiles = [];
        private string _currentPlayingState = "";
        private DateTime _lastRandomChatter = DateTime.MinValue;
        private bool _isAsleep = false;
        private readonly CalendarWatcher _calendarWatcher = new();
        private DispatcherTimer? _calendarTimer;
        private DateTime _lastReminderCheckAt = DateTime.MinValue;
        private DateTime _lastScheduledTaskCheckAt = DateTime.MinValue;
        private string _activeRequestSource = "App";
        private string _activeDiscordChannelId = "";

        // GitHub Watcher
        private readonly GitHubWatcher _gitHubWatcher = new();
        private GitHubWorkflowRun? _lastFailedRun;
        private string? _lastFailedLogSnippet;

        public GitHubWatcher GitHubWatcher => _gitHubWatcher;

        // Slack Watcher
        private readonly SlackWatcher _slackWatcher = new();
        private readonly McpClientService _mcpClient = new();
        public McpClientService McpClient => _mcpClient;
        private readonly SlimeAgentRunner _agentRunner = new();
        private readonly ThreadCompactionService _compactionService = new();
        private readonly UsageTrackerService _usageTracker = new();
        public UsageTrackerService UsageTracker => _usageTracker;
        private readonly SlimeDatabase _database = new();
        private readonly HybridRagIndexService _ragIndex;
        public HybridRagIndexService RagIndex => _ragIndex;
        private readonly ActivityTimelineService _timelineService;
        public ActivityTimelineService TimelineService => _timelineService;
        private readonly GmailService _gmailService = new();
        public GmailService GmailService => _gmailService;
        private readonly WindowsOcrService _ocrService = new();
        private readonly SemaphoreSlim _ocrLock = new(1, 1);
        private DateTime _lastOcrRunAt = DateTime.MinValue;
        private string _lastOcrWindowKey = "";
        private readonly AutomationRuleEngine _ruleEngine = new();
        public AutomationRuleEngine RuleEngine => _ruleEngine;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<SlimeMemoryMessage>> _pendingCompactionBuffers = new(StringComparer.OrdinalIgnoreCase);
        private readonly SemaphoreSlim _toolDispatchLock = new(1, 1);
        private BackgroundAgentQueue _backgroundAgentQueue = null!;
        public BackgroundAgentQueue BackgroundAgents => _backgroundAgentQueue;
        private readonly DiscordBridgeService _discordBridge = new();
        private readonly GlobalMousePttWatcher _mousePttWatcher = new();
        public VoiceService VoiceService { get; } = new();
        public SlackWatcher SlackWatcher => _slackWatcher;

        //new
        private DispatcherTimer? _motionTimer;
        private readonly Stopwatch _motionClock = Stopwatch.StartNew();

        private double _impactVelocity = 0;
        private double _impactOffset = 0;

        private DateTime _nextIdleFlavorAt = DateTime.Now.AddSeconds(15);
        private double _flavorAngle = 0;
        private double _flavorX = 0;

        // Motion 2.0: Skew inertia, talking bounce, jump/drop physics & autonomous roaming
        private double _skewOffset = 0;
        private double _skewVelocity = 0;
        private double _jumpOffsetY = 0;
        private double _jumpVelocityY = 0;
        private double _lastDragVelX = 0;
        private double _lastDragY = 0;
        private DateTime _talkingUntil = DateTime.MinValue;
        private bool _allowDesktopRoaming = true;
        private bool _isRoamingHopActive = false;
        private DateTime _nextRoamingHopAt = DateTime.Now.AddSeconds(40);

        // Phase 1: Poke-Combo, Window Shake & Emote Particle state
        private int _pokeStreak = 0;
        private DateTime _lastPokeAt = DateTime.MinValue;
        private bool _isDraggingWindow = false;
        private double _lastDragX = 0;
        private int _lastDragDir = 0;
        private int _shakeReversals = 0;
        private DateTime _firstShakeReversalAt = DateTime.MinValue;
        private DateTime _lastShakeTriggeredAt = DateTime.MinValue;
        private DateTime _nextSleepZzzAt = DateTime.MinValue;
        private readonly List<EmoteParticle> _activeParticles = [];

        private sealed class EmoteParticle
        {
            public required TextBlock Element { get; init; }
            public required TranslateTransform Translate { get; init; }
            public required RotateTransform Rotate { get; init; }
            public required ScaleTransform Scale { get; init; }
            public double X { get; set; }
            public double Y { get; set; }
            public double Vx { get; set; }
            public double Vy { get; set; }
            public double SpinSpeed { get; set; }
            public double WavePhase { get; init; }
            public double WaveAmplitude { get; init; }
            public double Age { get; set; }
            public double Lifetime { get; init; }
        }

        //memoney
        private readonly SlimeBrainManager _brainManager = new();

        // Chat Window & Events
        private ChatWindow? _chatWindow;
        private AvatarWindow? _avatarWindow;
        private bool IsChatOpen => _chatWindow != null && _chatWindow.IsLoaded && _chatWindow.IsVisible;
        public event Action<string>? AiStatusChanged;
        public event Action<string, string>? AiStreamChunkReceived;
        public event Action<string, string>? AiResponseReceived;
        public event Action<string, ToolActivityEntry>? AiToolActivityReported;
        public event Action<string>? AiErrorOccurred;
        public event Action<string, string, string>? AiUserMessageReceived;
        public event Action<string>? FocusTimerCompleted;
        public event Action<string>? ReminderTriggered;
        public event Action<SlimeMemory>? MoodChanged;

        // Phase 3: Focus / Pomodoro Timer state
        private DispatcherTimer? _focusTimer;
        private DateTime _focusEndTime = DateTime.MinValue;
        private string? _focusTaskName = null;

        // Phase 5: Mood & Energy state
        private double _currentBreathingMultiplier = 1.0;
        private int _currentMoodValue = 80;

        // Paper-Doll v2.0 runtime state
        private PaperDollProfile? _activePaperDoll = null;
        private double _eyeOffsetX = 0;
        private double _eyeOffsetY = 0;
        private double _headAngle = 0;
        private double _headOffsetX = 0;
        private double _headOffsetY = 0;
        private double _eyebrowOffsetY = 0;
        private int _idleActMode = 0; // 0 = None, 1 = Phone, 2 = SlimeThrow, 3 = CustomAnimation
        private LoadedCustomAnimation? _activeCustomAnim;
        private string? _lastCustomAnimName;
        private int _lastCustomAnimFrameIdx = -1;
        private bool _customAnimStaticLoaded;
        private int _lastIdleActMode = 0;
        private double _idleActStartClock = 0;
        private DateTime _idleActEndsAt = DateTime.MinValue;
        private DateTime _nextIdleActAt = DateTime.Now.AddSeconds(7);
        private double _saccadeX = 0;
        private double _saccadeY = 0;
        private DateTime _saccadeEndsAt = DateTime.MinValue;
        private DateTime _nextSaccadeAt = DateTime.Now.AddSeconds(6);
        private bool _isPaperDollBlinking = false;
        private int _lastMouthMode = -1; // 0 = closed, 1 = open, 2 = smile
        private int _lastOverlayFrameIdx = -1;
        private readonly int[] _lastMotionFrameIdx = [-1, -1, -1];

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out NativePoint lpPoint);

        private static readonly HashSet<string> IgnoredHashDirectives = new(StringComparer.OrdinalIgnoreCase)
        {
            "#if", "#else", "#elif", "#endif", "#define", "#undef",
            "#region", "#endregion", "#error", "#warning", "#line", "#pragma", "#nullable"
        };

        private static bool IsValidRepoHashTag(string w, string prompt)
        {
            if (string.IsNullOrWhiteSpace(w) || !w.StartsWith("#"))
                return false;

            // Pure '#' or markdown headers like '#', '##', '###'
            if (w.Length <= 1 || w.All(c => c == '#'))
                return false;

            // Known C# directives (case-insensitive)
            string cleanDirective = w.TrimEnd(';', ':', ')', '}', ']', '>', '"', '\'', '`');
            if (IgnoredHashDirectives.Contains(w) || IgnoredHashDirectives.Contains(cleanDirective))
                return false;

            // Digits / issue numbers like #1, #2, #42
            string tagBody = w.TrimStart('#');
            if (string.IsNullOrEmpty(tagBody) || tagBody.All(char.IsDigit) || char.IsDigit(tagBody[0]))
                return false;

            // Code punctuation inside or at the end of the hashtag
            // Valid repo tags consist only of letters, digits, underscores, or hyphens
            if (tagBody.Any(c => !char.IsLetterOrDigit(c) && c != '_' && c != '-'))
                return false;

            // Check if preceded or followed by code punctuation in the prompt
            int searchStart = 0;
            bool foundCleanOccurrence = false;
            while (searchStart < prompt.Length)
            {
                int idx = prompt.IndexOf(w, searchStart, StringComparison.Ordinal);
                if (idx < 0) break;

                bool precededByCode = false;
                int prevIdx = idx - 1;
                while (prevIdx >= 0 && (prompt[prevIdx] == ' ' || prompt[prevIdx] == '\t'))
                    prevIdx--;

                if (prevIdx >= 0 && "()[]{}<>;:=+*/\\\"'`~^&|%$#".Contains(prompt[prevIdx]))
                    precededByCode = true;

                bool followedByCode = false;
                int nextIdx = idx + w.Length;
                while (nextIdx < prompt.Length && (prompt[nextIdx] == ' ' || prompt[nextIdx] == '\t'))
                    nextIdx++;

                if (nextIdx < prompt.Length && "()[]{}<>;:=+*/\\\"'`~^&|%$".Contains(prompt[nextIdx]))
                    followedByCode = true;

                if (!precededByCode && !followedByCode)
                {
                    foundCleanOccurrence = true;
                    break;
                }

                searchStart = idx + w.Length;
            }

            return foundCleanOccurrence;
        }

        public MainWindow()
        {
            _ragIndex = new HybridRagIndexService(_database);
            _timelineService = new ActivityTimelineService(_database);
            SlimeToolManager.CurrentTimelineService = _timelineService;
            SlimeToolManager.CurrentGmailService = _gmailService;

            InitializeComponent();

            // Thread-safe dark WPF Human-in-the-Loop approval & diff dialog (or Discord remote buttons when triggered from Discord)
            SlimeToolManager.ConfirmRun = (title, message) =>
            {
                if (string.Equals(_activeRequestSource, "Discord", StringComparison.OrdinalIgnoreCase))
                {
                    if (_discordBridge.IsRunning && !string.IsNullOrWhiteSpace(_activeDiscordChannelId))
                    {
                        string channelId = _activeDiscordChannelId;
                        return Task.Run(() => _discordBridge.RequestRemoteApprovalAsync(
                            channelId,
                            title,
                            message,
                            timeoutSeconds: 120)).GetAwaiter().GetResult();
                    }
                    return false;
                }

                bool ShowPrompt() => ApprovalDiffDialog.ShowApproval(title, message);
                return Dispatcher.CheckAccess() ? ShowPrompt() : Dispatcher.Invoke(ShowPrompt);
            };

            DependencyPropertyDescriptor
                .FromProperty(TextBlock.TextProperty, typeof(TextBlock))
                .AddValueChanged(SpeechText, (s, e) => SpeechScroll.ScrollToTop());

            LoadSettings();
            LoadAnimations();
            ApplyActiveProgressionVisuals();
            StartMotionLoop();
            UpdateCliMenuItem();
            var settings = LoadFullSettings();

            statusFilePath = Path.Combine(Path.GetTempPath(), "slime_status.txt");

            checkTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            checkTimer.Tick += CheckStatus;
            checkTimer.Start();

            _activityWatcher.CustomIdleChatterProvider = (now, random) =>
            {
                try
                {
                    var currentSettings = LoadFullSettings();
                    string activeThread = _chatWindow?.CurrentThread ?? "General";
                    string[] scanFolders = _brainManager.GetTodoScanFolders(activeThread, currentSettings.ObsidianVaultPath);
                    var openTodos = NotesManager.ListUnfinishedTodos(scanFolders).Select(t => t.Text).ToList();
                    var memory = _brainManager.LoadMemory();
                    var boundTags = _brainManager.GetBoundRepos().Keys.ToList();
                    var (isFocusActive, focusRemaining, focusTask) = GetFocusStatus();
                    int remMins = isFocusActive ? Math.Max(1, (int)Math.Ceiling(focusRemaining.TotalMinutes)) : 0;

                    return SlimeResponses.PickContextualIdleChatter(
                        now,
                        random,
                        openTodos,
                        memory.Nodes,
                        boundTags,
                        (isFocusActive, remMins, focusTask),
                        (memory.Mood, memory.Energy));
                }
                catch
                {
                    return SlimeResponses.PickIdleChatter(now, random);
                }
            };
            SlimeToolManager.CurrentRuleEngine = _ruleEngine;
            _activityWatcher.OnActiveWindowSampled += OnActiveWindowSampled;
            _activityWatcher.OnDynamicReactionCandidate += (status, fallbackMsg, triggerKind, category, procName, winTitle) =>
            {
                _ = HandleDynamicReactionCandidateAsync(status, fallbackMsg, triggerKind, category, procName, winTitle);
            };
            _activityWatcher.OnReaction += (status, msg) =>
            {
                HandleWatcherReaction(status, msg);
                string? trigger = status.ToUpperInvariant() switch
                {
                    "WARNING" => "high_cpu",
                    "BREAK" => "break_due",
                    "STREAK" => "code_streak",
                    _ => null
                };
                if (trigger == "break_due") GrantProgressionXp("break_taken");
                else if (trigger == "code_streak") GrantProgressionXp("session_15m", sessionMinutes: Math.Max(15, _activityWatcher.CurrentStreakMinutes));
                if (trigger != null) PublishAutomationEvent(new SlimeEvent(trigger, "ActivityWatcher", msg));
            };
            _codeWatcher.OnReaction += (status, msg) =>
            {
                HandleWatcherReaction(status, msg);
                if (string.Equals(status, "STREAK", StringComparison.OrdinalIgnoreCase))
                {
                    GrantProgressionXp("test_file");
                }
                string? trigger = status.ToUpperInvariant() switch
                {
                    "DIRTY" => "git_dirty",
                    "PUSH" => "git_unpushed",
                    _ => null
                };
                if (trigger != null) PublishAutomationEvent(new SlimeEvent(trigger, "CodeWatcher", msg));
            };
            _wordWatcher.RegisterInstance();
            _wordWatcher.OnReaction += (status, msg) => HandleWatcherReaction(status, msg);

            _calendarTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(15) };
            _calendarTimer.Tick += async (s, e) => await CheckCalendarAsync();
            _calendarTimer.Start();

            if (!string.IsNullOrEmpty(settings.ReposRootPath))
            {
                _codeWatcher.Start(settings.ReposRootPath);
            }

            // GitHub Watcher Initialization
            _gitHubWatcher.GitHubToken = settings.GitHubToken;

            _gitHubWatcher.OnWorkflowFailed += (run, logSnippet) =>
            {
                Dispatcher.Invoke(() =>
                {
                    _lastFailedRun = run;
                    _lastFailedLogSnippet = logSnippet;
                    RecordMoodEvent("CI_FAILURE");
                    PlaySounds("Warning.wav");
                    string? repoLabel = GitHubService.TryGetRepoNameFromUrl(run.HtmlUrl);
                    string repoPrefix = !string.IsNullOrEmpty(repoLabel) ? $"{repoLabel}: " : "";
                    string spokenFailure = $"CI failed on {repoPrefix}{run.Name}.";
                    string failureMsg = $"{spokenFailure} ({run.HeadBranch})\nClick to inspect failure.";
                    ShowTempMessage(failureMsg, "ERROR", 8, speakIfTtsEnabled: false);
                    SpeakProactiveIfEnabled(spokenFailure);

                    if (IsChatOpen)
                    {
                        _chatWindow?.DisplayWorkflowFailure(run, logSnippet);
                    }

                    PublishAutomationEvent(new SlimeEvent(
                        "ci_failed",
                        "GitHubWatcher",
                        failureMsg,
                        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["repo"] = repoLabel ?? "",
                            ["branch"] = run.HeadBranch ?? "",
                            ["workflow"] = run.Name ?? "",
                            ["run_id"] = run.Id.ToString(),
                            ["log"] = logSnippet ?? ""
                        }));
                });
            };

            _gitHubWatcher.OnWorkflowSucceeded += (run) =>
            {
                Dispatcher.Invoke(() =>
                {
                    RecordMoodEvent("CI_SUCCESS");
                    GrantProgressionXp("ci_green", celebrateBurst: true);
                    PlaySounds("Idle.wav");
                    string? repoLabel = GitHubService.TryGetRepoNameFromUrl(run.HtmlUrl);
                    string repoPrefix = !string.IsNullOrEmpty(repoLabel) ? $"{repoLabel}: " : "";
                    string spokenSuccess = $"CI passed on {repoPrefix}{run.Name}!";
                    string successMsg = $"CI passed on {repoPrefix}{run.Name} ({run.HeadBranch})!";
                    ShowTempMessage(successMsg, "HURRAY", 6, speakIfTtsEnabled: false);
                    SpeakProactiveIfEnabled(spokenSuccess);

                    PublishAutomationEvent(new SlimeEvent(
                        "ci_succeeded",
                        "GitHubWatcher",
                        successMsg,
                        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["repo"] = repoLabel ?? "",
                            ["branch"] = run.HeadBranch ?? "",
                            ["workflow"] = run.Name ?? "",
                            ["run_id"] = run.Id.ToString()
                        }));
                });
            };

            string initialGhPath = !string.IsNullOrEmpty(settings.ReposRootPath) && Directory.Exists(settings.ReposRootPath)
                ? settings.ReposRootPath
                : Directory.GetCurrentDirectory();
            _activityWatcher.ActiveRepoPath = initialGhPath;

            // Slack Watcher Initialization
            _slackWatcher.SlackToken = settings.SlackToken;
            _slackWatcher.ActiveWaitingOnProvider = () => _brainManager.GetActiveWaitingOn();

            _slackWatcher.OnInitialUnansweredSummary += (items) =>
            {
                Dispatcher.Invoke(() =>
                {
                    int mentions = items.Count(i => i.Kind == "mention");
                    int dms = items.Count(i => i.Kind == "dm");
                    string msg = $"💬 Slack: Du har {items.Count} obesvarade meddelanden ({mentions} @mentions, {dms} DMs).\nSkriv /slack i chatten för att se dem!";
                    ShowTempMessage(msg, "NOTES", 8);
                    _chatWindow?.AddSystemMessage(FormatSlackUnansweredWithWaitingBadges(items));
                });
            };

            _slackWatcher.OnNewUnansweredItem += (item, matchedWaiting) =>
            {
                Dispatcher.Invoke(() =>
                {
                    PlaySounds("Idle.wav");
                    string kindLabel = item.Kind == "mention" ? "@omnämnd" : "nytt DM";
                    string snippet = item.Text.Length > 95 ? item.Text[..92] + "..." : item.Text;
                    string waitingNotice = matchedWaiting != null
                        ? $"\n⏳ (Matchar Waiting-On #{matchedWaiting.Id}: {matchedWaiting.WhoOrProject}!)"
                        : "";
                    string bubbleMsg = $"💬 Slack ({kindLabel}) från {item.SenderName} i {item.ChannelName}:{waitingNotice}\n\"{snippet}\"";
                    ShowTempMessage(bubbleMsg, matchedWaiting != null ? "HURRAY" : "NOTES", 8);
                    _chatWindow?.AddSystemMessage(bubbleMsg);

                    PublishAutomationEvent(new SlimeEvent(
                        "slack_mention",
                        "SlackWatcher",
                        bubbleMsg,
                        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["channel"] = item.ChannelName ?? "",
                            ["sender"] = item.SenderName ?? "",
                            ["text"] = item.Text ?? "",
                            ["is_dm"] = (item.Kind != "mention").ToString()
                        }));
                });
            };

            // Slack Watcher starts in staggered startup below so it doesn't overwrite the welcome greeting

            // Drag function, Drag Inertia & Window Shake detection
            LocationChanged += (s, e) =>
            {
                if (!_isDraggingWindow) return;
                double velDx = Left - _lastDragVelX;
                _lastDragVelX = Left;
                double dy = Top - _lastDragY;
                _lastDragY = Top;

                // Apply gentle pendulum skew & stretch inertia based on per-step drag delta
                _skewVelocity += Math.Clamp(-velDx * 1.4, -38.0, 38.0);
                _impactVelocity += Math.Clamp(dy * 0.25, -7.0, 7.0);

                double dx = Left - _lastDragX;
                if (Math.Abs(dx) < 8) return;

                int dir = dx > 0 ? 1 : -1;
                var now = DateTime.Now;
                if (_lastDragDir != 0 && dir != _lastDragDir)
                {
                    if ((now - _firstShakeReversalAt).TotalMilliseconds > 700)
                    {
                        _shakeReversals = 1;
                        _firstShakeReversalAt = now;
                    }
                    else
                    {
                        _shakeReversals++;
                    }
                }
                _lastDragDir = dir;
                _lastDragX = Left;
            };

            MouseLeftButtonDown += (s, e) =>
            {
                startWindowPos = new Point(Left, Top);
                _isDraggingWindow = true;
                _lastDragX = Left;
                _lastDragVelX = Left;
                _lastDragY = Top;
                _lastDragDir = 0;
                _shakeReversals = 0;
                _firstShakeReversalAt = DateTime.Now;
                try
                {
                    DragMove();
                }
                finally
                {
                    _isDraggingWindow = false;
                }
            };

            MouseLeftButtonUp += (s, e) =>
            {
                double distanceMoved = Math.Abs(Left - startWindowPos.X)
                                     + Math.Abs(Top - startWindowPos.Y);

                if (_shakeReversals >= 4 && (DateTime.Now - _lastShakeTriggeredAt).TotalSeconds > 2.5)
                {
                    _lastShakeTriggeredAt = DateTime.Now;
                    _shakeReversals = 0;
                    TriggerWindowShake();
                }
                else if (distanceMoved < 5)
                {
                    PokeSlime();
                }
                else
                {
                    // Gravity drop & landing squash when releasing Slime after dragging
                    _jumpOffsetY = -16.0;
                    _jumpVelocityY = 35.0;
                }
            };

            // Open menu
            MouseRightButtonUp += (s, e) =>
            {
                if (ContextMenu is not null)
                {
                    ContextMenu.IsOpen = true;
                }
            };

            // Double click opens Chat Window
            MouseDoubleClick += (s, e) =>
            {
                OpenChatWindow();
            };

            _brainManager.MessagesEvicted += OnBrainMessagesEvicted;
            _backgroundAgentQueue = new BackgroundAgentQueue(ExecuteBackgroundJobAsync, maxConcurrentJobs: 2);
            _backgroundAgentQueue.JobCompleted += OnBackgroundJobCompleted;
            _backgroundAgentQueue.JobFailed += OnBackgroundJobFailed;
            _backgroundAgentQueue.JobCancelled += OnBackgroundJobCancelled;

            SetupCommandWatcher();
            ShowSlimeReaction("IDLE", "");
            RunStatusCheck();
            RefreshPhase5MenuChecks(settings);
            VoiceService.Volume = currentVolume;
            VoiceService.RecordingAutoStoppedBySilence += OnVoiceAutoStoppedBySilence;
            _mousePttWatcher.OnPushToTalkPressed += OnMousePushToTalkPressed;
            _mousePttWatcher.OnPushToTalkReleased += OnMousePushToTalkReleased;
            _mousePttWatcher.Configure(settings.VoicePttMouseButton);
            SourceInitialized += OnMainWindowSourceInitialized;
            Loaded += (_, _) => _ = RunStaggeredStartupAsync(settings, initialGhPath);

            Closed += (s, e) => DisposeAllServices();
        }

        /// <summary>
        /// Staggered startup pipeline:
        /// 1. Start Kitten TTS pre-warm &amp; background GitHub repo discovery immediately in parallel.
        /// 2. Wait for Kitten TTS to finish loading (when TTS is enabled) before showing &amp; speaking the welcome greeting,
        ///    so the bubble and voice stay in sync and never collide with cold-start warmup.
        /// 3. After greeting speech finishes, start watchers, daily check-in celebration, calendar &amp; startup alerts.
        /// 4. Low-priority background maintenance (Hybrid RAG reindex &amp; Activity Timeline pruning).
        /// </summary>
        private async Task RunStaggeredStartupAsync(SlimeSettings settings, string initialGhPath)
        {
            try
            {
                if (_servicesDisposed) return;

                // 1. Start Kitten TTS pre-warm and background GitHub repo discovery immediately
                if (ExternalAvatarService.IsWebView2Mode(settings))
                {
                    _ = ApplyExternalAvatarModeAsync(true, settings.ExternalAvatarModelId, settings.ExternalAvatarScale);
                }

                Task<bool>? ttsPrewarmTask = settings.VoiceTtsEnabled
                    ? Task.Run(async () =>
                    {
                        try { return await VoiceService.PrewarmTtsAsync(settings); }
                        catch { return false; }
                    })
                    : null;

                Task repoRefreshTask = Task.Run(() =>
                {
                    try { RefreshGitHubWatchedRepos(initialGhPath); } catch { }
                });

                // 2. Load memory, detect first run, sanitize user name, and record daily check-in
                TimeSpan? awayDuration = null;
                string? userName = null;
                bool isFirstRun = false;
                ProgressionGrantResult? checkInResult = null;
                try
                {
                    var mem = _brainManager.LoadMemory();
                    isFirstRun = !mem.LastSeenAtUtc.HasValue;
                    userName = SlimeMemory.SanitizeUserName(mem.UserName);
                    if (mem.LastSeenAtUtc.HasValue)
                    {
                        var diff = DateTime.UtcNow - mem.LastSeenAtUtc.Value;
                        if (diff.TotalSeconds > 0) awayDuration = diff;
                    }
                    mem.LastSeenAtUtc = DateTime.UtcNow;
                    checkInResult = SlimeProgressionService.RecordDailyCheckIn(mem.Progression, DateTime.Now);
                    _brainManager.SaveMemory(mem);
                }
                catch { }

                await Dispatcher.InvokeAsync(() =>
                {
                    if (_servicesDisposed) return;
                    ApplyActiveProgressionVisuals();
                });

                // 3. Wait for Kitten TTS to finish warming up BEFORE showing and speaking the welcome greeting
                if (ttsPrewarmTask != null)
                {
                    await Task.WhenAny(ttsPrewarmTask, Task.Delay(30000));
                }
                else
                {
                    await Task.Delay(500);
                }
                if (_servicesDisposed) return;

                var (greetStatus, greetMsg) = SlimeResponses.PickStartupGreeting(
                    DateTime.Now,
                    awayDuration,
                    userName,
                    isFirstRun: isFirstRun);

                await Dispatcher.InvokeAsync(() =>
                {
                    if (_servicesDisposed) return;
                    // Show bubble without auto-speaking so we control the exact greeting speech lifecycle below
                    ShowTempMessage(greetMsg, greetStatus, 7, speakIfTtsEnabled: false);
                });

                if (settings.VoiceTtsEnabled && !_servicesDisposed && !VoiceService.IsRecording && !VoiceService.IsSpeaking)
                {
                    VoiceService.SpeakAsync(greetMsg, settings);

                    int waitSpokenMs = 0;
                    while (!_servicesDisposed && VoiceService.IsSpeaking && waitSpokenMs < 15000)
                    {
                        await Task.Delay(250);
                        waitSpokenMs += 250;
                    }
                }
                else
                {
                    await Task.Delay(3500);
                }
                if (_servicesDisposed) return;

                // 4. Staggered watchers & external checks (after welcome bubble + greeting speech finish)
                await Task.WhenAny(repoRefreshTask, Task.Delay(5000));
                if (_servicesDisposed) return;

                await Dispatcher.InvokeAsync(() =>
                {
                    if (_servicesDisposed) return;
                    _gitHubWatcher.Start(null, settings.GitHubToken);
                    _slackWatcher.Start(settings.SlackToken);
                    if (settings.AgentHookHubEnabled)
                    {
                        StartAgentHookHub();
                    }
                    if (settings.VoiceHandsFreeCallModeEnabled)
                    {
                        SetHandsFreeCallMode(true);
                    }
                    if (checkInResult != null && checkInResult.HasCelebration)
                    {
                        CelebrateProgressionResult(checkInResult);
                    }
                    _ = CheckCalendarAsync();
                    RunStartupAlertsCheck();
                });

                // 5. Low-priority background maintenance (zero launch CPU spike)
                await Task.Delay(3500);
                if (_servicesDisposed) return;

                _ = Task.Run(() =>
                {
                    try { _timelineService.PruneOlderThanDays(settings.ActivityTimelineRetentionDays); } catch { }
                });
                _ = Task.Run(() => ReindexHybridRagAsync());
            }
            catch { }
        }

        private WebView2AvatarController? _externalAvatarController;
        private bool _servicesDisposed;
        private void DisposeAllServices()
        {
            if (_servicesDisposed) return;
            _servicesDisposed = true;

            try
            {
                var mem = _brainManager.LoadMemory();
                mem.LastSeenAtUtc = DateTime.UtcNow;
                _brainManager.SaveMemory(mem);
            }
            catch { }

            _handsFreeCallActive = false;
            VoiceService.RecordingAutoStoppedBySilence -= OnVoiceAutoStoppedBySilence;
            _mousePttWatcher.OnPushToTalkPressed -= OnMousePushToTalkPressed;
            _mousePttWatcher.OnPushToTalkReleased -= OnMousePushToTalkReleased;
            try { _voiceSttCts?.Cancel(); } catch { }
            try { _activeRequestCts?.Cancel(); } catch { }
            try { _mousePttWatcher.Dispose(); } catch { }
            UnregisterPttHotkey();
            UnregisterQuickBarHotkey();
            try { _quickBarWindow?.Close(); } catch { }
            _quickBarWindow = null;
            try { _avatarWindow?.Close(); } catch { }
            _avatarWindow = null;
            try { _externalAvatarController?.Dispose(); } catch { }
            _externalAvatarController = null;
            try { _agentHookHub?.Dispose(); } catch { }
            _agentHookHub = null;
            if (_hotkeyHwndSource != null)
            {
                try { _hotkeyHwndSource.RemoveHook(WndProcHotkeyHook); } catch { }
                _hotkeyHwndSource = null;
            }
            _brainManager.MessagesEvicted -= OnBrainMessagesEvicted;
            _activityWatcher.OnActiveWindowSampled -= OnActiveWindowSampled;
            try { _compactionService.Dispose(); } catch { }
            if (_backgroundAgentQueue != null)
            {
                _backgroundAgentQueue.JobCompleted -= OnBackgroundJobCompleted;
                _backgroundAgentQueue.JobFailed -= OnBackgroundJobFailed;
                _backgroundAgentQueue.JobCancelled -= OnBackgroundJobCancelled;
                try { _backgroundAgentQueue.Dispose(); } catch { }
            }
            try { _cliCommandWatcher?.Dispose(); } catch { }
            try { _gitHubWatcher.Dispose(); } catch { }
            try { _slackWatcher.Dispose(); } catch { }
            try { _wordWatcher.Dispose(); } catch { }
            try { _activityWatcher.Dispose(); } catch { }
            try { _codeWatcher.Dispose(); } catch { }
            try { _mcpClient.Dispose(); } catch { }
            try { _discordBridge.Dispose(); } catch { }
            try { VoiceService.Dispose(); } catch { }
            try { _ragIndex.Dispose(); } catch { }
            try { _timelineService.Dispose(); } catch { }
            try { _gmailService.Dispose(); } catch { }
            try { _database.Dispose(); } catch { }
            try { _ocrLock.Dispose(); } catch { }
            try { _toolDispatchLock.Dispose(); } catch { }
        }

        // --- SMARTA TIMERS FÖR MEDDELANDEN ---
        private void StartInteractionTimer(int seconds)
        {
            _interactionTimer?.Stop();

            _interactionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            _interactionTimer.Tick += (s, e) =>
            {
                // Keep the status bubble visible while recording or transcribing voice.
                if (VoiceService.IsRecording || _isTranscribingVoice) return;
                isInteracting = false;
                SpeechBubble.Visibility = Visibility.Collapsed;
                ShowSlimeReaction("IDLE", "");
                RunStatusCheck();
                _interactionTimer?.Stop();
            };
            _interactionTimer.Start();
        }

        private void SpeechBubble_MouseEnter(object sender, MouseEventArgs e)
        {
            // Pausa auto-dölj medan man läser/scrollar (bara timer-styrda meddelanden)
            if (isInteracting) _interactionTimer?.Stop();
        }

        private void SpeechBubble_MouseLeave(object sender, MouseEventArgs e)
        {
            if (isInteracting && !_isAfkSleeping && SpeechBubble.Visibility == Visibility.Visible)
                StartInteractionTimer(3);
        }

        private void TriggerTalkingForText(string? text, string? emotion)
        {
            if (!string.IsNullOrWhiteSpace(text) && !string.Equals(emotion, "SLEEP", StringComparison.OrdinalIgnoreCase))
            {
                _talkingUntil = DateTime.Now.AddMilliseconds(Math.Clamp(text.Length * 32, 650, 2100));
            }
        }

        private void TrySpeakEventMessage(string text, bool isIdleThought = false)
        {
            try
            {
                var settings = LoadFullSettings();
                if (VoiceService.ShouldSpeakEventNotification(
                    voiceTtsEnabled: settings.VoiceTtsEnabled,
                    speakIfTtsEnabled: true,
                    isIdleThought: isIdleThought,
                    isRecording: VoiceService.IsRecording,
                    isAiBusy: _isAiBusy,
                    isAsleep: _isAsleep || _isAfkSleeping,
                    text: text,
                    isSpeaking: VoiceService.IsSpeaking))
                {
                    VoiceService.SpeakAsync(text, settings);
                }
            }
            catch { }
        }

        private void ShowTempMessage(string text, string emotion, int seconds = 3, bool speakIfTtsEnabled = true)
        {
            isInteracting = true;
            SpeechText.Text = text;
            var activeTheme = GetActiveThemePalette();
            SpeechText.Foreground = BrushFromHex(activeTheme.BubbleTextHex, Brushes.Black);
            SpeechBubble.Visibility = Visibility.Visible;
            TriggerTalkingForText(text, emotion);
            ShowSlimeReaction(emotion, "");

            if (speakIfTtsEnabled)
            {
                TrySpeakEventMessage(text);
            }

            StartInteractionTimer(seconds);
        }

        private DateTime _lastDynamicQuipUtc = DateTime.MinValue;
        private static readonly TimeSpan DynamicQuipGlobalCooldown = TimeSpan.FromMinutes(5);

        private async Task HandleDynamicReactionCandidateAsync(
            string status,
            string fallbackMsg,
            string triggerKind,
            string? category,
            string? processName,
            string? windowTitle)
        {
            string finalMsg = fallbackMsg;

            try
            {
                if (!_servicesDisposed && !_isAsleep && !_isAfkSleeping && !_isAiBusy &&
                    !VoiceService.IsSpeaking && !VoiceService.IsRecording)
                {
                    var settings = LoadFullSettings();
                    if (settings.AiDynamicReactionsEnabled &&
                        (DateTime.UtcNow - _lastDynamicQuipUtc) >= DynamicQuipGlobalCooldown)
                    {
                        string? safeTitle = null;
                        if (!string.IsNullOrWhiteSpace(windowTitle) &&
                            !ActivityTimelineService.IsBlocked(processName, windowTitle, settings.ActivityTimelineExcludedPatterns))
                        {
                            safeTitle = ActivityTimelineService.RedactSecrets(windowTitle).Trim();
                            if (safeTitle.Length > 80) safeTitle = safeTitle[..80];
                        }

                        var (sysPrompt, userPrompt) = SlimeResponses.BuildDynamicQuipPrompt(
                            triggerKind,
                            category,
                            safeTitle,
                            settings.ResponseLanguage,
                            DateTime.Now);

                        var route = ModelRouterService.ResolveRoute(
                            settings,
                            userPrompt,
                            hasImages: false,
                            hasBoundRepo: false,
                            isBackgroundMaintenance: true);

                        bool requiresKey = route.Provider is not OpenAiCompatibleProvider openAi || !openAi.IsLocalEndpoint;
                        bool hasKey = !requiresKey ||
                            (!string.IsNullOrWhiteSpace(route.ApiKey) &&
                             route.ApiKey != "Enter your key here!" &&
                             route.ApiKey != "Enter your Key here!");

                        if (hasKey)
                        {
                            _lastDynamicQuipUtc = DateTime.UtcNow;
                            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(3500));
                            var turns = new List<AiConversationTurn> { AiConversationTurn.User(userPrompt) };
                            var resp = await AiService.AskSlimeAgentAsync(
                                sysPrompt,
                                turns,
                                tools: null,
                                route.Provider,
                                route.ApiKey,
                                onTextDelta: null,
                                cancellationToken: cts.Token);

                            if (!resp.IsError)
                            {
                                string? cleaned = SlimeResponses.SanitizeQuipOutput(resp.Text);
                                if (!string.IsNullOrEmpty(cleaned))
                                {
                                    finalMsg = cleaned;
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
                // Seamless silent fallback to local PickNonRepeating phrase
            }

            if (_servicesDisposed) return;

            HandleWatcherReaction(status, finalMsg);
            if (status.Equals("BREAK", StringComparison.OrdinalIgnoreCase))
            {
                GrantProgressionXp("break_taken");
                PublishAutomationEvent(new SlimeEvent("break_due", "ActivityWatcher", finalMsg));
            }
        }

        private void HandleWatcherReaction(string status, string msg)
        {
            if (_isAsleep) return;

            Dispatcher.Invoke(() =>
            {
                bool isIdleChatter = status.StartsWith("IDLE_CHAT:", StringComparison.OrdinalIgnoreCase);
                if (isIdleChatter)
                {
                    status = status["IDLE_CHAT:".Length..];
                }

                // AFK sleep: hold SLEEP state until the user returns (no auto-hide timer)
                if (status == "SLEEP")
                {
                    _isAfkSleeping = true;
                    _interactionTimer?.Stop();
                    isInteracting = true; // blocks status-file polling and idle flavor while asleep
                    RecordMoodEvent("SLEEP");
                    ShowSlimeReaction("SLEEP", msg);
                    HideBubbleAfterDelay(4);
                    return;
                }

                // First reaction after AFK sleep wakes Slime up and always goes through
                bool wakingUp = _isAfkSleeping;
                if (wakingUp)
                {
                    _isAfkSleeping = false;
                    isInteracting = false;
                }

                // Cooldown for random idle chatter across all idle emotions (does not block wake-up)
                if ((isIdleChatter || status == "IDLE") && !string.IsNullOrEmpty(msg) && !wakingUp)
                {
                    if ((DateTime.Now - _lastRandomChatter).TotalMinutes < 10) return;
                    _lastRandomChatter = DateTime.Now;
                }

                if (!isIdleChatter)
                {
                    if (status == "STREAK") RecordMoodEvent("STREAK");
                    else if (status == "BREAK") RecordMoodEvent("BREAK");
                    else if (status == "ANNOYED") RecordMoodEvent("SWEAR");
                    else if (status == "TIRED") RecordMoodEvent("HIGH_CPU");
                }

                if (!string.IsNullOrEmpty(msg))
                {
                    // Never overwrite the speech bubble with a silent idle thought or background reaction while TTS is speaking
                    if (VoiceService.IsSpeaking && !wakingUp)
                    {
                        return;
                    }
                    int displayTime = Math.Max(4, msg.Length / 20);
                    ShowTempMessage(msg, status, displayTime, speakIfTtsEnabled: !isIdleChatter);
                }
                else
                {
                    ShowSlimeReaction(status, "");
                }
            });
        }

        // Dölj "Zzz..."-bubblan efter en stund, men behåll sömn-animationen
        private async void HideBubbleAfterDelay(int seconds)
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            if (_isAfkSleeping) SpeechBubble.Visibility = Visibility.Collapsed;
        }

        // --- SLIME ANIMATIONS LOGIC ---

        private void LoadAnimations()
        {
            _animationCts?.Cancel();
            _animationCts?.Dispose();
            _animationCts = null;
            _currentPlayingState = "";
            _animationProfiles.Clear();
            _activeSkin = SlimeSkinService.FindSkin(currentSkin, AppDomain.CurrentDomain.BaseDirectory);
            string basePath = _activeSkin?.DirectoryPath
                ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Images", currentSkin);

            if (!Directory.Exists(basePath)) return;

            foreach (var stateDir in Directory.GetDirectories(basePath))
            {
                string stateName = new DirectoryInfo(stateDir).Name.ToUpperInvariant();
                if (stateName == "SOUNDS") continue;

                var files = PaperDollResolver.OrderPathsNaturally(Directory.GetFiles(stateDir, "*.png"));
                var paperDoll = LoadPaperDollLayers(stateDir);
                if (files.Count == 0 && paperDoll == null) continue;

                var profile = new AnimationProfile
                {
                    Frames = files,
                    PaperDoll = paperDoll
                };

                if (stateName == "IDLE")
                {
                    profile.FrameDelayMs = 200; // Perfekt andningsrytm
                    profile.LoopDelayMs = 1500;

                    if (files.Count >= 3)
                    {
                        var pingPong = new List<string>(files);
                        // Fixat till >= 0 så den garanterat slutar på rätt bildruta för en full cykel
                        for (int i = files.Count - 2; i >= 0; i--)
                        {
                            pingPong.Add(files[i]);
                        }
                        profile.Frames = pingPong;
                    }
                }
                else if (stateName == "BLINK")
                {
                    profile.FrameDelayMs = 150;
                    profile.LoopDelayMs = 0;
                }
                else
                {
                    profile.FrameDelayMs = 150;
                    profile.LoopDelayMs = 0;
                }

                _animationProfiles[stateName] = profile;
            }
        }

        private async Task PlayAnimationLoop(string stateKey)
        {
            stateKey = stateKey.ToUpperInvariant();

            if (_externalAvatarController != null && _externalAvatarController.IsActive)
            {
                _currentPlayingState = stateKey;
                _externalAvatarController.SendEmotion(stateKey);
                return;
            }

            if (!_animationProfiles.ContainsKey(stateKey))
            {
                if (_animationProfiles.ContainsKey("IDLE")) stateKey = "IDLE";
                else return;
            }

            if (_currentPlayingState == stateKey && _animationCts != null && !_animationCts.IsCancellationRequested)
            {
                return;
            }

            _currentPlayingState = stateKey;

            TriggerImpact(stateKey is "POKE" or "PUSH" or "HURRAY" or "WARNING" ? 1.6 : 1.0);

            _animationCts?.Cancel();
            _animationCts?.Dispose();
            _animationCts = new CancellationTokenSource();
            var token = _animationCts.Token;

            var profile = _animationProfiles[stateKey];
            if (profile.PaperDoll != null)
            {
                Dispatcher.Invoke(() => ActivatePaperDoll(profile.PaperDoll));
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        await Task.Delay(rng.Next(2800, 5600), token);
                        if (profile.PaperDoll.EyesBlink != null && stateKey != "SLEEP" && !_isAsleep && !_isAfkSleeping && (!isInteracting || stateKey == "THINKING"))
                        {
                            Dispatcher.Invoke(() => SetPaperDollBlink(true));
                            await Task.Delay(140, token);
                            Dispatcher.Invoke(() => SetPaperDollBlink(false));
                        }
                    }
                }
                catch (TaskCanceledException) { }
                return;
            }

            Dispatcher.Invoke(() => DeactivatePaperDoll());
            if (profile.Frames.Count == 0) return;

            // Bara fade på allra första bilden vid en ny status
            Dispatcher.Invoke(() => UpdateImage(profile.Frames[0], useFade: true));

            try
            {
                // Väntar in fadeIn (100) + fadeOut (100) innan loopen fortsätter
                await Task.Delay(220, token);

                while (!token.IsCancellationRequested)
                {
                    foreach (var framePath in profile.Frames)
                    {
                        token.ThrowIfCancellationRequested();

                        // Alla rutor inuti andningen/loopen byts direkt utan fade
                        Dispatcher.Invoke(() => UpdateImage(framePath, useFade: false));

                        await Task.Delay(profile.FrameDelayMs, token);
                    }

                    if (stateKey == "IDLE")
                    {
                        await Task.Delay(profile.LoopDelayMs, token);

                        if (!isInteracting && rng.Next(0, 10) < 3 && _animationProfiles.TryGetValue("BLINK", out var blinkProfile) && blinkProfile.Frames.Count > 0)
                        {
                            foreach (var blinkFrame in blinkProfile.Frames)
                            {
                                token.ThrowIfCancellationRequested();
                                Dispatcher.Invoke(() => UpdateImage(blinkFrame, false));
                                await Task.Delay(blinkProfile.FrameDelayMs, token);
                            }

                            await Task.Delay(500, token);
                        }
                    }
                    else if (profile.LoopDelayMs > 0)
                    {
                        await Task.Delay(profile.LoopDelayMs, token);
                    }
                }
            }
            catch (TaskCanceledException)
            {
            }
        }

        private void UpdateImage(string imagePath, bool useFade = true)
        {
            if (!File.Exists(imagePath)) return;

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(imagePath, UriKind.Absolute);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();

            if (useFade && SlimeImage.Source != null && SlimeImageBack != null)
            {
                // Seamless double-buffered crossfade: keep previous frame on SlimeImageBack so total opacity never dips
                SlimeImageBack.Source = SlimeImage.Source;
                SlimeImageBack.BeginAnimation(OpacityProperty, null);
                SlimeImageBack.Opacity = 0.6;

                SlimeImage.Source = bitmap;
                var fadeIn = new DoubleAnimation
                {
                    From = 0.0,
                    To = 0.6,
                    Duration = TimeSpan.FromMilliseconds(150)
                };
                var fadeOutBack = new DoubleAnimation
                {
                    From = 0.6,
                    To = 0.0,
                    Duration = TimeSpan.FromMilliseconds(150)
                };

                SlimeImage.BeginAnimation(OpacityProperty, fadeIn);
                SlimeImageBack.BeginAnimation(OpacityProperty, fadeOutBack);
            }
            else
            {
                // Direct frame swap for breathing/blink loops
                if (SlimeImageBack != null)
                {
                    SlimeImageBack.BeginAnimation(OpacityProperty, null);
                    SlimeImageBack.Opacity = 0.0;
                }
                SlimeImage.BeginAnimation(OpacityProperty, null);
                SlimeImage.Opacity = 0.6;
                SlimeImage.Source = bitmap;
            }
        }

        // --- APP LOGIC ---

        private void VolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            currentVolume = e.NewValue;
            VoiceService.Volume = currentVolume;
        }

        private void CloseApp(object sender, RoutedEventArgs e)
        {
            DisposeAllServices();
            Application.Current.Shutdown();
        }

        private void PlaySounds(string soundFile)
        {
            try
            {
                string? path = SlimeSkinService.ResolveSoundPath(_activeSkin, soundFile, AppDomain.CurrentDomain.BaseDirectory);
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    mediaPlayer.Open(new Uri(path));
                    mediaPlayer.Volume = currentVolume;
                    mediaPlayer.Play();
                }
            }
            catch { }
        }

        private void PokeSlime()
        {
            if (_isAsleep || _isAfkSleeping || _isAiBusy) return;

            var now = DateTime.Now;
            if ((now - _lastPokeAt).TotalSeconds <= 4.0)
            {
                _pokeStreak++;
            }
            else
            {
                _pokeStreak = 1;
            }
            _lastPokeAt = now;

            var (emotion, phrase, impact, emote) = SlimeResponses.GetPokeComboReaction(_pokeStreak, currentSkin, rng);
            RecordMoodEvent(_pokeStreak <= 2 ? "POKE_GENTLE" : "POKE_SPAM");
            if (_pokeStreak <= 2) GrantProgressionXp("daily_poke");

            PlaySounds(emotion == "SCARED" ? "Warning.wav" : "Poke.wav");
            TriggerImpact(impact);

            int particleCount = _pokeStreak >= 5 ? 4 : (_pokeStreak >= 3 ? 3 : 2);
            if (_pokeStreak <= 2)
            {
                SpawnThemedBurst(particleCount);
            }
            else
            {
                SpawnEmoteBurst(emote, particleCount, spin: _pokeStreak >= 5);
            }

            ShowTempMessage(phrase, emotion, 4);
        }

        private void TriggerWindowShake()
        {
            if (_isAsleep || _isAfkSleeping || _isAiBusy) return;

            RecordMoodEvent("POKE_SPAM");
            PlaySounds("Warning.wav");
            TriggerImpact(2.8);
            SpawnEmoteBurst("💫", 5, spin: true);
            string msg = SlimeResponses.PickNonRepeating(SlimeResponses.WindowShakeResponses);
            ShowTempMessage(msg, "SCARED", 4);
        }

        public void RecordMoodEvent(string eventType)
        {
            try
            {
                var memory = _brainManager.LoadMemory();
                memory.ApplyEvent(eventType);
                _brainManager.SaveMemory(memory);
                _currentBreathingMultiplier = memory.GetBreathingSpeedMultiplier();
                _currentMoodValue = memory.Mood;
                MoodChanged?.Invoke(memory);
            }
            catch { }
        }

        public void RequestHybridRagReindex()
        {
            _ = Task.Run(() => ReindexHybridRagAsync());
        }

        public SlimeProgression LoadProgression()
        {
            try
            {
                var mem = _brainManager.LoadMemory();
                return mem.Progression ?? new SlimeProgression();
            }
            catch
            {
                return new SlimeProgression();
            }
        }

        public SlimeThemePalette GetActiveThemePalette() =>
            SlimeProgressionService.GetActiveTheme(LoadProgression());

        public static SolidColorBrush BrushFromHex(string? hex, SolidColorBrush fallback)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(hex))
                {
                    var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                    brush.Freeze();
                    return brush;
                }
            }
            catch { }
            return fallback;
        }

        private readonly object _progressionLock = new();

        public void UpdateProgressionSelection(Action<SlimeProgression> mutate)
        {
            try
            {
                lock (_progressionLock)
                {
                    var mem = _brainManager.LoadMemory();
                    mem.Progression ??= new SlimeProgression();
                    mutate(mem.Progression);
                    _brainManager.SaveMemory(mem);
                }

                Dispatcher.InvokeAsync(() =>
                {
                    if (!_servicesDisposed) ApplyActiveProgressionVisuals();
                });
            }
            catch { }
        }

        public void OpenAvatarWindow()
        {
            if (_avatarWindow == null || !_avatarWindow.IsLoaded)
            {
                _avatarWindow = new AvatarWindow(this, _brainManager);
                _avatarWindow.Closed += (_, _) => _avatarWindow = null;
            }
            else
            {
                _avatarWindow.RefreshAll();
            }

            _avatarWindow.Show();
            if (_avatarWindow.WindowState == WindowState.Minimized)
            {
                _avatarWindow.WindowState = WindowState.Normal;
            }
            _avatarWindow.Activate();
        }

        private void OnOpenAvatarWindowClick(object sender, RoutedEventArgs e)
        {
            OpenAvatarWindow();
        }

        public void GrantProgressionXp(string eventType, int sessionMinutes = 0, bool celebrateBurst = false)
        {
            try
            {
                SlimeProgression snapshot;
                ProgressionGrantResult res;
                lock (_progressionLock)
                {
                    var mem = _brainManager.LoadMemory();
                    mem.Progression ??= new SlimeProgression();
                    res = SlimeProgressionService.RecordEvent(mem.Progression, eventType, DateTime.Now, DateTime.UtcNow, sessionMinutes);
                    _brainManager.SaveMemory(mem);
                    snapshot = mem.Progression;
                }

                Dispatcher.InvokeAsync(() =>
                {
                    if (_servicesDisposed) return;
                    RefreshHoverXpBar(snapshot);
                    _chatWindow?.RefreshProgressionBadge(snapshot);
                    _avatarWindow?.RefreshProgression(snapshot);
                    if (celebrateBurst) SpawnThemedBurst(4);
                    if (res.HasCelebration) CelebrateProgressionResult(res);
                });
            }
            catch { }
        }

        private void CelebrateProgressionResult(ProgressionGrantResult res)
        {
            if (_servicesDisposed) return;
            SpawnThemedBurst(6);
            PlaySounds("Idle.wav");

            string msg;
            if (res.LeveledUp)
            {
                string unlocks = res.NewlyUnlockedItems.Count > 0
                    ? $" Unlocked: {string.Join(", ", res.NewlyUnlockedItems)}!"
                    : "";
                msg = $"Level {res.NewLevel}! New title: {res.NewTitle}!{unlocks}";
            }
            else if (res.NewlyUnlockedAchievements.Count > 0)
            {
                var ach = res.NewlyUnlockedAchievements[0];
                msg = $"Achievement unlocked: {ach.Name} (+{ach.BonusXp} XP)!";
            }
            else
            {
                return;
            }

            if (!VoiceService.IsRecording && !_isAiBusy)
            {
                ShowTempMessage(msg, "HURRAY", 6);
            }
            _chatWindow?.AddSystemMessage($"[Progression] {msg}");
        }

        public void SpawnThemedBurst(int count = 3)
        {
            var burst = SlimeProgressionService.GetActiveBurst(LoadProgression());
            string symbol = burst.Symbols.Length > 0 ? burst.Symbols[rng.Next(burst.Symbols.Length)] : "✨";
            SpawnEmoteBurst(symbol, count, spin: false);
        }

        public void ApplyActiveProgressionVisuals()
        {
            var prog = LoadProgression();
            var theme = SlimeProgressionService.GetActiveTheme(prog);
            var aura = SlimeProgressionService.GetActiveAura(prog);

            // 1. Speech Bubble Theme
            if (SpeechBubble != null)
            {
                SpeechBubble.Background = BrushFromHex(theme.BubbleBgHex, Brushes.White);
                SpeechBubble.BorderBrush = BrushFromHex(theme.BubbleBorderHex, Brushes.Black);
            }
            if (SpeechText != null)
            {
                SpeechText.Foreground = BrushFromHex(theme.BubbleTextHex, Brushes.Black);
            }

            // 2. Subtle Static Aura (zero flying particles)
            System.Windows.Media.Effects.DropShadowEffect? auraEffect = null;
            if (!string.IsNullOrWhiteSpace(aura.GlowColorHex))
            {
                try
                {
                    auraEffect = new System.Windows.Media.Effects.DropShadowEffect
                    {
                        Color = (Color)ColorConverter.ConvertFromString(aura.GlowColorHex),
                        ShadowDepth = 0,
                        BlurRadius = aura.BlurRadius,
                        Opacity = aura.Opacity
                    };
                }
                catch { }
            }
            if (PaperDollHost != null) PaperDollHost.Effect = auraEffect;
            if (SlimeImage != null) SlimeImage.Effect = auraEffect;
            if (ExternalAvatarHost != null) ExternalAvatarHost.Effect = auraEffect;

            // 3. Hover XP Pill Theme + live values
            if (HoverXpPill != null)
            {
                HoverXpPill.Background = BrushFromHex(theme.WindowBgHex, Brushes.Black);
                HoverXpPill.BorderBrush = BrushFromHex(theme.BorderHex, Brushes.Gray);
            }
            if (HoverXpBar != null)
            {
                HoverXpBar.Foreground = BrushFromHex(theme.AccentHex, Brushes.MediumSeaGreen);
            }
            if (HoverXpTitleText != null) HoverXpTitleText.Foreground = BrushFromHex(theme.TextPrimaryHex, Brushes.White);
            if (HoverXpStreakText != null) HoverXpStreakText.Foreground = BrushFromHex(theme.TextMutedHex, Brushes.LightGray);
            if (HoverXpValueText != null) HoverXpValueText.Foreground = BrushFromHex(theme.TextMutedHex, Brushes.LightGray);

            RefreshHoverXpBar(prog);

            // 4. Context Menu Theme
            ApplyContextMenuTheme(theme);

            // 5. Sync Unified Theme to open child windows
            _chatWindow?.ApplyTheme(theme, prog);
            _quickBarWindow?.ApplyTheme(theme);
            _avatarWindow?.ApplyTheme(theme);
        }

        private void ApplyContextMenuTheme(SlimeThemePalette theme)
        {
            if (SlimeContextMenu == null) return;

            var res = SlimeContextMenu.Resources;
            res["SlimeMenuBg"] = BrushWithAlpha(theme.WindowBgHex, 0xF4, Color.FromArgb(0xF4, 0x15, 0x18, 0x24));
            res["SlimeMenuBorder"] = BrushFromHex(theme.BorderHex, Brushes.Gray);
            res["SlimeMenuHover"] = BrushWithAlpha(theme.BorderHex, 0x66, Color.FromArgb(0x66, 0x35, 0x3D, 0x5C));
            res["SlimeMenuAccent"] = BrushFromHex(theme.AccentHex, Brushes.MediumSeaGreen);
            res["SlimeMenuSeparator"] = BrushWithAlpha(theme.BorderHex, 0x45, Color.FromArgb(0x45, 0x35, 0x3D, 0x5C));
            res["SlimeMenuText"] = BrushFromHex(theme.TextPrimaryHex, Brushes.White);
            res["SlimeMenuTextMuted"] = BrushFromHex(theme.TextMutedHex, Brushes.LightGray);
        }

        private static SolidColorBrush BrushWithAlpha(string? hex, byte alpha, Color fallback)
        {
            Color color = fallback;
            try
            {
                if (!string.IsNullOrWhiteSpace(hex))
                {
                    var parsed = (Color)ColorConverter.ConvertFromString(hex);
                    color = Color.FromArgb(alpha, parsed.R, parsed.G, parsed.B);
                }
            }
            catch { }

            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private void RefreshHoverXpBar(SlimeProgression? prog = null)
        {
            prog ??= LoadProgression();
            var (lvl, xpIn, xpNeed) = SlimeProgressionService.ComputeLevelState(prog.TotalXp);
            string title = SlimeProgressionService.GetTitleForLevel(lvl);

            if (HoverXpTitleText != null) HoverXpTitleText.Text = $"Lvl {lvl} · {title}";
            if (HoverXpStreakText != null) HoverXpStreakText.Text = prog.DailyStreak > 0 ? $"{prog.DailyStreak}d" : "";
            if (HoverXpBar != null)
            {
                HoverXpBar.Maximum = xpNeed;
                HoverXpBar.Value = xpIn;
            }
            if (HoverXpValueText != null) HoverXpValueText.Text = $"{xpIn} / {xpNeed} XP";
        }

        private void Window_MouseEnter(object sender, MouseEventArgs e)
        {
            if (HoverXpPill != null)
            {
                RefreshHoverXpBar();
                HoverXpPill.Visibility = Visibility.Visible;
            }
        }

        private void Window_MouseLeave(object sender, MouseEventArgs e)
        {
            if (HoverXpPill != null)
            {
                HoverXpPill.Visibility = Visibility.Collapsed;
            }
        }

        public SlimeMemory GetCurrentMoodMemory()
        {
            var memory = _brainManager.LoadMemory();
            _currentBreathingMultiplier = memory.GetBreathingSpeedMultiplier();
            _currentMoodValue = memory.Mood;
            return memory;
        }

        public void NotifyTodoAdded(string taskText)
        {
            GrantProgressionXp("note_or_todo");
            PlaySounds("Idle.wav");
            TriggerImpact(1.2);
            ShowTempMessage($"Added task: {taskText}", "NOTES", 4);
        }

        public void CelebrateTodoCompleted(string taskText)
        {
            RecordMoodEvent("TODO_DONE");
            GrantProgressionXp("note_or_todo", celebrateBurst: true);
            PlaySounds("Idle.wav");
            TriggerImpact(2.0);
            ShowTempMessage($"Task completed: {taskText}! Great work!", "HURRAY", 5);
        }

        public (bool Started, string Message) StartFocusTimer(int minutes, string? taskName = null)
        {
            if (minutes <= 0 || minutes > 240)
            {
                return (false, "Focus duration must be between 1 and 240 minutes.");
            }

            _focusTimer?.Stop();
            _focusEndTime = DateTime.Now.AddMinutes(minutes);
            _focusTaskName = string.IsNullOrWhiteSpace(taskName) ? null : taskName.Trim();

            _focusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _focusTimer.Tick += (s, e) =>
            {
                if (DateTime.Now >= _focusEndTime)
                {
                    _focusTimer.Stop();
                    string finishedTask = _focusTaskName != null ? $" on \"{_focusTaskName}\"" : "";
                    _focusTaskName = null;
                    _focusEndTime = DateTime.MinValue;

                    PlaySounds("Poke.wav");
                    TriggerImpact(2.0);
                    string doneMsg = $"Focus session{finishedTask} complete! Time to stretch and grab some water.";
                    ShowTempMessage(doneMsg, "HURRAY", 6);
                    FocusTimerCompleted?.Invoke(doneMsg);
                }
            };
            _focusTimer.Start();

            PlaySounds("Idle.wav");
            string startMsg = _focusTaskName != null
                ? $"Focusing for {minutes} min on \"{_focusTaskName}\". You've got this!"
                : $"Focus timer set for {minutes} min. Let's get to work!";
            ShowTempMessage(startMsg, "NOTES", 4);
            return (true, startMsg);
        }

        public string StopFocusTimer()
        {
            if (_focusTimer == null || !_focusTimer.IsEnabled || DateTime.Now >= _focusEndTime)
            {
                return "No active focus timer is running.";
            }

            _focusTimer.Stop();
            string? task = _focusTaskName;
            _focusTaskName = null;
            _focusEndTime = DateTime.MinValue;

            string msg = task != null
                ? $"Stopped focus timer for \"{task}\"."
                : "Stopped focus timer.";
            ShowTempMessage(msg, "IDLE", 3);
            return msg;
        }

        public (bool IsActive, TimeSpan Remaining, string? TaskName) GetFocusStatus()
        {
            if (_focusTimer != null && _focusTimer.IsEnabled && _focusEndTime > DateTime.Now)
            {
                return (true, _focusEndTime - DateTime.Now, _focusTaskName);
            }
            return (false, TimeSpan.Zero, null);
        }

        private void CheckStatus(object? sender, EventArgs e)
        {
            CheckDueReminders();
            CheckDueScheduledTasks();
            RunStatusCheck();
        }

        private void CheckDueReminders()
        {
            if ((DateTime.Now - _lastReminderCheckAt).TotalSeconds < 10) return;
            _lastReminderCheckAt = DateTime.Now;

            try
            {
                var due = _brainManager.PopDueReminders();
                foreach (var r in due)
                {
                    PlaySounds("Poke.wav");
                    TriggerImpact(1.8);
                    string msg = $"⏰ Reminder: {r.Message}";
                    ShowTempMessage(msg, "NOTES", 7);
                    ReminderTriggered?.Invoke($"{r.Message} (scheduled for {r.DueAt:HH:mm})");
                }
            }
            catch { }
        }

        private void CheckDueScheduledTasks()
        {
            if ((DateTime.Now - _lastScheduledTaskCheckAt).TotalSeconds < 30) return;
            _lastScheduledTaskCheckAt = DateTime.Now;

            try
            {
                var due = _brainManager.PopDueScheduledTasks(maxToPop: 1);
                if (due.Count == 0) return;

                var task = due[0];
                PlaySounds("Poke.wav");
                TriggerImpact(1.5);

                string taskPrompt =
                    $"[Scheduled Task: {task.Name} ({task.Schedule})]\n" +
                    $"Execute this scheduled task autonomously using your tools as needed and present a clear, concise result:\n\n" +
                    task.Prompt;

                var job = _backgroundAgentQueue.Enqueue(
                    title: $"⏰ {task.Name}",
                    prompt: taskPrompt,
                    threadId: task.ThreadId,
                    source: "ScheduledTask");

                ShowTempMessage($"⏰ Running scheduled task in background: {task.Name} ({job.Id})", "NOTES", 5);
                _chatWindow?.AddSystemMessage($"⏰ Started scheduled task **{task.Name}** in background (`{job.Id}`). You can keep chatting while it runs.");
            }
            catch { }
        }

        private void OnBrainMessagesEvicted(string threadId, List<SlimeMemoryMessage> evicted)
        {
            if (evicted == null || evicted.Count == 0) return;

            List<SlimeMemoryMessage>? batchToCompact = null;
            var buffer = _pendingCompactionBuffers.GetOrAdd(threadId, _ => new List<SlimeMemoryMessage>());
            lock (buffer)
            {
                buffer.AddRange(evicted);
                if (buffer.Count >= 4)
                {
                    batchToCompact = buffer.ToList();
                    buffer.Clear();
                }
            }

            if (batchToCompact == null) return;

            _ = Task.Run(async () =>
            {
                try
                {
                    var settings = LoadFullSettings();
                    var route = ModelRouterService.ResolveRoute(settings, "", isBackgroundMaintenance: true);
                    string existingSummary = _brainManager.GetThreadSummary(threadId);
                    var res = await _compactionService.CompactAndExtractAsync(
                        threadId,
                        existingSummary,
                        batchToCompact,
                        _brainManager,
                        route.Provider,
                        route.ApiKey);
                    if (res.UsedLlm)
                    {
                        _usageTracker.Record(
                            route.ProviderName,
                            route.ModelLabel,
                            route.Tier,
                            "Compaction",
                            ContextManager.EstimateTokens(existingSummary) + batchToCompact.Sum(m => ContextManager.EstimateTokens(m.Content)),
                            ContextManager.EstimateTokens(res.Summary),
                            route.IsLocalFastModel);
                    }
                }
                catch { }
            });
        }

        public async Task<ThreadCompactionResult> CompactThreadWithLlmAsync(string threadId, int keepRecent = 6)
        {
            string existingBeforeRoll = _brainManager.GetThreadSummary(threadId);
            var (ruleSummary, rolled) = _brainManager.CompactThreadHistoryWithRolled(threadId, keepRecent);

            // Include any buffered evicted messages for this thread
            if (_pendingCompactionBuffers.TryGetValue(threadId, out var buffer))
            {
                lock (buffer)
                {
                    if (buffer.Count > 0)
                    {
                        rolled.InsertRange(0, buffer);
                        buffer.Clear();
                    }
                }
            }

            if (rolled.Count == 0)
            {
                return new ThreadCompactionResult(threadId, ruleSummary, UsedLlm: false, []);
            }

            var settings = LoadFullSettings();
            var route = ModelRouterService.ResolveRoute(settings, "", isBackgroundMaintenance: true);

            var result = await _compactionService.CompactAndExtractAsync(
                threadId,
                string.IsNullOrWhiteSpace(existingBeforeRoll) ? ruleSummary : existingBeforeRoll,
                rolled,
                _brainManager,
                route.Provider,
                route.ApiKey);

            if (result.UsedLlm)
            {
                _usageTracker.Record(
                    route.ProviderName,
                    route.ModelLabel,
                    route.Tier,
                    "Compaction",
                    ContextManager.EstimateTokens(existingBeforeRoll) + rolled.Sum(m => ContextManager.EstimateTokens(m.Content)),
                    ContextManager.EstimateTokens(result.Summary),
                    route.IsLocalFastModel);
            }

            return result.UsedLlm
                ? result
                : new ThreadCompactionResult(threadId, ruleSummary, UsedLlm: false, []);
        }

        public async Task<(int MemoryIndexed, int ObsidianIndexed, RagIndexStats Stats)> ReindexHybridRagAsync(CancellationToken ct = default)
        {
            try
            {
                var settings = LoadFullSettings();
                var embedder = EmbeddingProviderFactory.Resolve(settings);
                var mem = _brainManager.LoadMemory();
                int memCount = await _ragIndex.IndexMemoryNodesAsync(mem.Nodes, embedder, ct);
                int obsCount = await _ragIndex.IndexObsidianVaultAsync(settings.ObsidianVaultPath, embedder, ct: ct);
                return (memCount, obsCount, _ragIndex.GetStats());
            }
            catch
            {
                return (0, 0, _ragIndex.GetStats());
            }
        }

        public async Task<List<RagSearchHit>> SearchHybridRagAsync(string query, int limit = 5, CancellationToken ct = default)
        {
            try
            {
                var settings = LoadFullSettings();
                var embedder = EmbeddingProviderFactory.Resolve(settings);
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(2500));
                return await _ragIndex.SearchAsync(query, embedder, limit: limit, ct: timeoutCts.Token);
            }
            catch
            {
                try { return await _ragIndex.SearchAsync(query, embedder: null, limit: limit, ct: ct); }
                catch { return []; }
            }
        }

        private void SpeakProactiveIfEnabled(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (VoiceService.IsRecording || VoiceService.IsSpeaking) return;
            var s = LoadFullSettings();
            if (!s.VoiceTtsEnabled) return;
            VoiceService.SpeakAsync(text, s);
        }

        private void OnActiveWindowSampled(string processName, string windowTitle, string category)
        {
            var s = LoadFullSettings();
            if (!s.ActivityTimelineEnabled) return;

            long sessionId = _timelineService.RecordWindowSample(
                processName,
                windowTitle,
                category,
                sampleSeconds: 30,
                customExclusions: s.ActivityTimelineExcludedPatterns);

            if (sessionId <= 0 || !s.ActivityTimelineOcrEnabled) return;

            string windowKey = $"{processName}|{windowTitle}";
            var now = DateTime.UtcNow;
            if (string.Equals(windowKey, _lastOcrWindowKey, StringComparison.Ordinal) ||
                (now - _lastOcrRunAt).TotalSeconds < 60)
            {
                return;
            }

            if (!_ocrLock.Wait(0)) return;
            _lastOcrRunAt = now;
            _lastOcrWindowKey = windowKey;

            _ = Task.Run(async () =>
            {
                try
                {
                    var capture = _activityWatcher.CaptureScreenPng(fullScreen: false);
                    if (capture.PngBytes != null && capture.PngBytes.Length > 0 &&
                        !ActivityTimelineService.IsBlocked(processName, capture.WindowLabel, s.ActivityTimelineExcludedPatterns))
                    {
                        string? ocrText = await _ocrService.ExtractTextFromPngAsync(capture.PngBytes);
                        if (!string.IsNullOrWhiteSpace(ocrText))
                        {
                            _timelineService.AttachOcrText(sessionId, ocrText);
                        }
                    }
                }
                catch { }
                finally
                {
                    try { _ocrLock.Release(); } catch { }
                }
            });
        }

        public int PublishAutomationEvent(SlimeEvent ev, bool bypassCooldown = false)
        {
            if (_backgroundAgentQueue == null) return 0;

            var plans = _ruleEngine.EvaluateEvent(ev, bypassCooldownAndRateLimit: bypassCooldown);
            foreach (var plan in plans)
            {
                var job = _backgroundAgentQueue.Enqueue(
                    title: $"⚡ {plan.Rule.Name}",
                    prompt: plan.RenderedPrompt,
                    threadId: plan.Rule.ThreadId,
                    source: $"Rule:{plan.Rule.Id}");

                Dispatcher.InvokeAsync(() =>
                {
                    _chatWindow?.AddSystemMessage($"⚡ Automation rule **{plan.Rule.Name}** triggered on `{ev.Trigger}` → started background job `{job.Id}`.");
                });
            }
            return plans.Count;
        }

        private void OnBackgroundJobCompleted(BackgroundAgentJob job)
        {
            Dispatcher.InvokeAsync(() =>
            {
                string dur = job.Duration.HasValue ? $" in {job.Duration.Value.TotalSeconds:F1}s" : "";
                string preview = job.Result.Length > 260 ? job.Result[..260] + "..." : job.Result;
                if (!_isAiBusy)
                {
                    ShowTempMessage($"✅ Background job done ({job.Title}{dur}):\n{preview}", "HURRAY", 8);
                    PlaySounds("Idle.wav");
                }
                _chatWindow?.AddSystemMessage($"✅ Background job **{job.Title}** (`{job.Id}`) completed{dur}:\n\n{job.Result}");
            });
        }

        private void OnBackgroundJobFailed(BackgroundAgentJob job)
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (!_isAiBusy)
                {
                    ShowTempMessage($"⚠️ Background job failed ({job.Title}): {job.Error}", "ERROR", 6);
                    PlaySounds("Warning.wav");
                }
                _chatWindow?.AddSystemMessage($"❌ Background job **{job.Title}** (`{job.Id}`) failed: {job.Error}");
            });
        }

        private void OnBackgroundJobCancelled(BackgroundAgentJob job)
        {
            Dispatcher.InvokeAsync(() =>
            {
                _chatWindow?.AddSystemMessage($"🛑 Background job **{job.Title}** (`{job.Id}`) was cancelled.");
            });
        }

        private async Task<string> ExecuteBackgroundJobAsync(BackgroundAgentJob job, CancellationToken ct)
        {
            var settings = LoadFullSettings();
            string activeThread = string.IsNullOrWhiteSpace(job.ThreadId) ? "General" : job.ThreadId;
            string targetRepoPath = "";
            var boundRepos = _brainManager.GetBoundReposFromPrompt(job.Prompt);
            if (boundRepos.Count > 0)
            {
                activeThread = boundRepos[0].Tag;
                targetRepoPath = boundRepos[0].Path;
            }
            else if (activeThread != "General" && _brainManager.GetBoundRepos().TryGetValue(activeThread, out var repoPath) && Directory.Exists(repoPath))
            {
                targetRepoPath = repoPath;
            }
            else if (!string.IsNullOrWhiteSpace(job.WorkingDir) && Directory.Exists(job.WorkingDir))
            {
                targetRepoPath = job.WorkingDir;
            }

            var route = ModelRouterService.ResolveRoute(
                settings,
                job.Prompt,
                hasImages: false,
                hasBoundRepo: !string.IsNullOrWhiteSpace(targetRepoPath),
                isBackgroundMaintenance: false);

            IAiProvider provider = route.Provider;
            string apiKey = route.ApiKey;
            bool requiresKey = provider is not OpenAiCompatibleProvider openAi || !openAi.IsLocalEndpoint;
            if (requiresKey && (string.IsNullOrWhiteSpace(apiKey) || apiKey == "Enter your Key here!"))
            {
                throw new InvalidOperationException($"Missing API Key for {route.ProviderName}.");
            }

            var todoFolders = _brainManager.GetTodoScanFolders(activeThread, settings.ObsidianVaultPath);
            string standardContext = ContextManager.BuildCompactContext(settings, job.Prompt, lastStatus, todoFolders, targetRepoPath);
            string memoryContext = _brainManager.GetMemoryNetworkContext(job.Prompt, activeThread);
            string skillsCatalog = _brainManager.BuildSkillsCatalogSummary();

            var systemBuilder = new System.Text.StringBuilder();
            systemBuilder.AppendLine("[Background Agent Mode] You are executing an asynchronous background job. Be thorough, factual, and concise.");
            if (!string.IsNullOrWhiteSpace(memoryContext)) systemBuilder.AppendLine(memoryContext);
            if (!string.IsNullOrWhiteSpace(standardContext)) systemBuilder.AppendLine(standardContext);
            systemBuilder.AppendLine(activeThread != "General"
                ? SlimeToolManager.GetToolInstructions(targetRepoPath)
                : SlimeToolManager.GetMemoryToolInstructions());
            if (!string.IsNullOrWhiteSpace(skillsCatalog)) systemBuilder.AppendLine(skillsCatalog);

            var turns = new List<AiConversationTurn> { AiConversationTurn.User(job.Prompt) };
            var tools = SlimeToolManager.GetNativeTools(activeThread, targetRepoPath);
            if (route.IsLocalFastModel)
            {
                tools = ModelRouterService.FilterToolsForFastLocalModel(tools);
            }
            else if (settings.McpServers != null && settings.McpServers.Count > 0)
            {
                var mcpTools = await _mcpClient.GetToolsAsync(settings.McpServers, ct);
                if (mcpTools.Count > 0) tools.AddRange(mcpTools);
            }

            var bgRunner = new SlimeAgentRunner();
            var runResult = await bgRunner.RunAsync(new SlimeAgentRunRequest
            {
                OriginalPrompt = job.Prompt,
                ActiveThread = activeThread,
                SystemContext = systemBuilder.ToString(),
                ConversationTurns = turns,
                Tools = tools,
                Provider = provider,
                ApiKey = apiKey,
                MaxRounds = 6,
                ProcessTurnAsync = async (agentResp, isFirstTurn) =>
                {
                    await _toolDispatchLock.WaitAsync(ct);
                    try
                    {
                        SlimeToolManager.CurrentObsidianVaultPath = settings.ObsidianVaultPath;
                        SlimeToolManager.CurrentReposRootPath = settings.ReposRootPath;
                        SlimeToolManager.CurrentWslReposRootPath = settings.WslReposRootPath ?? "";

                        string turnClean = SlimeToolManager.ProcessAgentResponse(
                            agentResp,
                            activeThread,
                            targetRepoPath,
                            _brainManager,
                            out string turnFollowUp,
                            out var pendingChecks,
                            out _);

                        if (pendingChecks.Count > 0)
                        {
                            turnFollowUp = await SlimeToolManager.RunCheckRequestsAsync(pendingChecks, targetRepoPath, activeThread, turnFollowUp);
                        }

                        // Run all independent read-only query batches in parallel
                        turnFollowUp = await ParallelToolExecutor.RunReadOnlyBatchesAsync(
                            turnFollowUp,
                            [
                                _ => ExecutePendingCalendarQueriesAsync(""),
                                _ => ExecutePendingGitHubQueriesAsync("", targetRepoPath),
                                _ => ExecutePendingWebQueriesAsync(""),
                                _ => ExecutePendingSlackQueriesAsync("")
                            ],
                            ct: ct);

                        // Mutating / external actions run sequentially (still protected by Human-in-the-Loop)
                        turnFollowUp = await ExecutePendingCalendarEventsAsync(turnFollowUp);
                        turnFollowUp = await ExecutePendingGitHubPrCommentsAsync(turnFollowUp, targetRepoPath);
                        turnFollowUp = await ExecutePendingSlackSendsAsync(turnFollowUp);
                        turnFollowUp = await ExecutePendingShellCommandsAsync(turnFollowUp, targetRepoPath);
                        turnFollowUp = await ExecuteMcpToolCallsAsync(agentResp, turnFollowUp);

                        return new SlimeAgentTurnOutput
                        {
                            CleanResponse = turnClean,
                            FollowUpPrompt = turnFollowUp
                        };
                    }
                    finally
                    {
                        _toolDispatchLock.Release();
                    }
                }
            }, ct);

            _usageTracker.Record(
                route.ProviderName,
                string.IsNullOrWhiteSpace(runResult.FallbackModelUsed) ? route.ModelLabel : runResult.FallbackModelUsed,
                route.Tier,
                job.Source,
                ContextManager.EstimateTokens(systemBuilder.ToString()) + ContextManager.EstimateTokens(job.Prompt),
                ContextManager.EstimateTokens(runResult.FinalResponse),
                route.IsLocalFastModel);

            _brainManager.SaveMessage(activeThread, "Slime", $"[Background: {job.Title}]\n{runResult.FinalResponse}");
            return runResult.FinalResponse;
        }

        private void RunStatusCheck()
        {
            if (isInteracting || VoiceService.IsSpeaking) return;

            string commandFile = Path.Combine(Path.GetTempPath(), "slime_command.txt");
            if (File.Exists(commandFile))
            {
                try
                {
                    string command = File.ReadAllText(commandFile).Trim();
                    if (!string.IsNullOrEmpty(command))
                    {
                        if (command == "OPEN_NOTES")
                        {
                            File.WriteAllText(commandFile, "");
                            TriggerOpenNotes();
                            return;
                        }
                        else if (command.StartsWith("ASK_AI:", StringComparison.OrdinalIgnoreCase))
                        {
                            File.WriteAllText(commandFile, "");
                            string prompt = command[7..];
                            ProcessAiRequest(prompt);
                            return;
                        }
                        else if (command.StartsWith("BIND_REPO:", StringComparison.OrdinalIgnoreCase))
                        {
                            File.WriteAllText(commandFile, "");
                            var parts = command[10..].Split('|');
                            if (parts.Length == 2)
                            {
                                var (ok, msg) = _brainManager.BindRepo(parts[0], parts[1]);
                                if (ok)
                                {
                                    RefreshGitHubWatchedRepos();
                                    ShowTempMessage($"Bound {msg} to this folder!", "CUTE", 4);
                                    PlaySounds("Idle.wav");
                                }
                                else
                                {
                                    ShowTempMessage($"Bind failed: {msg}", "ERROR", 6);
                                }
                            }
                            return;
                        }
                    }
                }
                catch { }
            }

            if (!File.Exists(statusFilePath)) return;

            try
            {
                string jsonContent = File.ReadAllText(statusFilePath).Trim();
                var data = JsonSerializer.Deserialize<SlimeData>(jsonContent);
                if (data is null) return;

                bool statusChanged = data.status != lastStatus;

                if (statusChanged)
                {
                    switch (data.status)
                    {
                        case "ERROR":
                        case "WARNING":
                            PlaySounds("Warning.wav"); break;
                        case "BREAK":
                            PlaySounds("Poke.wav"); break;
                        case "IDLE":
                            if (lastStatus == "AFK") PlaySounds("Poke.wav");
                            else if (lastStatus is "ERROR" or "WARNING") PlaySounds("Idle.wav");
                            break;
                    }
                    lastStatus = data.status;
                }

                if (!string.IsNullOrEmpty(data.text))
                {
                    SpeechText.Text = data.text;
                    SpeechBubble.Visibility = Visibility.Visible;

                    if (data.status == "IDLE")
                    {
                        var now = DateTime.Now;

                        if (now.Hour is >= 23 or < 5)
                        {
                            SpeechText.Text = "It's late. Slime is tired...";
                            data.status = "TIRED";
                        }
                        else if (now.DayOfWeek == DayOfWeek.Friday && now.Hour >= 15)
                        {
                            SpeechText.Text = "It's Friday! Friday! Yey!";
                            data.status = "STREAK";
                        }
                        else if (now.DayOfWeek == DayOfWeek.Monday && now.Hour < 9)
                        {
                            SpeechText.Text = "Monday... need coffee... ";
                            data.status = "TIRED";
                        }
                        else if (now.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
                        {
                            if (rng.Next(0, 10) == 0)
                            {
                                SpeechText.Text = "Working on the weekend? Really?";
                            }
                        }
                    }

                    SpeechText.Foreground = data.status switch
                    {
                        "ERROR" => Brushes.Red,
                        "WARNING" => Brushes.DarkOrange,
                        _ => Brushes.Black
                    };
                }
                else
                {
                    SpeechBubble.Visibility = Visibility.Collapsed;
                }

                if (statusChanged)
                {
                    ShowSlimeReaction(data.status, "");
                    if (!string.IsNullOrEmpty(data.text) && data.status is "ERROR" or "WARNING" or "BREAK")
                    {
                        TrySpeakEventMessage(data.text);
                    }
                }
            }
            catch { }
        }

        public void ApplySkin(string newSkin)
        {
            if (string.IsNullOrWhiteSpace(newSkin)) return;

            var resolved = SlimeSkinService.FindSkin(newSkin, AppDomain.CurrentDomain.BaseDirectory);
            currentSkin = resolved?.Id ?? newSkin.Trim();
            _activeSkin = resolved;

            var settings = LoadFullSettings();
            settings.CurrentSkin = currentSkin;
            bool wasExternal = ExternalAvatarService.IsWebView2Mode(settings) || (_externalAvatarController?.IsActive ?? false);
            if (wasExternal)
            {
                settings.AvatarRendererMode = ExternalAvatarService.RendererPaperDoll;
                _externalAvatarController?.Deactivate();
                if (SlimeImage != null) SlimeImage.Visibility = Visibility.Visible;
                if (SlimeImageBack != null) SlimeImageBack.Visibility = Visibility.Visible;
                _currentPlayingState = "";
            }
            SaveFullSettings(settings);

            string greeting = !string.IsNullOrWhiteSpace(resolved?.Manifest.Greeting)
                ? resolved.Manifest.Greeting!
                : currentSkin switch
                {
                    "Green" => "Goo-morning! Let's melt some bugs.",
                    "Pink" => "Fabulous! I feel... different.",
                    "Girl" => "I'm ready! Let's go!",
                    "Default" => "I'm blue dabidi dabida.",
                    _ => $"Switched to {resolved?.DisplayName ?? currentSkin}! Looking fresh!"
                };

            LoadAnimations();
            _avatarWindow?.RefreshSkins();
            StartMotionLoop();
            ShowTempMessage(greeting, "IDLE", 3);
        }

        public (bool Success, string Message) ImportSkinPackageAndApply(string packagePath)
        {
            var (ok, msg, skin) = SlimeSkinService.ImportPackage(packagePath);
            if (ok && skin != null)
            {
                ApplySkin(skin.Id);
                ShowTempMessage($"Ooh, new skin: {skin.DisplayName}!", "HURRAY", 4);
                return (true, msg);
            }

            ShowTempMessage($"Skin import failed: {msg}", "ERROR", 5);
            return (false, msg);
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Any(f =>
                    f.EndsWith(SlimeSkinService.PackageExtension, StringComparison.OrdinalIgnoreCase) ||
                    f.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase)))
                {
                    e.Effects = DragDropEffects.Copy;
                    e.Handled = true;
                    return;
                }
            }
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            string? pkg = files?.FirstOrDefault(f =>
                f.EndsWith(SlimeSkinService.PackageExtension, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(pkg))
            {
                ImportSkinPackageAndApply(pkg);
                return;
            }

            string? vrm = files?.FirstOrDefault(f =>
                f.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(vrm))
            {
                _ = ImportExternalAvatarAndApplyAsync(vrm);
            }
        }

        public string GetExternalAvatarStatus()
        {
            if (_externalAvatarController != null && _externalAvatarController.IsActive)
            {
                return _externalAvatarController.LastStatusMessage;
            }

            return "Paper-Doll active (0 MB WebView2 RAM)";
        }

        public async Task<(bool Success, string Message)> ImportExternalAvatarAndApplyAsync(string sourcePath)
        {
            var (ok, msg, model) = ExternalAvatarService.ImportModel(sourcePath);
            if (!ok || model == null)
            {
                ShowTempMessage($"Avatar import failed: {msg}", "ERROR", 5);
                return (false, msg);
            }

            var apply = await ApplyExternalAvatarModeAsync(true, model.Id);
            _avatarWindow?.RefreshExternalAvatars();
            if (apply.Success)
            {
                ShowTempMessage($"Loaded {model.KindLabel} avatar: {model.DisplayName}!", "HURRAY", 4);
                return (true, msg);
            }

            return apply;
        }

        public async Task<(bool Success, string Message)> ApplyExternalAvatarModeAsync(
            bool useWebView2,
            string? modelId = null,
            double? scale = null)
        {
            var settings = LoadFullSettings();
            double effectiveScale = Math.Clamp(scale ?? settings.ExternalAvatarScale, 0.5, 2.0);

            if (!useWebView2)
            {
                settings.AvatarRendererMode = ExternalAvatarService.RendererPaperDoll;
                settings.ExternalAvatarScale = effectiveScale;
                SaveFullSettings(settings);

                _externalAvatarController?.Deactivate();
                if (SlimeImage != null) SlimeImage.Visibility = Visibility.Visible;
                if (SlimeImageBack != null) SlimeImageBack.Visibility = Visibility.Visible;
                _currentPlayingState = "";
                LoadAnimations();
                ShowSlimeReaction("IDLE", "");
                _avatarWindow?.RefreshExternalAvatars();
                return (true, "Switched back to built-in Paper-Doll (WebView2 unloaded, 0 MB RAM).");
            }

            string targetId = !string.IsNullOrWhiteSpace(modelId)
                ? modelId.Trim()
                : settings.ExternalAvatarModelId;

            var model = ExternalAvatarService.FindModel(targetId)
                        ?? ExternalAvatarService.DiscoverModels().FirstOrDefault();

            if (model == null)
            {
                settings.AvatarRendererMode = ExternalAvatarService.RendererPaperDoll;
                SaveFullSettings(settings);
                return (false, "No Live2D or 3D VRM model found yet. Import a .vrm file or Live2D .zip first.");
            }

            settings.AvatarRendererMode = ExternalAvatarService.RendererWebView2;
            settings.ExternalAvatarModelId = model.Id;
            settings.ExternalAvatarScale = effectiveScale;
            SaveFullSettings(settings);

            EnsureExternalAvatarController();

            // Stop 2D/Paper-Doll animation loop and hide 2D layers while WebView2 renders
            _animationCts?.Cancel();
            DeactivatePaperDoll();
            if (SlimeImage != null) SlimeImage.Visibility = Visibility.Collapsed;
            if (SlimeImageBack != null) SlimeImageBack.Visibility = Visibility.Collapsed;

            bool activated = await _externalAvatarController!.ActivateAsync(model, effectiveScale);
            if (!activated)
            {
                // Roll back cleanly to built-in Paper-Doll so Slime never becomes invisible
                string errMsg = _externalAvatarController.LastStatusMessage;
                settings.AvatarRendererMode = ExternalAvatarService.RendererPaperDoll;
                SaveFullSettings(settings);
                if (SlimeImage != null) SlimeImage.Visibility = Visibility.Visible;
                if (SlimeImageBack != null) SlimeImageBack.Visibility = Visibility.Visible;
                _currentPlayingState = "";
                LoadAnimations();
                ShowSlimeReaction("IDLE", "");
                _avatarWindow?.RefreshExternalAvatars();
                return (false, errMsg);
            }

            _externalAvatarController.SendEmotion(string.IsNullOrWhiteSpace(_currentPlayingState) ? "IDLE" : _currentPlayingState);
            _avatarWindow?.RefreshExternalAvatars();
            return (true, $"Activated {model.KindLabel} avatar '{model.DisplayName}'.");
        }

        public void UpdateExternalAvatarScale(double scale, bool persist = true)
        {
            double clamped = Math.Clamp(scale, 0.5, 2.0);
            _externalAvatarController?.SendScale(clamped);
            if (persist)
            {
                var settings = LoadFullSettings();
                settings.ExternalAvatarScale = clamped;
                SaveFullSettings(settings);
            }
        }

        private void EnsureExternalAvatarController()
        {
            if (_externalAvatarController != null) return;

            _externalAvatarController = new WebView2AvatarController(ExternalAvatarHost);
            _externalAvatarController.ModelStatusChanged += (_, msg) =>
            {
                Dispatcher.BeginInvoke(() => _avatarWindow?.UpdateExternalAvatarStatus(msg));
            };
            _externalAvatarController.PointerDragRequested += () =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (Mouse.LeftButton != MouseButtonState.Pressed) return;
                    try { DragMove(); } catch { }
                });
            };
            _externalAvatarController.PokeRequested += () =>
            {
                Dispatcher.BeginInvoke(() => PokeSlime());
            };
            _externalAvatarController.OpenChatRequested += () =>
            {
                Dispatcher.BeginInvoke(() => OpenChatWindow());
            };
            _externalAvatarController.ContextMenuRequested += () =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (ContextMenu != null) ContextMenu.IsOpen = true;
                });
            };
        }

        private void UpdateExternalAvatarMotion(double t)
        {
            if (_externalAvatarController == null || !_externalAvatarController.IsActive) return;

            bool voiceSpeaking = VoiceService.IsSpeaking;
            bool isTalking = voiceSpeaking || DateTime.Now < _talkingUntil;
            double amplitude = 0.0;
            if (isTalking)
            {
                if (voiceSpeaking && VoiceService.HasLiveAmplitude)
                {
                    amplitude = VoiceService.CurrentSpeechAmplitude;
                }
                else
                {
                    amplitude = Math.Clamp(0.45 + 0.45 * Math.Sin(t * 15.0) + 0.15 * Math.Sin(t * 25.0), 0.0, 1.0);
                }
            }
            _externalAvatarController.SendLipSync(amplitude);

            if (GetCursorPos(out var cursor))
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                double cursorDipX = cursor.X / Math.Max(0.5, dpi.DpiScaleX);
                double cursorDipY = cursor.Y / Math.Max(0.5, dpi.DpiScaleY);
                double centerX = Left + Width * 0.5;
                double centerY = Top + Height * 0.65;
                double nx = Math.Clamp((cursorDipX - centerX) / 420.0, -1.0, 1.0);
                double ny = Math.Clamp((cursorDipY - centerY) / 360.0, -1.0, 1.0);
                _externalAvatarController.SendLookAt(nx, ny);
            }
        }

        public void OpenChatWindow(string? initialThread = null, GitHubWorkflowRun? failedRun = null, string? failedLog = null)
        {
            if (_chatWindow == null || !_chatWindow.IsLoaded)
            {
                _chatWindow = new ChatWindow(this, _brainManager, _calendarWatcher, _gitHubWatcher);
                _chatWindow.Closed += (s, e) => _chatWindow = null;
            }

            if (!string.IsNullOrEmpty(initialThread))
            {
                _chatWindow.SelectThread(initialThread);
            }

            if (failedRun != null)
            {
                _chatWindow.DisplayWorkflowFailure(failedRun, failedLog);
            }

            _chatWindow.SyncRuntimeState();
            _chatWindow.Show();
            if (_chatWindow.WindowState == WindowState.Minimized)
            {
                _chatWindow.WindowState = WindowState.Normal;
            }
            _chatWindow.Activate();
            SpeechBubble.Visibility = Visibility.Collapsed;
        }

        private void OnOpenChatClick(object sender, RoutedEventArgs e)
        {
            OpenChatWindow();
        }

        private void SpeechBubble_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_lastFailedRun != null)
            {
                var run = _lastFailedRun;
                var log = _lastFailedLogSnippet;
                _lastFailedRun = null;
                _lastFailedLogSnippet = null;
                OpenChatWindow(failedRun: run, failedLog: log);
            }
            else
            {
                OpenChatWindow();
            }
        }

        private void SaveSettings()
        {
            try
            {
                var settings = SlimeSettings.Load();
                settings.CurrentSkin = currentSkin;
                SlimeSettings.Save(settings);
            }
            catch { }
        }

        private void LoadSettings()
        {
            try
            {
                var settings = SlimeSettings.Load();
                currentSkin = settings.CurrentSkin ?? "Default";

                string provider = settings.SelectedProvider ?? "Gemini";
                GeminiCheck.IsChecked = (provider == "Gemini");
                ClaudeCheck.IsChecked = (provider == "Claude");
                _allowDesktopRoaming = settings.AllowDesktopRoaming;
                if (RoamingMenuItem != null) RoamingMenuItem.IsChecked = _allowDesktopRoaming;
            }
            catch { currentSkin = "Default"; }
        }

        private void OnViewNotesClick(object sender, RoutedEventArgs e)
        {
            TriggerOpenNotes();
        }

        private void OpenCli_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string targetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SlimeHelper", "bin");

                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/k slime",
                    UseShellExecute = true
                };
                System.Diagnostics.Process.Start(psi);

                ShowTempMessage("Spawning CLI companion!", "FUNNY", 3);
            }
            catch (Exception)
            {
                ShowTempMessage("Could not open CLI terminal.", "ERROR", 3);
            }
        }

        public void TriggerOpenNotes()
        {
            try
            {
                string commandFile = Path.Combine(Path.GetTempPath(), "slime_command.txt");
                File.WriteAllText(commandFile, "");

                var settings = LoadFullSettings();
                string targetPath = "";

                // Kolla om Obsidian-vault finns, annars öppna repos eller temp-mappen
                if (!string.IsNullOrEmpty(settings.ObsidianVaultPath) && Directory.Exists(settings.ObsidianVaultPath))
                {
                    targetPath = settings.ObsidianVaultPath;
                }
                else if (!string.IsNullOrEmpty(settings.ReposRootPath) && Directory.Exists(settings.ReposRootPath))
                {
                    targetPath = settings.ReposRootPath;
                }
                else
                {
                    targetPath = Path.GetTempPath();
                }

                // Öppna mappen i Utforskaren (eller Obsidian om det är ett vault)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = targetPath,
                    UseShellExecute = true
                });

                ShowTempMessage("Opening your notes/workspace!", "FUNNY", 3);
            }
            catch (Exception ex)
            {
                ShowTempMessage($"Oops! Couldn't open notes: {ex.Message}", "ERROR", 3);
            }
        }

        private void InstallCliToPath_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string targetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SlimeHelper", "bin");
                Directory.CreateDirectory(targetDir);

                // Look for SlimeCli.exe (standard build output) or legacy slime.exe, and install it as slime.exe so 'slime' works in PATH
                string? sourceExePath = null;
                string primaryExe = Path.Combine(baseDir, "SlimeCli.exe");
                string legacyExe = Path.Combine(baseDir, "slime.exe");
                if (File.Exists(primaryExe)) sourceExePath = primaryExe;
                else if (File.Exists(legacyExe)) sourceExePath = legacyExe;

                if (sourceExePath == null)
                {
                    ShowTempMessage("ERROR, SlimeCli.exe was not found in the application directory.", "ERROR", 4);
                    return;
                }

                File.Copy(sourceExePath, Path.Combine(targetDir, "slime.exe"), true);

                // Copy required .NET companion files alongside the apphost executable
                string[] companionFiles = { "SlimeCli.dll", "SlimeCli.runtimeconfig.json", "SlimeCli.deps.json" };
                foreach (var file in companionFiles)
                {
                    string sourcePath = Path.Combine(baseDir, file);
                    if (File.Exists(sourcePath))
                    {
                        File.Copy(sourcePath, Path.Combine(targetDir, file), true);
                    }
                }

                // Hämta nuvarande User PATH och lägg till mappen om den saknas
                string currentPath = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "";
                var paths = currentPath.Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();

                if (!paths.Any(p => string.Equals(p.Trim(), targetDir, StringComparison.OrdinalIgnoreCase)))
                {
                    paths.Add(targetDir);
                    string newPath = string.Join(";", paths);
                    Environment.SetEnvironmentVariable("Path", newPath, EnvironmentVariableTarget.User);
                }

                ShowTempMessage("CLI installed! Restart your terminal and run 'slime help'.", "FUNNY", 4);
            }
            catch (Exception ex)
            {
                ShowTempMessage($"Failed to install CLI: {ex.Message}", "ERROR", 4);
            }
            UpdateCliMenuItem();
        }

        private void UpdateCliMenuItem()
        {
            string targetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SlimeHelper", "bin");
            string exePath = Path.Combine(targetDir, "slime.exe");

            if (File.Exists(exePath))
            {
                CliMenuItem.Header = "Open Slime CLI";
                CliMenuItem.Click -= InstallCliToPath_Click;
                CliMenuItem.Click += OpenCli_Click;
            }
            else
            {
                CliMenuItem.Header = "Install CLI to PATH";
                CliMenuItem.Click -= OpenCli_Click;
                CliMenuItem.Click += InstallCliToPath_Click;
            }
        }

        // Skickar svaret tillbaka till CLI:t (om kommandot kom därifrån)
        private static void WriteCliResponse(string? requestId, string text, bool isError = false)
        {
            if (string.IsNullOrWhiteSpace(requestId)) return;
            try
            {
                string finalPath = Path.Combine(Path.GetTempPath(), $"slime_response_{requestId}.json");
                string tmpPath = finalPath + ".tmp";
                string json = JsonSerializer.Serialize(new { RequestId = requestId, Text = text, IsError = isError });
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, finalPath, true); // atomiskt, så CLI:t aldrig läser en halv fil
            }
            catch { }
        }

        public (GitHubWorkflowRun? Run, string? LogSnippet) GetLastFailedWorkflow() =>
            (_lastFailedRun, _lastFailedLogSnippet);

        public async Task<string> BuildDailyBriefingAsync(string? activeThread = null)
        {
            var settings = LoadFullSettings();
            string thread = string.IsNullOrWhiteSpace(activeThread) ? "General" : activeThread;
            var memory = _brainManager.LoadMemory();

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"☀️ Slime Daily Briefing — {DateTime.Now:yyyy-MM-dd (dddd) HH:mm}");
            sb.AppendLine($"• Status: {memory.GetStatusSummary()}");

            // 1. Calendar
            if (CalendarWatcher.HasCredentialsFile())
            {
                try
                {
                    var calTask = _calendarWatcher.GetUpcomingEventsSummaryAsync(2, 8);
                    if (await Task.WhenAny(calTask, Task.Delay(3000)) == calTask)
                    {
                        string? calSummary = await calTask;
                        if (!string.IsNullOrWhiteSpace(calSummary))
                        {
                            sb.AppendLine("\n📅 Upcoming Schedule (48h):");
                            sb.AppendLine(calSummary);
                        }
                    }
                }
                catch { }
            }

            // 2. Open To-Dos
            string[] scanFolders = _brainManager.GetTodoScanFolders(thread, settings.ObsidianVaultPath);
            var openTodos = NotesManager.ListUnfinishedTodos(scanFolders);
            sb.AppendLine($"\n📝 Open To-Do Tasks ({openTodos.Count}):");
            if (openTodos.Count == 0)
            {
                sb.AppendLine("- None! All caught up.");
            }
            else
            {
                foreach (var item in openTodos.Take(8))
                {
                    sb.AppendLine($"- #{item.Index}: {item.Text} ({Path.GetFileName(item.FilePath)})");
                }
                if (openTodos.Count > 8)
                {
                    sb.AppendLine($"- ... (+{openTodos.Count - 8} more)");
                }
            }

            // 3. Uncommitted Repositories
            var dirtyRepos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(settings.ReposRootPath) && Directory.Exists(settings.ReposRootPath))
            {
                foreach (var d in RepoScannerService.ScanDirtyRepos(settings.ReposRootPath)) dirtyRepos.Add(d);
            }
            foreach (var kv in _brainManager.GetBoundRepos())
            {
                if (!string.IsNullOrWhiteSpace(kv.Value) && Directory.Exists(Path.Combine(kv.Value, ".git")))
                {
                    var (st, _) = RepoScannerService.CheckGitStatus(kv.Value);
                    if (st == "DIRTY") dirtyRepos.Add($"{kv.Key} ({Path.GetFileName(kv.Value)})");
                }
            }
            sb.AppendLine(dirtyRepos.Count > 0
                ? $"\n📂 Uncommitted Changes: {string.Join(", ", dirtyRepos)}"
                : "\n📂 Git Status: All tracked repositories are clean.");

            // 4. Active Waiting-On Items
            var waitingOn = _brainManager.GetActiveWaitingOn();
            if (waitingOn.Count > 0)
            {
                sb.AppendLine($"\n⏳ Waiting On ({waitingOn.Count}):");
                foreach (var w in waitingOn.Take(6))
                {
                    int days = Math.Max(0, (int)(DateTimeOffset.Now - w.CreatedAt).TotalDays);
                    string age = days == 0 ? "today" : $"{days}d ago";
                    sb.AppendLine($"- [#{w.Id}] {w.WhoOrProject}: {w.Description} ({age})");
                }
            }

            // 5. Latest CI Failure alert
            if (_lastFailedRun != null)
            {
                string? repoName = GitHubService.TryGetRepoNameFromUrl(_lastFailedRun.HtmlUrl);
                sb.AppendLine($"\n🚨 Latest CI Alert: {_lastFailedRun.Name} failed on '{_lastFailedRun.HeadBranch}'{(repoName != null ? $" ({repoName})" : "")}. Type `/gh fix` to diagnose!");
            }

            // 6. Slack Unanswered @Mentions & DMs
            if (!string.IsNullOrWhiteSpace(SlackService.ResolveToken(settings.SlackToken)))
            {
                try
                {
                    var slackTask = _slackWatcher.RefreshUnansweredAsync(lookbackHours: 72, maxItems: 6);
                    if (await Task.WhenAny(slackTask, Task.Delay(3500)) == slackTask)
                    {
                        var slackItems = await slackTask;
                        sb.AppendLine($"\n💬 Slack — Unanswered @Mentions & DMs ({slackItems.Count}):");
                        if (slackItems.Count == 0)
                        {
                            sb.AppendLine("- All @mentions and DMs answered!");
                        }
                        else
                        {
                            foreach (var si in slackItems.Take(5))
                            {
                                string kind = si.Kind == "mention" ? "@mention" : "DM";
                                string shortText = si.Text.Length > 90 ? si.Text[..87] + "..." : si.Text;
                                sb.AppendLine($"- [{kind}] {si.SenderName} in {si.ChannelName} ({si.FormatAge()}): \"{shortText}\"");
                            }
                        }
                    }
                }
                catch { }
            }

            return sb.ToString().TrimEnd();
        }

        public (byte[]? PngBytes, int Width, int Height, string WindowLabel) CaptureLastActiveWindowPng() =>
            _activityWatcher.CaptureLastActiveWindowPng();

        public (byte[]? PngBytes, int Width, int Height, string WindowLabel) CaptureScreenPng(bool fullScreen = false) =>
            _activityWatcher.CaptureScreenPng(fullScreen);

        public async Task<string> BuildEndOfDayAndStandupReportAsync(string? activeThread = null)
        {
            var settings = LoadFullSettings();
            string thread = string.IsNullOrWhiteSpace(activeThread) ? "General" : activeThread;
            var now = DateTime.Now;

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"🏁 End-of-Day Wrap-Up & Standup — {now:yyyy-MM-dd (dddd)}");

            // 1. Completed To-Dos (- [x]) from files modified today
            string[] scanFolders = _brainManager.GetTodoScanFolders(thread, settings.ObsidianVaultPath);
            var completedTodos = NotesManager.ListCompletedTodos(onlyModifiedToday: true, scanFolders);
            sb.AppendLine($"\n✅ Completed Tasks Today ({completedTodos.Count}):");
            if (completedTodos.Count == 0)
            {
                sb.AppendLine("- (No '- [x]' items recorded today yet)");
            }
            else
            {
                foreach (var item in completedTodos.TakeLast(10))
                {
                    sb.AppendLine($"- [x] {item.Text}");
                }
            }

            // 2. Today's Git commits across bound repos
            var todayCommits = new List<string>();
            foreach (var kv in _brainManager.GetBoundRepos())
            {
                if (string.IsNullOrWhiteSpace(kv.Value) || !Directory.Exists(Path.Combine(kv.Value, ".git")))
                    continue;

                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "git",
                        Arguments = "log --since=\"00:00\" --oneline -n 8",
                        WorkingDirectory = kv.Value,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var proc = Process.Start(psi);
                    if (proc != null)
                    {
                        string outText = await proc.StandardOutput.ReadToEndAsync();
                        proc.WaitForExit(2500);
                        if (!string.IsNullOrWhiteSpace(outText))
                        {
                            foreach (var line in outText.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                            {
                                todayCommits.Add($"[{kv.Key}] {line.Trim()}");
                            }
                        }
                    }
                }
                catch { }
            }

            if (todayCommits.Count > 0)
            {
                sb.AppendLine($"\n💻 Today's Git Commits ({todayCommits.Count}):");
                foreach (var c in todayCommits.Take(10))
                {
                    sb.AppendLine($"- {c}");
                }
            }

            // 3. Open To-Dos for Next / Tomorrow
            var openTodos = NotesManager.ListUnfinishedTodos(scanFolders);
            sb.AppendLine($"\n🎯 Next Up / Open Tasks ({openTodos.Count}):");
            if (openTodos.Count == 0)
            {
                sb.AppendLine("- All tasks cleared!");
            }
            else
            {
                foreach (var item in openTodos.Take(6))
                {
                    sb.AppendLine($"- #{item.Index} [ ] {item.Text}");
                }
            }

            // 4. Waiting On / Blockers
            var waitingOn = _brainManager.GetActiveWaitingOn();
            sb.AppendLine($"\n⏳ Waiting On / Blockers ({waitingOn.Count}):");
            if (waitingOn.Count == 0)
            {
                sb.AppendLine("- No active blockers or Waiting-On items.");
            }
            else
            {
                foreach (var w in waitingOn)
                {
                    int days = Math.Max(0, (int)(DateTimeOffset.Now - w.CreatedAt).TotalDays);
                    sb.AppendLine($"- [#{w.Id}] {w.WhoOrProject}: {w.Description} ({days}d)");
                }
            }

            // 4b. Unanswered Slack @Mentions & DMs before wrapping up the day
            if (!string.IsNullOrWhiteSpace(SlackService.ResolveToken(settings.SlackToken)))
            {
                var cachedSlack = _slackWatcher.LatestUnansweredItems;
                if (cachedSlack.Count > 0)
                {
                    sb.AppendLine($"\n💬 Unanswered Slack @Mentions & DMs ({cachedSlack.Count}):");
                    foreach (var si in cachedSlack.Take(5))
                    {
                        string kind = si.Kind == "mention" ? "@mention" : "DM";
                        string shortText = si.Text.Length > 90 ? si.Text[..87] + "..." : si.Text;
                        sb.AppendLine($"- [{kind}] {si.SenderName} in {si.ChannelName} ({si.FormatAge()}): \"{shortText}\"");
                    }
                }
            }

            // 5. Copy-Paste Ready Standup Snippet
            string doneSummary = completedTodos.Count > 0
                ? string.Join("; ", completedTodos.Take(3).Select(t => t.Text))
                : (todayCommits.Count > 0 ? string.Join("; ", todayCommits.Take(3)) : "Progressed ongoing tasks & meetings");
            string nextSummary = openTodos.Count > 0
                ? string.Join("; ", openTodos.Take(3).Select(t => t.Text))
                : "Continue planned sprint items";
            string blockerSummary = waitingOn.Count > 0
                ? string.Join("; ", waitingOn.Take(3).Select(w => $"{w.WhoOrProject}: {w.Description}"))
                : "None";

            sb.AppendLine("\n📋 Copy-Paste Daily Standup:");
            sb.AppendLine("```");
            sb.AppendLine($"• Done: {doneSummary}");
            sb.AppendLine($"• Next: {nextSummary}");
            sb.AppendLine($"• Waiting On / Blockers: {blockerSummary}");
            sb.AppendLine("```");

            return sb.ToString().TrimEnd();
        }

        public async Task<string> BuildWeekOverviewAsync(string? activeThread = null)
        {
            var settings = LoadFullSettings();
            string thread = string.IsNullOrWhiteSpace(activeThread) ? "General" : activeThread;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"📆 7-Day Executive Week Overview — from {DateTime.Now:yyyy-MM-dd (dddd)}");

            if (CalendarWatcher.HasCredentialsFile())
            {
                try
                {
                    var calTask = _calendarWatcher.GetUpcomingEventsSummaryAsync(7, 30);
                    if (await Task.WhenAny(calTask, Task.Delay(3500)) == calTask)
                    {
                        string? calSummary = await calTask;
                        sb.AppendLine("\n📅 Next 7 Days in Google Calendar:");
                        sb.AppendLine(string.IsNullOrWhiteSpace(calSummary) ? "- No calendar events scheduled." : calSummary);
                    }
                }
                catch { }
            }
            else
            {
                sb.AppendLine("\n📅 Google Calendar: Not connected (place credentials.json to enable live schedule).");
            }

            string[] scanFolders = _brainManager.GetTodoScanFolders(thread, settings.ObsidianVaultPath);
            var openTodos = NotesManager.ListUnfinishedTodos(scanFolders);
            sb.AppendLine($"\n📝 Open Priorities ({openTodos.Count}):");
            foreach (var t in openTodos.Take(8))
            {
                sb.AppendLine($"- #{t.Index} [ ] {t.Text}");
            }

            var waitingOn = _brainManager.GetActiveWaitingOn();
            if (waitingOn.Count > 0)
            {
                sb.AppendLine($"\n⏳ Waiting On ({waitingOn.Count}):");
                foreach (var w in waitingOn)
                {
                    int days = Math.Max(0, (int)(DateTimeOffset.Now - w.CreatedAt).TotalDays);
                    sb.AppendLine($"- [#{w.Id}] {w.WhoOrProject}: {w.Description} ({days}d)");
                }
            }

            var reminders = _brainManager.GetActiveReminders();
            if (reminders.Count > 0)
            {
                sb.AppendLine($"\n⏰ Scheduled Reminders ({reminders.Count}):");
                foreach (var r in reminders)
                {
                    sb.AppendLine($"- [{r.DueAt:yyyy-MM-dd HH:mm}] {r.Message}");
                }
            }

            return sb.ToString().TrimEnd();
        }

        public async Task<(bool Success, string FilePath, string Message, string Report)> SaveEndOfDayToDailyNoteAsync(string? activeThread = null)
        {
            string report = await BuildEndOfDayAndStandupReportAsync(activeThread);
            var settings = LoadFullSettings();
            var (ok, path, msg) = ObsidianService.AppendToDailyNote(
                settings.ObsidianVaultPath,
                report,
                _brainManager.GetGeneralNotesFolder());
            return (ok, path, msg, report);
        }

        private void RunStartupAlertsCheck()
        {
            try
            {
                string alertSummary = _brainManager.BuildStartupAlertsSummary(staleWaitingDaysThreshold: 3);
                if (!string.IsNullOrWhiteSpace(alertSummary))
                {
                    ShowTempMessage(alertSummary, "NOTES", 10);
                    _chatWindow?.AddSystemMessage(alertSummary);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Startup alerts check error: {ex.Message}");
            }

            StartDiscordBridgeIfConfigured();
        }

        public bool IsDiscordBridgeRunning => _discordBridge.IsRunning;

        public void OpenSettingsWindow()
        {
            var dlg = new SettingsWindow(this, _brainManager) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                ShowTempMessage("Settings saved and applied!", "CUTE", 4);
            }
        }

        private void OnOpenSettingsWindowClick(object sender, RoutedEventArgs e)
        {
            OpenSettingsWindow();
        }

        public void RefreshPhase5MenuChecks(SlimeSettings? existingSettings = null)
        {
            try
            {
                var settings = existingSettings ?? LoadFullSettings();
                if (GeminiCheck != null) GeminiCheck.IsChecked = string.Equals(settings.SelectedProvider, "Gemini", StringComparison.OrdinalIgnoreCase);
                if (ClaudeCheck != null) ClaudeCheck.IsChecked = string.Equals(settings.SelectedProvider, "Claude", StringComparison.OrdinalIgnoreCase);
                if (OpenAiCheck != null) OpenAiCheck.IsChecked = string.Equals(settings.SelectedProvider, "OpenAI", StringComparison.OrdinalIgnoreCase);
                if (VoiceTtsMenuItem != null) VoiceTtsMenuItem.IsChecked = settings.VoiceTtsEnabled;
                if (ApprovalGateMenuItem != null) ApprovalGateMenuItem.IsChecked = settings.RequireApprovalForSensitiveActions;

                _allowDesktopRoaming = settings.AllowDesktopRoaming;
                if (RoamingMenuItem != null) RoamingMenuItem.IsChecked = _allowDesktopRoaming;
                SlimeToolManager.CurrentObsidianVaultPath = settings.ObsidianVaultPath ?? "";
                SlimeToolManager.CurrentReposRootPath = settings.ReposRootPath ?? "";
                SlimeToolManager.CurrentWslReposRootPath = settings.WslReposRootPath ?? "";
            }
            catch { }
        }

        private void OnToggleVoiceTtsClick(object sender, RoutedEventArgs e)
        {
            var settings = LoadFullSettings();
            settings.VoiceTtsEnabled = VoiceTtsMenuItem.IsChecked;
            SaveFullSettings(settings);
            if (!settings.VoiceTtsEnabled) VoiceService.StopSpeaking();
            ShowTempMessage(settings.VoiceTtsEnabled ? "Voice TTS enabled!" : "Voice TTS disabled.", "NOTES", 3);
        }

        private void OnToggleApprovalGateClick(object sender, RoutedEventArgs e)
        {
            var settings = LoadFullSettings();
            settings.RequireApprovalForSensitiveActions = ApprovalGateMenuItem.IsChecked;
            SaveFullSettings(settings);
            ShowTempMessage(
                settings.RequireApprovalForSensitiveActions ? "Approval prompts enabled!" : "Optional approval prompts disabled.",
                "NOTES",
                3);
        }

        private const int PttHotkeyId = 0x534C; // "SL"
        private const int QuickBarHotkeyId = 0x5351; // "SQ"
        private System.Windows.Interop.HwndSource? _hotkeyHwndSource;
        private IntPtr _hotkeyHwnd = IntPtr.Zero;
        private bool _pttHotkeyRegistered;
        private bool _quickBarHotkeyRegistered;
        private QuickBarWindow? _quickBarWindow;
        private AgentHookHubService? _agentHookHub;
        public string ActivePttHotkeyLabel { get; private set; } = GlobalHotkeyHelper.DefaultPttHotkey;
        public string ActiveQuickBarHotkeyLabel { get; private set; } = "Alt+Space";

        private void OnMainWindowSourceInitialized(object? sender, EventArgs e)
        {
            var helper = new System.Windows.Interop.WindowInteropHelper(this);
            _hotkeyHwnd = helper.Handle;
            _hotkeyHwndSource = System.Windows.Interop.HwndSource.FromHwnd(_hotkeyHwnd);
            _hotkeyHwndSource?.AddHook(WndProcHotkeyHook);

            var s = LoadFullSettings();
            RegisterPttHotkey(s.VoicePttHotkey);
            if (s.QuickBarEnabled)
            {
                RegisterQuickBarHotkey(s.QuickBarHotkey);
            }
        }

        public bool RegisterPttHotkey(string? hotkeySpec)
        {
            UnregisterPttHotkey();
            if (_hotkeyHwnd == IntPtr.Zero) return false;

            string spec = string.IsNullOrWhiteSpace(hotkeySpec) ? GlobalHotkeyHelper.DefaultPttHotkey : hotkeySpec.Trim();
            if (!GlobalHotkeyHelper.TryParse(spec, out uint mods, out uint vk))
            {
                spec = GlobalHotkeyHelper.DefaultPttHotkey;
                GlobalHotkeyHelper.TryParse(spec, out mods, out vk);
            }

            _pttHotkeyRegistered = GlobalHotkeyHelper.RegisterHotKey(
                _hotkeyHwnd,
                PttHotkeyId,
                mods | GlobalHotkeyHelper.MOD_NOREPEAT,
                vk);
            ActivePttHotkeyLabel = spec;
            return _pttHotkeyRegistered;
        }

        private void UnregisterPttHotkey()
        {
            if (_pttHotkeyRegistered && _hotkeyHwnd != IntPtr.Zero)
            {
                try { GlobalHotkeyHelper.UnregisterHotKey(_hotkeyHwnd, PttHotkeyId); } catch { }
                _pttHotkeyRegistered = false;
            }
        }

        public bool RegisterQuickBarHotkey(string? hotkeySpec)
        {
            UnregisterQuickBarHotkey();
            if (_hotkeyHwnd == IntPtr.Zero) return false;

            string spec = string.IsNullOrWhiteSpace(hotkeySpec) ? "Alt+Space" : hotkeySpec.Trim();
            if (!GlobalHotkeyHelper.TryParse(spec, out uint mods, out uint vk))
            {
                spec = "Alt+Space";
                GlobalHotkeyHelper.TryParse(spec, out mods, out vk);
            }

            _quickBarHotkeyRegistered = GlobalHotkeyHelper.RegisterHotKey(
                _hotkeyHwnd,
                QuickBarHotkeyId,
                mods | GlobalHotkeyHelper.MOD_NOREPEAT,
                vk);
            ActiveQuickBarHotkeyLabel = spec;
            return _quickBarHotkeyRegistered;
        }

        public void UnregisterQuickBarHotkey()
        {
            if (_quickBarHotkeyRegistered && _hotkeyHwnd != IntPtr.Zero)
            {
                try { GlobalHotkeyHelper.UnregisterHotKey(_hotkeyHwnd, QuickBarHotkeyId); } catch { }
                _quickBarHotkeyRegistered = false;
            }
        }

        public async Task ToggleQuickBarAsync()
        {
            if (_servicesDisposed) return;

            if (_quickBarWindow != null && _quickBarWindow.IsVisible)
            {
                _quickBarWindow.Hide();
                return;
            }

            var settings = LoadFullSettings();
            DesktopCapturedContext captured = await DesktopContextCapture.CaptureForegroundAsync(
                settings.ActivityTimelineExcludedPatterns);

            _quickBarWindow ??= new QuickBarWindow(this);
            _quickBarWindow.OpenWithContext(captured, ActiveQuickBarHotkeyLabel);
        }

        public void OpenOrFocusChatWindow()
        {
            OpenChatWindow();
        }

        public void ExecuteQuickBarCommand(
            QuickBarParsedCommand parsed,
            DesktopCapturedContext? context,
            Action<string> onStatusOrChunk,
            Action<string> onCompleted)
        {
            try
            {
                switch (parsed.Kind)
                {
                    case QuickBarActionKind.Note:
                    {
                        if (string.IsNullOrWhiteSpace(parsed.Payload))
                        {
                            onCompleted("Usage: /note <your note text>");
                            return;
                        }
                        string noteContent = context != null && context.HasSelection
                            ? $"{parsed.Payload}\n\n> Context ({context.ProcessName}):\n> {context.SelectedText}"
                            : parsed.Payload;
                        string notesFile = Path.Combine(_brainManager.GetGeneralNotesFolder(), "quick_notes.md");
                        Directory.CreateDirectory(Path.GetDirectoryName(notesFile)!);
                        File.AppendAllText(notesFile, $"\n- [{DateTime.Now:yyyy-MM-dd HH:mm}] {noteContent}\n");
                        GrantProgressionXp("note_or_todo", celebrateBurst: true);
                        ShowTempMessage("Saved quick note!", "NOTES", 3, speakIfTtsEnabled: false);
                        onCompleted($"📝 Saved note to quick_notes.md:\n{parsed.Payload}");
                        return;
                    }

                    case QuickBarActionKind.Remind:
                    {
                        if (string.IsNullOrWhiteSpace(parsed.Payload))
                        {
                            onCompleted("Usage: /remind in 20m <message>");
                            return;
                        }
                        var (whenPart, msgPart) = SlimeBrainManager.SplitReminderCommand(parsed.Payload);
                        var (ok, msg, _) = _brainManager.AddReminder(whenPart, msgPart);
                        if (ok) GrantProgressionXp("note_or_todo", celebrateBurst: true);
                        onCompleted(ok ? $"⏰ {msg}" : $"⚠️ {msg}");
                        return;
                    }

                    case QuickBarActionKind.Brief:
                    {
                        onStatusOrChunk("Building your daily briefing...");
                        ProcessAiRequest(
                            "Give me a concise daily briefing of my upcoming meetings, reminders, and active priorities.",
                            source: "QuickBar",
                            onCompleted: onCompleted);
                        return;
                    }

                    case QuickBarActionKind.Screen:
                    {
                        onStatusOrChunk("Capturing screen...");
                        var (pngBytes, _, _, label) = CaptureScreenPng(fullScreen: false);
                        var images = pngBytes is { Length: > 0 }
                            ? new List<AiImageAttachment> { new("image/png", Convert.ToBase64String(pngBytes), label) }
                            : null;
                        string prompt = string.IsNullOrWhiteSpace(parsed.Payload)
                            ? "Look at my screen and tell me what's going on or if anything needs attention."
                            : parsed.Payload;
                        ProcessAiRequest(prompt, source: "QuickBar", images: images, onCompleted: onCompleted);
                        return;
                    }

                    case QuickBarActionKind.Skill:
                    {
                        string prompt = string.IsNullOrWhiteSpace(parsed.Payload)
                            ? "List my available Slime skills."
                            : $"Use the relevant skill for: {parsed.Payload}";
                        string augmented = DesktopContextCapture.BuildAugmentedPrompt(prompt, context);
                        ProcessAiRequest(augmented, source: "QuickBar", onCompleted: onCompleted);
                        return;
                    }

                    default:
                    {
                        if (string.IsNullOrWhiteSpace(parsed.Payload))
                        {
                            onCompleted("");
                            return;
                        }
                        string augmented = DesktopContextCapture.BuildAugmentedPrompt(parsed.Payload, context);
                        ProcessAiRequest(augmented, source: "QuickBar", onCompleted: onCompleted);
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                onCompleted($"⚠️ Quick Bar error: {ex.Message}");
            }
        }

        public void StartAgentHookHub()
        {
            if (_agentHookHub != null && _agentHookHub.IsRunning) return;
            _agentHookHub?.Dispose();
            _agentHookHub = new AgentHookHubService(HandleAgentHookRequestAsync);
            _agentHookHub.Start();
        }

        public void StopAgentHookHub()
        {
            try { _agentHookHub?.Dispose(); } catch { }
            _agentHookHub = null;
        }

        public string BuildAgentHooksStatusReport()
        {
            var s = LoadFullSettings();
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("🗼 Agent Control Tower (#22)");
            sb.AppendLine($"• Status: {(_agentHookHub?.IsRunning == true ? "Listening (pipe: " + AgentHookHubService.PipeName + ")" : "Stopped")}");
            sb.AppendLine($"• Safe-command auto-approve: {(s.AgentHookAutoApproveSafeCommands ? "ON" : "OFF (ask every time)")}");

            var entries = _agentHookHub?.GetRecentEntries(8) ?? [];
            if (entries.Count > 0)
            {
                sb.AppendLine("\nRecent hook events:");
                foreach (var e in entries)
                {
                    sb.AppendLine($"• [{e.TimestampUtc.ToLocalTime():HH:mm:ss}] {e.Agent} ({e.Event}) → {e.Decision} ({e.Source}) — {e.Summary}");
                }
            }
            else
            {
                sb.AppendLine("\nNo hook events received yet in this session.");
            }

            sb.AppendLine("\nAdd this to `~/.claude/settings.json` to connect Claude Code:");
            sb.AppendLine("```json");
            sb.AppendLine(AgentHookPolicy.BuildClaudeHooksSnippet().Trim());
            sb.AppendLine("```");
            return sb.ToString();
        }

        private async Task<AgentHookDecision> HandleAgentHookRequestAsync(AgentHookRequest req)
        {
            var settings = LoadFullSettings();
            string ev = (req.Event ?? "notification").Trim().ToLowerInvariant();
            string summary = AgentHookPolicy.FormatNotificationSummary(req);

            if (ev is "stop" or "notification")
            {
                string emotion = ev == "stop" ? "HURRAY" : "NOTES";
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_servicesDisposed) return;
                    PlaySounds(ev == "stop" ? "Idle.wav" : "Poke.wav");
                    ShowTempMessage(summary, emotion, 7);
                    _chatWindow?.AddSystemMessage($"🗼 {summary}");
                    PublishAutomationEvent(new SlimeEvent(
                        ev == "stop" ? "agent_finished" : "agent_notification",
                        AgentHookPolicy.FormatAgentName(req.Agent),
                        summary));
                    if (ev == "stop") GrantProgressionXp("agent_stop");
                });
                return new AgentHookDecision { Decision = "ack", Reason = "Notified user.", Source = "ack" };
            }

            // Permission request gatekeeper
            if (AgentHookPolicy.CanAutoApprove(req, settings.AgentHookAutoApproveSafeCommands, settings.AgentHookSafeCommandPrefixes))
            {
                string autoMsg = $"Auto-approved safe command for {AgentHookPolicy.FormatAgentName(req.Agent)}: {req.Command}";
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_servicesDisposed) return;
                    ShowTempMessage(autoMsg, "STREAK", 4, speakIfTtsEnabled: false);
                    _chatWindow?.AddSystemMessage($"✅ {autoMsg}");
                });
                return new AgentHookDecision
                {
                    Decision = "allow",
                    Reason = "Matched configured safe command whitelist.",
                    Source = "whitelist"
                };
            }

            // Announce to user and request explicit HITL approval on desktop
            await Dispatcher.InvokeAsync(() =>
            {
                if (_servicesDisposed) return;
                PlaySounds("Warning.wav");
                ShowTempMessage(summary, "WARNING", 8);
                _chatWindow?.AddSystemMessage($"🗼 Permission requested: {summary}");
            });

            bool approved = false;
            string source = "user_ui";
            await Dispatcher.InvokeAsync(() =>
            {
                if (_servicesDisposed) return;
                string detail = !string.IsNullOrWhiteSpace(req.Command)
                    ? $"Agent: {AgentHookPolicy.FormatAgentName(req.Agent)}\nProject: {req.Project ?? "(unknown)"}\nTool: {req.ToolName ?? "Command"}\n\nCommand:\n{req.Command}\n\nAllow this action?"
                    : $"{summary}\n\nAllow this action?";
                try { Activate(); } catch { }
                var result = MessageBox.Show(
                    this,
                    detail,
                    "Slime Agent Control Tower — Permission Request",
                    MessageBoxButton.YesNo,
                    AgentHookPolicy.IsDestructiveOrChained(req.Command) ? MessageBoxImage.Warning : MessageBoxImage.Question);
                approved = result == MessageBoxResult.Yes;
            });

            return new AgentHookDecision
            {
                Decision = approved ? "allow" : "deny",
                Reason = approved ? "Approved by user in Slime Control Tower." : "Denied by user in Slime Control Tower.",
                Source = source
            };
        }

        public void ConfigureMousePttButton(string? mouseButtonSetting)
        {
            _mousePttWatcher.Configure(mouseButtonSetting);
        }

        private const int MinMouseHoldDurationMs = 250;

        private void OnMousePushToTalkPressed()
        {
            Dispatcher.InvokeAsync(StartMouseHoldPushToTalk);
        }

        private void OnMousePushToTalkReleased()
        {
            Dispatcher.InvokeAsync(StopMouseHoldPushToTalk);
        }

        private void StartMouseHoldPushToTalk()
        {
            if (VoiceService.IsRecording) return;

            var settings = LoadFullSettings();
            if (!TryStartPushToTalkRecording(settings, enableVadAutoStop: false, fromChatButton: false, isMouseHold: true))
            {
                return;
            }

            _isMouseHoldRecording = true;
            _mouseHoldStartedUtc = DateTime.UtcNow;
        }

        private void StopMouseHoldPushToTalk()
        {
            bool wasMouseHold = _isMouseHoldRecording;
            _isMouseHoldRecording = false;
            if (!wasMouseHold || !VoiceService.IsRecording) return;

            // Ignore brief accidental side-button clicks without triggering STT or chat noise.
            if ((DateTime.UtcNow - _mouseHoldStartedUtc).TotalMilliseconds < MinMouseHoldDurationMs)
            {
                VoiceService.StopRecordingAndGetWavBytes(trimSilence: false);
                _chatWindow?.ResetPushToTalkButtonUi();
                ShowTempMessage("Hold the side button while speaking.", "IDLE", 2, speakIfTtsEnabled: false);
                return;
            }

            StopPushToTalkAndProcess(requestedThread: null, fromChatButton: false);
        }

        private IntPtr WndProcHotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == GlobalHotkeyHelper.WM_HOTKEY)
            {
                int id = wParam.ToInt32();
                if (id == PttHotkeyId)
                {
                    handled = true;
                    Dispatcher.InvokeAsync(ToggleGlobalPushToTalk);
                }
                else if (id == QuickBarHotkeyId)
                {
                    handled = true;
                    _ = Dispatcher.InvokeAsync(ToggleQuickBarAsync);
                }
            }
            return IntPtr.Zero;
        }

        private void OnVoiceAutoStoppedBySilence()
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (VoiceService.IsRecording)
                {
                    _isMouseHoldRecording = false;
                    StopPushToTalkAndProcess(requestedThread: null, fromChatButton: false);
                }
            });
        }

        private void ToggleGlobalPushToTalk() => TogglePushToTalk();

        public void TogglePushToTalk(string? requestedThread = null, bool fromChatButton = false)
        {
            var settings = LoadFullSettings();
            if (!VoiceService.IsRecording)
            {
                TryStartPushToTalkRecording(settings, enableVadAutoStop: settings.VoiceVadAutoStopEnabled, fromChatButton: fromChatButton, isMouseHold: false);
            }
            else
            {
                _isMouseHoldRecording = false;
                StopPushToTalkAndProcess(requestedThread, fromChatButton);
            }
        }

        private AiImageAttachment? _pendingVoiceScreenCapture;
        private bool _handsFreeCallActive;
        public bool IsHandsFreeCallActive => _handsFreeCallActive;

        public void SetHandsFreeCallMode(bool enabled)
        {
            if (_servicesDisposed) return;
            _handsFreeCallActive = enabled;
            if (enabled)
            {
                ArmHandsFreeListening();
            }
            else if (VoiceService.IsRecording)
            {
                VoiceService.StopRecordingAndGetWavBytes(trimSilence: false);
                _chatWindow?.ResetPushToTalkButtonUi();
            }
        }

        private void ArmHandsFreeListening()
        {
            if (_servicesDisposed || !_handsFreeCallActive || VoiceService.IsRecording || _isTranscribingVoice || _isAiBusy)
                return;

            var settings = LoadFullSettings();
            var stt = SttProviderFactory.Resolve(settings);
            bool canFallbackGemini = string.Equals(settings.SelectedProvider, "Gemini", StringComparison.OrdinalIgnoreCase);
            if (stt == null && !canFallbackGemini)
            {
                _handsFreeCallActive = false;
                ShowTempMessage("Configure an STT provider in /settings before starting Voice Call Mode.", "UNSURE", 4, speakIfTtsEnabled: false);
                return;
            }

            // Do not silence active TTS when re-arming — BargeInDetector will interrupt TTS only when the user actually speaks
            var (ok, _) = VoiceService.StartRecording(
                enableVadAutoStop: true,
                autoStopSilenceMs: 1300,
                maxNoSpeechMs: 45000,
                maxRecordingMs: 60000,
                silenceActiveTts: false);

            if (ok)
            {
                _chatWindow?.SetPushToTalkRecordingUi();
            }
        }

        private bool TryStartPushToTalkRecording(SlimeSettings settings, bool enableVadAutoStop, bool fromChatButton, bool isMouseHold)
        {
            if (_isTranscribingVoice)
            {
                const string msg = "⏳ Still transcribing your previous voice message...";
                ShowTempMessage(msg, "THINKING", 3, speakIfTtsEnabled: false);
                _chatWindow?.AddSystemMessage(msg);
                return false;
            }

            if (_isAiBusy)
            {
                const string msg = "⏳ Slime is busy with another request. Wait or cancel it before recording.";
                ShowTempMessage(msg, "UNSURE", 4, speakIfTtsEnabled: false);
                _chatWindow?.AddSystemMessage(msg);
                return false;
            }

            var stt = SttProviderFactory.Resolve(settings);
            bool canFallbackGeminiAudio = string.Equals(settings.SelectedProvider, "Gemini", StringComparison.OrdinalIgnoreCase);
            if (stt == null && !canFallbackGeminiAudio)
            {
                ShowTempMessage("Configure Gemini, Groq, or Whisper CLI in /settings for voice input!", "UNSURE", 4);
                _chatWindow?.AddSystemMessage("⚠️ No Speech-to-Text provider configured. Add a Gemini key, free Groq API key, or local whisper-cli path in `/settings` → Voice & Safety.");
                return false;
            }

            var (ok, err) = VoiceService.StartRecording(enableVadAutoStop: enableVadAutoStop);
            if (!ok)
            {
                _pendingVoiceScreenCapture = null;
                ShowTempMessage($"Mic error: {err}", "ERROR", 4, speakIfTtsEnabled: false);
                _chatWindow?.AddSystemMessage($"⚠️ Could not start microphone recording: {err}");
                return false;
            }

            // #23 Game & Focus Mode: silently capture active window screenshot at PTT press (respecting Privacy Guard)
            _pendingVoiceScreenCapture = null;
            if (settings.VoiceScreenAwareModeEnabled)
            {
                try
                {
                    var capture = CaptureScreenPng(fullScreen: false);
                    bool blocked = ActivityTimelineService.IsBlocked(
                        _activityWatcher.LastExternalProcessName,
                        capture.WindowLabel,
                        settings.ActivityTimelineExcludedPatterns);
                    if (!blocked && capture.PngBytes is { Length: > 0 })
                    {
                        string safeLabel = ActivityTimelineService.RedactSecrets(capture.WindowLabel).Trim();
                        _pendingVoiceScreenCapture = new AiImageAttachment(
                            "image/png",
                            Convert.ToBase64String(capture.PngBytes),
                            safeLabel);
                    }
                }
                catch { }
            }

            PlaySounds("Poke.wav");
            _chatWindow?.SetPushToTalkRecordingUi();
            string stopHint;
            if (isMouseHold)
            {
                string mouseLabel = GlobalMousePttWatcher.FormatButtonLabel(settings.VoicePttMouseButton);
                stopHint = string.IsNullOrWhiteSpace(mouseLabel) ? "release to send" : $"release {mouseLabel} to send";
            }
            else if (fromChatButton)
            {
                stopHint = enableVadAutoStop ? "pause speaking or click ⏹️ to send" : "click ⏹️ again to send";
            }
            else
            {
                string hk = string.IsNullOrWhiteSpace(ActivePttHotkeyLabel) ? GlobalHotkeyHelper.DefaultPttHotkey : ActivePttHotkeyLabel;
                stopHint = enableVadAutoStop ? $"pause speaking or press {hk} to send" : $"press {hk} again to send";
            }
            string modeTag = _pendingVoiceScreenCapture != null ? " (Game/Screen Mode)" : "";
            ShowTempMessage($"🎙️ Listening{modeTag}... {stopHint}!", "THINKING", 15, speakIfTtsEnabled: false);
            if (!isMouseHold)
            {
                _chatWindow?.AddSystemMessage($"🎙️ Listening{modeTag}... {stopHint}.");
            }
            return true;
        }

        private void StopPushToTalkAndProcess(string? requestedThread, bool fromChatButton)
        {
            var (wavBytes, err) = VoiceService.StopRecordingAndGetWavBytes(trimSilence: true);
            _chatWindow?.ResetPushToTalkButtonUi();
            if (wavBytes == null || wavBytes.Length == 0)
            {
                _pendingVoiceScreenCapture = null;
                if (_handsFreeCallActive && VoiceService.LastAutoStopReason == VadAutoStopReason.NoSpeechTimeout)
                {
                    // Silent re-arm in continuous Hands-Free Voice Call Mode
                    _ = Dispatcher.InvokeAsync(async () =>
                    {
                        await Task.Delay(250);
                        ArmHandsFreeListening();
                    });
                    return;
                }
                ShowTempMessage($"Voice cancelled: {err}", "UNSURE", 3, speakIfTtsEnabled: false);
                if (fromChatButton || VoiceService.LastAutoStopReason == VadAutoStopReason.NoSpeechTimeout)
                {
                    _chatWindow?.AddSystemMessage($"⚠️ Voice recording cancelled: {err}");
                }
                return;
            }

            string activeThread = !string.IsNullOrWhiteSpace(requestedThread)
                ? requestedThread
                : (_chatWindow?.CurrentThread ?? "General");

            // #23 + #25: When Hands-Free Call Mode and Game & Focus Mode are both enabled, capture active screen now
            if (_handsFreeCallActive && _pendingVoiceScreenCapture == null)
            {
                var s = LoadFullSettings();
                if (s.VoiceScreenAwareModeEnabled)
                {
                    try
                    {
                        var capture = CaptureScreenPng(fullScreen: false);
                        bool blocked = ActivityTimelineService.IsBlocked(
                            _activityWatcher.LastExternalProcessName,
                            capture.WindowLabel,
                            s.ActivityTimelineExcludedPatterns);
                        if (!blocked && capture.PngBytes is { Length: > 0 })
                        {
                            string safeLabel = ActivityTimelineService.RedactSecrets(capture.WindowLabel).Trim();
                            _pendingVoiceScreenCapture = new AiImageAttachment(
                                "image/png",
                                Convert.ToBase64String(capture.PngBytes),
                                safeLabel);
                        }
                    }
                    catch { }
                }
            }

            _ = ProcessRecordedVoiceAsync(wavBytes, activeThread);
        }

        public void CancelActiveAiRequest()
        {
            bool hadWork = false;
            try
            {
                if (_voiceSttCts != null && !_voiceSttCts.IsCancellationRequested)
                {
                    _voiceSttCts.Cancel();
                    hadWork = true;
                }
            }
            catch { }

            try
            {
                if (_activeRequestCts != null && !_activeRequestCts.IsCancellationRequested)
                {
                    _activeRequestCts.Cancel();
                    hadWork = true;
                }
            }
            catch { }

            if (hadWork)
            {
                VoiceService.StopSpeaking();
            }
        }

        /// <summary>
        /// Provider-independent voice handler: transcribes WAV via configured STT (Whisper CLI / Groq / Gemini)
        /// so Push-to-Talk works with ANY chat LLM (Claude, Ollama, DeepSeek, OpenAI, Gemini).
        /// </summary>
        public async Task ProcessRecordedVoiceAsync(byte[] wavBytes, string activeThread)
        {
            if (_isTranscribingVoice)
            {
                _chatWindow?.AddSystemMessage("⏳ Another voice transcription is already in progress.");
                return;
            }

            if (_isAiBusy)
            {
                const string busyMsg = "Slime is already busy with another request — voice recording was not sent.";
                ShowTempMessage(busyMsg, "UNSURE", 4, speakIfTtsEnabled: false);
                _chatWindow?.AddSystemMessage($"⏳ {busyMsg}");
                return;
            }

            _isTranscribingVoice = true;
            var sttCts = new CancellationTokenSource();
            _voiceSttCts = sttCts;

            try
            {
                var settings = LoadFullSettings();
                var stt = SttProviderFactory.Resolve(settings);

                if (stt != null)
                {
                    string statusMsg = $"🎙️ Transcribing ({stt.Name})...";
                    ShowTempMessage(statusMsg, "THINKING", 20, speakIfTtsEnabled: false);
                    AiStatusChanged?.Invoke(statusMsg);
                    _chatWindow?.AddSystemMessage($"🎙️ Transcribing voice via **{stt.Name}**...");

                    var (ok, transcript, err) = await stt.TranscribeAsync(wavBytes, sttCts.Token);
                    sttCts.Token.ThrowIfCancellationRequested();

                    if (ok && !string.IsNullOrWhiteSpace(transcript))
                    {
                        var attachedScreen = _pendingVoiceScreenCapture;
                        _pendingVoiceScreenCapture = null;

                        _chatWindow?.AddSystemMessage(attachedScreen != null
                            ? $"🗣️ *\"{transcript}\"* *(+ screen: {attachedScreen.Label})*"
                            : $"🗣️ *\"{transcript}\"*");
                        if (_isAiBusy)
                        {
                            const string busyMsg = "Slime became busy with another request — voice transcript was not sent.";
                            ShowTempMessage(busyMsg, "UNSURE", 4, speakIfTtsEnabled: false);
                            _chatWindow?.AddSystemMessage($"⏳ {busyMsg}");
                            return;
                        }

                        if (attachedScreen != null)
                        {
                            string gamePrompt = VoiceService.BuildGameModeVoicePrompt(transcript, attachedScreen.Label);
                            ProcessAiRequest(gamePrompt, requestedThread: activeThread, source: "Voice", images: [attachedScreen]);
                        }
                        else
                        {
                            ProcessAiRequest(transcript, requestedThread: activeThread, source: "Voice");
                        }
                        return;
                    }

                    bool isEmptyTranscript = !string.IsNullOrWhiteSpace(err) &&
                        err.Contains("empty", StringComparison.OrdinalIgnoreCase);
                    if (isEmptyTranscript)
                    {
                        ShowTempMessage("No clear speech detected.", "UNSURE", 3, speakIfTtsEnabled: false);
                        _chatWindow?.AddSystemMessage("⚠️ No clear speech detected in the recording.");
                        return;
                    }

                    bool canFallbackRawGemini = string.Equals(settings.SelectedProvider, "Gemini", StringComparison.OrdinalIgnoreCase) &&
                        stt is not GeminiSttProvider;
                    if (!canFallbackRawGemini)
                    {
                        ShowTempMessage($"STT failed: {err}", "ERROR", 4, speakIfTtsEnabled: false);
                        _chatWindow?.AddSystemMessage($"⚠️ Speech-to-Text failed ({stt.Name}): {err}");
                        return;
                    }
                }

                if (_isAiBusy)
                {
                    const string busyMsg = "Slime became busy with another request — voice recording was not sent.";
                    ShowTempMessage(busyMsg, "UNSURE", 4, speakIfTtsEnabled: false);
                    _chatWindow?.AddSystemMessage($"⏳ {busyMsg}");
                    return;
                }

                // Fallback: send raw WAV directly when Gemini is the active chat provider
                var audioAttachment = new AiImageAttachment(
                    "audio/wav",
                    Convert.ToBase64String(wavBytes),
                    $"Voice Message ({wavBytes.Length / 1024} KB)");

                var fallbackScreen = _pendingVoiceScreenCapture;
                _pendingVoiceScreenCapture = null;
                var attachments = fallbackScreen != null
                    ? new List<AiImageAttachment> { audioAttachment, fallbackScreen }
                    : new List<AiImageAttachment> { audioAttachment };
                string fallbackPrompt = fallbackScreen != null
                    ? "Listen to my attached voice message and answer concisely in 1-3 short spoken sentences based on the attached active-window screenshot."
                    : "Listen to my attached voice message and respond to it naturally.";

                _chatWindow?.AddSystemMessage(fallbackScreen != null
                    ? $"🎙️ Sending voice message (+ screen: {fallbackScreen.Label}) to Slime..."
                    : "🎙️ Sending voice message to Slime...");
                ProcessAiRequest(
                    fallbackPrompt,
                    requestedThread: activeThread,
                    source: "Voice",
                    images: attachments);
            }
            catch (OperationCanceledException) when (sttCts.IsCancellationRequested)
            {
                ShowTempMessage("Voice transcription cancelled.", "IDLE", 3, speakIfTtsEnabled: false);
                _chatWindow?.AddSystemMessage("🛑 Voice transcription cancelled.");
            }
            catch (Exception ex)
            {
                ShowTempMessage($"STT failed: {ex.Message}", "ERROR", 4, speakIfTtsEnabled: false);
                _chatWindow?.AddSystemMessage($"⚠️ Speech-to-Text failed: {ex.Message}");
            }
            finally
            {
                _pendingVoiceScreenCapture = null;
                _isTranscribingVoice = false;
                if (_handsFreeCallActive && !_servicesDisposed)
                {
                    _ = Dispatcher.InvokeAsync(async () =>
                    {
                        // Wait briefly so the new AI turn starts (or re-arm immediately if cancelled/empty)
                        await Task.Delay(450);
                        while (!_servicesDisposed && _handsFreeCallActive && _isAiBusy)
                        {
                            await Task.Delay(300);
                        }
                        if (!_servicesDisposed && _handsFreeCallActive)
                        {
                            ArmHandsFreeListening();
                        }
                    });
                }
                if (ReferenceEquals(_voiceSttCts, sttCts))
                {
                    _voiceSttCts = null;
                }
                sttCts.Dispose();
                if (!_isAiBusy)
                {
                    AiStatusChanged?.Invoke("");
                }
            }
        }

        public void StartDiscordBridgeIfConfigured()
        {
            var settings = LoadFullSettings();
            if (!settings.DiscordBridgeEnabled)
            {
                _discordBridge.Stop();
                return;
            }

            string? token = DiscordBridgeService.ResolveToken(settings.DiscordBotToken);
            if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(settings.DiscordAllowedUserId))
            {
                return;
            }

            _discordBridge.Start(
                token,
                settings.DiscordAllowedUserId,
                onAuthorizedMessageAsync: async (channelId, messageText) =>
                {
                    var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (_isAiBusy)
                        {
                            tcs.TrySetResult("Slime is currently busy with another task on your desktop. Try again in a moment!");
                            return;
                        }
                        _activeDiscordChannelId = channelId;
                        ProcessAiRequest(
                            messageText,
                            source: "Discord",
                            onCompleted: reply => tcs.TrySetResult(reply));
                    });
                    var completed = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromMinutes(3)));
                    return completed == tcs.Task
                        ? await tcs.Task
                        : "Slime timed out while processing your request on the desktop.";
                },
                onStatus: status =>
                {
                    Dispatcher.InvokeAsync(() => _chatWindow?.AddSystemMessage($"🤖 {status}"));
                });
        }

        public async void ProcessAiRequest(
            string prompt,
            string? cliRequestId = null,
            string? workingDir = null,
            string? requestedThread = null,
            string source = "App",
            IReadOnlyList<AiImageAttachment>? images = null,
            Action<string>? onCompleted = null,
            ModelTier tierOverride = ModelTier.Auto)
        {
            if (_isAiBusy)
            {
                const string busyMsg = "Slime is already busy with another request. Please wait a moment and try again.";
                WriteCliResponse(cliRequestId, busyMsg, true);
                onCompleted?.Invoke(busyMsg);
                if (string.Equals(source, "ChatWindow", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(source, "Voice", StringComparison.OrdinalIgnoreCase))
                {
                    _chatWindow?.AddSystemMessage($"⏳ {busyMsg}");
                }
                return;
            }

            isInteracting = true;
            _isAiBusy = true;
            _activeRequestSource = string.IsNullOrWhiteSpace(source) ? "App" : source;
            var requestCts = new CancellationTokenSource();
            _activeRequestCts = requestCts;
            _interactionTimer?.Stop();
            RecordMoodEvent("CHAT");
            string response = "";

            var initialSettings = LoadFullSettings();
            SpeechText.Text = "Hmm... let me think...";
            SpeechText.Foreground = Brushes.Black;
            SpeechBubble.Visibility = VoiceService.ShouldShowChatReplyBubble(initialSettings.VoiceTtsEnabled)
                ? Visibility.Visible
                : Visibility.Collapsed;
            ShowSlimeReaction("THINKING", "");
            AiStatusChanged?.Invoke(SpeechText.Text);

            try
            {
                var settings = LoadFullSettings();
                bool hasImages = images != null && images.Count > 0;
                bool hasExplicitBoundRepo = _brainManager.GetBoundReposFromPrompt(prompt).Count > 0 ||
                    (!string.IsNullOrEmpty(requestedThread) && requestedThread != "General" && _brainManager.GetBoundRepos().ContainsKey(requestedThread));
                var route = ModelRouterService.ResolveRoute(
                    settings,
                    prompt,
                    hasImages: hasImages,
                    hasBoundRepo: hasExplicitBoundRepo,
                    isBackgroundMaintenance: false,
                    forcedOverride: tierOverride);

                IAiProvider provider = route.Provider;
                string apiKey = route.ApiKey;

                bool requiresKey = provider is not OpenAiCompatibleProvider openAi || !openAi.IsLocalEndpoint;
                if (requiresKey && (string.IsNullOrWhiteSpace(apiKey) || apiKey == "Enter your Key here!"))
                {
                    throw new InvalidOperationException($"Missing API Key for {route.ProviderName}. Open Settings & Setup Wizard to configure it!");
                }

                // 1. Vilken konversationstråd är vi i? 
                // 1. Vilken konversationstråd är vi i?
                string activeThread = "General";
                var words = prompt.Split(new[] { ' ', '\n', '\r', ',', '.', '?', '!' }, StringSplitOptions.RemoveEmptyEntries);

                // Bundna repos nämnda i prompten (med eller utan #)
                string cwdHint = "";
                var boundRepos = _brainManager.GetBoundReposFromPrompt(prompt);
                var boundPaths = boundRepos.Select(r => r.Path).ToList();
                string targetRepoPath = boundRepos.Count > 0 ? boundRepos[0].Path : "";

                if (boundRepos.Count > 0)
                {
                    activeThread = boundRepos[0].Tag;
                }
                else if (!string.IsNullOrEmpty(requestedThread) && requestedThread != "General")
                {
                    activeThread = requestedThread;
                    var repoMap = _brainManager.GetBoundRepos();
                    if (repoMap.TryGetValue(activeThread, out var path) && Directory.Exists(path))
                    {
                        boundRepos.Add((activeThread, path));
                        boundPaths.Add(path);
                        targetRepoPath = path;
                    }
                }
                else
                {
                    void UseCwdRepo((string Tag, string Path) repo)
                    {
                        boundRepos.Add((repo.Tag, repo.Path));
                        boundPaths.Add(repo.Path);
                        targetRepoPath = repo.Path;
                        activeThread = repo.Tag;

                        string relCwd = Path.GetRelativePath(repo.Path, workingDir!).Replace('\\', '/');
                        if (relCwd == ".")
                        {
                            cwdHint = $"[CLI Location] The user's terminal is in the ROOT of the bound workspace '{repo.Tag}' ({repo.Path}).";
                        }
                        else
                        {
                            cwdHint = $"[CLI Location] The user's terminal is in the subfolder '{relCwd}' of the bound workspace '{repo.Tag}' ({repo.Path}). " +
                                      $"Relative file names the user mentions most likely refer to that folder (try '{relCwd}/<name>' first).";
                        }
                    }

                    var firstHashTag = words.FirstOrDefault(w => IsValidRepoHashTag(w, prompt));
                    var firstAtTag = words.FirstOrDefault(w => w.StartsWith("@")); // NYTT: Leta efter ämnen!

                    if (firstHashTag != null)
                    {
                        var cwdRepo = _brainManager.FindBoundRepoForDirectory(workingDir);
                        if (cwdRepo != null)
                        {
                            UseCwdRepo(cwdRepo.Value);
                        }
                        else
                        {
                            SpeechText.Text = $"I have no repo bound to {firstHashTag.ToLowerInvariant()}. Go to the repo's folder and run: slime bind {firstHashTag.TrimStart('#')}";
                            SpeechBubble.Visibility = VoiceService.ShouldShowChatReplyBubble(settings.VoiceTtsEnabled)
                                ? Visibility.Visible
                                : Visibility.Collapsed;
                            WriteCliResponse(cliRequestId, SpeechText.Text, true);
                            onCompleted?.Invoke(SpeechText.Text);
                            AiResponseReceived?.Invoke(activeThread, SpeechText.Text);
                            if (settings.VoiceTtsEnabled)
                            {
                                VoiceService.SpeakAsync(SpeechText.Text, settings);
                            }
                            TriggerTalkingForText(SpeechText.Text, "UNSURE");
                            ShowSlimeReaction("UNSURE", "");
                            StartInteractionTimer(8);
                            return;
                        }
                    }
                    else if (firstAtTag != null)
                    {
                        // Ämne/Subject upptäckt! (t.ex. @antigravity)
                        activeThread = firstAtTag.ToLowerInvariant();
                    }
                    else
                    {
                        // Ingen tagg i prompten: står CLI:t i ett bundet repo (eller en undermapp) använder vi det
                        var cwdRepo = _brainManager.FindBoundRepoForDirectory(workingDir);
                        if (cwdRepo != null)
                        {
                            UseCwdRepo(cwdRepo.Value);
                        }
                    }
                }

                // Platsraden följer alltid med när prompten kommer från CLI:t, så hon aldrig behöver gissa var användaren är
                if (string.IsNullOrEmpty(cwdHint) && !string.IsNullOrWhiteSpace(workingDir))
                {
                    cwdHint = $"[CLI Location] The user's terminal is in '{workingDir}'.";
                }
                if (!string.IsNullOrEmpty(cwdHint))
                {
                    cwdHint += " If asked where you or the user are, or what the current folder is, answer from this line and never guess.";
                }

                AiUserMessageReceived?.Invoke(activeThread, prompt, source);

                // Phase 4: Automatic background memory extraction from user prompt
                _brainManager.TryExtractAutoMemoriesFromPrompt(prompt, activeThread);

                SlimeToolManager.CurrentObsidianVaultPath = settings.ObsidianVaultPath;
                SlimeToolManager.CurrentReposRootPath = settings.ReposRootPath;

                var todoFolders = _brainManager.GetTodoScanFolders(activeThread, settings.ObsidianVaultPath);
                string standardContext = ContextManager.BuildCompactContext(settings, prompt, lastStatus, todoFolders, targetRepoPath);
                string tagContext = "";
                bool mentionsReadme = Regex.IsMatch(prompt, @"\b(readme|overview|översikt|about\s+the\s+project)\b", RegexOptions.IgnoreCase);

                foreach (var path in boundPaths)
                {
                    string repoDirName = new DirectoryInfo(path).Name;
                    tagContext += $"\n[Bound Workspace: {repoDirName} ({path})]\n";
                    string? readmeFile = Directory.GetFiles(path, "README.md", SearchOption.TopDirectoryOnly).FirstOrDefault();
                    if (readmeFile != null && mentionsReadme)
                    {
                        string readmeContent = File.ReadAllText(readmeFile);
                        tagContext += $"--- README.md ---\n{(readmeContent.Length > 1000 ? readmeContent.Substring(0, 1000) + "..." : readmeContent)}\n";
                    }
                }

                // Only pre-search internal repo notes when the prompt asks about notes/decisions/memory
                if (activeThread != "General" && Regex.IsMatch(prompt, @"\b(note|notes|anteckning|minne|remember|decision|architecture)\b", RegexOptions.IgnoreCase))
                {
                    string brainRepoPath = _brainManager.GetRepoBrainPath(activeThread);
                    if (!string.IsNullOrEmpty(brainRepoPath))
                    {
                        var brainResults = ObsidianService.SearchVaultContent(brainRepoPath, prompt, 3);
                        if (brainResults.Any())
                        {
                            tagContext += "--- Slime's Internal Notes for this Repo ---\n" + string.Join("\n", brainResults) + "\n";
                        }
                    }
                }

                string memoryContext = _brainManager.GetMemoryNetworkContext(prompt, activeThread);
                string ragContext = "";
                try
                {
                    var ragHits = await SearchHybridRagAsync(prompt, limit: 4);
                    var filteredHits = ragHits
                        .Where(h => !(h.SourceType == "memory" &&
                                      h.SourceId.StartsWith("memory:", StringComparison.Ordinal) &&
                                      !string.IsNullOrWhiteSpace(memoryContext) &&
                                      memoryContext.Contains(h.SourceId["memory:".Length..], StringComparison.OrdinalIgnoreCase)))
                        .Take(3)
                        .ToList();

                    if (filteredHits.Count > 0)
                    {
                        var ragSb = new System.Text.StringBuilder("--- Hybrid Semantic & Vault Recall (BM25 + Vector RRF) ---\n");
                        foreach (var hit in filteredHits)
                        {
                            string badge = (hit.MatchedLexical, hit.MatchedSemantic) switch
                            {
                                (true, true) => "hybrid",
                                (true, false) => "BM25",
                                _ => "vector"
                            };
                            ragSb.AppendLine($"• [{hit.SourceType}/{badge}] {hit.Title}: {hit.Snippet}");
                        }
                        ragContext = ragSb.ToString().TrimEnd();
                    }
                }
                catch { }

                var systemBuilder = new System.Text.StringBuilder();

                if (!string.IsNullOrWhiteSpace(standardContext) || !string.IsNullOrWhiteSpace(tagContext) || !string.IsNullOrWhiteSpace(memoryContext) || !string.IsNullOrWhiteSpace(ragContext))
                {
                    systemBuilder.AppendLine("[System Context]");
                    if (!string.IsNullOrWhiteSpace(_activeSkin?.Manifest.PersonaPrompt))
                    {
                        systemBuilder.AppendLine($"[Active Skin Persona ({_activeSkin.DisplayName})] {_activeSkin.Manifest.PersonaPrompt}");
                    }
                    var activeTone = SlimeProgressionService.GetActiveTone(LoadProgression());
                    if (!string.IsNullOrWhiteSpace(activeTone.PromptInstruction))
                    {
                        systemBuilder.AppendLine($"[Active Tone Pack ({activeTone.DisplayName})] {activeTone.PromptInstruction}");
                    }
                    GrantProgressionXp("chat_message");
                    if (!string.IsNullOrWhiteSpace(memoryContext)) systemBuilder.AppendLine(memoryContext);
                    if (!string.IsNullOrWhiteSpace(ragContext)) systemBuilder.AppendLine(ragContext);
                    if (!string.IsNullOrWhiteSpace(standardContext)) systemBuilder.AppendLine(standardContext);
                    if (!string.IsNullOrWhiteSpace(tagContext)) systemBuilder.AppendLine(tagContext);
                }

                if (activeThread != "General")
                {
                    systemBuilder.AppendLine(SlimeToolManager.GetToolInstructions(targetRepoPath));
                }
                else
                {
                    systemBuilder.AppendLine(SlimeToolManager.GetMemoryToolInstructions());
                }

                if (!string.IsNullOrEmpty(cwdHint)) systemBuilder.AppendLine("\n" + cwdHint);

                var userTurnBuilder = new System.Text.StringBuilder();

                // Pre-fetch search results when the user's prompt clearly asks "where is X used" / "files containing X"
                string? preSearchTerm = !string.IsNullOrEmpty(targetRepoPath) ? SlimeToolManager.ExtractSearchTerm(prompt) : null;
                if (preSearchTerm != null)
                {
                    string preResults = SlimeToolManager.RunSearch(targetRepoPath, preSearchTerm);
                    userTurnBuilder.AppendLine($"[Pre-fetched Search Results for \"{preSearchTerm}\"]");
                    userTurnBuilder.AppendLine("```");
                    userTurnBuilder.AppendLine(preResults);
                    userTurnBuilder.AppendLine("```");
                    userTurnBuilder.AppendLine("These results were already fetched for the user's request. Answer directly from them: show the actual matching files and lines, using the exact paths shown. " +
                                               "If a section ends with '... (+N more)', tell the user that N more exist that you were not shown. Never add entries that are not in the results. " +
                                               "Do NOT use LIST_FILES or SEARCH_FILES for this again.\n");
                }

                userTurnBuilder.Append(prompt);

                string threadSummary = _brainManager.GetThreadSummary(activeThread);
                if (!string.IsNullOrWhiteSpace(threadSummary))
                {
                    systemBuilder.AppendLine($"\n[Earlier Conversation Summary ({activeThread})]");
                    systemBuilder.AppendLine(threadSummary);
                }

                string skillsCatalog = _brainManager.BuildSkillsCatalogSummary();
                if (!string.IsNullOrWhiteSpace(skillsCatalog))
                {
                    systemBuilder.AppendLine();
                    systemBuilder.AppendLine(skillsCatalog);
                }

                // Carry over recent turns if the user switched threads mid-conversation (e.g. General -> @bam or #repo)
                if (!string.IsNullOrWhiteSpace(requestedThread) &&
                    !requestedThread.Equals(activeThread, StringComparison.OrdinalIgnoreCase))
                {
                    var recentSourceMsgs = _brainManager.GetHistoryMessages(requestedThread)
                        .Where(m => m.Role.Equals("User", StringComparison.OrdinalIgnoreCase) ||
                                    m.Role.Equals("Slime", StringComparison.OrdinalIgnoreCase))
                        .TakeLast(4)
                        .ToList();

                    if (recentSourceMsgs.Count > 0)
                    {
                        systemBuilder.AppendLine($"\n[Recent Context from {requestedThread} (previous messages before switching to {activeThread})]");
                        foreach (var m in recentSourceMsgs)
                        {
                            string txt = m.Role.Equals("Slime", StringComparison.OrdinalIgnoreCase)
                                ? SlimeToolManager.RemoveStatusLines(m.Content)
                                : m.Content;
                            if (!string.IsNullOrWhiteSpace(txt))
                            {
                                if (txt.Length > 500) txt = txt[..500] + "...";
                                systemBuilder.AppendLine($"{m.Role}: {txt}");
                            }
                        }
                    }
                }

                // Build structured multi-turn conversation history so the model gets clean user/assistant/tool roles
                var conversationTurns = new List<AiConversationTurn>();
                foreach (var histMsg in _brainManager.GetHistoryMessages(activeThread).TakeLast(14))
                {
                    if (histMsg.Role.Equals("User", StringComparison.OrdinalIgnoreCase))
                    {
                        conversationTurns.Add(AiConversationTurn.User(histMsg.Content));
                    }
                    else if (histMsg.Role.Equals("Slime", StringComparison.OrdinalIgnoreCase))
                    {
                        string cleanedHist = SlimeToolManager.RemoveStatusLines(histMsg.Content);
                        if (!string.IsNullOrWhiteSpace(cleanedHist))
                        {
                            conversationTurns.Add(AiConversationTurn.Assistant(cleanedHist));
                        }
                    }
                }
                conversationTurns.Add(AiConversationTurn.User(userTurnBuilder.ToString(), images));

                var nativeTools = SlimeToolManager.GetNativeTools(activeThread, targetRepoPath);
                if (route.IsLocalFastModel)
                {
                    nativeTools = ModelRouterService.FilterToolsForFastLocalModel(nativeTools);
                }
                else if (settings.McpServers != null && settings.McpServers.Count > 0)
                {
                    var mcpTools = await _mcpClient.GetToolsAsync(settings.McpServers);
                    if (mcpTools.Count > 0) nativeTools.AddRange(mcpTools);
                }
                string systemContext = systemBuilder.ToString();

                SlimeToolManager.ResetModificationCount();

                var runResult = await _agentRunner.RunAsync(new SlimeAgentRunRequest
                {
                    OriginalPrompt = prompt,
                    ActiveThread = activeThread,
                    SystemContext = systemContext,
                    ConversationTurns = conversationTurns,
                    Tools = nativeTools,
                    Provider = provider,
                    ApiKey = apiKey,
                    MaxRounds = 8,
                    OnFallbackStatus = statusMsg =>
                    {
                        Dispatcher.InvokeAsync(() =>
                        {
                            SpeechText.Text = statusMsg;
                            AiStatusChanged?.Invoke(statusMsg);
                        });
                    },
                    OnStreamPreview = preview =>
                    {
                        Dispatcher.InvokeAsync(() =>
                        {
                            if (!_agentRunner.IsTurnStreaming) return;
                            SpeechText.Text = preview;
                            AiStreamChunkReceived?.Invoke(activeThread, preview);
                        });
                    },
                    OnFollowUpRoundStarting = (intermediateResponse, shortNote) =>
                    {
                        SpeechText.Text = intermediateResponse;
                        AiStatusChanged?.Invoke(intermediateResponse);
                        _brainManager.SaveMessage(activeThread, "System", shortNote);
                    },
                    ProcessTurnAsync = async (agentResp, isFirstTurn) =>
                    {
                        await _toolDispatchLock.WaitAsync();
                        try
                        {
                            string turnClean = SlimeToolManager.ProcessAgentResponse(
                                agentResp,
                                activeThread,
                                targetRepoPath,
                                _brainManager,
                                out string turnFollowUp,
                                out var pendingChecks,
                                out _);

                            if (agentResp.ToolCalls.Count > 0)
                            {
                                foreach (var tc in agentResp.ToolCalls)
                                {
                                    string icon = tc.Name switch
                                    {
                                        var n when McpClientService.IsMcpToolName(n) => "🔌",
                                        "edit_file" or "write_code" or "write_doc" => "✏️",
                                        "run_command" or "run_check" => "💻",
                                        var n when SlimeToolManager.IsReadOnlyTool(n) => "📖",
                                        _ => "🔧"
                                    };
                                    string argSummary = tc.Arguments.Count == 0
                                        ? "no arguments"
                                        : string.Join(", ", tc.Arguments.Take(2).Select(kv =>
                                        {
                                            string v = (kv.Value ?? "").Replace("\r", " ").Replace("\n", " ");
                                            if (v.Length > 48) v = v[..45] + "...";
                                            return $"{kv.Key}={v}";
                                        }));
                                    AiToolActivityReported?.Invoke(activeThread, new ToolActivityEntry
                                    {
                                        Icon = icon,
                                        ToolName = tc.Name,
                                        Summary = argSummary
                                    });
                                }
                            }

                            if (isFirstTurn)
                            {
                                response = turnClean;
                                _brainManager.SaveMessage(activeThread, "User", prompt);
                            }

                            if (pendingChecks.Count > 0)
                            {
                                SpeechText.Text = turnClean;
                                AiStatusChanged?.Invoke(turnClean);
                                turnFollowUp = await SlimeToolManager.RunCheckRequestsAsync(pendingChecks, targetRepoPath, activeThread, turnFollowUp);
                            }

                            // Execute independent read-only query batches in parallel (Calendar, GitHub, Web, Slack)
                            turnFollowUp = await ParallelToolExecutor.RunReadOnlyBatchesAsync(
                                turnFollowUp,
                                [
                                    _ => ExecutePendingCalendarQueriesAsync(""),
                                    _ => ExecutePendingGitHubQueriesAsync("", targetRepoPath),
                                    _ => ExecutePendingWebQueriesAsync(""),
                                    _ => ExecutePendingSlackQueriesAsync("")
                                ]);

                            // Execute mutating / approval-gated operations sequentially
                            turnFollowUp = await ExecutePendingCalendarEventsAsync(turnFollowUp);
                            turnFollowUp = await ExecutePendingGitHubPrCommentsAsync(turnFollowUp, targetRepoPath);
                            turnFollowUp = await ExecutePendingSlackSendsAsync(turnFollowUp);
                            turnFollowUp = await ExecutePendingShellCommandsAsync(turnFollowUp, targetRepoPath);
                            turnFollowUp = await ExecuteMcpToolCallsAsync(agentResp, turnFollowUp);
                            turnFollowUp = ExecutePendingScreenCaptures(turnFollowUp, out var capturedImages);

                            return new SlimeAgentTurnOutput
                            {
                                CleanResponse = turnClean,
                                FollowUpPrompt = turnFollowUp,
                                CapturedImages = capturedImages
                            };
                        }
                        finally
                        {
                            _toolDispatchLock.Release();
                        }
                    }
                }, requestCts.Token);

                string cleanResponse = runResult.FinalResponse;
                string? fallbackModelUsed = runResult.FallbackModelUsed;

                _usageTracker.Record(
                    route.ProviderName,
                    string.IsNullOrWhiteSpace(fallbackModelUsed) ? route.ModelLabel : fallbackModelUsed,
                    route.Tier,
                    source,
                    ContextManager.EstimateTokens(systemContext) + conversationTurns.Sum(t => ContextManager.EstimateTokens(t.Text)),
                    ContextManager.EstimateTokens(cleanResponse),
                    route.IsLocalFastModel);

                // Save final assistant reply to persistent chat history once at completion
                _brainManager.SaveMessage(activeThread, "Slime", cleanResponse);

                // 3b. Om hon fortfarande påstår något som aldrig skrevs: säg det rakt ut, och låt henne veta det i historiken
                // Till CLI:t: hela händelsekedjan (läste, ändrade, byggde, resultat) följt av hennes svar
                string cliText = SlimeToolManager.ComposeCliText(cleanResponse);

                string? warning = SlimeToolManager.WarningFor(cleanResponse, prompt, activeThread);
                if (warning != null)
                {
                    _brainManager.SaveMessage(activeThread, "System", SlimeToolManager.NoteFor(cleanResponse, prompt));
                    cleanResponse += "\n\n" + warning;
                    cliText += "\n\n" + warning;
                }
                else if (SlimeToolManager.ModificationCount > 0 &&
                         cleanResponse.Trim().EndsWith("I'm asking permission to run a terminal command... 💻)*", StringComparison.Ordinal))
                {
                    cleanResponse += "\n\n✅ Done — your approved command completed successfully.";
                }

                string spokenResponse = cleanResponse;
                string bubbleResponse = cleanResponse;
                if (!string.IsNullOrWhiteSpace(fallbackModelUsed))
                {
                    string fallbackNoteMarkdown = $"*⚡ Primary model was overloaded — answered using fallback model `{fallbackModelUsed}`.*";
                    string fallbackNotePlain = $"⚡ Primary model was overloaded — answered using fallback model {fallbackModelUsed}.";
                    cleanResponse = string.IsNullOrWhiteSpace(cleanResponse)
                        ? fallbackNoteMarkdown
                        : cleanResponse + "\n\n" + fallbackNoteMarkdown;
                    bubbleResponse = string.IsNullOrWhiteSpace(bubbleResponse)
                        ? fallbackNotePlain
                        : bubbleResponse + "\n\n" + fallbackNotePlain;
                }

                // 4. Display the final result in the app (reload settings in case TTS was toggled mid-request)
                var finalSettings = LoadFullSettings();
                SpeechText.Text = bubbleResponse;
                SpeechBubble.Visibility = VoiceService.ShouldShowChatReplyBubble(finalSettings.VoiceTtsEnabled)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                if (!string.IsNullOrWhiteSpace(cleanResponse))
                {
                    _talkingUntil = DateTime.Now.AddMilliseconds(Math.Clamp(cleanResponse.Length * 25, 800, 2200));
                }
                AiResponseReceived?.Invoke(activeThread, cleanResponse);
                WriteCliResponse(cliRequestId, cliText);
                onCompleted?.Invoke(cleanResponse);
                if (finalSettings.VoiceTtsEnabled && !string.IsNullOrWhiteSpace(spokenResponse))
                {
                    VoiceService.SpeakAsync(spokenResponse, finalSettings);
                }
                ShowSlimeReaction("IDLE", "");
                PlaySounds("Idle.wav");
            }
            catch (OperationCanceledException) when (requestCts.IsCancellationRequested)
            {
                SpeechText.Text = "Request cancelled.";
                SpeechBubble.Visibility = Visibility.Visible;
                AiErrorOccurred?.Invoke("Request cancelled.");
                WriteCliResponse(cliRequestId, SpeechText.Text, true);
                onCompleted?.Invoke(SpeechText.Text);
                ShowSlimeReaction("IDLE", "");
            }
            catch (Exception ex)
            {
                var errorSettings = LoadFullSettings();
                SpeechText.Text = $"Brain freeze! {ex.Message}";
                SpeechBubble.Visibility = VoiceService.ShouldShowChatReplyBubble(errorSettings.VoiceTtsEnabled)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                AiErrorOccurred?.Invoke(ex.Message);
                WriteCliResponse(cliRequestId, SpeechText.Text, true);
                onCompleted?.Invoke(SpeechText.Text);
                if (errorSettings.VoiceTtsEnabled)
                {
                    VoiceService.SpeakAsync(SpeechText.Text, errorSettings);
                }
                TriggerTalkingForText(SpeechText.Text, "ERROR");
                ShowSlimeReaction("ERROR", "");
                SpeechText.Foreground = Brushes.Red;
            }
            finally
            {
                _isAiBusy = false;
                _activeRequestSource = "App";
                _activeDiscordChannelId = "";
                if (ReferenceEquals(_activeRequestCts, requestCts))
                {
                    _activeRequestCts = null;
                }
                requestCts.Dispose();
            }

            int displayTime = Math.Max(6, SpeechText.Text.Length / 20);
            StartInteractionTimer(displayTime);
        }

        public static IAiProvider GetAiProvider(string providerName, SlimeSettings? settings = null)
        {
            return (providerName ?? "Gemini").ToLowerInvariant() switch
            {
                "claude" => new ClaudeProvider(),
                "openai" or "custom" or "ollama" => new OpenAiCompatibleProvider(
                    settings?.OpenAiCompatibleBaseUrl,
                    settings?.OpenAiCompatibleModel),
                _ => new GeminiProvider()
            };
        }

        private void OnProviderChangeClick(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem item)
            {
                string selectedProvider = item.Tag?.ToString() ?? "Gemini";
                var config = LoadFullSettings();
                config.SelectedProvider = selectedProvider;
                SaveFullSettings(config);

                RefreshPhase5MenuChecks();

                ShowTempMessage($"Brain switched to {selectedProvider}!", "CUTE", 3);
            }
        }

        private void ShowSlimeReaction(string status, string message)
        {
            Dispatcher.Invoke(() =>
            {
                if (!string.IsNullOrEmpty(message))
                {
                    SpeechText.Text = message;
                    SpeechBubble.Visibility = Visibility.Visible;
                    TriggerTalkingForText(message, status);
                }

                string upper = (status ?? "").ToUpperInvariant();
                if (upper == "HURRAY")
                {
                    SpawnEmoteBurst("🎉", 3, spin: true);
                    SpawnEmoteBurst("✨", 2);
                }
                else if (upper == "STREAK")
                {
                    SpawnEmoteBurst("✨", 3);
                }
                else if (upper == "CUTE")
                {
                    SpawnEmoteBurst("💖", 2);
                }
                else if (upper == "SCARED")
                {
                    SpawnEmoteBurst("💫", 3, spin: true);
                }

                _externalAvatarController?.SendEmotion(upper);
                _ = PlayAnimationLoop(upper);
            });
        }

        private async Task<bool> ConfirmSensitiveActionAsync(string title, string details, bool alwaysRequire = false)
        {
            if (!alwaysRequire && !LoadFullSettings().RequireApprovalForSensitiveActions)
                return true;

            // Remote Discord Human-in-the-Loop approval via interactive Approve/Decline buttons (non-blocking async!)
            if (string.Equals(_activeRequestSource, "Discord", StringComparison.OrdinalIgnoreCase))
            {
                if (_discordBridge.IsRunning && !string.IsNullOrWhiteSpace(_activeDiscordChannelId))
                {
                    try
                    {
                        return await _discordBridge.RequestRemoteApprovalAsync(
                            _activeDiscordChannelId,
                            title,
                            details,
                            timeoutSeconds: 120);
                    }
                    catch
                    {
                        return false;
                    }
                }
                return false;
            }

            try
            {
                return SlimeToolManager.ConfirmRun?.Invoke(title, details) ?? false;
            }
            catch
            {
                return false;
            }
        }

        private async Task<string> ExecutePendingCalendarEventsAsync(string followUpPrompt)
        {
            var requests = SlimeToolManager.TakePendingCalendarEvents();
            if (requests.Count == 0) return followUpPrompt;

            var sb = new System.Text.StringBuilder(followUpPrompt);
            sb.AppendLine("\n[Google Calendar Results]");
            foreach (var req in requests)
            {
                if (req.ParseError != null)
                {
                    sb.AppendLine($"- FAILED ({req.Title}): {req.ParseError}");
                    continue;
                }

                string actionVerb = req.IsDelete ? "DELETE" : (req.IsMove ? "MOVE/RESCHEDULE" : "CREATE");
                string confirmDetails =
                    $"Slime wants to {actionVerb} a Google Calendar event:\n\n" +
                    $"Title: {req.Title}\n" +
                    (req.IsDelete
                        ? (req.OldStartHint.HasValue ? $"Date/Time hint: {req.OldStartHint.Value:yyyy-MM-dd HH:mm}\n" : "")
                        : $"Start: {req.Start:yyyy-MM-dd HH:mm} ({req.DurationMinutes} min)\n") +
                    (!string.IsNullOrWhiteSpace(req.Description) ? $"Description: {req.Description}\n" : "") +
                    "\nAllow this calendar change?";

                if (!await ConfirmSensitiveActionAsync("Slime wants to modify Google Calendar", confirmDetails))
                {
                    sb.AppendLine($"- DECLINED BY USER ({req.Title}): The user declined the calendar {actionVerb.ToLowerInvariant()} confirmation. Do not retry unless asked.");
                    continue;
                }

                (bool ok, string msg) = req.IsDelete
                    ? await _calendarWatcher.DeleteEventAsync(req.Title, req.OldStartHint)
                    : req.IsMove
                        ? await _calendarWatcher.MoveOrUpdateEventAsync(req.Title, req.Start, req.DurationMinutes, req.OldStartHint)
                        : await _calendarWatcher.AddStructuredEventAsync(req.Title, req.Start, req.DurationMinutes, req.Description);
                sb.AppendLine(ok ? $"- SUCCESS: {msg}" : $"- FAILED: {msg}");
            }
            return sb.ToString();
        }

        private async Task<string> ExecutePendingGitHubQueriesAsync(string followUpPrompt, string? targetRepoPath)
        {
            var queries = SlimeToolManager.TakePendingGitHubQueries();
            if (queries.Count == 0) return followUpPrompt;

            var sb = new System.Text.StringBuilder(followUpPrompt);
            var settings = LoadFullSettings();
            string? token = !string.IsNullOrWhiteSpace(settings.GitHubToken) ? settings.GitHubToken : null;

            string repoDir = !string.IsNullOrWhiteSpace(targetRepoPath) && Directory.Exists(targetRepoPath)
                ? targetRepoPath
                : (!string.IsNullOrWhiteSpace(settings.ReposRootPath) && Directory.Exists(settings.ReposRootPath)
                    ? settings.ReposRootPath
                    : Directory.GetCurrentDirectory());

            var boundRepos = _brainManager.GetBoundRepos();

            foreach (var q in queries)
            {
                var repoInfo = GitHubService.ResolveRepoInfo(
                    q.RepoHint,
                    fallbackWorkingDir: repoDir,
                    boundRepos: boundRepos,
                    windowsReposRoot: settings.ReposRootPath,
                    wslReposRoot: settings.WslReposRootPath);

                if (!repoInfo.HasValue)
                {
                    sb.AppendLine($"\n[GITHUB QUERY RESULT]\nNo GitHub repository detected for '{q.RepoHint ?? repoDir}'.");
                    continue;
                }

                var (owner, repo) = repoInfo.Value;
                if (q.Kind == "failure")
                {
                    sb.AppendLine($"\n[GITHUB ACTIONS FAILURE LOGS ({owner}/{repo})]");
                    try
                    {
                        string summary = await _gitHubWatcher.Service.GetFailureSummaryWithLogAsync(owner, repo, q.RunId, maxLines: 100, token: token);
                        sb.AppendLine(summary);
                    }
                    catch (Exception ex)
                    {
                        sb.AppendLine($"Error fetching GitHub failure logs: {ex.Message}");
                    }
                }
                else if (q.Kind == "prs")
                {
                    sb.AppendLine($"\n[OPEN GITHUB PULL REQUESTS ({owner}/{repo})]");
                    try
                    {
                        var prs = await _gitHubWatcher.Service.GetOpenPullRequestsAsync(owner, repo, limit: 10, token: token);
                        if (prs.Count == 0)
                        {
                            sb.AppendLine("No open pull requests found.");
                        }
                        else
                        {
                            foreach (var pr in prs)
                            {
                                sb.AppendLine($"- PR #{pr.Number}: {pr.Title} ({pr.HeadBranch} -> {pr.BaseBranch}) by @{pr.UserLogin} | {pr.HtmlUrl}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        sb.AppendLine($"Error fetching open PRs: {ex.Message}");
                    }
                }
            }

            return sb.ToString();
        }

        private async Task<string> ExecutePendingCalendarQueriesAsync(string followUpPrompt)
        {
            var queries = SlimeToolManager.TakePendingCalendarQueries();
            if (queries.Count == 0) return followUpPrompt;

            int maxDays = Math.Clamp(queries.Max(), 1, 60);
            var sb = new System.Text.StringBuilder(followUpPrompt);
            sb.AppendLine($"\n[UPCOMING CALENDAR EVENTS (Next {maxDays} days)]");

            try
            {
                var calTask = _calendarWatcher.GetUpcomingEventsSummaryAsync(maxDays, 15);
                if (await Task.WhenAny(calTask, Task.Delay(3500)) == calTask)
                {
                    string? summary = await calTask;
                    sb.AppendLine(string.IsNullOrWhiteSpace(summary) ? "No upcoming Google Calendar events found or credentials.json not configured." : summary);
                }
                else
                {
                    sb.AppendLine("Calendar check timed out.");
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"Calendar error: {ex.Message}");
            }

            return sb.ToString();
        }

        private async Task<string> ExecutePendingWebQueriesAsync(string followUpPrompt)
        {
            var queries = SlimeToolManager.TakePendingWebQueries();
            if (queries.Count == 0) return followUpPrompt;

            var sb = new System.Text.StringBuilder(followUpPrompt);
            foreach (var q in queries)
            {
                if (string.Equals(q.Kind, "search", StringComparison.OrdinalIgnoreCase))
                {
                    string res = await SlimeToolManager.SearchWebAsync(q.QueryOrUrl);
                    sb.AppendLine($"\n[WEB SEARCH RESULTS FOR \"{q.QueryOrUrl}\"]\n{res}");
                }
                else if (string.Equals(q.Kind, "fetch", StringComparison.OrdinalIgnoreCase))
                {
                    string content = await SlimeToolManager.FetchUrlContentAsync(q.QueryOrUrl);
                    sb.AppendLine($"\n[FETCHED URL CONTENT ({q.QueryOrUrl})]\n{content}");
                }
            }

            return sb.ToString();
        }

        private async Task<string> ExecutePendingSlackQueriesAsync(string followUpPrompt)
        {
            var queries = SlimeToolManager.TakePendingSlackQueries();
            if (queries.Count == 0) return followUpPrompt;

            int maxHours = Math.Clamp(queries.Max(), 1, 336);
            var sb = new System.Text.StringBuilder(followUpPrompt);
            sb.AppendLine($"\n[SLACK UNANSWERED @MENTIONS & DMS (Last {maxHours}h)]");

            string summary = await GetFormattedSlackUnansweredAsync(maxHours);
            sb.AppendLine(summary);
            return sb.ToString();
        }

        private async Task<string> ExecutePendingSlackSendsAsync(string followUpPrompt)
        {
            var requests = SlimeToolManager.TakePendingSlackSends();
            if (requests.Count == 0) return followUpPrompt;

            var settings = LoadFullSettings();
            var sb = new System.Text.StringBuilder(followUpPrompt);
            sb.AppendLine("\n[SLACK SEND RESULTS]");

            foreach (var req in requests)
            {
                string confirmDetails =
                    $"Slime wants to send a Slack message:\n\n" +
                    $"Channel: {req.Channel}\n" +
                    (!string.IsNullOrWhiteSpace(req.ThreadTs) ? $"Thread TS: {req.ThreadTs}\n" : "") +
                    $"\nMessage:\n{req.Text}\n\n" +
                    "Send this message to Slack?";

                if (!await ConfirmSensitiveActionAsync("Slime wants to send a Slack message", confirmDetails, alwaysRequire: true))
                {
                    sb.AppendLine($"- DECLINED BY USER ({req.Channel}): The user declined sending this Slack message. Do not retry unless asked.");
                    continue;
                }

                var (ok, msg) = await _slackWatcher.Service.PostMessageAsync(req.Channel, req.Text, req.ThreadTs, settings.SlackToken);
                sb.AppendLine(ok ? $"- SUCCESS: {msg}" : $"- FAILED: {msg}");
            }

            return sb.ToString();
        }

        private async Task<string> ExecutePendingGitHubPrCommentsAsync(string followUpPrompt, string? targetRepoPath)
        {
            var requests = SlimeToolManager.TakePendingGitHubPrComments();
            if (requests.Count == 0) return followUpPrompt;

            var settings = LoadFullSettings();
            string? token = !string.IsNullOrWhiteSpace(settings.GitHubToken) ? settings.GitHubToken : null;
            string repoDir = !string.IsNullOrWhiteSpace(targetRepoPath) && Directory.Exists(targetRepoPath)
                ? targetRepoPath
                : (!string.IsNullOrWhiteSpace(settings.ReposRootPath) && Directory.Exists(settings.ReposRootPath)
                    ? settings.ReposRootPath
                    : Directory.GetCurrentDirectory());

            var boundRepos = _brainManager.GetBoundRepos();
            var sb = new System.Text.StringBuilder(followUpPrompt);
            sb.AppendLine("\n[GITHUB PR COMMENT RESULTS]");

            foreach (var req in requests)
            {
                var repoInfo = GitHubService.ResolveRepoInfo(
                    req.RepoHint,
                    fallbackWorkingDir: repoDir,
                    boundRepos: boundRepos,
                    windowsReposRoot: settings.ReposRootPath,
                    wslReposRoot: settings.WslReposRootPath);

                if (repoInfo == null)
                {
                    sb.AppendLine($"- FAILED (PR #{req.PrNumber}): Could not detect a GitHub repository for '{req.RepoHint ?? repoDir}'.");
                    continue;
                }

                string confirmDetails =
                    $"Slime wants to post a comment on GitHub Pull Request {repoInfo.Value.owner}/{repoInfo.Value.repo}#{req.PrNumber}:\n\n" +
                    $"{req.Body}\n\n" +
                    "Post this PR comment to GitHub?";

                if (!await ConfirmSensitiveActionAsync("Slime wants to comment on a GitHub PR", confirmDetails, alwaysRequire: true))
                {
                    sb.AppendLine($"- DECLINED BY USER (PR #{req.PrNumber}): The user declined posting this PR comment. Do not retry unless asked.");
                    continue;
                }

                var (ok, msg) = await _gitHubWatcher.Service.CommentOnPullRequestAsync(
                    repoInfo.Value.owner,
                    repoInfo.Value.repo,
                    req.PrNumber,
                    req.Body,
                    token);
                sb.AppendLine(ok ? $"- SUCCESS: {msg}" : $"- FAILED: {msg}");
            }

            return sb.ToString();
        }

        private async Task<string> ExecutePendingShellCommandsAsync(string followUpPrompt, string? targetRepoPath)
        {
            var requests = SlimeToolManager.TakePendingShellCommands();
            if (requests.Count == 0) return followUpPrompt;

            var settings = LoadFullSettings();
            string workDir = !string.IsNullOrWhiteSpace(targetRepoPath) && Directory.Exists(targetRepoPath)
                ? targetRepoPath
                : (!string.IsNullOrWhiteSpace(settings.ReposRootPath) && Directory.Exists(settings.ReposRootPath)
                    ? settings.ReposRootPath
                    : Directory.GetCurrentDirectory());

            var sb = new System.Text.StringBuilder(followUpPrompt);
            sb.AppendLine("\n[TERMINAL COMMAND RESULTS]");

            foreach (var req in requests)
            {
                if (SlimeToolManager.IsForbiddenShellCommand(req.Command, out string blockReason))
                {
                    sb.AppendLine($"- BLOCKED: {blockReason}");
                    continue;
                }

                bool isWslTarget = WslBridgeService.TryParseWslUncPath(workDir, out string wslDistro, out string wslLinuxDir);
                string confirmDetails = isWslTarget
                    ? $"Slime wants to run a WSL ({wslDistro}) bash command:\n\n" +
                      $"WSL working directory:\n  {wslLinuxDir}\n\n" +
                      $"Command:\n  {req.Command}\n" +
                      (!string.IsNullOrWhiteSpace(req.Reason) ? $"\nReason: {req.Reason}\n" : "") +
                      "\nAllow Slime to run this command?"
                    : $"Slime wants to run a local PowerShell command:\n\n" +
                      $"Working directory:\n  {workDir}\n\n" +
                      $"Command:\n  {req.Command}\n" +
                      (!string.IsNullOrWhiteSpace(req.Reason) ? $"\nReason: {req.Reason}\n" : "") +
                      "\nAllow Slime to run this command?";

                if (!await ConfirmSensitiveActionAsync("Slime wants to run a terminal command", confirmDetails, alwaysRequire: true))
                {
                    sb.AppendLine($"- DECLINED BY USER: The user declined running `{req.Command}`. Do not retry unless asked.");
                    continue;
                }

                try
                {
                    if (isWslTarget)
                    {
                        var (wslExit, wslOutput, wslTimedOut) = await WslBridgeService.RunWslShellCommandAsync(
                            wslDistro, wslLinuxDir, req.Command, timeoutSeconds: 30);
                        if (wslTimedOut)
                        {
                            sb.AppendLine($"- TIMED OUT (30s): `{req.Command}`");
                            continue;
                        }
                        if (wslExit == 0) SlimeToolManager.RecordExternalModification();
                        sb.AppendLine($"WSL ({wslDistro}) Command: `{req.Command}` (exit code {wslExit})");
                        sb.AppendLine(string.IsNullOrWhiteSpace(wslOutput) ? "(no output)" : wslOutput);
                        continue;
                    }

                    string encodedCommand = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(req.Command));
                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoProfile -NonInteractive -EncodedCommand {encodedCommand}",
                        WorkingDirectory = workDir,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };

                    using var proc = System.Diagnostics.Process.Start(psi);
                    if (proc == null)
                    {
                        sb.AppendLine($"- FAILED: Could not start PowerShell for `{req.Command}`.");
                        continue;
                    }

                    var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                    var stderrTask = proc.StandardError.ReadToEndAsync();
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

                    try
                    {
                        await proc.WaitForExitAsync(cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        try { proc.Kill(entireProcessTree: true); } catch { }
                        sb.AppendLine($"- TIMED OUT (30s): `{req.Command}`");
                        continue;
                    }

                    string stdout = (await stdoutTask).Trim();
                    string stderr = (await stderrTask).Trim();
                    string combined = string.IsNullOrEmpty(stderr)
                        ? stdout
                        : (string.IsNullOrEmpty(stdout) ? stderr : $"{stdout}\n[stderr]\n{stderr}");

                    if (combined.Length > 8000)
                    {
                        combined = combined[..8000] + "\n... [output truncated]";
                    }

                    if (proc.ExitCode == 0) SlimeToolManager.RecordExternalModification();
                    sb.AppendLine($"Command: `{req.Command}` (exit code {proc.ExitCode})");
                    sb.AppendLine(string.IsNullOrWhiteSpace(combined) ? "(no output)" : combined);
                }
                catch (Exception ex)
                {
                    sb.AppendLine($"- FAILED (`{req.Command}`): {ex.Message}");
                }
            }

            return sb.ToString();
        }

        private async Task<string> ExecuteMcpToolCallsAsync(AiAgentResponse agentResp, string followUpPrompt)
        {
            var mcpCalls = agentResp.ToolCalls.Where(tc => McpClientService.IsMcpToolName(tc.Name)).ToList();
            if (mcpCalls.Count == 0) return followUpPrompt;

            var sb = new System.Text.StringBuilder(followUpPrompt);
            sb.AppendLine("\n[MCP TOOL RESULTS]");
            foreach (var call in mcpCalls)
            {
                string argPreview = call.Arguments.Count == 0
                    ? "(no arguments)"
                    : string.Join("\n", call.Arguments.Select(kv => $"  {kv.Key}: {kv.Value}"));
                string confirmDetails =
                    $"Slime wants to invoke external MCP tool `{call.Name}`:\n\n" +
                    $"{argPreview}\n\n" +
                    "Allow this MCP tool call?";

                if (!await ConfirmSensitiveActionAsync("Slime wants to call an external MCP tool", confirmDetails))
                {
                    sb.AppendLine($"Tool `{call.Name}`: DECLINED BY USER (or blocked from remote Discord session). Do not retry unless asked.");
                    continue;
                }

                string result = await _mcpClient.CallToolAsync(call.Name, call.Arguments);
                sb.AppendLine($"Tool `{call.Name}`:\n{result}");
            }
            return sb.ToString();
        }

        private string ExecutePendingScreenCaptures(string followUpPrompt, out List<AiImageAttachment> capturedImages)
        {
            capturedImages = [];
            var requests = SlimeToolManager.TakePendingScreenCaptures();
            if (requests.Count == 0) return followUpPrompt;

            bool fullScreen = string.Equals(requests[0], "full_screen", StringComparison.OrdinalIgnoreCase);
            var sb = new System.Text.StringBuilder(followUpPrompt);

            try
            {
                var (pngBytes, width, height, label) = CaptureScreenPng(fullScreen);
                if (pngBytes == null || pngBytes.Length == 0)
                {
                    sb.AppendLine("\n[SCREEN CAPTURE FAILED]\nCould not capture the screen or active window.");
                    return sb.ToString();
                }

                string shortLabel = label.Length > 60 ? label[..57] + "..." : label;
                string modeLabel = fullScreen ? "Full Screen" : "Active Window";
                capturedImages.Add(new AiImageAttachment(
                    "image/png",
                    Convert.ToBase64String(pngBytes),
                    $"{modeLabel}: {shortLabel} ({width}x{height})"));

                sb.AppendLine($"\n[SCREEN CAPTURE ATTACHED]");
                sb.AppendLine($"Captured {modeLabel}: \"{shortLabel}\" ({width}x{height}). The screenshot is attached in the next message; inspect it visually and answer the user's question.");
            }
            catch (Exception ex)
            {
                sb.AppendLine($"\n[SCREEN CAPTURE FAILED]\n{ex.Message}");
            }

            return sb.ToString();
        }

        public string FormatSlackUnansweredWithWaitingBadges(IReadOnlyList<SlackUnansweredItem> items)
        {
            var waitingList = _brainManager.GetActiveWaitingOn();
            return SlackService.FormatUnansweredSummary(
                items,
                waitingOnBadgeResolver: item =>
                {
                    var match = SlackWatcher.FindMatchingWaitingOn(item, waitingList);
                    return match != null ? $"Waiting-On #{match.Id}: {match.WhoOrProject}" : null;
                });
        }

        public async Task<string> GetFormattedSlackUnansweredAsync(int lookbackHours = 72)
        {
            var settings = LoadFullSettings();
            string? token = SlackService.ResolveToken(settings.SlackToken);
            if (string.IsNullOrWhiteSpace(token))
            {
                return "⚠️ Ingen Slack-token är inlagd ännu. Kör `/slack token` (eller högerklicka på Slime -> Settings -> Setup Wizard & All Settings... -> Integrations) och klistra in din `xoxp-...` (User Token) eller `xoxb-...` (Bot Token).";
            }

            _slackWatcher.SlackToken = settings.SlackToken;
            var auth = await _slackWatcher.Service.TestConnectionAsync(token);
            if (!auth.Ok)
            {
                return $"⚠️ Kunde inte ansluta till Slack API: {auth.Error}";
            }

            var items = await _slackWatcher.RefreshUnansweredAsync(lookbackHours, maxItems: 15);
            return FormatSlackUnansweredWithWaitingBadges(items);
        }

        public void PromptAndSaveSlackToken()
        {
            var currentSettings = LoadFullSettings();
            string token = SlimeInputDialog.Show(
                "Slack Configuration",
                "Enter your Slack User OAuth Token (xoxp-...) or Bot Token (xoxb-...):",
                currentSettings.SlackToken);

            if (!string.IsNullOrWhiteSpace(token) && token != "Enter your Key here!")
            {
                currentSettings.SlackToken = token.Trim();
                SaveFullSettings(currentSettings);
                _slackWatcher.Start(currentSettings.SlackToken);
                ShowTempMessage("Slack token saved! Watching @mentions & DMs 💬", "IDLE", 4);
                PlaySounds("Idle.wav");
            }
        }

        private async Task CheckCalendarAsync()
        {
            try
            {
                string? nextEvent = await _calendarWatcher.GetNextEventAsync();
                if (!string.IsNullOrEmpty(nextEvent))
                {
                    string message = $"Upcoming: {nextEvent}";
                    // Extract meeting title before " at HH:mm" or date to check for relevant Waiting-On items
                    int atIdx = nextEvent.LastIndexOf(" at ", StringComparison.OrdinalIgnoreCase);
                    string rawTitle = atIdx > 0 ? nextEvent[..atIdx].Trim() : nextEvent.Trim();
                    if (!string.IsNullOrWhiteSpace(rawTitle))
                    {
                        var waiting = _brainManager.GetActiveWaitingOn()
                            .FirstOrDefault(w => rawTitle.Contains(w.WhoOrProject, StringComparison.OrdinalIgnoreCase) ||
                                                 w.WhoOrProject.Contains(rawTitle, StringComparison.OrdinalIgnoreCase));
                        if (waiting != null)
                        {
                            message += $"\n⏳ Follow-up: {waiting.Description}";
                        }
                    }

                    ShowTempMessage(message, "NOTES", 6);
                    PublishAutomationEvent(new SlimeEvent(
                        "meeting_soon",
                        "CalendarWatcher",
                        message,
                        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["title"] = rawTitle,
                            ["event"] = nextEvent
                        }));
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Could not fetch calender: {ex.Message}");
            }
        }

        private void RefreshGitHubWatchedRepos(string? extraPath = null)
        {
            var paths = new List<string>();
            var currentSettings = LoadFullSettings();
            if (!string.IsNullOrWhiteSpace(currentSettings.ReposRootPath))
                paths.Add(currentSettings.ReposRootPath);
            paths.AddRange(_brainManager.GetBoundRepos().Values);
            if (!string.IsNullOrWhiteSpace(extraPath))
                paths.Add(extraPath);

            _gitHubWatcher.SetWatchedPaths(paths);
        }

        private void OnOpenBrowserClick(object sender, RoutedEventArgs e)
        {
            string url = SlimeInputDialog.Show("Open Browser", "Enter URL or search query:", "https://github.com");

            if (!string.IsNullOrWhiteSpace(url))
            {
                if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    url = "https://" + url;
                }

                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = url,
                        UseShellExecute = true
                    });
                    ShowTempMessage("Opening browser!", "CUTE", 3);
                    PlaySounds("Idle.wav");
                }
                catch (Exception ex)
                {
                    ShowTempMessage($"Could not open browser: {ex.Message}", "ERROR", 5);
                }
            }
        }

        //Notebook:

        private async Task HandleAnalyzeDatasetCommand(string csvPath)
        {
            try
            {
                if (!File.Exists(csvPath))
                {
                    ShowTempMessage("Dataset file not found!", "ERROR", 5);
                    return;
                }

                var settings = LoadFullSettings();
                IAiProvider provider = GetAiProvider(settings.SelectedProvider, settings);
                string apiKey = settings.SelectedProvider.ToLowerInvariant() switch
                {
                    "claude" => settings.ClaudeKey,
                    "openai" or "custom" or "ollama" => settings.OpenAiCompatibleApiKey,
                    _ => settings.GeminiKey
                };
                bool requiresKey = provider is not OpenAiCompatibleProvider openAi || !openAi.IsLocalEndpoint;
                if (requiresKey && (string.IsNullOrWhiteSpace(apiKey) || apiKey == "Enter your Key here!"))
                {
                    throw new InvalidOperationException($"Missing API Key for {settings.SelectedProvider}. Check settings!");
                }

                // 1. Läs in de första 15 raderna av CSV-filen
                var csvLines = File.ReadLines(csvPath).Take(15).ToList();
                string csvSample = string.Join(Environment.NewLine, csvLines);
                string fileNameWithoutExt = Path.GetFileNameWithoutExtension(csvPath);
                string fileName = Path.GetFileName(csvPath);

                // 2. Bygg prompten säkert utan klammer-krockar
                string prompt = "You are an expert Data Scientist. Analyze the following CSV columns and sample data for the file '" + fileName + "':\n" +
                                "```csv\n" + csvSample + "\n```\n" +
                                "Create a complete Exploratory Data Analysis (EDA) Jupyter Notebook in JSON format.\n" +
                                "The response MUST be a valid JSON object matching this schema exactly, without extra markdown formatting around it (pure JSON only):\n" +
                                "{\n" +
                                "  \"cells\": [\n" +
                                "    {\n" +
                                "      \"cell_type\": \"markdown\",\n" +
                                "      \"metadata\": {},\n" +
                                "      \"source\": [\"# Title\\n\", \"Description...\"]\n" +
                                "    },\n" +
                                "    {\n" +
                                "      \"cell_type\": \"code\",\n" +
                                "      \"metadata\": {},\n" +
                                "      \"source\": [\"import pandas as pd\\n\", \"df = pd.read_csv('...')\"],\n" +
                                "      \"outputs\": []\n" +
                                "    }\n" +
                                "  ]\n" +
                                "}\n" +
                                "Include cells for:\n" +
                                "1. Markdown with introduction.\n" +
                                "2. Code to read the CSV and display df.head(), df.info(), and df.describe().\n" +
                                "3. Code for basic visualizations using Seaborn/Matplotlib.\n" +
                                "Return ONLY valid JSON.";

                ShowTempMessage("Slime is analyzing dataset...", "THINKING", 4, speakIfTtsEnabled: false);
                PlaySounds("Idle.wav");

                // 3. Anropa AI-tjänsten (byt ut _aiService mot ditt faktiska fältnamn om det skiljer sig)
                string aiResponse = await AiService.AskSlime(prompt, provider, apiKey);
                // Rensa bort eventuella kodblock
                aiResponse = aiResponse.Trim();


                if (aiResponse.StartsWith("```json")) aiResponse = aiResponse[7..];
                if (aiResponse.StartsWith("```")) aiResponse = aiResponse[3..];
                if (aiResponse.EndsWith("```")) aiResponse = aiResponse[..^3];
                aiResponse = aiResponse.Trim();

                // 4. Deserialisera till NotebookRoot
                var notebook = System.Text.Json.JsonSerializer.Deserialize<NotebookRoot>(aiResponse);
                if (notebook == null || notebook.Cells.Count == 0)
                {
                    throw new Exception("Could not parse AI response into a valid notebook.");
                }

                // 5. Hitta var filen ska sparas
                string targetDirectory = Path.GetDirectoryName(csvPath) ?? Directory.GetCurrentDirectory();

                string notebooksDir = Path.Combine(targetDirectory, "notebooks");
                Directory.CreateDirectory(notebooksDir);

                string outputPath = Path.Combine(notebooksDir, $"{fileNameWithoutExt}_analysis.ipynb");

                // 6. Spara ner .ipynb-filen
                string jsonOutput = System.Text.Json.JsonSerializer.Serialize(notebook, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                await File.WriteAllTextAsync(outputPath, jsonOutput);

                ShowTempMessage("Notebook created!", "NOTES", 4);
                PlaySounds("Idle.wav");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error analyzing dataset: {ex.Message}");
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "slime_analyze_error.txt"), ex.ToString());
                ShowTempMessage($"Failed to analyze: {ex.Message}", "ERROR", 6);
            }
        }


        private void RoamingMenuItem_Click(object sender, RoutedEventArgs e)
        {
            _allowDesktopRoaming = RoamingMenuItem.IsChecked;
            var settings = LoadFullSettings();
            settings.AllowDesktopRoaming = _allowDesktopRoaming;
            SaveFullSettings(settings);

            string msg = _allowDesktopRoaming
                ? "Desktop roaming enabled! I might hop around when I'm bored."
                : "Desktop roaming disabled. I'll stay right where you put me!";
            ShowTempMessage(msg, "CUTE", 3);
        }

        private void SleepMenuItem_Click(object sender, RoutedEventArgs e)
        {
            _isAsleep = !_isAsleep;

            if (_isAsleep)
            {
                SleepMenuItem.Header = "Wake Up";
                if (SleepMenuItem.Icon is TextBlock sleepIcon) sleepIcon.Text = "☀️";
                ShowSlimeReaction("SLEEP", "Zzz... Goodnight...");
            }
            else
            {
                SleepMenuItem.Header = "Put to Sleep";
                if (SleepMenuItem.Icon is TextBlock sleepIcon) sleepIcon.Text = "🌙";
                ShowSlimeReaction("IDLE", "I'm awake again!");
            }
        }


        //animation

        // TODO [Eye Tracking PNG Layer Split Specification]:
        // Currently, all sprite frames in Images/<Skin>/<State>/*.png are flat single-layer PNGs
        // with the eyes baked directly into the body/character bitmap.
        // To enable true pupil/iris mouse-tracking in the future, split the IDLE (and optionally other) sprites
        // into 3 transparent PNG layers exported at the exact same pixel dimensions (e.g. 1024x1024):
        //   1. <frame>_base.png    - Body, face, mouth, and empty eye sockets / sclera base (NO pupils/irises).
        //   2. <frame>_eyes.png    - ONLY the pupils/irises and eye specular highlights on a transparent canvas.
        //                            In WPF, this Image layer will be placed between base and overlay and shifted
        //                            by ±4..8 px along X/Y toward the cursor position read via GetCursorPos.
        //   3. <frame>_overlay.png - Eyelashes, upper eyelids, eyebrows, blush, and hair bangs that sit in front
        //                            of the eyes so the moving pupils clip naturally under the eyelids/hair.
        // Recommended folder structure per skin: Images/<Skin>/IDLE/Layers/01_base.png, 01_eyes.png, 01_overlay.png.

        private void StartMotionLoop()
        {
            _motionTimer?.Stop();
            _motionTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(16) // ~60 fps
            };
            _motionTimer.Tick += (s, e) => UpdateMotion();
            _motionTimer.Start();
        }

        private void UpdateMotion()
        {
            double t = _motionClock.Elapsed.TotalSeconds;

            // Continuous breathing – runs across all states, scaled by Phase 5 Mood/Energy multiplier
            double breathFreq = 1.6 * _currentBreathingMultiplier;
            double breathScale = 1.0 + Math.Sin(t * breathFreq) * 0.015;
            double breathY = Math.Sin(t * breathFreq) * 1.5;

            // Impact pulse: damped spring bouncing back toward 0
            const double stiffness = 220.0, damping = 18.0, dt = 0.016;
            double force = -stiffness * _impactOffset - damping * _impactVelocity;
            _impactVelocity += force * dt;
            _impactOffset += _impactVelocity * dt;

            // Secondary sway & drag pendulum physics (SkewTransform keeps feet anchored on ground)
            const double skewStiffness = 140.0, skewDamping = 12.5;
            double skewForce = -skewStiffness * _skewOffset - skewDamping * _skewVelocity;
            _skewVelocity += skewForce * dt;
            _skewOffset += _skewVelocity * dt;
            _skewOffset = Math.Clamp(_skewOffset, -7.5, 7.5);

            double organicIdleSway = (_isAsleep || _isAfkSleeping)
                ? Math.Sin(t * 0.45) * 0.25
                : Math.Sin(t * 0.75) * 0.45;

            // Gravity drop & bounce physics after drag release
            if (_jumpOffsetY < 0 || Math.Abs(_jumpVelocityY) > 0.5)
            {
                const double gravity = 520.0;
                _jumpVelocityY += gravity * dt;
                _jumpOffsetY += _jumpVelocityY * dt;

                if (_jumpOffsetY >= 0)
                {
                    _jumpOffsetY = 0;
                    if (_jumpVelocityY > 45.0)
                    {
                        // Landing impact squash + small bounce
                        TriggerImpact(Math.Min(2.2, _jumpVelocityY / 95.0));
                        _jumpVelocityY = -_jumpVelocityY * 0.28;
                    }
                    else
                    {
                        _jumpVelocityY = 0;
                    }
                }
            }

            // Talking bounce when Slime is speaking (no typewriter text)
            double talkBob = 0;
            if (DateTime.Now < _talkingUntil && !_isAsleep && !_isAfkSleeping)
            {
                talkBob = Math.Abs(Math.Sin(t * 15.0));
            }

            // Occasional idle flavor tilt (only in IDLE, no new art required)
            if (DateTime.Now >= _nextIdleFlavorAt && !isInteracting && _currentPlayingState == "IDLE")
            {
                _ = PlayIdleFlavor();
                _nextIdleFlavorAt = DateTime.Now.AddSeconds(rng.Next(20, 45));
            }

            // Autonomous desktop roaming hops when idle and enabled (skip while doing a phone/slime-throw act)
            if (_allowDesktopRoaming && !_isRoamingHopActive && !_isDraggingWindow &&
                !isInteracting && !_isAsleep && !_isAfkSleeping && _currentPlayingState == "IDLE" &&
                _idleActMode == 0 && DateTime.Now >= _nextRoamingHopAt)
            {
                _nextRoamingHopAt = DateTime.Now.AddSeconds(rng.Next(35, 70));
                _ = PerformRoamingHopAsync();
            }

            double finalScaleX = breathScale - _impactOffset * 0.4 - talkBob * 0.018;
            double finalScaleY = breathScale + _impactOffset * 0.6 + talkBob * 0.032;
            double finalY = breathY + _jumpOffsetY - talkBob * 3.0;

            double dragLagX = _skewOffset * 1.15;

            SlimeScale.ScaleX = finalScaleX;
            SlimeScale.ScaleY = finalScaleY;
            SlimeSkew.AngleX = organicIdleSway + _skewOffset;
            SlimeTranslate.Y = finalY;
            SlimeTranslate.X = _flavorX + dragLagX;
            SlimeRotate.Angle = _flavorAngle * 0.4;

            // Dynamic Ground Shadow reacts to height and squash
            if (SlimeShadow != null && ShadowScale != null && ShadowTranslate != null)
            {
                double heightLift = Math.Max(0.0, -finalY);
                double shadowWidthFactor = Math.Clamp(finalScaleX - heightLift * 0.012, 0.55, 1.35);
                ShadowScale.ScaleX = shadowWidthFactor;
                ShadowScale.ScaleY = Math.Clamp(1.0 - heightLift * 0.01, 0.6, 1.2);
                ShadowTranslate.X = _flavorX + dragLagX;
                SlimeShadow.Opacity = Math.Clamp(0.85 - heightLift * 0.018, 0.25, 0.9);
            }

            // Periodic floating Zzz particles while sleeping
            if ((_isAsleep || _isAfkSleeping || _currentPlayingState == "SLEEP") && DateTime.Now >= _nextSleepZzzAt)
            {
                SpawnEmoteBurst("💤", 1, spin: false, isSlowFloat: true);
                _nextSleepZzzAt = DateTime.Now.AddSeconds(2.2);
            }

            UpdatePaperDollMotion(t, dt);
            UpdateExternalAvatarMotion(t);
            UpdateEmoteParticles(dt);
        }

        private static BitmapImage? LoadFrozenBitmap(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(path, UriKind.Absolute);
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch
            {
                return null;
            }
        }

        private static PaperDollProfile? LoadPaperDollLayers(string stateDir)
        {
            var paths = PaperDollResolver.ResolveLayers(stateDir);
            if (paths == null) return null;

            var baseImg = LoadFrozenBitmap(paths.Base);
            if (baseImg == null) return null;

            BitmapImage? LoadOptional(string? path) => path != null ? LoadFrozenBitmap(path) : null;

            return new PaperDollProfile
            {
                Base = baseImg,
                BackHair = LoadOptional(paths.BackHair),
                BaseLegs = LoadOptional(paths.BaseLegs),
                BaseChest = LoadOptional(paths.BaseChest),
                Head = LoadOptional(paths.Head),
                ArmLeft = LoadOptional(paths.ArmLeft),
                ArmLeftPhone = LoadOptional(paths.ArmLeftPhone),
                ArmRight = LoadOptional(paths.ArmRight),
                ArmRightThrowBackground = LoadOptional(paths.ArmRightThrowBackground),
                ArmRightThrow = LoadOptional(paths.ArmRightThrow),
                HandRightThrow = LoadOptional(paths.HandRightThrow),
                SlimeRightThrow = LoadOptional(paths.SlimeRightThrow),
                EyeWhite = LoadOptional(paths.EyeWhite),
                Eyes = LoadOptional(paths.Eyes),
                EyesBlink = LoadOptional(paths.EyesBlink),
                Nose = LoadOptional(paths.Nose),
                MouthClosed = LoadOptional(paths.MouthClosed),
                MouthOpen = LoadOptional(paths.MouthOpen),
                MouthSmile = LoadOptional(paths.MouthSmile),
                Eyebrows = LoadOptional(paths.Eyebrows),
                HairLeft = LoadOptional(paths.HairLeft),
                HairMid = LoadOptional(paths.HairMid),
                HairRight = LoadOptional(paths.HairRight),
                Overlay = LoadOptional(paths.Overlay),
                OverlayFrames = paths.OverlayFrames.Select(LoadFrozenBitmap).OfType<BitmapImage>().ToList(),
                MotionGroups = paths.MotionGroups
                    .Select(g => g.Select(LoadFrozenBitmap).OfType<BitmapImage>().ToList())
                    .Where(g => g.Count > 0)
                    .ToList(),
                CustomAnimations = paths.CustomAnimations
                    .Select(spec => new LoadedCustomAnimation
                    {
                        Spec = spec,
                        StaticLayers = spec.StaticLayers.Select(LoadFrozenBitmap).OfType<BitmapImage>().ToList(),
                        Frames = spec.Frames.Select(LoadFrozenBitmap).OfType<BitmapImage>().ToList()
                    })
                    .Where(a => a.Frames.Count > 0 || a.StaticLayers.Count > 0)
                    .ToList()
            };
        }

        private void ActivatePaperDoll(PaperDollProfile pd)
        {
            _activePaperDoll = pd;
            _isPaperDollBlinking = false;
            _lastMouthMode = -1;
            _lastOverlayFrameIdx = -1;
            Array.Fill(_lastMotionFrameIdx, -1);
            _eyeOffsetX = 0;
            _eyeOffsetY = 0;
            _headAngle = 0;
            _headOffsetX = 0;
            _headOffsetY = 0;
            _eyebrowOffsetY = 0;
            _idleActMode = 0;
            _nextIdleActAt = DateTime.Now.AddSeconds(rng.Next(5, 10));
            if (PdEyesTranslate != null)
            {
                PdEyesTranslate.X = 0;
                PdEyesTranslate.Y = 0;
            }
            if (PdHeadRotate != null) PdHeadRotate.Angle = 0;
            if (PdHeadTranslate != null) { PdHeadTranslate.X = 0; PdHeadTranslate.Y = 0; }
            if (PdEyebrowsTranslate != null) { PdEyebrowsTranslate.X = 0; PdEyebrowsTranslate.Y = 0; }
            if (PdMouthScale != null) { PdMouthScale.ScaleX = 1; PdMouthScale.ScaleY = 1; }

            if (SlimeImageBack != null)
            {
                SlimeImageBack.BeginAnimation(OpacityProperty, null);
                SlimeImageBack.Opacity = 0;
                SlimeImageBack.Source = null;
                SlimeImageBack.Visibility = Visibility.Collapsed;
            }
            SlimeImage.BeginAnimation(OpacityProperty, null);
            SlimeImage.Source = null;
            SlimeImage.Visibility = Visibility.Collapsed;

            if (PaperDollHost == null) return;
            if (PdBackHairImage != null) PdBackHairImage.Source = pd.BackHair;
            if (PdArmLeftImage != null)
            {
                PdArmLeftImage.Source = pd.ArmLeft;
                PdArmLeftImage.Visibility = pd.ArmLeft != null ? Visibility.Visible : Visibility.Collapsed;
            }
            if (PdArmLeftPhoneImage != null)
            {
                PdArmLeftPhoneImage.Source = pd.ArmLeftPhone;
                PdArmLeftPhoneImage.Visibility = Visibility.Collapsed;
            }
            PdBaseImage.Source = pd.Base;
            if (PdBaseLegsImage != null) PdBaseLegsImage.Source = pd.BaseLegs;
            if (PdBaseChestImage != null) PdBaseChestImage.Source = pd.BaseChest;
            if (PdArmRightImage != null)
            {
                PdArmRightImage.Source = pd.ArmRight;
                PdArmRightImage.Visibility = pd.ArmRight != null ? Visibility.Visible : Visibility.Collapsed;
            }
            if (PdArmRightThrowBackgroundImage != null)
            {
                PdArmRightThrowBackgroundImage.Source = pd.ArmRightThrowBackground;
                PdArmRightThrowBackgroundImage.Visibility = Visibility.Collapsed;
            }
            if (PdSlimeThrowImage != null)
            {
                PdSlimeThrowImage.Source = pd.SlimeRightThrow;
                PdSlimeThrowImage.Visibility = Visibility.Collapsed;
            }
            if (PdArmRightThrowImage != null)
            {
                PdArmRightThrowImage.Source = pd.ArmRightThrow;
                PdArmRightThrowImage.Visibility = Visibility.Collapsed;
            }
            if (PdHandRightThrowImage != null)
            {
                PdHandRightThrowImage.Source = pd.HandRightThrow;
                PdHandRightThrowImage.Visibility = Visibility.Collapsed;
            }
            if (PdHeadImage != null) PdHeadImage.Source = pd.Head;
            PdEyeWhiteImage.Source = pd.EyeWhite;
            PdEyesImage.Source = pd.Eyes;
            PdNoseImage.Source = pd.Nose;
            PdMouthImage.Source = pd.MouthSmile ?? pd.MouthClosed ?? pd.MouthOpen;
            PdBlinkImage.Source = pd.EyesBlink;
            PdBlinkImage.Visibility = Visibility.Collapsed;
            PdEyeWhiteImage.Visibility = Visibility.Visible;
            PdEyesImage.Visibility = Visibility.Visible;
            PdEyebrowsImage.Source = pd.Eyebrows;
            PdHairLeftImage.Source = pd.HairLeft;
            PdHairMidImage.Source = pd.HairMid;
            PdHairRightImage.Source = pd.HairRight;
            PdOverlayImage.Source = pd.Overlay;
            if (PdEffectImage != null)
            {
                PdEffectImage.Source = pd.OverlayFrames.Count > 0 ? pd.OverlayFrames[0] : null;
            }
            if (PdMotion1Image != null) PdMotion1Image.Source = pd.MotionGroups.Count > 0 ? pd.MotionGroups[0][0] : null;
            if (PdMotion2Image != null) PdMotion2Image.Source = pd.MotionGroups.Count > 1 ? pd.MotionGroups[1][0] : null;
            if (PdMotion3Image != null) PdMotion3Image.Source = pd.MotionGroups.Count > 2 ? pd.MotionGroups[2][0] : null;
            _activeCustomAnim = null;
            _lastCustomAnimName = null;
            _lastCustomAnimFrameIdx = -1;
            _customAnimStaticLoaded = false;
            if (PdCustomAnimStaticHost != null)
            {
                PdCustomAnimStaticHost.Children.Clear();
                PdCustomAnimStaticHost.Visibility = Visibility.Collapsed;
            }
            if (PdCustomAnimImage != null)
            {
                PdCustomAnimImage.Source = null;
                PdCustomAnimImage.Visibility = Visibility.Collapsed;
            }

            PaperDollHost.Visibility = Visibility.Visible;
            TriggerImpact(0.55);
        }

        private void DeactivatePaperDoll()
        {
            if (_activePaperDoll == null) return;
            _activePaperDoll = null;
            _isPaperDollBlinking = false;
            _lastMouthMode = -1;

            if (PaperDollHost != null) PaperDollHost.Visibility = Visibility.Collapsed;
            if (SlimeImageBack != null) SlimeImageBack.Visibility = Visibility.Visible;
            SlimeImage.Visibility = Visibility.Visible;
        }

        private void SetPaperDollBlink(bool blinking)
        {
            if (_activePaperDoll == null || _activePaperDoll.EyesBlink == null || PaperDollHost == null) return;
            _isPaperDollBlinking = blinking;
            PdBlinkImage.Visibility = blinking ? Visibility.Visible : Visibility.Collapsed;
            PdEyeWhiteImage.Visibility = blinking ? Visibility.Collapsed : Visibility.Visible;
            PdEyesImage.Visibility = blinking ? Visibility.Collapsed : Visibility.Visible;
        }

        private void UpdatePaperDollMotion(double t, double dt)
        {
            if (_activePaperDoll == null || PaperDollHost == null || PaperDollHost.Visibility != Visibility.Visible) return;

            bool isIdleAwake = _currentPlayingState == "IDLE" && !_isAsleep && !_isAfkSleeping;
            bool voiceSpeaking = VoiceService.IsSpeaking;
            bool isTalking = (voiceSpeaking || DateTime.Now < _talkingUntil) && _currentPlayingState != "SLEEP" && !_isAsleep && !_isAfkSleeping;
            bool isModularRig = _activePaperDoll.Head != null || _activePaperDoll.BaseChest != null;

            // 1. Proximity-only Cursor Eye-Tracking (~320px radius around Slime) + 2.5D Head Parallax
            double targetEyeX = 0;
            double targetEyeY = 0;
            double targetHeadAngle = 0;
            double targetHeadX = 0;
            double targetHeadY = 0;
            bool cursorNearSlime = false;
            bool cursorVeryCloseToSlime = false;

            if (isIdleAwake && !_isPaperDollBlinking && GetCursorPos(out var cursorPt))
            {
                try
                {
                    var source = PresentationSource.FromVisual(this);
                    double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                    double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

                    double eyeScreenX = (Left + Width * 0.52) * dpiX;
                    double eyeScreenY = (Top + Height * 0.42) * dpiY;

                    double dx = cursorPt.X - eyeScreenX;
                    double dy = cursorPt.Y - eyeScreenY;
                    double dist = Math.Sqrt(dx * dx + dy * dy);
                    double proximityRadius = 320.0 * dpiX;
                    double interruptRadius = 145.0 * dpiX;

                    if (dist <= interruptRadius)
                    {
                        cursorVeryCloseToSlime = true;
                    }

                    if (dist <= proximityRadius && dist > 10.0)
                    {
                        cursorNearSlime = true;
                        double falloff = Math.Clamp(1.0 - (dist / proximityRadius) * 0.35, 0.35, 1.0);
                        double normX = Math.Clamp(dx / (220.0 * dpiX), -1.0, 1.0) * falloff;
                        double normY = Math.Clamp(dy / (220.0 * dpiY), -1.0, 1.0) * falloff;
                        targetEyeX = normX * 2.4;
                        targetEyeY = normY * 1.7;
                        if (isModularRig)
                        {
                            targetHeadAngle = normX * 3.4;
                            targetHeadX = normX * 1.6;
                            targetHeadY = normY * 1.1;
                        }
                    }
                }
                catch { }
            }

            // 1b. Autonomous IDLE Mini-Acts (Phone check & Slime-Throw!)
            // Start only when cursor is away, but only cancel an ongoing act if the user interacts/talks or brings the cursor very close.
            bool canStartIdleAct = isIdleAwake && !isInteracting && !isTalking && !cursorNearSlime && !_isDraggingWindow && !_isRoamingHopActive;
            bool canKeepIdleAct = isIdleAwake && !isInteracting && !isTalking && !cursorVeryCloseToSlime && !_isDraggingWindow && !_isRoamingHopActive;
            bool hasPhone = _activePaperDoll.ArmLeftPhone != null;
            bool hasThrow = _activePaperDoll.SlimeRightThrow != null && _activePaperDoll.ArmRightThrow != null;
            bool hasCustomAnims = _activePaperDoll.CustomAnimations.Count > 0;

            if (!canKeepIdleAct && _idleActMode != 0)
            {
                // User approached closely or started talking: stop idle act and perk up!
                _idleActMode = 0;
                _activeCustomAnim = null;
                _lastCustomAnimFrameIdx = -1;
                _customAnimStaticLoaded = false;
                _nextIdleActAt = DateTime.Now.AddSeconds(rng.Next(8, 15));
            }
            else if (canStartIdleAct && _idleActMode == 0 && (hasPhone || hasThrow || hasCustomAnims) && DateTime.Now >= _nextIdleActAt)
            {
                var availableModes = new List<int>();
                if (hasPhone) availableModes.Add(1);
                if (hasThrow) availableModes.Add(2);
                if (hasCustomAnims) availableModes.Add(3);

                if (availableModes.Count > 1 && availableModes.Contains(_lastIdleActMode))
                {
                    availableModes.Remove(_lastIdleActMode);
                }
                _idleActMode = availableModes[rng.Next(availableModes.Count)];
                _lastIdleActMode = _idleActMode;
                _idleActStartClock = t;

                if (_idleActMode == 3 && hasCustomAnims)
                {
                    var pool = _activePaperDoll.CustomAnimations;
                    var candidates = pool.Count > 1 && !string.IsNullOrEmpty(_lastCustomAnimName)
                        ? pool.Where(a => !string.Equals(a.Spec.Name, _lastCustomAnimName, StringComparison.OrdinalIgnoreCase)).ToList()
                        : pool;
                    _activeCustomAnim = candidates[rng.Next(candidates.Count)];
                    _lastCustomAnimName = _activeCustomAnim.Spec.Name;
                    _lastCustomAnimFrameIdx = -1;
                    _customAnimStaticLoaded = false;
                    _idleActEndsAt = DateTime.Now.AddSeconds(_activeCustomAnim.Spec.DurationSec);
                }
                else
                {
                    _activeCustomAnim = null;
                    _idleActEndsAt = DateTime.Now.AddSeconds(_idleActMode == 1 ? rng.Next(8, 16) : rng.Next(6, 10));
                }
            }
            else if (_idleActMode != 0 && DateTime.Now >= _idleActEndsAt)
            {
                _idleActMode = 0;
                _activeCustomAnim = null;
                _lastCustomAnimFrameIdx = -1;
                _customAnimStaticLoaded = false;
                _nextIdleActAt = DateTime.Now.AddSeconds(rng.Next(8, 15));
            }

            // Apply custom folder-based IDLE animation (IDLE/Layers/Animations/<name>/) + declarative motion script
            bool showCustomAnim = _idleActMode == 3 && _activeCustomAnim != null &&
                                  (_activeCustomAnim.Frames.Count > 0 || _activeCustomAnim.StaticLayers.Count > 0);
            if (PdCustomAnimStaticHost != null)
            {
                if (showCustomAnim && _activeCustomAnim!.StaticLayers.Count > 0)
                {
                    if (!_customAnimStaticLoaded)
                    {
                        _customAnimStaticLoaded = true;
                        PdCustomAnimStaticHost.Children.Clear();
                        foreach (var bmp in _activeCustomAnim.StaticLayers)
                        {
                            PdCustomAnimStaticHost.Children.Add(new Image
                            {
                                Source = bmp,
                                Stretch = Stretch.Uniform,
                                IsHitTestVisible = false
                            });
                        }
                    }
                    PdCustomAnimStaticHost.Visibility = Visibility.Visible;
                }
                else
                {
                    _customAnimStaticLoaded = false;
                    if (PdCustomAnimStaticHost.Visibility == Visibility.Visible)
                    {
                        PdCustomAnimStaticHost.Visibility = Visibility.Collapsed;
                        PdCustomAnimStaticHost.Children.Clear();
                    }
                }
            }

            if (PdCustomAnimImage != null)
            {
                if (showCustomAnim && _activeCustomAnim!.Frames.Count > 0)
                {
                    var spec = _activeCustomAnim.Spec;
                    var frames = _activeCustomAnim.Frames;
                    double elapsed = Math.Max(0, t - _idleActStartClock);

                    int frameIdx;
                    if (frames.Count == 1)
                    {
                        frameIdx = 0;
                    }
                    else if (spec.PingPong)
                    {
                        int span = (frames.Count - 1) * 2;
                        int step = (int)Math.Floor(elapsed * spec.Fps) % span;
                        frameIdx = step < frames.Count ? step : span - step;
                    }
                    else
                    {
                        frameIdx = (int)Math.Floor(elapsed * spec.Fps) % frames.Count;
                    }

                    if (frameIdx != _lastCustomAnimFrameIdx)
                    {
                        _lastCustomAnimFrameIdx = frameIdx;
                        PdCustomAnimImage.Source = frames[frameIdx];
                    }

                    var (tx, ty, angle, scale) = PaperDollResolver.EvaluateMotion(spec.Motion, elapsed);
                    if (PdCustomAnimScale != null) { PdCustomAnimScale.ScaleX = scale; PdCustomAnimScale.ScaleY = scale; }
                    if (PdCustomAnimRotate != null) PdCustomAnimRotate.Angle = angle;
                    if (PdCustomAnimTranslate != null) { PdCustomAnimTranslate.X = tx; PdCustomAnimTranslate.Y = ty; }
                    PdCustomAnimImage.Visibility = Visibility.Visible;
                }
                else
                {
                    PdCustomAnimImage.Visibility = Visibility.Collapsed;
                }
            }

            bool hideLeftArmForCustom = showCustomAnim && _activeCustomAnim!.Spec.HideLayers.Contains("arm-left");
            bool hideRightArmForCustom = showCustomAnim && _activeCustomAnim!.Spec.HideLayers.Contains("arm-right");

            // Apply left arm / phone visibility & motion
            if (PdArmLeftImage != null && PdArmLeftPhoneImage != null)
            {
                bool showPhone = _idleActMode == 1 && hasPhone;
                PdArmLeftPhoneImage.Visibility = showPhone ? Visibility.Visible : Visibility.Collapsed;
                PdArmLeftImage.Visibility = (!showPhone && !hideLeftArmForCustom && _activePaperDoll.ArmLeft != null) ? Visibility.Visible : Visibility.Collapsed;

                if (showPhone)
                {
                    if (PdArmLeftPhoneTranslate != null)
                    {
                        PdArmLeftPhoneTranslate.Y = Math.Sin((t - _idleActStartClock) * 2.2) * 1.2;
                        PdArmLeftPhoneTranslate.X = Math.Sin((t - _idleActStartClock) * 1.3) * 0.6;
                    }
                    // Look slightly down & left toward the phone
                    targetEyeX = -1.1;
                    targetEyeY = 1.4;
                    targetHeadAngle = -2.8;
                    targetHeadY = 1.2;
                }
                else if (PdArmLeftRotate != null)
                {
                    PdArmLeftRotate.Angle = Math.Sin(t * 1.5) * 1.8 - _skewOffset * 0.35;
                }
            }

            // Apply right arm / slime-throw visibility & real gravity parabola toss!
            if (PdArmRightImage != null && PdSlimeThrowImage != null && PdArmRightThrowImage != null && PdHandRightThrowImage != null)
            {
                bool showThrow = _idleActMode == 2 && hasThrow;
                if (PdArmRightThrowBackgroundImage != null)
                {
                    PdArmRightThrowBackgroundImage.Visibility = (showThrow && _activePaperDoll.ArmRightThrowBackground != null) ? Visibility.Visible : Visibility.Collapsed;
                }
                PdSlimeThrowImage.Visibility = showThrow ? Visibility.Visible : Visibility.Collapsed;
                PdArmRightThrowImage.Visibility = showThrow ? Visibility.Visible : Visibility.Collapsed;
                PdHandRightThrowImage.Visibility = (showThrow && _activePaperDoll.HandRightThrow != null) ? Visibility.Visible : Visibility.Collapsed;
                PdArmRightImage.Visibility = (!showThrow && !hideRightArmForCustom && _activePaperDoll.ArmRight != null) ? Visibility.Visible : Visibility.Collapsed;

                if (showThrow)
                {
                    double elapsed = Math.Max(0.0, t - _idleActStartClock);
                    const double tossCycle = 0.95; // seconds per toss & catch
                    double phase = (elapsed % tossCycle) / tossCycle; // 0..1

                    double slimeY = 0;
                    double slimeScaleX = 1.0;
                    double slimeScaleY = 1.0;
                    double handRecoilY = 0;
                    double armRecoilAngle = 0;

                    if (phase < 0.72)
                    {
                        // Parabolic flight up and back down into hand
                        double p = phase / 0.72;
                        slimeY = -4.0 * 32.0 * p * (1.0 - p);
                        double stretch = Math.Abs(1.0 - 2.0 * p) * 0.10;
                        slimeScaleX = 1.0 - stretch * 0.6;
                        slimeScaleY = 1.0 + stretch;
                        // Brief upward flick at launch
                        if (p < 0.18)
                        {
                            handRecoilY = -Math.Sin((p / 0.18) * Math.PI) * 3.5;
                            armRecoilAngle = -Math.Sin((p / 0.18) * Math.PI) * 4.0;
                        }
                    }
                    else
                    {
                        // Catch squash in hand!
                        double c = (phase - 0.72) / 0.28;
                        double squash = Math.Sin(c * Math.PI);
                        slimeScaleX = 1.0 + squash * 0.18;
                        slimeScaleY = 1.0 - squash * 0.16;
                        slimeY = squash * 2.2;
                        handRecoilY = squash * 2.4;
                        armRecoilAngle = squash * 2.5;
                    }

                    if (PdSlimeThrowTranslate != null) PdSlimeThrowTranslate.Y = slimeY;
                    if (PdSlimeThrowScale != null) { PdSlimeThrowScale.ScaleX = slimeScaleX; PdSlimeThrowScale.ScaleY = slimeScaleY; }
                    if (PdHandRightThrowTranslate != null) PdHandRightThrowTranslate.Y = handRecoilY;
                    if (PdArmRightThrowRotate != null) PdArmRightThrowRotate.Angle = armRecoilAngle;

                    // Eyes and head playfully follow the tossed mini-slime!
                    double heightNorm = Math.Clamp(-slimeY / 32.0, 0.0, 1.0);
                    targetEyeX = 1.3;
                    targetEyeY = 0.6 - heightNorm * 2.4;
                    targetHeadAngle = 2.2 - heightNorm * 3.5;
                    targetHeadY = -heightNorm * 1.4;
                }
                else if (PdArmRightRotate != null)
                {
                    PdArmRightRotate.Angle = -Math.Sin(t * 1.5 + 0.4) * 1.8 - _skewOffset * 0.35;
                }
            }

            // 1c. Spontaneous subtle eye saccades when cursor is away and no IDLE act is active
            if (isIdleAwake && !cursorNearSlime && _idleActMode == 0 && !isTalking)
            {
                if (DateTime.Now >= _nextSaccadeAt)
                {
                    _saccadeX = (rng.NextDouble() * 2.0 - 1.0) * 1.4;
                    _saccadeY = (rng.NextDouble() * 2.0 - 1.0) * 0.8;
                    _saccadeEndsAt = DateTime.Now.AddMilliseconds(rng.Next(900, 1800));
                    _nextSaccadeAt = DateTime.Now.AddSeconds(rng.Next(5, 11));
                }
                if (DateTime.Now < _saccadeEndsAt)
                {
                    targetEyeX = _saccadeX;
                    targetEyeY = _saccadeY;
                }
            }

            double lerp = Math.Min(1.0, dt * 10.0);
            double headLerp = Math.Min(1.0, dt * 6.5);
            _eyeOffsetX += (targetEyeX - _eyeOffsetX) * lerp;
            _eyeOffsetY += (targetEyeY - _eyeOffsetY) * lerp;
            _headAngle += (targetHeadAngle - _headAngle) * headLerp;
            _headOffsetX += (targetHeadX - _headOffsetX) * headLerp;
            _headOffsetY += (targetHeadY - _headOffsetY) * headLerp;

            // Expressive eyebrows: lift gently when talking or looking up, lower slightly when grumpy
            double targetBrowY = (isTalking ? -Math.Abs(Math.Sin(t * 6.5)) * 1.1 : 0)
                                 + Math.Min(0, _eyeOffsetY * 0.35)
                                 + (_currentMoodValue < 40 ? 0.8 : 0);
            _eyebrowOffsetY += (targetBrowY - _eyebrowOffsetY) * lerp;

            if (PdEyesTranslate != null)
            {
                PdEyesTranslate.X = _eyeOffsetX;
                PdEyesTranslate.Y = _eyeOffsetY;
            }
            if (PdHeadRotate != null) PdHeadRotate.Angle = _headAngle;
            if (PdHeadTranslate != null)
            {
                PdHeadTranslate.X = _headOffsetX;
                PdHeadTranslate.Y = _headOffsetY;
            }
            if (PdEyebrowsTranslate != null) PdEyebrowsTranslate.Y = _eyebrowOffsetY;

            // Independent chest breathing when modular base-chest layer exists
            if (_activePaperDoll.BaseChest != null && PdBaseChestTranslate != null && PdBaseChestScale != null)
            {
                double chestBreath = Math.Sin(t * 1.6 * _currentBreathingMultiplier);
                PdBaseChestTranslate.Y = chestBreath * 1.2;
                PdBaseChestScale.ScaleY = 1.0 + chestBreath * 0.014;
                PdBaseChestScale.ScaleX = 1.0 + chestBreath * 0.008;
            }

            // 2. Clean frame-swapped lip-sync while talking (never ScaleY-distort full-canvas PNG layers)
            if (PdMouthImage != null)
            {
                if (PdMouthScale != null && PdMouthScale.ScaleY != 1.0)
                {
                    PdMouthScale.ScaleY = 1.0;
                }

                int desiredMode;
                BitmapImage? desiredBmp = null;

                if (isTalking && _activePaperDoll.MouthOpen != null && (_activePaperDoll.MouthClosed != null || _activePaperDoll.MouthSmile != null))
                {
                    if (voiceSpeaking && VoiceService.HasLiveAmplitude)
                    {
                        float amp = VoiceService.CurrentSpeechAmplitude;
                        if (amp > 0.14f)
                        {
                            desiredMode = 1;
                            desiredBmp = _activePaperDoll.MouthOpen;
                        }
                        else if (amp > 0.05f && _activePaperDoll.MouthSmile != null)
                        {
                            desiredMode = 2;
                            desiredBmp = _activePaperDoll.MouthSmile;
                        }
                        else
                        {
                            desiredMode = 0;
                            desiredBmp = _activePaperDoll.MouthClosed ?? _activePaperDoll.MouthSmile;
                        }
                    }
                    else
                    {
                        double syllableWave = Math.Sin(t * 15.0) + 0.45 * Math.Sin(t * 25.0);
                        bool openPhase = syllableWave > 0.05;
                        desiredMode = openPhase ? 1 : 0;
                        desiredBmp = openPhase
                            ? _activePaperDoll.MouthOpen
                            : (_activePaperDoll.MouthClosed ?? _activePaperDoll.MouthSmile);
                    }
                }
                else if (_currentMoodValue >= 55 && _activePaperDoll.MouthSmile != null)
                {
                    desiredMode = 2;
                    desiredBmp = _activePaperDoll.MouthSmile;
                }
                else
                {
                    desiredMode = 0;
                    desiredBmp = _activePaperDoll.MouthClosed ?? _activePaperDoll.MouthSmile ?? _activePaperDoll.MouthOpen;
                }

                if (desiredMode != _lastMouthMode && desiredBmp != null)
                {
                    _lastMouthMode = desiredMode;
                    PdMouthImage.Source = desiredBmp;
                }
            }

            // 3. Secondary hair sway (front strands + delayed backhair pendulum)
            double hairBaseSway = Math.Sin(t * 1.4 - 0.5) * 1.1 + _skewOffset * 0.25 - _headAngle * 0.25;
            if (PdHairLeftRotate != null) PdHairLeftRotate.Angle = hairBaseSway;
            if (PdHairMidRotate != null) PdHairMidRotate.Angle = hairBaseSway * 0.7;
            if (PdHairRightRotate != null) PdHairRightRotate.Angle = hairBaseSway * 1.05;
            if (PdBackHairRotate != null) PdBackHairRotate.Angle = Math.Sin(t * 1.25 - 0.9) * 1.4 + _skewOffset * 0.32 - _headAngle * 0.3;

            // 4. Animated overlay frames (e.g. warning-1/2/3, screen-flicker-1/2/3, heart-1/2/3, drops-1/2)
            if (PdEffectImage != null && _activePaperDoll.OverlayFrames.Count > 1)
            {
                int frameIdx = (int)(t * 5.5) % _activePaperDoll.OverlayFrames.Count;
                if (frameIdx != _lastOverlayFrameIdx)
                {
                    _lastOverlayFrameIdx = frameIdx;
                    PdEffectImage.Source = _activePaperDoll.OverlayFrames[frameIdx];
                }
            }

            // 5. Independent slime-motion drip pairs (slimemotion-1-1/1-2, 2-1/2-2, 3-1/3-2)
            Image?[] motionTargets = [PdMotion1Image, PdMotion2Image, PdMotion3Image];
            for (int g = 0; g < Math.Min(3, _activePaperDoll.MotionGroups.Count); g++)
            {
                var group = _activePaperDoll.MotionGroups[g];
                var targetImg = motionTargets[g];
                if (targetImg == null || group.Count <= 1) continue;

                int idx = (int)((t + g * 0.45) * 1.4) % group.Count;
                if (idx != _lastMotionFrameIdx[g])
                {
                    _lastMotionFrameIdx[g] = idx;
                    targetImg.Source = group[idx];
                }
            }
        }

        private async Task PerformRoamingHopAsync()
        {
            if (_isRoamingHopActive || _isDraggingWindow || _isAsleep || _isAfkSleeping) return;
            _isRoamingHopActive = true;

            try
            {
                var workArea = SystemParameters.WorkArea;
                double minLeft = workArea.Left + 10;
                double maxLeft = Math.Max(minLeft, workArea.Right - Width - 10);

                double step = rng.Next(28, 62) * (rng.Next(0, 2) == 0 ? -1 : 1);
                double targetLeft = Left + step;

                // Reverse direction if near screen edges
                if (targetLeft < minLeft || targetLeft > maxLeft)
                {
                    step = -step;
                    targetLeft = Math.Clamp(Left + step, minLeft, maxLeft);
                }

                double startLeft = Left;
                double actualStep = targetLeft - startLeft;
                if (Math.Abs(actualStep) < 8) return;

                // Anticipation crouch before jump
                TriggerImpact(0.9);
                _skewVelocity += actualStep > 0 ? -25.0 : 25.0;
                await Task.Delay(90);

                const int jumpDurationMs = 380;
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < jumpDurationMs && !_isDraggingWindow && !_isAsleep)
                {
                    double p = Math.Min(1.0, sw.ElapsedMilliseconds / (double)jumpDurationMs);
                    double easedX = 1 - Math.Pow(1 - p, 2);
                    Left = startLeft + actualStep * easedX;

                    // Parabolic jump arc
                    _jumpOffsetY = -22.0 * 4.0 * p * (1.0 - p);
                    await Task.Delay(16);
                }

                _jumpOffsetY = 0;
                TriggerImpact(1.35);
            }
            catch { }
            finally
            {
                _jumpOffsetY = 0;
                _isRoamingHopActive = false;
            }
        }

        private void SpawnEmoteBurst(string symbol, int count = 2, bool spin = false, bool isSlowFloat = false)
        {
            if (EmoteCanvas == null) return;

            // Cap active particles to keep rendering lightweight
            while (_activeParticles.Count > 18)
            {
                EmoteCanvas.Children.Remove(_activeParticles[0].Element);
                _activeParticles.RemoveAt(0);
            }

            for (int i = 0; i < count; i++)
            {
                var scale = new ScaleTransform(0.6, 0.6);
                var rotate = new RotateTransform(0);
                var translate = new TranslateTransform(0, 0);
                var transformGroup = new TransformGroup();
                transformGroup.Children.Add(scale);
                transformGroup.Children.Add(rotate);
                transformGroup.Children.Add(translate);

                var tb = new TextBlock
                {
                    Text = symbol,
                    FontSize = isSlowFloat ? 18 : rng.Next(17, 23),
                    IsHitTestVisible = false,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = transformGroup,
                    Opacity = 1.0
                };

                double startX = isSlowFloat
                    ? 115 + rng.Next(-12, 18)
                    : 85 + rng.Next(-35, 45);
                double startY = isSlowFloat
                    ? 35 + rng.Next(-8, 8)
                    : 30 + rng.Next(-15, 25);

                double vx = isSlowFloat
                    ? rng.NextDouble() * 10 - 2
                    : (rng.NextDouble() - 0.5) * 55;
                double vy = isSlowFloat
                    ? -22 - rng.NextDouble() * 8
                    : -45 - rng.NextDouble() * 35;

                translate.X = startX;
                translate.Y = startY;

                EmoteCanvas.Children.Add(tb);
                _activeParticles.Add(new EmoteParticle
                {
                    Element = tb,
                    Translate = translate,
                    Rotate = rotate,
                    Scale = scale,
                    X = startX,
                    Y = startY,
                    Vx = vx,
                    Vy = vy,
                    SpinSpeed = spin ? (rng.Next(0, 2) == 0 ? -240 : 240) : 0,
                    WavePhase = rng.NextDouble() * Math.PI * 2,
                    WaveAmplitude = isSlowFloat ? 12.0 : 5.0,
                    Age = 0,
                    Lifetime = isSlowFloat ? 2.1 : 1.15
                });
            }
        }

        private void UpdateEmoteParticles(double dt)
        {
            if (_activeParticles.Count == 0) return;

            for (int i = _activeParticles.Count - 1; i >= 0; i--)
            {
                var p = _activeParticles[i];
                p.Age += dt;

                if (p.Age >= p.Lifetime)
                {
                    EmoteCanvas.Children.Remove(p.Element);
                    _activeParticles.RemoveAt(i);
                    continue;
                }

                double progress = p.Age / p.Lifetime;
                p.X += p.Vx * dt;
                p.Y += p.Vy * dt;

                double waveOffset = Math.Sin(p.WavePhase + p.Age * 4.5) * p.WaveAmplitude;
                p.Translate.X = p.X + waveOffset;
                p.Translate.Y = p.Y;

                if (Math.Abs(p.SpinSpeed) > 0.1)
                {
                    p.Rotate.Angle += p.SpinSpeed * dt;
                }

                double scaleVal = progress < 0.2
                    ? 0.6 + (progress / 0.2) * 0.5
                    : 1.1 - ((progress - 0.2) / 0.8) * 0.25;
                p.Scale.ScaleX = scaleVal;
                p.Scale.ScaleY = scaleVal;

                p.Element.Opacity = progress < 0.65
                    ? 1.0
                    : Math.Max(0.0, 1.0 - (progress - 0.65) / 0.35);
            }
        }

        // Anropas när en ny state faktiskt börjar spelas
        private void TriggerImpact(double strength = 1.0)
        {
            _impactVelocity -= 6.0 * strength;
        }

        private async Task PlayIdleFlavor()
        {
            int variant = rng.Next(0, 2); // 0 = titta åt sidan, 1 = liten lutning tillbaka
            double angle = variant == 0 ? (rng.Next(0, 2) == 0 ? -2 : 2) : 0;
            double x = variant == 0 ? angle * 1.5 : 0;

            await AnimateFlavorTo(angle, x, 400);
            await Task.Delay(900);
            await AnimateFlavorTo(0, 0, 500);
        }

        private async Task AnimateFlavorTo(double angle, double x, int durationMs)
        {
            double startAngle = _flavorAngle, startX = _flavorX;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < durationMs)
            {
                double p = Math.Min(1.0, sw.ElapsedMilliseconds / (double)durationMs);
                double eased = 1 - Math.Pow(1 - p, 3);
                _flavorAngle = startAngle + (angle - startAngle) * eased;
                _flavorX = startX + (x - startX) * eased;
                await Task.Delay(16);
            }
            _flavorAngle = angle;
            _flavorX = x;
        }


        //LOAD AND SAVE FUNCTIONS
        public void SaveFullSettings(SlimeSettings settings)
        {
            SlimeSettings.Save(settings);
        }

        public SlimeSettings LoadFullSettings()
        {
            return SlimeSettings.Load();
        }


        //CLI
        private void SetupCommandWatcher()
        {
            string commandFile = Path.Combine(Path.GetTempPath(), "slime_command.json");
            if (!File.Exists(commandFile)) File.WriteAllText(commandFile, "");

            _cliCommandWatcher = new FileSystemWatcher(Path.GetTempPath(), "slime_command.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size
            };

            _cliCommandWatcher.Changed += async (s, e) =>
            {
                try
                {
                    _cliCommandWatcher.EnableRaisingEvents = false;
                    await Task.Delay(100);
                    string fileContent = File.ReadAllText(commandFile).Trim();

                    if (!string.IsNullOrWhiteSpace(fileContent))
                    {
                        string prompt = "";
                        string? requestId = null;
                        string? workingDir = null;

                        // Säker parsning: Kolla om det är JSON först
                        if (fileContent.StartsWith("{"))
                        {
                            try
                            {
                                using var doc = JsonDocument.Parse(fileContent);
                                if (doc.RootElement.TryGetProperty("Prompt", out var promptProp))
                                {
                                    prompt = promptProp.GetString() ?? "";
                                }
                                if (doc.RootElement.TryGetProperty("RequestId", out var idProp))
                                {
                                    requestId = idProp.GetString();
                                }
                                if (doc.RootElement.TryGetProperty("WorkingDir", out var wdProp))
                                {
                                    workingDir = wdProp.GetString();
                                }
                            }
                            catch { /* Svälj trasig JSON och gå vidare, faller tillbaka på tom sträng */ }
                        }
                        else
                        {
                            // Om det inte är formaterad JSON, anta att det är råtext från CLI
                            prompt = fileContent;
                        }

                        if (prompt.StartsWith("SET_SKIN:", StringComparison.OrdinalIgnoreCase))
                        {
                            string newSkin = prompt[9..].Trim();
                            if (newSkin.Length > 0) newSkin = string.Concat(char.ToUpperInvariant(newSkin[0]), newSkin.AsSpan(1).ToString().ToLowerInvariant());

                            Dispatcher.Invoke(() =>
                            {
                                currentSkin = newSkin;
                                var settings = LoadFullSettings();
                                settings.CurrentSkin = currentSkin;
                                SaveFullSettings(settings);
                                LoadAnimations();
                                StartMotionLoop();
                                ShowTempMessage($"Changed skin to {currentSkin}!", "FUNNY", 3);
                            });
                        }
                        else if (prompt.StartsWith("CAL_ADD:", StringComparison.OrdinalIgnoreCase))
                        {
                            string eventTitle = prompt[8..].Trim();

                            _ = Task.Run(async () =>
                            {
                                bool success = await _calendarWatcher.AddEventAsync(eventTitle);

                                Dispatcher.Invoke(() =>
                                {
                                    if (success)
                                    {
                                        ShowTempMessage($"Added \"{eventTitle}\" to calendar!", "NOTES", 5);
                                        PlaySounds("Idle.wav");
                                    }
                                    else
                                    {
                                        ShowTempMessage("Failed to add to calendar...", "ERROR", 5);
                                    }
                                });
                            });
                        }
                        else if (prompt.StartsWith("ANALYZE_DATASET:", StringComparison.OrdinalIgnoreCase))
                        {
                            string csvPath = prompt[16..].Trim();
                            _ = Task.Run(() => HandleAnalyzeDatasetCommand(csvPath));
                        }
                        else if (prompt.Equals("DAILY_BRIEF", StringComparison.OrdinalIgnoreCase))
                        {
                            _ = Task.Run(async () =>
                            {
                                var cwdRepo = _brainManager.FindBoundRepoForDirectory(workingDir);
                                string thread = cwdRepo?.Tag ?? "General";
                                string brief = await BuildDailyBriefingAsync(thread);
                                WriteCliResponse(requestId, brief);
                            });
                        }
                        else if (prompt.StartsWith("UNDO_EDIT:", StringComparison.OrdinalIgnoreCase))
                        {
                            string targetTag = prompt[10..].Trim();
                            Dispatcher.Invoke(() =>
                            {
                                var cwdRepo = _brainManager.FindBoundRepoForDirectory(workingDir);
                                string tagToUndo = !string.IsNullOrWhiteSpace(targetTag)
                                    ? targetTag
                                    : (cwdRepo?.Tag ?? (_chatWindow?.CurrentThread ?? "General"));
                                string? basePath = cwdRepo?.Path;
                                var (ok, _, msg) = _brainManager.UndoLastFileChange(tagToUndo, basePath);
                                ShowTempMessage(msg, ok ? "HURRAY" : "UNSURE", 4);
                                WriteCliResponse(requestId, msg, !ok);
                            });
                        }
                        else if (prompt.StartsWith("BIND_REPO:", StringComparison.OrdinalIgnoreCase))
                        {
                            var parts = prompt[10..].Split('|');
                            if (parts.Length == 2)
                            {
                                string tag = parts[0];
                                string path = parts[1];

                                Dispatcher.Invoke(() =>
                                {
                                    var (ok, msg) = _brainManager.BindRepo(tag, path);
                                    if (ok)
                                    {
                                        RefreshGitHubWatchedRepos();
                                        ShowTempMessage($"Bound {msg} to this folder!", "CUTE", 4);
                                        PlaySounds("Idle.wav");
                                        WriteCliResponse(requestId, $"Bound {msg} → {path}");
                                    }
                                    else
                                    {
                                        ShowTempMessage($"Bind failed: {msg}", "ERROR", 6);
                                        WriteCliResponse(requestId, $"Bind failed: {msg}", true);
                                    }
                                });
                            }
                            else
                            {
                                WriteCliResponse(requestId, "Bind failed: invalid command.", true);
                            }
                        }
                        else if (!string.IsNullOrEmpty(prompt))
                        {
                            Dispatcher.Invoke(() => ProcessAiRequest(prompt, requestId, workingDir, source: "CLI"));
                        }

                        File.WriteAllText(commandFile, "");
                    }
                }
                catch { }
                finally
                {
                    _cliCommandWatcher.EnableRaisingEvents = true;
                }
            };

            _cliCommandWatcher.EnableRaisingEvents = true;
        }
    }

    public class SlimeData
    {
        public string status { get; set; } = "";
        public string text { get; set; } = "";
    }

    public class PaperDollProfile
    {
        public required BitmapImage Base { get; init; }
        public BitmapImage? BackHair { get; init; }
        public BitmapImage? BaseLegs { get; init; }
        public BitmapImage? BaseChest { get; init; }
        public BitmapImage? Head { get; init; }
        public BitmapImage? ArmLeft { get; init; }
        public BitmapImage? ArmLeftPhone { get; init; }
        public BitmapImage? ArmRight { get; init; }
        public BitmapImage? ArmRightThrowBackground { get; init; }
        public BitmapImage? ArmRightThrow { get; init; }
        public BitmapImage? HandRightThrow { get; init; }
        public BitmapImage? SlimeRightThrow { get; init; }
        public BitmapImage? EyeWhite { get; init; }
        public BitmapImage? Eyes { get; init; }
        public BitmapImage? EyesBlink { get; init; }
        public BitmapImage? Nose { get; init; }
        public BitmapImage? MouthClosed { get; init; }
        public BitmapImage? MouthOpen { get; init; }
        public BitmapImage? MouthSmile { get; init; }
        public BitmapImage? Eyebrows { get; init; }
        public BitmapImage? HairLeft { get; init; }
        public BitmapImage? HairMid { get; init; }
        public BitmapImage? HairRight { get; init; }
        public BitmapImage? Overlay { get; init; }
        public List<BitmapImage> OverlayFrames { get; init; } = [];
        public List<List<BitmapImage>> MotionGroups { get; init; } = [];
        public List<LoadedCustomAnimation> CustomAnimations { get; init; } = [];
    }

    public sealed class LoadedCustomAnimation
    {
        public required PaperDollAnimationSpec Spec { get; init; }
        public List<BitmapImage> StaticLayers { get; init; } = [];
        public List<BitmapImage> Frames { get; init; } = [];
    }

    public class AnimationProfile
    {
        public List<string> Frames { get; set; } = [];
        public int FrameDelayMs { get; set; } = 150;
        public int LoopDelayMs { get; set; } = 0;
        public PaperDollProfile? PaperDoll { get; set; }
    }
}