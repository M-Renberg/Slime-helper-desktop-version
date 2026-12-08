using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SlimeHelper
{
    public sealed record ExtractedMemoryCandidate(
        string Key,
        string Content,
        MemoryCategory Category,
        List<string> Tags,
        int Importance);

    public sealed record ThreadCompactionPayload(
        string Summary,
        List<ExtractedMemoryCandidate> Memories);

    public sealed record ThreadCompactionResult(
        string ThreadId,
        string Summary,
        bool UsedLlm,
        List<MemoryNode> ExtractedMemories);

    /// <summary>
    /// Performs structured LLM-driven thread compaction and background long-term memory extraction
    /// with strict JSON parsing, deduplication against SlimeMemory, per-thread locking, and graceful fallback.
    /// </summary>
    public sealed class ThreadCompactionService : IDisposable
    {
        public const int MaxSummaryChars = 1800;
        public const int MaxExtractedMemoriesPerRun = 3;

        private readonly ConcurrentDictionary<string, SemaphoreSlim> _threadLocks = new(StringComparer.OrdinalIgnoreCase);
        private volatile bool _disposed;

        /// <summary>
        /// Compacts older thread messages into a structured summary and extracts 0-3 durable memory nodes.
        /// Falls back cleanly to the existing rule-based summary if the provider is unavailable or returns invalid output.
        /// </summary>
        public async Task<ThreadCompactionResult> CompactAndExtractAsync(
            string threadId,
            string existingSummary,
            IReadOnlyList<SlimeMemoryMessage> rolledMessages,
            SlimeBrainManager brainManager,
            IAiProvider? provider,
            string apiKey,
            CancellationToken ct = default)
        {
            string safeThread = string.IsNullOrWhiteSpace(threadId) ? "General" : threadId.Trim();
            string fallbackSummary = !string.IsNullOrWhiteSpace(existingSummary)
                ? existingSummary.Trim()
                : brainManager.GetThreadSummary(safeThread);

            if (_disposed || provider == null || rolledMessages == null || rolledMessages.Count == 0)
            {
                return new ThreadCompactionResult(safeThread, fallbackSummary, UsedLlm: false, []);
            }

            bool requiresKey = provider is not OpenAiCompatibleProvider openAi || !openAi.IsLocalEndpoint;
            if (requiresKey && (string.IsNullOrWhiteSpace(apiKey) || apiKey == "Enter your Key here!"))
            {
                return new ThreadCompactionResult(safeThread, fallbackSummary, UsedLlm: false, []);
            }

            var threadLock = _threadLocks.GetOrAdd(safeThread, _ => new SemaphoreSlim(1, 1));
            await threadLock.WaitAsync(ct);
            try
            {
                string prompt = BuildCompactionPrompt(safeThread, fallbackSummary, rolledMessages);
                string rawResponse = await provider.GetResponseAsync(prompt, apiKey);

                var parsed = ParseCompactionPayload(rawResponse);
                if (parsed == null || string.IsNullOrWhiteSpace(parsed.Summary))
                {
                    return new ThreadCompactionResult(safeThread, fallbackSummary, UsedLlm: false, []);
                }

                string finalSummary = parsed.Summary.Trim();
                if (finalSummary.Length > MaxSummaryChars)
                {
                    finalSummary = finalSummary[..(MaxSummaryChars - 3)].TrimEnd() + "...";
                }

                brainManager.SetThreadSummary(safeThread, finalSummary);

                var savedMemories = PersistDeduplicatedMemories(
                    parsed.Memories,
                    safeThread,
                    brainManager);

                return new ThreadCompactionResult(safeThread, finalSummary, UsedLlm: true, savedMemories);
            }
            catch
            {
                return new ThreadCompactionResult(safeThread, fallbackSummary, UsedLlm: false, []);
            }
            finally
            {
                try { threadLock.Release(); } catch (ObjectDisposedException) { }
            }
        }

        public static string BuildCompactionPrompt(
            string threadId,
            string existingSummary,
            IReadOnlyList<SlimeMemoryMessage> rolledMessages)
        {
            var sb = new StringBuilder();
            sb.AppendLine("You are a concise memory-compaction engine for an AI developer assistant named Slime.");
            sb.AppendLine("Merge the earlier thread summary and the newly rolled conversation messages into:");
            sb.AppendLine("1) A tight, structured summary (max 1400 chars) preserving: Goals, Key Decisions, Referenced Files/Symbols, and Open Questions.");
            sb.AppendLine("2) 0 to 3 durable long-term memory items (facts, user preferences, project decisions, architecture rules). Skip greetings, transient debugging noise, and one-off questions.");
            sb.AppendLine();
            sb.AppendLine("Return ONLY valid JSON matching this exact schema (no prose outside JSON):");
            sb.AppendLine("{");
            sb.AppendLine("  \"summary\": \"...\",");
            sb.AppendLine("  \"memories\": [");
            sb.AppendLine("    { \"key\": \"snake_case_key\", \"category\": \"Fact|UserPreference|ProjectDecision|Architecture|Concept|Rule\", \"content\": \"...\", \"tags\": [\"tag1\"], \"importance\": 3 }");
            sb.AppendLine("  ]");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine($"Thread: {threadId}");

            if (!string.IsNullOrWhiteSpace(existingSummary))
            {
                sb.AppendLine("\n[Existing Summary]");
                sb.AppendLine(existingSummary.Length > 1800 ? existingSummary[..1800] : existingSummary);
            }

            sb.AppendLine("\n[Rolled Messages]");
            int budget = 5000;
            foreach (var msg in rolledMessages)
            {
                if (msg.Role.Equals("System", StringComparison.OrdinalIgnoreCase)) continue;
                string clean = msg.Role.Equals("Slime", StringComparison.OrdinalIgnoreCase)
                    ? SlimeToolManager.RemoveStatusLines(msg.Content)
                    : msg.Content;
                if (string.IsNullOrWhiteSpace(clean)) continue;
                if (clean.Length > 500) clean = clean[..497] + "...";

                string line = $"{msg.Role}: {clean.Replace("\r", " ").Replace("\n", " ").Trim()}";
                if (budget - line.Length < 0) break;
                budget -= line.Length;
                sb.AppendLine(line);
            }

            return sb.ToString();
        }

        public static ThreadCompactionPayload? ParseCompactionPayload(string? rawResponse)
        {
            if (string.IsNullOrWhiteSpace(rawResponse)) return null;

            string jsonText = ExtractJsonObject(rawResponse);
            if (string.IsNullOrWhiteSpace(jsonText)) return null;

            try
            {
                var root = JsonNode.Parse(jsonText);
                if (root == null) return null;

                string summary = root["summary"]?.GetValue<string>()?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(summary)) return null;

                var memories = new List<ExtractedMemoryCandidate>();
                if (root["memories"] is JsonArray memArr)
                {
                    foreach (var item in memArr.Take(MaxExtractedMemoriesPerRun))
                    {
                        string rawKey = item?["key"]?.GetValue<string>() ?? "";
                        string content = item?["content"]?.GetValue<string>()?.Trim() ?? "";
                        if (string.IsNullOrWhiteSpace(rawKey) || string.IsNullOrWhiteSpace(content)) continue;

                        string normalizedKey = NormalizeMemoryKey(rawKey);
                        if (string.IsNullOrWhiteSpace(normalizedKey)) continue;

                        string catRaw = item?["category"]?.GetValue<string>() ?? "Fact";
                        if (!Enum.TryParse<MemoryCategory>(catRaw, ignoreCase: true, out var category))
                        {
                            category = MemoryCategory.Fact;
                        }

                        var tags = new List<string>();
                        if (item?["tags"] is JsonArray tagArr)
                        {
                            foreach (var t in tagArr)
                            {
                                string? tv = t?.GetValue<string>()?.Trim().TrimStart('#');
                                if (!string.IsNullOrWhiteSpace(tv)) tags.Add(tv);
                            }
                        }

                        int importance = 3;
                        if (item?["importance"] is JsonValue impVal && impVal.TryGetValue<int>(out int parsedImp))
                        {
                            importance = Math.Clamp(parsedImp, 1, 5);
                        }

                        memories.Add(new ExtractedMemoryCandidate(normalizedKey, content, category, tags, importance));
                    }
                }

                return new ThreadCompactionPayload(summary, memories);
            }
            catch
            {
                return null;
            }
        }

        public static bool IsDuplicateMemory(ExtractedMemoryCandidate candidate, IReadOnlyList<MemoryNode> existingNodes)
        {
            if (existingNodes == null || existingNodes.Count == 0) return false;

            string candNorm = NormalizeForComparison(candidate.Content);
            if (string.IsNullOrWhiteSpace(candNorm)) return true;

            foreach (var node in existingNodes)
            {
                if (string.Equals(node.Key, candidate.Key, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(NormalizeForComparison(node.Content), candNorm, StringComparison.Ordinal))
                {
                    return true;
                }

                string existingNorm = NormalizeForComparison(node.Content);
                if (string.IsNullOrWhiteSpace(existingNorm)) continue;

                if (existingNorm == candNorm ||
                    (candNorm.Length >= 24 && existingNorm.Contains(candNorm, StringComparison.Ordinal)) ||
                    (existingNorm.Length >= 24 && candNorm.Contains(existingNorm, StringComparison.Ordinal)))
                {
                    return true;
                }
            }

            return false;
        }

        private static List<MemoryNode> PersistDeduplicatedMemories(
            IReadOnlyList<ExtractedMemoryCandidate> candidates,
            string threadId,
            SlimeBrainManager brainManager)
        {
            var saved = new List<MemoryNode>();
            if (candidates.Count == 0) return saved;

            var existingNodes = brainManager.LoadMemory().Nodes.ToList();
            string? repoTag = string.Equals(threadId, "General", StringComparison.OrdinalIgnoreCase) ? null : threadId;

            foreach (var cand in candidates.Take(MaxExtractedMemoriesPerRun))
            {
                if (IsDuplicateMemory(cand, existingNodes)) continue;

                var (ok, _, node) = brainManager.RememberFact(
                    key: cand.Key,
                    content: cand.Content,
                    category: cand.Category,
                    tags: cand.Tags,
                    repoTag: repoTag,
                    importance: cand.Importance);

                if (ok && node != null)
                {
                    saved.Add(node);
                    existingNodes.Add(node);
                }
            }

            return saved;
        }

        private static string ExtractJsonObject(string raw)
        {
            string trimmed = raw.Trim();
            var fenceMatch = Regex.Match(trimmed, @"```(?:json)?\s*([\s\S]*?)```", RegexOptions.IgnoreCase);
            if (fenceMatch.Success)
            {
                trimmed = fenceMatch.Groups[1].Value.Trim();
            }

            int start = trimmed.IndexOf('{');
            int end = trimmed.LastIndexOf('}');
            if (start < 0 || end <= start) return "";
            return trimmed[start..(end + 1)];
        }

        private static string NormalizeMemoryKey(string rawKey)
        {
            string s = Regex.Replace(rawKey.Trim().ToLowerInvariant(), @"[^a-z0-9_]+", "_").Trim('_');
            if (s.Length > 60) s = s[..60].TrimEnd('_');
            return s;
        }

        private static string NormalizeForComparison(string text)
        {
            return Regex.Replace((text ?? "").Trim().ToLowerInvariant(), @"[^a-z0-9åäö]+", " ").Trim();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var kv in _threadLocks)
            {
                try { kv.Value.Dispose(); } catch { }
            }
            _threadLocks.Clear();
        }
    }
}
