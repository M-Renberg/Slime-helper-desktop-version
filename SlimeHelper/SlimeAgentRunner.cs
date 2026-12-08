using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SlimeHelper
{
    public sealed class SlimeAgentTurnOutput
    {
        public string CleanResponse { get; set; } = "";
        public string FollowUpPrompt { get; set; } = "";
        public List<AiImageAttachment> CapturedImages { get; set; } = [];
    }

    public sealed class SlimeAgentRunRequest
    {
        public required string OriginalPrompt { get; init; }
        public required string ActiveThread { get; init; }
        public required string SystemContext { get; init; }
        public required List<AiConversationTurn> ConversationTurns { get; init; }
        public required IReadOnlyList<AiToolDefinition> Tools { get; init; }
        public required IAiProvider Provider { get; init; }
        public required string ApiKey { get; init; }
        public int MaxRounds { get; init; } = 8;

        /// <summary>
        /// Processes a single model turn (tool execution, pending checks, MCP, screen captures)
        /// and returns the cleaned assistant text plus any follow-up tool feedback.
        /// </summary>
        public required Func<AiAgentResponse, bool, Task<SlimeAgentTurnOutput>> ProcessTurnAsync { get; init; }

        /// <summary>
        /// Optional callback invoked before each follow-up round with the intermediate assistant text and truncated system note.
        /// </summary>
        public Action<string, string>? OnFollowUpRoundStarting { get; init; }

        /// <summary>
        /// Optional live streaming preview callback (already sanitized).
        /// </summary>
        public Action<string>? OnStreamPreview { get; init; }

        /// <summary>
        /// Optional callback when the provider falls back to a secondary model.
        /// </summary>
        public Action<string>? OnFallbackStatus { get; init; }

        /// <summary>
        /// Optional override for calling the AI provider (defaults to <see cref="AiService.AskSlimeAgentAsync"/>).
        /// Enables deterministic unit testing with fake providers.
        /// </summary>
        public Func<string, IReadOnlyList<AiConversationTurn>, IReadOnlyList<AiToolDefinition>, IAiProvider, string, Action<string>?, CancellationToken, Task<AiAgentResponse>>? AskAgentAsync { get; init; }
    }

    public sealed class SlimeAgentRunResult
    {
        public string FinalResponse { get; init; } = "";
        public string? FallbackModelUsed { get; init; }
        public int RoundsExecuted { get; init; }
    }

    /// <summary>
    /// UI-independent multi-turn agent loop extracted from MainWindow so it can be tested in isolation
    /// and extended cleanly with model routing, parallel tool calls, and background execution.
    /// </summary>
    public sealed class SlimeAgentRunner
    {
        private int _isTurnStreaming;

        /// <summary>
        /// True while the runner is actively receiving streaming deltas for the current model turn.
        /// UI callers can check this inside async UI dispatches to drop stale previews.
        /// </summary>
        public bool IsTurnStreaming => Volatile.Read(ref _isTurnStreaming) != 0;

        public async Task<SlimeAgentRunResult> RunAsync(SlimeAgentRunRequest request, CancellationToken ct = default)
        {
            var askFunc = request.AskAgentAsync ?? DefaultAskAgentAsync;
            var streamBuffer = new StringBuilder();
            string? fallbackModelUsed = null;

            void HandleFallbackStatus(string statusMsg)
            {
                request.OnFallbackStatus?.Invoke(statusMsg);
            }

            void HandleStreamDelta(string delta)
            {
                if (!IsTurnStreaming) return;
                streamBuffer.Append(delta);
                string preview = SlimeToolManager.SanitizeStreamingPreview(streamBuffer.ToString());
                if (!string.IsNullOrWhiteSpace(preview))
                {
                    request.OnStreamPreview?.Invoke(preview);
                }
            }

            AiService.FallbackStatusReported += HandleFallbackStatus;
            try
            {
                // Turn 1
                Volatile.Write(ref _isTurnStreaming, 1);
                AiAgentResponse agentResp;
                try
                {
                    agentResp = await askFunc(
                        request.SystemContext,
                        request.ConversationTurns,
                        request.Tools,
                        request.Provider,
                        request.ApiKey,
                        HandleStreamDelta,
                        ct);
                }
                finally
                {
                    Volatile.Write(ref _isTurnStreaming, 0);
                }

                if (agentResp.IsError)
                {
                    throw new InvalidOperationException(agentResp.Text);
                }
                if (agentResp.UsedFallback && !string.IsNullOrWhiteSpace(agentResp.ModelUsed))
                {
                    fallbackModelUsed = agentResp.ModelUsed;
                }

                SlimeAgentTurnOutput turnOutput = await request.ProcessTurnAsync(agentResp, true);
                string cleanResponse = turnOutput.CleanResponse;
                string followUpPrompt = turnOutput.FollowUpPrompt;
                List<AiImageAttachment> pendingCapturedImages = turnOutput.CapturedImages ?? [];

                if (string.IsNullOrEmpty(followUpPrompt) &&
                    agentResp.ToolCalls.Count > 0 &&
                    string.IsNullOrWhiteSpace(SlimeToolManager.RemoveStatusLines(cleanResponse)))
                {
                    followUpPrompt = $"[Tool Execution Completed]\n{cleanResponse}";
                }

                // Multi-turn follow-up loop
                int rounds = 0;
                int maxRounds = Math.Max(0, request.MaxRounds);
                int correctionsLeft = 1;

                bool NeedsFollowUp()
                {
                    if (!string.IsNullOrEmpty(followUpPrompt)) return true;
                    if (SlimeToolManager.ShouldCorrectFalseClaim(cleanResponse, request.ActiveThread, correctionsLeft, request.OriginalPrompt))
                    {
                        correctionsLeft--;
                        followUpPrompt = SlimeToolManager.CorrectionFor(cleanResponse, request.OriginalPrompt);
                        return true;
                    }
                    return false;
                }

                while (rounds < maxRounds && NeedsFollowUp())
                {
                    rounds++;
                    ct.ThrowIfCancellationRequested();

                    string shortNote = followUpPrompt.Length > 400
                        ? followUpPrompt[..400] + "... [truncated]"
                        : followUpPrompt;
                    request.OnFollowUpRoundStarting?.Invoke(cleanResponse, shortNote);

                    string guidance = BuildToolGuidance(
                        request.OriginalPrompt,
                        followUpPrompt,
                        SlimeToolManager.WriteFailureCount,
                        SlimeToolManager.ModificationCount);

                    string fullToolFeedback = $"{followUpPrompt}\n\n[Guidance]\n{guidance}";

                    if (agentResp.ToolCalls.Count > 0)
                    {
                        request.ConversationTurns.Add(AiConversationTurn.Assistant(agentResp.Text, agentResp.ToolCalls));
                        var updatedResults = agentResp.ToolCalls
                            .Select((tc, idx) => new AiToolResult(
                                tc.Id,
                                tc.Name,
                                idx == 0 ? fullToolFeedback : "See combined tool results above."))
                            .ToList();
                        request.ConversationTurns.Add(AiConversationTurn.Tool(updatedResults));

                        if (pendingCapturedImages.Count > 0)
                        {
                            request.ConversationTurns.Add(AiConversationTurn.User(
                                "Here is the requested screen capture for visual inspection:",
                                pendingCapturedImages));
                            pendingCapturedImages = [];
                        }
                    }
                    else
                    {
                        request.ConversationTurns.Add(AiConversationTurn.Assistant(cleanResponse));
                        request.ConversationTurns.Add(AiConversationTurn.User(
                            $"[Tool Results]\n{fullToolFeedback}",
                            pendingCapturedImages.Count > 0 ? pendingCapturedImages : null));
                        pendingCapturedImages = [];
                    }

                    streamBuffer.Clear();
                    Volatile.Write(ref _isTurnStreaming, 1);
                    try
                    {
                        agentResp = await askFunc(
                            request.SystemContext,
                            request.ConversationTurns,
                            request.Tools,
                            request.Provider,
                            request.ApiKey,
                            HandleStreamDelta,
                            ct);
                    }
                    finally
                    {
                        Volatile.Write(ref _isTurnStreaming, 0);
                    }

                    if (agentResp.IsError)
                    {
                        throw new InvalidOperationException(agentResp.Text);
                    }
                    if (agentResp.UsedFallback && !string.IsNullOrWhiteSpace(agentResp.ModelUsed))
                    {
                        fallbackModelUsed = agentResp.ModelUsed;
                    }

                    turnOutput = await request.ProcessTurnAsync(agentResp, false);
                    cleanResponse = turnOutput.CleanResponse;
                    followUpPrompt = turnOutput.FollowUpPrompt;
                    pendingCapturedImages = turnOutput.CapturedImages ?? [];

                    if (string.IsNullOrEmpty(followUpPrompt) &&
                        agentResp.ToolCalls.Count > 0 &&
                        string.IsNullOrWhiteSpace(SlimeToolManager.RemoveStatusLines(cleanResponse)))
                    {
                        followUpPrompt = $"[Tool Execution Completed]\n{cleanResponse}";
                    }
                }

                return new SlimeAgentRunResult
                {
                    FinalResponse = cleanResponse,
                    FallbackModelUsed = fallbackModelUsed,
                    RoundsExecuted = rounds
                };
            }
            finally
            {
                AiService.FallbackStatusReported -= HandleFallbackStatus;
            }
        }

        public static string BuildToolGuidance(string originalPrompt, string followUpPrompt, int writeFailureCount, int modificationCount)
        {
            if (writeFailureCount >= 3)
            {
                return "You have attempted to edit this file multiple times and the tool reported errors. Stop attempting edit_file / [EDIT_FILE]. " +
                       "Explain to the user what you were trying to change and what specific error occurred so they can assist.";
            }

            if (modificationCount > 0)
            {
                bool hasCheckResult = followUpPrompt.Contains("[CHECK RESULT:");
                bool hasCheckFailure = hasCheckResult && (
                    Regex.IsMatch(followUpPrompt, @"\[CHECK RESULT:[^\]]*-\s*FAILED") ||
                    Regex.IsMatch(followUpPrompt, @"\[CHECK RESULT:[^\]]*-\s*TIMED OUT") ||
                    followUpPrompt.Contains("[CHECK RESULT: NOT RUN"));
                if (hasCheckFailure)
                {
                    return "A previous check (build/test/lint) FAILED with errors shown in the tool results above. Read the error messages carefully and use edit_file / [EDIT_FILE] to FIX the error. " +
                           "Do NOT duplicate or re-insert methods that are already present in the file; only repair the compilation or test error. " +
                           "In C#, ensure all methods and properties are located INSIDE the class body before the class's closing '}' brace. " +
                           "After fixing, verify again with run_check / [RUN_CHECK: build].";
                }
                if (hasCheckResult)
                {
                    return "The requested change has ALREADY been successfully written to disk and verified. Do NOT call edit_file or write_code again to repeat the change. " +
                           "Provide your final response to the user now, briefly summarizing what you did and confirming that the build succeeded.";
                }
                if (followUpPrompt.Contains("EDIT_FILE on") && followUpPrompt.Contains("FAILED"))
                {
                    return "Your last edit attempt FAILED as shown in the tool results above. Read the error message carefully. " +
                           "If the error says a method was placed outside a class, ensure your replacement puts the method INSIDE the class before the closing '}'. " +
                           "If you need to inspect the current file content on disk, use read_file / [READ_FILE]. Otherwise, ensure your FIND text matches the file exactly.";
                }
                return "The requested change has ALREADY been successfully written to disk. Do NOT call edit_file or write_code again to repeat the change. " +
                       "Provide your final response to the user now, briefly summarizing what you did.";
            }

            if (SlimeToolManager.IsChangeRequest(originalPrompt))
            {
                return "The tool results above contain the file contents or information you requested. You have NOT yet applied the requested change to disk: you MUST now invoke the required tool (edit_file / [EDIT_FILE] or write_code / [WRITE_CODE]) to apply the change. Do NOT merely describe the change in text. After editing, verify your work with run_check / [RUN_CHECK: build] if relevant.";
            }

            return "The tool results above are the data you asked for. Answer the original user request NOW, based on them. " +
                   "Show the user the actual information in your reply - do not just say that you looked. " +
                   "Do not call a tool again for something already in the results above.";
        }

        private static Task<AiAgentResponse> DefaultAskAgentAsync(
            string systemContext,
            IReadOnlyList<AiConversationTurn> turns,
            IReadOnlyList<AiToolDefinition> tools,
            IAiProvider provider,
            string apiKey,
            Action<string>? onTextDelta,
            CancellationToken ct) =>
            AiService.AskSlimeAgentAsync(systemContext, turns, tools, provider, apiKey, onTextDelta);
    }
}
