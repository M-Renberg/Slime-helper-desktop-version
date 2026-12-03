using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SlimeHelper
{
    /// <summary>
    /// Lightweight, zero-dependency stdio JSON-RPC 2.0 Model Context Protocol (MCP) client.
    /// Discovers external tools from configured MCP servers and exposes them as native AiToolDefinitions
    /// named <c>mcp__&lt;server&gt;__&lt;tool&gt;</c>.
    /// </summary>
    public sealed class McpClientService : IDisposable
    {
        private sealed class McpServerConnection : IDisposable
        {
            public string SafeName { get; }
            public McpServerConfig Config { get; }
            private Process? _process;
            private readonly SemaphoreSlim _ioLock = new(1, 1);
            private int _nextId = 1;
            private bool _initialized;
            public List<AiToolDefinition> CachedTools { get; private set; } = [];
            public Dictionary<string, string> ToolNameMap { get; } = new(StringComparer.OrdinalIgnoreCase);

            public McpServerConnection(string safeName, McpServerConfig config)
            {
                SafeName = safeName;
                Config = config;
            }

            public bool IsAlive => _process != null && !_process.HasExited;

            public async Task EnsureInitializedAsync(CancellationToken ct)
            {
                await _ioLock.WaitAsync(ct);
                try
                {
                    if (_initialized && IsAlive) return;
                    DisposeProcess();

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

                    _process = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start MCP server '{Config.Name}'.");
                    _process.ErrorDataReceived += (_, e) =>
                    {
                        if (!string.IsNullOrEmpty(e.Data))
                            Debug.WriteLine($"[MCP:{Config.Name} stderr] {e.Data}");
                    };
                    _process.BeginErrorReadLine();

                    var initParams = new JsonObject
                    {
                        ["protocolVersion"] = "2024-11-05",
                        ["capabilities"] = new JsonObject(),
                        ["clientInfo"] = new JsonObject
                        {
                            ["name"] = "SlimeHelper",
                            ["version"] = "1.0"
                        }
                    };

                    await SendRequestLockedAsync("initialize", initParams, ct);
                    await SendNotificationLockedAsync("notifications/initialized", new JsonObject(), ct);

                    var toolsResp = await SendRequestLockedAsync("tools/list", new JsonObject(), ct);
                    CachedTools = ParseTools(toolsResp);
                    _initialized = true;
                }
                finally
                {
                    _ioLock.Release();
                }
            }

            public async Task<string> CallToolAsync(string rawToolName, Dictionary<string, string> arguments, CancellationToken ct)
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
                finally
                {
                    _ioLock.Release();
                }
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

            private async Task<JsonNode?> SendRequestLockedAsync(string method, JsonObject parameters, CancellationToken ct)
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

            private async Task SendNotificationLockedAsync(string method, JsonObject parameters, CancellationToken ct)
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

        private readonly ConcurrentDictionary<string, McpServerConnection> _connections = new(StringComparer.OrdinalIgnoreCase);

        public static bool IsMcpToolName(string? toolName) =>
            !string.IsNullOrWhiteSpace(toolName) && toolName.StartsWith("mcp__", StringComparison.OrdinalIgnoreCase);

        public async Task<List<AiToolDefinition>> GetToolsAsync(IReadOnlyList<McpServerConfig>? servers, CancellationToken ct = default)
        {
            var allTools = new List<AiToolDefinition>();
            if (servers == null || servers.Count == 0) return allTools;

            foreach (var cfg in servers.Where(s => s.Enabled && !string.IsNullOrWhiteSpace(s.Name) && !string.IsNullOrWhiteSpace(s.Command)))
            {
                string safeName = SanitizeIdentifier(cfg.Name);
                var conn = _connections.GetOrAdd(safeName, _ => new McpServerConnection(safeName, cfg));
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
        }
    }
}
