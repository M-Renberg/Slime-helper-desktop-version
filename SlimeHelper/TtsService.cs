using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SlimeHelper
{
    public sealed record WordTiming(double StartMs, double DurationMs);

    public sealed record TtsAudioClip(
        byte[] AudioBytes,
        string Format,
        List<WordTiming> WordTimings,
        string ProviderUsed);

    public sealed record EdgeVoiceInfo(string ShortName, string Locale, string Gender, string FriendlyName);

    public static class TtsSentenceChunker
    {
        public static string SanitizeForSpeech(string rawText)
        {
            if (string.IsNullOrWhiteSpace(rawText)) return "";
            string s = Regex.Replace(rawText, @"```[\s\S]*?```", " code block. ", RegexOptions.Multiline);
            // Skip noisy parenthesized git branch arrows like (feat/long-branch-name -> main)
            s = Regex.Replace(s, @"\(\s*`?[^)\r\n]*->[^)\r\n]*`?\s*\)", " ");
            s = Regex.Replace(s, @"`([^`]*)`", "$1");
            s = Regex.Replace(s, @"\[([^\]]+)\]\([^\)]+\)", "$1");
            s = Regex.Replace(s, @"https?://\S+", "");
            // Turn line breaks and bullet separators into sentence breaks so lists have natural pauses
            s = Regex.Replace(s, @"\r?\n\s*[•\-\*]\s*", ". ");
            s = Regex.Replace(s, @"\r?\n+", ". ");
            s = Regex.Replace(s, @"[#*_~>|•]", " ");
            s = Regex.Replace(s, @"\s+", " ");
            s = Regex.Replace(s, @"(?:\.\s*){2,}", ". ").Trim();
            if (s.Length > 1200) s = s[..1200];
            return s;
        }

        public static List<string> SplitIntoSentences(string rawText, int maxChunkChars = 160)
        {
            string clean = SanitizeForSpeech(rawText);
            if (string.IsNullOrWhiteSpace(clean)) return [];

            var parts = Regex.Split(clean, @"(?<=[\.\!\?])\s+")
                .Select(p => p.Trim())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .ToList();

            var chunks = new List<string>();
            var current = new StringBuilder();

            foreach (string part in parts)
            {
                if (part.Length > maxChunkChars)
                {
                    if (current.Length > 0)
                    {
                        chunks.Add(current.ToString().Trim());
                        current.Clear();
                    }
                    for (int i = 0; i < part.Length; i += maxChunkChars)
                    {
                        chunks.Add(part.Substring(i, Math.Min(maxChunkChars, part.Length - i)).Trim());
                    }
                    continue;
                }

                if (current.Length + part.Length + 1 > maxChunkChars && current.Length > 0)
                {
                    chunks.Add(current.ToString().Trim());
                    current.Clear();
                }

                if (current.Length > 0) current.Append(' ');
                current.Append(part);
            }

            if (current.Length > 0)
            {
                chunks.Add(current.ToString().Trim());
            }

            return chunks;
        }

        public static bool LooksLikeSwedish(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            if (Regex.IsMatch(text, @"[åäöÅÄÖ]")) return true;
            return Regex.IsMatch(text, @"\b(och|det|att|jag|har|inte|som|för|med|på|till|är|kan|vi|du|hej)\b", RegexOptions.IgnoreCase);
        }
    }

    /// <summary>
    /// Persistent local Kitten TTS 2 Tiny worker (Nano int8 ~17 MB, Serena voice, 3x realtime on CPU).
    /// Keeps the ONNX model warm in a lightweight Python process and returns 16-bit PCM WAV bytes for live RMS lip-sync.
    /// </summary>
    public sealed class KittenTtsProvider : IDisposable
    {
        private readonly SemaphoreSlim _ioLock = new(1, 1);
        private Process? _process;
        private string _activeModelId = "";
        private string _activePythonExe = "";
        private DateTime _unavailableUntil = DateTime.MinValue;
        public string LastError { get; private set; } = "";

        public void ResetCooldown()
        {
            _unavailableUntil = DateTime.MinValue;
            LastError = "";
        }

        /// <summary>
        /// Silently starts and warms up the persistent Python Kitten TTS worker in the background
        /// so the very first spoken reply plays with minimal latency.
        /// </summary>
        public async Task<bool> PrewarmAsync(
            string modelId = "KittenML/kitten-tts-2-nano",
            string pythonExe = "python",
            CancellationToken ct = default)
        {
            if (DateTime.UtcNow < _unavailableUntil) return false;
            string scriptPath = ResolveWorkerScriptPath();
            if (string.IsNullOrEmpty(scriptPath)) return false;

            await _ioLock.WaitAsync(ct);
            try
            {
                string targetModel = string.IsNullOrWhiteSpace(modelId) ? "KittenML/kitten-tts-2-nano" : modelId.Trim();
                string targetPy = string.IsNullOrWhiteSpace(pythonExe) ? "python" : pythonExe.Trim();
                bool ready = await EnsureWorkerReadyLockedAsync(targetPy, scriptPath, targetModel, ct);
                if (!ready && !ct.IsCancellationRequested)
                {
                    _unavailableUntil = DateTime.UtcNow.AddMinutes(5);
                }
                return ready;
            }
            catch
            {
                return false;
            }
            finally
            {
                _ioLock.Release();
            }
        }

        public async Task<TtsAudioClip?> SynthesizeAsync(
            string text,
            string modelId = "KittenML/kitten-tts-2-nano",
            string voice = "Serena",
            double speed = 1.0,
            string pythonExe = "python",
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (DateTime.UtcNow < _unavailableUntil) return null;

            string scriptPath = ResolveWorkerScriptPath();
            if (string.IsNullOrEmpty(scriptPath))
            {
                LastError = "Scripts/kitten_tts_worker.py not found.";
                _unavailableUntil = DateTime.UtcNow.AddMinutes(5);
                return null;
            }

            // Avoid stalling TTS behind a slow background pre-warm for up to 90 seconds.
            if (!await _ioLock.WaitAsync(TimeSpan.FromSeconds(8), ct))
            {
                LastError = "Kitten TTS worker is busy warming up.";
                return null;
            }
            bool wroteRequest = false;
            try
            {
                string targetModel = string.IsNullOrWhiteSpace(modelId) ? "KittenML/kitten-tts-2-nano" : modelId.Trim();
                string targetPy = string.IsNullOrWhiteSpace(pythonExe) ? "python" : pythonExe.Trim();

                if (!await EnsureWorkerReadyLockedAsync(targetPy, scriptPath, targetModel, ct))
                {
                    if (!ct.IsCancellationRequested)
                    {
                        _unavailableUntil = DateTime.UtcNow.AddMinutes(5);
                    }
                    return null;
                }

                var req = new JsonObject
                {
                    ["text"] = text,
                    ["voice"] = string.IsNullOrWhiteSpace(voice) ? "Serena" : voice.Trim(),
                    ["speed"] = Math.Clamp(speed, 0.7, 1.5)
                };

                // Mark written before WriteLineAsync so cancellation mid-write also restarts the worker and avoids stdin desync.
                wroteRequest = true;
                await _process!.StandardInput.WriteLineAsync(req.ToJsonString().AsMemory(), ct);
                await _process.StandardInput.FlushAsync(ct);

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));

                string? line = await _process.StandardOutput.ReadLineAsync(timeoutCts.Token);
                if (string.IsNullOrWhiteSpace(line))
                {
                    DisposeProcessLocked();
                    return null;
                }

                var resp = JsonNode.Parse(line);
                if (resp?["ok"]?.GetValue<bool>() != true)
                {
                    LastError = resp?["error"]?.GetValue<string>() ?? "Kitten TTS synthesis failed.";
                    return null;
                }

                string? b64 = resp["wav_b64"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(b64)) return null;

                byte[] wavBytes = Convert.FromBase64String(b64);
                return new TtsAudioClip(wavBytes, "wav", [], $"KittenTTS ({voice})");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // If cancelled after writing a line to stdin, reset the worker so the next reply cannot desync.
                if (wroteRequest) DisposeProcessLocked();
                return null;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                DisposeProcessLocked();
                return null;
            }
            finally
            {
                _ioLock.Release();
            }
        }

        private async Task<bool> EnsureWorkerReadyLockedAsync(string pythonExe, string scriptPath, string modelId, CancellationToken ct)
        {
            if (_process != null && !_process.HasExited &&
                string.Equals(_activeModelId, modelId, StringComparison.Ordinal) &&
                string.Equals(_activePythonExe, pythonExe, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            DisposeProcessLocked();

            try
            {
                var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                var psi = new ProcessStartInfo
                {
                    FileName = pythonExe,
                    Arguments = $"\"{scriptPath}\" \"{modelId}\"",
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardInputEncoding = utf8NoBom,
                    StandardOutputEncoding = utf8NoBom
                };

                _process = Process.Start(psi);
                if (_process == null) return false;
                _process.BeginErrorReadLine();

                using var readyCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readyCts.CancelAfter(TimeSpan.FromSeconds(90));

                string? readyLine = await _process.StandardOutput.ReadLineAsync(readyCts.Token);
                if (string.IsNullOrWhiteSpace(readyLine))
                {
                    DisposeProcessLocked();
                    return false;
                }

                var node = JsonNode.Parse(readyLine);
                if (node?["ready"]?.GetValue<bool>() != true)
                {
                    LastError = node?["error"]?.GetValue<string>() ?? "Kitten TTS worker failed to initialize.";
                    DisposeProcessLocked();
                    return false;
                }

                _activeModelId = modelId;
                _activePythonExe = pythonExe;
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                DisposeProcessLocked();
                return false;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                DisposeProcessLocked();
                return false;
            }
        }

        private static string ResolveWorkerScriptPath()
        {
            string baseDir = AppContext.BaseDirectory;
            string candidate1 = Path.Combine(baseDir, "Scripts", "kitten_tts_worker.py");
            if (File.Exists(candidate1)) return candidate1;
            string candidate2 = Path.Combine(Directory.GetCurrentDirectory(), "Scripts", "kitten_tts_worker.py");
            if (File.Exists(candidate2)) return candidate2;
            return "";
        }

        private void DisposeProcessLocked()
        {
            if (_process != null)
            {
                try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
                try { _process.Dispose(); } catch { }
                _process = null;
            }
            _activeModelId = "";
        }

        public void Dispose()
        {
            DisposeProcessLocked();
            _ioLock.Dispose();
        }
    }

    /// <summary>
    /// Zero-dependency Microsoft Edge Neural TTS client via ClientWebSocket + Sec-MS-GEC token.
    /// Captures both MP3 audio and exact WordBoundary timestamps for 0%-CPU lip-sync.
    /// </summary>
    public sealed class EdgeTtsProvider
    {
        private const string TrustedClientToken = "6A5AA1D4EAFF4E9FB37E23D68491D6F4";
        private const string ChromiumFullVersion = "143.0.3650.75";
        private const string SecMsGecVersion = "1-" + ChromiumFullVersion;
        private const string WebSocketBaseUrl = "wss://speech.platform.bing.com/consumer/speech/synthesize/readaloud/edge/v1";
        private const string VoiceListUrl = "https://speech.platform.bing.com/consumer/speech/synthesize/readaloud/voices/list?trustedclienttoken=" + TrustedClientToken;

        public string LastError { get; private set; } = "";

        public static string GenerateSecMsGecToken(DateTime? utcNowOverride = null)
        {
            DateTime utcNow = utcNowOverride ?? DateTime.UtcNow;
            // Windows file-time epoch (1601-01-01) in seconds, rounded down to 5-minute (300s) window, converted to 100ns ticks
            long unixSeconds = new DateTimeOffset(utcNow).ToUnixTimeSeconds();
            long winSeconds = unixSeconds + 11644473600L;
            winSeconds -= winSeconds % 300;
            long winTicks = winSeconds * 10_000_000L;

            string toHash = $"{winTicks}{TrustedClientToken}";
            byte[] hash = SHA256.HashData(Encoding.ASCII.GetBytes(toHash));
            return Convert.ToHexString(hash);
        }

        public static string ResolveVoiceName(string configuredVoice, string text)
        {
            string v = (configuredVoice ?? "").Trim();
            if (string.IsNullOrEmpty(v) || v.Equals("Auto", StringComparison.OrdinalIgnoreCase))
            {
                return TtsSentenceChunker.LooksLikeSwedish(text)
                    ? "sv-SE-SofieNeural"
                    : "en-US-AvaMultilingualNeural";
            }
            return v;
        }

        public static string ResolveSsmlLang(string voiceName)
        {
            if (string.IsNullOrWhiteSpace(voiceName)) return "en-US";
            string[] parts = voiceName.Trim().Split('-');
            if (parts.Length >= 2 && parts[0].Length >= 2 && parts[1].Length >= 2)
            {
                return $"{parts[0]}-{parts[1]}";
            }
            return "en-US";
        }

        public static string BuildSsml(string text, string voiceName, string rate = "+0%", string pitch = "+0Hz")
        {
            string safeRate = string.IsNullOrWhiteSpace(rate) ? "+0%" : rate.Trim();
            string safePitch = string.IsNullOrWhiteSpace(pitch) ? "+0Hz" : pitch.Trim();
            string xmlLang = ResolveSsmlLang(voiceName);
            string escaped = WebUtility.HtmlEncode(text ?? "");
            return $"<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='{xmlLang}'>" +
                   $"<voice name='{voiceName}'><prosody pitch='{safePitch}' rate='{safeRate}' volume='+0%'>{escaped}</prosody></voice></speak>";
        }

        public async Task<TtsAudioClip?> SynthesizeAsync(
            string text,
            string voiceSetting = "en-US-AvaMultilingualNeural",
            string rate = "+0%",
            string pitch = "+0Hz",
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;

            string voiceName = ResolveVoiceName(voiceSetting, text);
            string connId = Guid.NewGuid().ToString("N");
            string secMsGec = GenerateSecMsGecToken();
            string wsUrl = $"{WebSocketBaseUrl}?TrustedClientToken={TrustedClientToken}&Sec-MS-GEC={secMsGec}&Sec-MS-GEC-Version={SecMsGecVersion}&ConnectionId={connId}";

            try
            {
                using var ws = new ClientWebSocket();
                ws.Options.SetRequestHeader("Pragma", "no-cache");
                ws.Options.SetRequestHeader("Cache-Control", "no-cache");
                ws.Options.SetRequestHeader("Origin", "chrome-extension://jdiccldimpdaibmpdkjnbmckianbfold");
                ws.Options.SetRequestHeader("User-Agent", $"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{ChromiumFullVersion} Safari/537.36 Edg/{ChromiumFullVersion}");

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(12));

                await ws.ConnectAsync(new Uri(wsUrl), timeoutCts.Token);

                string ts = DateTime.UtcNow.ToString("ddd MMM dd yyyy HH:mm:ss 'GMT+0000 (Coordinated Universal Time)'", CultureInfo.InvariantCulture);
                string configMsg =
                    $"X-Timestamp:{ts}\r\n" +
                    "Content-Type:application/json; charset=utf-8\r\n" +
                    "Path:speech.config\r\n\r\n" +
                    "{\"context\":{\"synthesis\":{\"audio\":{\"metadataoptions\":{\"sentenceBoundaryEnabled\":\"false\",\"wordBoundaryEnabled\":\"true\"}," +
                    "\"outputFormat\":\"audio-24khz-48kbitrate-mono-mp3\"}}}}";

                await ws.SendAsync(Encoding.UTF8.GetBytes(configMsg), WebSocketMessageType.Text, true, timeoutCts.Token);

                string reqId = Guid.NewGuid().ToString("N");
                string ssml = BuildSsml(text, voiceName, rate, pitch);
                string ssmlMsg =
                    $"X-RequestId:{reqId}\r\n" +
                    "Content-Type:application/ssml+xml\r\n" +
                    $"X-Timestamp:{ts}Z\r\n" +
                    "Path:ssml\r\n\r\n" +
                    ssml;

                await ws.SendAsync(Encoding.UTF8.GetBytes(ssmlMsg), WebSocketMessageType.Text, true, timeoutCts.Token);

                using var mp3Stream = new MemoryStream();
                var timings = new List<WordTiming>();
                var recvBuf = new byte[16384];

                while (ws.State == WebSocketState.Open && !timeoutCts.Token.IsCancellationRequested)
                {
                    using var msgStream = new MemoryStream();
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await ws.ReceiveAsync(recvBuf, timeoutCts.Token);
                        if (result.MessageType == WebSocketMessageType.Close) break;
                        msgStream.Write(recvBuf, 0, result.Count);
                    }
                    while (!result.EndOfMessage);

                    if (result.MessageType == WebSocketMessageType.Close) break;

                    byte[] frame = msgStream.ToArray();
                    if (result.MessageType == WebSocketMessageType.Binary && frame.Length >= 2)
                    {
                        int headerLen = (frame[0] << 8) | frame[1];
                        int audioOffset = 2 + headerLen;
                        if (audioOffset < frame.Length)
                        {
                            mp3Stream.Write(frame, audioOffset, frame.Length - audioOffset);
                        }
                    }
                    else if (result.MessageType == WebSocketMessageType.Text)
                    {
                        string textMsg = Encoding.UTF8.GetString(frame);
                        if (textMsg.Contains("Path:audio.metadata", StringComparison.OrdinalIgnoreCase))
                        {
                            ParseWordBoundaries(textMsg, timings);
                        }
                        if (textMsg.Contains("Path:turn.end", StringComparison.OrdinalIgnoreCase))
                        {
                            break;
                        }
                    }
                }

                byte[] mp3Bytes = mp3Stream.ToArray();
                if (mp3Bytes.Length == 0)
                {
                    LastError = "Edge TTS returned empty audio.";
                    return null;
                }

                return new TtsAudioClip(mp3Bytes, "mp3", timings, $"Edge Neural ({voiceName})");
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return null;
            }
        }

        public static void ParseWordBoundaries(string textMessage, List<WordTiming> output)
        {
            int bodyIdx = textMessage.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (bodyIdx < 0) return;

            string jsonPart = textMessage[(bodyIdx + 4)..].Trim();
            try
            {
                var root = JsonNode.Parse(jsonPart);
                if (root?["Metadata"] is not JsonArray arr) return;
                foreach (var item in arr)
                {
                    if (!string.Equals(item?["Type"]?.GetValue<string>(), "WordBoundary", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var data = item?["Data"];
                    double offsetMs = (data?["Offset"]?.GetValue<double>() ?? 0) / 10_000.0;
                    double durMs = (data?["Duration"]?.GetValue<double>() ?? 0) / 10_000.0;
                    if (durMs > 0)
                    {
                        output.Add(new WordTiming(offsetMs, durMs));
                    }
                }
            }
            catch { }
        }

        public static async Task<List<EdgeVoiceInfo>> FetchAvailableVoicesAsync(HttpClient? httpClient = null, CancellationToken ct = default)
        {
            var list = new List<EdgeVoiceInfo>();
            try
            {
                var http = httpClient ?? AiMemoryStorage.SharedHttpClient;
                using var resp = await http.GetAsync(VoiceListUrl, ct);
                if (!resp.IsSuccessStatusCode) return list;

                var arr = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct)) as JsonArray;
                if (arr == null) return list;

                foreach (var node in arr)
                {
                    string shortName = node?["ShortName"]?.GetValue<string>() ?? "";
                    string locale = node?["Locale"]?.GetValue<string>() ?? "";
                    string gender = node?["Gender"]?.GetValue<string>() ?? "";
                    string friendly = node?["FriendlyName"]?.GetValue<string>() ?? shortName;
                    if (!string.IsNullOrWhiteSpace(shortName))
                    {
                        list.Add(new EdgeVoiceInfo(shortName, locale, gender, friendly));
                    }
                }
            }
            catch { }
            return list;
        }
    }
}
