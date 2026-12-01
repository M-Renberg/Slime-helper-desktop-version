using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SlimeHelper
{
    /// <summary>
    /// Zero-dependency Discord Gateway v10 + REST bridge so the user can chat with their local Slime
    /// from Discord (mobile or desktop). Enforces a strict single-user allowlist (DiscordAllowedUserId).
    /// </summary>
    public sealed class DiscordBridgeService : IDisposable
    {
        private const string GatewayUrl = "wss://gateway.discord.gg/?v=10&encoding=json";
        // GUILD_MESSAGES (512) | DIRECT_MESSAGES (4096) | MESSAGE_CONTENT (32768)
        private const int GatewayIntents = 512 | 4096 | 32768;

        private readonly HttpClient _httpClient;
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private string _botUserId = "";
        private int? _lastSequence;

        public bool IsRunning => _loopTask != null && !_loopTask.IsCompleted;

        public DiscordBridgeService(HttpClient? httpClient = null)
        {
            if (httpClient != null)
            {
                _httpClient = httpClient;
            }
            else
            {
                _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SlimeHelper", "4.0"));
            }
        }

        public static string? ResolveToken(string? configuredToken)
        {
            if (!string.IsNullOrWhiteSpace(configuredToken) &&
                configuredToken != "Enter your Key here!")
            {
                return configuredToken.Trim();
            }

            string? envToken = Environment.GetEnvironmentVariable("DISCORD_BOT_TOKEN");
            return !string.IsNullOrWhiteSpace(envToken) ? envToken.Trim() : null;
        }

        public void Start(
            string botToken,
            string allowedUserId,
            Func<string, string, Task<string>> onAuthorizedMessageAsync,
            Action<string>? onStatus = null)
        {
            Stop();

            string? token = ResolveToken(botToken);
            if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(allowedUserId))
            {
                onStatus?.Invoke("Discord bridge requires both a bot token and an allowed Discord User ID.");
                return;
            }

            string trimmedUserId = allowedUserId.Trim();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            _loopTask = Task.Run(async () =>
            {
                int retryDelaySec = 5;
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        await RunGatewaySessionAsync(token, trimmedUserId, onAuthorizedMessageAsync, onStatus, ct);
                        retryDelaySec = 5;
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"Discord bridge error: {ex.Message}");
                        onStatus?.Invoke($"Discord bridge reconnecting in {retryDelaySec}s...");
                        try { await Task.Delay(TimeSpan.FromSeconds(retryDelaySec), ct); }
                        catch (OperationCanceledException) { break; }
                        retryDelaySec = Math.Min(retryDelaySec * 2, 30);
                    }
                }
            }, ct);
        }

        public void Stop()
        {
            try { _cts?.Cancel(); } catch { }
            try { _cts?.Dispose(); } catch { }
            _cts = null;
            _loopTask = null;
        }

        private async Task RunGatewaySessionAsync(
            string token,
            string allowedUserId,
            Func<string, string, Task<string>> onAuthorizedMessageAsync,
            Action<string>? onStatus,
            CancellationToken ct)
        {
            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri(GatewayUrl), ct);

            using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task? heartbeatTask = null;

            try
            {
                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    string? raw = await ReceiveTextMessageAsync(ws, ct);
                    if (raw == null) break;

                    JsonNode? payload;
                    try { payload = JsonNode.Parse(raw); }
                    catch { continue; }
                    if (payload == null) continue;

                    int op = payload["op"]?.GetValue<int>() ?? -1;
                    if (payload["s"] is JsonValue seqVal && seqVal.TryGetValue<int>(out int seq))
                    {
                        _lastSequence = seq;
                    }

                    if (op == 10) // Hello
                    {
                        int intervalMs = payload["d"]?["heartbeat_interval"]?.GetValue<int>() ?? 41250;
                        heartbeatTask = RunHeartbeatLoopAsync(ws, intervalMs, heartbeatCts.Token);
                        await SendIdentifyAsync(ws, token, ct);
                    }
                    else if (op == 1) // Heartbeat requested
                    {
                        await SendHeartbeatAsync(ws, ct);
                    }
                    else if (op == 7 || op == 9) // Reconnect / Invalid Session
                    {
                        break;
                    }
                    else if (op == 0) // Dispatch
                    {
                        string eventType = payload["t"]?.GetValue<string>() ?? "";
                        var data = payload["d"];
                        if (eventType == "READY")
                        {
                            _botUserId = data?["user"]?["id"]?.GetValue<string>() ?? "";
                            string botName = data?["user"]?["username"]?.GetValue<string>() ?? "Slime";
                            onStatus?.Invoke($"Discord bridge connected as @{botName}.");
                        }
                        else if (eventType == "MESSAGE_CREATE" && data != null)
                        {
                            _ = HandleIncomingMessageAsync(data, token, allowedUserId, onAuthorizedMessageAsync);
                        }
                    }
                }
            }
            finally
            {
                heartbeatCts.Cancel();
                if (heartbeatTask != null)
                {
                    try { await heartbeatTask; } catch { }
                }
            }
        }

        private async Task HandleIncomingMessageAsync(
            JsonNode data,
            string token,
            string allowedUserId,
            Func<string, string, Task<string>> onAuthorizedMessageAsync)
        {
            try
            {
                var author = data["author"];
                if (author == null) return;
                if (author["bot"]?.GetValue<bool>() == true) return;

                string authorId = author["id"]?.GetValue<string>() ?? "";
                if (!string.Equals(authorId, allowedUserId, StringComparison.Ordinal))
                {
                    // Strict allowlist: silently ignore unauthorized users
                    return;
                }

                string channelId = data["channel_id"]?.GetValue<string>() ?? "";
                string content = data["content"]?.GetValue<string>() ?? "";
                bool isGuildMessage = data["guild_id"] != null;

                if (string.IsNullOrWhiteSpace(channelId) || string.IsNullOrWhiteSpace(content)) return;

                if (isGuildMessage)
                {
                    // In servers, only respond when explicitly mentioned
                    if (string.IsNullOrEmpty(_botUserId) ||
                        (!content.Contains($"<@{_botUserId}>") && !content.Contains($"<@!{_botUserId}>")))
                    {
                        return;
                    }
                    content = Regex.Replace(content, $@"<@!?{Regex.Escape(_botUserId)}>", "").Trim();
                    if (string.IsNullOrWhiteSpace(content)) return;
                }

                await TriggerTypingAsync(channelId, token);
                string reply = await onAuthorizedMessageAsync(channelId, content);
                if (!string.IsNullOrWhiteSpace(reply))
                {
                    await SendChannelMessageAsync(channelId, reply, token);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Discord message handling error: {ex.Message}");
            }
        }

        private async Task TriggerTypingAsync(string channelId, string token)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, $"https://discord.com/api/v10/channels/{channelId}/typing");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bot", token);
                using var _ = await _httpClient.SendAsync(req);
            }
            catch { }
        }

        public async Task SendChannelMessageAsync(string channelId, string text, string token)
        {
            foreach (string chunk in SplitIntoDiscordChunks(text, 1900))
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, $"https://discord.com/api/v10/channels/{channelId}/messages");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bot", token);
                req.Content = new StringContent(
                    JsonSerializer.Serialize(new { content = chunk }),
                    Encoding.UTF8,
                    "application/json");
                using var _ = await _httpClient.SendAsync(req);
            }
        }

        private static IEnumerable<string> SplitIntoDiscordChunks(string text, int maxLen)
        {
            string remaining = text.Trim();
            while (remaining.Length > maxLen)
            {
                int splitAt = remaining.LastIndexOf('\n', maxLen);
                if (splitAt < maxLen / 2) splitAt = maxLen;
                yield return remaining[..splitAt].TrimEnd();
                remaining = remaining[splitAt..].TrimStart();
            }
            if (!string.IsNullOrEmpty(remaining)) yield return remaining;
        }

        private async Task SendIdentifyAsync(ClientWebSocket ws, string token, CancellationToken ct)
        {
            var identify = new JsonObject
            {
                ["op"] = 2,
                ["d"] = new JsonObject
                {
                    ["token"] = token,
                    ["intents"] = GatewayIntents,
                    ["properties"] = new JsonObject
                    {
                        ["os"] = "windows",
                        ["browser"] = "SlimeHelper",
                        ["device"] = "SlimeHelper"
                    }
                }
            };
            await SendJsonAsync(ws, identify, ct);
        }

        private async Task RunHeartbeatLoopAsync(ClientWebSocket ws, int intervalMs, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                await Task.Delay(Math.Max(5000, intervalMs), ct);
                if (ws.State == WebSocketState.Open)
                {
                    await SendHeartbeatAsync(ws, ct);
                }
            }
        }

        private async Task SendHeartbeatAsync(ClientWebSocket ws, CancellationToken ct)
        {
            var hb = new JsonObject
            {
                ["op"] = 1,
                ["d"] = _lastSequence.HasValue ? JsonValue.Create(_lastSequence.Value) : null
            };
            await SendJsonAsync(ws, hb, ct);
        }

        private async Task SendJsonAsync(ClientWebSocket ws, JsonObject obj, CancellationToken ct)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(obj.ToJsonString());
            await _sendLock.WaitAsync(ct);
            try
            {
                if (ws.State == WebSocketState.Open)
                {
                    await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
                }
            }
            finally
            {
                _sendLock.Release();
            }
        }

        private static async Task<string?> ReceiveTextMessageAsync(ClientWebSocket ws, CancellationToken ct)
        {
            var buffer = new byte[8192];
            using var ms = new MemoryStream();
            while (true)
            {
                var result = await ws.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close) return null;
                ms.Write(buffer, 0, result.Count);
                if (result.EndOfMessage) break;
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        public void Dispose()
        {
            Stop();
            _httpClient.Dispose();
            _sendLock.Dispose();
        }
    }
}
