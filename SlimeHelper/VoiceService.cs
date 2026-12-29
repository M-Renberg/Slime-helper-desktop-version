using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace SlimeHelper
{
    /// <summary>
    /// Zero-dependency Windows voice service:
    /// - In-memory Win32 waveIn recording with Adaptive VAD (silence trimming + optional auto-stop + barge-in)
    /// - 3-tier 100% free TTS pipeline: Kitten TTS 2 Tiny (Serena, ~17 MB) -> Edge Neural (Ava) -> Windows SAPI
    /// - Live RMS / WordBoundary amplitude signal for Paper-Doll lip-sync
    /// </summary>
    public sealed class VoiceService : IDisposable
    {
        private readonly WaveInRecorder _recorder = new();
        private readonly WaveOutPcmPlayer _wavPlayer = new();
        private readonly KittenTtsProvider _kittenTts = new();
        private readonly EdgeTtsProvider _edgeTts = new();

        private readonly object _ttsLock = new();
        private CancellationTokenSource? _speakCts;
        private dynamic? _sapiVoice;
        private MediaPlayer? _mp3Player;

        private volatile bool _isSpeaking;
        private volatile bool _hasLiveAmplitude;
        private float _currentAmplitude;
        private double _volume = 0.5;
        private readonly BargeInDetector _bargeIn = new();

        public bool IsRecording => _recorder.IsRecording;
        public VadAutoStopReason LastAutoStopReason => _recorder.LastAutoStopReason;
        public bool IsSpeaking => _isSpeaking;
        public bool HasLiveAmplitude => _hasLiveAmplitude;
        public float CurrentSpeechAmplitude => Volatile.Read(ref _currentAmplitude);
        public double Volume
        {
            get => Volatile.Read(ref _volume);
            set
            {
                double clamped = Math.Clamp(value, 0.0, 1.0);
                Volatile.Write(ref _volume, clamped);
                ApplyLiveVolume(clamped);
            }
        }
        public string LastTtsProviderUsed { get; private set; } = "";
        public string LastTtsError { get; private set; } = "";

        public void ResetTtsCooldowns()
        {
            _kittenTts.ResetCooldown();
            LastTtsError = "";
        }

        /// <summary>
        /// Pre-warms Kitten TTS 2 Tiny silently in the background at startup when enabled,
        /// so the first spoken greeting or reply has ~1s latency instead of a cold start.
        /// </summary>
        public async Task<bool> PrewarmTtsAsync(SlimeSettings cfg, CancellationToken ct = default)
        {
            if (cfg == null || !cfg.VoiceTtsEnabled) return false;
            string engine = (cfg.VoiceTtsEngine ?? "Auto").Trim().ToLowerInvariant();
            if (engine is not ("auto" or "kittentts" or "kitten")) return false;

            return await _kittenTts.PrewarmAsync(
                cfg.KittenTtsModel ?? "KittenML/kitten-tts-2-nano",
                cfg.KittenPythonPath ?? "python",
                ct);
        }

        public string GetTtsDiagnostics(SlimeSettings cfg) =>
            $"Enabled={cfg.VoiceTtsEnabled}, Engine={cfg.VoiceTtsEngine}, LastUsed={(string.IsNullOrWhiteSpace(LastTtsProviderUsed) ? "(none)" : LastTtsProviderUsed)}, KittenErr={(string.IsNullOrWhiteSpace(_kittenTts.LastError) ? "none" : _kittenTts.LastError)}, EdgeErr={(string.IsNullOrWhiteSpace(_edgeTts.LastError) ? "none" : _edgeTts.LastError)}, PipelineErr={(string.IsNullOrWhiteSpace(LastTtsError) ? "none" : LastTtsError)}";

        /// <summary>
        /// Builds a concise, spoken-friendly prompt for 1-click Voice + Screen ("Game & Focus Mode", #23)
        /// so Slime answers directly about the attached screenshot without walls of text or Alt-Tabbing.
        /// </summary>
        public static string BuildGameModeVoicePrompt(string transcript, string? windowLabel)
        {
            string q = (transcript ?? "").Trim();
            if (string.IsNullOrWhiteSpace(q)) return "";
            string appNote = string.IsNullOrWhiteSpace(windowLabel) ? "" : $" Active window: {windowLabel.Trim()}.";
            return $"[Game & Focus Voice Mode — Screenshot Attached]{appNote} " +
                   $"Answer the user's spoken question directly based on the attached screenshot in 1-3 short, clear sentences suitable for quick voice playback (no markdown tables or walls of text).\n\n" +
                   $"User question: {q}";
        }

        public event Action? RecordingAutoStoppedBySilence;
        public event Action? LiveBargeInTriggered;

        public VoiceService()
        {
            _recorder.AutoStopSilenceDetected += () => RecordingAutoStoppedBySilence?.Invoke();
            _recorder.AudioChunkRmsMeasured += OnRecorderChunkRms;
        }

        private void OnRecorderChunkRms(double rms)
        {
            if (!_isSpeaking)
            {
                _bargeIn.Reset();
                return;
            }

            if (_bargeIn.ProcessChunk(rms))
            {
                // Never call StopSpeaking() / Dispatcher.Invoke synchronously inside the Win32 waveIn driver callback
                _ = Task.Run(() =>
                {
                    StopSpeaking();
                    LiveBargeInTriggered?.Invoke();
                });
            }
        }

        public (bool Ok, string Error) StartRecording(
            bool enableVadAutoStop = false,
            int autoStopSilenceMs = 1400,
            int maxNoSpeechMs = 12000,
            int maxRecordingMs = 60000,
            bool silenceActiveTts = true)
        {
            _bargeIn.Reset();
            if (silenceActiveTts)
            {
                // Barge-in: immediately silence Slime when the user presses Push-to-Talk
                StopSpeaking();
            }
            var result = _recorder.Start(enableVadAutoStop, autoStopSilenceMs, maxNoSpeechMs, maxRecordingMs);
            if (result.Ok && silenceActiveTts)
            {
                // Close any tiny window where SpeakAsync started between the first StopSpeaking() and _recorder.Start().
                StopSpeaking();
            }
            return result;
        }

        public (byte[]? WavBytes, string Error) StopRecordingAndGetWavBytes(bool trimSilence = true) =>
            _recorder.StopAndGetWavBytes(trimSilence);

        /// <summary>
        /// Speaks text using the configured free TTS chain (Kitten TTS 2 Tiny -> Edge Neural -> Windows SAPI)
        /// with sentence-level prefetching and real-time lip-sync amplitude updates.
        /// </summary>
        public void SpeakAsync(string rawText, SlimeSettings? settings = null)
        {
            // Never play TTS audio while the microphone is actively recording (prevents self-recording feedback loops).
            if (IsRecording) return;
            if (Volume <= 0.0001) return;

            var sentences = TtsSentenceChunker.SplitIntoSentences(rawText);
            if (sentences.Count == 0) return;

            SlimeSettings cfg = settings ?? SlimeSettings.Load();
            CancellationTokenSource myCts;
            CancellationToken ct;

            lock (_ttsLock)
            {
                if (IsRecording) return;
                CancelActiveSpeechLocked();
                myCts = new CancellationTokenSource();
                _speakCts = myCts;
                ct = myCts.Token;
                _isSpeaking = true;
            }

            // Do not pass ct to Task.Run so RunSpeechPipelineAsync's finally block always runs and disposes myCts.
            _ = Task.Run(() => RunSpeechPipelineAsync(sentences, cfg, myCts, ct));
        }

        public void StopSpeaking()
        {
            lock (_ttsLock)
            {
                CancelActiveSpeechLocked();
                _isSpeaking = false;
                _hasLiveAmplitude = false;
                Volatile.Write(ref _currentAmplitude, 0f);
            }
            _wavPlayer.StopImmediate();
            StopMp3PlayerOnUi();
            StopSapiImmediate();
        }

        private void CancelActiveSpeechLocked()
        {
            if (_speakCts != null)
            {
                try { _speakCts.Cancel(); } catch { }
                // Ownership of Dispose() stays with RunSpeechPipelineAsync so linked tokens never throw ObjectDisposedException.
                _speakCts = null;
            }
        }

        private async Task RunSpeechPipelineAsync(List<string> sentences, SlimeSettings cfg, CancellationTokenSource myCts, CancellationToken ct)
        {
            Task<TtsAudioClip?>? nextSynthTask = null;
            try
            {
                if (ct.IsCancellationRequested || IsRecording) return;

                nextSynthTask = SynthesizeSentenceAsync(sentences[0], cfg, ct);

                for (int i = 0; i < sentences.Count; i++)
                {
                    if (ct.IsCancellationRequested || IsRecording) break;

                    TtsAudioClip? clip = nextSynthTask != null ? await nextSynthTask : null;
                    nextSynthTask = null;

                    // Prefetch next sentence while current sentence plays
                    nextSynthTask = (i + 1 < sentences.Count && !ct.IsCancellationRequested && !IsRecording)
                        ? SynthesizeSentenceAsync(sentences[i + 1], cfg, ct)
                        : null;

                    if (ct.IsCancellationRequested || IsRecording) break;

                    if (clip != null && clip.AudioBytes.Length > 0)
                    {
                        LastTtsProviderUsed = clip.ProviderUsed;
                        if (string.Equals(clip.Format, "wav", StringComparison.OrdinalIgnoreCase))
                        {
                            _hasLiveAmplitude = true;
                            await _wavPlayer.PlayWavBytesAsync(
                                clip.AudioBytes,
                                amp => Volatile.Write(ref _currentAmplitude, amp),
                                ct,
                                Volume);
                        }
                        else
                        {
                            await PlayMp3WithWordTimingsAsync(clip.AudioBytes, clip.WordTimings, ct);
                        }
                    }
                    else
                    {
                        // Guaranteed offline fallback: Windows SAPI
                        LastTtsProviderUsed = "Windows SAPI";
                        _hasLiveAmplitude = false;
                        await SpeakWithSapiAsync(sentences[i], ct);
                    }

                    // Natural breath pause between sentences so Slime never rushes through lists
                    if (i + 1 < sentences.Count && !ct.IsCancellationRequested)
                    {
                        try { await Task.Delay(220, ct); }
                        catch (OperationCanceledException) { break; }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                LastTtsError = ex.Message;
            }
            finally
            {
                lock (_ttsLock)
                {
                    if (ReferenceEquals(_speakCts, myCts))
                    {
                        _speakCts = null;
                        _isSpeaking = false;
                        _hasLiveAmplitude = false;
                        Volatile.Write(ref _currentAmplitude, 0f);
                    }
                }
                // Wait for any in-flight prefetch task to finish before disposing myCts so linked tokens cannot throw ObjectDisposedException.
                if (nextSynthTask != null)
                {
                    try { await nextSynthTask; } catch { }
                }
                try { myCts.Dispose(); } catch { }
            }
        }

        private async Task<TtsAudioClip?> SynthesizeSentenceAsync(string sentence, SlimeSettings cfg, CancellationToken ct)
        {
            string engine = (cfg.VoiceTtsEngine ?? "Auto").Trim().ToLowerInvariant();

            if (engine is "windowssapi" or "sapi")
            {
                return null;
            }

            // Tier 1: Kitten TTS 2 Tiny (local ~17 MB int8 ONNX, Serena)
            if (engine is "auto" or "kittentts" or "kitten")
            {
                // Only skip English-only nano model when the actual sentence being spoken is Swedish,
                // so English startup greetings and UI messages still use Kitten TTS even when ResponseLanguage is Swedish.
                bool skipKittenForSwedish = engine == "auto" &&
                    TtsSentenceChunker.LooksLikeSwedish(sentence) &&
                    (cfg.KittenTtsModel ?? "").Contains("nano", StringComparison.OrdinalIgnoreCase);

                if (!skipKittenForSwedish)
                {
                    var kittenClip = await _kittenTts.SynthesizeAsync(
                        sentence,
                        cfg.KittenTtsModel ?? "KittenML/kitten-tts-2-nano",
                        cfg.KittenTtsVoice ?? "Serena",
                        cfg.KittenTtsSpeed,
                        cfg.KittenPythonPath ?? "python",
                        ct);
                    if (kittenClip != null) return kittenClip;
                }

                if (engine is "kittentts" or "kitten")
                {
                    // Explicit Kitten mode still falls back to Edge -> SAPI if worker failed
                }
            }

            // Tier 2: Microsoft Edge Neural TTS (0 MB, 0% CPU, Ava Multilingual / Sofie)
            if (engine is "auto" or "edgeneural" or "edge" or "kittentts" or "kitten")
            {
                var edgeClip = await _edgeTts.SynthesizeAsync(
                    sentence,
                    cfg.EdgeTtsVoice,
                    cfg.EdgeTtsRate,
                    cfg.EdgeTtsPitch,
                    ct);
                if (edgeClip != null) return edgeClip;
            }

            return null;
        }

        private async Task PlayMp3WithWordTimingsAsync(byte[] mp3Bytes, List<WordTiming> timings, CancellationToken ct)
        {
            string tempMp3 = Path.Combine(Path.GetTempPath(), $"slime_tts_{Guid.NewGuid():N}.mp3");
            try
            {
                await File.WriteAllBytesAsync(tempMp3, mp3Bytes, ct);
                var endedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null) return;

                await dispatcher.InvokeAsync(() =>
                {
                    StopMp3PlayerLockedUi();
                    _mp3Player = new MediaPlayer();
                    _mp3Player.Volume = Volume;
                    _mp3Player.MediaEnded += (_, _) => endedTcs.TrySetResult();
                    _mp3Player.MediaFailed += (_, _) => endedTcs.TrySetResult();
                    _mp3Player.Open(new Uri(tempMp3));
                    _mp3Player.Play();
                });

                _hasLiveAmplitude = timings.Count > 0;
                var sw = System.Diagnostics.Stopwatch.StartNew();

                while (!endedTcs.Task.IsCompleted && !ct.IsCancellationRequested)
                {
                    if (_hasLiveAmplitude)
                    {
                        double nowMs = sw.Elapsed.TotalMilliseconds;
                        float amp = ComputeWordBoundaryAmplitude(timings, nowMs);
                        Volatile.Write(ref _currentAmplitude, amp);
                    }

                    if (sw.Elapsed.TotalSeconds > 35) break;
                    try { await Task.Delay(25, ct); }
                    catch (OperationCanceledException) { break; }
                }

                await StopMp3PlayerOnUiAsync();
            }
            finally
            {
                Volatile.Write(ref _currentAmplitude, 0f);
                _hasLiveAmplitude = false;
                try { if (File.Exists(tempMp3)) File.Delete(tempMp3); } catch { }
            }
        }

        public static float ComputeWordBoundaryAmplitude(IReadOnlyList<WordTiming> timings, double elapsedMs)
        {
            if (timings == null || timings.Count == 0) return 0f;
            foreach (var w in timings)
            {
                if (elapsedMs >= w.StartMs && elapsedMs <= w.StartMs + w.DurationMs)
                {
                    double phase = (elapsedMs - w.StartMs) / Math.Max(1.0, w.DurationMs);
                    // Smooth bell curve across each spoken word
                    return (float)(0.25 + 0.70 * Math.Sin(phase * Math.PI));
                }
            }
            return 0.04f;
        }

        private Task SpeakWithSapiAsync(string text, CancellationToken ct)
        {
            return Task.Run(() =>
            {
                if (ct.IsCancellationRequested) return;
                try
                {
                    if (_sapiVoice == null)
                    {
                        Type? sapiType = Type.GetTypeFromProgID("SAPI.SpVoice");
                        if (sapiType == null) return;
                        _sapiVoice = Activator.CreateInstance(sapiType);
                    }

                    // SVSFDefault (0) synchronous per sentence so sequential chunking + cancellation stays clean
                    if (_sapiVoice != null)
                    {
                        _sapiVoice.Volume = (int)Math.Round(Volume * 100.0);
                        _sapiVoice.Speak(text, 0);
                    }
                }
                catch { }
            }, ct);
        }

        private void StopSapiImmediate()
        {
            try
            {
                // SVSFlagsAsync (1) | SVSFPurgeBeforeSpeak (2) = 3
                _sapiVoice?.Speak("", 3);
            }
            catch { }
        }

        private void ApplyLiveVolume(double volume)
        {
            try
            {
                var sapi = _sapiVoice;
                if (sapi != null)
                {
                    sapi.Volume = (int)Math.Round(volume * 100.0);
                }
            }
            catch { }

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            try
            {
                dispatcher.InvokeAsync(() =>
                {
                    if (_mp3Player != null)
                    {
                        try { _mp3Player.Volume = volume; } catch { }
                    }
                });
            }
            catch { }
        }

        private void StopMp3PlayerOnUi()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            try
            {
                dispatcher.InvokeAsync(StopMp3PlayerLockedUi);
            }
            catch { }
        }

        private async Task StopMp3PlayerOnUiAsync()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            try
            {
                await dispatcher.InvokeAsync(StopMp3PlayerLockedUi);
            }
            catch { }
        }

        private void StopMp3PlayerLockedUi()
        {
            if (_mp3Player != null)
            {
                try { _mp3Player.Stop(); } catch { }
                try { _mp3Player.Close(); } catch { }
                _mp3Player = null;
            }
        }

        public static string SanitizeForSpeech(string rawText) =>
            TtsSentenceChunker.SanitizeForSpeech(rawText);

        /// <summary>
        /// When Voice TTS is enabled, conversational replies are spoken aloud instead of shown in the desktop speech bubble
        /// (chat window text is unaffected). When Voice TTS is disabled, the speech bubble is shown for all replies.
        /// </summary>
        public static bool ShouldShowChatReplyBubble(bool voiceTtsEnabled) => !voiceTtsEnabled;

        /// <summary>
        /// Event-based notifications (calendar, GitHub CI, Slack, reminders, watchers, etc.) are spoken when Voice TTS
        /// is enabled, except Slime idle thoughts, sleep state, or while the microphone/AI/TTS is already active.
        /// </summary>
        public static bool ShouldSpeakEventNotification(
            bool voiceTtsEnabled,
            bool speakIfTtsEnabled,
            bool isIdleThought,
            bool isRecording,
            bool isAiBusy,
            bool isAsleep,
            string? text,
            bool isSpeaking = false)
        {
            if (!voiceTtsEnabled || !speakIfTtsEnabled || isIdleThought) return false;
            if (isRecording || isAiBusy || isAsleep || isSpeaking) return false;
            return !string.IsNullOrWhiteSpace(text);
        }

        public void Dispose()
        {
            StopSpeaking();
            _recorder.Dispose();
            _wavPlayer.Dispose();
            _kittenTts.Dispose();
        }
    }
}
