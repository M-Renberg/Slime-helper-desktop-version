using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SlimeHelper
{
    public sealed record McpResourceInfo(
        string ServerName,
        string Uri,
        string Name,
        string Description,
        string MimeType);

    public sealed record McpPromptInfo(
        string ServerName,
        string Name,
        string Description,
        List<string> Arguments);

    /// <summary>
    /// Lightweight, zero-dependency Model Context Protocol (MCP) 2.0 client supporting:
    /// - Local stdio JSON-RPC 2.0 servers with per-server Environment variable injection
    /// - Remote Streamable HTTP (JSON + SSE) servers with Mcp-Session-Id and custom headers
    /// - Tools (tools/list, tools/call), Resources (resources/list, resources/read), and Prompts (prompts/list, prompts/get)
    /// </summary>
    public sealed class McpClientService : IDisposable
    {
        private const string ReadResourceSyntheticToolSuffix = "read_resource";

        private sealed class McpSessionExpiredException : Exception
        {
            public McpSessionExpiredException(string message) : base(message) { }
        }

        private sealed class McpServerConnection : IDisposable
        {
            public string SafeName { get; }
            public McpServerConfig Config { get; }
            public string ConfigFingerprint { get; }

            private readonly HttpClient _httpClient;
            private Process? _process;
            private readonly SemaphoreSlim _ioLock = new(1, 1);
            private int _nextId = 1;
            private bool _initialized;
            private string? _httpSessionId;

            public List<AiToolDefinition> CachedTools { get; private set; } = [];
            public List<McpResourceInfo> CachedResources { get; private set; } = [];
            public List<McpPromptInfo> CachedPrompts { get; private set; } = [];
            public Dictionary<string, string> ToolNameMap { get; } = new(StringComparer.OrdinalIgnoreCase);

            public McpServerConnection(string safeName, McpServerConfig config, HttpClient httpClient)
            {
                SafeName = safeName;
                Config = config;
                ConfigFingerprint = ComputeConfigFingerprint(config);
                _httpClient = httpClient;
            }

            public bool IsAlive => Config.IsHttpTransport
                ? _initialized
                : (_process != null && !_process.HasExited);

            public async Task EnsureInitializedAsync(CancellationToken ct)
            {
                await _ioLock.WaitAsync(ct);
                try
                {
                    if (_initialized && IsAlive) return;
                    DisposeProcess();
                    _httpSessionId = null;

                    if (!Config.IsHttpTransport)
                    {
                        StartStdioProcessLocked();
                    }

                    var initParams = new JsonObject
                    {
                        ["protocolVersion"] = "2025-03-26",
                        ["capabilities"] = new JsonObject
                        {
                            ["roots"] = new JsonObject { ["listChanged"] = false }
                        },
                        ["clientInfo"] = new JsonObject
                        {
                            ["name"] = "SlimeHelper",
                            ["version"] = "2.0"
                        }
                    };

                    var initResp = await SendRequestLockedAsync("initialize", initParams, ct);
                    await SendNotificationLockedAsync("notifications/initialized", new JsonObject(), ct);

                    var toolsResp = await SendRequestLockedAsync("tools/list", new JsonObject(), ct);
                    var tools = ParseTools(toolsResp);

                    // Best-effort discovery of MCP resources (only if server supports or responds cleanly)
                    CachedResources = [];
                    if (initResp?["capabilities"]?["resources"] != null)
                    {
                        try
                        {
                            var resResp = await SendRequestLockedAsync("resources/list", new JsonObject(), ct);
                            CachedResources = ParseResources(resResp);
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"[MCP:{Config.Name}] resources/list skipped: {ex.Message}");
                        }
                    }

                    if (CachedResources.Count > 0)
                    {
                        string readToolName = $"mcp__{SafeName}__{ReadResourceSyntheticToolSuffix}";
                        if (!ToolNameMap.ContainsKey(readToolName))
                        {
                            string sampleUris = string.Join(", ", CachedResources.Take(5).Select(r => r.Uri));
                            tools.Add(new AiToolDefinition(
                                readToolName,
                                $"[MCP:{Config.Name}] Read an MCP resource by URI. Available URIs include: {sampleUris}",
                                new Dictionary<string, AiToolParameter>
                                {
                                    ["uri"] = new AiToolParameter("string", "The exact resource URI to read.")
                                },
                                ["uri"]));
                        }
                    }

                    // Best-effort discovery of MCP prompts
                    CachedPrompts = [];
                    if (initResp?["capabilities"]?["prompts"] != null)
                    {
                        try
                        {
                            var promptResp = await SendRequestLockedAsync("prompts/list", new JsonObject(), ct);
                            CachedPrompts = ParsePrompts(promptResp);
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"[MCP:{Config.Name}] prompts/list skipped: {ex.Message}");
                        }
                    }

                    CachedTools = tools;
                    _initialized = true;
                }
                finally
                {
                    _ioLock.Release();
                }
            }

            private void StartStdioProcessLocked()
            {
                string resolvedCommand = ResolveWindowsCommand(Config.Command);
                var psi = new ProcessStartInfo
                {
                    FileName = resolvedCommand,
                    Arguments = Config.Arguments ?? "",
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardInputEncoding = Encoding.UTF8
                };

                if (Config.Env != null)
                {
                    foreach (var kv in Config.Env)
                    {
                        if (!string.IsNullOrWhiteSpace(kv.Key))
                        {
                            psi.Environment[kv.Key.Trim()] = kv.Value ?? "";
                        }
                    }
                }

                _process = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start MCP server '{Config.Name}'.");
                _process.ErrorDataReceived += (_, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data))
                        Debug.WriteLine($"[MCP:{Config.Name} stderr] {e.Data}");
                };
                _process.BeginErrorReadLine();
            }

            public async Task<string> CallToolAsync(string rawToolName, Dictionary<string, string> arguments, CancellationToken ct)
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    await EnsureInitializedAsync(ct);

                    await _ioLock.WaitAsync(ct);
                    try
                    {
                        var argObj = new JsonObject();
                        foreach (var kv in arguments)
                        {
                            argObj[kv.Key] = kv.Value;
                        }

                        var callParams = new JsonObject
                        {
                            ["name"] = rawToolName,
                            ["arguments"] = argObj
                        };

                        var result = await SendRequestLockedAsync("tools/call", callParams, ct);
                        if (result == null) return "(empty MCP response)";

                        var sb = new StringBuilder();
                        if (result["content"] is JsonArray contentArr)
                        {
                            foreach (var item in contentArr)
                            {
                                string? text = item?["text"]?.GetValue<string>();
                                if (!string.IsNullOrEmpty(text)) sb.AppendLine(text);
                            }
                        }

                        string output = sb.Length > 0 ? sb.ToString().Trim() : result.ToJsonString();
                        if (output.Length > 12000) output = output[..12000] + "\n... [truncated]";
                        return output;
                    }
                    catch (McpSessionExpiredException) when (attempt == 0)
                    {
                        continue;
                    }
                    finally
                    {
                        _ioLock.Release();
                    }
                }

                return $"MCP tool '{rawToolName}' failed: session expired.";
            }

            public async Task<string> ReadResourceAsync(string uri, CancellationToken ct)
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    await EnsureInitializedAsync(ct);

                    await _ioLock.WaitAsync(ct);
                    try
                    {
                        var result = await SendRequestLockedAsync("resources/read", new JsonObject { ["uri"] = uri }, ct);
                        if (result == null) return "(empty MCP resource)";

                        var sb = new StringBuilder();
                        if (result["contents"] is JsonArray contentsArr)
                        {
                            foreach (var item in contentsArr)
                            {
                                string? text = item?["text"]?.GetValue<string>();
                                if (!string.IsNullOrEmpty(text))
                                {
                                    sb.AppendLine(text);
                                }
                                else if (item?["blob"]?.GetValue<string>() is string blob && !string.IsNullOrEmpty(blob))
                                {
                                    string mime = item?["mimeType"]?.GetValue<string>() ?? "application/octet-stream";
                                    sb.AppendLine($"[Binary resource ({mime}), {blob.Length} base64 chars]");
                                }
                            }
                        }

                        string output = sb.Length > 0 ? sb.ToString().Trim() : result.ToJsonString();
                        if (output.Length > 12000) output = output[..12000] + "\n... [truncated]";
                        return output;
                    }
                    catch (McpSessionExpiredException) when (attempt == 0)
                    {
                        continue;
                    }
                    finally
                    {
                        _ioLock.Release();
                    }
                }

                return $"MCP resource '{uri}' failed: session expired.";
            }

            public async Task<string> GetPromptAsync(string promptName, Dictionary<string, string>? arguments, CancellationToken ct)
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    await EnsureInitializedAsync(ct);

                    await _ioLock.WaitAsync(ct);
                    try
                    {
                        var reqParams = new JsonObject { ["name"] = promptName };
                        if (arguments != null && arguments.Count > 0)
                        {
                            var argObj = new JsonObject();
                            foreach (var kv in arguments)
                            {
                                argObj[kv.Key] = kv.Value;
                            }
                            reqParams["arguments"] = argObj;
                        }

                        var result = await SendRequestLockedAsync("prompts/get", reqParams, ct);
                        if (result == null) return "";

                        var sb = new StringBuilder();
                        if (result["messages"] is JsonArray msgs)
                        {
                            foreach (var m in msgs)
                            {
                                string? text = m?["content"]?["text"]?.GetValue<string>()
                                    ?? m?["content"]?.GetValue<string>();
                                if (!string.IsNullOrEmpty(text))
                                {
                                    sb.AppendLine(text);
                                }
                            }
                        }

                        return sb.Length > 0 ? sb.ToString().Trim() : result.ToJsonString();
                    }
                    catch (McpSessionExpiredException) when (attempt == 0)
                    {
                        continue;
                    }
                    finally
                    {
                        _ioLock.Release();
                    }
                }

                return "";
            }

            private List<AiToolDefinition> ParseTools(JsonNode? response)
            {
                var defs = new List<AiToolDefinition>();
                ToolNameMap.Clear();

                if (response?["tools"] is not JsonArray arr) return defs;

                foreach (var node in arr)
                {
                    string rawName = node?["name"]?.GetValue<string>() ?? "";
                    if (string.IsNullOrWhiteSpace(rawName)) continue;

                    string desc = node?["description"]?.GetValue<string>() ?? $"MCP tool {rawName} from {Config.Name}";
                    string safeTool = SanitizeIdentifier(rawName);
                    string fullName = $"mcp__{SafeName}__{safeTool}";
                    ToolNameMap[fullName] = rawName;

                    var props = new Dictionary<string, AiToolParameter>();
                    var required = new List<string>();

                    if (node?["inputSchema"] is JsonObject schema)
                    {
                        if (schema["properties"] is JsonObject propObj)
                        {
                            foreach (var kv in propObj)
                            {
                                string pType = kv.Value?["type"]?.GetValue<string>() ?? "string";
                                string pDesc = kv.Value?["description"]?.GetValue<string>() ?? kv.Key;
                                props[kv.Key] = new AiToolParameter(pType, pDesc);
                            }
                        }
                        if (schema["required"] is JsonArray reqArr)
                        {
                            foreach (var r in reqArr)
                            {
                                string? reqName = r?.GetValue<string>();
                                if (!string.IsNullOrWhiteSpace(reqName)) required.Add(reqName);
                            }
                        }
                    }

                    defs.Add(new AiToolDefinition(fullName, $"[MCP:{Config.Name}] {desc}", props, required));
                }

                return defs;
            }

            private List<McpResourceInfo> ParseResources(JsonNode? response)
            {
                var list = new List<McpResourceInfo>();
                if (response?["resources"] is not JsonArray arr) return list;

                foreach (var node in arr)
                {
                    string uri = node?["uri"]?.GetValue<string>() ?? "";
                    if (string.IsNullOrWhiteSpace(uri)) continue;
                    string name = node?["name"]?.GetValue<string>() ?? uri;
                    string desc = node?["description"]?.GetValue<string>() ?? "";
                    string mime = node?["mimeType"]?.GetValue<string>() ?? "";
                    list.Add(new McpResourceInfo(Config.Name, uri, name, desc, mime));
                }

                return list;
            }

            private List<McpPromptInfo> ParsePrompts(JsonNode? response)
            {
                var list = new List<McpPromptInfo>();
                if (response?["prompts"] is not JsonArray arr) return list;

                foreach (var node in arr)
                {
                    string name = node?["name"]?.GetValue<string>() ?? "";
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    string desc = node?["description"]?.GetValue<string>() ?? "";
                    var args = new List<string>();
                    if (node?["arguments"] is JsonArray argArr)
                    {
                        foreach (var a in argArr)
                        {
                            string? aName = a?["name"]?.GetValue<string>();
                            if (!string.IsNullOrWhiteSpace(aName)) args.Add(aName);
                        }
                    }
                    list.Add(new McpPromptInfo(Config.Name, name, desc, args));
                }

                return list;
            }

            private Task<JsonNode?> SendRequestLockedAsync(string method, JsonObject parameters, CancellationToken ct) =>
                Config.IsHttpTransport
                    ? SendHttpRequestLockedAsync(method, parameters, ct)
                    : SendStdioRequestLockedAsync(method, parameters, ct);

            private Task SendNotificationLockedAsync(string method, JsonObject parameters, CancellationToken ct) =>
                Config.IsHttpTransport
                    ? SendHttpNotificationLockedAsync(method, parameters, ct)
                    : SendStdioNotificationLockedAsync(method, parameters, ct);

            private async Task<JsonNode?> SendHttpRequestLockedAsync(string method, JsonObject parameters, CancellationToken ct)
            {
                if (string.IsNullOrWhiteSpace(Config.Url))
                    throw new InvalidOperationException($"MCP HTTP server '{Config.Name}' has no URL configured.");

                int id = Interlocked.Increment(ref _nextId);
                var reqPayload = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id,
                    ["method"] = method,
                    ["params"] = parameters
                };

                using var httpReq = BuildHttpRequestMessage(reqPayload.ToJsonString());
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(25));

                using var resp = await _httpClient.SendAsync(httpReq, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
                CaptureHttpSessionId(resp);

                string body = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound && !string.IsNullOrEmpty(_httpSessionId))
                {
                    // Per MCP Streamable HTTP spec, HTTP 404 indicates an expired/unknown session; reset for re-initialization.
                    _initialized = false;
                    _httpSessionId = null;
                    throw new McpSessionExpiredException($"MCP HTTP session for '{Config.Name}' expired (404).");
                }
                if (!resp.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException($"MCP HTTP server '{Config.Name}' returned {(int)resp.StatusCode}: {body}");
                }

                string mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";
                JsonNode? parsed = mediaType.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase)
                    ? ParseSseJsonRpcResponse(body, id)
                    : ParseSingleJsonRpcResponse(body);

                if (parsed == null)
                    throw new InvalidOperationException($"MCP HTTP server '{Config.Name}' returned an unreadable response for '{method}'.");

                if (parsed["error"] is JsonNode errNode)
                {
                    string errMsg = errNode["message"]?.GetValue<string>() ?? errNode.ToJsonString();
                    throw new InvalidOperationException($"MCP error from '{Config.Name}': {errMsg}");
                }

                return parsed["result"];
            }

            private async Task SendHttpNotificationLockedAsync(string method, JsonObject parameters, CancellationToken ct)
            {
                if (string.IsNullOrWhiteSpace(Config.Url)) return;

                var notifPayload = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["method"] = method,
                    ["params"] = parameters
                };

                using var httpReq = BuildHttpRequestMessage(notifPayload.ToJsonString());
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

                try
                {
                    using var resp = await _httpClient.SendAsync(httpReq, timeoutCts.Token);
                    CaptureHttpSessionId(resp);
                }
                catch { }
            }

            private HttpRequestMessage BuildHttpRequestMessage(string jsonBody)
            {
                if (!IsValidHttpUrl(Config.Url))
                    throw new InvalidOperationException($"MCP HTTP server '{Config.Name}' has an invalid URL: '{Config.Url}'.");

                var req = new HttpRequestMessage(HttpMethod.Post, Config.Url)
                {
                    Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
                };
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

                if (!string.IsNullOrWhiteSpace(_httpSessionId))
                {
                    req.Headers.TryAddWithoutValidation("Mcp-Session-Id", _httpSessionId);
                }

                if (Config.Headers != null)
                {
                    foreach (var kv in Config.Headers)
                    {
                        if (!string.IsNullOrWhiteSpace(kv.Key))
                        {
                            req.Headers.TryAddWithoutValidation(kv.Key.Trim(), kv.Value ?? "");
                        }
                    }
                }

                return req;
            }

            private void CaptureHttpSessionId(HttpResponseMessage resp)
            {
                if (resp.Headers.TryGetValues("Mcp-Session-Id", out var values))
                {
                    string? sid = values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
                    if (!string.IsNullOrWhiteSpace(sid))
                    {
                        _httpSessionId = sid.Trim();
                    }
                }
            }

            private async Task<JsonNode?> SendStdioRequestLockedAsync(string method, JsonObject parameters, CancellationToken ct)
            {
                if (_process == null || _process.HasExited)
                    throw new InvalidOperationException($"MCP server '{Config.Name}' is not running.");

                int id = Interlocked.Increment(ref _nextId);
                var req = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id,
                    ["method"] = method,
                    ["params"] = parameters
                };

                await _process.StandardInput.WriteLineAsync(req.ToJsonString().AsMemory(), ct);
                await _process.StandardInput.FlushAsync(ct);

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(25));

                while (!timeoutCts.Token.IsCancellationRequested)
                {
                    string? line = await _process.StandardOutput.ReadLineAsync(timeoutCts.Token);
                    if (line == null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    JsonNode? parsed;
                    try { parsed = JsonNode.Parse(line); }
                    catch { continue; }

                    if (parsed?["id"]?.GetValue<int?>() != id) continue;

                    if (parsed["error"] is JsonNode errNode)
                    {
                        string errMsg = errNode["message"]?.GetValue<string>() ?? errNode.ToJsonString();
                        throw new InvalidOperationException($"MCP error from '{Config.Name}': {errMsg}");
                    }

                    return parsed["result"];
                }

                throw new TimeoutException($"MCP server '{Config.Name}' timed out waiting for response to '{method}'.");
            }

            private async Task SendStdioNotificationLockedAsync(string method, JsonObject parameters, CancellationToken ct)
            {
                if (_process == null || _process.HasExited) return;
                var notif = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["method"] = method,
                    ["params"] = parameters
                };
                await _process.StandardInput.WriteLineAsync(notif.ToJsonString().AsMemory(), ct);
                await _process.StandardInput.FlushAsync(ct);
            }

            private static string ResolveWindowsCommand(string command)
            {
                string trimmed = (command ?? "").Trim();
                if (OperatingSystem.IsWindows())
                {
                    if (trimmed.Equals("npx", StringComparison.OrdinalIgnoreCase)) return "npx.cmd";
                    if (trimmed.Equals("npm", StringComparison.OrdinalIgnoreCase)) return "npm.cmd";
                    if (trimmed.Equals("pnpm", StringComparison.OrdinalIgnoreCase)) return "pnpm.cmd";
                    if (trimmed.Equals("yarn", StringComparison.OrdinalIgnoreCase)) return "yarn.cmd";
                }
                return trimmed;
            }

            private void DisposeProcess()
            {
                _initialized = false;
                if (_process != null)
                {
                    try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
                    try { _process.Dispose(); } catch { }
                    _process = null;
                }
            }

            public void Dispose()
            {
                DisposeProcess();
                _ioLock.Dispose();
            }
        }

        private readonly HttpClient _httpClient;
        private readonly bool _ownsHttpClient;
        private readonly ConcurrentDictionary<string, McpServerConnection> _connections = new(StringComparer.OrdinalIgnoreCase);

        public McpClientService(HttpClient? httpClient = null)
        {
            if (httpClient != null)
            {
                _httpClient = httpClient;
                _ownsHttpClient = false;
            }
            else
            {
                _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                _ownsHttpClient = true;
            }
        }

        public static bool IsMcpToolName(string? toolName) =>
            !string.IsNullOrWhiteSpace(toolName) && toolName.StartsWith("mcp__", StringComparison.OrdinalIgnoreCase);

        public static bool IsValidHttpUrl(string? url) =>
            !string.IsNullOrWhiteSpace(url) &&
            Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        public static JsonNode? ParseSingleJsonRpcResponse(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            try { return JsonNode.Parse(body); }
            catch { return null; }
        }

        /// <summary>
        /// Parses an MCP Streamable HTTP Server-Sent Events (text/event-stream) body and returns
        /// the JSON-RPC response object matching <paramref name="expectedId"/> (or the last valid JSON-RPC payload).
        /// </summary>
        public static JsonNode? ParseSseJsonRpcResponse(string sseBody, int expectedId)
        {
            if (string.IsNullOrWhiteSpace(sseBody)) return null;

            JsonNode? fallback = null;
            var eventData = new StringBuilder();

            void FlushEvent(ref JsonNode? match)
            {
                if (eventData.Length == 0) return;
                string payload = eventData.ToString().Trim();
                eventData.Clear();
                if (string.IsNullOrWhiteSpace(payload) || payload == "[DONE]") return;

                try
                {
                    var node = JsonNode.Parse(payload);
                    if (node == null) return;
                    fallback = node;
                    if (node["id"]?.GetValue<int?>() == expectedId)
                    {
                        match = node;
                    }
                }
                catch { }
            }

            JsonNode? matched = null;
            foreach (string rawLine in sseBody.Split('\n'))
            {
                string line = rawLine.TrimEnd('\r');
                if (string.IsNullOrEmpty(line))
                {
                    FlushEvent(ref matched);
                    if (matched != null) return matched;
                    continue;
                }

                if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    string chunk = line.Length > 5 ? line[5..].TrimStart() : "";
                    eventData.AppendLine(chunk);
                }
            }

            FlushEvent(ref matched);
            return matched ?? fallback;
        }

        private static bool IsServerConfigured(McpServerConfig cfg) =>
            cfg.Enabled &&
            !string.IsNullOrWhiteSpace(cfg.Name) &&
            (cfg.IsHttpTransport ? IsValidHttpUrl(cfg.Url) : !string.IsNullOrWhiteSpace(cfg.Command));

        private static string ComputeConfigFingerprint(McpServerConfig cfg)
        {
            var sb = new StringBuilder();
            sb.Append(cfg.Transport).Append('|')
              .Append(cfg.Command).Append('|')
              .Append(cfg.Arguments).Append('|')
              .Append(cfg.Url).Append('|');

            if (cfg.Env != null)
            {
                foreach (var kv in cfg.Env.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                    sb.Append("E:").Append(kv.Key).Append('=').Append(kv.Value).Append(';');
            }
            if (cfg.Headers != null)
            {
                foreach (var kv in cfg.Headers.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                    sb.Append("H:").Append(kv.Key).Append('=').Append(kv.Value).Append(';');
            }
            return sb.ToString();
        }

        private McpServerConnection GetOrRefreshConnection(McpServerConfig cfg)
        {
            string safeName = SanitizeIdentifier(cfg.Name);
            string fingerprint = ComputeConfigFingerprint(cfg);

            if (_connections.TryGetValue(safeName, out var existing))
            {
                if (string.Equals(existing.ConfigFingerprint, fingerprint, StringComparison.Ordinal))
                {
                    return existing;
                }

                if (_connections.TryRemove(safeName, out var stale))
                {
                    stale.Dispose();
                }
            }

            var created = new McpServerConnection(safeName, cfg, _httpClient);
            _connections[safeName] = created;
            return created;
        }

        public async Task<List<AiToolDefinition>> GetToolsAsync(IReadOnlyList<McpServerConfig>? servers, CancellationToken ct = default)
        {
            var allTools = new List<AiToolDefinition>();
            if (servers == null || servers.Count == 0) return allTools;

            foreach (var cfg in servers.Where(IsServerConfigured))
            {
                var conn = GetOrRefreshConnection(cfg);
                try
                {
                    await conn.EnsureInitializedAsync(ct);
                    allTools.AddRange(conn.CachedTools);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"MCP server '{cfg.Name}' unavailable: {ex.Message}");
                }
            }

            return allTools;
        }

        public async Task<List<McpResourceInfo>> ListResourcesAsync(IReadOnlyList<McpServerConfig>? servers, CancellationToken ct = default)
        {
            var all = new List<McpResourceInfo>();
            if (servers == null || servers.Count == 0) return all;

            foreach (var cfg in servers.Where(IsServerConfigured))
            {
                var conn = GetOrRefreshConnection(cfg);
                try
                {
                    await conn.EnsureInitializedAsync(ct);
                    all.AddRange(conn.CachedResources);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"MCP server '{cfg.Name}' resources unavailable: {ex.Message}");
                }
            }

            return all;
        }

        public async Task<List<McpPromptInfo>> ListPromptsAsync(IReadOnlyList<McpServerConfig>? servers, CancellationToken ct = default)
        {
            var all = new List<McpPromptInfo>();
            if (servers == null || servers.Count == 0) return all;

            foreach (var cfg in servers.Where(IsServerConfigured))
            {
                var conn = GetOrRefreshConnection(cfg);
                try
                {
                    await conn.EnsureInitializedAsync(ct);
                    all.AddRange(conn.CachedPrompts);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"MCP server '{cfg.Name}' prompts unavailable: {ex.Message}");
                }
            }

            return all;
        }

        public async Task<string> ReadResourceAsync(string serverName, string uri, CancellationToken ct = default)
        {
            string safeServer = SanitizeIdentifier(serverName);
            if (!_connections.TryGetValue(safeServer, out var conn))
                return $"MCP server '{serverName}' is not connected.";

            try
            {
                return await conn.ReadResourceAsync(uri, ct);
            }
            catch (Exception ex)
            {
                return $"MCP resource '{uri}' failed: {ex.Message}";
            }
        }

        public async Task<string> GetPromptAsync(
            IReadOnlyList<McpServerConfig>? servers,
            string serverName,
            string promptName,
            Dictionary<string, string>? arguments = null,
            CancellationToken ct = default)
        {
            string safeServer = SanitizeIdentifier(serverName);
            if (!_connections.TryGetValue(safeServer, out var conn))
            {
                var match = servers?.FirstOrDefault(s => IsServerConfigured(s) &&
                    string.Equals(SanitizeIdentifier(s.Name), safeServer, StringComparison.OrdinalIgnoreCase));
                if (match == null)
                    return $"MCP server '{serverName}' is not configured.";

                conn = GetOrRefreshConnection(match);
            }

            try
            {
                return await conn.GetPromptAsync(promptName, arguments, ct);
            }
            catch (Exception ex)
            {
                return $"MCP prompt '{promptName}' failed: {ex.Message}";
            }
        }

        public async Task<string> CallToolAsync(string fullToolName, Dictionary<string, string> arguments, CancellationToken ct = default)
        {
            if (!IsMcpToolName(fullToolName))
                return $"Invalid MCP tool name '{fullToolName}'.";

            var parts = fullToolName.Split("__", 3, StringSplitOptions.None);
            if (parts.Length < 3)
                return $"Malformed MCP tool name '{fullToolName}'.";

            string safeServer = parts[1];
            if (!_connections.TryGetValue(safeServer, out var conn))
                return $"MCP server '{safeServer}' is not connected.";

            if (string.Equals(parts[2], ReadResourceSyntheticToolSuffix, StringComparison.OrdinalIgnoreCase) &&
                !conn.ToolNameMap.ContainsKey(fullToolName))
            {
                string uri = arguments.TryGetValue("uri", out var u) ? u : "";
                if (string.IsNullOrWhiteSpace(uri)) return "Missing required 'uri' argument for MCP resource read.";
                return await ReadResourceAsync(safeServer, uri, ct);
            }

            string rawToolName = conn.ToolNameMap.TryGetValue(fullToolName, out var mapped) ? mapped : parts[2];
            try
            {
                return await conn.CallToolAsync(rawToolName, arguments, ct);
            }
            catch (Exception ex)
            {
                return $"MCP tool '{fullToolName}' failed: {ex.Message}";
            }
        }

        private static string SanitizeIdentifier(string input)
        {
            string s = Regex.Replace((input ?? "").Trim().ToLowerInvariant(), @"[^a-z0-9_]+", "_").Trim('_');
            return string.IsNullOrEmpty(s) ? "tool" : s;
        }

        public void Dispose()
        {
            foreach (var kv in _connections)
            {
                kv.Value.Dispose();
            }
            _connections.Clear();
            if (_ownsHttpClient)
            {
                _httpClient.Dispose();
            }
        }
    }
}
