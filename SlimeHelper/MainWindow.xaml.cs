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
            try { _hideBubbleCts?.Cancel(); _hideBubbleCts?.Dispose(); } catch { }
            _hideBubbleCts = null;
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

        private CancellationTokenSource? _hideBubbleCts;

        // Hide the "Zzz..." bubble after a delay while keeping the sleep animation active
        private void HideBubbleAfterDelay(int seconds)
        {
            _ = HideBubbleAfterDelayAsync(seconds);
        }

        private async Task HideBubbleAfterDelayAsync(int seconds)
        {
            _hideBubbleCts?.Cancel();
            _hideBubbleCts?.Dispose();
            var cts = new CancellationTokenSource();
            _hideBubbleCts = cts;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds), cts.Token);
                if (!_servicesDisposed && !cts.IsCancellationRequested && _isAfkSleeping)
                {
                    SpeechBubble.Visibility = Visibility.Collapsed;
                }
            }
            catch (TaskCanceledException) { }
            catch { }
            finally
            {
                if (ReferenceEquals(_hideBubbleCts, cts))
                {
                    _hideBubbleCts = null;
                }
                cts.Dispose();
            }
        }

        // --- SLIME ANIMATIONS LOGIC ---

        private readonly Dictionary<string, BitmapImage> _frameBitmapCache = new(StringComparer.OrdinalIgnoreCase);

        private void LoadAnimations()
        {
            _animationCts?.Cancel();
            _animationCts?.Dispose();
            _animationCts = null;
            _currentPlayingState = "";
            _animationProfiles.Clear();
            _frameBitmapCache.Clear();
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
            if (!_frameBitmapCache.TryGetValue(imagePath, out var bitmap))
            {
                bitmap = LoadFrozenBitmap(imagePath);
                if (bitmap == null) return;
                _frameBitmapCache[imagePath] = bitmap;
            }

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
