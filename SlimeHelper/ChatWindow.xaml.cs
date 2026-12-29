using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SlimeHelper
{
    public partial class ChatWindow : Window, INotifyPropertyChanged
    {
        private readonly MainWindow _mainWindow;
        private readonly SlimeBrainManager _brainManager;
        private readonly CalendarWatcher? _calendarWatcher;
        private readonly GitHubWatcher? _gitHubWatcher;
        private readonly GitHubService _gitHubService;

        public ObservableCollection<ChatUiMessage> Messages { get; } = new();

        public string CurrentThread { get; private set; } = "General";
        private ChatUiMessage? _streamingMessage;
        private readonly List<ToolActivityEntry> _pendingToolActivities = new();
        private AiImageAttachment? _pendingAttachment;
        private ImageSource? _pendingPreviewImage;

        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            set
            {
                if (_isBusy != value)
                {
                    _isBusy = value;
                    OnPropertyChanged(nameof(IsBusy));
                    OnPropertyChanged(nameof(IsNotBusy));
                    UpdateBusyUI();
                }
            }
        }

        public bool IsNotBusy => !IsBusy;

        public ChatWindow(MainWindow mainWindow, SlimeBrainManager brainManager, CalendarWatcher? calendarWatcher = null, GitHubWatcher? gitHubWatcher = null)
        {
            InitializeComponent();
            DataContext = this;

            _mainWindow = mainWindow;
            _brainManager = brainManager;
            _calendarWatcher = calendarWatcher;
            _gitHubWatcher = gitHubWatcher;
            _gitHubService = gitHubWatcher?.Service ?? new GitHubService();
            ApplyTheme(_mainWindow.GetActiveThemePalette(), _mainWindow.LoadProgression());

            // Subscribe to MainWindow AI pipeline events (unsubscribed cleanly in OnClosed)
            _mainWindow.AiStatusChanged += OnAiStatusChanged;
            _mainWindow.AiStreamChunkReceived += OnAiStreamChunkReceived;
            _mainWindow.AiResponseReceived += OnAiResponseReceived;
            _mainWindow.AiToolActivityReported += OnAiToolActivityReported;
            _mainWindow.AiErrorOccurred += OnAiErrorOccurred;
            _mainWindow.AiUserMessageReceived += OnAiUserMessageReceived;
            _mainWindow.FocusTimerCompleted += OnFocusTimerCompleted;
            _mainWindow.ReminderTriggered += OnReminderTriggered;
            _mainWindow.MoodChanged += OnMoodChanged;

            UpdateMoodUI(_mainWindow.GetCurrentMoodMemory());
            RefreshThreads();
            LoadHistoryForThread(CurrentThread);

            Loaded += (s, e) =>
            {
                SyncRuntimeState();
                InputTextBox.Focus();
                ScrollToBottom();
            };
        }

        public void SyncRuntimeState()
        {
            Dispatcher.InvokeAsync(() =>
            {
                bool active = _mainWindow.IsAiBusy || _mainWindow.IsTranscribingVoice;
                IsBusy = active;
                if (active)
                {
                    StatusTextBlock.Text = _mainWindow.IsTranscribingVoice
                        ? "🎙️ Transcribing voice..."
                        : _mainWindow.CurrentAiStatusText;
                    StatusBanner.Visibility = Visibility.Visible;
                }
                else
                {
                    StatusBanner.Visibility = Visibility.Collapsed;
                }

                if (_mainWindow.VoiceService.IsRecording)
                {
                    SetPushToTalkRecordingUi();
                }
                else
                {
                    ResetPushToTalkButtonUi();
                }
            });
        }

        private void OnFocusTimerCompleted(string msg) =>
            Dispatcher.InvokeAsync(() => { if (IsLoaded) AddSystemMessage($"⏱️ {msg}"); });

        private void OnReminderTriggered(string msg) =>
            Dispatcher.InvokeAsync(() => { if (IsLoaded) AddSystemMessage($"⏰ Reminder: {msg}"); });

        private void OnMoodChanged(SlimeMemory mem) =>
            Dispatcher.InvokeAsync(() => { if (IsLoaded) UpdateMoodUI(mem); });

        protected override void OnClosed(EventArgs e)
        {
            _mainWindow.AiStatusChanged -= OnAiStatusChanged;
            _mainWindow.AiStreamChunkReceived -= OnAiStreamChunkReceived;
            _mainWindow.AiResponseReceived -= OnAiResponseReceived;
            _mainWindow.AiToolActivityReported -= OnAiToolActivityReported;
            _mainWindow.AiErrorOccurred -= OnAiErrorOccurred;
            _mainWindow.AiUserMessageReceived -= OnAiUserMessageReceived;
            _mainWindow.FocusTimerCompleted -= OnFocusTimerCompleted;
            _mainWindow.ReminderTriggered -= OnReminderTriggered;
            _mainWindow.MoodChanged -= OnMoodChanged;
            base.OnClosed(e);
        }

        public void SelectThread(string threadName)
        {
            if (string.IsNullOrWhiteSpace(threadName)) return;

            CurrentThread = threadName;
            RefreshThreads();
            ThreadComboBox.SelectedItem = threadName;
            LoadHistoryForThread(threadName);
        }

        public void RefreshThreads()
        {
            var threads = _brainManager.GetAllThreads();
            ThreadComboBox.ItemsSource = threads;

            if (threads.Contains(CurrentThread))
            {
                ThreadComboBox.SelectedItem = CurrentThread;
            }
            else if (threads.Count > 0)
            {
                ThreadComboBox.SelectedIndex = 0;
                CurrentThread = threads[0];
            }

            UpdateThreadHint();
        }

        private void UpdateMoodUI(SlimeMemory memory)
        {
            if (MoodStatusText == null || memory == null) return;
            MoodStatusText.Text = $"{memory.GetMoodLabel()} {memory.Mood}% • Energy {memory.Energy}%";
        }

        private void UpdateThreadHint()
        {
            var repoMap = _brainManager.GetBoundRepos();
            if (repoMap.TryGetValue(CurrentThread, out var path))
            {
                RepoPathHint.Text = $"📁 {path}";
                RepoPathHint.ToolTip = path;
            }
            else
            {
                RepoPathHint.Text = "";
                RepoPathHint.ToolTip = null;
            }
        }

        public void LoadHistoryForThread(string threadId)
        {
            Messages.Clear();

            var history = _brainManager.GetHistoryMessages(threadId);
            if (history.Count == 0)
            {
                AddSystemMessage($"Start a new conversation in [{threadId}]. Ask anything or type /help!");
            }
            else
            {
                foreach (var msg in history)
                {
                    if (msg.Role == "User")
                    {
                        Messages.Add(new ChatUiMessage
                        {
                            Sender = "You",
                            Text = msg.Content,
                            IsUser = true
                        });
                    }
                    else if (msg.Role == "Slime")
                    {
                        string cleanText = SlimeToolManager.RemoveStatusLines(msg.Content);
                        if (!string.IsNullOrWhiteSpace(cleanText))
                        {
                            Messages.Add(new ChatUiMessage
                            {
                                Sender = "Slime",
                                Text = cleanText,
                                IsUser = false
                            });
                        }
                    }
                }
            }

            ScrollToBottom();
        }

        private async void SendMessage()
        {
            try
            {
                string input = InputTextBox.Text.Trim();
                if ((string.IsNullOrWhiteSpace(input) && _pendingAttachment == null) || IsBusy) return;

                InputTextBox.Text = "";
                PlaceholderText.Visibility = Visibility.Visible;

                // Handle Slash Commands when no image is attached
                if (input.StartsWith("/") && _pendingAttachment == null)
                {
                    await HandleCommandAsync(input);
                    return;
                }

                if (_mainWindow.IsAiBusy || _mainWindow.IsTranscribingVoice)
                {
                    InputTextBox.Text = input;
                    InputTextBox.CaretIndex = input.Length;
                    PlaceholderText.Visibility = string.IsNullOrEmpty(input) ? Visibility.Visible : Visibility.Collapsed;
                    SyncRuntimeState();
                    AddSystemMessage("⏳ Slime is already busy with another request. Wait a moment or click Cancel.");
                    return;
                }

                var attached = _pendingAttachment;
                var attachedImgSource = _pendingPreviewImage;
                ClearPendingAttachment();

                string effectivePrompt = string.IsNullOrWhiteSpace(input)
                    ? "Analyze this screenshot/image and explain what you see or any issues shown."
                    : input;

                // Normal AI Message
                Messages.Add(new ChatUiMessage
                {
                    Sender = "You",
                    Text = effectivePrompt,
                    IsUser = true,
                    Timestamp = DateTime.Now.ToString("HH:mm"),
                    AttachedImage = attachedImgSource
                });

                ScrollToBottom();

                IsBusy = true;
                StatusTextBlock.Text = "Hmm... let me think...";
                StatusBanner.Visibility = Visibility.Visible;

                // Determine workingDir from bound repo if available
                string? workingDir = null;
                var repoMap = _brainManager.GetBoundRepos();
                if (repoMap.TryGetValue(CurrentThread, out var boundPath))
                {
                    workingDir = boundPath;
                }

                List<AiImageAttachment>? images = attached != null ? [attached] : null;

                // Pass source "ChatWindow" to avoid duplicate user echo
                _mainWindow.ProcessAiRequest(effectivePrompt, workingDir: workingDir, requestedThread: CurrentThread, source: "ChatWindow", images: images);
            }
            catch (Exception ex)
            {
                IsBusy = false;
                StatusBanner.Visibility = Visibility.Collapsed;
                AddSystemMessage($"⚠️ Could not send message: {ex.Message}");
            }
        }

        private async Task HandleCommandAsync(string commandText)
        {
            string cmd = commandText.Trim();
            string lower = cmd.ToLowerInvariant();

            if (lower == "/help")
            {
                AddSystemMessage(
                    "💡 Slime Assistant Commands:\n\n" +
                    "• /help — Show this help text\n" +
                    "• /settings (or /setup) — Open the unified Setup Wizard & Settings window\n" +
                    "• /brief — Show daily briefing (Calendar, To-Dos, Waiting-On, Dirty Repos, CI & Mood)\n" +
                    "• /plan — Let Slime timebox & plan your day around your meetings and open To-Dos\n" +
                    "• /week — 7-day executive overview of meetings, priorities, reminders & Waiting-On\n" +
                    "• /prep <topic> — Build a pre-meeting cheat sheet (notes, memories, To-Dos & Waiting-On)\n" +
                    "• /meeting <notes> — Turn raw meeting notes into an Obsidian note, To-Dos & follow-ups\n" +
                    "• /waiting [Who | What] — List or add 'Waiting On' items (or `/waiting done <id>`)\n" +
                    "• /slack — List unanswered Slack @mentions & Direct Messages (or `/slack done <nr|all>`, `/slack status`, `/slack token`)\n" +
                    "• /eod (or /standup) — End-of-Day summary & copy-paste daily standup report (use `/eod save` for Daily Note)\n" +
                    "• /snap — 1-click capture of your last active external window (or click 🖥️)\n" +
                    "• /undo — Restore the most recently modified file from Slime's backup\n" +
                    "• /commit [optional message] — Inspect changes & create a local Git commit (with confirmation)\n" +
                    "• /remind <when> | <message> — Set a persistent reminder (e.g. /remind 20m | Check PR 874)\n" +
                    "• /reminders — List active upcoming reminders\n" +
                    "• /cron [list|add <schedule> | <prompt>|del <id>] — Manage recurring scheduled tasks & briefings\n" +
                    "• /skills [list|open] — List on-demand Markdown skills or open the skills folder\n" +
                    "• /mcp [list|add <name> <cmd> [args]|remove <name>] — Manage external MCP servers\n" +
                    "• /discord [status|on|off|token <token>|user <id>] — Configure the Discord mobile bridge\n" +
                    "• /tts [on|off|status] — Toggle Voice Text-to-Speech replies\n" +
                    "• /bg [prompt|list|show <id>|cancel <id>] — Run & manage background agent jobs\n" +
                    "• /fast <prompt> | /smart <prompt> — Force Fast/Local or Smart model for a prompt\n" +
                    "• /usage — Show today's and monthly AI token & cost statistics\n" +
                    "• /rag [status|reindex|search <query>] — Inspect, reindex, or search Hybrid RAG (BM25 + Vectors)\n" +
                    "• /timeline [status|today|yesterday|week|search <query>|on|off|ocr on|ocr off|clear] — Local SQLite activity timeline & opt-in OCR\n" +
                    "• /gmail [status|on|off|search <query>] — Search & draft emails via Gmail API (uses credentials.json)\n" +
                    "• /wsl [status|find <query>] — Inspect detected WSL Linux distros & search files inside WSL\n" +
                    "• /rules [list|add|toggle|del|test] — Manage event-driven 'If This Then Slime' automation rules\n" +
                    "• /approval [on|off|status] — Toggle Human-in-the-Loop approval prompts\n" +
                    "• /compact — Roll older thread messages into a compact summary\n" +
                    "• /clear — Clear current chat screen\n" +
                    "• /todo — List all open '- [ ]' To-Do items from slime_notes.md and Obsidian\n" +
                    "• /todo <task> — Add a new '- [ ]' task to slime_notes.md\n" +
                    "• /todo done <number> — Mark task #<number> as '- [x]' completed\n" +
                    "• /focus <minutes> [task] — Start a Pomodoro focus timer (or /focus stop)\n" +
                    "• /mood [rest] — Show Slime's current Mood & Energy (or give her a coffee/rest boost)\n" +
                    "• /lang [Auto|Swedish|English] — View or change Slime's reply language mode\n" +
                    "• /skin <color> — Change skin (Blue/Default, Green, Pink, Girl)\n" +
                    "• /cal <event> — Add event to Google Calendar (e.g. /cal Meeting tomorrow at 14)\n" +
                    "• /notes — Open Obsidian or workspace notes\n" +
                    "• /bind <#tag> [path] — Bind a repository folder to a hashtag\n" +
                    "• /gh status — Show GitHub connection, current user, rate limits, and detected repo\n" +
                    "• /gh runs [branch] — View recent GitHub Actions workflow runs\n" +
                    "• /gh log <run_id> — View failure logs for a workflow run\n" +
                    "• /gh fix — Diagnose the latest failed CI workflow run and propose a fix\n" +
                    "• /pr <title> [branch] — Create a GitHub Pull Request to main\n\n" +
                    $"✨ Tip: Press Ctrl+V to paste a screenshot, click 🎙️ or press {_mainWindow.ActivePttHotkeyLabel} globally for Push-to-Talk!");
                return;
            }

            if (lower == "/settings" || lower == "/setup")
            {
                _mainWindow.OpenSettingsWindow();
                return;
            }

            if (lower == "/brief")
            {
                AddSystemMessage("☀️ Compiling your daily briefing...");
                string briefing = await _mainWindow.BuildDailyBriefingAsync(CurrentThread);
                AddSystemMessage(briefing);
                return;
            }

            if (lower == "/eod" || lower == "/standup" || lower == "/eod save" || lower == "/standup save")
            {
                bool saveToDaily = lower.EndsWith(" save", StringComparison.OrdinalIgnoreCase);
                if (saveToDaily)
                {
                    AddSystemMessage("🏁 Compiling and saving your End-of-Day wrap-up to today's Daily Note...");
                    var (ok, _, msg, eodReport) = await _mainWindow.SaveEndOfDayToDailyNoteAsync(CurrentThread);
                    AddSystemMessage(eodReport + "\n\n" + (ok ? $"💾 {msg}" : $"⚠️ {msg}"));
                }
                else
                {
                    AddSystemMessage("🏁 Compiling your End-of-Day wrap-up & standup...");
                    string eod = await _mainWindow.BuildEndOfDayAndStandupReportAsync(CurrentThread);
                    AddSystemMessage(eod + "\n\n💡 Tip: Run `/eod save` to append this wrap-up directly to today's Obsidian Daily Note!");
                }
                return;
            }

            if (lower == "/week")
            {
                AddSystemMessage("📆 Compiling your 7-day executive week overview...");
                string week = await _mainWindow.BuildWeekOverviewAsync(CurrentThread);
                AddSystemMessage(week);
                return;
            }

            if (lower == "/plan" || lower.StartsWith("/plan "))
            {
                string extra = cmd.Length > 5 ? cmd[5..].Trim() : "";
                string briefing = await _mainWindow.BuildDailyBriefingAsync(CurrentThread);
                string planPrompt =
                    "Act as my executive assistant and project manager. Here is my current schedule, open To-Dos, and Waiting-On items for today:\n\n" +
                    briefing + "\n\n" +
                    (string.IsNullOrWhiteSpace(extra)
                        ? "Please propose a clear, realistic timeboxed schedule for the rest of today around my meetings, prioritizing the most important tasks and suggesting when to take focus blocks or follow up on Waiting-On items."
                        : $"Additional instructions from me: {extra}\nPlease propose a clear, realistic timeboxed schedule for today.");
                InputTextBox.Text = planPrompt;
                SendMessage();
                return;
            }

            if (lower.StartsWith("/prep"))
            {
                string topic = cmd.Length > 5 ? cmd[5..].Trim() : "";
                if (string.IsNullOrWhiteSpace(topic))
                {
                    AddSystemMessage("Usage: `/prep <meeting title or person>` (e.g. `/prep BAM`)");
                    return;
                }
                var settings = _mainWindow.LoadFullSettings();
                string prep = _brainManager.BuildMeetingPrepSummary(topic, settings.ObsidianVaultPath, CurrentThread);
                AddSystemMessage(prep);
                return;
            }

            if (lower.StartsWith("/meeting"))
            {
                string rawNotes = cmd.Length > 8 ? cmd[8..].Trim() : "";
                if (string.IsNullOrWhiteSpace(rawNotes))
                {
                    AddSystemMessage("Usage: `/meeting <raw meeting notes>`\nExample: `/meeting BAM: release moved to Friday, I need to check API key before Wednesday, waiting on Anna for design spec`");
                    return;
                }

                string meetingPrompt =
                    $"Act as my executive meeting secretary. Here are my raw notes from a meeting:\n\"{rawNotes}\"\n\n" +
                    "Please do all of the following using your tools:\n" +
                    $"1. Save a well-structured Markdown meeting note in `Meetings/{DateTime.Now:yyyy-MM-dd}_meeting.md` (use a descriptive filename based on the meeting topic) via `save_note` / `[SAVE_NOTE]` with sections for Summary, Key Decisions, and Action Items.\n" +
                    "2. If there are any items I am waiting on from someone else, track them with `add_waiting_on` / `[ADD_WAITING]`.\n" +
                    "3. If a follow-up meeting time or reminder was mentioned, schedule or set it.\n" +
                    "4. Reply with a clean summary of what you saved and organized.";

                InputTextBox.Text = meetingPrompt;
                SendMessage();
                return;
            }

            if (lower == "/waiting" || lower.StartsWith("/waiting "))
            {
                string arg = cmd.Length > 8 ? cmd[8..].Trim() : "";
                if (string.IsNullOrWhiteSpace(arg) || arg.Equals("list", StringComparison.OrdinalIgnoreCase))
                {
                    var items = _brainManager.GetActiveWaitingOn();
                    if (items.Count == 0)
                    {
                        AddSystemMessage("⏳ No active 'Waiting On' items! Add one with `/waiting <Who/Project> | <What you are waiting for>`.");
                    }
                    else
                    {
                        var sb = new System.Text.StringBuilder();
                        sb.AppendLine($"⏳ Active 'Waiting On' Items ({items.Count}):\n");
                        foreach (var w in items)
                        {
                            int days = Math.Max(0, (int)(DateTimeOffset.Now - w.CreatedAt).TotalDays);
                            string age = days == 0 ? "today" : $"{days}d ago";
                            sb.AppendLine($"• [#{w.Id}] {w.WhoOrProject}: {w.Description} (added {w.CreatedAt:yyyy-MM-dd}, {age})");
                        }
                        sb.AppendLine("\nTip: Mark an item resolved with `/waiting done <id or keyword>`.");
                        AddSystemMessage(sb.ToString().TrimEnd());
                    }
                    return;
                }

                if (arg.StartsWith("done ", StringComparison.OrdinalIgnoreCase) ||
                    arg.StartsWith("resolve ", StringComparison.OrdinalIgnoreCase))
                {
                    string target = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault() ?? "";
                    var (ok, resMsg) = _brainManager.ResolveWaitingOn(target);
                    AddSystemMessage(ok ? $"✅ {resMsg}" : $"❌ {resMsg}");
                    return;
                }

                string who;
                string desc;
                if (arg.Contains('|'))
                {
                    var split = arg.Split('|', 2, StringSplitOptions.TrimEntries);
                    who = split[0];
                    desc = split.Length > 1 ? split[1] : "";
                }
                else if (arg.Contains(':'))
                {
                    var split = arg.Split(':', 2, StringSplitOptions.TrimEntries);
                    who = split[0];
                    desc = split.Length > 1 ? split[1] : "";
                }
                else
                {
                    var split = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                    who = split[0];
                    desc = split.Length > 1 ? split[1].Trim() : "";
                }

                var (added, addMsg, _) = _brainManager.AddWaitingOn(who, desc, CurrentThread);
                AddSystemMessage(added ? $"⏳ {addMsg}" : $"❌ {addMsg}\nUsage: `/waiting <Who/Project> | <Description>`");
                return;
            }

            if (lower == "/slack" || lower.StartsWith("/slack "))
            {
                string arg = cmd.Length > 6 ? cmd[6..].Trim() : "";

                if (arg.Equals("token", StringComparison.OrdinalIgnoreCase) ||
                    arg.StartsWith("token ", StringComparison.OrdinalIgnoreCase))
                {
                    string inlineToken = arg.Length > 5 ? arg[5..].Trim() : "";
                    if (!string.IsNullOrWhiteSpace(inlineToken))
                    {
                        var settings = _mainWindow.LoadFullSettings();
                        settings.SlackToken = inlineToken;
                        _mainWindow.SaveFullSettings(settings);
                        _mainWindow.SlackWatcher.Start(settings.SlackToken);
                        AddSystemMessage("💬 Slack token saved! Checking connection...");
                        var auth = await _mainWindow.SlackWatcher.Service.TestConnectionAsync(settings.SlackToken);
                        AddSystemMessage(auth.Ok
                            ? $"✅ Connected to Slack workspace **{auth.TeamName}** as **@{auth.UserName}** ({(auth.IsBotToken ? "Bot Token" : "User Token")})!"
                            : $"⚠️ Slack connection failed: {auth.Error}");
                    }
                    else
                    {
                        _mainWindow.PromptAndSaveSlackToken();
                    }
                    return;
                }

                if (arg.Equals("status", StringComparison.OrdinalIgnoreCase))
                {
                    var settings = _mainWindow.LoadFullSettings();
                    var auth = await _mainWindow.SlackWatcher.Service.TestConnectionAsync(settings.SlackToken);
                    if (!auth.Ok)
                    {
                        AddSystemMessage($"⚠️ Slack is not connected: {auth.Error}\nRun `/slack token` to configure your Slack User Token (`xoxp-...`) or Bot Token (`xoxb-...`).");
                        return;
                    }

                    string kind = auth.IsBotToken ? "Bot Token (xoxb)" : "User Token (xoxp)";
                    var items = await _mainWindow.SlackWatcher.RefreshUnansweredAsync();
                    int mentions = items.Count(i => i.Kind == "mention");
                    int dms = items.Count(i => i.Kind == "dm");
                    AddSystemMessage($"💬 **Slack Status:** Connected to **{auth.TeamName}** as **@{auth.UserName}** (`{auth.UserId}`, {kind}).\n" +
                                     $"• Obesvarade @mentions: **{mentions}**\n" +
                                     $"• Obesvarade DMs: **{dms}**");
                    return;
                }

                if (arg.StartsWith("done ", StringComparison.OrdinalIgnoreCase) ||
                    arg.StartsWith("dismiss ", StringComparison.OrdinalIgnoreCase) ||
                    arg.StartsWith("clear ", StringComparison.OrdinalIgnoreCase) ||
                    arg.Equals("clear", StringComparison.OrdinalIgnoreCase))
                {
                    string target = arg.Equals("clear", StringComparison.OrdinalIgnoreCase)
                        ? "all"
                        : (arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault() ?? "");
                    var (ok, dismissMsg) = _mainWindow.SlackWatcher.DismissByIndexOrKeyword(target);
                    AddSystemMessage(ok ? $"✅ {dismissMsg}" : $"❌ {dismissMsg}");
                    return;
                }

                AddSystemMessage("💬 Checking Slack for unanswered @mentions and DMs...");
                string summary = await _mainWindow.GetFormattedSlackUnansweredAsync();
                AddSystemMessage(summary);
                return;
            }

            if (lower == "/snap")
            {
                SnapActiveWindowToAttachment();
                return;
            }

            if (lower == "/undo")
            {
                var (ok, restoredPath, msg) = _brainManager.UndoLastFileChange(CurrentThread, GetActiveRepoPath());
                AddSystemMessage(ok ? $"↩️ {msg}" : $"⚠️ {msg}");
                return;
            }

            if (lower == "/reminders" || lower == "/remind list")
            {
                var active = _brainManager.GetActiveReminders();
                if (active.Count == 0)
                {
                    AddSystemMessage("⏰ No active reminders scheduled. Set one with `/remind 20m | Check PR 874` or ask Slime!");
                }
                else
                {
                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine($"⏰ Active Reminders ({active.Count}):\n");
                    foreach (var r in active)
                    {
                        sb.AppendLine($"• [{r.DueAt:yyyy-MM-dd HH:mm}] {r.Message} ({r.ThreadId})");
                    }
                    AddSystemMessage(sb.ToString().TrimEnd());
                }
                return;
            }

            if (lower.StartsWith("/remind"))
            {
                string remainder = cmd.Length > 7 ? cmd[7..].Trim() : "";
                if (string.IsNullOrWhiteSpace(remainder))
                {
                    AddSystemMessage("Usage: `/remind <when> | <message>` or `/remind <20m> <message>`\nExamples:\n• `/remind 20m | Check if PR 874 passed`\n• `/remind 14:30 Message BAM`\n• `/reminders` (list active reminders)");
                    return;
                }

                var (whenPart, msgPart) = SlimeBrainManager.SplitReminderCommand(remainder);
                var (ok, resMsg, _) = _brainManager.AddReminder(whenPart, msgPart, CurrentThread);
                if (ok) _mainWindow.GrantProgressionXp("note_or_todo", celebrateBurst: true);
                AddSystemMessage(ok ? $"⏰ {resMsg}" : $"❌ {resMsg}");
                return;
            }

            if (lower == "/cron" || lower.StartsWith("/cron "))
            {
                string arg = cmd.Length > 5 ? cmd[5..].Trim() : "list";
                string argLower = arg.ToLowerInvariant();

                if (argLower == "list" || string.IsNullOrWhiteSpace(arg))
                {
                    var tasks = _brainManager.GetScheduledTasks();
                    if (tasks.Count == 0)
                    {
                        AddSystemMessage("⏰ No recurring scheduled tasks yet. Try `/cron add weekdays 08:30 | Give me a morning briefing`.");
                    }
                    else
                    {
                        var sb = new System.Text.StringBuilder($"⏰ Scheduled Tasks ({tasks.Count}):\n\n");
                        foreach (var t in tasks)
                        {
                            sb.AppendLine($"• `{t.Id}` **{t.Name}** ({t.Schedule}, next: {t.NextRunAt:yyyy-MM-dd HH:mm}, thread: {t.ThreadId})\n  → {t.Prompt}");
                        }
                        AddSystemMessage(sb.ToString().TrimEnd());
                    }
                    return;
                }

                if (argLower.StartsWith("del ") || argLower.StartsWith("delete ") || argLower.StartsWith("remove "))
                {
                    string target = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries)[1].Trim();
                    var (ok, msg) = _brainManager.DeleteScheduledTask(target);
                    AddSystemMessage(ok ? $"✅ {msg}" : $"⚠️ {msg}");
                    return;
                }

                if (argLower.StartsWith("add "))
                {
                    string rest = arg[4..].Trim();
                    var parts = rest.Split('|', 3, StringSplitOptions.TrimEntries);
                    string sched = parts.Length >= 1 ? parts[0] : "";
                    string name = parts.Length == 3 ? parts[1] : "";
                    string taskPrompt = parts.Length == 3 ? parts[2] : (parts.Length == 2 ? parts[1] : "");
                    var (ok, msg, _) = _brainManager.AddScheduledTask(sched, taskPrompt, name, CurrentThread);
                    AddSystemMessage(ok ? $"✅ {msg}" : $"⚠️ {msg}");
                    return;
                }

                AddSystemMessage("Usage: `/cron list`, `/cron add <schedule> | <prompt>`, or `/cron del <id>`.");
                return;
            }

            if (lower == "/rules" || lower.StartsWith("/rules "))
            {
                string arg = cmd.Length > 6 ? cmd[6..].Trim() : "list";
                string argLower = arg.ToLowerInvariant();

                if (argLower == "list" || string.IsNullOrWhiteSpace(arg))
                {
                    var rules = _mainWindow.RuleEngine.ListRules();
                    if (rules.Count == 0)
                    {
                        AddSystemMessage(
                            $"⚡ No event-driven rules configured yet.\n" +
                            $"Known triggers: `{string.Join("`, `", AutomationRuleEngine.KnownTriggers)}`\n\n" +
                            "Add one with:\n`/rules add ci_failed | SlimeHelper | CI Triage | Analyze {{log}} and summarize the root cause`");
                    }
                    else
                    {
                        var sb = new System.Text.StringBuilder($"⚡ **Automation Rules ({rules.Count}):**\n\n");
                        foreach (var r in rules)
                        {
                            string state = r.Enabled ? "🟢 ON" : "⚪ OFF";
                            string filter = string.IsNullOrWhiteSpace(r.Filter) ? "*" : $"`{r.Filter}`";
                            sb.AppendLine($"• {state} `{r.Id}` **{r.Name}** — on `{r.Trigger}` (filter: {filter}, cooldown: {r.CooldownMinutes}m, runs: {r.TriggerCount})\n  → {r.PromptOrSkill}");
                        }
                        sb.AppendLine("\nCommands: `/rules add <trigger> | <filter> | <name> | <prompt>`, `/rules toggle <id>`, `/rules del <id>`, `/rules test <trigger> [summary]`");
                        AddSystemMessage(sb.ToString().TrimEnd());
                    }
                    return;
                }

                if (argLower.StartsWith("add "))
                {
                    var parts = arg[4..].Split('|', 4);
                    if (parts.Length < 4)
                    {
                        AddSystemMessage("Usage: `/rules add <trigger> | <filter or blank> | <name> | <prompt or skill:name>`");
                        return;
                    }
                    var (ok, msg, _) = _mainWindow.RuleEngine.AddRule(
                        trigger: parts[0].Trim(),
                        filter: parts[1].Trim(),
                        name: parts[2].Trim(),
                        promptOrSkill: parts[3].Trim(),
                        threadId: CurrentThread);
                    AddSystemMessage(ok ? $"✅ {msg}" : $"⚠️ {msg}");
                    return;
                }

                if (argLower.StartsWith("toggle "))
                {
                    string target = arg[7..].Trim();
                    var (found, enabled, rule) = _mainWindow.RuleEngine.ToggleRule(target);
                    AddSystemMessage(found
                        ? $"⚡ Rule **{rule!.Name}** (`{rule.Id}`) is now **{(enabled ? "ENABLED" : "DISABLED")}**."
                        : $"⚠️ No rule matching `{target}` found.");
                    return;
                }

                if (argLower.StartsWith("del ") || argLower.StartsWith("remove "))
                {
                    var delParts = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                    string target = delParts.Length > 1 ? delParts[1].Trim() : "";
                    bool removed = _mainWindow.RuleEngine.DeleteRule(target);
                    AddSystemMessage(removed ? $"✅ Deleted rule `{target}`." : $"⚠️ No rule matching `{target}` found.");
                    return;
                }

                if (argLower.StartsWith("test "))
                {
                    var tokens = arg[5..].Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                    string trig = tokens.Length > 0 ? tokens[0] : "";
                    string summary = tokens.Length > 1 ? tokens[1] : $"Simulated {trig} event";
                    int fired = _mainWindow.PublishAutomationEvent(new SlimeEvent(trig, "ManualTest", summary), bypassCooldown: true);
                    AddSystemMessage(fired > 0
                        ? $"⚡ Simulated `{trig}` — matched and queued **{fired}** rule(s) in background!"
                        : $"ℹ️ Simulated `{trig}` — no enabled rules matched.");
                    return;
                }

                AddSystemMessage("Usage: `/rules list`, `/rules add <trigger> | <filter> | <name> | <prompt>`, `/rules toggle <id>`, `/rules del <id>`, or `/rules test <trigger> [summary]`.");
                return;
            }

            if (lower == "/timeline" || lower.StartsWith("/timeline "))
            {
                string arg = cmd.Length > 9 ? cmd[9..].Trim() : "status";
                string argLower = arg.ToLowerInvariant();
                var s = _mainWindow.LoadFullSettings();

                if (argLower == "status" || string.IsNullOrWhiteSpace(arg))
                {
                    var stats = _mainWindow.TimelineService.GetStats();
                    AddSystemMessage(
                        $"🕒 **Local Activity Timeline (SQLite {SlimeDatabase.SqliteVersion}):**\n" +
                        $"• Tracking: **{(s.ActivityTimelineEnabled ? "ON" : "OFF")}**\n" +
                        $"• Opt-in Local OCR: **{(s.ActivityTimelineOcrEnabled ? "ON" : "OFF")}**\n" +
                        $"• Tracked today: **{stats.TodayMinutes} min** | Total sessions: **{stats.TotalSessions}** ({stats.SessionsWithOcr} with OCR)\n" +
                        $"• Database: `{stats.DatabasePath}`\n\n" +
                        "Commands: `/timeline today`, `/timeline yesterday`, `/timeline week`, `/timeline search <query>`, `/timeline on|off`, `/timeline ocr on|off`, `/timeline clear [today]`");
                    return;
                }

                if (argLower == "today" || argLower == "idag" || argLower == "yesterday" || argLower == "igår" || argLower == "week" || argLower == "vecka")
                {
                    AddSystemMessage(_mainWindow.TimelineService.BuildFormattedReport(argLower));
                    return;
                }

                if (argLower.StartsWith("search "))
                {
                    string q = arg[7..].Trim();
                    AddSystemMessage(_mainWindow.TimelineService.BuildFormattedReport("week", null, q, maxSessions: 12));
                    return;
                }

                if (argLower == "on" || argLower == "off")
                {
                    s.ActivityTimelineEnabled = argLower == "on";
                    _mainWindow.SaveFullSettings(s);
                    AddSystemMessage($"🕒 Activity timeline tracking is now **{(s.ActivityTimelineEnabled ? "ON" : "OFF")}**.");
                    return;
                }

                if (argLower == "ocr on" || argLower == "ocr off")
                {
                    s.ActivityTimelineOcrEnabled = argLower == "ocr on";
                    _mainWindow.SaveFullSettings(s);
                    AddSystemMessage($"🔍 Local `Windows.Media.Ocr` indexing is now **{(s.ActivityTimelineOcrEnabled ? "ON" : "OFF")}** (100% local, privacy-guarded).");
                    return;
                }

                if (argLower == "clear" || argLower == "clear today")
                {
                    bool todayOnly = argLower == "clear today";
                    int removed = _mainWindow.TimelineService.Clear(todayOnly);
                    AddSystemMessage($"🧹 Cleared **{removed}** activity session(s) ({(todayOnly ? "today only" : "all history")}).");
                    return;
                }

                AddSystemMessage("Usage: `/timeline [status|today|yesterday|week|search <query>|on|off|ocr on|ocr off|clear [today]]`.");
                return;
            }

            if (lower == "/gmail" || lower.StartsWith("/gmail "))
            {
                string arg = cmd.Length > 6 ? cmd[6..].Trim() : "status";
                string argLower = arg.ToLowerInvariant();
                var s = _mainWindow.LoadFullSettings();

                if (argLower == "status" || string.IsNullOrWhiteSpace(arg))
                {
                    AddSystemMessage(
                        $"📧 **Gmail Integration:**\n" +
                        $"• Enabled: **{(s.GmailEnabled ? "ON" : "OFF")}**\n" +
                        $"• `credentials.json`: **{(GmailService.HasCredentialsFile() ? "Found" : "Missing")}**\n" +
                        $"• OAuth token (`gmail_token.json`): **{(GmailService.HasSavedToken() ? "Authorized" : "Not yet signed in (opens browser on first search)")}**\n" +
                        $"• Scopes: `gmail.readonly` + `gmail.compose` (drafts only, always requires approval)\n\n" +
                        "Commands: `/gmail on`, `/gmail off`, `/gmail search <query>`");
                    return;
                }

                if (argLower == "on" || argLower == "off")
                {
                    s.GmailEnabled = argLower == "on";
                    _mainWindow.SaveFullSettings(s);
                    AddSystemMessage($"📧 Gmail integration is now **{(s.GmailEnabled ? "ON" : "OFF")}**.");
                    return;
                }

                if (argLower.StartsWith("search "))
                {
                    if (!s.GmailEnabled)
                    {
                        AddSystemMessage("⚠️ Gmail is currently disabled. Run `/gmail on` first.");
                        return;
                    }
                    string q = arg[7..].Trim();
                    AddSystemMessage($"📧 Searching Gmail for `{q}`...");
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var hits = await _mainWindow.GmailService.SearchEmailsAsync(q, 8);
                            var gsb = new System.Text.StringBuilder($"📧 **Gmail results for `{q}` ({hits.Count}):**\n\n");
                            if (hits.Count == 0) gsb.AppendLine("No matching emails found.");
                            else
                            {
                                foreach (var e in hits)
                                {
                                    gsb.AppendLine($"• **{e.Subject}** — {e.From} ({e.Date})\n  `{e.Id}` · {e.Snippet}");
                                }
                            }
                            Dispatcher.Invoke(() => AddSystemMessage(gsb.ToString().TrimEnd()));
                        }
                        catch (Exception ex)
                        {
                            Dispatcher.Invoke(() => AddSystemMessage($"❌ Gmail search failed: {ex.Message}"));
                        }
                    });
                    return;
                }

                AddSystemMessage("Usage: `/gmail [status|on|off|search <query>]`.");
                return;
            }

            if (lower == "/call" || lower.StartsWith("/call "))
            {
                string arg = cmd.Length > 5 ? cmd[5..].Trim().ToLowerInvariant() : "";
                var s = _mainWindow.LoadFullSettings();
                bool next = arg switch
                {
                    "on" or "start" or "true" => true,
                    "off" or "stop" or "false" => false,
                    _ => !_mainWindow.IsHandsFreeCallActive
                };
                s.VoiceHandsFreeCallModeEnabled = next;
                _mainWindow.SaveFullSettings(s);
                _mainWindow.SetHandsFreeCallMode(next);
                AddSystemMessage(next
                    ? "📞 **Hands-Free Voice Call Mode ON** — just speak naturally! You can interrupt Slime mid-sentence (live barge-in). Headphones recommended. Type `/call off` to stop."
                    : "📞 **Hands-Free Voice Call Mode OFF** — switched back to Push-to-Talk.");
                return;
            }

            if (lower == "/memory" || lower.StartsWith("/memory "))
            {
                string arg = cmd.Length > 7 ? cmd[7..].Trim() : "";
                string argLower = arg.ToLowerInvariant();
                if (argLower.StartsWith("delete "))
                {
                    string target = arg[7..].Trim();
                    var mem = _brainManager.LoadMemory();
                    var (ok, msg) = LivingMemoryInspector.DeleteByKeyOrText(mem, target);
                    if (ok)
                    {
                        _brainManager.SaveMemory(mem);
                        _mainWindow.RequestHybridRagReindex();
                    }
                    AddSystemMessage(ok ? $"✅ {msg}" : $"⚠️ {msg}");
                    return;
                }

                string? search = argLower.StartsWith("search ") ? arg[7..].Trim() : (string.IsNullOrWhiteSpace(arg) || argLower == "list" ? null : arg);
                AddSystemMessage(LivingMemoryInspector.BuildChatSummary(_brainManager.LoadMemory(), search));
                return;
            }

            if (lower == "/gamemode" || lower.StartsWith("/gamemode "))
            {
                string arg = cmd.Length > 9 ? cmd[9..].Trim().ToLowerInvariant() : "";
                var s = _mainWindow.LoadFullSettings();
                s.VoiceScreenAwareModeEnabled = arg switch
                {
                    "on" or "true" or "1" => true,
                    "off" or "false" or "0" => false,
                    _ => !s.VoiceScreenAwareModeEnabled
                };
                _mainWindow.SaveFullSettings(s);
                AddSystemMessage(s.VoiceScreenAwareModeEnabled
                    ? "Game & Focus Mode **ON** — Push-to-Talk now auto-attaches a screenshot of your active window (Privacy Guard protected) for instant zero-Alt-Tab voice answers."
                    : "Game & Focus Mode **OFF** — Push-to-Talk sends voice only.");
                return;
            }

            if (lower == "/stats" || lower == "/xp")
            {
                AddSystemMessage(SlimeProgressionService.BuildStatsReport(_mainWindow.LoadProgression()));
                return;
            }

            if (lower == "/hooks" || lower.StartsWith("/hooks "))
            {
                AddSystemMessage(_mainWindow.BuildAgentHooksStatusReport());
                return;
            }

            if (lower == "/wsl" || lower.StartsWith("/wsl "))
            {
                string arg = cmd.Length > 4 ? cmd[4..].Trim() : "status";
                string argLower = arg.ToLowerInvariant();
                var s = _mainWindow.LoadFullSettings();

                if (argLower == "status" || string.IsNullOrWhiteSpace(arg))
                {
                    AddSystemMessage("🐧 Checking installed WSL distros...");
                    string configuredRoot = s.WslReposRootPath ?? "";
                    _ = Task.Run(() =>
                    {
                        var distros = WslBridgeService.ListDistros(forceRefresh: true);
                        var roots = WslBridgeService.DiscoverSearchRoots(configuredRoot);
                        string msg =
                            $"🐧 **WSL Integration:**\n" +
                            $"• Installed distros: **{(distros.Count > 0 ? string.Join(", ", distros) : "None detected")}**\n" +
                            $"• Configured WSL Repos Root: `{(string.IsNullOrWhiteSpace(configuredRoot) ? "(auto)" : configuredRoot)}`\n" +
                            $"• Active search roots ({roots.Count}): {(roots.Count > 0 ? string.Join(", ", roots.Select(r => $"`{r}`")) : "(none)")}\n\n" +
                            "Commands: `/wsl status`, `/wsl find <name>`";
                        Dispatcher.Invoke(() => AddSystemMessage(msg));
                    });
                    return;
                }

                if (argLower.StartsWith("find "))
                {
                    string q = arg[5..].Trim();
                    SlimeToolManager.CurrentWslReposRootPath = s.WslReposRootPath ?? "";
                    AddSystemMessage($"🐧 Searching WSL for `{q}`...");
                    _ = Task.Run(() =>
                    {
                        string res = SlimeToolManager.ExecuteFindOnPc(q, "all", "wsl");
                        Dispatcher.Invoke(() => AddSystemMessage(res));
                    });
                    return;
                }

                AddSystemMessage("Usage: `/wsl [status|find <query>]`.");
                return;
            }

            if (lower == "/rag" || lower.StartsWith("/rag "))
            {
                string arg = cmd.Length > 4 ? cmd[4..].Trim() : "status";
                string argLower = arg.ToLowerInvariant();

                if (argLower == "status" || string.IsNullOrWhiteSpace(arg))
                {
                    var stats = _mainWindow.RagIndex.GetStats();
                    AddSystemMessage(
                        $"🔎 **Hybrid RAG Index Status**\n" +
                        $"• Index file: `{_mainWindow.RagIndex.DatabasePath}`\n" +
                        $"• Total chunks: **{stats.TotalChunks}** ({stats.MemoryChunks} memory, {stats.ObsidianChunks} Obsidian)\n" +
                        $"• Active embedding model: `{(string.IsNullOrWhiteSpace(stats.ActiveModel) ? "not indexed yet" : stats.ActiveModel)}`\n\n" +
                        "Commands: `/rag reindex`, `/rag search <query>`");
                    return;
                }

                if (argLower == "reindex")
                {
                    AddSystemMessage("🔎 Reindexing SlimeMemory and Obsidian vault into Hybrid RAG (BM25 + Vectors)...");
                    var (memUpdated, obsUpdated, stats) = await _mainWindow.ReindexHybridRagAsync();
                    AddSystemMessage($"✅ Hybrid RAG reindex complete! Updated **{memUpdated}** memory chunk(s) and **{obsUpdated}** Obsidian chunk(s). Total indexed: **{stats.TotalChunks}** (`{stats.ActiveModel}`).");
                    return;
                }

                if (argLower.StartsWith("search "))
                {
                    string q = arg[7..].Trim();
                    var hits = await _mainWindow.SearchHybridRagAsync(q, limit: 5);
                    if (hits.Count == 0)
                    {
                        AddSystemMessage($"🔎 No Hybrid RAG matches for `{q}`.");
                    }
                    else
                    {
                        var sb = new System.Text.StringBuilder($"🔎 **Hybrid RAG Results for `{q}`:**\n\n");
                        foreach (var h in hits)
                        {
                            string kind = (h.MatchedLexical, h.MatchedSemantic) switch
                            {
                                (true, true) => "hybrid",
                                (true, false) => "BM25",
                                _ => "vector"
                            };
                            sb.AppendLine($"• **[{h.SourceType} / {kind}] {h.Title}** *(RRF {h.Score:0.0000})*\n  {h.Snippet}");
                        }
                        AddSystemMessage(sb.ToString().TrimEnd());
                    }
                    return;
                }

                AddSystemMessage("Usage: `/rag status`, `/rag reindex`, or `/rag search <query>`.");
                return;
            }

            if (lower == "/usage")
            {
                var summary = _mainWindow.UsageTracker.GetSummary();
                var settings = _mainWindow.LoadFullSettings();
                string routingNote = settings.HybridRoutingEnabled && !string.IsNullOrWhiteSpace(settings.FastProvider)
                    ? $"\n\n⚡ Hybrid Routing: **ON** (Fast: `{settings.FastProvider}` / `{settings.FastModel}`, Smart: `{settings.SelectedProvider}`)"
                    : "\n\n⚡ Hybrid Routing: **OFF** (enable in `/settings` → AI Brain to route light tasks to a Fast/Local model)";
                AddSystemMessage(UsageTrackerService.FormatSummaryMarkdown(summary) + routingNote);
                return;
            }

            if (lower == "/fast" || lower.StartsWith("/fast ") || lower == "/smart" || lower.StartsWith("/smart "))
            {
                bool isFast = lower == "/fast" || lower.StartsWith("/fast ");
                int prefixLen = isFast ? 5 : 6;
                string routedPrompt = cmd.Length > prefixLen ? cmd[prefixLen..].Trim() : "";
                if (string.IsNullOrWhiteSpace(routedPrompt))
                {
                    AddSystemMessage($"Usage: `{(isFast ? "/fast" : "/smart")} <your prompt>`");
                    return;
                }

                if (_mainWindow.IsAiBusy || _mainWindow.IsTranscribingVoice)
                {
                    InputTextBox.Text = cmd;
                    InputTextBox.CaretIndex = cmd.Length;
                    PlaceholderText.Visibility = string.IsNullOrEmpty(cmd) ? Visibility.Visible : Visibility.Collapsed;
                    SyncRuntimeState();
                    AddSystemMessage("⏳ Slime is already busy with another request. Wait a moment or click Cancel.");
                    return;
                }

                Messages.Add(new ChatUiMessage
                {
                    Sender = "You",
                    Text = $"{(isFast ? "⚡" : "🧠")} {routedPrompt}",
                    IsUser = true,
                    Timestamp = DateTime.Now.ToString("HH:mm")
                });
                ScrollToBottom();
                IsBusy = true;
                StatusTextBlock.Text = isFast ? "⚡ Thinking (Fast model)..." : "🧠 Thinking (Smart model)...";
                StatusBanner.Visibility = Visibility.Visible;

                string? workDir = null;
                if (_brainManager.GetBoundRepos().TryGetValue(CurrentThread, out var boundDir))
                {
                    workDir = boundDir;
                }

                _mainWindow.ProcessAiRequest(
                    routedPrompt,
                    workingDir: workDir,
                    requestedThread: CurrentThread,
                    source: "ChatWindow",
                    tierOverride: isFast ? ModelTier.Fast : ModelTier.Smart);
                return;
            }

            if (lower == "/bg" || lower.StartsWith("/bg "))
            {
                string arg = cmd.Length > 3 ? cmd[3..].Trim() : "list";
                string argLower = arg.ToLowerInvariant();

                if (argLower == "list" || string.IsNullOrWhiteSpace(arg))
                {
                    var jobs = _mainWindow.BackgroundAgents.ListJobs();
                    if (jobs.Count == 0)
                    {
                        AddSystemMessage("🧵 No background agent jobs yet. Start one with `/bg <prompt>` (e.g. `/bg summarize my open PRs and calendar`).");
                    }
                    else
                    {
                        var sb = new System.Text.StringBuilder($"🧵 Background Agent Jobs ({jobs.Count}):\n\n");
                        foreach (var j in jobs.Take(12))
                        {
                            string icon = j.Status switch
                            {
                                BackgroundJobStatus.Queued => "⏳",
                                BackgroundJobStatus.Running => "⚙️",
                                BackgroundJobStatus.Completed => "✅",
                                BackgroundJobStatus.Failed => "❌",
                                BackgroundJobStatus.Cancelled => "🛑",
                                _ => "•"
                            };
                            string dur = j.Duration.HasValue ? $" ({j.Duration.Value.TotalSeconds:F1}s)" : "";
                            sb.AppendLine($"{icon} `{j.Id}` **{j.Title}** — {j.Status}{dur}");
                        }
                        sb.AppendLine("\nCommands: `/bg <prompt>`, `/bg show <id>`, `/bg cancel <id>`");
                        AddSystemMessage(sb.ToString().TrimEnd());
                    }
                    return;
                }

                if (argLower.StartsWith("show "))
                {
                    string id = arg[5..].Trim();
                    var job = _mainWindow.BackgroundAgents.GetJob(id);
                    if (job == null)
                    {
                        AddSystemMessage($"⚠️ No background job found with ID `{id}`.");
                        return;
                    }
                    string body = job.Status switch
                    {
                        BackgroundJobStatus.Completed => job.Result,
                        BackgroundJobStatus.Failed => $"Error: {job.Error}",
                        _ => $"Status: {job.Status}"
                    };
                    AddSystemMessage($"🧵 **{job.Title}** (`{job.Id}`, {job.Status}):\n\n{body}");
                    return;
                }

                if (argLower.StartsWith("cancel "))
                {
                    string id = arg[7..].Trim();
                    bool cancelled = _mainWindow.BackgroundAgents.Cancel(id);
                    AddSystemMessage(cancelled
                        ? $"🛑 Cancellation requested for `{id}`."
                        : $"⚠️ Job `{id}` is not active or does not exist.");
                    return;
                }

                string bgPrompt = arg;
                string? workDir = null;
                if (_brainManager.GetBoundRepos().TryGetValue(CurrentThread, out var boundDir) && Directory.Exists(boundDir))
                {
                    workDir = boundDir;
                }

                var started = _mainWindow.BackgroundAgents.Enqueue(
                    title: bgPrompt.Length > 45 ? bgPrompt[..45] + "..." : bgPrompt,
                    prompt: bgPrompt,
                    threadId: CurrentThread,
                    workingDir: workDir,
                    source: "ChatWindowBg");

                AddSystemMessage($"🧵 Started background job **`{started.Id}`**: *{started.Title}*\nYou can keep chatting — Slime will post the result here when finished. Use `/bg list` or `/bg cancel {started.Id}` to manage it.");
                return;
            }

            if (lower == "/skills" || lower.StartsWith("/skills "))
            {
                string arg = cmd.Length > 7 ? cmd[7..].Trim().ToLowerInvariant() : "list";
                if (arg == "open")
                {
                    string folder = _brainManager.SkillsFolderPath;
                    if (!string.IsNullOrWhiteSpace(folder))
                    {
                        Directory.CreateDirectory(folder);
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = folder,
                            UseShellExecute = true
                        });
                        AddSystemMessage($"📚 Opened skills folder: `{folder}`");
                    }
                    return;
                }

                var skills = _brainManager.ListSkills();
                if (skills.Count == 0)
                {
                    AddSystemMessage($"📚 No skills found in `{_brainManager.SkillsFolderPath}`. Use `/skills open` to add `.md` skills.");
                }
                else
                {
                    var sb = new System.Text.StringBuilder($"📚 On-Demand Skills ({skills.Count}):\n\n");
                    foreach (var s in skills)
                    {
                        sb.AppendLine($"• **{s.Name}** — {s.Description}");
                    }
                    sb.AppendLine("\nTip: Use `/skills open` to view or edit skill Markdown files.");
                    AddSystemMessage(sb.ToString().TrimEnd());
                }
                return;
            }

            if (lower == "/mcp" || lower.StartsWith("/mcp "))
            {
                string arg = cmd.Length > 4 ? cmd[4..].Trim() : "list";
                string argLower = arg.ToLowerInvariant();
                var settings = _mainWindow.LoadFullSettings();
                settings.McpServers ??= new();

                if (argLower == "list" || string.IsNullOrWhiteSpace(arg))
                {
                    if (settings.McpServers.Count == 0)
                    {
                        AddSystemMessage("🔌 No MCP servers configured. Add one with `/mcp add <name> <command> [args]` or `/mcp add-http <name> <url>`.");
                    }
                    else
                    {
                        var sb = new System.Text.StringBuilder($"🔌 Configured MCP Servers ({settings.McpServers.Count}):\n\n");
                        foreach (var srv in settings.McpServers)
                        {
                            if (srv.IsHttpTransport)
                            {
                                string hdrInfo = srv.Headers?.Count > 0 ? $" ({srv.Headers.Count} header(s))" : "";
                                sb.AppendLine($"• **{srv.Name}** [HTTP, {(srv.Enabled ? "enabled" : "disabled")}] — `{srv.Url}`{hdrInfo}");
                            }
                            else
                            {
                                string envInfo = srv.Env?.Count > 0 ? $" ({srv.Env.Count} env var(s))" : "";
                                sb.AppendLine($"• **{srv.Name}** [STDIO, {(srv.Enabled ? "enabled" : "disabled")}] — `{srv.Command} {srv.Arguments}`{envInfo}");
                            }
                        }
                        AddSystemMessage(sb.ToString().TrimEnd());
                    }
                    return;
                }

                if (argLower.StartsWith("add-http "))
                {
                    var tokens = arg[9..].Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length < 2)
                    {
                        AddSystemMessage("Usage: `/mcp add-http <name> <https://url> [Header=Value; ...]`");
                        return;
                    }
                    string name = tokens[0].Trim();
                    string url = tokens[1].Trim();
                    if (!McpClientService.IsValidHttpUrl(url))
                    {
                        AddSystemMessage("⚠️ Invalid MCP URL. Please provide an absolute `http://` or `https://` URL.");
                        return;
                    }
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (tokens.Length >= 3)
                    {
                        foreach (string seg in tokens[2].Split(';', StringSplitOptions.RemoveEmptyEntries))
                        {
                            int eq = seg.IndexOf('=');
                            if (eq > 0) headers[seg[..eq].Trim()] = seg[(eq + 1)..].Trim();
                        }
                    }
                    settings.McpServers.RemoveAll(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
                    settings.McpServers.Add(new McpServerConfig { Name = name, Transport = "http", Url = url, Headers = headers, Enabled = true });
                    _mainWindow.SaveFullSettings(settings);
                    AddSystemMessage($"✅ Saved Streamable HTTP MCP server **{name}** (`{url}`).");
                    return;
                }

                if (argLower.StartsWith("env "))
                {
                    var tokens = arg[4..].Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length < 2 || !tokens[1].Contains('='))
                    {
                        AddSystemMessage("Usage: `/mcp env <server_name> KEY=VALUE`");
                        return;
                    }
                    string targetName = tokens[0].Trim();
                    int eq = tokens[1].IndexOf('=');
                    string key = tokens[1][..eq].Trim();
                    string val = tokens[1][(eq + 1)..].Trim();
                    var srv = settings.McpServers.FirstOrDefault(s => string.Equals(s.Name, targetName, StringComparison.OrdinalIgnoreCase));
                    if (srv == null)
                    {
                        AddSystemMessage($"⚠️ No MCP server named '{targetName}' found.");
                        return;
                    }
                    if (srv.IsHttpTransport)
                    {
                        srv.Headers ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        srv.Headers[key] = val;
                    }
                    else
                    {
                        srv.Env ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        srv.Env[key] = val;
                    }
                    _mainWindow.SaveFullSettings(settings);
                    AddSystemMessage($"🔐 Saved encrypted {(srv.IsHttpTransport ? "header" : "env var")} `{key}` for MCP server **{srv.Name}**.");
                    return;
                }

                if (argLower == "resources")
                {
                    var resources = await _mainWindow.McpClient.ListResourcesAsync(settings.McpServers);
                    if (resources.Count == 0)
                    {
                        AddSystemMessage("🔌 No MCP resources advertised by connected servers.");
                    }
                    else
                    {
                        var sb = new System.Text.StringBuilder($"📚 MCP Resources ({resources.Count}):\n\n");
                        foreach (var r in resources)
                        {
                            sb.AppendLine($"• **[{r.ServerName}]** `{r.Uri}` — {r.Name}{(string.IsNullOrWhiteSpace(r.Description) ? "" : $": {r.Description}")}");
                        }
                        AddSystemMessage(sb.ToString().TrimEnd());
                    }
                    return;
                }

                if (argLower == "prompts")
                {
                    var prompts = await _mainWindow.McpClient.ListPromptsAsync(settings.McpServers);
                    if (prompts.Count == 0)
                    {
                        AddSystemMessage("🔌 No MCP prompts advertised by connected servers.");
                    }
                    else
                    {
                        var sb = new System.Text.StringBuilder($"💬 MCP Prompts ({prompts.Count}):\n\n");
                        foreach (var p in prompts)
                        {
                            string argsList = p.Arguments.Count > 0 ? $" ({string.Join(", ", p.Arguments)})" : "";
                            sb.AppendLine($"• **[{p.ServerName}]** `{p.Name}`{argsList}{(string.IsNullOrWhiteSpace(p.Description) ? "" : $" — {p.Description}")}");
                        }
                        sb.AppendLine("\nRun with: `/mcp prompt <server> <name> [key=value ...]`");
                        AddSystemMessage(sb.ToString().TrimEnd());
                    }
                    return;
                }

                if (argLower.StartsWith("prompt "))
                {
                    var tokens = arg[7..].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length < 2)
                    {
                        AddSystemMessage("Usage: `/mcp prompt <server> <prompt_name> [key=value ...]`");
                        return;
                    }
                    string srvName = tokens[0];
                    string promptName = tokens[1];
                    var promptArgs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string kv in tokens.Skip(2))
                    {
                        int eq = kv.IndexOf('=');
                        if (eq > 0) promptArgs[kv[..eq]] = kv[(eq + 1)..];
                    }
                    string promptText = await _mainWindow.McpClient.GetPromptAsync(settings.McpServers, srvName, promptName, promptArgs);
                    if (string.IsNullOrWhiteSpace(promptText))
                    {
                        AddSystemMessage($"⚠️ MCP prompt '{promptName}' on '{srvName}' returned empty text.");
                        return;
                    }
                    if (_mainWindow.IsAiBusy || _mainWindow.IsTranscribingVoice)
                    {
                        SyncRuntimeState();
                        AddSystemMessage("⏳ Slime is already busy with another request. Wait a moment or click Cancel.");
                        return;
                    }
                    AddSystemMessage($"💬 Running MCP prompt `{srvName}/{promptName}`...");
                    _mainWindow.ProcessAiRequest(promptText, requestedThread: CurrentThread, source: "ChatWindow");
                    return;
                }

                if (argLower.StartsWith("add "))
                {
                    var tokens = arg[4..].Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length < 2)
                    {
                        AddSystemMessage("Usage: `/mcp add <name> <command> [arguments]`");
                        return;
                    }
                    string name = tokens[0].Trim();
                    string command = tokens[1].Trim();
                    string arguments = tokens.Length >= 3 ? tokens[2].Trim() : "";
                    settings.McpServers.RemoveAll(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
                    settings.McpServers.Add(new McpServerConfig { Name = name, Transport = "stdio", Command = command, Arguments = arguments, Enabled = true });
                    _mainWindow.SaveFullSettings(settings);
                    AddSystemMessage($"✅ Saved MCP server **{name}** (`{command} {arguments}`).");
                    return;
                }

                if (argLower.StartsWith("remove ") || argLower.StartsWith("del "))
                {
                    string target = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries)[1].Trim();
                    int removed = settings.McpServers.RemoveAll(s => string.Equals(s.Name, target, StringComparison.OrdinalIgnoreCase));
                    _mainWindow.SaveFullSettings(settings);
                    AddSystemMessage(removed > 0 ? $"✅ Removed MCP server **{target}**." : $"⚠️ No MCP server named '{target}' found.");
                    return;
                }

                AddSystemMessage("Usage: `/mcp list`, `/mcp add <name> <cmd> [args]`, `/mcp add-http <name> <url>`, `/mcp env <name> KEY=VAL`, `/mcp resources`, `/mcp prompts`, `/mcp prompt <srv> <name>`, or `/mcp remove <name>`.");
                return;
            }

            if (lower == "/discord" || lower.StartsWith("/discord "))
            {
                string arg = cmd.Length > 8 ? cmd[8..].Trim() : "status";
                string argLower = arg.ToLowerInvariant();
                var settings = _mainWindow.LoadFullSettings();

                if (argLower == "status")
                {
                    bool hasToken = !string.IsNullOrWhiteSpace(DiscordBridgeService.ResolveToken(settings.DiscordBotToken));
                    bool hasUser = !string.IsNullOrWhiteSpace(settings.DiscordAllowedUserId);
                    AddSystemMessage(
                        $"🤖 Discord Bridge Status:\n" +
                        $"• Enabled: {(settings.DiscordBridgeEnabled ? "Yes" : "No")}\n" +
                        $"• Connected: {(_mainWindow.IsDiscordBridgeRunning ? "Running" : "Stopped")}\n" +
                        $"• Bot Token: {(hasToken ? "Configured" : "Not set")}\n" +
                        $"• Allowed User ID: {(hasUser ? settings.DiscordAllowedUserId : "Not set")}\n\n" +
                        "Commands: `/discord token <bot_token>`, `/discord user <your_user_id>`, `/discord on`, `/discord off`");
                    return;
                }

                if (argLower == "on" || argLower == "enable")
                {
                    settings.DiscordBridgeEnabled = true;
                    _mainWindow.SaveFullSettings(settings);
                    _mainWindow.StartDiscordBridgeIfConfigured();
                    _mainWindow.RefreshPhase5MenuChecks();
                    AddSystemMessage("✅ Discord bridge enabled. Make sure both token and allowed user ID are set.");
                    return;
                }

                if (argLower == "off" || argLower == "disable")
                {
                    settings.DiscordBridgeEnabled = false;
                    _mainWindow.SaveFullSettings(settings);
                    _mainWindow.StartDiscordBridgeIfConfigured();
                    _mainWindow.RefreshPhase5MenuChecks();
                    AddSystemMessage("🛑 Discord bridge disabled.");
                    return;
                }

                if (argLower.StartsWith("token "))
                {
                    settings.DiscordBotToken = arg[6..].Trim();
                    _mainWindow.SaveFullSettings(settings);
                    _mainWindow.StartDiscordBridgeIfConfigured();
                    AddSystemMessage("✅ Discord bot token saved.");
                    return;
                }

                if (argLower.StartsWith("user "))
                {
                    settings.DiscordAllowedUserId = arg[5..].Trim();
                    _mainWindow.SaveFullSettings(settings);
                    _mainWindow.StartDiscordBridgeIfConfigured();
                    AddSystemMessage($"✅ Discord allowed user ID set to `{settings.DiscordAllowedUserId}`.");
                    return;
                }

                AddSystemMessage("Usage: `/discord status`, `/discord on|off`, `/discord token <token>`, `/discord user <user_id>`.");
                return;
            }

            if (lower == "/tts" || lower.StartsWith("/tts "))
            {
                string arg = cmd.Length > 4 ? cmd[4..].Trim().ToLowerInvariant() : "status";
                var settings = _mainWindow.LoadFullSettings();
                if (arg is "on" or "enable")
                {
                    settings.VoiceTtsEnabled = true;
                    _mainWindow.SaveFullSettings(settings);
                    _mainWindow.RefreshPhase5MenuChecks();
                    AddSystemMessage("🔊 Voice TTS enabled — Slime will read replies aloud.");
                }
                else if (arg is "off" or "disable")
                {
                    settings.VoiceTtsEnabled = false;
                    _mainWindow.SaveFullSettings(settings);
                    _mainWindow.VoiceService.StopSpeaking();
                    _mainWindow.RefreshPhase5MenuChecks();
                    AddSystemMessage("🔇 Voice TTS disabled.");
                }
                else
                {
                    AddSystemMessage($"🔊 Voice TTS is currently **{(settings.VoiceTtsEnabled ? "ON" : "OFF")}**. Use `/tts on` or `/tts off`.\n`{_mainWindow.VoiceService.GetTtsDiagnostics(settings)}`");
                }
                return;
            }

            if (lower == "/approval" || lower.StartsWith("/approval "))
            {
                string arg = cmd.Length > 9 ? cmd[9..].Trim().ToLowerInvariant() : "status";
                var settings = _mainWindow.LoadFullSettings();
                if (arg is "on" or "enable")
                {
                    settings.RequireApprovalForSensitiveActions = true;
                    _mainWindow.SaveFullSettings(settings);
                    _mainWindow.RefreshPhase5MenuChecks();
                    AddSystemMessage("🔒 Human-in-the-Loop approval prompts are **ON**.");
                }
                else if (arg is "off" or "disable")
                {
                    settings.RequireApprovalForSensitiveActions = false;
                    _mainWindow.SaveFullSettings(settings);
                    _mainWindow.RefreshPhase5MenuChecks();
                    AddSystemMessage("⚠️ Optional approval prompts (Calendar/MCP) are **OFF**. (Slack sends, PR comments, git commit, and shell commands still require approval.)");
                }
                else
                {
                    AddSystemMessage($"🔒 Approval prompts are currently **{(settings.RequireApprovalForSensitiveActions ? "ON" : "OFF")}**. Use `/approval on` or `/approval off`.");
                }
                return;
            }

            if (lower.StartsWith("/commit"))
            {
                string? repoPath = GetActiveRepoPath();
                if (string.IsNullOrWhiteSpace(repoPath))
                {
                    AddSystemMessage("⚠️ Select a bound repository thread (e.g. #repo) before running `/commit`.");
                    return;
                }

                string customMsg = cmd.Length > 7 ? cmd[7..].Trim() : "";
                string commitPrompt = string.IsNullOrWhiteSpace(customMsg)
                    ? "Please check git_status and git_diff for this repository, propose a clear commit message, and call git_commit to create a local commit."
                    : $"Please check git_status and call git_commit with the message: \"{customMsg}\"";

                InputTextBox.Text = commitPrompt;
                SendMessage();
                return;
            }

            if (lower == "/compact")
            {
                AddSystemMessage("🧠 Compacting thread history and extracting durable memories...");
                var result = await _mainWindow.CompactThreadWithLlmAsync(CurrentThread, 6);
                if (string.IsNullOrWhiteSpace(result.Summary))
                {
                    AddSystemMessage("🧠 Thread history is already compact.");
                }
                else
                {
                    string mode = result.UsedLlm ? "AI summary" : "rolling summary";
                    var sb = new System.Text.StringBuilder($"🧠 Thread history compacted ({mode})!\n\n{result.Summary}");
                    if (result.ExtractedMemories.Count > 0)
                    {
                        sb.AppendLine($"\n\n✨ Extracted {result.ExtractedMemories.Count} new long-term memory node(s):");
                        foreach (var m in result.ExtractedMemories)
                        {
                            sb.AppendLine($"• `{m.Key}` ({m.Category}): {m.Content}");
                        }
                    }
                    AddSystemMessage(sb.ToString().TrimEnd());
                }
                return;
            }

            if (lower == "/clear")
            {
                _streamingMessage = null;
                Messages.Clear();
                AddSystemMessage("Chat view cleared. (History is safely kept in Slime's memory bank)");
                return;
            }

            if (lower.StartsWith("/lang"))
            {
                var settings = _mainWindow.LoadFullSettings();
                var parts = cmd.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 1)
                {
                    string mode = parts[1].Trim();
                    string normalized = mode.ToLowerInvariant() switch
                    {
                        "sv" or "swe" or "swedish" or "svenska" => "Swedish",
                        "en" or "eng" or "english" or "engelska" => "English",
                        _ => "Auto"
                    };
                    settings.ResponseLanguage = normalized;
                    _mainWindow.SaveFullSettings(settings);
                    AddSystemMessage($"🌐 Reply language set to: {normalized}");
                }
                else
                {
                    AddSystemMessage($"🌐 Current reply language: {settings.ResponseLanguage} (Usage: /lang <Auto | Swedish | English>)");
                }
                return;
            }

            if (lower.StartsWith("/skin"))
            {
                var parts = cmd.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 1)
                {
                    _mainWindow.ApplySkin(parts[1]);
                    AddSystemMessage($"🎨 Changed skin to {parts[1]}!");
                }
                else
                {
                    AddSystemMessage("Usage: /skin <Default | Green | Pink | Girl>");
                }
                return;
            }

            if (lower.StartsWith("/cal"))
            {
                var parts = cmd.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 1 && _calendarWatcher != null)
                {
                    string eventDetails = parts[1];
                    AddSystemMessage($"📅 Adding \"{eventDetails}\" to Google Calendar...");
                    bool ok = await _calendarWatcher.AddEventAsync(eventDetails);
                    if (ok)
                    {
                        AddSystemMessage($"✔ Successfully scheduled: \"{eventDetails}\"");
                    }
                    else
                    {
                        AddSystemMessage("❌ Failed to add event to Google Calendar. Check credentials.");
                    }
                }
                else
                {
                    AddSystemMessage("Usage: /cal <event title and optional time>");
                }
                return;
            }

            if (lower.StartsWith("/todo"))
            {
                var settings = _mainWindow.LoadFullSettings();
                var scanFolders = _brainManager.GetTodoScanFolders(CurrentThread, settings.ObsidianVaultPath);
                var parts = cmd.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                string arg = parts.Length > 1 ? parts[1].Trim() : "";

                if (string.IsNullOrEmpty(arg) || arg.Equals("list", StringComparison.OrdinalIgnoreCase))
                {
                    var items = NotesManager.ListUnfinishedTodos(scanFolders);
                    if (items.Count == 0)
                    {
                        AddSystemMessage("📝 No open To-Do items found! Add one with `/todo <task>`.");
                    }
                    else
                    {
                        var sb = new System.Text.StringBuilder();
                        sb.AppendLine($"📝 Open To-Do Items ({items.Count}):\n");
                        foreach (var item in items)
                        {
                            string fileLabel = Path.GetFileName(item.FilePath);
                            sb.AppendLine($"{item.Index}. [ ] {item.Text}  ({fileLabel})");
                        }
                        sb.AppendLine("\nTip: Complete a task with `/todo done <number>`.");
                        AddSystemMessage(sb.ToString().TrimEnd());
                    }
                    return;
                }

                if (arg.StartsWith("done ", StringComparison.OrdinalIgnoreCase) || arg.StartsWith("check ", StringComparison.OrdinalIgnoreCase))
                {
                    string numPart = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault() ?? "";
                    if (int.TryParse(numPart.TrimStart('#'), out int index))
                    {
                        var (ok, completedText, err) = NotesManager.CompleteTodo(index, scanFolders);
                        if (ok)
                        {
                            _mainWindow.CelebrateTodoCompleted(completedText);
                            AddSystemMessage($"✔ Marked #{index} as done (- [x]): \"{completedText}\"");
                        }
                        else
                        {
                            AddSystemMessage($"❌ {err}");
                        }
                    }
                    else
                    {
                        AddSystemMessage("Usage: /todo done <task_number> (run `/todo` to see numbers)");
                    }
                    return;
                }

                try
                {
                    string targetFolder = _brainManager.ResolveTodoFolder(CurrentThread);
                    string notesPath = NotesManager.AddTodo(targetFolder, arg);
                    string cleanTask = arg.StartsWith("add ", StringComparison.OrdinalIgnoreCase) && arg.Length > 4 ? arg[4..].Trim() : arg;
                    _mainWindow.NotifyTodoAdded(cleanTask);
                    AddSystemMessage($"✔ Added to To-Do: \"{cleanTask}\" (in {Path.GetFileName(notesPath)})");
                }
                catch (Exception ex)
                {
                    AddSystemMessage($"❌ Could not save To-Do: {ex.Message}");
                }
                return;
            }

            if (lower.StartsWith("/focus"))
            {
                var parts = cmd.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 1 || parts[1].Equals("status", StringComparison.OrdinalIgnoreCase))
                {
                    var (isActive, remaining, taskName) = _mainWindow.GetFocusStatus();
                    if (isActive)
                    {
                        string taskSuffix = !string.IsNullOrEmpty(taskName) ? $" on \"{taskName}\"" : "";
                        AddSystemMessage($"⏱️ Focus timer active{taskSuffix}: {(int)remaining.TotalMinutes}m {remaining.Seconds}s remaining.");
                    }
                    else
                    {
                        AddSystemMessage("⏱️ No focus timer running. Start one with `/focus <minutes> [optional task]` (e.g. `/focus 25 Fix login`).");
                    }
                    return;
                }

                if (parts[1].Equals("stop", StringComparison.OrdinalIgnoreCase) || parts[1].Equals("cancel", StringComparison.OrdinalIgnoreCase))
                {
                    string stopMsg = _mainWindow.StopFocusTimer();
                    AddSystemMessage($"⏱️ {stopMsg}");
                    return;
                }

                if (int.TryParse(parts[1], out int minutes))
                {
                    string? taskName = parts.Length > 2 ? parts[2] : null;
                    var (started, msg) = _mainWindow.StartFocusTimer(minutes, taskName);
                    AddSystemMessage(started ? $"⏱️ {msg}" : $"❌ {msg}");
                }
                else
                {
                    AddSystemMessage("Usage: `/focus <minutes> [task]` or `/focus stop`");
                }
                return;
            }

            if (lower.StartsWith("/mood"))
            {
                var parts = cmd.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 1 && (parts[1].Equals("rest", StringComparison.OrdinalIgnoreCase) || parts[1].Equals("coffee", StringComparison.OrdinalIgnoreCase)))
                {
                    _mainWindow.RecordMoodEvent("REST");
                    var updated = _mainWindow.GetCurrentMoodMemory();
                    UpdateMoodUI(updated);
                    AddSystemMessage($"☕ Gave Slime a rest & coffee boost! {updated.GetStatusSummary()}");
                    return;
                }

                var mem = _mainWindow.GetCurrentMoodMemory();
                UpdateMoodUI(mem);
                AddSystemMessage($"💖 {mem.GetStatusSummary()}\nTip: Complete tasks (`/todo done`), pass CI builds, or run `/mood rest` to boost Slime's mood and energy!");
                return;
            }

            if (lower == "/notes")
            {
                _mainWindow.TriggerOpenNotes();
                AddSystemMessage("📝 Opening your notes folder...");
                return;
            }

            if (lower.StartsWith("/bind"))
            {
                var parts = cmd.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2)
                {
                    string tag = parts[1];
                    string path = parts.Length > 2 ? parts[2] : Directory.GetCurrentDirectory();

                    var (ok, msg) = _brainManager.BindRepo(tag, path);
                    if (ok)
                    {
                        AddSystemMessage($"✔ Bound {msg} → {path}");
                        RefreshThreads();
                    }
                    else
                    {
                        AddSystemMessage($"❌ Bind failed: {msg}");
                    }
                }
                else
                {
                    AddSystemMessage("Usage: /bind <#tag> [folder_path]");
                }
                return;
            }

            if (lower == "/gh" || lower == "/gh status")
            {
                AddSystemMessage("🐙 Checking GitHub status...");
                string? token = GetGitHubToken();
                var (ok, user, rateRemaining) = await _gitHubService.TestConnectionAsync(token);
                var repoInfo = GetActiveRepo();
                string repoText = repoInfo.HasValue
                    ? $"{repoInfo.Value.owner}/{repoInfo.Value.repo} (at {GetActiveRepoPath()})"
                    : "No GitHub repository detected";
                var watched = _gitHubWatcher?.WatchedRepos;
                string watchedLine = watched != null && watched.Count > 1
                    ? $"\n• Watched Repositories ({watched.Count}): {string.Join(", ", watched.Select(r => $"{r.owner}/{r.repo}"))}"
                    : "";

                if (ok)
                {
                    string authSource = !string.IsNullOrWhiteSpace(token) ? "Configured PAT" : "GitHub CLI (`gh auth token`)";
                    AddSystemMessage(
                        $"🐙 GitHub Connection Status:\n\n" +
                        $"• Authenticated User: @{user}\n" +
                        $"• Rate Limit Remaining: {rateRemaining} calls\n" +
                        $"• Auth Source: {authSource}\n" +
                        $"• Active Repository: {repoText}{watchedLine}\n\n" +
                        $"💡 Type `/gh runs` to inspect recent workflow runs or `/pr <title>` to create a pull request.");
                }
                else
                {
                    AddSystemMessage(
                        $"⚠️ GitHub Connection Failed:\n\n" +
                        $"• Status: {user}\n" +
                        $"• Active Repository: {repoText}\n\n" +
                        $"💡 Please configure your token via right-click Settings -> Setup Wizard & All Settings... -> Integrations, or login via `gh auth login`.");
                }
                return;
            }

            if (lower.StartsWith("/gh runs"))
            {
                var repoInfo = GetActiveRepo();
                if (!repoInfo.HasValue)
                {
                    AddSystemMessage("❌ No GitHub repository detected for this workspace.\nMake sure you are in a git repository with a GitHub remote or set a repository folder in Settings.");
                    return;
                }

                var parts = cmd.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                string? branch = parts.Length > 2 ? parts[2] : null;

                string branchHint = branch != null ? $" on branch `{branch}`" : "";
                AddSystemMessage($"🚀 Fetching workflow runs for {repoInfo.Value.owner}/{repoInfo.Value.repo}{branchHint}...");

                try
                {
                    string? token = GetGitHubToken();
                    var runs = await _gitHubService.GetLatestRunsAsync(repoInfo.Value.owner, repoInfo.Value.repo, branch, limit: 5, token: token);

                    if (runs.Count == 0)
                    {
                        AddSystemMessage($"ℹ️ No GitHub Actions workflow runs found for {repoInfo.Value.owner}/{repoInfo.Value.repo}{branchHint}.");
                        return;
                    }

                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine($"🚀 Recent Workflow Runs ({repoInfo.Value.owner}/{repoInfo.Value.repo}):\n");

                    foreach (var run in runs)
                    {
                        string icon = (run.Conclusion ?? "").ToLowerInvariant() switch
                        {
                            "success" => "✅",
                            "failure" => "❌",
                            "cancelled" => "⚠️",
                            "timed_out" => "⏰",
                            _ => (run.Status ?? "").ToLowerInvariant() switch
                            {
                                "in_progress" => "⏳",
                                "queued" => "🕒",
                                _ => "⚪"
                            }
                        };

                        string statusText = !string.IsNullOrEmpty(run.Conclusion) ? run.Conclusion : (run.Status ?? "unknown");
                        string shortSha = !string.IsNullOrEmpty(run.HeadSha) && run.HeadSha.Length > 7 ? run.HeadSha[..7] : (run.HeadSha ?? "");
                        string commitSummary = !string.IsNullOrEmpty(run.DisplayTitle) ? run.DisplayTitle : "No commit title";
                        if (commitSummary.Contains('\n')) commitSummary = commitSummary.Split('\n')[0];

                        sb.AppendLine($"{icon} Run #{run.Id}: {run.Name} ({run.HeadBranch})");
                        sb.AppendLine($"   Status: {statusText} | Commit: {shortSha} - {commitSummary}");
                        sb.AppendLine($"   URL: {run.HtmlUrl}");
                        if ((run.Conclusion ?? "").Equals("failure", StringComparison.OrdinalIgnoreCase))
                        {
                            sb.AppendLine($"   💡 View log: `/gh log {run.Id}`");
                        }
                        sb.AppendLine();
                    }

                    AddSystemMessage(sb.ToString().TrimEnd());
                }
                catch (Exception ex)
                {
                    AddSystemMessage($"❌ Error fetching workflow runs: {ex.Message}");
                }
                return;
            }

            if (lower.StartsWith("/gh log"))
            {
                var parts = cmd.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3 || !long.TryParse(parts[2], out long targetId))
                {
                    AddSystemMessage("Usage: /gh log <run_id | job_id>\nExample: `/gh log 12345678`");
                    return;
                }

                var repoInfo = GetActiveRepo();
                if (!repoInfo.HasValue)
                {
                    AddSystemMessage("❌ No GitHub repository detected for this workspace.");
                    return;
                }

                AddSystemMessage($"📋 Fetching log output for ID #{targetId}...");

                try
                {
                    string? token = GetGitHubToken();
                    string? logSnippet = null;
                    string jobName = "";

                    // First try to treat targetId as a run ID: fetch its jobs
                    var jobs = await _gitHubService.GetRunJobsAsync(repoInfo.Value.owner, repoInfo.Value.repo, targetId, token);
                    if (jobs.Count > 0)
                    {
                        var failedJob = jobs.FirstOrDefault(j =>
                            string.Equals(j.Conclusion, "failure", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(j.Conclusion, "timed_out", StringComparison.OrdinalIgnoreCase)) ?? jobs[0];

                        jobName = $" (Job: \"{failedJob.Name}\")";
                        logSnippet = await _gitHubService.GetJobLogTailAsync(repoInfo.Value.owner, repoInfo.Value.repo, failedJob.Id, maxLines: 120, token: token);
                    }
                    else
                    {
                        // Fallback: treat targetId directly as a job ID
                        logSnippet = await _gitHubService.GetJobLogTailAsync(repoInfo.Value.owner, repoInfo.Value.repo, targetId, maxLines: 120, token: token);
                    }

                    if (string.IsNullOrWhiteSpace(logSnippet))
                    {
                        AddSystemMessage($"ℹ️ No log output found for #{targetId}. The logs may have expired or the run has no failed steps.");
                    }
                    else
                    {
                        string msg = $"📋 GitHub Actions Log for #{targetId}{jobName}:\n```\n{logSnippet.Trim()}\n```\n\n" +
                                     $"💡 Ask Slime: \"Explain why this build failed and how to fix it\"!";
                        AddSystemMessage(msg);
                    }
                }
                catch (Exception ex)
                {
                    AddSystemMessage($"❌ Error retrieving logs: {ex.Message}");
                }
                return;
            }

            if (lower.StartsWith("/gh fix"))
            {
                var (cachedRun, cachedLog) = _mainWindow.GetLastFailedWorkflow();
                GitHubWorkflowRun? targetRun = cachedRun;
                string? targetLog = cachedLog;

                var repoInfo = GetActiveRepo();
                if (targetRun == null && repoInfo.HasValue)
                {
                    AddSystemMessage($"🔍 Looking for recent failed workflow runs in {repoInfo.Value.owner}/{repoInfo.Value.repo}...");
                    string? token = GetGitHubToken();
                    var runs = await _gitHubService.GetLatestRunsAsync(repoInfo.Value.owner, repoInfo.Value.repo, limit: 10, token: token);
                    targetRun = runs.FirstOrDefault(r => string.Equals(r.Conclusion, "failure", StringComparison.OrdinalIgnoreCase) ||
                                                         string.Equals(r.Conclusion, "timed_out", StringComparison.OrdinalIgnoreCase));
                    if (targetRun != null)
                    {
                        var jobs = await _gitHubService.GetRunJobsAsync(repoInfo.Value.owner, repoInfo.Value.repo, targetRun.Id, token);
                        var failedJob = jobs.FirstOrDefault(j => string.Equals(j.Conclusion, "failure", StringComparison.OrdinalIgnoreCase)) ?? jobs.FirstOrDefault();
                        if (failedJob != null)
                        {
                            targetLog = await _gitHubService.GetJobLogTailAsync(repoInfo.Value.owner, repoInfo.Value.repo, failedJob.Id, maxLines: 100, token: token);
                        }
                    }
                }

                if (targetRun == null)
                {
                    AddSystemMessage("✅ No failed GitHub Actions workflow run found to diagnose!");
                    return;
                }

                // Switch to matching bound repo thread if possible
                string? runRepoName = GitHubService.TryGetRepoNameFromUrl(targetRun.HtmlUrl);
                if (!string.IsNullOrEmpty(runRepoName))
                {
                    foreach (var kv in _brainManager.GetBoundRepos())
                    {
                        var boundGh = GitHubService.GetRepoInfo(kv.Value);
                        if (boundGh.HasValue && string.Equals($"{boundGh.Value.owner}/{boundGh.Value.repo}", runRepoName, StringComparison.OrdinalIgnoreCase))
                        {
                            SelectThread(kv.Key);
                            break;
                        }
                    }
                }

                string fixPrompt = $"GitHub Actions workflow '{targetRun.Name}' (Run #{targetRun.Id}) failed on branch '{targetRun.HeadBranch}' (commit: {targetRun.DisplayTitle}).\n" +
                                   (string.IsNullOrWhiteSpace(targetLog)
                                       ? "Please inspect the repository files to diagnose what could cause the build or tests to fail and propose a fix."
                                       : $"Here is the failure log tail:\n```\n{targetLog.Trim()}\n```\nPlease analyze the failure log, read the relevant source file(s), and explain or fix the root cause.");

                InputTextBox.Text = fixPrompt;
                SendMessage();
                return;
            }

            if (lower.StartsWith("/pr"))
            {
                var repoInfo = GetActiveRepo();
                if (!repoInfo.HasValue)
                {
                    AddSystemMessage("❌ No GitHub repository detected for this workspace.\nMake sure you are in a git repository with a GitHub remote.");
                    return;
                }

                string remainder = cmd.Length > 3 ? cmd[3..].Trim() : "";
                if (string.IsNullOrWhiteSpace(remainder))
                {
                    AddSystemMessage("Usage: /pr <title> [head_branch]\nExample: `/pr Add user authentication feature-login`");
                    return;
                }

                string title = remainder;
                string? headBranch = null;

                if (remainder.StartsWith("\""))
                {
                    int endQuote = remainder.IndexOf('"', 1);
                    if (endQuote > 1)
                    {
                        title = remainder.Substring(1, endQuote - 1).Trim();
                        string rest = remainder.Substring(endQuote + 1).Trim();
                        if (!string.IsNullOrEmpty(rest)) headBranch = rest;
                    }
                }
                else
                {
                    int lastSpace = remainder.LastIndexOf(' ');
                    if (lastSpace > 0)
                    {
                        string possibleBranch = remainder.Substring(lastSpace + 1).Trim();
                        if (possibleBranch.Contains('/') || possibleBranch.Contains('-') || possibleBranch.Contains('_'))
                        {
                            headBranch = possibleBranch;
                            title = remainder.Substring(0, lastSpace).Trim();
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(headBranch))
                {
                    headBranch = GetCurrentGitBranch(GetActiveRepoPath());
                }

                if (string.IsNullOrWhiteSpace(headBranch) || headBranch == "main" || headBranch == "master")
                {
                    if (string.IsNullOrWhiteSpace(headBranch))
                    {
                        AddSystemMessage("❌ Could not automatically detect current git branch.\nPlease specify the branch explicitly: `/pr <title> <head_branch>`");
                        return;
                    }

                    AddSystemMessage($"⚠️ Current branch is `{headBranch}`. You cannot create a Pull Request from `{headBranch}` into `{headBranch}`.\nPlease specify the feature branch: `/pr <title> <feature_branch>`");
                    return;
                }

                AddSystemMessage($"🔀 Creating Pull Request: \"{title}\" (`{headBranch}` → `main`)...");

                try
                {
                    string? token = GetGitHubToken();
                    var (success, message, url) = await _gitHubService.CreatePullRequestAsync(
                        repoInfo.Value.owner,
                        repoInfo.Value.repo,
                        title,
                        headBranch,
                        baseBranch: "main",
                        body: $"Created by Slime Assistant 🐙\nBranch: `{headBranch}`",
                        token: token);

                    if (success)
                    {
                        AddSystemMessage($"🎉 Pull Request created successfully!\n\n🔗 [{title}]({url})\nHead: `{headBranch}` → Base: `main`");
                    }
                    else
                    {
                        AddSystemMessage($"❌ Failed to create PR: {message}");
                    }
                }
                catch (Exception ex)
                {
                    AddSystemMessage($"❌ Error creating PR: {ex.Message}");
                }
                return;
            }

            AddSystemMessage($"Unknown command: {cmd}. Type /help for available commands.");
        }

        public void DisplayWorkflowFailure(GitHubWorkflowRun run, string? logSnippet)
        {
            string shortSha = !string.IsNullOrEmpty(run.HeadSha) && run.HeadSha.Length > 7
                ? run.HeadSha[..7]
                : (run.HeadSha ?? "");
            string commitMsg = !string.IsNullOrEmpty(run.DisplayTitle) ? run.DisplayTitle : "No commit title";
            if (commitMsg.Contains('\n'))
                commitMsg = commitMsg.Split('\n')[0];

            string card = $"🚨 Workflow Run #{run.Id} (\"{run.Name}\") FAILED on `{run.HeadBranch}`\n\n" +
                          $"• Commit: {shortSha} - {commitMsg}\n" +
                          $"• Trigger: {run.Event}\n" +
                          $"• URL: {run.HtmlUrl}\n\n";

            if (!string.IsNullOrWhiteSpace(logSnippet))
            {
                card += $"📋 Failure Log Snippet:\n```\n{logSnippet.Trim()}\n```\n\n" +
                        $"💡 Click `🔧 /gh fix` below (or type `/gh fix`) to have Slime diagnose and fix this failure!";
            }
            else
            {
                card += $"💡 Click `🔧 /gh fix` or type `/gh log {run.Id}` to diagnose the error logs!";
            }

            AddSystemMessage(card);
            ScrollToBottom();
        }

        private (string owner, string repo)? GetActiveRepo()
        {
            if (_gitHubWatcher?.CurrentRepo != null)
                return _gitHubWatcher.CurrentRepo;

            var repoMap = _brainManager.GetBoundRepos();
            if (repoMap.TryGetValue(CurrentThread, out var boundPath) && !string.IsNullOrWhiteSpace(boundPath))
            {
                var boundRepo = GitHubService.GetRepoInfo(boundPath);
                if (boundRepo.HasValue) return boundRepo;
            }

            if (!string.IsNullOrWhiteSpace(_gitHubWatcher?.ActiveRepoPath))
            {
                var watcherRepo = GitHubService.GetRepoInfo(_gitHubWatcher.ActiveRepoPath);
                if (watcherRepo.HasValue) return watcherRepo;
            }

            var cwdRepo = GitHubService.GetRepoInfo(Directory.GetCurrentDirectory());
            if (cwdRepo.HasValue) return cwdRepo;

            return GitHubService.GetRepoInfo(AppDomain.CurrentDomain.BaseDirectory);
        }

        private string GetActiveRepoPath()
        {
            var repoMap = _brainManager.GetBoundRepos();
            if (repoMap.TryGetValue(CurrentThread, out var boundPath) && !string.IsNullOrWhiteSpace(boundPath))
                return boundPath;

            if (!string.IsNullOrWhiteSpace(_gitHubWatcher?.ActiveRepoPath))
                return _gitHubWatcher.ActiveRepoPath;

            return Directory.GetCurrentDirectory();
        }

        private string? GetGitHubToken()
        {
            if (!string.IsNullOrWhiteSpace(_gitHubWatcher?.GitHubToken))
                return _gitHubWatcher.GitHubToken;

            var settings = _mainWindow.LoadFullSettings();
            if (!string.IsNullOrWhiteSpace(settings.GitHubToken))
                return settings.GitHubToken;

            return null;
        }

        private static string? GetCurrentGitBranch(string? directory)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                return null;

            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "git",
                    Arguments = "rev-parse --abbrev-ref HEAD",
                    WorkingDirectory = directory,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = System.Diagnostics.Process.Start(psi);
                if (process == null) return null;

                string branch = process.StandardOutput.ReadToEnd().Trim();
                process.WaitForExit(2000);

                if (process.ExitCode == 0 && !string.IsNullOrWhiteSpace(branch) && branch != "HEAD")
                {
                    return branch;
                }
            }
            catch { }

            return null;
        }

        public void ApplyTheme(SlimeThemePalette theme, SlimeProgression? prog = null)
        {
            if (ChatRootBorder != null)
            {
                ChatRootBorder.Background = MainWindow.BrushFromHex(theme.WindowBgHex, Brushes.Black);
                ChatRootBorder.BorderBrush = MainWindow.BrushFromHex(theme.BorderHex, Brushes.Gray);
            }
            if (ChatTitleBarBorder != null)
            {
                ChatTitleBarBorder.Background = MainWindow.BrushFromHex(theme.PanelBgHex, Brushes.Black);
                ChatTitleBarBorder.BorderBrush = MainWindow.BrushFromHex(theme.BorderHex, Brushes.Gray);
            }
            if (ProgressionBadgeBorder != null)
            {
                ProgressionBadgeBorder.Background = MainWindow.BrushFromHex(theme.PanelBgHex, Brushes.Black);
                ProgressionBadgeBorder.BorderBrush = MainWindow.BrushFromHex(theme.AccentHex, Brushes.MediumSeaGreen);
            }
            if (ProgressionBadgeText != null)
            {
                ProgressionBadgeText.Foreground = MainWindow.BrushFromHex(theme.TextPrimaryHex, Brushes.White);
            }
            RefreshProgressionBadge(prog ?? _mainWindow.LoadProgression());
        }

        public void RefreshProgressionBadge(SlimeProgression prog)
        {
            if (ProgressionBadgeText == null) return;
            var (lvl, _, _) = SlimeProgressionService.ComputeLevelState(prog.TotalXp);
            string title = SlimeProgressionService.GetTitleForLevel(lvl);
            string streakPart = prog.DailyStreak > 0 ? $" · {prog.DailyStreak}d" : "";
            ProgressionBadgeText.Text = $"Lvl {lvl} · {title}{streakPart}";
        }

        public void AddSystemMessage(string text)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.InvokeAsync(() => AddSystemMessage(text));
                return;
            }

            Messages.Add(new ChatUiMessage
            {
                Sender = "System",
                Text = text,
                IsSystem = true,
                Timestamp = DateTime.Now.ToString("HH:mm")
            });
            ScrollToBottom();
        }

        private void OnAiStatusChanged(string status)
        {
            Dispatcher.Invoke(() =>
            {
                if (_streamingMessage != null)
                {
                    Messages.Remove(_streamingMessage);
                    _streamingMessage = null;
                }

                bool active = _mainWindow.IsAiBusy || _mainWindow.IsTranscribingVoice;
                IsBusy = active;
                if (string.IsNullOrWhiteSpace(status))
                {
                    StatusBanner.Visibility = Visibility.Collapsed;
                }
                else
                {
                    StatusTextBlock.Text = status;
                    StatusBanner.Visibility = Visibility.Visible;
                    ScrollToBottom();
                }
            });
        }

        private void OnAiStreamChunkReceived(string thread, string partialText)
        {
            if (string.IsNullOrWhiteSpace(partialText)) return;

            Dispatcher.Invoke(() =>
            {
                bool sameThread = thread.Equals(CurrentThread, StringComparison.OrdinalIgnoreCase);
                // If user asked about a bound repo from General, MainWindow routes to #repo — still show the live reply!
                if (!sameThread && !IsBusy && _streamingMessage == null) return;

                string senderLabel = sameThread ? "Slime" : $"Slime ({thread})";

                if (_streamingMessage == null || !Messages.Contains(_streamingMessage))
                {
                    _streamingMessage = new ChatUiMessage
                    {
                        Sender = senderLabel,
                        Text = partialText,
                        IsUser = false,
                        Timestamp = DateTime.Now.ToString("HH:mm")
                    };
                    Messages.Add(_streamingMessage);
                }
                else
                {
                    _streamingMessage.Text = partialText;
                }

                ScrollToBottom();
            });
        }

        private void OnAiToolActivityReported(string thread, ToolActivityEntry entry)
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (!IsLoaded) return;
                if (_streamingMessage != null && Messages.Contains(_streamingMessage))
                {
                    _streamingMessage.AddToolActivity(entry);
                }
                else
                {
                    _pendingToolActivities.Add(entry);
                }
            });
        }

        private void OnAiResponseReceived(string thread, string response)
        {
            Dispatcher.Invoke(() =>
            {
                bool wasWaiting = IsBusy || _streamingMessage != null;
                IsBusy = false;
                StatusBanner.Visibility = Visibility.Collapsed;

                bool sameThread = thread.Equals(CurrentThread, StringComparison.OrdinalIgnoreCase);
                if (sameThread || wasWaiting)
                {
                    string senderLabel = sameThread ? "Slime" : $"Slime ({thread})";
                    ChatUiMessage targetMsg;
                    if (_streamingMessage != null && Messages.Contains(_streamingMessage))
                    {
                        _streamingMessage.Text = response;
                        targetMsg = _streamingMessage;
                        _streamingMessage = null;
                    }
                    else
                    {
                        targetMsg = new ChatUiMessage
                        {
                            Sender = senderLabel,
                            Text = response,
                            IsUser = false,
                            Timestamp = DateTime.Now.ToString("HH:mm")
                        };
                        Messages.Add(targetMsg);
                    }

                    if (_pendingToolActivities.Count > 0)
                    {
                        foreach (var act in _pendingToolActivities)
                        {
                            targetMsg.AddToolActivity(act);
                        }
                        _pendingToolActivities.Clear();
                    }

                    if (!sameThread)
                    {
                        RefreshThreads();
                    }

                    ScrollToBottom();
                }
                else
                {
                    _streamingMessage = null;
                    _pendingToolActivities.Clear();
                }
            });
        }

        private void OnAiErrorOccurred(string error)
        {
            Dispatcher.Invoke(() =>
            {
                IsBusy = false;
                StatusBanner.Visibility = Visibility.Collapsed;

                if (_streamingMessage != null)
                {
                    Messages.Remove(_streamingMessage);
                    _streamingMessage = null;
                }

                Messages.Add(new ChatUiMessage
                {
                    Sender = "Slime",
                    Text = $"⚠️ {error}",
                    IsUser = false,
                    Timestamp = DateTime.Now.ToString("HH:mm")
                });

                ScrollToBottom();
            });
        }

        private void OnAiUserMessageReceived(string thread, string prompt, string source)
        {
            if (source == "ChatWindow") return; // already added locally

            Dispatcher.Invoke(() =>
            {
                bool sameThread = thread.Equals(CurrentThread, StringComparison.OrdinalIgnoreCase);
                bool isVoice = string.Equals(source, "Voice", StringComparison.OrdinalIgnoreCase);
                if (sameThread || isVoice)
                {
                    Messages.Add(new ChatUiMessage
                    {
                        Sender = sameThread ? "You" : $"You ({thread})",
                        Text = prompt,
                        IsUser = true,
                        Timestamp = DateTime.Now.ToString("HH:mm")
                    });
                    ScrollToBottom();
                }
            });
        }

        private void UpdateBusyUI()
        {
            SendButton.IsEnabled = !IsBusy;
            StatusBanner.Visibility = IsBusy ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ScrollToBottom()
        {
            Dispatcher.InvokeAsync(() => ChatScrollViewer?.ScrollToEnd(), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void SendButton_Click(object sender, RoutedEventArgs e)
        {
            SendMessage();
        }

        private void InputTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                if (TryAttachClipboardImage())
                {
                    if (!Clipboard.ContainsText())
                    {
                        e.Handled = true;
                    }
                    return;
                }
            }

            if (e.Key == Key.Enter)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0)
                {
                    e.Handled = true;
                    SendMessage();
                }
            }
        }

        private bool TryAttachClipboardImage()
        {
            try
            {
                if (!Clipboard.ContainsImage()) return false;
                BitmapSource? bmp = Clipboard.GetImage();
                if (bmp == null) return false;

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bmp));
                using var ms = new MemoryStream();
                encoder.Save(ms);
                byte[] bytes = ms.ToArray();
                string base64 = Convert.ToBase64String(bytes);

                ms.Position = 0;
                var preview = new BitmapImage();
                preview.BeginInit();
                preview.CacheOption = BitmapCacheOption.OnLoad;
                preview.StreamSource = ms;
                preview.EndInit();
                preview.Freeze();

                _pendingAttachment = new AiImageAttachment("image/png", base64, $"Clipboard image ({bmp.PixelWidth}x{bmp.PixelHeight})");
                _pendingPreviewImage = preview;
                PendingImageLabel.Text = $"🖼️ Clipboard image attached ({bmp.PixelWidth}×{bmp.PixelHeight})";
                PendingImageBanner.Visibility = Visibility.Visible;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void AttachImageButton_Click(object sender, RoutedEventArgs e)
        {
            if (TryAttachClipboardImage())
            {
                return;
            }

            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select an image or screenshot to attach",
                Filter = "Image Files (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp"
            };

            if (dlg.ShowDialog() == true && File.Exists(dlg.FileName))
            {
                try
                {
                    byte[] bytes = File.ReadAllBytes(dlg.FileName);
                    string ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
                    string mime = ext switch
                    {
                        ".jpg" or ".jpeg" => "image/jpeg",
                        ".webp" => "image/webp",
                        ".bmp" => "image/bmp",
                        _ => "image/png"
                    };

                    var preview = new BitmapImage();
                    preview.BeginInit();
                    preview.CacheOption = BitmapCacheOption.OnLoad;
                    preview.UriSource = new Uri(dlg.FileName);
                    preview.EndInit();
                    preview.Freeze();

                    string fileName = Path.GetFileName(dlg.FileName);
                    _pendingAttachment = new AiImageAttachment(mime, Convert.ToBase64String(bytes), fileName);
                    _pendingPreviewImage = preview;
                    PendingImageLabel.Text = $"🖼️ Attached: {fileName}";
                    PendingImageBanner.Visibility = Visibility.Visible;
                }
                catch (Exception ex)
                {
                    AddSystemMessage($"⚠️ Could not attach image: {ex.Message}");
                }
            }
        }

        private void SnapWindowButton_Click(object sender, RoutedEventArgs e)
        {
            SnapActiveWindowToAttachment();
        }

        private void CopyMessage_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string text && !string.IsNullOrEmpty(text))
            {
                try
                {
                    Clipboard.SetText(text);
                    string orig = btn.Content?.ToString() ?? "📋";
                    btn.Content = "✓";
                    var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                    timer.Tick += (_, _) =>
                    {
                        timer.Stop();
                        btn.Content = orig;
                    };
                    timer.Start();
                }
                catch { }
            }
        }

        private void ToggleMoreChips_Click(object sender, RoutedEventArgs e)
        {
            if (ExtraChipsPanel == null || ToggleMoreChipsButton == null) return;
            bool expanding = ExtraChipsPanel.Visibility != Visibility.Visible;
            ExtraChipsPanel.Visibility = expanding ? Visibility.Visible : Visibility.Collapsed;
            ToggleMoreChipsButton.Content = expanding ? "▴ Less" : "⋯ More";
        }

        public void SetPushToTalkRecordingUi()
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (!IsLoaded) return;
                PushToTalkButton.Content = "⏹️";
                PushToTalkButton.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B91C1C"));
            });
        }

        public void ResetPushToTalkButtonUi()
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (!IsLoaded) return;
                PushToTalkButton.Content = "🎙️";
                PushToTalkButton.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#262A3E"));
            });
        }

        private void CancelRequestButton_Click(object sender, RoutedEventArgs e)
        {
            _mainWindow.CancelActiveAiRequest();
        }

        private void PushToTalkButton_Click(object sender, RoutedEventArgs e)
        {
            _mainWindow.TogglePushToTalk(CurrentThread, fromChatButton: true);
        }

        private void SnapActiveWindowToAttachment()
        {
            try
            {
                var (pngBytes, width, height, label) = _mainWindow.CaptureLastActiveWindowPng();
                if (pngBytes == null || pngBytes.Length == 0)
                {
                    AddSystemMessage("⚠️ Could not capture the active window.");
                    return;
                }

                using var ms = new MemoryStream(pngBytes);
                var preview = new BitmapImage();
                preview.BeginInit();
                preview.CacheOption = BitmapCacheOption.OnLoad;
                preview.StreamSource = ms;
                preview.EndInit();
                preview.Freeze();

                string shortLabel = label.Length > 45 ? label[..42] + "..." : label;
                _pendingAttachment = new AiImageAttachment("image/png", Convert.ToBase64String(pngBytes), $"Window Snap: {shortLabel} ({width}x{height})");
                _pendingPreviewImage = preview;
                PendingImageLabel.Text = $"🖥️ Snapped: {shortLabel} ({width}×{height})";
                PendingImageBanner.Visibility = Visibility.Visible;
                InputTextBox.Focus();
            }
            catch (Exception ex)
            {
                AddSystemMessage($"⚠️ Window snap failed: {ex.Message}");
            }
        }

        private void ClearImageAttachment_Click(object sender, RoutedEventArgs e)
        {
            ClearPendingAttachment();
        }

        private void ClearPendingAttachment()
        {
            _pendingAttachment = null;
            _pendingPreviewImage = null;
            if (PendingImageBanner != null)
            {
                PendingImageBanner.Visibility = Visibility.Collapsed;
            }
        }

        private void InputTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            PlaceholderText.Visibility = string.IsNullOrEmpty(InputTextBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void QuickChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string cmd)
            {
                if (cmd.EndsWith(" "))
                {
                    InputTextBox.Text = cmd;
                    InputTextBox.Focus();
                    InputTextBox.CaretIndex = InputTextBox.Text.Length;
                }
                else
                {
                    InputTextBox.Text = cmd;
                    SendMessage();
                }
            }
        }

        private void ThreadComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ThreadComboBox.SelectedItem is string selected && selected != CurrentThread)
            {
                CurrentThread = selected;
                UpdateThreadHint();
                LoadHistoryForThread(CurrentThread);

                var repoMap = _brainManager.GetBoundRepos();
                if (repoMap.TryGetValue(selected, out var boundPath))
                {
                    _gitHubWatcher?.SetActiveRepo(boundPath);
                }
            }
        }

        private void ClearChat_Click(object sender, RoutedEventArgs e)
        {
            Messages.Clear();
            AddSystemMessage("Chat view cleared. (History is preserved in brain)");
        }

        private void ProgressionBadge_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            _mainWindow.OpenAvatarWindow();
            e.Handled = true;
        }

        private void PinButton_Click(object sender, RoutedEventArgs e)
        {
            Topmost = !Topmost;
            PinButton.Content = Topmost ? "📌" : "📍";
            PinButton.Opacity = Topmost ? 1.0 : 0.6;
        }

        private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Hide();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            // Keep window alive in background so conversation state stays intact
            e.Cancel = true;
            Hide();
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged(string name)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
