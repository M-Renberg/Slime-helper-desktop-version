using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace SlimeHelper
{
    public interface ISpeechToTextProvider
    {
        string Name { get; }
        Task<(bool Ok, string Text, string Error)> TranscribeAsync(byte[] wavBytes, CancellationToken ct = default);
    }

    /// <summary>
    /// Transcribes WAV audio using Gemini's multimodal endpoint so voice Push-to-Talk works
    /// even when the user's active chat provider is Claude, OpenAI, DeepSeek, or local Ollama.
    /// </summary>
    public sealed class GeminiSttProvider : ISpeechToTextProvider
    {
        private readonly string _apiKey;
        private readonly string _preferredLanguage;
        private readonly HttpClient _http;
        public string Name => "Gemini STT";

        public GeminiSttProvider(string apiKey, HttpClient? httpClient = null, string preferredLanguage = "Auto")
        {
            _apiKey = apiKey ?? "";
            _preferredLanguage = string.IsNullOrWhiteSpace(preferredLanguage) ? "Auto" : preferredLanguage.Trim();
            _http = httpClient ?? AiMemoryStorage.SharedHttpClient;
        }

        public static string BuildTranscriptionPrompt(string preferredLanguage)
        {
            string lang = (preferredLanguage ?? "Auto").Trim().ToLowerInvariant();
            if (lang is "english" or "en")
            {
                return "Transcribe this voice recording in English. Do NOT translate it into Swedish. Preserve developer terms like GitHub, WSL, PR, git, repo. Return ONLY the exact spoken text, with no quotes or commentary.";
            }
            if (lang is "swedish" or "svenska" or "sv")
            {
                return "Transcribe this voice recording in Swedish (preserving English developer terms like GitHub, WSL, PR). Return ONLY the exact spoken text, with no quotes or commentary.";
            }
            return "Transcribe this voice recording accurately in the exact language spoken (English or Swedish) without translating. Preserve developer terms like GitHub, WSL, PR. Return ONLY the exact spoken text, with no quotes or commentary.";
        }

        public async Task<(bool Ok, string Text, string Error)> TranscribeAsync(byte[] wavBytes, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(_apiKey) || _apiKey == "Enter your Key here!")
                return (false, "", "Gemini API key is not configured.");
            if (wavBytes == null || wavBytes.Length < 44)
                return (false, "", "Audio buffer is empty.");

            try
            {
                string url = $"https://generativelanguage.googleapis.com/v1beta/models/{GeminiProvider.DefaultModel}:generateContent?key={Uri.EscapeDataString(_apiKey)}";
                var payload = new JsonObject
                {
                    ["contents"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["parts"] = new JsonArray
                            {
                                new JsonObject { ["text"] = BuildTranscriptionPrompt(_preferredLanguage) },
                                new JsonObject
                                {
                                    ["inline_data"] = new JsonObject
                                    {
                                        ["mime_type"] = "audio/wav",
                                        ["data"] = Convert.ToBase64String(wavBytes)
                                    }
                                }
                            }
                        }
                    }
                };

                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
                };
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

                using var resp = await _http.SendAsync(req, timeoutCts.Token);
                string body = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
                if (!resp.IsSuccessStatusCode)
                {
                    return (false, "", $"Gemini STT HTTP {(int)resp.StatusCode}");
                }

                var root = JsonNode.Parse(body);
                string text = root?["candidates"]?[0]?["content"]?["parts"]?[0]?["text"]?.GetValue<string>()?.Trim() ?? "";
                return string.IsNullOrWhiteSpace(text)
                    ? (false, "", "Gemini STT returned empty transcription.")
                    : (true, text, "");
            }
            catch (Exception ex)
            {
                return (false, "", ex.Message);
            }
        }
    }

    /// <summary>
    /// Ultra-fast free-tier Groq Whisper (whisper-large-v3-turbo) or OpenAI-compatible /audio/transcriptions STT.
    /// </summary>
    public sealed class GroqWhisperSttProvider : ISpeechToTextProvider
    {
        private readonly string _apiKey;
        private readonly string _endpointUrl;
        private readonly string _model;
        private readonly string _isoLanguage;
        private readonly HttpClient _http;
        public string Name => "Groq Whisper";

        public GroqWhisperSttProvider(
            string apiKey,
            string endpointUrl = "https://api.groq.com/openai/v1/audio/transcriptions",
            string model = "whisper-large-v3-turbo",
            HttpClient? httpClient = null,
            string preferredLanguage = "Auto")
        {
            _apiKey = apiKey ?? "";
            _endpointUrl = string.IsNullOrWhiteSpace(endpointUrl) ? "https://api.groq.com/openai/v1/audio/transcriptions" : endpointUrl.Trim();
            _model = string.IsNullOrWhiteSpace(model) ? "whisper-large-v3-turbo" : model.Trim();
            _isoLanguage = SttProviderFactory.ToIsoLanguageCode(preferredLanguage);
            _http = httpClient ?? AiMemoryStorage.SharedHttpClient;
        }

        public async Task<(bool Ok, string Text, string Error)> TranscribeAsync(byte[] wavBytes, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(_apiKey))
                return (false, "", "Groq API key is not configured.");
            if (wavBytes == null || wavBytes.Length < 44)
                return (false, "", "Audio buffer is empty.");

            try
            {
                using var form = new MultipartFormDataContent();
                var fileContent = new ByteArrayContent(wavBytes);
                fileContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                form.Add(fileContent, "file", "voice.wav");
                form.Add(new StringContent(_model), "model");
                form.Add(new StringContent("json"), "response_format");
                if (!string.IsNullOrWhiteSpace(_isoLanguage))
                {
                    form.Add(new StringContent(_isoLanguage), "language");
                }

                using var req = new HttpRequestMessage(HttpMethod.Post, _endpointUrl) { Content = form };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

                using var resp = await _http.SendAsync(req, timeoutCts.Token);
                string body = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
                if (!resp.IsSuccessStatusCode)
                {
                    return (false, "", $"Groq Whisper HTTP {(int)resp.StatusCode}");
                }

                var root = JsonNode.Parse(body);
                string text = root?["text"]?.GetValue<string>()?.Trim() ?? "";
                return string.IsNullOrWhiteSpace(text)
                    ? (false, "", "Groq Whisper returned empty transcription.")
                    : (true, text, "");
            }
            catch (Exception ex)
            {
                return (false, "", ex.Message);
            }
        }
    }

    /// <summary>
    /// 100% offline local whisper.cpp CLI (whisper-cli.exe) transcription provider.
    /// </summary>
    public sealed class LocalWhisperCliSttProvider : ISpeechToTextProvider
    {
        private readonly string _exePath;
        private readonly string _modelPath;
        private readonly string _isoLanguage;
        public string Name => "Local Whisper CLI";

        public LocalWhisperCliSttProvider(string exePath, string modelPath, string preferredLanguage = "Auto")
        {
            _exePath = (exePath ?? "").Trim();
            _modelPath = (modelPath ?? "").Trim();
            _isoLanguage = SttProviderFactory.ToIsoLanguageCode(preferredLanguage);
        }

        public async Task<(bool Ok, string Text, string Error)> TranscribeAsync(byte[] wavBytes, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(_exePath) || !File.Exists(_exePath))
                return (false, "", "whisper-cli.exe path is not configured or not found.");
            if (string.IsNullOrWhiteSpace(_modelPath) || !File.Exists(_modelPath))
                return (false, "", "Whisper GGML model file not found.");

            string tempWav = Path.Combine(Path.GetTempPath(), $"slime_stt_{Guid.NewGuid():N}.wav");
            try
            {
                await File.WriteAllBytesAsync(tempWav, wavBytes, ct);
                var psi = new ProcessStartInfo
                {
                    FileName = _exePath,
                    Arguments = $"-m \"{_modelPath}\" -f \"{tempWav}\" --no-timestamps -l {(string.IsNullOrWhiteSpace(_isoLanguage) ? "auto" : _isoLanguage)}",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                };

                using var proc = Process.Start(psi);
                if (proc == null) return (false, "", "Failed to start whisper-cli.");

                var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));
                await proc.WaitForExitAsync(timeoutCts.Token);

                string text = (await stdoutTask).Trim();
                return string.IsNullOrWhiteSpace(text)
                    ? (false, "", "whisper-cli returned empty output.")
                    : (true, text, "");
            }
            catch (Exception ex)
            {
                return (false, "", ex.Message);
            }
            finally
            {
                try { if (File.Exists(tempWav)) File.Delete(tempWav); } catch { }
            }
        }
    }

    public static class SttProviderFactory
    {
        public static string ToIsoLanguageCode(string? systemLanguage)
        {
            string lang = (systemLanguage ?? "").Trim().ToLowerInvariant();
            return lang switch
            {
                "english" or "en" => "en",
                "swedish" or "svenska" or "sv" => "sv",
                "german" or "deutsch" or "de" => "de",
                "spanish" or "español" or "es" => "es",
                "french" or "français" or "fr" => "fr",
                "japanese" or "ja" => "ja",
                _ => ""
            };
        }

        public static ISpeechToTextProvider? Resolve(SlimeSettings settings, HttpClient? httpClient = null)
        {
            string mode = (settings.VoiceSttProvider ?? "Auto").Trim().ToLowerInvariant();

            if (mode == "whispercli")
            {
                return new LocalWhisperCliSttProvider(settings.WhisperCliPath, settings.WhisperModelPath, settings.ResponseLanguage);
            }
            if (mode == "groq")
            {
                return !string.IsNullOrWhiteSpace(settings.GroqApiKey)
                    ? new GroqWhisperSttProvider(settings.GroqApiKey, httpClient: httpClient, preferredLanguage: settings.ResponseLanguage)
                    : null;
            }
            if (mode == "gemini")
            {
                return !string.IsNullOrWhiteSpace(settings.GeminiKey)
                    ? new GeminiSttProvider(settings.GeminiKey, httpClient, settings.ResponseLanguage)
                    : null;
            }

            // Auto priority: Local Whisper CLI (if configured & exists) -> Groq Whisper (free & fastest) -> Gemini STT
            if (!string.IsNullOrWhiteSpace(settings.WhisperCliPath) && File.Exists(settings.WhisperCliPath) &&
                !string.IsNullOrWhiteSpace(settings.WhisperModelPath) && File.Exists(settings.WhisperModelPath))
            {
                return new LocalWhisperCliSttProvider(settings.WhisperCliPath, settings.WhisperModelPath, settings.ResponseLanguage);
            }
            if (!string.IsNullOrWhiteSpace(settings.GroqApiKey))
            {
                return new GroqWhisperSttProvider(settings.GroqApiKey, httpClient: httpClient, preferredLanguage: settings.ResponseLanguage);
            }
            if (!string.IsNullOrWhiteSpace(settings.GeminiKey) && settings.GeminiKey != "Enter your Key here!")
            {
                return new GeminiSttProvider(settings.GeminiKey, httpClient, settings.ResponseLanguage);
            }

            return null;
        }
    }
}
