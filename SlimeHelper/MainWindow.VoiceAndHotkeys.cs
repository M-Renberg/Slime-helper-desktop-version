using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SlimeHelper
{
    public partial class MainWindow
    {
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
    }
}
