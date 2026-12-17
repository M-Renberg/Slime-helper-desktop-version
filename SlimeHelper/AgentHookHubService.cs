using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SlimeHelper
{
    public sealed class AgentHookRequest
    {
        public string Agent { get; set; } = "claude";
        public string Event { get; set; } = "notification"; // stop, notification, permission
        public string? Project { get; set; }
        public string? ToolName { get; set; }
        public string? Command { get; set; }
        public string? Message { get; set; }
    }

    public sealed class AgentHookDecision
    {
        public string Decision { get; set; } = "ack"; // allow, deny, ask, ack
        public string Reason { get; set; } = "";
        public string Source { get; set; } = "ack";   // whitelist, user_ui, discord, blocked, ack
    }

    public sealed record AgentHookLogEntry(
        DateTime TimestampUtc,
        string Agent,
        string Event,
        string Summary,
        string Decision,
        string Source);

    /// <summary>
    /// Pure security gatekeeper for external AI agent permission requests (Claude Code, Antigravity/Gemini).
    /// Never auto-approves chained shell commands or destructive patterns.
    /// </summary>
    public static class AgentHookPolicy
    {
        public const string DefaultSafeCommandPrefixes =
            "git status, git diff, git log, git branch, dotnet test, dotnet build, npm test, npm run build, pytest, ls, dir";

        private static readonly string[] DestructivePatterns =
        [
            "rm -rf", "rm -fr", "rmdir /s", "del /s", "del /f",
            "format ", "shutdown", "restart-computer", "stop-computer",
            "git push --force", "git push -f", "git reset --hard", "git clean -f",
            "drop table", "drop database", "truncate table",
            "invoke-expression", "iex ", "curl ", "wget ",
            "cmd /c", "bash -c", "sh -c", "powershell -c", "powershell -enc", "pwsh -c",
            "reg delete", "takeown", "icacls", "net user", "chmod 777"
        ];

        private static readonly string[] ShellChainingTokens =
        [
            "&&", "||", ";", "|", "`", "$(", ">", "<", "\r", "\n"
        ];

        public static bool IsDestructiveOrChained(string? command)
        {
            if (string.IsNullOrWhiteSpace(command)) return false;
            string lower = command.Trim().ToLowerInvariant();

            if (ShellChainingTokens.Any(tok => lower.Contains(tok, StringComparison.Ordinal)))
            {
                return true;
            }

            return DestructivePatterns.Any(pat => lower.Contains(pat, StringComparison.Ordinal));
        }

        /// <summary>
        /// Evaluates whether a permission request can be safely auto-approved by the configured whitelist.
        /// Returns true ONLY when auto-approve is enabled, the command is non-chained, non-destructive,
        /// and starts with an allowlisted prefix.
        /// </summary>
        public static bool CanAutoApprove(
            AgentHookRequest request,
            bool autoApproveEnabled,
            string? safePrefixesCsv)
        {
            if (!autoApproveEnabled) return false;
            if (request == null || string.IsNullOrWhiteSpace(request.Command)) return false;

            string cmd = request.Command.Trim();
            if (IsDestructiveOrChained(cmd)) return false;

            string effectiveCsv = string.IsNullOrWhiteSpace(safePrefixesCsv)
                ? DefaultSafeCommandPrefixes
                : safePrefixesCsv;

            var prefixes = effectiveCsv
                .Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(p => p.Length >= 2);

            foreach (string prefix in prefixes)
            {
                if (cmd.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                    cmd.StartsWith(prefix + " ", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        public static string FormatNotificationSummary(AgentHookRequest req)
        {
            string agent = FormatAgentName(req.Agent);
            string projectSuffix = !string.IsNullOrWhiteSpace(req.Project) ? $" in {req.Project}" : "";
            string ev = (req.Event ?? "notification").Trim().ToLowerInvariant();

            return ev switch
            {
                "stop" => !string.IsNullOrWhiteSpace(req.Message)
                    ? $"{agent} finished{projectSuffix}: {req.Message.Trim()}"
                    : $"{agent} finished its task{projectSuffix}!",
                "permission" or "pre_tool_use" => !string.IsNullOrWhiteSpace(req.Command)
                    ? $"{agent}{projectSuffix} wants to run: {req.Command.Trim()}"
                    : $"{agent}{projectSuffix} is waiting for permission ({req.ToolName ?? "action"}).",
                _ => !string.IsNullOrWhiteSpace(req.Message)
                    ? $"{agent}{projectSuffix}: {req.Message.Trim()}"
                    : $"{agent}{projectSuffix} needs your attention."
            };
        }

        public static string FormatAgentName(string? agent)
        {
            string raw = (agent ?? "Agent").Trim().ToLowerInvariant();
            return raw switch
            {
                "claude" or "claude-code" => "Claude Code",
                "antigravity" or "gemini" => "Antigravity",
                _ => string.IsNullOrWhiteSpace(agent) ? "AI Agent" : agent.Trim()
            };
        }

        public static string BuildClaudeHooksSnippet() => """
{
  "hooks": {
    "Stop": [
      {
        "hooks": [
          { "type": "command", "command": "slime hook --agent claude --event stop" }
        ]
      }
    ],
    "Notification": [
      {
        "hooks": [
          { "type": "command", "command": "slime hook --agent claude --event notification" }
        ]
      }
    ],
    "PermissionRequest": [
      {
        "hooks": [
          { "type": "command", "command": "slime hook --agent claude --event permission" }
        ]
      }
    ]
  }
}
""";
    }

    /// <summary>
    /// Local Named Pipe server ("SlimeHelper_AgentHookHub") that receives hook events from
    /// Claude Code and Antigravity/Gemini via SlimeCli, announces completion/alerts,
    /// and routes permission requests through Slime's whitelist + HITL (desktop & Discord).
    /// </summary>
    public sealed class AgentHookHubService : IDisposable
    {
        public const string PipeName = "SlimeHelper_AgentHookHub";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = false
        };

        private readonly Func<AgentHookRequest, Task<AgentHookDecision>> _handler;
        private readonly List<AgentHookLogEntry> _recentLogs = new();
        private readonly object _logLock = new();
        private CancellationTokenSource? _cts;
        private Task? _listenTask;

        public bool IsRunning => _listenTask != null && !_listenTask.IsCompleted;

        public AgentHookHubService(Func<AgentHookRequest, Task<AgentHookDecision>> handler)
        {
            _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        }

        public void Start()
        {
            if (IsRunning) return;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _listenTask = Task.Run(() => ListenLoopAsync(ct), ct);
        }

        public IReadOnlyList<AgentHookLogEntry> GetRecentEntries(int max = 12)
        {
            lock (_logLock)
            {
                return _recentLogs
                    .Skip(Math.Max(0, _recentLogs.Count - max))
                    .Reverse()
                    .ToList();
            }
        }

        private void RecordLog(AgentHookRequest req, AgentHookDecision decision)
        {
            lock (_logLock)
            {
                _recentLogs.Add(new AgentHookLogEntry(
                    DateTime.UtcNow,
                    AgentHookPolicy.FormatAgentName(req.Agent),
                    req.Event ?? "notification",
                    AgentHookPolicy.FormatNotificationSummary(req),
                    decision.Decision,
                    decision.Source));
                if (_recentLogs.Count > 50)
                {
                    _recentLogs.RemoveAt(0);
                }
            }
        }

        private async Task ListenLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                NamedPipeServerStream? server = null;
                try
                {
                    server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.InOut,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(ct);

                    var clientPipe = server;
                    server = null; // Ownership transferred to connection handler
                    _ = Task.Run(() => HandleClientAsync(clientPipe, ct), ct);
                }
                catch (OperationCanceledException)
                {
                    server?.Dispose();
                    break;
                }
                catch
                {
                    server?.Dispose();
                    try { await Task.Delay(500, ct); } catch { break; }
                }
            }
        }

        private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
        {
            try
            {
                using (pipe)
                using (var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true))
                using (var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true })
                {
                    string? line = await reader.ReadLineAsync(ct);
                    if (string.IsNullOrWhiteSpace(line)) return;

                    AgentHookRequest? req = null;
                    try
                    {
                        req = JsonSerializer.Deserialize<AgentHookRequest>(line, JsonOptions);
                    }
                    catch { }

                    if (req == null)
                    {
                        await writer.WriteLineAsync(JsonSerializer.Serialize(new AgentHookDecision
                        {
                            Decision = "ask",
                            Reason = "Invalid hook JSON payload.",
                            Source = "blocked"
                        }, JsonOptions));
                        return;
                    }

                    AgentHookDecision decision;
                    try
                    {
                        decision = await _handler(req);
                    }
                    catch (Exception ex)
                    {
                        decision = new AgentHookDecision
                        {
                            Decision = "ask",
                            Reason = $"Hook handler error: {ex.Message}",
                            Source = "blocked"
                        };
                    }

                    RecordLog(req, decision);
                    await writer.WriteLineAsync(JsonSerializer.Serialize(decision, JsonOptions));
                }
            }
            catch { }
        }

        public void Dispose()
        {
            try { _cts?.Cancel(); } catch { }
            try { _cts?.Dispose(); } catch { }
            _cts = null;
        }
    }
}
